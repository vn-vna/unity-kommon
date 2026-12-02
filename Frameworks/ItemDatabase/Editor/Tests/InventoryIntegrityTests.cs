using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;

namespace Com.Scheherazade.Common.ItemDatabase.Tests
{
    public sealed class InventoryIntegrityTests
    {
        private InventoryTestHarness _inventory;
        [SetUp]
        public async Task SetUp() => _inventory = await InventoryTestHarness.CreateAsync();
        [TearDown]
        public async Task TearDown() { await _inventory.StopAsync(); _inventory.Dispose(); }

        [Test]
        public async Task NonStackableQuantity_CreatesIndependentInstances()
        {
            _inventory.Coin.Metadata.Tags = Array.Empty<TagDefinition>();
            ItemOperationResult result = await _inventory.AddAsync(3);
            Assert.That(result.IsDurable, Is.True);
            Assert.That(_inventory.Engine.Count, Is.EqualTo(3));
            Assert.That(_inventory.Engine.GetQuantity("coin"), Is.EqualTo(3));
            Assert.That(result.Deltas.Select(delta => delta.Key).Distinct().Count(), Is.EqualTo(3));
        }

        [Test]
        public async Task Consumption_PrefersEarliestExpiryBeforePermanentStacks()
        {
            await _inventory.AddAsync(3);
            ItemOperationResult later = await _inventory.Queue.EnqueueAsync(new AddOperation(
                new AddItemRequest("coin", 5, initialTags: new ITagData[] { new ExpirableData { expiresAt = _inventory.Now.AddHours(2) } }), null, CancellationToken.None
            ));
            ItemOperationResult earlier = await _inventory.Queue.EnqueueAsync(new AddOperation(
                new AddItemRequest("coin", 4, initialTags: new ITagData[] { new ExpirableData { expiresAt = _inventory.Now.AddHours(1) } }), null, CancellationToken.None
            ));
            await _inventory.ConsumeAsync(5);
            Assert.That(_inventory.Engine.GetItem(earlier.Deltas[0].Key), Is.Null);
            Assert.That(_inventory.Engine.GetTagData<StackableData>(later.Deltas[0].Key, typeof(StackableTag)).count, Is.EqualTo(4));
            Assert.That(_inventory.Engine.GetQuantity("coin"), Is.EqualTo(7));
        }

        [Test]
        public async Task ReturnedTagCopies_CannotMutateCommittedQuantity()
        {
            ItemOperationResult result = await _inventory.AddAsync(5);
            StackableData tag = _inventory.Engine.GetTagData<StackableData>(result.Deltas[0].Key, typeof(StackableTag));
            tag.count = -100;
            Assert.That(_inventory.Engine.GetQuantity("coin"), Is.EqualTo(5));
        }

        [Test]
        public async Task MutationObservers_OnlyRunAfterDurablePublication()
        {
            int notifications = 0;
            _inventory.Engine.MutationCommitted += version => notifications++;
            _inventory.Transport.BlockWrites();
            Task<ItemOperationResult> pending = _inventory.AddAsync(5);
            await _inventory.Transport.WriteStarted.Task;
            Assert.That(notifications, Is.Zero);
            _inventory.Transport.ReleaseWrite.SetResult(true);
            await pending;
            Assert.That(notifications, Is.EqualTo(1));
        }

        [Test]
        public void ExistingUnsupportedSave_IsNeverReplacedWithEmptyInventory()
        {
            var transport = new MemorySnapshotTransport();
            transport.Files[InventoryTestHarness.SaveKey] = "older-format-data";
            var reader = new ItemDatabaseSyncer(transport, InventoryTestHarness.SaveKey);
            Assert.ThrowsAsync<ItemDatabaseException>(async () => await reader.LoadAsync());
            Assert.That(transport.Writes, Is.Zero);
            Assert.That(transport.Files.Count, Is.EqualTo(1));
        }

        [Test]
        public async Task MissingGeneration_IsNotSilentlyIgnored()
        {
            await _inventory.AddAsync(1);
            await _inventory.AddAsync(1);
            _inventory.Transport.Files.Remove(InventoryTestHarness.SaveKey + ".commit.1");
            int writes = _inventory.Transport.Writes;
            var reader = new ItemDatabaseSyncer(_inventory.Transport, InventoryTestHarness.SaveKey);
            Assert.ThrowsAsync<ItemDatabaseException>(async () => await reader.LoadAsync());
            Assert.That(_inventory.Transport.Writes, Is.EqualTo(writes));
        }

        [Test]
        public void SnapshotWithoutValidFormat_IsRejected()
        {
            var envelope = new ItemDatabaseStoredEnvelope { format = 99, payload = "{}", checksum = "bad" };
            Assert.Throws<ItemDatabaseException>(() => envelope.Decode());
        }

        [Test]
        public async Task RecoveryInspection_IsReadOnlyAndIdentifiesValidOlderGenerations()
        {
            await _inventory.AddAsync(1);
            string badKey = InventoryTestHarness.SaveKey + ".commit.1";
            _inventory.Transport.Files[badKey] = "{}";
            int writes = _inventory.Transport.Writes;
            var snapshots = await _inventory.Syncer.InspectSnapshotsAsync();
            Assert.That(snapshots.Count, Is.EqualTo(2));
            Assert.That(snapshots.Count(snapshot => snapshot.IsValid), Is.EqualTo(1));
            Assert.That(snapshots.Single(snapshot => !snapshot.IsValid).StorageKey, Is.EqualTo(badKey));
            Assert.That(_inventory.Transport.Writes, Is.EqualTo(writes));
        }

        [Test]
        public async Task InvalidKeysAndQuantities_ReturnExplicitRejections()
        {
            ItemOperationResult result = await _inventory.Queue.EnqueueAsync(new RemoveQuantityOperation(null, 1, CancellationToken.None));
            Assert.That(result.ErrorCode, Is.EqualTo(ItemDatabaseErrorCode.InvalidItemKey));
        }
    }
}
