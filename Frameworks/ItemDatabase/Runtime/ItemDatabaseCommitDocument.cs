using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace Com.Scheherazade.Common.ItemDatabase
{
    [Serializable]
    internal sealed class ItemDatabaseStoredEnvelope
    {
        public int format = 1;
        public string payload;
        public string checksum;

        internal static ItemDatabaseStoredEnvelope Create(ItemDatabaseCommitDocument document)
        {
            string payload = JsonUtility.ToJson(document);
            if (Encoding.UTF8.GetByteCount(payload) > ItemDatabaseLimits.MaxSnapshotBytes)
            {
                throw new ItemDatabaseException("Inventory snapshot exceeds the storage limit.");
            }
            return new ItemDatabaseStoredEnvelope
            {
                payload = payload,
                checksum = ItemDatabaseIntegrity.Hash("inventory-commit-v1:" + payload)
            };
        }

        internal ItemDatabaseCommitDocument Decode()
        {
            if (format != 1 || string.IsNullOrEmpty(payload)
                || Encoding.UTF8.GetByteCount(payload) > ItemDatabaseLimits.MaxSnapshotBytes
                || checksum != ItemDatabaseIntegrity.Hash("inventory-commit-v1:" + payload))
            {
                throw new ItemDatabaseException("Inventory snapshot format/checksum is invalid. Original data was preserved.");
            }
            ItemDatabaseCommitDocument document = JsonUtility.FromJson<ItemDatabaseCommitDocument>(payload);
            document?.Validate();
            return document ?? throw new ItemDatabaseException("Inventory snapshot is empty.");
        }
    }

    [Serializable]
    internal sealed class ItemDatabaseCommitDocument
    {
        public string storeId;
        public ItemDatabaseState state = new ItemDatabaseState();
        public List<ItemDatabaseCommitReceipt> receipts = new List<ItemDatabaseCommitReceipt>();

        internal void Validate()
        {
            if (!Guid.TryParseExact(storeId, "N", out _)
                || state == null || state.revision < 0 || state.items == null
                || state.tags == null || state.quarantine == null
                || state.items.Count > ItemDatabaseLimits.MaxInventoryStacks
                || receipts == null || receipts.Count > ItemDatabaseLimits.MaxReceipts)
            {
                throw new ItemDatabaseException("Inventory snapshot metadata is invalid. Recovery is required.");
            }
            var ids = new HashSet<string>(StringComparer.Ordinal);
            long previous = -1;
            foreach (ItemDatabaseCommitReceipt receipt in receipts)
            {
                if (receipt == null || string.IsNullOrWhiteSpace(receipt.operationId)
                    || !ids.Add(receipt.operationId) || receipt.fingerprint?.Length != 64
                    || receipt.expectedRevision < 0 || receipt.expectedRevision == long.MaxValue
                    || receipt.revision != receipt.expectedRevision + 1
                    || receipt.revision > state.revision || receipt.revision <= previous
                    || receipt.issuedAtUtcTicks <= 0 || receipt.issuedAtUtcTicks > DateTime.MaxValue.Ticks
                    || receipt.deltas == null
                    || (receipt.status != ItemOperationStatus.Succeeded && receipt.status != ItemOperationStatus.NoChange))
                {
                    throw new ItemDatabaseException("Inventory receipt metadata is invalid. Recovery is required.");
                }
                previous = receipt.revision;
            }
        }
    }

    [Serializable]
    internal sealed class ItemDatabaseCommitReceipt
    {
        public string operationId;
        public string fingerprint;
        public long expectedRevision;
        public long revision;
        public long issuedAtUtcTicks;
        public ItemOperationStatus status;
        public string message;
        public PersistedItemStackDelta[] deltas;

        internal static ItemDatabaseCommitReceipt Create(string fingerprint, ItemOperationResult result)
        {
            ItemDatabaseWriteContext context = result.WriteContext.Value;
            var receipt = new ItemDatabaseCommitReceipt
            {
                operationId = context.OperationId,
                fingerprint = fingerprint,
                expectedRevision = context.ExpectedRevision,
                revision = result.CommittedVersion,
                issuedAtUtcTicks = context.IssuedAtUtc.Ticks,
                status = result.Status,
                message = result.Message,
                deltas = new PersistedItemStackDelta[result.Deltas.Count]
            };
            for (int i = 0; i < receipt.deltas.Length; i++)
            {
                ItemStackDelta delta = result.Deltas[i];
                receipt.deltas[i] = new PersistedItemStackDelta
                {
                    key = delta.Key,
                    previous = delta.PreviousQuantity,
                    current = delta.CurrentQuantity,
                    created = delta.WasCreated
                };
            }
            return receipt;
        }

        internal ItemOperationResult Restore(string storeId)
        {
            var restored = new ItemStackDelta[deltas.Length];
            for (int i = 0; i < restored.Length; i++)
            {
                PersistedItemStackDelta delta = deltas[i];
                restored[i] = new ItemStackDelta(delta.key, delta.previous, delta.current, delta.created);
            }
            ItemOperationResult result = status == ItemOperationStatus.NoChange
                ? ItemOperationResult.NoChange(revision, message)
                : ItemOperationResult.Success(revision, restored, message);
            return result.AsDurable(revision, new ItemDatabaseWriteContext(
                storeId, expectedRevision, operationId, new DateTime(issuedAtUtcTicks, DateTimeKind.Utc)
            ), replay: true);
        }
    }

    [Serializable]
    internal struct PersistedItemStackDelta
    {
        public string key;
        public int previous;
        public int current;
        public bool created;
    }

    internal static class ItemDatabaseIntegrity
    {
        internal static string Hash(string value)
        {
            using var algorithm = SHA256.Create();
            byte[] hash = algorithm.ComputeHash(Encoding.UTF8.GetBytes(value));
            return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
        }
    }
}
