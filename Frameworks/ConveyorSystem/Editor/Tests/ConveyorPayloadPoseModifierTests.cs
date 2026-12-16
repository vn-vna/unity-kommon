using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Com.Scheherazade.Common.Frameworks.ConveyorSystem.Editor.Tests
{
    public sealed class ConveyorPayloadPoseModifierTests
    {
        private static readonly Vector3 Scale = new Vector3(0.12f, 0.19f, 0.23f);
        private static readonly Color DenseColor = new Color(0.2f, 0.4f, 0.6f, 1);
        private static readonly Color SparseColor = new Color(0.8f, 0.3f, 0.1f, 1);
        private const float Height = 0.07f;
        private const float PositionJitter = 0.03f;
        private const float RotationJitter = 19;
        private const float SizeVariation = 0.2f;
        private const float HeightJitter = 0.04f;
        private ConveyorWorld _world;
        private ConveyorRuntime _runtime;
        private Mesh _mesh;
        private Material _material;

        [SetUp]
        public void Setup()
        {
            if (!SystemInfo.supportsInstancing) Assert.Ignore("Palette view requires native GPU instancing support.");
            Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(
                "Assets/Plugins/Scheherazade/Frameworks/ConveyorSystem/Runtime/Shaders/ConveyorColor.shader");
            Assert.That(shader, Is.Not.Null, "Use the actual framework shader asset, not a fallback.");
            Assert.That(shader.name, Is.EqualTo("Scheherazade/Conveyor/Color"));
            _material = new Material(shader) { enableInstancing = false };
            _mesh = new Mesh { name = "Pose modifier test triangle" };
            _mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.forward };
            _mesh.triangles = new[] { 0, 2, 1 };
            _mesh.RecalculateNormals();
            _mesh.RecalculateBounds();
            _world = new ConveyorWorld(1024, 4096);
            var path = new ConveyorPath(new[]
            {
                Vector3.zero, Vector3.right * 8, new Vector3(8, 0, 8), Vector3.forward * 8
            }, Vector3.up);
            var provider = new LogicalLaneTransportProvider(1, 0.01, new[]
            {
                new LogicalPayloadProfile(0, 1), new LogicalPayloadProfile(1, 1), new LogicalPayloadProfile(5000, 1)
            });
            _runtime = _world.CreateConveyor("pose-tests", path, provider);
        }

        [TearDown]
        public void Cleanup()
        {
            if (_world != null)
            {
                while (_world.TryDequeueResult(out _)) { }
                _world.Shutdown(ConveyorShutdownDisposition.Discard);
                _world = null;
            }
            if (_mesh != null) UnityEngine.Object.DestroyImmediate(_mesh);
            if (_material != null) UnityEngine.Object.DestroyImmediate(_material);
        }

        [TestCase(0, 0, 0)]
        [TestCase(27, 71, -13)]
        public void VisualPoseMatchesOriginalLocalJitterWithoutStagingOrDrawing(float x, float y, float z)
        {
            Insert(73);
            _world.Publish();
            ConveyorFrameItem item = _runtime.Frame[0];
            item = WithPose(item, new Pose(new Vector3(3, 4, 5), Quaternion.Euler(x, y, z)));
            using var view = CreateView();
            Pose expected = OriginalVisualPose(item, out _);
            AssertPose(view.GetVisualPose(item), expected);
            AssertPose(view.GetVisualPose(item), expected);
            Assert.That(view.LastDrawCalls, Is.Zero);
            Assert.That(view.StagingPayloadBytes, Is.EqualTo(511L * 80));
            foreach (Matrix4x4 matrix in Field<Matrix4x4[]>(view, "_matrices"))
                AssertMatrix(matrix, default);
            foreach (Vector4 color in Field<Vector4[]>(view, "_colors"))
                Assert.That(color, Is.EqualTo(Vector4.zero));
        }

        [Test]
        public void SlotGenerationAndConsumerKeyPreserveOriginalSeedAndCacheSemantics()
        {
            ConveyorPayloadHandle firstHandle = Insert(73);
            Insert(73, distance: 2);
            _world.Publish();
            ConveyorFrameItem first = _runtime.Frame[0];
            ConveyorFrameItem differentSlot = WithPose(_runtime.Frame[1], first.Pose);
            using var view = CreateView();
            Pose firstPose = view.GetVisualPose(first);
            AssertPose(firstPose, OriginalVisualPose(first, out _));
            AssertPose(view.GetVisualPose(differentSlot), OriginalVisualPose(differentSlot, out _));
            Assert.That(view.GetVisualPose(differentSlot).position, Is.Not.EqualTo(firstPose.position));

            Assert.That(_world.TryRemove(firstHandle), Is.True);
            ConveyorPayloadHandle replacementHandle = Insert(73);
            _world.Publish();
            ConveyorFrameItem replacement = Find(_runtime.Frame, replacementHandle);
            Assert.That(replacementHandle.Slot, Is.EqualTo(firstHandle.Slot));
            Assert.That(replacementHandle.Generation, Is.Not.EqualTo(firstHandle.Generation));
            AssertPose(view.GetVisualPose(replacement), OriginalVisualPose(replacement, out _));
            Assert.That(view.GetVisualPose(replacement).position, Is.Not.EqualTo(firstPose.position));

            var changedKey = new ConveyorFrameItem(
                new ConveyorTransportState(first.Handle, first.Pose, first.Channel, first.Distance),
                new ConveyorPayloadDescriptor(74, first.Payload.ProfileId));
            AssertPose(view.GetVisualPose(changedKey), OriginalVisualPose(changedKey, out _));
            Assert.That(view.GetVisualPose(changedKey).position, Is.Not.EqualTo(firstPose.position));
            AssertPose(view.GetVisualPose(first), firstPose, "Revisiting a cached slot must restore its original seed.");
        }

        [Test]
        public void ConsumerKeyHighBitsKeepTheExistingLow32BitSeedPolicy()
        {
            Insert(73);
            _world.Publish();
            ConveyorFrameItem first = _runtime.Frame[0];
            var highBits = new ConveyorFrameItem(
                new ConveyorTransportState(first.Handle, first.Pose, first.Channel, first.Distance),
                new ConveyorPayloadDescriptor(73 + (1L << 32), first.Payload.ProfileId));
            using var view = CreateView();
            AssertPose(view.GetVisualPose(highBits), view.GetVisualPose(first));
        }

        [Test]
        public void NewWorldKeepsOriginalSeedPolicyButModifierReceivesCompleteNewHandle()
        {
            Insert(73);
            _world.Publish();
            ConveyorFrameItem first = _runtime.Frame[0];
            var otherWorld = new ConveyorWorld(8, 64);
            try
            {
                ConveyorRuntime otherRuntime = otherWorld.CreateConveyor("other", _runtime.Path, new LogicalLaneTransportProvider());
                Assert.That(otherWorld.TryInsertAt(otherRuntime, first.Payload, 0, first.Distance, out _),
                    Is.EqualTo(ConveyorAdmissionStatus.Accepted));
                otherWorld.Publish();
                ConveyorFrameItem other = otherRuntime.Frame[0];
                Assert.That(other.Handle.Slot, Is.EqualTo(first.Handle.Slot));
                Assert.That(other.Handle.Generation, Is.EqualTo(first.Handle.Generation));
                Assert.That(other.Handle.WorldId, Is.Not.EqualTo(first.Handle.WorldId));
                using var view = CreateView();
                AssertPose(view.GetVisualPose(other), view.GetVisualPose(first), "WorldId was never part of baseline visual jitter.");
                var modifier = new RecordingModifier();
                view.Render(_runtime.Frame, modifier);
                view.Render(otherRuntime.Frame, modifier);
                Assert.That(modifier.Items.Count, Is.EqualTo(2));
                AssertItem(modifier.Items[0], first);
                AssertItem(modifier.Items[1], other);
            }
            finally
            {
                while (otherWorld.TryDequeueResult(out _)) { }
                otherWorld.Shutdown(ConveyorShutdownDisposition.Discard);
            }
        }

        [Test]
        public void VisualPoseFollowsCurrentItemPoseRatherThanCachingAPublishedFrame()
        {
            Insert(73);
            _world.Publish();
            ConveyorFrameItem first = _runtime.Frame[0];
            using var view = CreateView();
            Pose firstPose = view.GetVisualPose(first);
            _world.Tick(0.25);
            ConveyorFrameItem moved = _runtime.Frame[0];
            Assert.That(moved.Handle, Is.EqualTo(first.Handle));
            Assert.That(moved.Distance, Is.GreaterThan(first.Distance));
            AssertPose(view.GetVisualPose(moved), OriginalVisualPose(moved, out _));
            Assert.That(view.GetVisualPose(moved).position, Is.Not.EqualTo(firstPose.position));
            AssertPose(view.GetVisualPose(first), firstPose);
        }

        [Test]
        public void LegacyNullAndNoOpRenderMatchOriginalMatricesPaletteAndScale()
        {
            Insert(73, distance: 1);
            Insert(91, 5000, 2);
            Insert(109, distance: 3);
            _world.Publish();
            ConveyorTransportFrame frame = _runtime.Frame;
            using var view = CreateView();
            view.Render(frame);
            Matrix4x4[] baselineMatrices = (Matrix4x4[])Field<Matrix4x4[]>(view, "_matrices").Clone();
            Vector4[] baselineColors = (Vector4[])Field<Vector4[]>(view, "_colors").Clone();
            Assert.That(view.LastDrawCalls, Is.EqualTo(1));
            for (int index = 0; index < frame.Count; index++)
            {
                Pose expected = OriginalVisualPose(frame[index], out Vector3 scale);
                AssertMatrix(baselineMatrices[index], Matrix4x4.TRS(expected.position, expected.rotation, scale));
                Assert.That(baselineColors[index], Is.EqualTo((Vector4)(index == 1 ? SparseColor : DenseColor)));
            }
            view.Render(frame, null);
            AssertStaging(view, baselineMatrices, baselineColors);
            var modifier = new RecordingModifier();
            view.Render(frame, modifier);
            AssertStaging(view, baselineMatrices, baselineColors);
            Assert.That(modifier.Items.Count, Is.EqualTo(frame.Count));
            Assert.That(view.LastDrawCalls, Is.EqualTo(1));
            for (int index = 0; index < frame.Count; index++)
            {
                AssertItem(modifier.Items[index], frame[index]);
                AssertPose(modifier.BasePoses[index], view.GetVisualPose(frame[index]));
            }
        }

        [Test]
        public void ModifierRunsOnceAfterJitterAndOffsetsOnlyCopiedVisualPose()
        {
            ConveyorPayloadHandle firstHandle = Insert(73);
            Insert(91, 5000, 2);
            _world.Publish();
            ConveyorTransportFrame frame = _runtime.Frame;
            var original = new ConveyorFrameItem[frame.Count];
            frame.CopyTo(original);
            Assert.That(_world.TryGetState(firstHandle, out ConveyorTransportState originalState), Is.True);
            long accepted = _world.AcceptedCount;
            int resultCount = _world.ResultCount;
            using var view = CreateView();
            var modifier = new RecordingModifier
            {
                Modify = true, Offset = new Vector3(0.3f, 0.4f, -0.2f), Rotation = Quaternion.Euler(10, 20, 30)
            };
            view.Render(frame, modifier);
            Assert.That(modifier.Items.Count, Is.EqualTo(original.Length));
            for (int index = 0; index < original.Length; index++)
            {
                AssertItem(modifier.Items[index], original[index]);
                Assert.That(modifier.Items[index].Handle.WorldId, Is.EqualTo(_world.Id));
                Pose baseline = OriginalVisualPose(original[index], out Vector3 scale);
                AssertPose(modifier.BasePoses[index], baseline);
                AssertMatrix(Field<Matrix4x4[]>(view, "_matrices")[index],
                    Matrix4x4.TRS(baseline.position + modifier.Offset, baseline.rotation * modifier.Rotation, scale));
                AssertPose(view.GetVisualPose(original[index]), baseline, "Modifier output must not pollute cached jitter.");
                AssertItem(frame[index], original[index]);
                Assert.That(_world.TryGetPayload(original[index].Handle, out ConveyorPayloadDescriptor payload, out ConveyorRuntime owner), Is.True);
                Assert.That(payload.ConsumerKey, Is.EqualTo(original[index].Payload.ConsumerKey));
                Assert.That(payload.ProfileId, Is.EqualTo(original[index].Payload.ProfileId));
                Assert.That(owner, Is.SameAs(_runtime));
            }
            Assert.That(_world.TryGetState(firstHandle, out ConveyorTransportState currentState), Is.True);
            AssertPose(currentState.Pose, originalState.Pose);
            Assert.That(currentState.Distance, Is.EqualTo(originalState.Distance));
            Assert.That(currentState.Channel, Is.EqualTo(originalState.Channel));
            Assert.That(_world.Count, Is.EqualTo(original.Length));
            Assert.That(_world.AcceptedCount, Is.EqualTo(accepted));
            Assert.That(_world.ResultCount, Is.EqualTo(resultCount));
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(511)]
        [TestCase(512)]
        [TestCase(1022)]
        [TestCase(1023)]
        public void ModifierKeeps511BatchBoundaryAndVisitsEachLiveItem(int count)
        {
            for (int index = 0; index < count; index++) Insert(index + 1, distance: 0.1 + index * 0.02);
            _world.Publish();
            ConveyorTransportFrame frame = _runtime.Frame;
            using var view = CreateView();
            var modifier = new RecordingModifier();
            view.Render(frame, modifier);
            Assert.That(view.LastDrawCalls, Is.EqualTo((count + 510) / 511));
            Assert.That(view.StagingPayloadBytes, Is.EqualTo(511L * 80));
            Assert.That(modifier.Items.Count, Is.EqualTo(count));
            int retainedCount = count == 0 ? 0 : (count - 1) % 511 + 1;
            for (int index = 0; index < count; index++)
            {
                AssertItem(modifier.Items[index], frame[index]);
                AssertPose(modifier.BasePoses[index], view.GetVisualPose(frame[index]));
                Assert.That(view.TryGetSubmittedMatrix(index, out _), Is.EqualTo(index >= count - retainedCount));
            }
        }

        [Test]
        public void OwnedSubsetPreservesSourcePayloadsAcrossFullSparseAndEmptySubmissions()
        {
            const int total = 520;
            var indices = new int[total];
            for (int index = 0; index < total; index++)
            {
                Insert(index + 1, index % 2 == 0 ? 0 : 5000, 0.1 + index * 0.02);
                indices[index] = index;
            }
            _world.Publish();
            ConveyorTransportFrame frame = _runtime.Frame.OwnedSnapshot();
            _world.Publish(); // Exercise an owned frame after the original borrow expires.
            using var view = CreateView();
            Assert.That(Field<int[]>(view, "_submittedSourceIndices"), Is.Empty);
            view.RenderSubset(frame, indices, 0, null);
            Assert.That(Field<int[]>(view, "_submittedSourceIndices"), Is.Empty);
            var modifier = new RecordingModifier
            {
                Modify = true, Offset = new Vector3(0.3f, 0.4f, -0.2f), Rotation = Quaternion.Euler(10, 20, 30)
            };

            view.Render(frame, modifier);
            long baselineBytes = view.StagingPayloadBytes;
            Assert.That(baselineBytes, Is.EqualTo(511L * 80));
            Assert.That(Field<int[]>(view, "_submittedSourceIndices"), Is.Empty);
            var baselineMatrices = (Matrix4x4[])Field<Matrix4x4[]>(view, "_matrices").Clone();
            var baselineColors = (Vector4[])Field<Vector4[]>(view, "_colors").Clone();
            modifier.Items.Clear();
            modifier.BasePoses.Clear();
            view.RenderSubset(frame, indices, total, modifier);
            Assert.That(view.LastDrawCalls, Is.EqualTo(2));
            int[] mapping = Field<int[]>(view, "_submittedSourceIndices");
            Assert.That(mapping.Length, Is.GreaterThanOrEqualTo(total - 511).And.LessThan(511));
            Assert.That(view.StagingPayloadBytes, Is.EqualTo(baselineBytes + mapping.LongLength * sizeof(int)));
            AssertStaging(view, baselineMatrices, baselineColors);
            Assert.That(modifier.Items.Count, Is.EqualTo(total));
            for (int index = 0; index < total; index++) AssertItem(modifier.Items[index], frame[index]);
            Assert.That(view.TryGetSubmittedMatrix(510, out _), Is.False, "Only the final batch is retained.");
            Assert.That(view.TryGetSubmittedMatrix(511, out _), Is.True);

            modifier.Items.Clear();
            modifier.BasePoses.Clear();
            indices[0] = 7;
            indices[1] = 512;
            indices[2] = 519;
            view.RenderSubset(frame, indices, 3, modifier);
            Assert.That(view.LastDrawCalls, Is.EqualTo(1));
            Assert.That(Field<int[]>(view, "_submittedSourceIndices"), Is.SameAs(mapping));
            Assert.That(modifier.Items.Count, Is.EqualTo(3));
            Assert.That(view.TryGetSubmittedMatrix(511, out _), Is.False);
            int first = indices[0];
            indices[0] = -1; // Reusing caller storage must not invalidate submission readback.
            for (int ordinal = 0; ordinal < 3; ordinal++)
            {
                int source = ordinal == 0 ? first : indices[ordinal];
                ConveyorFrameItem item = frame[source];
                Pose original = OriginalVisualPose(item, out Vector3 scale);
                AssertItem(modifier.Items[ordinal], item);
                AssertPose(modifier.BasePoses[ordinal], original);
                Assert.That(view.TryGetSubmittedMatrix(source, out Matrix4x4 matrix), Is.True);
                AssertMatrix(matrix, Matrix4x4.TRS(original.position + modifier.Offset, original.rotation * modifier.Rotation, scale));
                Assert.That(Field<Vector4[]>(view, "_colors")[ordinal],
                    Is.EqualTo((Vector4)(item.Payload.ProfileId == 0 ? DenseColor : SparseColor)));
            }

            view.RenderSubset(frame, null, 0, modifier);
            Assert.That(view.LastDrawCalls, Is.Zero);
            Assert.That(view.TryGetSubmittedMatrix(first, out _), Is.False);
            Assert.That(view.TryGetSubmittedMatrix(519, out _), Is.False);
            Assert.That(modifier.Items.Count, Is.EqualTo(3));
            Assert.That(view.StagingPayloadBytes, Is.EqualTo(baselineBytes + mapping.LongLength * sizeof(int)));
        }

        [Test]
        public void OwnedSparseSubsetUsesProceduralPathAndDoesNotReuseStaleSubmission()
        {
            if (!PaletteInstancedPayloadView.SupportsProceduralInstancing)
                Assert.Ignore("Procedural instancing is unavailable.");
            Shader shader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/__Project/Shaders/SandConveyor/SandGrain.shader");
            if (shader == null) Assert.Ignore("The game grain shader is not installed in this project.");
            for (int index = 0; index < 520; index++)
                Insert(index + 1, index % 2 == 0 ? 0 : 5000, 0.1 + index * 0.02);
            _world.Publish();
            ConveyorTransportFrame frame = _runtime.Frame.OwnedSnapshot();
            UnityEngine.Object.DestroyImmediate(_material);
            _material = new Material(shader);
            using var view = CreateView();
            Assert.That(view.UsesProceduralInstancing, Is.True);
            var indices = new[] { 512, 519 };
            var modifier = new RecordingModifier { Modify = true, Offset = Vector3.up };

            view.RenderSubset(frame, indices, indices.Length, modifier);
            Assert.That(Field<bool>(view, "_submittedProcedural"), Is.True);
            Assert.That(view.LastDrawCalls, Is.EqualTo(1));
            Assert.That(modifier.Items.Count, Is.EqualTo(indices.Length));
            Array staged = Field<Array>(view, "_instances");
            Assert.That(view.StagingPayloadBytes, Is.EqualTo(511L * 80 + staged.LongLength * 64
                + Field<int[]>(view, "_submittedSourceIndices").LongLength * sizeof(int)));
            for (int ordinal = 0; ordinal < indices.Length; ordinal++)
            {
                int source = indices[ordinal];
                ConveyorFrameItem item = frame[source];
                Pose pose = OriginalVisualPose(item, out Vector3 scale);
                AssertItem(modifier.Items[ordinal], item);
                Assert.That(view.TryGetSubmittedMatrix(source, out Matrix4x4 matrix), Is.True);
                Matrix4x4 expected = Matrix4x4.TRS(pose.position + Vector3.up, pose.rotation, scale);
                for (int component = 0; component < 16; component++)
                    Assert.That(matrix[component], Is.EqualTo(expected[component]).Within(0.00001f));
                object instance = staged.GetValue(ordinal);
                Assert.That(instance.GetType().GetField("Color").GetValue(instance),
                    Is.EqualTo((Vector4)(item.Payload.ProfileId == 0 ? DenseColor : SparseColor)));
            }
            Assert.That(view.TryGetSubmittedMatrix(511, out _), Is.False);
            view.RenderSubset(frame, indices, 0, modifier);
            Assert.That(view.LastDrawCalls, Is.Zero);
            Assert.That(view.TryGetSubmittedMatrix(512, out _), Is.False);

            view.RenderSubset(frame, indices, 1, modifier);
            Assert.That(Field<bool>(view, "_submittedProcedural"), Is.False,
                "An empty subset must not permit overwriting the texture from a previous draw in this frame.");
            Assert.That(view.TryGetSubmittedMatrix(512, out _), Is.True);
            Assert.That(view.TryGetSubmittedMatrix(519, out _), Is.False);
        }

        [Test]
        public void UnknownProfileStillRejectsBeforeCallingModifier()
        {
            Insert(73, 1);
            _world.Publish();
            using var view = CreateView();
            var modifier = new RecordingModifier();
            ArgumentException error = Assert.Throws<ArgumentException>(() => view.Render(_runtime.Frame, modifier));
            Assert.That(error.Message, Does.Contain("No palette entry"));
            Assert.That(modifier.Items.Count, Is.Zero);
            Assert.That(view.LastDrawCalls, Is.Zero);
        }

        [TestCase(0, float.NaN)]
        [TestCase(1, float.PositiveInfinity)]
        [TestCase(2, float.NegativeInfinity)]
        [TestCase(3, float.NaN)]
        [TestCase(4, float.PositiveInfinity)]
        [TestCase(5, float.NegativeInfinity)]
        [TestCase(6, float.NaN)]
        public void NonFiniteModifierPoseRejectsBeforeMatrixSubmission(int component, float value)
        {
            ConveyorPayloadHandle handle = Insert(73);
            _world.Publish();
            ConveyorFrameItem item = _runtime.Frame[0];
            using var view = CreateView();
            var modifier = new NonFiniteModifier(component, value);
            InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => view.Render(_runtime.Frame, modifier));
            Assert.That(error.Message, Does.Contain("non-finite visual pose"));
            Assert.That(modifier.Calls, Is.EqualTo(1));
            Assert.That(view.LastDrawCalls, Is.Zero);
            AssertMatrix(Field<Matrix4x4[]>(view, "_matrices")[0], default);
            Assert.That(_world.TryGetPayload(handle, out _, out _), Is.True);
            AssertPose(view.GetVisualPose(item), OriginalVisualPose(item, out _));
        }

        [Test]
        public void ModifierFailurePropagatesWithoutChangingCargoOrDisposingModifier()
        {
            ConveyorPayloadHandle handle = Insert(73);
            _world.Publish();
            using var view = CreateView();
            var modifier = new ThrowingModifier();
            Assert.That(Assert.Throws<InvalidOperationException>(() => view.Render(_runtime.Frame, modifier)), Is.SameAs(modifier.Error));
            Assert.That(modifier.Calls, Is.EqualTo(1));
            Assert.That(modifier.Disposed, Is.False);
            Assert.That(view.LastDrawCalls, Is.Zero);
            AssertMatrix(Field<Matrix4x4[]>(view, "_matrices")[0], default);
            Assert.That(_world.TryGetPayload(handle, out _, out _), Is.True);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ExpiredFramesRejectBeforeModifierForBothEntryPoints(bool legacy)
        {
            Insert(73);
            _world.Publish();
            ConveyorTransportFrame expired = _runtime.Frame;
            _world.Publish();
            using var view = CreateView();
            var modifier = new RecordingModifier();
            Assert.Throws<InvalidOperationException>(() =>
            {
                if (legacy) view.Render(expired);
                else view.Render(expired, modifier);
            });
            Assert.That(modifier.Items.Count, Is.Zero);
            Assert.That(view.LastDrawCalls, Is.Zero);
        }

        [Test]
        public void DefaultFrameRejectsBeforeCallingModifier()
        {
            using var view = CreateView();
            var modifier = new RecordingModifier();
            Assert.Throws<InvalidOperationException>(() => view.Render(default, modifier));
            Assert.That(modifier.Items.Count, Is.Zero);
            Assert.That(view.LastDrawCalls, Is.Zero);
        }

        [Test]
        public void DisposedWorldExpiresFrameButCopiedItemRemainsQueryable()
        {
            Insert(73);
            _world.Publish();
            ConveyorTransportFrame expired = _runtime.Frame;
            ConveyorFrameItem copied = expired[0];
            using var view = CreateView();
            Pose expected = view.GetVisualPose(copied);
            while (_world.TryDequeueResult(out _)) { }
            _world.Shutdown(ConveyorShutdownDisposition.Discard);
            Assert.Throws<InvalidOperationException>(() => view.Render(expired));
            Assert.Throws<InvalidOperationException>(() => view.Render(expired, new RecordingModifier()));
            AssertPose(view.GetVisualPose(copied), expected);
        }

        [Test]
        public void DisposalRejectsQueryAndBothRenderOverloadsWithoutOwningModifierOrInputs()
        {
            Insert(73);
            _world.Publish();
            ConveyorTransportFrame frame = _runtime.Frame;
            ConveyorFrameItem item = frame[0];
            using var view = CreateView();
            Material ownedMaterial = Field<Material>(view, "_material");
            var modifier = new RecordingModifier();
            view.Render(frame, modifier);
            Assert.That(ownedMaterial, Is.Not.SameAs(_material));
            Assert.That(ownedMaterial.enableInstancing, Is.True);
            view.Dispose();
            view.Dispose();
            Assert.That(ownedMaterial == null, Is.True);
            Assert.Throws<ObjectDisposedException>(() => view.GetVisualPose(item));
            Assert.Throws<ObjectDisposedException>(() => view.Render(frame));
            Assert.Throws<ObjectDisposedException>(() => view.Render(frame, modifier));
            Assert.That(modifier.Items.Count, Is.EqualTo(1));
            Assert.That(modifier.Disposed, Is.False);
            Assert.That(_mesh != null && _material != null, Is.True);
            Assert.That(_material.enableInstancing, Is.False);
            modifier.Dispose();
            Assert.That(modifier.Disposed, Is.True);
        }

        private PaletteInstancedPayloadView CreateView()
            => new PaletteInstancedPayloadView(_mesh, _material, new[]
            {
                new ConveyorPaletteEntry(0, DenseColor), new ConveyorPaletteEntry(5000, SparseColor)
            }, Scale, Height, PositionJitter, RotationJitter, 3, SizeVariation, HeightJitter);

        private ConveyorPayloadHandle Insert(long key, int profile = 0, double distance = 1)
        {
            Assert.That(_world.TryInsertAt(_runtime, new ConveyorPayloadDescriptor(key, profile), 0, distance,
                out ConveyorPayloadHandle handle), Is.EqualTo(ConveyorAdmissionStatus.Accepted));
            return handle;
        }

        private static ConveyorFrameItem Find(in ConveyorTransportFrame frame, ConveyorPayloadHandle handle)
        {
            for (int index = 0; index < frame.Count; index++)
                if (frame[index].Handle == handle) return frame[index];
            throw new AssertionException("Expected a published live handle.");
        }

        private static ConveyorFrameItem WithPose(in ConveyorFrameItem item, Pose pose)
            => new ConveyorFrameItem(new ConveyorTransportState(item.Handle, pose, item.Channel, item.Distance), item.Payload);

        // Independent copy of the pre-seam math protects null-path compatibility, including multiplication order.
        private static Pose OriginalVisualPose(in ConveyorFrameItem item, out Vector3 scale)
        {
            uint seed = Hash(unchecked((uint)item.Payload.ConsumerKey * 747796405u ^ (uint)item.Handle.Slot * 2891336453u) ^ item.Handle.Generation);
            float x = Unit(seed) * 2 - 1;
            float z = Unit(Hash(seed)) * 2 - 1;
            float angle = Unit(Hash(seed + 1)) * 2 - 1;
            Vector3 offset = new Vector3(x * PositionJitter, Height + Unit(Hash(seed + 3)) * HeightJitter, z * PositionJitter);
            Quaternion rotation = Quaternion.Euler(x * RotationJitter, angle * RotationJitter, z * RotationJitter);
            scale = Scale * (1 - SizeVariation + Unit(Hash(seed + 2)) * 2 * SizeVariation);
            return new Pose(item.Pose.position + item.Pose.rotation * offset, item.Pose.rotation * rotation);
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

        private static T Field<T>(PaletteInstancedPayloadView view, string name)
        {
            FieldInfo field = typeof(PaletteInstancedPayloadView).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, "Existing renderer staging field " + name);
            return (T)field.GetValue(view);
        }

        private static void AssertStaging(PaletteInstancedPayloadView view, Matrix4x4[] matrices, Vector4[] colors)
        {
            Matrix4x4[] currentMatrices = Field<Matrix4x4[]>(view, "_matrices");
            Vector4[] currentColors = Field<Vector4[]>(view, "_colors");
            for (int index = 0; index < matrices.Length; index++) AssertMatrix(currentMatrices[index], matrices[index]);
            CollectionAssert.AreEqual(colors, currentColors);
        }

        private static void AssertPose(Pose actual, Pose expected, string message = null)
        {
            Assert.That(actual.position, Is.EqualTo(expected.position), message);
            Assert.That(actual.rotation, Is.EqualTo(expected.rotation), message);
        }

        private static void AssertMatrix(Matrix4x4 actual, Matrix4x4 expected)
        {
            for (int row = 0; row < 4; row++)
                for (int column = 0; column < 4; column++)
                    Assert.That(actual[row, column], Is.EqualTo(expected[row, column]), "TRS component " + row + "," + column);
        }

        private static void AssertItem(ConveyorFrameItem actual, ConveyorFrameItem expected)
        {
            Assert.That(actual.Handle, Is.EqualTo(expected.Handle));
            Assert.That(actual.Payload.ConsumerKey, Is.EqualTo(expected.Payload.ConsumerKey));
            Assert.That(actual.Payload.ProfileId, Is.EqualTo(expected.Payload.ProfileId));
            AssertPose(actual.Pose, expected.Pose);
            Assert.That(actual.Channel, Is.EqualTo(expected.Channel));
            Assert.That(actual.Distance, Is.EqualTo(expected.Distance));
        }

        private sealed class RecordingModifier : IConveyorPayloadPoseModifier, IDisposable
        {
            internal readonly List<ConveyorFrameItem> Items = new List<ConveyorFrameItem>();
            internal readonly List<Pose> BasePoses = new List<Pose>();
            internal bool Modify;
            internal Vector3 Offset;
            internal Quaternion Rotation = Quaternion.identity;
            internal bool Disposed;

            public void Apply(in ConveyorFrameItem item, ref Pose visualPose)
            {
                Items.Add(item);
                BasePoses.Add(visualPose);
                if (!Modify) return;
                visualPose.position += Offset;
                visualPose.rotation *= Rotation;
            }

            public void Dispose() { Disposed = true; }
        }

        private sealed class NonFiniteModifier : IConveyorPayloadPoseModifier
        {
            private readonly int _component;
            private readonly float _value;
            internal int Calls;
            internal NonFiniteModifier(int component, float value) { _component = component; _value = value; }

            public void Apply(in ConveyorFrameItem item, ref Pose visualPose)
            {
                Calls++;
                switch (_component)
                {
                    case 0: visualPose.position.x = _value; break;
                    case 1: visualPose.position.y = _value; break;
                    case 2: visualPose.position.z = _value; break;
                    case 3: visualPose.rotation.x = _value; break;
                    case 4: visualPose.rotation.y = _value; break;
                    case 5: visualPose.rotation.z = _value; break;
                    case 6: visualPose.rotation.w = _value; break;
                }
            }
        }

        private sealed class ThrowingModifier : IConveyorPayloadPoseModifier, IDisposable
        {
            internal readonly InvalidOperationException Error = new InvalidOperationException("Deliberate modifier failure.");
            internal int Calls;
            internal bool Disposed;
            public void Apply(in ConveyorFrameItem item, ref Pose visualPose) { Calls++; throw Error; }
            public void Dispose() { Disposed = true; }
        }
    }
}
