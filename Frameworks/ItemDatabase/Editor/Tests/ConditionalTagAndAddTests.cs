using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;

namespace Com.Scheherazade.Common.ItemDatabase.Tests
{
    public sealed class ConditionalTagAndAddTests
    {
        private const string Target = "target";
        private const string NewKey = "new-item";
        private InventoryTestHarness _inventory;
        private DateTime _expiry;

        [SetUp]
        public async Task SetUp()
        {
            _inventory = await InventoryTestHarness.CreateAsync();
            _inventory.Coin.Metadata.Tags = new TagDefinition[]
            {
                _inventory.Create<WeaponTag>(), _inventory.Create<ExpirableTag>()
            };
            _inventory.Booster.Metadata.Tags = new TagDefinition[] { _inventory.Create<WeaponTag>() };
            _expiry = _inventory.Now.AddDays(1);
            var target = new AddItemRequest("coin", requestedKey: Target, customName: "original name",
                createdAtUtc: _inventory.Now.AddDays(-1),
                initialTags: new ITagData[] { new WeaponData { atk = 1 }, new ExpirableData { expiresAt = _expiry } });
            Assert.That((await _inventory.Queue.EnqueueAsync(new AddOperation(target, null, CancellationToken.None))).IsDurable, Is.True);
        }

        [TearDown]
        public async Task TearDown()
        {
            await _inventory.StopAsync();
            _inventory.Dispose();
        }

        [Test]
        public async Task HeldReadback_PublishesBothOnceAndPreservesTarget()
        {
            var hooks = new Hooks();
            var pipeline = new InventoryMiddlewarePipeline();
            pipeline.Register(hooks);
            await _inventory.StopAsync();
            var transport = new HeldReadbackTransport(_inventory.Transport);
            int writesBeforeLoad = _inventory.Transport.Writes;
            InventoryTestHarness reopened = await WithinTimeout(Reopen(transport));
            try
            {
                Assert.That(_inventory.Transport.Writes, Is.EqualTo(writesBeforeLoad + 1)); // Load re-ack.
                transport.HoldReadback = true;
                await AssertHeldReadback(reopened, transport, pipeline, hooks);
            }
            finally
            {
                transport.Release.TrySetResult(true);
                await WithinTimeout(reopened.StopAsync());
            }
        }

        private async Task AssertHeldReadback(InventoryTestHarness reopened, HeldReadbackTransport transport,
            InventoryMiddlewarePipeline pipeline, Hooks hooks)
        {
            InventoryItem original = reopened.Engine.GetItem(Target).Value;
            string otherTag = RawExpiry(reopened);
            var observed = new List<(long revision, int attack, bool hasNewItem)>();
            reopened.Engine.MutationCommitted += revision => observed.Add((revision, Attack(reopened), HasNewItem(reopened)));
            var context = reopened.Syncer.CreateContext("conditional-write");
            int writes = _inventory.Transport.Writes;
            Task<ItemOperationResult> pending = Run(context, pipeline: pipeline, inventory: reopened);
            Task first = await WithinTimeout(Task.WhenAny((Task)transport.Started.Task, pending));
            Assert.That(first, Is.SameAs(transport.Started.Task));
            Assert.That(_inventory.Transport.Writes, Is.EqualTo(writes + 1));
            Assert.That(pending.IsCompleted, Is.False);
            Assert.That(Attack(reopened), Is.EqualTo(1));
            Assert.That(HasNewItem(reopened), Is.False);
            Assert.That(reopened.Syncer.CommittedRevision, Is.EqualTo(context.ExpectedRevision));
            Assert.That(reopened.Syncer.FindReceipt(context.OperationId), Is.Null);
            Assert.That(observed, Is.Empty);
            Assert.That(hooks.Calls, Is.EqualTo(new[] { "before-tag:target:2", "before-add:new-item" }));
            transport.Release.TrySetResult(true);

            ItemOperationResult result = await WithinTimeout(pending);
            Assert.That(result.IsDurable, Is.True);
            Assert.That(result.Deltas.Single().Key, Is.EqualTo(NewKey));
            Assert.That(result.Deltas.Single().WasCreated, Is.True);
            Assert.That(observed, Is.EqualTo(new[] { (context.ExpectedRevision + 1, 2, true) }));
            Assert.That(_inventory.Transport.Writes, Is.EqualTo(writes + 1));
            InventoryItem retained = reopened.Engine.GetItem(Target).Value;
            Assert.That(retained.key, Is.EqualTo(original.key));
            Assert.That(retained.itemId, Is.EqualTo(original.itemId));
            Assert.That(retained.createdAt, Is.EqualTo(original.createdAt));
            Assert.That(retained.customName, Is.EqualTo(original.customName));
            Assert.That(RawExpiry(reopened), Is.EqualTo(otherTag));
            Assert.That(hooks.Calls, Is.EqualTo(new[]
            {
                "before-tag:target:2", "before-add:new-item", "after-tag:target:2", "after-add:new-item"
            }));
        }

        [TestCase("tag", ItemDatabaseErrorCode.RevisionConflict)]
        [TestCase("revision", ItemDatabaseErrorCode.RevisionConflict)]
        [TestCase("item-id", ItemDatabaseErrorCode.RevisionConflict)]
        [TestCase("missing-add", ItemDatabaseErrorCode.DefinitionNotFound)]
        [TestCase("occupied", ItemDatabaseErrorCode.DuplicateItemKey)]
        [TestCase("implicit-key", ItemDatabaseErrorCode.InvalidItemKey)]
        [TestCase("quantity", ItemDatabaseErrorCode.InvalidQuantity)]
        [TestCase("implicit-time", ItemDatabaseErrorCode.InvalidOperationContext)]
        [TestCase("stackable", ItemDatabaseErrorCode.ImmutableStackIdentity)]
        public async Task Rejection_DoesNotWriteOrPublish(string reason, ItemDatabaseErrorCode error)
        {
            var context = _inventory.Syncer.CreateContext("rejected");
            if (reason == "revision")
            {
                Assert.That((await _inventory.Queue.EnqueueAsync(new AddOperation(
                    new AddItemRequest("booster", requestedKey: "other"), null, CancellationToken.None))).IsDurable, Is.True);
            }

            int writes = _inventory.Transport.Writes;
            if (reason == "stackable")
            {
                var stack = _inventory.Create<StackableTag>();
                stack.MaxStack = 10;
                _inventory.Booster.Metadata.Tags = new TagDefinition[] { stack, _inventory.Create<WeaponTag>() };
            }
            int publications = 0;
            _inventory.Engine.MutationCommitted += _ => publications++;
            AddItemRequest add = reason switch
            {
                "missing-add" => new AddItemRequest("missing", requestedKey: NewKey, createdAtUtc: _inventory.Now),
                "occupied" => NewItem(Target),
                "implicit-key" => new AddItemRequest("booster", createdAtUtc: _inventory.Now),
                "quantity" => new AddItemRequest("booster", 2, NewKey, createdAtUtc: _inventory.Now),
                "implicit-time" => new AddItemRequest("booster", requestedKey: NewKey),
                _ => NewItem()
            };
            ItemOperationResult rejected = await Run(context, expected: reason == "tag" ? 99 : 1,
                itemId: reason == "item-id" ? "booster" : "coin", add: add);
            Assert.That(rejected.ErrorCode, Is.EqualTo(error));
            Assert.That(_inventory.Transport.Writes, Is.EqualTo(writes));
            Assert.That(publications, Is.Zero);
            Assert.That(Attack(), Is.EqualTo(1));
            Assert.That(HasNewItem(), Is.False);
        }

        [TestCase("before-write")]
        [TestCase("after-write")]
        [TestCase("readback")]
        public async Task StorageFailure_ReopensOldOrCompleteCommitBeforeReplay(string failure)
        {
            var hooks = new Hooks();
            var pipeline = new InventoryMiddlewarePipeline();
            pipeline.Register(hooks);
            var context = _inventory.Syncer.CreateContext("unverified");
            int publications = 0;
            _inventory.Engine.MutationCommitted += _ => publications++;
            int writes = _inventory.Transport.Writes;
            string expiry = StoredExpiry(context.ExpectedRevision);
            InventoryItem target = _inventory.Engine.GetItem(Target).Value;
            bool persisted = failure != "before-write";
            _inventory.Transport.FailBeforeWrite = !persisted;
            _inventory.Transport.FailAfterWrite = failure == "after-write";
            _inventory.Transport.FailReadback = failure == "readback";

            ItemOperationResult result = await Run(context, pipeline: pipeline);

            Assert.That(result.Status, Is.EqualTo(ItemOperationStatus.Indeterminate));
            Assert.That(_inventory.Queue.RequiresRecovery, Is.True);
            Assert.That(_inventory.Transport.Writes, Is.EqualTo(writes + (persisted ? 1 : 0)));
            Assert.That(_inventory.Syncer.CommittedRevision, Is.EqualTo(context.ExpectedRevision));
            Assert.That(Attack(), Is.EqualTo(1));
            Assert.That(HasNewItem(), Is.False);
            Assert.That(publications, Is.Zero);
            Assert.That(hooks.Calls, Is.EqualTo(new[] { "before-tag:target:2", "before-add:new-item" }));

            await _inventory.StopAsync();
            _inventory.Transport.FailBeforeWrite = false;
            _inventory.Transport.FailAfterWrite = false;
            _inventory.Transport.FailReadback = false;
            InventoryTestHarness reopened = await WithinTimeout(Reopen(_inventory.Transport));
            try
            {
                int writesAfterLoad = _inventory.Transport.Writes;
                Assert.That(writesAfterLoad, Is.EqualTo(writes + (persisted ? 2 : 1))); // Includes Load re-ack.
                Assert.That(reopened.Syncer.CommittedRevision, Is.EqualTo(context.ExpectedRevision + (persisted ? 1 : 0)));
                Assert.That(Attack(reopened), Is.EqualTo(persisted ? 2 : 1));
                Assert.That(RawExpiry(reopened), Is.EqualTo(expiry));
                Assert.That(StoredExpiry(reopened.Syncer.CommittedRevision), Is.EqualTo(expiry));
                InventoryItem retained = reopened.Engine.GetItem(Target).Value;
                Assert.That((retained.key, retained.itemId, retained.customName, retained.createdAt),
                    Is.EqualTo((target.key, target.itemId, target.customName, target.createdAt)));
                ItemDatabaseCommitReceipt receipt = reopened.Syncer.FindReceipt(context.OperationId);
                if (!persisted)
                {
                    Assert.That(receipt, Is.Null);
                    Assert.That(HasNewItem(reopened), Is.False);
                    hooks.Calls.Clear();
                    ItemOperationResult retry = await WithinTimeout(Run(context, pipeline: pipeline, inventory: reopened));
                    Assert.That(retry.IsDurable && !retry.WasReplay, Is.True);
                    Assert.That(retry.CommittedVersion, Is.EqualTo(context.ExpectedRevision + 1));
                    Assert.That(Attack(reopened), Is.EqualTo(2));
                    Assert.That(HasNewItem(reopened), Is.True);
                    Assert.That(_inventory.Transport.Writes, Is.EqualTo(writesAfterLoad + 1));
                    Assert.That(hooks.Calls, Is.EqualTo(new[]
                    {
                        "before-tag:target:2", "before-add:new-item", "after-tag:target:2", "after-add:new-item"
                    }));
                    return;
                }

                Assert.That(receipt, Is.Not.Null);
                Assert.That(receipt.revision, Is.EqualTo(context.ExpectedRevision + 1));
                Assert.That(receipt.deltas.Single().key, Is.EqualTo(NewKey));
                InventoryItem award = reopened.Engine.GetItem(NewKey).Value;
                Assert.That((award.key, award.itemId, award.customName, award.createdAt),
                    Is.EqualTo((NewKey, "booster", "new name", _inventory.Now)));
                Assert.That(reopened.Engine.GetTagData<WeaponData>(NewKey, typeof(WeaponTag)).atk, Is.EqualTo(9));
                hooks.Calls.Clear();
                ItemOperationResult replay = await WithinTimeout(Run(context, pipeline: pipeline, inventory: reopened));
                Assert.That(replay.IsDurable && replay.WasReplay, Is.True);
                Assert.That(_inventory.Transport.Writes, Is.EqualTo(writesAfterLoad));
                Assert.That(hooks.Calls, Is.Empty);
            }
            finally { await reopened.StopAsync(); }
        }

        [Test]
        public async Task SameTag_CreatesExactKeyOnceAndReplaysOriginalReceipt()
        {
            var hooks = new Hooks();
            var pipeline = new InventoryMiddlewarePipeline();
            pipeline.Register(hooks);
            var context = _inventory.Syncer.CreateContext("same-tag");
            int writes = _inventory.Transport.Writes;
            ItemOperationResult committed = await Run(context, replacement: 1, pipeline: pipeline);
            ItemOperationResult replay = await Run(context, replacement: 1, pipeline: pipeline);
            Assert.That(committed.IsDurable && replay.IsDurable && replay.WasReplay, Is.True);
            Assert.That(replay.CommittedVersion, Is.EqualTo(committed.CommittedVersion));
            Assert.That(replay.Deltas.Single().Key, Is.EqualTo(NewKey));
            Assert.That(_inventory.Engine.GetItem(NewKey).Value.customName, Is.EqualTo("new name"));
            Assert.That(_inventory.Engine.GetTagData<WeaponData>(NewKey, typeof(WeaponTag)).atk, Is.EqualTo(9));
            Assert.That((await Run(context, replacement: 1, add: NewItem(timestamp: _inventory.Now.AddSeconds(1)))).ErrorCode,
                Is.EqualTo(ItemDatabaseErrorCode.OperationIdConflict));
            Assert.That((await Run(context, replacement: 1, add: NewItem(attack: 10))).ErrorCode,
                Is.EqualTo(ItemDatabaseErrorCode.OperationIdConflict));
            Assert.That((await Run(context, expected: 2, replacement: 1)).ErrorCode,
                Is.EqualTo(ItemDatabaseErrorCode.OperationIdConflict));
            Assert.That((await Run(context, replacement: 1, add: NewItem("another-key"))).ErrorCode,
                Is.EqualTo(ItemDatabaseErrorCode.OperationIdConflict));
            Assert.That((await Run(_inventory.Syncer.CreateContext("new-attempt"), replacement: 1)).ErrorCode,
                Is.EqualTo(ItemDatabaseErrorCode.DuplicateItemKey));
            Assert.That(_inventory.Transport.Writes, Is.EqualTo(writes + 1));
            Assert.That(_inventory.Engine.GetQuantity("booster"), Is.EqualTo(1));
            Assert.That(Attack(), Is.EqualTo(1));
            Assert.That(hooks.Calls, Is.EqualTo(new[] { "before-add:new-item", "after-add:new-item" }));
        }

        [TestCase(1)]
        [TestCase(3)]
        public async Task BeforeTagRewrite_RejectsWithoutSaveOrPublication(int rewritten)
        {
            var hooks = new Hooks { EditTag = tag => tag.atk = rewritten };
            await AssertMiddlewareRejection(hooks, ItemDatabaseErrorCode.InvalidTagData, 2,
                "before-tag:target:2", "before-add:new-item");
        }

        [Test]
        public async Task BeforeAddMakesDefinitionStackable_RejectsWithoutSaveOrPublication()
        {
            var stack = _inventory.Create<StackableTag>();
            stack.MaxStack = 10;
            TagDefinition weapon = _inventory.Booster.Metadata.Tags.Single();
            var hooks = new Hooks
            {
                EditDefinition = () => _inventory.Booster.Metadata.Tags = new[] { weapon, stack }
            };
            await AssertMiddlewareRejection(hooks, ItemDatabaseErrorCode.ImmutableStackIdentity, 2,
                "before-tag:target:2", "before-add:new-item");
        }

        [TestCase(1)]
        [TestCase(2)]
        public async Task BeforeAddRemovesUnrelatedTargetTag_RejectsWithoutSaveOrPublication(int replacement)
        {
            TagDefinition[] original = _inventory.Coin.Metadata.Tags;
            var hooks = new Hooks
            {
                EditDefinition = () => _inventory.Coin.Metadata.Tags = original.Where(tag => tag is WeaponTag).ToArray()
            };
            try
            {
                string[] calls = replacement == 1
                    ? new[] { "before-add:new-item" }
                    : new[] { "before-tag:target:2", "before-add:new-item" };
                await AssertMiddlewareRejection(hooks, ItemDatabaseErrorCode.TagNotAllowed, replacement, calls);
            }
            finally { _inventory.Coin.Metadata.Tags = original; }
        }

        private async Task AssertMiddlewareRejection(Hooks hooks, ItemDatabaseErrorCode expected,
            int replacement, params string[] calls)
        {
            var pipeline = new InventoryMiddlewarePipeline();
            pipeline.Register(hooks);
            var context = _inventory.Syncer.CreateContext("middleware-rejected");
            int writes = _inventory.Transport.Writes;
            int publications = 0;
            _inventory.Engine.MutationCommitted += _ => publications++;
            Assert.That((await Run(context, replacement: replacement, pipeline: pipeline)).ErrorCode, Is.EqualTo(expected));
            Assert.That(_inventory.Transport.Writes, Is.EqualTo(writes));
            Assert.That(publications, Is.Zero);
            Assert.That(_inventory.Syncer.FindReceipt(context.OperationId), Is.Null);
            Assert.That(Attack(), Is.EqualTo(1));
            Assert.That(HasNewItem(), Is.False);
            Assert.That(hooks.Calls, Is.EqualTo(calls));
        }

        [Test]
        public async Task PersistedQuarantine_ReservesNewKey()
        {
            ItemDatabaseState state = _inventory.Engine.CaptureSnapshot().State;
            state.revision++;
            state.quarantine.Add(new QuarantinedInventoryItem
            {
                item = new InventoryItem(NewKey, "missing", "quarantined", _inventory.Now),
                tags = new List<InventoryTagEntry>(),
                reason = "unknown item"
            });
            await _inventory.Syncer.PersistAsync(state, null);
            await _inventory.StopAsync();
            InventoryTestHarness reopened = await Reopen(_inventory.Transport);
            try
            {
                int writes = _inventory.Transport.Writes;
                Assert.That(reopened.Engine.CaptureSnapshot().State.quarantine.Single().item.key, Is.EqualTo(NewKey));
                var context = reopened.Syncer.CreateContext("quarantine-collision");
                Assert.That((await Run(context, inventory: reopened)).ErrorCode, Is.EqualTo(ItemDatabaseErrorCode.DuplicateItemKey));
                Assert.That(_inventory.Transport.Writes, Is.EqualTo(writes));
                Assert.That(reopened.Syncer.FindReceipt(context.OperationId), Is.Null);
                Assert.That(Attack(reopened), Is.EqualTo(1));
                Assert.That(HasNewItem(reopened), Is.False);
                Assert.That(reopened.Engine.CaptureSnapshot().State.quarantine.Single().item.customName, Is.EqualTo("quarantined"));
            }
            finally { await reopened.StopAsync(); }
        }

        [TestCase("null-expected")]
        [TestCase("null-replacement")]
        [TestCase("unmapped")]
        [TestCase("mismatched")]
        public async Task PublicTagValidation_RejectsBeforeDirectorLookup(string invalid)
        {
            ITagData expected = invalid == "null-expected" ? null : new WeaponData { atk = 1 };
            ITagData replacement = invalid switch
            {
                "null-replacement" => null,
                "unmapped" => new UnmappedData(),
                "mismatched" => new StackableData { count = 1 },
                _ => new WeaponData { atk = 2 }
            };
            ItemOperationResult result = await ItemDatabase.TrySetTagAndAddNewItemAsync(Target, "coin", expected,
                replacement, NewItem(), default);
            Assert.That(result.ErrorCode, Is.EqualTo(ItemDatabaseErrorCode.InvalidTagData));
        }

        private async Task<InventoryTestHarness> Reopen(IItemDatabaseSnapshotTransport transport)
        {
            var reopened = new InventoryTestHarness { Transport = _inventory.Transport, Now = _inventory.Now };
            reopened.Engine = new ItemDatabaseEngine(new Dictionary<string, ItemDefinition>
            {
                ["coin"] = _inventory.Coin,
                ["booster"] = _inventory.Booster
            }, () => reopened.Now);
            reopened.Syncer = new ItemDatabaseSyncer(transport, InventoryTestHarness.SaveKey);
            reopened.Engine.Hydrate(await reopened.Syncer.LoadAsync());
            reopened.Queue = new ItemDatabaseCommitQueue(reopened.Engine, reopened.Syncer);
            reopened.Queue.Start();
            return reopened;
        }

        private static async Task WithinTimeout(Task task)
        {
            if (await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5))) != task)
                throw new TimeoutException("The inventory test operation did not complete.");
            await task;
        }

        private static async Task<T> WithinTimeout<T>(Task<T> task)
        {
            await WithinTimeout((Task)task);
            return await task;
        }

        private sealed class HeldReadbackTransport : IItemDatabaseSnapshotTransport
        {
            private readonly MemorySnapshotTransport _inner;
            internal bool HoldReadback;
            internal readonly TaskCompletionSource<bool> Started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal readonly TaskCompletionSource<bool> Release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            internal HeldReadbackTransport(MemorySnapshotTransport inner) => _inner = inner;
            public Task<bool> ExistsAsync(string key, CancellationToken ct) => _inner.ExistsAsync(key, ct);
            public Task WriteAsync(string key, ItemDatabaseStoredEnvelope envelope, CancellationToken ct)
                => _inner.WriteAsync(key, envelope, ct);
            public async Task<ItemDatabaseStoredEnvelope> ReadAsync(string key, CancellationToken ct)
            {
                if (HoldReadback)
                {
                    Started.TrySetResult(true);
                    await Release.Task;
                }
                return await _inner.ReadAsync(key, ct);
            }
        }

        private sealed class UnmappedData : ITagData { }

        private int Attack(InventoryTestHarness inventory = null)
            => (inventory ?? _inventory).Engine.GetTagData<WeaponData>(Target, typeof(WeaponTag)).atk;
        private bool HasNewItem(InventoryTestHarness inventory = null)
            => (inventory ?? _inventory).Engine.GetItem(NewKey).HasValue;
        private string RawExpiry(InventoryTestHarness inventory = null)
            => (inventory ?? _inventory).Engine.CaptureSnapshot().State.tags
            .Single(tag => tag.tagId == "expirable").jsonData;

        private string StoredExpiry(long revision) => _inventory.Transport.Files.Values
            .Select(json => JsonUtility.FromJson<ItemDatabaseStoredEnvelope>(json).Decode())
            .Single(document => document.state.revision == revision).state.tags
            .Single(tag => tag.key == Target && tag.tagId == "expirable").jsonData;

        private AddItemRequest NewItem(string key = NewKey, int attack = 9, DateTime? timestamp = null)
            => new AddItemRequest("booster", requestedKey: key, customName: "new name",
                createdAtUtc: timestamp ?? _inventory.Now, initialTags: new[] { new WeaponData { atk = attack } });

        private Task<ItemOperationResult> Run(ItemDatabaseWriteContext context, int expected = 1, int replacement = 2,
            string itemId = "coin", AddItemRequest add = null, InventoryMiddlewarePipeline pipeline = null,
            InventoryTestHarness inventory = null)
            => (inventory ?? _inventory).Queue.EnqueueAsync(new SetTagAndAddNewItemOperation(Target, itemId,
                ItemTagDataSerializer.Capture(new WeaponData { atk = expected }),
                ItemTagDataSerializer.Capture(new WeaponData { atk = replacement }),
                add ?? NewItem(), pipeline, CancellationToken.None, context));

        [ItemDatabaseMiddleware]
        private sealed class Hooks : IItemDatabaseBeforeSetTagMiddleware, IItemDatabaseAfterSetTagMiddleware,
            IItemDatabaseBeforeAddMiddleware, IItemDatabaseAfterAddMiddleware,
            IItemDatabaseBeforeRemoveMiddleware, IItemDatabaseAfterRemoveMiddleware
        {
            internal readonly List<string> Calls = new List<string>();
            internal Action<WeaponData> EditTag;
            internal Action EditDefinition;
            public int Priority => 500;
            public void OnBeforeSetTag(string key, Type type, ITagData data)
            {
                var weapon = (WeaponData)data;
                Calls.Add($"before-tag:{key}:{weapon.atk}");
                EditTag?.Invoke(weapon);
            }
            public void OnAfterSetTag(string key, Type type, ITagData data)
                => Calls.Add($"after-tag:{key}:{((WeaponData)data).atk}");
            public void OnBeforeAdd(InventoryItem item)
            {
                Calls.Add($"before-add:{item.key}");
                EditDefinition?.Invoke();
            }
            public void OnAfterAdd(InventoryItem item) => Calls.Add($"after-add:{item.key}");
            public void OnBeforeRemove(string key) => Calls.Add($"before-remove:{key}");
            public void OnAfterRemove(string key) => Calls.Add($"after-remove:{key}");
        }
    }
}
