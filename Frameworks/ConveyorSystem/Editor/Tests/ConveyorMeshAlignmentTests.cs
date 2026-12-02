using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Com.Scheherazade.Common.Frameworks.ConveyorSystem.Editor.Tests
{
    public sealed class ConveyorMeshAlignmentTests
    {
        private const float Width = 0.65f;
        private const float Depth = 0.16f;
        private const float Tolerance = 0.0001f;
        private readonly List<Mesh> _meshes = new List<Mesh>();

        [TearDown]
        public void Cleanup()
        {
            foreach (Mesh mesh in _meshes) UnityEngine.Object.DestroyImmediate(mesh);
            _meshes.Clear();
        }

        [TestCaseSource(nameof(PathCases))]
        public void DeckPreservesWidthAndDepthOnEverySegment(string shape, bool reverse, bool transformed)
        {
            ConveyorPath path = CreatePath(shape, reverse, transformed);
            Matrix4x4 worldToLocal = GeometryTransform(transformed);
            Matrix4x4 localToWorld = worldToLocal.inverse;
            Mesh mesh = Own(ConveyorMeshBuilder.Build(path, Width, Depth, worldToLocal));
            Vector3[] vertices = mesh.vertices;

            Assert.That(mesh.vertexCount, Is.EqualTo(path.PointCount * 16));
            Assert.That(mesh.GetIndexCount(0), Is.EqualTo(path.PointCount * 24));
            Assert.That(mesh.normals.Length, Is.EqualTo(vertices.Length));
            Assert.That(mesh.uv.Length, Is.EqualTo(vertices.Length));
            for (int edge = 0; edge < path.PointCount; edge++)
            {
                Vector3 a = path.GetPoint(edge);
                Vector3 b = path.GetPoint((edge + 1) % path.PointCount);
                Vector3 right = Vector3.Cross(path.Up, (b - a).normalized).normalized;
                int first = edge * 16;
                AssertOffset(localToWorld.MultiplyPoint3x4(vertices[first]), a, right, path.Up, -Width * 0.5f, 0);
                AssertOffset(localToWorld.MultiplyPoint3x4(vertices[first + 1]), b, right, path.Up, -Width * 0.5f, 0);
                AssertOffset(localToWorld.MultiplyPoint3x4(vertices[first + 2]), b, right, path.Up, Width * 0.5f, 0);
                AssertOffset(localToWorld.MultiplyPoint3x4(vertices[first + 3]), a, right, path.Up, Width * 0.5f, 0);
                AssertOffset(localToWorld.MultiplyPoint3x4(vertices[first + 12]), a, right, path.Up, -Width * 0.5f, -Depth);
                AssertOffset(localToWorld.MultiplyPoint3x4(vertices[first + 13]), a, right, path.Up, Width * 0.5f, -Depth);
                AssertOffset(localToWorld.MultiplyPoint3x4(vertices[first + 14]), b, right, path.Up, Width * 0.5f, -Depth);
                AssertOffset(localToWorld.MultiplyPoint3x4(vertices[first + 15]), b, right, path.Up, -Width * 0.5f, -Depth);
            }
        }

        [TestCaseSource(nameof(PathCases))]
        public void RimPreservesSignedOffsetAndFullRadiusForBothAdjacentSegments(string shape, bool reverse, bool transformed)
        {
            const int sides = 12;
            const float radius = 0.075f;
            const float height = 0.15f;
            ConveyorPath path = CreatePath(shape, reverse, transformed);
            Matrix4x4 worldToLocal = GeometryTransform(transformed);
            Matrix4x4 localToWorld = worldToLocal.inverse;
            foreach (float offset in new[] { -Width * 0.5f, 0, Width * 0.5f })
            {
                Mesh mesh = Own(ConveyorRimMeshBuilder.Build(path, offset, height, radius, worldToLocal, sides));
                Vector3[] vertices = mesh.vertices;
                Assert.That(mesh.vertexCount, Is.EqualTo(path.PointCount * sides));
                Assert.That(mesh.GetIndexCount(0), Is.EqualTo(path.PointCount * sides * 6));
                for (int point = 0; point < path.PointCount; point++)
                {
                    Vector3 origin = path.GetPoint(point);
                    Vector3 incoming = (origin - path.GetPoint((point + path.PointCount - 1) % path.PointCount)).normalized;
                    Vector3 outgoing = (path.GetPoint((point + 1) % path.PointCount) - origin).normalized;
                    Vector3 incomingRight = Vector3.Cross(path.Up, incoming).normalized;
                    Vector3 outgoingRight = Vector3.Cross(path.Up, outgoing).normalized;
                    for (int side = 0; side < sides; side++)
                    {
                        float angle = side * Mathf.PI * 2 / sides;
                        float lateral = offset + radius * Mathf.Cos(angle);
                        float vertical = height + radius * Mathf.Sin(angle);
                        Vector3 position = localToWorld.MultiplyPoint3x4(vertices[point * sides + side]);
                        AssertOffset(position, origin, incomingRight, path.Up, lateral, vertical);
                        AssertOffset(position, origin, outgoingRight, path.Up, lateral, vertical);
                    }
                }
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ActualTransportLaneCentersFitTheRawRectangleDeck(bool indexed)
        {
            const int channels = 12;
            ConveyorPath path = CreatePath("rectangle", false, false);
            Mesh deck = Own(ConveyorMeshBuilder.Build(path, Width, Depth, Matrix4x4.identity));
            Vector3[] vertices = deck.vertices;
            float minZ = Mathf.Min(vertices[0].z, vertices[3].z);
            float maxZ = Mathf.Max(vertices[0].z, vertices[3].z);
            using var world = new ConveyorWorld(channels);
            ConveyorRuntime belt = world.CreateConveyor(
                "alignment", path, new LogicalLaneTransportProvider(indexedAdmission: indexed), channels, Width
            );
            for (int channel = 0; channel < channels; channel++)
            {
                Assert.That(
                    world.TryInsertAt(belt, new ConveyorPayloadDescriptor(channel), channel, 2, out var handle),
                    Is.EqualTo(ConveyorAdmissionStatus.Accepted)
                );
                Assert.That(world.TryGetState(handle, out var state), Is.True);
                Assert.That(state.Pose.position.z, Is.InRange(minZ, maxZ), $"Lane {channel} lies outside the generated deck.");
                Assert.That(world.TryRemove(handle), Is.True);
                while (world.TryDequeueResult(out _)) { }
            }
        }

        [TestCase(0)]
        [TestCase(0.001f)]
        public void BothBuildersRejectReversingJoinsWithThePathPoint(float lateralSeparation)
        {
            var path = new ConveyorPath(new[]
            {
                Vector3.zero, Vector3.right * 4,
                new Vector3(2, 0, lateralSeparation), Vector3.forward * 4
            }, Vector3.up);
            ArgumentException deck = Assert.Throws<ArgumentException>(
                () => Own(ConveyorMeshBuilder.Build(path, Width, Depth, Matrix4x4.identity))
            );
            ArgumentException rim = Assert.Throws<ArgumentException>(
                () => Own(ConveyorRimMeshBuilder.Build(path, Width * 0.5f, 0.15f, 0.075f, Matrix4x4.identity))
            );
            Assert.That(deck.Message, Does.Contain("path point 1"));
            Assert.That(rim.Message, Is.EqualTo(deck.Message));
        }

        private static IEnumerable<TestCaseData> PathCases()
        {
            foreach (string shape in new[] { "rectangle", "rounded", "concave", "collinear", "sloped", "acute" })
            {
                foreach (bool reverse in new[] { false, true })
                {
                    foreach (bool transformed in new[] { false, true })
                    {
                        yield return new TestCaseData(shape, reverse, transformed);
                    }
                }
            }
        }

        private static ConveyorPath CreatePath(string shape, bool reverse, bool transformed)
        {
            Vector3[] points = { Vector3.zero, Vector3.right * 4, new Vector3(4, 0, 4), Vector3.forward * 4 };
            switch (shape)
            {
                case "rounded":
                    ConveyorPath rounded = new RoundedPolylinePathProvider().Bake(
                        new ConveyorDefinitionSnapshot(points), Matrix4x4.identity
                    );
                    points = new Vector3[rounded.PointCount];
                    for (int index = 0; index < points.Length; index++) points[index] = rounded.GetPoint(index);
                    break;
                case "concave":
                    points = new[]
                    {
                        Vector3.zero, new Vector3(6, 0, 0), new Vector3(6, 0, 2), new Vector3(2, 0, 2),
                        new Vector3(2, 0, 4), new Vector3(6, 0, 4), new Vector3(6, 0, 6), new Vector3(0, 0, 6)
                    };
                    break;
                case "collinear":
                    points = new[]
                    {
                        Vector3.zero, Vector3.right * 2, Vector3.right * 4,
                        new Vector3(4, 0, 4), Vector3.forward * 4, Vector3.forward * 2
                    };
                    break;
                case "sloped":
                    points = new[] { Vector3.zero, new Vector3(4, 1, 0), new Vector3(4, 2, 4), new Vector3(0, -0.5f, 4) };
                    break;
                case "acute":
                    points = new[] { Vector3.zero, Vector3.right * 6, new Vector3(3, 0, 2) };
                    break;
            }
            if (reverse) Array.Reverse(points);
            Quaternion rotation = transformed ? Quaternion.Euler(31, 42, 17) : Quaternion.identity;
            Vector3 translation = transformed ? new Vector3(8, -3, 4) : Vector3.zero;
            for (int index = 0; index < points.Length; index++) points[index] = translation + rotation * points[index];
            return new ConveyorPath(points, rotation * Vector3.up);
        }

        private static Matrix4x4 GeometryTransform(bool transformed)
            => transformed
                ? Matrix4x4.TRS(new Vector3(-2, 3, 5), Quaternion.Euler(20, -15, 11), new Vector3(1.5f, 0.75f, 2.25f)).inverse
                : Matrix4x4.identity;

        private static void AssertOffset(Vector3 position, Vector3 origin, Vector3 right, Vector3 up, float lateral, float height)
        {
            Vector3 offset = position - origin;
            Assert.That(Vector3.Dot(offset, right), Is.EqualTo(lateral).Within(Tolerance));
            Assert.That(Vector3.Dot(offset, up), Is.EqualTo(height).Within(Tolerance));
        }

        private Mesh Own(Mesh mesh)
        {
            _meshes.Add(mesh);
            return mesh;
        }
    }
}
