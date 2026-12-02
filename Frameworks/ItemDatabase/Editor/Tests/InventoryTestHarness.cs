using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

[assembly: InternalsVisibleTo("Com.Scheherazade.Economy.EditorTests")]

namespace Com.Scheherazade.Common.ItemDatabase.Tests
{
    internal sealed class MemorySnapshotTransport : IItemDatabaseSnapshotTransport
    {
        internal readonly Dictionary<string, string> Files = new Dictionary<string, string>();
        internal bool FailBeforeWrite;
        internal bool FailAfterWrite;
        internal bool FailReadback;
        internal int Writes;
        internal TaskCompletionSource<bool> WriteStarted;
        internal TaskCompletionSource<bool> ReleaseWrite;

        public Task<bool> ExistsAsync(string key, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(Files.ContainsKey(key));
        }
        public Task<ItemDatabaseStoredEnvelope> ReadAsync(string key, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (FailReadback) throw new IOException("Injected readback failure.");
            return Task.FromResult(JsonUtility.FromJson<ItemDatabaseStoredEnvelope>(Files[key]));
        }
        public async Task WriteAsync(string key, ItemDatabaseStoredEnvelope envelope, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            WriteStarted?.TrySetResult(true);
            if (ReleaseWrite != null) await ReleaseWrite.Task;
            if (FailBeforeWrite) throw new IOException("Injected disk-full/write failure.");
            Files[key] = JsonUtility.ToJson(envelope);
            Writes++;
            if (FailAfterWrite) throw new IOException("Injected lost acknowledgement after replacement.");
        }
        internal void BlockWrites()
        {
            WriteStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            ReleaseWrite = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    internal sealed class InventoryTestHarness : IDisposable
    {
        internal readonly List<UnityEngine.Object> Objects = new List<UnityEngine.Object>();
        internal MemorySnapshotTransport Transport;
        internal ItemDatabaseEngine Engine;
        internal ItemDatabaseSyncer Syncer;
        internal ItemDatabaseCommitQueue Queue;
        internal ItemDefinition Coin;
        internal ItemDefinition Booster;
        internal DateTime Now = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        internal const string SaveKey = "isolated_inventory_test";

        internal static async Task<InventoryTestHarness> CreateAsync(MemorySnapshotTransport transport = null)
        {
            var harness = new InventoryTestHarness { Transport = transport ?? new MemorySnapshotTransport() };
            try
            {
                harness.Coin = harness.Definition("coin", 10, true);
                harness.Booster = harness.Definition("booster", 10, false);
                harness.Engine = new ItemDatabaseEngine(new Dictionary<string, ItemDefinition>
                {
                    ["coin"] = harness.Coin,
                    ["booster"] = harness.Booster
                }, () => harness.Now);
                harness.Syncer = new ItemDatabaseSyncer(harness.Transport, SaveKey);
                ItemDatabaseState state = await harness.Syncer.LoadAsync();
                harness.Engine.Hydrate(state);
                harness.Queue = new ItemDatabaseCommitQueue(harness.Engine, harness.Syncer);
                harness.Queue.Start();
                return harness;
            }
            catch { harness.Dispose(); throw; }
        }

        internal ItemDefinition Definition(string id, int capacity, bool expirable)
        {
            ItemDefinition definition = Create<ItemDefinition>();
            definition.ItemId = id;
            ItemMetadata metadata = Create<ItemMetadata>();
            StackableTag stack = Create<StackableTag>();
            stack.MaxStack = capacity;
            metadata.Tags = expirable
                ? new TagDefinition[] { stack, Create<ExpirableTag>() }
                : new TagDefinition[] { stack };
            definition.Metadata = metadata;
            return definition;
        }

        internal T Create<T>() where T : ScriptableObject
        {
            T value = ScriptableObject.CreateInstance<T>();
            Objects.Add(value);
            return value;
        }

        internal Task<ItemOperationResult> AddAsync(int amount, ItemDatabaseWriteContext? context = null, string id = "coin")
            => Queue.EnqueueAsync(new AddOperation(new AddItemRequest(id, amount), null, CancellationToken.None, context));

        internal Task<ItemOperationResult> ConsumeAsync(int amount, ItemDatabaseWriteContext? context = null)
            => Queue.EnqueueAsync(new ConsumeOperation("coin", amount, CancellationToken.None, context));

        internal Task<ItemOperationResult> ExchangeAsync(InventoryExchangeRequest request, ItemDatabaseWriteContext? context = null)
            => Queue.EnqueueAsync(new ExchangeOperation(request, null, CancellationToken.None, context));

        internal async Task StopAsync()
        {
            Transport.ReleaseWrite?.TrySetResult(true);
            if (Queue != null) await Queue.StopAsync();
            if (Syncer != null) await Syncer.StopAsync();
        }

        public void Dispose()
        {
            foreach (UnityEngine.Object value in Objects) UnityEngine.Object.DestroyImmediate(value);
            Objects.Clear();
        }
    }
}
