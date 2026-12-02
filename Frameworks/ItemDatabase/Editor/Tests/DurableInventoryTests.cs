using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;

namespace Com.Scheherazade.Common.ItemDatabase.Tests
{
    public sealed class DurableInventoryTests
    {
        private InventoryTestHarness _inventory;

        [SetUp]
        public async Task SetUp() => _inventory = await InventoryTestHarness.CreateAsync();

        [TearDown]
        public async Task TearDown()
        {
            await _inventory.StopAsync();
            _inventory.Dispose();
        }

        [Test]
        public async Task StackOverflow_IsConservedAndDurable()
        {
            ItemOperationResult result = await _inventory.AddAsync(25);
            Assert.That(result.IsDurable, Is.True);
            Assert.That(_inventory.Engine.GetQuantity("coin"), Is.EqualTo(25));
            Assert.That(_inventory.Engine.Count, Is.EqualTo(3));
            Assert.That(result.Deltas.Select(delta => delta.CurrentQuantity), Is.EqualTo(new[] { 10, 10, 5 }));
        }

        [Test]
        public async Task ConsumeAcrossStacks_IsAllOrNothing()
        {
            await _inventory.AddAsync(25);
            Assert.That((await _inventory.ConsumeAsync(12)).Succeeded, Is.True);
            Assert.That(_inventory.Engine.GetQuantity("coin"), Is.EqualTo(13));
            long revision = _inventory.Syncer.CommittedRevision;
            ItemOperationResult failed = await _inventory.ConsumeAsync(20);
            Assert.That(failed.ErrorCode, Is.EqualTo(ItemDatabaseErrorCode.InsufficientQuantity));
            Assert.That(_inventory.Engine.GetQuantity("coin"), Is.EqualTo(13));
            Assert.That(_inventory.Syncer.CommittedRevision, Is.EqualTo(revision));
        }

        [TestCase(0)]
        [TestCase(-1)]
        public async Task InvalidAddition_DoesNotWrite(int amount)
        {
            int writes = _inventory.Transport.Writes;
            Assert.That((await _inventory.AddAsync(amount)).Succeeded, Is.False);
            Assert.That(_inventory.Transport.Writes, Is.EqualTo(writes));
            Assert.That(_inventory.Engine.Count, Is.Zero);
        }

        [Test]
        public async Task UnknownDefinition_DoesNotWrite()
        {
            Assert.That((await _inventory.AddAsync(1, id: "unknown")).ErrorCode, Is.EqualTo(ItemDatabaseErrorCode.DefinitionNotFound));
            Assert.That(_inventory.Engine.Count, Is.Zero);
        }

        [Test]
        public async Task ExcessiveAddition_IsBoundedWithoutPartialState()
        {
            ItemOperationResult result = await _inventory.AddAsync(int.MaxValue);
            Assert.That(result.ErrorCode, Is.EqualTo(ItemDatabaseErrorCode.CapacityExceeded));
            Assert.That(_inventory.Engine.Count, Is.Zero);
        }

        [Test]
        public async Task PendingWrite_IsNotPublishedOrAcknowledged()
        {
            _inventory.Transport.BlockWrites();
            Task<ItemOperationResult> pending = _inventory.AddAsync(5);
            await _inventory.Transport.WriteStarted.Task;
            Assert.That(pending.IsCompleted, Is.False);
            Assert.That(_inventory.Engine.GetQuantity("coin"), Is.Zero);
            Assert.That(_inventory.Syncer.CommittedRevision, Is.Zero);
            _inventory.Transport.ReleaseWrite.SetResult(true);
            Assert.That((await pending).IsDurable, Is.True);
            Assert.That(_inventory.Engine.GetQuantity("coin"), Is.EqualTo(5));
        }

        [Test]
        public async Task CancellationBeforeWrite_ChangesNothing()
        {
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            ItemOperationResult result = await _inventory.Queue.EnqueueAsync(new AddOperation(
                new AddItemRequest("coin", 5), null, cancellation.Token
            ));
            Assert.That(result.Status, Is.EqualTo(ItemOperationStatus.Cancelled));
            Assert.That(_inventory.Engine.Count, Is.Zero);
            Assert.That(_inventory.Transport.Writes, Is.EqualTo(1));
        }

        [Test]
        public async Task CancellationAfterWriteStarts_CannotPretendToRollBack()
        {
            using var cancellation = new CancellationTokenSource();
            _inventory.Transport.BlockWrites();
            Task<ItemOperationResult> pending = _inventory.Queue.EnqueueAsync(new AddOperation(
                new AddItemRequest("coin", 5), null, cancellation.Token
            ));
            await _inventory.Transport.WriteStarted.Task;
            cancellation.Cancel();
            _inventory.Transport.ReleaseWrite.SetResult(true);
            Assert.That((await pending).IsDurable, Is.True);
            Assert.That(_inventory.Engine.GetQuantity("coin"), Is.EqualTo(5));
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task StorageFailure_FencesWrites_AndReplayResolvesAfterRestart(bool persisted)
        {
            ItemDatabaseWriteContext context = _inventory.Syncer.CreateContext("stable-operation");
            _inventory.Transport.FailBeforeWrite = !persisted;
            _inventory.Transport.FailAfterWrite = persisted;
            ItemOperationResult unknown = await _inventory.AddAsync(5, context);
            Assert.That(unknown.Status, Is.EqualTo(ItemOperationStatus.Indeterminate));
            Assert.That(_inventory.Engine.GetQuantity("coin"), Is.Zero);
            Assert.That((await _inventory.AddAsync(1)).ErrorCode, Is.EqualTo(ItemDatabaseErrorCode.RecoveryRequired));
            await _inventory.StopAsync();
            _inventory.Transport.FailBeforeWrite = false;
            _inventory.Transport.FailAfterWrite = false;
            InventoryTestHarness recovered = await InventoryTestHarness.CreateAsync(_inventory.Transport);
            try
            {
                Assert.That(recovered.Engine.GetQuantity("coin"), Is.EqualTo(persisted ? 5 : 0));
                ItemOperationResult retried = await recovered.AddAsync(5, context);
                Assert.That(retried.IsDurable, Is.True);
                Assert.That(retried.WasReplay, Is.EqualTo(persisted));
                Assert.That(recovered.Engine.GetQuantity("coin"), Is.EqualTo(5));
            }
            finally { await recovered.StopAsync(); recovered.Dispose(); }
        }

        [Test]
        public async Task ReadbackFailure_DoesNotPublishUnverifiedState()
        {
            _inventory.Transport.FailReadback = true;
            Assert.That((await _inventory.AddAsync(5)).Status, Is.EqualTo(ItemOperationStatus.Indeterminate));
            Assert.That(_inventory.Engine.GetQuantity("coin"), Is.Zero);
            _inventory.Transport.FailReadback = false;
        }

        [Test]
        public async Task DuplicateOperation_ReturnsReceiptWithoutSecondGrant()
        {
            ItemDatabaseWriteContext context = _inventory.Syncer.CreateContext("reward-1");
            ItemOperationResult first = await _inventory.AddAsync(5, context);
            int writes = _inventory.Transport.Writes;
            ItemOperationResult replay = await _inventory.AddAsync(5, context);
            Assert.That(replay.WasReplay, Is.True);
            Assert.That(replay.CommittedVersion, Is.EqualTo(first.CommittedVersion));
            Assert.That(_inventory.Transport.Writes, Is.EqualTo(writes));
            Assert.That(_inventory.Engine.GetQuantity("coin"), Is.EqualTo(5));
        }

        [Test]
        public async Task OperationIdReuseWithDifferentPayload_IsRejected()
        {
            ItemDatabaseWriteContext context = _inventory.Syncer.CreateContext("reward-1");
            await _inventory.AddAsync(5, context);
            Assert.That((await _inventory.AddAsync(6, context)).ErrorCode, Is.EqualTo(ItemDatabaseErrorCode.OperationIdConflict));
        }

        [Test]
        public async Task ConcurrentSpendingWithSameRevision_OnlyOneCommits()
        {
            await _inventory.AddAsync(10);
            ItemDatabaseWriteContext first = _inventory.Syncer.CreateContext("spend-1");
            ItemDatabaseWriteContext second = _inventory.Syncer.CreateContext("spend-2");
            ItemOperationResult[] results = await Task.WhenAll(_inventory.ConsumeAsync(7, first), _inventory.ConsumeAsync(7, second));
            Assert.That(results.Count(result => result.Succeeded), Is.EqualTo(1));
            Assert.That(results.Count(result => result.ErrorCode == ItemDatabaseErrorCode.RevisionConflict), Is.EqualTo(1));
            Assert.That(_inventory.Engine.GetQuantity("coin"), Is.EqualTo(3));
        }

        [Test]
        public async Task CorruptGeneration_StopsLoadWithoutOverwritingAnything()
        {
            await _inventory.AddAsync(1);
            string key = InventoryTestHarness.SaveKey + ".commit.1";
            ItemDatabaseStoredEnvelope envelope = JsonUtility.FromJson<ItemDatabaseStoredEnvelope>(_inventory.Transport.Files[key]);
            envelope.payload += "broken";
            _inventory.Transport.Files[key] = JsonUtility.ToJson(envelope);
            var before = new Dictionary<string, string>(_inventory.Transport.Files);
            var reader = new ItemDatabaseSyncer(_inventory.Transport, InventoryTestHarness.SaveKey);
            Assert.ThrowsAsync<ItemDatabaseException>(async () => await reader.LoadAsync());
            Assert.That(_inventory.Transport.Files, Is.EquivalentTo(before));
        }

        [Test]
        public async Task RotatingSnapshots_RetainThreeGenerations()
        {
            for (int i = 0; i < 5; i++) await _inventory.AddAsync(1);
            long[] revisions = _inventory.Transport.Files.Values
                .Select(json => JsonUtility.FromJson<ItemDatabaseStoredEnvelope>(json).Decode().state.revision).OrderBy(value => value).ToArray();
            Assert.That(revisions, Is.EqualTo(new long[] { 3, 4, 5 }));
        }

        [Test]
        public async Task EvictedReceipt_CannotReplayAsANewGrant()
        {
            ItemDatabaseWriteContext context = _inventory.Syncer.CreateContext("old-reward");
            await _inventory.AddAsync(1, context);
            for (int i = 0; i < ItemDatabaseLimits.MaxReceipts; i++) await _inventory.AddAsync(1);
            Assert.That(_inventory.Syncer.FindReceipt(context.OperationId), Is.Null);
            Assert.That((await _inventory.AddAsync(1, context)).ErrorCode, Is.EqualTo(ItemDatabaseErrorCode.RevisionConflict));
            Assert.That(_inventory.Engine.GetQuantity("coin"), Is.EqualTo(ItemDatabaseLimits.MaxReceipts + 1));
        }

        [Test]
        public async Task DifferentStoreContext_IsRejected()
        {
            var foreign = new ItemDatabaseWriteContext(Guid.NewGuid().ToString("N"), 0, "foreign-operation");
            Assert.That((await _inventory.AddAsync(1, foreign)).ErrorCode, Is.EqualTo(ItemDatabaseErrorCode.InvalidOperationContext));
        }

        [Test]
        public async Task QueueAndShutdown_AreBoundedAndRejectLateCommands()
        {
            _inventory.Transport.BlockWrites();
            var pending = new List<Task<ItemOperationResult>> { _inventory.AddAsync(1) };
            await _inventory.Transport.WriteStarted.Task;
            for (int i = 1; i < ItemDatabaseLimits.MaxPendingCommands; i++) pending.Add(_inventory.AddAsync(1));
            Assert.That((await _inventory.AddAsync(1)).ErrorCode, Is.EqualTo(ItemDatabaseErrorCode.CapacityExceeded));
            Task<ItemOperationResult> drained = _inventory.Queue.SealAndDrainAsync();
            Assert.That((await _inventory.AddAsync(1)).ErrorCode, Is.EqualTo(ItemDatabaseErrorCode.ModuleUnavailable));
            _inventory.Transport.ReleaseWrite.SetResult(true);
            Assert.That((await drained).Succeeded, Is.True);
            Assert.That((await Task.WhenAll(pending)).All(result => result.IsDurable), Is.True);
        }

        [Test]
        public async Task ExpiredStacksCannotFundConsumption_AndExpiryIsDurable()
        {
            DateTime expiry = _inventory.Now.AddMinutes(1);
            var request = new AddItemRequest("coin", 5, initialTags: new ITagData[] { new ExpirableData { expiresAt = expiry } });
            await _inventory.Queue.EnqueueAsync(new AddOperation(request, null, CancellationToken.None));
            _inventory.Now = expiry;
            Assert.That(_inventory.Engine.GetQuantity("coin"), Is.Zero);
            Assert.That((await _inventory.ConsumeAsync(1)).ErrorCode, Is.EqualTo(ItemDatabaseErrorCode.InsufficientQuantity));
            Assert.That((await _inventory.Queue.EnqueueAsync(new ExpireItemsOperation(expiry, CancellationToken.None))).IsDurable, Is.True);
            Assert.That(_inventory.Engine.CaptureSnapshot().State.items, Is.Empty);
        }

        [Test]
        public async Task InvalidReward_CannotLeaveAChargeBehind()
        {
            await _inventory.AddAsync(10);
            var request = new InventoryExchangeRequest(new[] { new InventoryCost("coin", 5) }, new[] { new AddItemRequest("missing", 1) });
            Assert.That((await _inventory.ExchangeAsync(request)).Succeeded, Is.False);
            Assert.That(_inventory.Engine.GetQuantity("coin"), Is.EqualTo(10));
        }

        [Test]
        public async Task DuplicateCosts_AggregateBeforeAnyRewardCanFundThem()
        {
            await _inventory.AddAsync(10);
            var request = new InventoryExchangeRequest(
                new[] { new InventoryCost("coin", 7), new InventoryCost("coin", 7) },
                new[] { new AddItemRequest("coin", 10) }
            );
            Assert.That((await _inventory.ExchangeAsync(request)).ErrorCode, Is.EqualTo(ItemDatabaseErrorCode.InsufficientQuantity));
            Assert.That(_inventory.Engine.GetQuantity("coin"), Is.EqualTo(10));
        }

        [Test]
        public async Task SuccessfulExchange_IsOneRevisionAndOneDurableCommit()
        {
            await _inventory.AddAsync(10);
            long previous = _inventory.Syncer.CommittedRevision;
            int writes = _inventory.Transport.Writes;
            var request = new InventoryExchangeRequest(new[] { new InventoryCost("coin", 5) }, new[] { new AddItemRequest("booster", 2) });
            ItemOperationResult result = await _inventory.ExchangeAsync(request);
            Assert.That(result.CommittedVersion, Is.EqualTo(previous + 1));
            Assert.That(_inventory.Transport.Writes, Is.EqualTo(writes + 1));
            Assert.That(_inventory.Engine.GetQuantity("coin"), Is.EqualTo(5));
            Assert.That(_inventory.Engine.GetQuantity("booster"), Is.EqualTo(2));
        }
    }
}
