using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Com.Scheherazade.Common.Logging;

namespace Com.Scheherazade.Common.ItemDatabase
{
    internal abstract class CommitOperation
    {
        private readonly TaskCompletionSource<ItemOperationResult> _completion
            = new TaskCompletionSource<ItemOperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);

        internal CancellationToken CancellationToken { get; }
        internal ItemDatabaseWriteContext? Context { get; }
        internal string OperationId { get; }
        internal Task<ItemOperationResult> CompletionTask => _completion.Task;
        internal virtual bool IsBarrier => false;
        internal virtual bool IsMaintenance => false;

        protected CommitOperation(CancellationToken ct, ItemDatabaseWriteContext? context = null)
        {
            CancellationToken = ct;
            Context = context;
            OperationId = context?.OperationId ?? Guid.NewGuid().ToString("N");
        }

        internal abstract ItemOperationResult Prepare(ItemDatabaseEngine candidate);
        internal virtual void AfterCommit(ItemDatabaseEngine engine, ItemOperationResult result) { }
        protected abstract void Describe(BinaryWriter writer);
        internal void Complete(ItemOperationResult result) => _completion.TrySetResult(result);

        internal string Fingerprint(ItemDatabaseWriteContext context)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write(GetType().Name);
            writer.Write(context.StoreId);
            writer.Write(context.ExpectedRevision);
            Describe(writer);
            writer.Flush();
            return ItemDatabaseIntegrity.Hash(Convert.ToBase64String(stream.ToArray()));
        }

        protected static void Text(BinaryWriter writer, string value)
        {
            writer.Write(value != null);
            if (value != null) writer.Write(value);
        }

        protected static void AddDescription(BinaryWriter writer, AddItemRequest request)
        {
            writer.Write(request != null);
            if (request == null) return;
            Text(writer, request.ItemId);
            writer.Write(request.Quantity);
            Text(writer, request.CustomName);
            Text(writer, request.HasExplicitKey ? request.RequestedKey : null);
            writer.Write(request.HasExplicitCreatedAt);
            if (request.HasExplicitCreatedAt) writer.Write(request.CreatedAtUtc.Ticks);
            var tags = new List<CapturedTagData>(request.CapturedTags);
            tags.Sort((left, right) => string.CompareOrdinal(left.TagDefinitionType.FullName, right.TagDefinitionType.FullName));
            writer.Write(tags.Count);
            foreach (CapturedTagData tag in tags)
            {
                Text(writer, tag.TagDefinitionType.AssemblyQualifiedName);
                Text(writer, tag.Json);
            }
        }
    }

    internal sealed class AddOperation : CommitOperation
    {
        private readonly AddItemRequest _request;
        private readonly InventoryMiddlewarePipeline _pipeline;
        internal AddOperation(AddItemRequest request, InventoryMiddlewarePipeline pipeline, CancellationToken ct,
            ItemDatabaseWriteContext? context = null) : base(ct, context)
        {
            _request = request;
            _pipeline = pipeline;
        }
        internal override ItemOperationResult Prepare(ItemDatabaseEngine candidate)
        {
            if (_request != null) _pipeline?.BeforeAdd(_request.CreateInventoryItem(_request.RequestedKey));
            return candidate.ApplyAdd(_request);
        }
        protected override void Describe(BinaryWriter writer) => AddDescription(writer, _request);
        internal override void AfterCommit(ItemDatabaseEngine engine, ItemOperationResult result)
        {
            foreach (ItemStackDelta delta in result.Deltas)
            {
                InventoryItem? item = engine.GetItem(delta.Key);
                if (item.HasValue) _pipeline?.AfterAdd(item.Value);
            }
        }
    }

    internal sealed class RemoveOperation : CommitOperation
    {
        private readonly string _key;
        private readonly InventoryMiddlewarePipeline _pipeline;
        internal RemoveOperation(string key, InventoryMiddlewarePipeline pipeline, CancellationToken ct,
            ItemDatabaseWriteContext? context = null) : base(ct, context)
        {
            _key = key;
            _pipeline = pipeline;
        }
        protected override void Describe(BinaryWriter writer) => Text(writer, _key);
        internal override ItemOperationResult Prepare(ItemDatabaseEngine candidate)
        {
            _pipeline?.BeforeRemove(_key);
            return candidate.ApplyRemove(_key);
        }
        internal override void AfterCommit(ItemDatabaseEngine engine, ItemOperationResult result)
        {
            if (result.Status == ItemOperationStatus.Succeeded) _pipeline?.AfterRemove(_key);
        }
    }

    internal sealed class SetTagOperation : CommitOperation
    {
        private readonly string _key;
        private readonly Type _type;
        private readonly CapturedTagData _input;
        private readonly InventoryMiddlewarePipeline _pipeline;
        private CapturedTagData _prepared;
        internal SetTagOperation(string key, Type type, CapturedTagData data, InventoryMiddlewarePipeline pipeline,
            CancellationToken ct, ItemDatabaseWriteContext? context = null) : base(ct, context)
        {
            _key = key;
            _type = type;
            _input = data;
            _pipeline = pipeline;
        }
        protected override void Describe(BinaryWriter writer)
        {
            Text(writer, _key);
            Text(writer, _type?.AssemblyQualifiedName);
            Text(writer, _input.Json);
        }
        internal override ItemOperationResult Prepare(ItemDatabaseEngine candidate)
        {
            ITagData data = ItemTagDataSerializer.Deserialize(_input.Json, _input.DataType);
            _pipeline?.BeforeSetTag(_key, _type, data);
            _prepared = ItemTagDataSerializer.Capture(data);
            return candidate.ApplySetTag(_key, _type, _prepared);
        }
        internal override void AfterCommit(ItemDatabaseEngine engine, ItemOperationResult result)
        {
            _pipeline?.AfterSetTag(_key, _type, ItemTagDataSerializer.Deserialize(_prepared.Json, _prepared.DataType));
        }
    }

    internal sealed class SetTagAndAddNewItemOperation : CommitOperation
    {
        private readonly string _key;
        private readonly string _expectedItemId;
        private readonly CapturedTagData _expected;
        private readonly CapturedTagData _replacement;
        private readonly AddItemRequest _newItem;
        private readonly InventoryMiddlewarePipeline _pipeline;
        private bool _tagChanged;

        internal SetTagAndAddNewItemOperation(string key, string expectedItemId, CapturedTagData expected,
            CapturedTagData replacement, AddItemRequest newItem, InventoryMiddlewarePipeline pipeline,
            CancellationToken ct, ItemDatabaseWriteContext context) : base(ct, context)
        {
            _key = key;
            _expectedItemId = expectedItemId;
            _expected = expected;
            _replacement = replacement;
            _newItem = newItem;
            _pipeline = pipeline;
        }

        protected override void Describe(BinaryWriter writer)
        {
            Text(writer, _key);
            Text(writer, _expectedItemId);
            Text(writer, _expected.TagDefinitionType.AssemblyQualifiedName);
            Text(writer, _expected.DataType.AssemblyQualifiedName);
            Text(writer, _expected.Json);
            Text(writer, _replacement.DataType.AssemblyQualifiedName);
            Text(writer, _replacement.Json);
            AddDescription(writer, _newItem);
        }

        internal override ItemOperationResult Prepare(ItemDatabaseEngine candidate)
        {
            ItemOperationResult check = candidate.CheckExpectedTag(_key, _expectedItemId, _expected);
            if (!check.Succeeded) return check;

            // No actual edit: don't run tag middleware or rewrite matching stored JSON.
            ITagData data = null;
            if (!string.Equals(_expected.Json, _replacement.Json, StringComparison.Ordinal))
            {
                data = ItemTagDataSerializer.Deserialize(_replacement.Json, _replacement.DataType);
                _pipeline?.BeforeSetTag(_key, _replacement.TagDefinitionType, data);
            }
            if (_newItem != null) _pipeline?.BeforeAdd(_newItem.CreateInventoryItem(_newItem.RequestedKey));

            if (data != null)
            {
                CapturedTagData prepared = ItemTagDataSerializer.Capture(data);
                if (prepared.DataType != _replacement.DataType
                    || prepared.TagDefinitionType != _replacement.TagDefinitionType
                    || !string.Equals(prepared.Json, _replacement.Json, StringComparison.Ordinal))
                {
                    return ItemOperationResult.Rejected(ItemDatabaseErrorCode.InvalidTagData,
                        "Tag middleware changed the requested replacement.", candidate.MutationVersion);
                }
            }

            // Before hooks may change shared definitions, even for a same-tag award.
            // Rejection discards the candidate, not side effects outside it.
            check = candidate.CheckExpectedTag(_key, _expectedItemId, _expected, validateWholeItem: true);
            if (!check.Succeeded) return check;
            check = candidate.CheckNewItemRequest(_newItem);
            if (!check.Succeeded) return check;

            if (data != null)
            {
                ItemOperationResult tag = candidate.ApplySetTag(_key, _replacement.TagDefinitionType, _replacement);
                if (!tag.Succeeded) return tag;
                _tagChanged = tag.Status == ItemOperationStatus.Succeeded;
            }

            ItemOperationResult add = candidate.ApplyAdd(_newItem);
            if (!add.Succeeded) return add;
            if (add.Deltas.Count == 1)
            {
                ItemStackDelta delta = add.Deltas[0];
                if (delta.WasCreated && delta.PreviousQuantity == 0 && delta.CurrentQuantity == 1
                    && string.Equals(delta.Key, _newItem.RequestedKey, StringComparison.Ordinal)) return add;
            }

            return ItemOperationResult.Rejected(ItemDatabaseErrorCode.InternalFailure,
                "Add did not create exactly one item at the requested key.", candidate.MutationVersion);
        }

        internal override void AfterCommit(ItemDatabaseEngine engine, ItemOperationResult result)
        {
            try
            {
                if (_tagChanged)
                {
                    _pipeline?.AfterSetTag(_key, _replacement.TagDefinitionType,
                        ItemTagDataSerializer.Deserialize(_replacement.Json, _replacement.DataType));
                }
            }
            finally
            {
                InventoryItem? item = engine.GetItem(_newItem.RequestedKey);
                if (item.HasValue) _pipeline?.AfterAdd(item.Value);
            }
        }
    }

    internal sealed class RemoveTagOperation : CommitOperation
    {
        private readonly string _key;
        private readonly Type _type;
        internal RemoveTagOperation(string key, Type type, CancellationToken ct,
            ItemDatabaseWriteContext? context = null) : base(ct, context) { _key = key; _type = type; }
        protected override void Describe(BinaryWriter writer) { Text(writer, _key); Text(writer, _type?.AssemblyQualifiedName); }
        internal override ItemOperationResult Prepare(ItemDatabaseEngine candidate) => candidate.ApplyRemoveTag(_key, _type);
    }

    internal sealed class RemoveQuantityOperation : CommitOperation
    {
        private readonly string _key;
        private readonly int _quantity;
        internal RemoveQuantityOperation(string key, int quantity, CancellationToken ct,
            ItemDatabaseWriteContext? context = null) : base(ct, context) { _key = key; _quantity = quantity; }
        protected override void Describe(BinaryWriter writer) { Text(writer, _key); writer.Write(_quantity); }
        internal override ItemOperationResult Prepare(ItemDatabaseEngine candidate) => candidate.ApplyRemoveQuantity(_key, _quantity);
    }

    internal sealed class ConsumeOperation : CommitOperation
    {
        private readonly string _itemId;
        private readonly int _quantity;
        internal ConsumeOperation(string itemId, int quantity, CancellationToken ct,
            ItemDatabaseWriteContext? context = null) : base(ct, context) { _itemId = itemId; _quantity = quantity; }
        protected override void Describe(BinaryWriter writer) { Text(writer, _itemId); writer.Write(_quantity); }
        internal override ItemOperationResult Prepare(ItemDatabaseEngine candidate) => candidate.ApplyConsume(_itemId, _quantity);
    }

    internal sealed class ExchangeOperation : CommitOperation
    {
        private readonly InventoryExchangeRequest _request;
        private readonly InventoryMiddlewarePipeline _pipeline;
        internal ExchangeOperation(InventoryExchangeRequest request, InventoryMiddlewarePipeline pipeline,
            CancellationToken ct, ItemDatabaseWriteContext? context = null) : base(ct, context)
        {
            _request = request;
            _pipeline = pipeline;
        }
        protected override void Describe(BinaryWriter writer)
        {
            writer.Write(_request != null);
            if (_request == null) return;
            writer.Write(_request.Costs.Count);
            foreach (InventoryCost cost in _request.Costs) { Text(writer, cost.ItemId); writer.Write(cost.Quantity); }
            writer.Write(_request.Rewards.Count);
            foreach (AddItemRequest reward in _request.Rewards) AddDescription(writer, reward);
        }
        internal override ItemOperationResult Prepare(ItemDatabaseEngine candidate)
        {
            if (_request != null)
            {
                foreach (AddItemRequest reward in _request.Rewards)
                {
                    if (reward != null) _pipeline?.BeforeAdd(reward.CreateInventoryItem(reward.RequestedKey));
                }
            }
            ItemOperationResult result = candidate.ApplyExchange(_request);
            if (result.Succeeded)
            {
                foreach (ItemStackDelta delta in result.Deltas)
                {
                    if (delta.WasRemoved) _pipeline?.BeforeRemove(delta.Key);
                }
            }
            return result;
        }
        internal override void AfterCommit(ItemDatabaseEngine engine, ItemOperationResult result)
        {
            foreach (ItemStackDelta delta in result.Deltas)
            {
                if (delta.WasRemoved) _pipeline?.AfterRemove(delta.Key);
                if (delta.CurrentQuantity <= delta.PreviousQuantity) continue;
                InventoryItem? item = engine.GetItem(delta.Key);
                if (item.HasValue) _pipeline?.AfterAdd(item.Value);
            }
        }
    }

    internal sealed class ExpireItemsOperation : CommitOperation
    {
        private readonly DateTime _now;
        internal override bool IsMaintenance => true;
        internal ExpireItemsOperation(DateTime now, CancellationToken ct) : base(ct) { _now = now; }
        protected override void Describe(BinaryWriter writer) => writer.Write(_now.Ticks);
        internal override ItemOperationResult Prepare(ItemDatabaseEngine candidate) => candidate.ApplyExpire(_now);
    }

    internal sealed class BarrierOperation : CommitOperation
    {
        internal override bool IsBarrier => true;
        internal BarrierOperation(CancellationToken ct) : base(ct) { }
        protected override void Describe(BinaryWriter writer) { }
        internal override ItemOperationResult Prepare(ItemDatabaseEngine candidate) => ItemOperationResult.NoChange(candidate.MutationVersion);
    }

    /// <summary>Single bounded writer: prepare privately, persist, publish, then acknowledge.</summary>
    public sealed class ItemDatabaseCommitQueue
    {
        public event Action<Exception> PersistenceFailed;
        public bool RequiresRecovery { get; private set; }
        private readonly ItemDatabaseEngine _engine;
        private readonly ItemDatabaseSyncer _syncer;
        private readonly ConcurrentQueue<CommitOperation> _queue = new ConcurrentQueue<CommitOperation>();
        private readonly SemaphoreSlim _signal = new SemaphoreSlim(0);
        private readonly CancellationTokenSource _lifetime = new CancellationTokenSource();
        private readonly object _enqueueLock = new object();
        private Task _processor;
        private Task<ItemOperationResult> _terminalBarrier;
        private bool _accepting = true;
        private int _pending;

        internal ItemDatabaseCommitQueue(ItemDatabaseEngine engine, ItemDatabaseSyncer syncer)
        {
            _engine = engine ?? throw new ArgumentNullException(nameof(engine));
            _syncer = syncer ?? throw new ArgumentNullException(nameof(syncer));
        }

        internal void Start() { _processor ??= ProcessAsync(); }

        internal Task<ItemOperationResult> EnqueueAsync(CommitOperation operation)
        {
            if (operation == null) throw new ArgumentNullException(nameof(operation));
            lock (_enqueueLock)
            {
                if (!_accepting || RequiresRecovery)
                {
                    return Task.FromResult(ItemOperationResult.Rejected(
                        RequiresRecovery ? ItemDatabaseErrorCode.RecoveryRequired : ItemDatabaseErrorCode.ModuleUnavailable,
                        RequiresRecovery ? "Reload inventory before issuing more mutations." : "Inventory is stopping."
                    ));
                }
                if (!operation.IsBarrier && _pending >= ItemDatabaseLimits.MaxPendingCommands)
                {
                    return Task.FromResult(ItemOperationResult.Rejected(ItemDatabaseErrorCode.CapacityExceeded, "Inventory command queue is full."));
                }
                Start();
                Interlocked.Increment(ref _pending);
                _queue.Enqueue(operation);
                _signal.Release();
                return operation.CompletionTask;
            }
        }

        internal Task<ItemOperationResult> DrainAsync(CancellationToken ct = default) => EnqueueAsync(new BarrierOperation(ct));

        internal Task<ItemOperationResult> SealAndDrainAsync()
        {
            lock (_enqueueLock)
            {
                if (_terminalBarrier != null) return _terminalBarrier;
                _accepting = false;
                Start();
                var barrier = new BarrierOperation(CancellationToken.None);
                _terminalBarrier = barrier.CompletionTask;
                Interlocked.Increment(ref _pending);
                _queue.Enqueue(barrier);
                _signal.Release();
                return _terminalBarrier;
            }
        }

        internal async Task StopAsync()
        {
            await SealAndDrainAsync();
            _lifetime.Cancel();
            _signal.Release();
            if (_processor != null) await _processor;
        }

        private async Task ProcessAsync()
        {
            while (true)
            {
                await _signal.WaitAsync();
                while (_queue.TryDequeue(out CommitOperation operation))
                {
                    ItemOperationResult result;
                    try { result = await ExecuteAsync(operation); }
                    catch (OperationCanceledException) { result = ItemOperationResult.Cancelled(); }
                    catch (ItemDatabaseException exception)
                    {
                        result = ItemOperationResult.Rejected(exception.ErrorCode, exception.Message, _engine.MutationVersion);
                    }
                    catch (Exception exception) { result = ItemOperationResult.Failed(exception); }
                    Interlocked.Decrement(ref _pending);
                    operation.Complete(result);
                }
                if (_lifetime.IsCancellationRequested) return;
            }
        }

        private async Task<ItemOperationResult> ExecuteAsync(CommitOperation operation)
        {
            if (RequiresRecovery)
            {
                return ItemOperationResult.Rejected(ItemDatabaseErrorCode.RecoveryRequired, "Reload is required.");
            }
            operation.CancellationToken.ThrowIfCancellationRequested();
            if (operation.IsBarrier) return ItemOperationResult.NoChange(_engine.MutationVersion);

            ItemDatabaseWriteContext context = operation.Context ?? _syncer.CreateContext(operation.OperationId);
            if (!context.IsValid || context.StoreId != _syncer.StoreId)
            {
                return ItemOperationResult.Rejected(ItemDatabaseErrorCode.InvalidOperationContext, "Invalid inventory store/operation context.");
            }
            string fingerprint = operation.Fingerprint(context);
            ItemDatabaseCommitReceipt previous = _syncer.FindReceipt(context.OperationId);
            if (previous != null)
            {
                return previous.fingerprint == fingerprint
                    ? previous.Restore(_syncer.StoreId)
                    : ItemOperationResult.Rejected(ItemDatabaseErrorCode.OperationIdConflict, "Operation ID was already used with different inputs.");
            }
            if (context.ExpectedRevision != _engine.MutationVersion)
            {
                return ItemOperationResult.Rejected(ItemDatabaseErrorCode.RevisionConflict, "Inventory revision changed; reconcile before issuing a new request.", _engine.MutationVersion);
            }

            ItemDatabaseEngine candidate = _engine.CreateWorkingCopy();
            ItemOperationResult prepared = operation.Prepare(candidate);
            if (!prepared.Succeeded) return prepared;
            if (operation.IsMaintenance && prepared.Status == ItemOperationStatus.NoChange) return prepared;
            int createdStacks = 0;
            foreach (ItemStackDelta delta in prepared.Deltas) { if (delta.WasCreated) createdStacks++; }
            if (createdStacks > ItemDatabaseLimits.MaxNewStacksPerCommand)
            {
                return ItemOperationResult.Rejected(ItemDatabaseErrorCode.CapacityExceeded, "Command creates too many stacks.");
            }
            long revision = checked(context.ExpectedRevision + 1);
            candidate.SetPreparedRevision(revision);
            ItemOperationResult durable = prepared.AsDurable(revision, context);
            ItemDatabaseCommitReceipt receipt = ItemDatabaseCommitReceipt.Create(fingerprint, durable);
            operation.CancellationToken.ThrowIfCancellationRequested();
            try
            {
                await _syncer.PersistAsync(candidate.CaptureSnapshot().State, receipt);
                _engine.Publish(candidate, context.ExpectedRevision);
            }
            catch (Exception exception)
            {
                RequiresRecovery = true;
                try { PersistenceFailed?.Invoke(exception); }
                catch (Exception observer) { QuickLog.Error<ItemDatabaseCommitQueue>("Persistence observer failed: {0}", observer); }
                return ItemOperationResult.Indeterminate(context, exception);
            }
            try { operation.AfterCommit(_engine, durable); }
            catch (Exception exception) { QuickLog.Error<ItemDatabaseCommitQueue>("Post-commit observer failed: {0}", exception); }
            return durable;
        }
    }
}
