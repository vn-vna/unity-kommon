namespace Com.Scheherazade.Common.ItemDatabase
{
    public sealed class ItemDatabaseRecoverySnapshot
    {
        public string StorageKey { get; }
        public bool IsValid { get; }
        public long Revision { get; }
        public string Checksum { get; }
        public string Error { get; }

        internal ItemDatabaseRecoverySnapshot(string key, long revision, string checksum, string error = null)
        {
            StorageKey = key;
            Revision = revision;
            Checksum = checksum;
            Error = error;
            IsValid = error == null;
        }
    }
}
