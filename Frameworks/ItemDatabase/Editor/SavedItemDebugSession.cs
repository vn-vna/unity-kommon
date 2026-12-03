using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Com.Scheherazade.Common.ItemDatabase.Editor
{
    internal sealed class SavedItemDebugSession
    {
        internal const string FixtureItem = "saved_item_debug_fixture";
        private const int SeedCount = 8;
        private const string Key = "item_db";
        private readonly SavedItemDebugFiles _files;

        internal SavedItemDebugSession(SavedItemDebugFiles files) => _files = files;

        internal sealed class Snapshot
        {
            internal byte[][] Slots { get; }
            internal string Generation { get; }
            internal ItemDatabaseCommitDocument Document { get; }
            internal bool IsFixture { get; }
            internal string Notes { get; }
            internal Snapshot(byte[][] slots, ItemDatabaseCommitDocument document, bool fixture, string notes)
            {
                Slots = fixture ? slots : null;
                Generation = SavedItemDebugFiles.Generation(slots);
                Document = document;
                IsFixture = fixture;
                Notes = notes;
            }
        }

        internal sealed class Preview
        {
            internal readonly Snapshot Source;
            internal readonly ItemDatabaseWriteContext Context;
            internal readonly ItemStackDelta Delta;
            internal readonly byte[] Candidate;

            internal Preview(Snapshot source, ItemOperationResult result, byte[] candidate)
            {
                Source = source;
                Context = result.WriteContext.Value;
                Delta = result.Deltas[0];
                Candidate = candidate;
            }
        }

        private static ItemDatabaseStoredEnvelope Decode(byte[] bytes)
            => SavedItemDebugBson.Decode(bytes).ToObject<ItemDatabaseStoredEnvelope>();

        private static Snapshot Inspect(byte[][] slots, bool fixture, string notes = null)
        {
            ItemDatabaseCommitDocument newest = null;
            var revisions = new long?[slots.Length];
            int count = 0;
            for (int slot = 0; slot < slots.Length; slot++)
            {
                if (slots[slot] == null) continue;
                count++;
                var raw = SavedItemDebugBson.Decode(slots[slot]);
                ItemDatabaseCommitDocument document = raw.ToObject<ItemDatabaseStoredEnvelope>().Decode();
                if (fixture) SavedItemDebugBson.RequireExactFixture(raw, () => JsonUtility.ToJson(document));
                revisions[slot] = document.state.revision;
                if (document.state.revision % slots.Length != slot
                    || (newest != null && document.storeId != newest.storeId))
                    throw new IOException("Mixed stores or incorrect slot. Preserve the original files.");
                if (newest == null || document.state.revision > newest.state.revision) newest = document;
            }
            if (newest == null) throw new IOException("No admitted snapshot files found.");
            bool complete = count == Math.Min(3L, newest.state.revision >= 2 ? 3L : newest.state.revision + 1);
            for (int distance = 0; complete && distance < count; distance++)
            {
                long expected = newest.state.revision - distance;
                complete = revisions[(int)(expected % slots.Length)] == expected;
            }
            if (!complete && fixture) throw new IOException("Fixture history is incomplete. No writes allowed.");
            if (!complete) notes = "Incomplete or nonconsecutive copy; displaying newest supplied slot, not claiming latest saved state.";
            return new Snapshot(slots, newest, fixture, notes);
        }

        internal Snapshot Read(bool fixture)
        {
            if (!fixture)
            {
                var slots = SavedItemDebugFiles.ReadSlots(_files.Import);
                if (SavedItemDebugFiles.Generation(slots) != SavedItemDebugFiles.HashSlots(_files.Import))
                    throw new IOException("Offline copy changed during read. Finish copying and retry.");
                return Inspect(slots, false);
            }
            Snapshot parsed = null;
            _files.ReadFixture(out string recovery, (slots, owner) =>
            {
                parsed = Inspect(slots, true);
                if (parsed.Document.storeId != owner)
                    throw new IOException("Snapshot does not belong to the tool-created fixture.");
            });
            return new Snapshot(parsed.Slots, parsed.Document, true, recovery);
        }

        internal async Task CreateFixtureAsync()
        {
            var transport = new StagingTransport(new byte[SavedItemDebugFiles.SlotCount][]);
            await RunAsync(transport, (engine, syncer) =>
                new AddOperation(new AddItemRequest(FixtureItem, SeedCount), null, CancellationToken.None,
                    syncer.CreateContext()));
            var seed = Inspect(transport.Slots, true);
            _files.Create(transport.Slots, seed.Document.storeId);
        }

        internal async Task<Preview> PreviewAsync(Snapshot source, int amount)
        {
            if (source == null || !source.IsFixture) throw new IOException("Only the tool-created fixture is writable.");
            var document = source.Document;
            var state = document.state;
            if (state.items.Count != 1 || state.items[0].itemId != FixtureItem
                || !Guid.TryParse(state.items[0].key, out _) || !state.items[0].HasPersistedCreatedAt
                || !string.IsNullOrEmpty(state.items[0].customName)
                || state.requiresLegacyBackup || state.quarantine.Count != 0
                || state.tags.Count != 1 || state.tags[0].tagId != "stackable"
                || state.tags[0].tagDefTypeName != typeof(StackableTag).AssemblyQualifiedName
                || state.tags[0].key != state.items[0].key
                || state.revision < 1 || state.revision >= SeedCount || document.receipts.Count != state.revision)
                throw new IOException("Fixture is outside the supported single ordinary stack policy.");
            var transport = new StagingTransport(source.Slots);
            var context = new ItemDatabaseWriteContext(document.storeId, state.revision, Guid.NewGuid().ToString("N"));
            ItemOperationResult result = await RunAsync(transport, (engine, syncer) =>
            {
                var hydrated = engine.CaptureSnapshot().State;
                hydrated.savedAtUtc = state.savedAtUtc;
                if (JsonUtility.ToJson(hydrated) != JsonUtility.ToJson(state))
                    throw new IOException("Hydration changed saved fields. No writes allowed.");
                long quantity = engine.GetQuantity(FixtureItem);
                if (quantity > SeedCount || amount < 1 || amount >= quantity)
                    throw new IOException("Decrease by at least one and leave at least one in the stack.");
                return new RemoveQuantityOperation(state.items[0].key, amount, CancellationToken.None, context);
            });
            var staged = Inspect(transport.Slots, true).Document;
            VerifyReceipt(staged, context, result.Deltas[0]);
            return new Preview(source, result, transport.Slots[Slot(context)]);
        }

        internal static string FixtureQuantity(Snapshot source)
        {
            var state = source.Document.state;
            if (!source.IsFixture || state.tags.Count != 1 || state.items.Count != 1
                || state.tags[0].tagId != "stackable" || state.tags[0].key != state.items[0].key)
                return "Unavailable";
            try
            {
                var data = (StackableData)ItemTagDataSerializer.Deserialize(state.tags[0].jsonData, typeof(StackableData));
                return data.count.ToString();
            }
            catch (ItemDatabaseException) { return "Invalid saved value"; }
        }

        private static int Slot(ItemDatabaseWriteContext context)
            => (int)((context.ExpectedRevision + 1) % SavedItemDebugFiles.SlotCount);

        private static void VerifyReceipt(ItemDatabaseCommitDocument doc, ItemDatabaseWriteContext context,
            ItemStackDelta delta)
        {
            var receipt = doc.receipts.Find(value => value.operationId == context.OperationId);
            if (doc.storeId != context.StoreId || doc.state.revision != context.ExpectedRevision + 1
                || receipt == null || receipt.expectedRevision != context.ExpectedRevision
                || receipt.revision != doc.state.revision || receipt.status != ItemOperationStatus.Succeeded
                || receipt.deltas.Length != 1 || receipt.deltas[0].key != delta.Key
                || receipt.deltas[0].previous != delta.PreviousQuantity
                || receipt.deltas[0].current != delta.CurrentQuantity || receipt.deltas[0].created)
                throw new IOException("Snapshot does not contain the exact expected commit receipt.");
        }

        internal void Apply(Preview preview)
        {
            _files.Replace(preview.Source.Generation, preview.Context.StoreId, preview.Context.OperationId, Slot(preview.Context),
                preview.Candidate, slots => VerifyReceipt(Inspect(slots, true).Document, preview.Context, preview.Delta));
        }

        private static async Task<ItemOperationResult> RunAsync(StagingTransport transport,
            Func<ItemDatabaseEngine, ItemDatabaseSyncer, CommitOperation> operation)
        {
            var definition = ScriptableObject.CreateInstance<ItemDefinition>();
            var metadata = ScriptableObject.CreateInstance<ItemMetadata>();
            var tag = ScriptableObject.CreateInstance<StackableTag>();
            var syncer = new ItemDatabaseSyncer(transport, Key);
            ItemDatabaseCommitQueue queue = null;
            try
            {
                definition.ItemId = FixtureItem;
                tag.MaxStack = SeedCount;
                metadata.Tags = new TagDefinition[] { tag };
                definition.Metadata = metadata;
                var engine = new ItemDatabaseEngine(new Dictionary<string, ItemDefinition> { [FixtureItem] = definition });
                engine.Hydrate(await syncer.LoadAsync());
                var command = operation(engine, syncer);
                queue = new ItemDatabaseCommitQueue(engine, syncer);
                queue.Start();
                var result = await queue.EnqueueAsync(command);
                if (!result.IsDurable || result.Status != ItemOperationStatus.Succeeded || result.WasReplay)
                    throw new IOException($"Staging rejected ({result.Status}): {result.Message}");
                return result;
            }
            finally
            {
                if (queue != null) await queue.StopAsync();
                await syncer.StopAsync();
                UnityEngine.Object.DestroyImmediate(tag);
                UnityEngine.Object.DestroyImmediate(metadata);
                UnityEngine.Object.DestroyImmediate(definition);
            }
        }

        private sealed class StagingTransport : IItemDatabaseSnapshotTransport
        {
            internal readonly byte[][] Slots;
            internal StagingTransport(byte[][] slots) => Slots = (byte[][])slots.Clone();
            private static int Index(string key)
            {
                for (int i = 0; i < SavedItemDebugFiles.SlotCount; i++)
                    if (key == $"{Key}.commit.{i}") return i;
                if (key == Key) return -1;
                throw new IOException("Unexpected debug transport key.");
            }
            public Task<bool> ExistsAsync(string key, CancellationToken ct)
                => Task.FromResult(Index(key) >= 0 && Slots[Index(key)] != null);
            public Task<ItemDatabaseStoredEnvelope> ReadAsync(string key, CancellationToken ct)
                => Task.FromResult(Decode(Slots[Index(key)]));
            public Task WriteAsync(string key, ItemDatabaseStoredEnvelope envelope, CancellationToken ct)
            {
                Slots[Index(key)] = SavedItemDebugBson.Encode(JObject.FromObject(envelope));
                return Task.CompletedTask;
            }
        }
    }
}
