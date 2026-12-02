using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Com.Scheherazade.Common.DataSync;

namespace Com.Scheherazade.Common.ItemDatabase
{
    internal interface IItemDatabaseSnapshotTransport
    {
        Task<bool> ExistsAsync(string key, CancellationToken cancellationToken);
        Task<ItemDatabaseStoredEnvelope> ReadAsync(string key, CancellationToken cancellationToken);
        Task WriteAsync(string key, ItemDatabaseStoredEnvelope envelope, CancellationToken cancellationToken);
    }

    internal sealed class DataSyncItemDatabaseTransport : IItemDatabaseSnapshotTransport
    {
        private static async Task<DataSyncDirector> GetDirectorAsync(CancellationToken ct)
        {
            await ItemDatabaseTaskUtility.WaitAsync(DataSyncDirector.ReadyTask, ct);
            return DataSyncDirector.Instance
                ?? throw new ItemDatabaseException("DataSync is ready without an active director.");
        }

        public async Task<bool> ExistsAsync(string key, CancellationToken ct)
        {
            DataSyncDirector director = await GetDirectorAsync(ct);
            return await director.ExistsStrictAsync(key, ct);
        }

        public async Task<ItemDatabaseStoredEnvelope> ReadAsync(string key, CancellationToken ct)
        {
            DataSyncDirector director = await GetDirectorAsync(ct);
            DataSyncLoadResult<ItemDatabaseStoredEnvelope> loaded = await director
                .LoadStrictWithPayloadAsync<ItemDatabaseStoredEnvelope>(key, ct);
            return loaded.Data;
        }

        public async Task WriteAsync(string key, ItemDatabaseStoredEnvelope envelope, CancellationToken ct)
        {
            DataSyncDirector director = await GetDirectorAsync(ct);
            await director.SaveStrictAcknowledgedAsync(key, envelope, ct);
        }
    }

    /// <summary>
    /// Three rotating full snapshots over the existing strict DataSync/file path.
    /// A candidate becomes current only after write and exact readback succeed.
    /// </summary>
    public sealed class ItemDatabaseSyncer
    {
        private const int SnapshotSlots = 3;
        private readonly IItemDatabaseSnapshotTransport _transport;
        private readonly string _saveKey;
        private ItemDatabaseCommitDocument _current;
        private bool _stopped;

        public string StoreId => _current?.storeId;
        public long CommittedRevision => _current?.state.revision ?? 0;
        public bool RequiresRecovery { get; private set; }

        internal ItemDatabaseSyncer(IItemDatabaseSnapshotTransport transport, string saveKey)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            _saveKey = string.IsNullOrWhiteSpace(saveKey)
                ? throw new ArgumentException("A save key is required.", nameof(saveKey))
                : saveKey;
        }

        internal async Task<ItemDatabaseState> LoadAsync(CancellationToken ct = default)
        {
            if (_stopped) throw new InvalidOperationException("Inventory persistence is stopped.");
            ItemDatabaseCommitDocument newest = null;
            var revisions = new Dictionary<long, string>();
            for (int slot = 0; slot < SnapshotSlots; slot++)
            {
                string key = SlotKey(slot);
                if (!await _transport.ExistsAsync(key, ct)) continue;
                ItemDatabaseStoredEnvelope envelope = await _transport.ReadAsync(key, ct);
                ItemDatabaseCommitDocument document = envelope?.Decode()
                    ?? throw new ItemDatabaseException($"Snapshot '{key}' could not be decoded. No data was overwritten.");
                if (document.state.revision % SnapshotSlots != slot)
                {
                    throw new ItemDatabaseException("Snapshot revision/slot mismatch. Recovery is required.");
                }
                if (newest != null && newest.storeId != document.storeId)
                {
                    throw new ItemDatabaseException("Conflicting inventory store identities. Recovery is required.");
                }
                revisions.Add(document.state.revision, envelope.checksum);
                if (newest == null || document.state.revision > newest.state.revision) newest = document;
            }

            if (newest == null)
            {
                if (await _transport.ExistsAsync(_saveKey, ct))
                {
                    throw new ItemDatabaseException(
                        "An older inventory save exists without the current commit format. "
                        + "No migration or reset was performed. Preserve it and explicitly choose how to proceed."
                    );
                }
                newest = new ItemDatabaseCommitDocument { storeId = Guid.NewGuid().ToString("N") };
                ct.ThrowIfCancellationRequested();
                await WriteAndVerifyAsync(newest);
            }
            else if (newest.state.revision >= SnapshotSlots - 1 && revisions.Count != SnapshotSlots)
            {
                throw new ItemDatabaseException("An inventory snapshot generation is missing. Recovery is required.");
            }
            else
            {
                ct.ThrowIfCancellationRequested();
                // A previous write may have reached readback without acknowledging its flush.
                // Re-establish write acknowledgement before exposing recovered receipts as durable.
                await WriteAndVerifyAsync(newest);
            }

            _current = newest;
            RequiresRecovery = false;
            return newest.state;
        }

        internal async Task<IReadOnlyList<ItemDatabaseRecoverySnapshot>> InspectSnapshotsAsync(CancellationToken ct = default)
        {
            var snapshots = new List<ItemDatabaseRecoverySnapshot>();
            for (int slot = 0; slot < SnapshotSlots; slot++)
            {
                string key = SlotKey(slot);
                try
                {
                    if (!await _transport.ExistsAsync(key, ct)) continue;
                    ItemDatabaseStoredEnvelope envelope = await _transport.ReadAsync(key, ct);
                    ItemDatabaseCommitDocument document = envelope?.Decode()
                        ?? throw new ItemDatabaseException("Snapshot cannot be decoded.");
                    if (document.state.revision % SnapshotSlots != slot)
                    {
                        throw new ItemDatabaseException("Snapshot revision does not match its slot.");
                    }
                    snapshots.Add(new ItemDatabaseRecoverySnapshot(key, document.state.revision, envelope.checksum));
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception exception)
                {
                    snapshots.Add(new ItemDatabaseRecoverySnapshot(key, -1, null, exception.Message));
                }
            }
            return snapshots.AsReadOnly();
        }

        internal ItemDatabaseWriteContext CreateContext(string operationId = null)
        {
            if (_current == null) throw new InvalidOperationException("Inventory persistence has not loaded.");
            return new ItemDatabaseWriteContext(StoreId, CommittedRevision, operationId ?? Guid.NewGuid().ToString("N"));
        }

        internal ItemDatabaseCommitReceipt FindReceipt(string operationId)
        {
            if (_current == null) return null;
            foreach (ItemDatabaseCommitReceipt receipt in _current.receipts)
            {
                if (receipt.operationId == operationId) return receipt;
            }
            return null;
        }

        internal async Task PersistAsync(
            ItemDatabaseState state,
            ItemDatabaseCommitReceipt receipt)
        {
            if (_stopped || RequiresRecovery || _current == null)
            {
                throw new InvalidOperationException("Inventory persistence is unavailable; reload is required.");
            }
            if (state.revision != checked(CommittedRevision + 1))
            {
                throw new InvalidOperationException("Inventory persistence rejected an out-of-order revision.");
            }

            var next = new ItemDatabaseCommitDocument
            {
                storeId = StoreId,
                state = state,
                receipts = new List<ItemDatabaseCommitReceipt>(_current.receipts)
            };
            if (receipt != null) next.receipts.Add(receipt);
            while (next.receipts.Count > ItemDatabaseLimits.MaxReceipts) next.receipts.RemoveAt(0);
            next.Validate();
            try
            {
                await WriteAndVerifyAsync(next);
                _current = next;
            }
            catch
            {
                RequiresRecovery = true;
                throw;
            }
        }

        private async Task WriteAndVerifyAsync(ItemDatabaseCommitDocument document)
        {
            ItemDatabaseStoredEnvelope envelope = ItemDatabaseStoredEnvelope.Create(document);
            string key = SlotKey((int)(document.state.revision % SnapshotSlots));
            // Once persistence starts, caller cancellation cannot safely imply rollback.
            await _transport.WriteAsync(key, envelope, CancellationToken.None);
            ItemDatabaseStoredEnvelope readback = await _transport.ReadAsync(key, CancellationToken.None);
            ItemDatabaseCommitDocument verified = readback?.Decode();
            if (verified == null || readback.checksum != envelope.checksum
                || verified.storeId != document.storeId || verified.state.revision != document.state.revision)
            {
                throw new ItemDatabaseException("Inventory commit readback did not match. Reload before retrying.");
            }
        }

        internal Task ForceSyncAsync(CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (RequiresRecovery) throw new ItemDatabaseException("Inventory storage requires recovery.");
            return Task.CompletedTask;
        }

        internal Task StopAsync()
        {
            _stopped = true;
            return Task.CompletedTask;
        }

        private string SlotKey(int slot) => $"{_saveKey}.commit.{slot}";
    }
}
