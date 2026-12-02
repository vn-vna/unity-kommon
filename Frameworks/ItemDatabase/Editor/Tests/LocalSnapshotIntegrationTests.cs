using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Com.Scheherazade.Common.DataSync;
using NUnit.Framework;
using UnityEngine;

namespace Com.Scheherazade.Common.ItemDatabase.Tests
{
    public sealed class LocalSnapshotIntegrationTests
    {
        private sealed class LocalTransport : IItemDatabaseSnapshotTransport
        {
            internal LocalSaveAdapter Adapter;
            public Task<bool> ExistsAsync(string key, CancellationToken ct) => Adapter.ExistsAsync(key, ct);
            public async Task<ItemDatabaseStoredEnvelope> ReadAsync(string key, CancellationToken ct)
            {
                using Stream stream = await Adapter.OpenReadAsync(key, ct);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                return JsonUtility.FromJson<ItemDatabaseStoredEnvelope>(await reader.ReadToEndAsync());
            }
            public async Task WriteAsync(string key, ItemDatabaseStoredEnvelope envelope, CancellationToken ct)
            {
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(JsonUtility.ToJson(envelope)));
                await Adapter.WriteAsync(key, stream, ct);
            }
        }

        [Test]
        public async Task ExistingLocalAdapter_RoundTripsCommittedStateAndReceipt()
        {
            string key = "inventory_isolated_test_" + Guid.NewGuid().ToString("N");
            LocalSaveAdapter adapter = ScriptableObject.CreateInstance<LocalSaveAdapter>();
            InventoryTestHarness harness = await InventoryTestHarness.CreateAsync();
            var transport = new LocalTransport { Adapter = adapter };
            var syncer = new ItemDatabaseSyncer(transport, key);
            ItemDatabaseCommitQueue queue = null;
            try
            {
                await syncer.LoadAsync();
                queue = new ItemDatabaseCommitQueue(harness.Engine, syncer);
                ItemDatabaseWriteContext context = syncer.CreateContext("disk-reward");
                ItemOperationResult committed = await queue.EnqueueAsync(new AddOperation(new AddItemRequest("coin", 25), null, CancellationToken.None, context));
                Assert.That(committed.IsDurable, Is.True);
                await queue.StopAsync();
                await syncer.StopAsync();
                var reopened = new ItemDatabaseSyncer(transport, key);
                ItemDatabaseState state = await reopened.LoadAsync();
                Assert.That(state.items.Count, Is.EqualTo(3));
                Assert.That(reopened.FindReceipt("disk-reward").Restore(reopened.StoreId).WasReplay, Is.True);
                Assert.That(state.revision, Is.EqualTo(1));
                await reopened.StopAsync();
            }
            finally
            {
                if (queue != null) await queue.StopAsync();
                await syncer.StopAsync();
                for (int i = 0; i < 3; i++) await adapter.DeleteAsync(key + ".commit." + i);
                await harness.StopAsync();
                harness.Dispose();
                UnityEngine.Object.DestroyImmediate(adapter);
            }
        }
    }
}
