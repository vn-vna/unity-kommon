using System;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Com.Scheherazade.Common.DataSync;
using NUnit.Framework;

namespace Com.Scheherazade.Common.ItemDatabase.Tests
{
    public sealed class AcknowledgedStorageTests
    {
        private sealed class Adapter : ISaveAdapter
        {
            internal byte[] Payload;
            internal bool FailWrite;
            internal int Reads;
            public string AdapterId => "isolated-ack-test";
            public TimeSpan ReadTimeout => TimeSpan.FromSeconds(3);
            public bool IsAvailable => true;
            public SaveAdapterFeature SupportedFeatures => SaveAdapterFeature.Read | SaveAdapterFeature.Write;
            public Task<bool> InitializeAsync() => Task.FromResult(true);
            public void Reset() { }
            public Task<Stream> OpenReadAsync(string key, CancellationToken ct = default)
            {
                Reads++;
                return Task.FromResult<Stream>(new MemoryStream(Payload, writable: false));
            }
            public async Task WriteAsync(string key, Stream data, CancellationToken ct = default)
            {
                using var buffer = new MemoryStream();
                await data.CopyToAsync(buffer);
                Payload = buffer.ToArray();
                if (FailWrite) throw new IOException("Injected flush failure after cached bytes became readable.");
            }
            public Task<bool> DeleteAsync(string key, CancellationToken ct = default) => Task.FromResult(false);
            public Task<bool> ExistsAsync(string key, CancellationToken ct = default) => Task.FromResult(Payload != null);
            public Task<DateTime?> GetLastWriteTimeAsync(string key, CancellationToken ct = default) => Task.FromResult<DateTime?>(null);
        }

        private static Task Write(Adapter adapter, bool acknowledge)
        {
            MethodInfo method = typeof(DataSyncDirector).GetMethod("WriteAndVerifyStrictAdapterAsync", BindingFlags.Static | BindingFlags.NonPublic);
            return (Task)method.Invoke(null, new object[] { adapter, "isolated", Encoding.UTF8.GetBytes("payload"), CancellationToken.None, acknowledge });
        }

        [Test]
        public void MatchingReadback_CannotMaskFlushFailureInAcknowledgedMode()
        {
            var adapter = new Adapter { FailWrite = true };
            Assert.ThrowsAsync<SaveAdapterException>(async () => await Write(adapter, true));
            Assert.That(adapter.Payload, Is.Not.Empty);
            Assert.That(adapter.Reads, Is.Zero);
        }

        [Test]
        public async Task SuccessfulAcknowledgedWrite_AlsoVerifiesReadback()
        {
            var adapter = new Adapter();
            await Write(adapter, true);
            Assert.That(adapter.Reads, Is.GreaterThan(0));
        }

        [Test]
        public void GroupPolicy_PropagatesAcknowledgementRequirement()
        {
            var adapter = new Adapter { FailWrite = true };
            MethodInfo method = typeof(DataSyncDirector).GetMethod("WriteStrictPayloadToGroupsAsync", BindingFlags.Static | BindingFlags.NonPublic);
            var groups = new[] { new ISaveAdapter[] { adapter } };
            Task pending = (Task)method.Invoke(null, new object[]
            {
                "isolated", Encoding.UTF8.GetBytes("payload"), groups, groups, CancellationToken.None, true
            });
            Assert.ThrowsAsync<SaveAdapterException>(async () => await pending);
        }

        [Test]
        public async Task Reload_ReacknowledgesRecoveredSnapshotBeforeExposingReceipts()
        {
            InventoryTestHarness inventory = await InventoryTestHarness.CreateAsync();
            try
            {
                await inventory.AddAsync(1);
                int writes = inventory.Transport.Writes;
                var reopened = new ItemDatabaseSyncer(inventory.Transport, InventoryTestHarness.SaveKey);
                await reopened.LoadAsync();
                Assert.That(inventory.Transport.Writes, Is.EqualTo(writes + 1));
                await reopened.StopAsync();
                inventory.Transport.FailBeforeWrite = true;
                var failed = new ItemDatabaseSyncer(inventory.Transport, InventoryTestHarness.SaveKey);
                Assert.ThrowsAsync<IOException>(async () => await failed.LoadAsync());
            }
            finally { await inventory.StopAsync(); inventory.Dispose(); }
        }
    }
}
