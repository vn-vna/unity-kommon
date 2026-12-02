using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Com.Scheherazade.Common.UserInterface.Hosting.Editor
{
    [Serializable]
    public sealed class PortableUiPackageProfile
    {
        public string definitionGuid;
        public string version = "1.0.0";
        public string bundleFile = "plugin.bundle";
        public bool testOnly;
    }

    [Serializable]
    public sealed class PortableUiSettingsData
    {
        public int schemaVersion = 1;
        public string preferredPackageGuid;
        public string outputRoot = "../artifacts/portable-ui-builds";
        public List<PortableUiPackageProfile> packages = new List<PortableUiPackageProfile>();

        public static PortableUiSettingsData Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new PortableUiSettingsData();
            if (Encoding.UTF8.GetByteCount(json) > 128 * 1024) throw new InvalidDataException("Portable UI settings exceed 128 KiB.");
            var data = JsonUtility.FromJson<PortableUiSettingsData>(json);
            if (data == null || data.schemaVersion != 1 || data.packages == null)
                throw new InvalidDataException("Unsupported or malformed Portable UI settings.");
            data.Validate();
            return data;
        }

        public void Validate()
        {
            if (schemaVersion != 1 || packages == null || packages.Count > 64)
                throw new InvalidDataException("Portable UI supports at most 64 registered packages.");
            if (string.IsNullOrWhiteSpace(outputRoot)) throw new InvalidDataException("An output folder is required.");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            bool preferredExists = string.IsNullOrEmpty(preferredPackageGuid);
            foreach (PortableUiPackageProfile profile in packages)
            {
                if (profile == null || !IsGuid(profile.definitionGuid) || !ids.Add(profile.definitionGuid))
                    throw new InvalidDataException("Package definitions must have unique saved asset GUIDs.");
                ValidateSegment(profile.version, "package version");
                ValidateSegment(profile.bundleFile, "bundle filename");
                if (!profile.bundleFile.EndsWith(".bundle", StringComparison.Ordinal))
                    throw new InvalidDataException("Bundle filenames must end in .bundle.");
                if (profile.definitionGuid == preferredPackageGuid)
                {
                    if (profile.testOnly) throw new InvalidDataException("A test-only package cannot be the preferred package.");
                    preferredExists = true;
                }
            }
            if (!preferredExists) throw new InvalidDataException("The preferred package is not registered.");
        }

        public static void ValidateSegment(string value, string label)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > 96 || value == "." || value.Contains(".."))
                throw new InvalidDataException("Invalid " + label + ".");
            foreach (char c in value)
                if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '.' || c == '-' || c == '_'))
                    throw new InvalidDataException("Use letters, numbers, dot, dash or underscore for " + label + ".");
        }

        private static bool IsGuid(string value)
        {
            if (value == null || value.Length != 32) return false;
            foreach (char c in value)
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
            return true;
        }
    }

    /// <summary>Opening settings is read-only. Only Apply and owned Undo/Redo write the project file.</summary>
    public static class PortableUiProjectSettings
    {
        public const string SettingsPath = "ProjectSettings/PortableUISettings.json";
        private static PortableUiSettingsStore _store;
        public static PortableUiSettingsStore instance => _store != null ? _store : _store = PortableUiSettingsStore.Open(SettingsPath);
        public static event Action Changed
        {
            add => instance.Changed += value;
            remove { if (_store != null) _store.Changed -= value; }
        }
    }

    /// <summary>One undoable document per explicit file; test callers use private paths.</summary>
    public sealed class PortableUiSettingsStore : ScriptableObject, IDisposable
    {
        [SerializeField] private string settingsJson;
        [NonSerialized] private string _knownDisk;
        [NonSerialized] private string _path;
        public event Action Changed;
        public string LastError { get; private set; }

        public static PortableUiSettingsStore Open(string path)
        {
            var store = CreateInstance<PortableUiSettingsStore>();
            store.hideFlags = HideFlags.HideAndDontSave;
            store._path = Path.GetFullPath(path);
            try { store.Reload(); }
            catch { DestroyImmediate(store); throw; }
            Undo.undoRedoPerformed += store.HandleUndo;
            AssemblyReloadEvents.beforeAssemblyReload += store.Dispose;
            EditorApplication.quitting += store.Dispose;
            return store;
        }

        public string ReadJson()
        {
            if (ReadDisk() != _knownDisk) Reload();
            return settingsJson;
        }

        public string Revision => PortableUiSettingsSession.Hash(ReadJson());

        public void Commit(PortableUiSettingsData draft, string expectedRevision)
        {
            if (PortableUiSettingsSession.Hash(ReadDisk()) != expectedRevision)
                throw new InvalidOperationException("Settings changed elsewhere. Your draft is retained; Revert to reload the saved file.");
            draft.Validate();
            string next = JsonUtility.ToJson(draft, true);
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.RegisterCompleteObjectUndo(this, "Apply Portable UI settings");
            string previous = settingsJson;
            try
            {
                PortableUiFiles.WriteAtomic(_path, next);
                settingsJson = next;
                _knownDisk = next;
                LastError = null;
            }
            catch
            {
                settingsJson = previous;
                throw;
            }
            Undo.CollapseUndoOperations(group);
            Changed?.Invoke();
        }

        private void Reload()
        {
            string disk = ReadDisk();
            PortableUiSettingsData.Parse(disk);
            settingsJson = disk;
            _knownDisk = disk;
        }

        private string ReadDisk()
        {
            if (!File.Exists(_path)) return string.Empty;
            if (new FileInfo(_path).Length > 128 * 1024) throw new InvalidDataException("Portable UI settings exceed 128 KiB.");
            return File.ReadAllText(_path);
        }

        private void HandleUndo()
        {
            try
            {
                if (ReadDisk() != _knownDisk)
                {
                    Reload();
                    LastError = "External settings were preserved. Undo/Redo did not overwrite the changed project file.";
                }
                else if (settingsJson != _knownDisk)
                {
                    PortableUiSettingsData.Parse(settingsJson);
                    string next = string.IsNullOrEmpty(settingsJson) ? JsonUtility.ToJson(new PortableUiSettingsData(), true) : settingsJson;
                    PortableUiFiles.WriteAtomic(_path, next);
                    settingsJson = next;
                    _knownDisk = next;
                    LastError = null;
                }
            }
            catch (Exception error) { LastError = error.Message; }
            Changed?.Invoke();
        }

        public void Dispose()
        {
            Undo.undoRedoPerformed -= HandleUndo;
            AssemblyReloadEvents.beforeAssemblyReload -= Dispose;
            EditorApplication.quitting -= Dispose;
            Changed = null;
            if (this != null)
            {
                Undo.ClearUndo(this);
                DestroyImmediate(this);
            }
        }
    }

    public sealed class PortableUiSettingsSession
    {
        public PortableUiSettingsData Draft { get; private set; }
        public string ExpectedRevision { get; private set; }
        public string BaselineJson { get; private set; }
        private string _baseline;
        private readonly PortableUiPackageProfile[] _requiredPackages;
        public bool IsDirty => JsonUtility.ToJson(Draft) != _baseline;

        public PortableUiSettingsSession(string savedJson, params PortableUiPackageProfile[] requiredPackages)
        {
            _requiredPackages = requiredPackages ?? Array.Empty<PortableUiPackageProfile>();
            Revert(savedJson);
        }

        public void Revert(string savedJson)
        {
            Draft = PortableUiSettingsData.Parse(savedJson);
            IncludeRequiredPackages(Draft);
            _baseline = JsonUtility.ToJson(Draft);
            ExpectedRevision = Hash(savedJson);
            BaselineJson = savedJson ?? string.Empty;
        }

        public bool IsStale(string savedJson) => ExpectedRevision != Hash(savedJson);

        public void RestoreDraft(string json)
        {
            if (string.IsNullOrEmpty(json) || Encoding.UTF8.GetByteCount(json) > 128 * 1024)
                throw new InvalidDataException("Invalid Portable UI session draft.");
            var data = JsonUtility.FromJson<PortableUiSettingsData>(json);
            if (data == null || data.schemaVersion != 1 || data.packages == null || data.packages.Count > 64)
                throw new InvalidDataException("Unsupported Portable UI session draft.");
            // Retain incomplete field edits; semantic validation belongs to Apply.
            IncludeRequiredPackages(data);
            Draft = data;
        }

        private void IncludeRequiredPackages(PortableUiSettingsData data)
        {
            foreach (PortableUiPackageProfile required in _requiredPackages)
            {
                if (required == null || data.packages.Exists(profile => profile?.definitionGuid == required.definitionGuid)) continue;
                data.packages.Add(JsonUtility.FromJson<PortableUiPackageProfile>(JsonUtility.ToJson(required)));
            }
        }

        public static string Hash(string value)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value ?? string.Empty))).Replace("-", "").ToLowerInvariant();
        }
    }

    internal static class PortableUiFiles
    {
        public static void WriteAtomic(string path, string text)
        {
            string full = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            string temporary = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, text, new UTF8Encoding(false));
                if (File.Exists(full)) File.Replace(temporary, full, null);
                else File.Move(temporary, full);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }
}
