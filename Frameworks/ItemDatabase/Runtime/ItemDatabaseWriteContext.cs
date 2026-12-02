using System;

namespace Com.Scheherazade.Common.ItemDatabase
{
    public readonly struct ItemDatabaseWriteContext
    {
        public string StoreId { get; }
        public string OperationId { get; }
        public long ExpectedRevision { get; }
        public DateTime IssuedAtUtc { get; }

        public ItemDatabaseWriteContext(
            string storeId,
            long expectedRevision,
            string operationId,
            DateTime? issuedAtUtc = null)
        {
            StoreId = storeId;
            ExpectedRevision = expectedRevision;
            OperationId = operationId;
            IssuedAtUtc = ItemDatabaseTime.NormalizeUtc(issuedAtUtc ?? DateTime.UtcNow);
        }

        internal bool IsValid => !string.IsNullOrWhiteSpace(StoreId)
            && !string.IsNullOrWhiteSpace(OperationId)
            && OperationId.Length <= 128
            && ExpectedRevision >= 0;
    }

    internal static class ItemDatabaseLimits
    {
        internal const int MaxPendingCommands = 256;
        internal const int MaxBatchEntries = 128;
        internal const int MaxInventoryStacks = 10000;
        internal const int MaxNewStacksPerCommand = 1024;
        internal const int MaxReceipts = 256;
        internal const int MaxSnapshotBytes = 16 * 1024 * 1024;
    }
}
