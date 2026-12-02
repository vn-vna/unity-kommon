#if !PLA_CREATIVE_BUILD
using System;
using System.Collections.Generic;
using Com.Scheherazade.Common.Frameworks.GridSystem;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Com.Scheherazade.Common.Frameworks.SandEngine.Tests
{
    public sealed class CoherentFallTests
    {
        private const int Width = 80;
        private const int Center = Width / 2;

        [Test]
        public void OptInDefaultsOffAtBothSnapshotBoundaries()
        {
            Assert.That(default(StepParams).EnableCoherentFalling, Is.False);
            Assert.That(SandAlgorithmCore.NormalizeStep(default, 16, 16, 0).enableCoherentFalling, Is.False);
            var enabled = Parameters(new GridCoord(0, 1), 4);
            Assert.That(SandAlgorithmCore.NormalizeStep(enabled, 16, 16, 0).enableCoherentFalling, Is.True);
        }

        [Test]
        public void LegacySlabHasBandsWhileCoherentSlabRetainsItsDensityAtTheSameFrontSpeed()
        {
            var direction = new GridCoord(0, 1);
            using var legacy = new SingleThreadBackend(Width, Width);
            using var coherent = new SingleThreadBackend(Width, Width);
            SeedSlab(legacy, direction);
            SeedSlab(coherent, direction);
            var parameters = Parameters(direction, 4);
            coherent.Step(parameters);
            parameters.EnableCoherentFalling = false;
            legacy.Step(parameters);
            Assert.That(SandCell.GetColorByte(legacy.GetCell(At(direction, 3, 0))), Is.EqualTo(32));
            Assert.That(SandCell.GetColorByte(coherent.GetCell(At(direction, 3, 0))), Is.EqualTo(32));
            Assert.That(legacy.GetCell(At(direction, 2, 0)), Is.Zero);
            Assert.That(SandCell.GetElementType(coherent.GetCell(At(direction, 2, 0))), Is.EqualTo(ElementType.Sand));
            Assert.That(legacy.CountSand(), Is.EqualTo(35));
            Assert.That(coherent.CountSand(), Is.EqualTo(35));
        }

        [Test]
        public void DenseSlabsFollowWithinTheirOriginalBudgetAcrossEveryBackend(
            [Values(0, 1, 2)] int backendKind,
            [Values(1, 2, 4, 8)] int speed,
            [Values(false, true)] bool regional)
        {
            foreach (var direction in Directions())
            {
                using var backend = Create(backendKind, Width, Width);
                SeedSlab(backend, direction);
                var parameters = Parameters(direction, speed);
                if (regional) parameters.GravityField = new SandGravityFieldSnapshot(new byte[Width * Width]);
                for (int tick = 1; tick <= 3; tick++)
                {
                    backend.Step(parameters);
                    Assert.That(backend.CountSand(), Is.EqualTo(35));
                    for (int down = -7; down <= -1; down++)
                    for (int side = -2; side <= 2; side++)
                    {
                        int cell = backend.GetCell(At(direction, down + speed * tick, side));
                        Assert.That(SandCell.GetElementType(cell), Is.EqualTo(ElementType.Sand));
                        Assert.That(SandCell.GetColorByte(cell), Is.EqualTo((down + 7) * 5 + side + 2));
                        Assert.That(SandCell.GetVelocity(cell), Is.EqualTo(speed));
                    }
                }
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RegionalSupportedTraversalDoesNotOvershootOrLoseGrainsEvenWithFeatureOff(bool coherent)
        {
            using var backend = new SingleThreadBackend(13, 13);
            const int source = 84;
            backend.SetCell(source, SandCell.Pack(ElementType.Sand, 0, 37));
            foreach (int offset in new[] { 13, 12, 27, 28 }) backend.SetCell(source + offset, SandCell.PackWall());
            var parameters = Parameters(new GridCoord(0, 1), 1);
            parameters.EnableCoherentFalling = coherent;
            parameters.ContactSlip = new SandContactSlip(true, 65536, 65536, 65536, 65536, 3, 8);
            parameters.GravityField = new SandGravityFieldSnapshot(new byte[169]);
            backend.Step(parameters);
            Assert.That(backend.CountSand(), Is.EqualTo(1));
            Assert.That(SandCell.GetColorByte(backend.GetCell(source + 29)), Is.EqualTo(37));
            foreach (int offset in new[] { 13, 12, 27, 28 })
                Assert.That(backend.GetCell(source + offset), Is.EqualTo(SandCell.PackWall()));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AccelerationAndMultipliersAreAppliedOnceAndWallsStopTheWholeTrain(bool acceleration)
        {
            foreach (var direction in Directions())
            {
                using var backend = new SingleThreadBackend(Width, Width);
                SeedSlab(backend, direction);
                var parameters = Parameters(direction, 2);
                parameters.DisableGravity = !acceleration;
                parameters.GravityPerStep = 1;
                parameters.MaxFallSpeed = 8;
                for (int down = -7; down <= -1; down++)
                for (int side = -2; side <= 2; side++)
                {
                    int index = At(direction, down, side);
                    int cell = backend.GetCell(index);
                    backend.SetCell(index, acceleration ? cell | (2 << 8) : SandCell.WithFallSpeedMultiplier(cell, 2));
                }
                backend.Step(parameters);
                int distance = acceleration ? 3 : 4;
                for (int down = -7; down <= -1; down++)
                for (int side = -2; side <= 2; side++)
                    Assert.That(SandCell.GetColorByte(backend.GetCell(At(direction, down + distance, side))),
                        Is.EqualTo((down + 7) * 5 + side + 2));

                for (int side = -Center + 1; side < Center; side++)
                    backend.SetCell(At(direction, distance + 2, side), SandCell.PackFixedSandWall(71));
                parameters.EnableCoherentFalling = true;
                for (int tick = 0; tick < 12; tick++) backend.Step(parameters);
                Assert.That(backend.CountSand(), Is.EqualTo(35));
                for (int side = -2; side <= 2; side++)
                {
                    Assert.That(backend.GetCell(At(direction, distance + 2, side)), Is.EqualTo(SandCell.PackFixedSandWall(71)));
                    Assert.That(backend.GetCell(At(direction, distance + 3, side)), Is.Zero);
                }
            }
        }

        [Test]
        public void RandomFlowsConserveGrainsKeepExistingWinnersAndMatchGeneratedKernels(
            [Values(0, 1, 2)] int backendKind,
            [Values(false, true)] bool regional,
            [Values(false, true)] bool settle)
        {
            const int width = 13, height = 17;
            foreach (var direction in Directions())
            {
                using var backend = Create(backendKind, width, height);
                var random = new System.Random(239);
                var current = new int[width * height];
                var field = new byte[current.Length];
                for (int index = 0; index < current.Length; index++)
                {
                    int roll = random.Next(6);
                    int cell = roll == 0 ? SandCell.PackWall(index % 2 == 0) : roll < 3 ? 0
                        : SandCell.WithUnsettled(SandCell.WithFallSpeedMultiplier(
                            SandCell.Pack(ElementType.Sand, random.Next(5), index), random.Next(1, 5)), index % 3 != 0);
                    backend.SetCell(index, cell);
                    current[index] = backend.GetCell(index);
                    if (index % width >= width / 2) field[index] = (byte)(index % 4 + 1);
                }
                int[] colors = ColorCounts(current);
                var parameters = Parameters(direction, 4);
                parameters.EnableVerticalSettle = settle;
                parameters.EnableLateralMixing = true;
                parameters.LateralMixChance = 32768;
                parameters.LateralMixPasses = 2;
                parameters.SlideChance = 65536;
                parameters.ContactSlip = new SandContactSlip(true, 65536, 65536, 65536, 65536, 6, 8);
                if (regional) parameters.GravityField = new SandGravityFieldSnapshot(field);
                for (int tick = 0; tick < 12; tick++)
                {
                    int[] expected = StepGenerated(current, parameters, width, height, tick, regional ? field : null);
                    backend.Step(parameters);
                    int[] actual = backend.CurrentGrid.ToArray();
                    CollectionAssert.AreEqual(expected, actual, "Backend parity at tick " + tick);
                    CollectionAssert.AreEqual(colors, ColorCounts(actual), "Exact grain/color conservation at tick " + tick);
                    for (int index = 0; index < current.Length; index++)
                        if (SandCell.GetElementType(current[index]) == ElementType.Wall)
                            Assert.That(actual[index], Is.EqualTo(current[index]));
                    current = actual;
                }
            }
        }

        [Test]
        public void OriginalMoversAreNotMovedAgainAndStationaryFollowersCannotExceedTheirBudget()
        {
            const int width = 13, height = 17;
            var random = new System.Random(971);
            foreach (var direction in Directions())
            for (int sample = 0; sample < 24; sample++)
            {
                var current = new int[width * height];
                for (int index = 0; index < current.Length; index++)
                {
                    int roll = random.Next(5);
                    current[index] = roll == 0 ? SandCell.PackWall() : roll == 1 ? 0
                        : SandCell.WithUnsettled(SandCell.WithFallSpeedMultiplier(
                            SandCell.Pack(ElementType.Sand, random.Next(5), index), random.Next(1, 5)), true);
                }
                var parameters = Parameters(direction, 1 + sample % 8);
                parameters.DisableGravity = sample % 2 == 0;
                int[] coherent = StepGenerated(current, parameters, width, height, 0);
                parameters.EnableCoherentFalling = false;
                int[] legacy = StepGenerated(current, parameters, width, height, 0);
                var legacyPositions = Positions(legacy);
                var coherentPositions = Positions(coherent);
                CollectionAssert.AreEqual(ColorCounts(current), ColorCounts(coherent));
                for (int index = 0; index < current.Length; index++)
                {
                    int cell = current[index];
                    if (SandCell.GetElementType(cell) != ElementType.Sand) continue;
                    int color = SandCell.GetColorByte(cell);
                    int target = coherentPositions[color];
                    if (legacyPositions[color] != index)
                    {
                        Assert.That(target, Is.EqualTo(legacyPositions[color]), "Ordinary winners must not move twice.");
                        Assert.That(coherent[target], Is.EqualTo(legacy[target]));
                        continue;
                    }
                    int dx = target % width - index % width, dy = target / width - index / width;
                    int multiplier = SandCell.GetFallSpeedMultiplier(cell);
                    int speed = parameters.DisableGravity ? parameters.ConstantFallSpeed
                        : Math.Min(parameters.MaxFallSpeed, SandCell.GetVelocity(cell) / multiplier + parameters.GravityPerStep);
                    Assert.That(dx * direction.y - dy * direction.x, Is.Zero);
                    Assert.That(dx * direction.x + dy * direction.y, Is.InRange(0, Math.Min(255, speed * multiplier)));
                }
            }
        }

        internal static int[] StepGenerated(int[] source, StepParams parameters, int width, int height, int tick, byte[] gravity = null)
        {
            int[] current = (int[])source.Clone(), next = new int[source.Length], intents = new int[source.Length], queue = new int[source.Length];
            var settings = SandAlgorithmCore.NormalizeStep(parameters, width, height, tick);
            if (gravity != null)
            {
                new Pla.SandPlaRegionalStep
                {
                    current = current, next = next, intents = intents, claims = queue, gravity = gravity, settings = settings
                }.Execute();
                return next;
            }
            if (settings.enableVerticalSettle)
                for (int line = 0; line < SandAlgorithmCore.GetGravityLineCount(settings); line++)
                    Pla.SandPlaAlgorithmCore.CompactEligibleLine(current, line, settings);
            new Pla.SandPlaStep
            {
                current = current, firstIntents = intents, secondIntents = next, reconciliationQueue = queue,
                width = width, height = height, disableGravity = settings.disableGravity, constantFallSpeed = settings.constantFallSpeed,
                gravityPerStep = settings.gravityPerStep, maxFallSpeed = settings.maxFallSpeed, slideChance = settings.slideChance,
                contactSlip = settings.contactSlip, preventTemporaryEdgeVacancies = settings.preventTemporaryEdgeVacancies,
                enableLateralMixing = settings.enableLateralMixing, lateralMixChance = settings.lateralMixChance,
                lateralMixPasses = settings.lateralMixPasses, mixingSeed = settings.mixingSeed, simulationSeed = tick,
                gravityX = settings.gravityX, gravityY = settings.gravityY, enableVerticalSettle = settings.enableVerticalSettle,
                enableCoherentFalling = settings.enableCoherentFalling
            }.Execute();
            return (SandAlgorithmCore.GetLateralMixPassCount(settings) + (settings.enableVerticalSettle ? 1 : 0)) % 2 == 0 ? next : intents;
        }

        private static Dictionary<int, int> Positions(int[] cells)
        {
            var result = new Dictionary<int, int>();
            for (int index = 0; index < cells.Length; index++)
                if (SandCell.GetElementType(cells[index]) == ElementType.Sand) result.Add(SandCell.GetColorByte(cells[index]), index);
            return result;
        }

        private static int[] ColorCounts(int[] cells)
        {
            var result = new int[256];
            foreach (int cell in cells)
                if (SandCell.GetElementType(cell) == ElementType.Sand) result[SandCell.GetColorByte(cell)]++;
            return result;
        }

        private static void SeedSlab(ISandBackend backend, GridCoord direction)
        {
            for (int down = -7; down <= -1; down++)
            for (int side = -2; side <= 2; side++)
                backend.SetCell(At(direction, down, side),
                    SandCell.WithUnsettled(SandCell.Pack(ElementType.Sand, 0, (down + 7) * 5 + side + 2), true));
        }

        private static int At(GridCoord direction, int down, int side) =>
            (Center + direction.y * down + direction.x * side) * Width + Center + direction.x * down + direction.y * side;

        private static StepParams Parameters(GridCoord direction, int speed) => new StepParams
        {
            DisableGravity = true, ConstantFallSpeed = speed, MaxFallSpeed = 8, GravityPerStep = 1,
            GravityDirection = direction, EnableCoherentFalling = true, UpdateBatchSize = 128, SettleBatchSize = 4,
            MixingSeed = 239, LateralMixPasses = 1
        };

        private static ISandBackend Create(int kind, int width, int height)
        {
            if (kind == 0) return new SingleThreadBackend(width, height);
            if (kind == 1) return new JobBackend(width, height);
            var shader = AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Assets/Plugins/Scheherazade/Frameworks/SandEngine/Runtime/Shaders/SandSimulation.compute");
            if (!GpuBackend.IsSupported(shader)) Assert.Ignore("GPU compute/readback is unavailable.");
            return new GpuBackend(width, height, shader);
        }

        private static GridCoord[] Directions() => new[]
        {
            new GridCoord(0, 1), new GridCoord(0, -1), new GridCoord(1, 0), new GridCoord(-1, 0)
        };
    }
}
#endif
