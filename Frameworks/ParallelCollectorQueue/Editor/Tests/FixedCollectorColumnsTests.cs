using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace Com.Scheherazade.Common.Frameworks.ParallelCollectorQueue.Tests
{
    public sealed class FixedCollectorColumnsTests
    {
        private static CollectorDefinition D(int id, int group = -1) => new CollectorDefinition(id, 0, 1, group);

        [TestCase(0)]
        [TestCase(1)]
        public void FixedOrderNeverMovesPartnersAndPairRemovalsAreStableExactlyOnce(int firstFilled)
        {
            var engine = new ParallelCollectorQueue(new[] { D(10, 5), D(20, 5), D(30), D(40), D(50) }, 2, 1,
                fixedColumns: new[] { 0, 1, 1, 0, 1 });
            Assert.That(engine.ReserveCount, Is.Zero);
            Assert.That(engine.GetQueueCount(1), Is.EqualTo(3), "Target depth is not an authored-order cap.");
            Assert.That(engine.GetQueuedCollector(0, 1).Definition.Id, Is.EqualTo(40));
            Assert.That(engine.GetQueuedCollector(1, 1).Definition.Id, Is.EqualTo(30));
            engine.TryGetFront(firstFilled, out CollectorSnapshot first);
            Assert.That(engine.TryCollect(firstFilled, first.Handle, 0, 1, out _), Is.EqualTo(CollectorCollectionStatus.Accepted));
            Assert.That(engine.RemovedCount, Is.Zero);
            Assert.That(engine.GetQueuedCollector(firstFilled, 0).IsHeld, Is.True);
            Assert.That(engine.TryCollect(firstFilled, first.Handle, 0, 1, out int rejected), Is.EqualTo(CollectorCollectionStatus.FilledHeld));
            Assert.That(rejected, Is.Zero);
            engine.TryGetFront(1 - firstFilled, out CollectorSnapshot second);
            Assert.That(engine.TryCollect(1 - firstFilled, second.Handle, 0, 1, out _), Is.EqualTo(CollectorCollectionStatus.Accepted));
            Assert.That(engine.RemovedCount, Is.EqualTo(2));
            var removed = new List<int>();
            while (engine.TryDequeueEvent(out CollectorQueueEvent fact))
                if (fact.Kind == CollectorQueueEventKind.CollectorRemoved) removed.Add(fact.Collector.Definition.Id);
            Assert.That(removed, Is.EqualTo(new[] { 10, 20 }));
            Assert.That(engine.TryCollect(firstFilled, first.Handle, 0, 1, out _), Is.EqualTo(CollectorCollectionStatus.StaleCollector));
            Assert.That(engine.RemovedCount, Is.EqualTo(2));
        }

        [Test]
        public void NonfrontPartnerStaysInItsAuthoredColumn()
        {
            var engine = new ParallelCollectorQueue(new[] { D(0, 1), D(1), D(2, 1), D(3) }, 2, 1,
                fixedColumns: new[] { 0, 1, 1, 0 });
            engine.TryGetFront(0, out var first);
            engine.TryCollect(0, first.Handle, 0, 1, out _);
            engine.TryGetFront(1, out var unlinked);
            engine.TryCollect(1, unlinked.Handle, 0, 1, out _);
            Assert.That(engine.RemovedCount, Is.EqualTo(1));
            Assert.That(engine.GetQueuedCollector(1, 0).Definition.Id, Is.EqualTo(2));
            Assert.That(engine.GetQueuedCollector(0, 0).Definition.Id, Is.EqualTo(0));
        }

        [Test]
        public void SameColumnAndCrossedGroupCyclesAreRejectedNotReordered()
        {
            Assert.Throws<ArgumentException>(() => new ParallelCollectorQueue(new[] { D(0, 0), D(1, 0) }, 2,
                fixedColumns: new[] { 0, 0 }));
            Assert.Throws<ArgumentException>(() => new ParallelCollectorQueue(new[] { D(0, 0), D(1, 1), D(2, 1), D(3, 0) }, 2,
                fixedColumns: new[] { 0, 1, 0, 1 }));
            Assert.Throws<ArgumentException>(() => FixedCollectorColumns.Validate(new[] { D(0) }, new[] { 2 }, 2));
            Assert.Throws<ArgumentException>(() => FixedCollectorColumns.Validate(new[] { D(0) }, Array.Empty<int>(), 2));
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        public void ThreeMemberFixedGroupWaitsForEveryFrontThenRemovesExactlyOnceInAuthoredOrder(int last)
        {
            var engine = new ParallelCollectorQueue(new[] { D(10, 5), D(20, 5), D(30, 5), D(40), D(50), D(60) }, 3, 1,
                fixedColumns: new[] { 0, 1, 2, 0, 1, 2 });
            for (int offset = 1; offset <= 3; offset++)
            {
                int column = (last + offset) % 3;
                var front = engine.GetQueuedCollector(column, 0);
                Assert.That(engine.TryCollect(column, front.Handle, 0, 1, out _), Is.EqualTo(CollectorCollectionStatus.Accepted));
                Assert.That(engine.RemovedCount, Is.EqualTo(offset == 3 ? 3 : 0));
            }
            var removed = new List<int>();
            while (engine.TryDequeueEvent(out var fact))
                if (fact.Kind == CollectorQueueEventKind.CollectorRemoved) removed.Add(fact.Collector.Definition.Id);
            Assert.That(removed, Is.EqualTo(new[] { 10, 20, 30 }));
            for (int column = 0; column < 3; column++)
                Assert.That(engine.GetQueuedCollector(column, 0).Definition.Id, Is.EqualTo(40 + 10 * column));
            Assert.That(engine.CollectedUnits, Is.EqualTo(3));
        }

        [Test]
        public void WholeComponentColumnsAndTransitiveFifoHoldCycleAreRejected()
        {
            Assert.Throws<ArgumentException>(() => FixedCollectorColumns.Validate(
                new[] { D(0, 1), D(1, 1), D(2, 1) }, new[] { 0, 1, 0 }, 3));
            // A -> B in column 0, B -> C in column 1, C -> A in column 2.
            Assert.Throws<ArgumentException>(() => FixedCollectorColumns.Validate(
                new[] { D(0, 1), D(1, 2), D(2, 2), D(3, 3), D(4, 3), D(5, 1) },
                new[] { 0, 0, 1, 1, 2, 2 }, 3));
            Assert.Throws<ArgumentException>(() => FixedCollectorColumns.Validate(new[] { D(0, 1) }, new[] { 0 }, 3));
        }
    }
}
