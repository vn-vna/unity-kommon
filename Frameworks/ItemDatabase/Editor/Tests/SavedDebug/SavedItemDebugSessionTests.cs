using System;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;

namespace Com.Scheherazade.Common.ItemDatabase.Editor
{
    public sealed class SavedItemDebugSessionTests
    {
        [Test]
        public async Task DurableFixtureRoundTripAndCopiedSlotsNeverAdmittedToWrite()
        {
            string root = Path.Combine(Path.GetTempPath(), "saved-debug-" + Guid.NewGuid().ToString("N"));
            try
            {
                var files = new SavedItemDebugFiles(root);
                var session = new SavedItemDebugSession(files);
                await session.CreateFixtureAsync();
                await ExpectIOExceptionAsync(() => session.CreateFixtureAsync());
                var original = session.Read(true);
                await ExpectIOExceptionAsync(() => session.PreviewAsync(original, 8));
                var preview = await session.PreviewAsync(original, 2);
                var stale = await session.PreviewAsync(original, 1);
                Assert.That(session.Read(true).Generation, Is.EqualTo(original.Generation));
                Assert.That(preview.Delta.PreviousQuantity, Is.EqualTo(8));
                Assert.That(preview.Delta.CurrentQuantity, Is.EqualTo(6));
                session.Apply(preview);
                var reopened = new SavedItemDebugSession(new SavedItemDebugFiles(root)).Read(true);
                Assert.That(reopened.Generation, Is.Not.EqualTo(original.Generation));
                Assert.That(reopened.Slots[2], Is.Not.Null);
                Assert.That(SavedItemDebugSession.FixtureQuantity(reopened), Is.EqualTo("6"));
                Assert.Throws<IOException>(() => session.Apply(stale));
                VerifyCopy(files, reopened.Slots[2], reopened.Generation);
                var copy = session.Read(false);
                Assert.That(copy.IsFixture, Is.False);
                Assert.That(copy.Notes, Does.Contain("Incomplete"));
                await ExpectIOExceptionAsync(() => session.PreviewAsync(copy, 1));
                Assert.That(session.Read(true).Slots[2], Is.EqualTo(reopened.Slots[2]));
                string copyPath = Path.Combine(files.Import, SavedItemDebugFiles.SlotName(2));
                File.WriteAllBytes(copyPath, reopened.Slots[1]); // Valid envelope in the wrong slot.
                Assert.Throws<IOException>(() => session.Read(false));
                Assert.That(File.ReadAllBytes(copyPath), Is.EqualTo(reopened.Slots[1]));
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }

        // NUnit's synchronous ThrowsAsync bridge can block a Unity Editor continuation.
        private static async Task ExpectIOExceptionAsync(Func<Task> operation)
        {
            try { await operation(); }
            catch (IOException ex)
            {
                Assert.That(ex, Is.TypeOf<IOException>());
                return;
            }
            Assert.Fail("Expected the operation to reject with IOException.");
        }

        private static void VerifyCopy(SavedItemDebugFiles files, byte[] slot, string fixtureGeneration)
        {
            Directory.CreateDirectory(files.Import);
            string copyPath = Path.Combine(files.Import, SavedItemDebugFiles.SlotName(2));
            File.WriteAllBytes(copyPath, slot);
            new SavedItemDebugSession(files).Read(false);
            Assert.That(File.ReadAllBytes(copyPath), Is.EqualTo(slot));
            Assert.That(new SavedItemDebugSession(files).Read(true).Generation, Is.EqualTo(fixtureGeneration));
        }

        [Test]
        public async Task ChecksummedUnknownStateFieldIsNotWritableEvenInOlderSlot()
        {
            string root = Path.Combine(Path.GetTempPath(), "saved-debug-" + Guid.NewGuid().ToString("N"));
            try
            {
                var files = new SavedItemDebugFiles(root);
                var session = new SavedItemDebugSession(files);
                await session.CreateFixtureAsync();
                var source = session.Read(true);
                var planned = await session.PreviewAsync(source, 1);
                var wrapper = SavedItemDebugBson.Decode(source.Slots[0]);
                string payload = (string)wrapper["payload"];
                int at = payload.IndexOf("\"state\":{", StringComparison.Ordinal) + "\"state\":{".Length;
                payload = payload.Insert(at, "\"extensionThatMustNotBeDropped\":true,");
                wrapper["payload"] = payload;
                using var sha = SHA256.Create();
                wrapper["checksum"] = BitConverter.ToString(sha.ComputeHash(
                    Encoding.UTF8.GetBytes("inventory-commit-v1:" + payload))).Replace("-", "").ToLowerInvariant();
                byte[] altered = SavedItemDebugBson.Encode(wrapper);
                string path = Path.Combine(root, "fixture", SavedItemDebugFiles.SlotName(0));
                File.WriteAllBytes(path, altered);
                Assert.Throws<IOException>(() => session.Read(true));
                Assert.Throws<IOException>(() => session.Apply(planned));
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(altered));

                Directory.CreateDirectory(files.Import);
                File.WriteAllBytes(Path.Combine(files.Import, SavedItemDebugFiles.SlotName(0)), altered);
                Assert.That(session.Read(false).IsFixture, Is.False);
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }

        [Test]
        public void ExitingEditModeClearsDraftAndFencesPendingResultWithoutDrawing()
        {
            Type type = typeof(ItemDatabaseSettingsProvider);
            // The real provider constructor touches unrelated dashboard EditorPrefs.
            object provider = FormatterServices.GetUninitializedObject(type);
            const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
            FieldInfo source = type.GetField("_savedDataSource", fields);
            FieldInfo draft = type.GetField("_savedDataHasDraft", fields);
            FieldInfo accept = type.GetField("_savedDataAcceptPending", fields);
            source.SetValue(provider, 1);
            draft.SetValue(provider, true);
            accept.SetValue(provider, true);
            type.GetMethod("SavedDataPlayChanged", fields).Invoke(provider, new object[] { PlayModeStateChange.ExitingEditMode });
            Assert.That(source.GetValue(provider), Is.EqualTo(0));
            Assert.That(draft.GetValue(provider), Is.EqualTo(false));
            Assert.That(accept.GetValue(provider), Is.EqualTo(false));
        }
    }
}
