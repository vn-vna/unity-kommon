using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace Com.Scheherazade.Common.Frameworks.ConveyorSystem
{
    /// <summary>
    /// One shared mesh/material, per-instance palette colors and deterministic visual-only variation.
    /// <para>
    /// Shaders that declare the local keyword <c>CONVEYOR_PROCEDURAL_INSTANCING</c> and read the RGBA32F texture
    /// <c>_ConveyorInstances</c> by <c>SV_InstanceID</c> (4 texels per instance: affine rows 0–2 and color; 256 instances
    /// per 1024-texel row) are drawn in a single <see cref="Graphics.RenderMeshPrimitives"/> call with one texture upload
    /// per frame. Vertex texture fetch is core OpenGL ES 3.0 and Vulkan, so this needs no vertex-stage storage buffers
    /// (which many Mali OpenGL ES drivers lack). Everything else keeps the 511-instance constant-buffer batches.
    /// </para>
    /// </summary>
    public sealed class PaletteInstancedPayloadView : IConveyorPayloadView
    {
        private const int BatchCapacity = 511;
        public const string ProceduralInstancingKeyword = "CONVEYOR_PROCEDURAL_INSTANCING";
        private const int ProceduralStride = 64;
        /// <summary>Instance texture layout: 4 RGBA32F texels per instance, 256 instances per 1024-texel row.</summary>
        public const int InstanceTextureWidth = 1024;
        public const int InstancesPerTextureRow = InstanceTextureWidth / 4;
        private static readonly int InstancesId = Shader.PropertyToID("_ConveyorInstances");
        private static readonly int ColorId = Shader.PropertyToID("_BaseColor");
        private readonly Matrix4x4[] _matrices = new Matrix4x4[BatchCapacity];
        private readonly Vector4[] _colors = new Vector4[BatchCapacity];
        private readonly MaterialPropertyBlock _properties = new MaterialPropertyBlock();
        private const int DirectProfileLimit = 4096;
        private readonly Dictionary<int, Vector4> _palette;
        private readonly Vector4[] _colorsByProfile;
        private readonly bool[] _knownProfiles;
        private Jitter[] _jitters = new Jitter[BatchCapacity];
        private readonly Mesh _mesh;
        private readonly Material _material;
        private readonly Vector3 _scale;
        private readonly float _height;
        private readonly float _positionJitter;
        private readonly float _rotationJitter;
        private readonly float _sizeVariation;
        private readonly float _heightJitter;
        private readonly int _layer;
        private readonly Material _proceduralMaterial;
        private readonly float _boundsPadding;
        /// <summary>All variation is zero: the visual pose is the published pose and the scale is constant.</summary>
        private readonly bool _identityVariation;
        private Texture2D _instanceTexture;
        private ProceduralInstance[] _instances = Array.Empty<ProceduralInstance>();
        private int _lastProceduralFrame = -1;
        private int _submittedFirst;
        private int _submittedCount;
        private int[] _submittedSourceIndices = Array.Empty<int>();
        private bool _submittedSubset;
        private bool _submittedProcedural;
        private bool _disposed;
        public int LastDrawCalls { get; private set; }
        public long StagingPayloadBytes => _matrices.LongLength * 64 + _colors.LongLength * 16
            + _instances.LongLength * ProceduralStride + _submittedSourceIndices.LongLength * sizeof(int);
        /// <summary>True when frames are drawn with one instance-texture draw instead of 511-instance batches.</summary>
        public bool UsesProceduralInstancing => _proceduralMaterial != null;
        /// <summary>
        /// Instancing plus RGBA32F textures readable in the vertex stage: every OpenGL ES 3.0+ and Vulkan device. No compute
        /// shaders or vertex-stage storage buffers are required.
        /// </summary>
        public static bool SupportsProceduralInstancing => SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null
            && SystemInfo.supportsInstancing && SystemInfo.SupportsTextureFormat(TextureFormat.RGBAFloat)
            && SystemInfo.maxTextureSize >= InstanceTextureWidth;

        public PaletteInstancedPayloadView(Mesh mesh, Material material, IReadOnlyList<ConveyorPaletteEntry> palette,
            Vector3 scale, float height = 0.07f, float positionJitter = 0.01f, float rotationJitter = 15, int layer = 0,
            float sizeVariation = 0.1f, float heightJitter = 0)
        {
            if (!SystemInfo.supportsInstancing) throw new NotSupportedException("GPU instancing is unavailable; use another payload view.");
            if (mesh == null || material == null || !material.HasProperty(ColorId))
                throw new ArgumentException("Assign a grain mesh and an instancing shader with per-instance _BaseColor support.");
            if (palette == null || palette.Count == 0) throw new ArgumentException("A nonempty palette is required.");
            if (!ConveyorValidation.IsFinite(scale) || scale.x <= 0 || scale.y <= 0 || scale.z <= 0
                || !ConveyorValidation.IsFinite(height) || !ConveyorValidation.IsFinite(positionJitter) || positionJitter < 0
                || !ConveyorValidation.IsFinite(rotationJitter) || rotationJitter < 0 || rotationJitter > 45)
                throw new ArgumentException("Grain scale/variation settings must be finite and within their supported ranges.");
            if (!ConveyorValidation.IsFinite(sizeVariation) || sizeVariation < 0 || sizeVariation > 0.75f
                || !ConveyorValidation.IsFinite(heightJitter) || heightJitter < 0)
                throw new ArgumentException("Size variation must be 0–0.75 and height jitter nonnegative, both finite.");
            _palette = new Dictionary<int, Vector4>(palette.Count);
            int maximumDirect = 0;
            for (int index = 0; index < palette.Count; index++)
            {
                ConveyorPaletteEntry entry = palette[index];
                if (_palette.ContainsKey(entry.profileId)) throw new ArgumentException("Palette profile IDs must be unique.");
                _palette.Add(entry.profileId, entry.color);
                if (entry.profileId >= 0 && entry.profileId < DirectProfileLimit)
                    maximumDirect = Math.Max(maximumDirect, entry.profileId + 1);
            }
            // Dense small profile IDs (sand uses color × 16 + variant) avoid a dictionary lookup per grain per frame.
            _colorsByProfile = new Vector4[maximumDirect];
            _knownProfiles = new bool[maximumDirect];
            for (int index = 0; index < palette.Count; index++)
            {
                ConveyorPaletteEntry entry = palette[index];
                if (entry.profileId < 0 || entry.profileId >= maximumDirect) continue;
                _colorsByProfile[entry.profileId] = entry.color;
                _knownProfiles[entry.profileId] = true;
            }
            _mesh = mesh;
            _material = new Material(material) { enableInstancing = true };
            _scale = scale;
            _height = height;
            _positionJitter = positionJitter;
            _rotationJitter = rotationJitter;
            _sizeVariation = sizeVariation;
            _heightJitter = heightJitter;
            _identityVariation = height == 0 && positionJitter == 0 && rotationJitter == 0 && sizeVariation == 0 && heightJitter == 0;
            _layer = layer;
            // Conservative world-space reach of one instance around its pose position.
            _boundsPadding = (mesh.bounds.center.magnitude + mesh.bounds.extents.magnitude)
                * Mathf.Max(scale.x, Mathf.Max(scale.y, scale.z)) * (1 + sizeVariation) + 0.001f;
            _proceduralMaterial = CreateProceduralMaterial(material);
        }

        /// <summary>Returns the copied seeded visual pose without submitting matrices or drawing.</summary>
        public Pose GetVisualPose(in ConveyorFrameItem item)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(PaletteInstancedPayloadView));
            return BuildVisualPose(item, out _);
        }

        /// <summary>
        /// Reads back the last submitted object-to-world matrix for a source frame index.
        /// The single-draw path retains every instance; the batched path retains only its final batch.
        /// </summary>
        public bool TryGetSubmittedMatrix(int frameIndex, out Matrix4x4 matrix)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(PaletteInstancedPayloadView));
            int local = _submittedSubset
                ? Array.BinarySearch(_submittedSourceIndices, 0, _submittedCount, frameIndex)
                : frameIndex - _submittedFirst;
            if (local < 0 || local >= _submittedCount)
            {
                matrix = default;
                return false;
            }
            if (!_submittedProcedural)
            {
                matrix = _matrices[local];
                return true;
            }
            ProceduralInstance instance = _instances[local];
            matrix = new Matrix4x4();
            matrix.SetRow(0, instance.Row0);
            matrix.SetRow(1, instance.Row1);
            matrix.SetRow(2, instance.Row2);
            matrix.SetRow(3, new Vector4(0, 0, 0, 1));
            return true;
        }

        public void Render(in ConveyorTransportFrame frame) => Render(frame, null);

        /// <summary>Consumes the borrowed frame synchronously; the optional modifier remains caller-owned.</summary>
        public void Render(in ConveyorTransportFrame frame, IConveyorPayloadPoseModifier modifier)
            => RenderSelection(frame, null, 0, modifier);

        /// <summary>
        /// Draws the first <paramref name="count"/> strictly increasing source indices. Supply an owned snapshot
        /// if rendering across publications. The index array is read synchronously and may be reused after return.
        /// A zero count submits nothing and clears submission readback.
        /// </summary>
        public void RenderSubset(in ConveyorTransportFrame frame, int[] indices, int count, IConveyorPayloadPoseModifier modifier)
            => RenderSelection(frame, indices, count, modifier, subset: true);

        private void RenderSelection(in ConveyorTransportFrame frame, int[] indices, int count,
            IConveyorPayloadPoseModifier modifier, bool subset = false)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(PaletteInstancedPayloadView));
            LastDrawCalls = 0;
            _submittedFirst = 0;
            _submittedCount = 0;
            _submittedSubset = false;
            ConveyorFrameItem[] items = frame.GetItems(out int frameCount);
            if (subset)
            {
                if (count < 0 || count > frameCount || count > (indices?.Length ?? 0))
                    throw new ArgumentOutOfRangeException(nameof(count));
                int previous = -1;
                for (int index = 0; index < count; index++)
                {
                    int sourceIndex = indices[index];
                    if (sourceIndex <= previous || sourceIndex >= frameCount)
                        throw new ArgumentException("Subset indices must be strictly increasing and within the frame.", nameof(indices));
                    previous = sourceIndex;
                }
            }
            else count = frameCount;
            if (count == 0) return;

            // The instance texture is read when cameras render, so only the first Render of a frame may use it;
            // a second Render in the same frame uses the copying batched path instead of overwriting the first.
            bool procedural = _proceduralMaterial != null && Time.frameCount != _lastProceduralFrame;
            if (subset)
            {
                int retainedCount = procedural ? count : (count - 1) % BatchCapacity + 1;
                if (_submittedSourceIndices.Length < retainedCount)
                    Array.Resize(ref _submittedSourceIndices, Mathf.NextPowerOfTwo(retainedCount));
            }
            if (procedural) RenderProcedural(items, indices, count, modifier);
            else
            {
                int batchCount = 0;
                for (int index = 0; index < count; index++)
                {
                    ref readonly ConveyorFrameItem item = ref items[indices == null ? index : indices[index]];
                    Vector4 color = ResolveColor(item.Payload.ProfileId);
                    Pose visualPose = ResolvePose(item, modifier, out Vector3 scale);
                    _matrices[batchCount] = Matrix4x4.TRS(visualPose.position, visualPose.rotation, scale);
                    _colors[batchCount++] = color;
                    if (batchCount == BatchCapacity) { Draw(batchCount); batchCount = 0; }
                }
                if (batchCount > 0) Draw(batchCount);
                _submittedProcedural = false;
                _submittedCount = batchCount == 0 ? BatchCapacity : batchCount;
                _submittedFirst = count - _submittedCount;
            }
            if (subset)
            {
                Array.Copy(indices, _submittedFirst, _submittedSourceIndices, 0, _submittedCount);
                _submittedSubset = true;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ConveyorObjectLifetime.DestroyOwned(_instanceTexture);
            _instanceTexture = null;
            ConveyorObjectLifetime.DestroyOwned(_material);
            if (_proceduralMaterial != null) ConveyorObjectLifetime.DestroyOwned(_proceduralMaterial);
        }

        private void RenderProcedural(ConveyorFrameItem[] items, int[] indices, int count, IConveyorPayloadPoseModifier modifier)
        {
            EnsureProceduralCapacity(count);
            ProceduralInstance[] instances = _instances;
            Vector4[] colorsByProfile = _colorsByProfile;
            bool[] knownProfiles = _knownProfiles;
            // Zero variation and no modifier: the published pose is the visual pose (same values BuildVisualPose yields).
            bool identity = modifier == null && _identityVariation;
            Vector3 scale = _scale;
            float minimumX = float.PositiveInfinity, minimumY = float.PositiveInfinity, minimumZ = float.PositiveInfinity;
            float maximumX = float.NegativeInfinity, maximumY = float.NegativeInfinity, maximumZ = float.NegativeInfinity;
            // Validate and stage everything first: a bad palette entry or pose draws nothing.
            for (int index = 0; index < count; index++)
            {
                ref readonly ConveyorFrameItem item = ref items[indices == null ? index : indices[index]];
                int profile = item.Payload.ProfileId;
                Vector4 color = (uint)profile < (uint)colorsByProfile.Length && knownProfiles[profile]
                    ? colorsByProfile[profile] : ResolveColor(profile);
                Pose visualPose = identity ? item.Pose : ResolvePose(item, modifier, out scale);
                Vector3 position = visualPose.position;
                ProceduralInstance.Write(ref instances[index], position, visualPose.rotation, scale, color);
                if (position.x < minimumX) minimumX = position.x;
                if (position.y < minimumY) minimumY = position.y;
                if (position.z < minimumZ) minimumZ = position.z;
                if (position.x > maximumX) maximumX = position.x;
                if (position.y > maximumY) maximumY = position.y;
                if (position.z > maximumZ) maximumZ = position.z;
            }
            // One contiguous copy into the texture's CPU image (4 texels per instance), then one upload.
            NativeArray<ProceduralInstance> texels = _instanceTexture.GetRawTextureData<ProceduralInstance>();
            NativeArray<ProceduralInstance>.Copy(instances, texels, count);
            _instanceTexture.Apply(false, false);
            var bounds = new Bounds();
            Vector3 padding = Vector3.one * _boundsPadding;
            bounds.SetMinMax(new Vector3(minimumX, minimumY, minimumZ) - padding,
                new Vector3(maximumX, maximumY, maximumZ) + padding);
            var parameters = new RenderParams(_proceduralMaterial)
            {
                layer = _layer, worldBounds = bounds,
                shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false
            };
            Graphics.RenderMeshPrimitives(parameters, _mesh, 0, count);
            _lastProceduralFrame = Time.frameCount;
            LastDrawCalls = 1;
            _submittedProcedural = true;
            _submittedFirst = 0;
            _submittedCount = count;
        }

        private void EnsureProceduralCapacity(int count)
        {
            if (_instanceTexture != null && _instances.Length >= count) return;
            // Rows grow in powers of two; 16,384 instances need 64 rows, far inside every device's texture size limit.
            int rows = Mathf.NextPowerOfTwo(Math.Max(2, (count + InstancesPerTextureRow - 1) / InstancesPerTextureRow));
            if (rows > SystemInfo.maxTextureSize)
                throw new InvalidOperationException("Too many conveyor instances for the device's maximum texture size.");
            ConveyorObjectLifetime.DestroyOwned(_instanceTexture);
            _instanceTexture = new Texture2D(InstanceTextureWidth, rows, TextureFormat.RGBAFloat, false, true)
            {
                name = "ConveyorInstances", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp,
                anisoLevel = 0, hideFlags = HideFlags.HideAndDontSave
            };
            _instances = new ProceduralInstance[rows * InstancesPerTextureRow];
            _proceduralMaterial.SetTexture(InstancesId, _instanceTexture);
        }

        private static Material CreateProceduralMaterial(Material source)
        {
            if (!SupportsProceduralInstancing) return null;
            LocalKeyword keyword = source.shader.keywordSpace.FindKeyword(ProceduralInstancingKeyword);
            if (!keyword.isValid) return null;
            var procedural = new Material(source);
            procedural.SetKeyword(keyword, true);
            return procedural;
        }

        private Vector4 ResolveColor(int profile)
        {
            if ((uint)profile < (uint)_colorsByProfile.Length && _knownProfiles[profile]) return _colorsByProfile[profile];
            if (_palette.TryGetValue(profile, out Vector4 color)) return color;
            throw new ArgumentException("No palette entry for payload profile " + profile + ".");
        }

        private Pose ResolvePose(in ConveyorFrameItem item, IConveyorPayloadPoseModifier modifier, out Vector3 scale)
        {
            Pose visualPose = BuildVisualPose(item, out scale);
            if (modifier == null) return visualPose;
            modifier.Apply(item, ref visualPose);
            if (!ConveyorValidation.IsFinite(visualPose.position)
                || !ConveyorValidation.IsFinite(visualPose.rotation.x) || !ConveyorValidation.IsFinite(visualPose.rotation.y)
                || !ConveyorValidation.IsFinite(visualPose.rotation.z) || !ConveyorValidation.IsFinite(visualPose.rotation.w))
                throw new InvalidOperationException("Payload pose modifier returned a non-finite visual pose.");
            return visualPose;
        }

        private void Draw(int count)
        {
            _properties.SetVectorArray(ColorId, _colors);
            var parameters = new RenderParams(_material)
            {
                layer = _layer, matProps = _properties,
                shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false
            };
            Graphics.RenderMeshInstanced(parameters, _mesh, 0, _matrices, count);
            LastDrawCalls++;
        }

        private Pose BuildVisualPose(in ConveyorFrameItem item, out Vector3 scale)
        {
            uint seed = Hash(unchecked((uint)item.Payload.ConsumerKey * 747796405u ^ (uint)item.Handle.Slot * 2891336453u) ^ item.Handle.Generation);
            Jitter jitter = GetJitter(item.Handle.Slot, seed);
            Vector3 position = item.Pose.position + item.Pose.rotation * jitter.Offset;
            Quaternion rotation = item.Pose.rotation * jitter.Rotation;
            scale = jitter.Scale;
            return new Pose(position, rotation);
        }

        /// <summary>Jitter is a pure function of the seed, so a slot keeps its evaluation until a different seed arrives.</summary>
        private Jitter GetJitter(int slot, uint seed)
        {
            if (slot < 0) return CreateJitter(seed);
            if (slot >= _jitters.Length) Array.Resize(ref _jitters, Math.Max(slot + 1, _jitters.Length * 2));
            ref Jitter cached = ref _jitters[slot];
            if (!cached.Valid || cached.Seed != seed) cached = CreateJitter(seed);
            return cached;
        }

        private Jitter CreateJitter(uint seed)
        {
            float x = Unit(seed) * 2 - 1;
            float z = Unit(Hash(seed)) * 2 - 1;
            float angle = Unit(Hash(seed + 1)) * 2 - 1;
            return new Jitter
            {
                Valid = true, Seed = seed,
                Offset = new Vector3(x * _positionJitter, _height + Unit(Hash(seed + 3)) * _heightJitter, z * _positionJitter),
                Rotation = Quaternion.Euler(x * _rotationJitter, angle * _rotationJitter, z * _rotationJitter),
                Scale = _scale * (1 - _sizeVariation + Unit(Hash(seed + 2)) * 2 * _sizeVariation)
            };
        }

        /// <summary>Affine rows of TRS (same formula as Matrix4x4.TRS for unit quaternions) plus the instance color.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct ProceduralInstance
        {
            public Vector4 Row0, Row1, Row2, Color;

            public static void Write(ref ProceduralInstance instance, in Vector3 position, in Quaternion rotation,
                in Vector3 scale, in Vector4 color)
            {
                float x = rotation.x * 2, y = rotation.y * 2, z = rotation.z * 2;
                float xx = rotation.x * x, yy = rotation.y * y, zz = rotation.z * z;
                float xy = rotation.x * y, xz = rotation.x * z, yz = rotation.y * z;
                float wx = rotation.w * x, wy = rotation.w * y, wz = rotation.w * z;
                instance.Row0 = new Vector4((1 - (yy + zz)) * scale.x, (xy - wz) * scale.y, (xz + wy) * scale.z, position.x);
                instance.Row1 = new Vector4((xy + wz) * scale.x, (1 - (xx + zz)) * scale.y, (yz - wx) * scale.z, position.y);
                instance.Row2 = new Vector4((xz - wy) * scale.x, (yz + wx) * scale.y, (1 - (xx + yy)) * scale.z, position.z);
                instance.Color = color;
            }
        }

        private struct Jitter
        {
            internal bool Valid;
            internal uint Seed;
            internal Vector3 Offset;
            internal Quaternion Rotation;
            internal Vector3 Scale;
        }

        private static uint Hash(uint value)
        {
            unchecked
            {
                value ^= value >> 16; value *= 0x7feb352d;
                value ^= value >> 15; value *= 0x846ca68b;
                return value ^ (value >> 16);
            }
        }

        private static float Unit(uint value) => (value & 0xffffff) / 16777215f;
    }
}
