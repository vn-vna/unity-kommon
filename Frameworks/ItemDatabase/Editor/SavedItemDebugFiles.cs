using System;
using System.IO;
using System.Security.Cryptography;

namespace Com.Scheherazade.Common.ItemDatabase.Editor
{
    // Only cooperating debugger instances write here. Not a CAS implementation for a live adapter.
    internal sealed class SavedItemDebugFiles
    {
        internal const int SlotCount = 3;
        // Three slots, at most 6 MiB encoded and 6 MiB inflated over the source.
        internal const int MaxBytes = 2 * 1024 * 1024;
        internal readonly string Root;
        private string Fixture => Path.Combine(Root, "fixture");
        internal string Import => Path.Combine(Root, "offline-copy");

        internal SavedItemDebugFiles(string root) => Root = Path.GetFullPath(root);

        internal static string SlotName(int slot) => $"item_db.commit.{slot}.dat";

        internal static FileAttributes? Attributes(string path)
        {
            try { return File.GetAttributes(path); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }

        internal static void CheckPath(string path)
        {
            for (string current = Path.GetFullPath(path); current != null;
                 current = Path.GetDirectoryName(current))
            {
                if ((Attributes(current).GetValueOrDefault() & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Linked paths are not admitted to the saved-item debugger.");
            }
        }

        private static FileStream OpenBounded(string path, int limit)
        {
            CheckPath(path);
            if (Attributes(path) == null) return null;
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            try
            {
                if (stream.Length <= 0 || stream.Length > limit)
                    throw new IOException("Invalid debug snapshot file length or debugger size limit exceeded.");
                return stream;
            }
            catch { stream.Dispose(); throw; }
        }

        internal static byte[] ReadFile(string path, int limit = MaxBytes)
        {
            using var stream = OpenBounded(path, limit);
            if (stream == null) return null;
            var bytes = new byte[(int)stream.Length];
            int offset = 0;
            while (offset < bytes.Length)
            {
                int read = stream.Read(bytes, offset, bytes.Length - offset);
                if (read == 0) throw new EndOfStreamException();
                offset += read;
            }
            return bytes;
        }

        internal static string HashSlots(string path)
        {
            CheckPath(path);
            using var sha = SHA256.Create();
            var hashes = new string[SlotCount];
            for (int i = 0; i < SlotCount; i++)
            {
                using var stream = OpenBounded(Path.Combine(path, SlotName(i)), MaxBytes);
                if (stream == null) { hashes[i] = "-"; continue; }
                // Bound the number of bytes even if a noncooperating writer grows the file.
                long length = stream.Length;
                var buffer = new byte[8192];
                while (length > 0)
                {
                    int read = stream.Read(buffer, 0, (int)Math.Min(length, buffer.Length));
                    if (read == 0) throw new EndOfStreamException();
                    sha.TransformBlock(buffer, 0, read, null, 0);
                    length -= read;
                }
                if (stream.ReadByte() != -1) throw new IOException("Snapshot changed while hashing.");
                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                hashes[i] = Convert.ToBase64String(sha.Hash);
                sha.Initialize();
            }
            return string.Join(":", hashes);
        }

        internal static byte[][] ReadSlots(string path)
        {
            CheckPath(path);
            var slots = new byte[SlotCount][];
            for (int i = 0; i < slots.Length; i++)
                slots[i] = ReadFile(Path.Combine(path, SlotName(i)));
            return slots;
        }

        internal static string Generation(byte[][] slots)
        {
            using var sha = SHA256.Create();
            var hashes = new string[SlotCount];
            for (int i = 0; i < SlotCount; i++)
                hashes[i] = slots[i] == null ? "-" : Convert.ToBase64String(sha.ComputeHash(slots[i]));
            return string.Join(":", hashes);
        }

        private FileStream Lock()
        {
            CheckPath(Root);
            Directory.CreateDirectory(Root);
            string path = Path.Combine(Root, "fixture.lock");
            CheckPath(path);
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }

        private static void WriteNew(string path, byte[] bytes)
        {
            if (bytes.Length == 0 || bytes.Length > MaxBytes) throw new IOException("Debug write exceeds byte limit.");
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            file.Write(bytes, 0, bytes.Length);
            file.Flush(true);
        }

        private static void WriteSlots(string path, byte[][] slots)
        {
            Directory.CreateDirectory(path);
            for (int i = 0; i < SlotCount; i++)
                if (slots[i] != null) WriteNew(Path.Combine(path, SlotName(i)), slots[i]);
        }

        internal void Create(byte[][] slots, string storeId)
        {
            if (!Guid.TryParseExact(storeId, "N", out _)) throw new ArgumentException("Invalid fixture identity.");
            using var held = Lock();
            CheckPath(Fixture);
            if (Attributes(Fixture) != null)
                throw new IOException("Fixture already exists. Read it instead.");
            string stage = Path.Combine(Root, "create-" + Guid.NewGuid().ToString("N"));
            WriteSlots(stage, slots);
            WriteNew(Path.Combine(stage, "fixture-owner"), System.Text.Encoding.ASCII.GetBytes(storeId));
            Directory.Move(stage, Fixture);
            if (Generation(ReadSlots(Fixture)) != Generation(slots))
                throw new IOException("Creation was not verified. Read the fixture before retrying.");
        }

        private string Pending => Path.Combine(Root, "pending");

        private string Owner()
        {
            byte[] bytes = ReadFile(Path.Combine(Fixture, "fixture-owner"), 32);
            string id = bytes == null ? null : System.Text.Encoding.ASCII.GetString(bytes);
            if (!Guid.TryParseExact(id, "N", out _))
                throw new IOException("No valid tool-created fixture found. Use Create if the fixture folder is absent.");
            return id;
        }

        internal byte[][] ReadFixture(out string recovery, Action<byte[][], string> verify)
        {
            CheckPath(Fixture);
            if (Attributes(Fixture) == null)
                throw new IOException("No tool-created fixture exists. Create it explicitly first.");
            using var held = Lock();
            string owner = Owner();
            var slots = ReadSlots(Fixture);
            verify(slots, owner);
            recovery = null;
            // Rename the pointer out of the active name, retaining the before/after evidence.
            byte[] pending = ReadFile(Pending, 32);
            if (pending == null) return slots;
            string id = System.Text.Encoding.ASCII.GetString(pending);
            if (!Guid.TryParseExact(id, "N", out _))
                throw new IOException("Invalid recovery marker. Preserve debugger files for inspection.");
            string backup = Path.Combine(Root, "operation-" + id);
            string actual = Generation(slots);
            if (actual == HashSlots(Path.Combine(backup, "after")))
                recovery = "Recovered exact after snapshot for " + id + ".";
            else if (actual == HashSlots(Path.Combine(backup, "before")))
                recovery = "Recovered exact before snapshot; replacement not observed for " + id + ".";
            else
                throw new IOException("Indeterminate: fixture matches neither backup. Preserve debugger files; writes remain fenced.");
            File.Move(Pending, Path.Combine(backup, "reconciled"));
            return slots;
        }

        internal void Replace(string expectedGeneration, string storeId, string id, int slot, byte[] candidate,
            Action<byte[][]> verify, Action afterReplaceForTest = null)
        {
            if (!Guid.TryParseExact(id, "N", out _) || slot < 0 || slot >= SlotCount)
                throw new ArgumentException("Invalid debug operation identity.");
            using var held = Lock();
            if (Owner() != storeId) throw new IOException("Fixture identity changed. Reload required.");
            CheckPath(Pending);
            if (Attributes(Pending) != null)
                throw new IOException("A previous operation needs explicit Read / reload.");
            var before = ReadSlots(Fixture);
            if (Generation(before) != expectedGeneration)
                throw new IOException("Fixture changed since read. Reload and preview again.");
            var after = (byte[][])before.Clone();
            after[slot] = candidate;
            string backup = Path.Combine(Root, "operation-" + id);
            CheckPath(backup);
            if (Attributes(backup) != null) throw new IOException("Operation ID was already used.");
            int backupCount = 0;
            foreach (string unused in Directory.EnumerateDirectories(Root, "operation-*"))
                if (++backupCount >= 24)
                    throw new IOException("Backup limit reached. Preserve the debugger folder; no write was made.");
            WriteSlots(Path.Combine(backup, "before"), before);
            WriteSlots(Path.Combine(backup, "after"), after);
            string staged = Path.Combine(backup, "candidate");
            WriteNew(staged, candidate);
            string marker = Path.Combine(backup, "intent");
            WriteNew(marker, System.Text.Encoding.ASCII.GetBytes(id));
            if (HashSlots(Fixture) != expectedGeneration)
                throw new IOException("Fixture changed during backup. Reload required; no replacement was attempted.");
            File.Move(marker, Pending);
            try
            {
                string destination = Path.Combine(Fixture, SlotName(slot));
                if (before[slot] == null) File.Move(staged, destination);
                else File.Replace(staged, destination, null);
                afterReplaceForTest?.Invoke();
                var reopened = ReadSlots(Fixture);
                if (Generation(reopened) != Generation(after))
                    throw new IOException("Reopened snapshot generation differs.");
                verify(reopened);
                File.Move(Pending, Path.Combine(backup, "acknowledged"));
            }
            catch (Exception error)
            {
                throw new IOException("Indeterminate commit. Read / reload to reconcile; do not retry blindly.", error);
            }
        }
    }
}
