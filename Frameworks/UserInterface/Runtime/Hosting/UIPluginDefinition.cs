using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace Com.Scheherazade.Common.UserInterface.Hosting
{
    [Serializable]
    public sealed class UILuaModule
    {
        public string moduleName;
        public TextAsset source;
    }

    /// <summary>One first-party plugin's immutable, bundled presentation contract.</summary>
    public sealed class UIPluginDefinition : ScriptableObject
    {
        #region Constants
        public const int CurrentHostApiVersion = 1;
        public const int MaximumSourceBytes = 4 * 1024 * 1024;
        public const int MaximumModules = 32;
        public const int MaximumWindows = 64;
        #endregion

        #region Properties
        public string PluginId => pluginId;
        public int HostApiVersion => hostApiVersion;
        public string AdapterId => adapterId;
        public GameObject Prefab => prefab;
        public string EntryModule => entryModule;
        public IReadOnlyList<UILuaModule> Modules => modules;
        public IReadOnlyList<string> Screens => screens;
        public IReadOnlyList<string> Modals => modals;
        public string InitialScreen => initialScreen;
        public string RootName => rootName;
        #endregion

        #region Serialized Fields
        [SerializeField] private string pluginId;
        [SerializeField] private int hostApiVersion = CurrentHostApiVersion;
        [SerializeField] private string adapterId;
        [SerializeField] private GameObject prefab;
        [SerializeField] private string entryModule = "main";
        [SerializeField] private UILuaModule[] modules = Array.Empty<UILuaModule>();
        [SerializeField] private string[] screens = Array.Empty<string>();
        [SerializeField] private string[] modals = Array.Empty<string>();
        [SerializeField] private string initialScreen;
        [SerializeField] private string rootName;
        #endregion

        #region Public Methods
        public void Configure(
            string id, string adapter, GameObject content, string entry, UILuaModule[] sources,
            string[] screenIds, string[] modalIds, string firstScreen, string root
        )
        {
            pluginId = id;
            adapterId = adapter;
            prefab = content;
            entryModule = entry;
            modules = sources == null ? null : (UILuaModule[])sources.Clone();
            screens = screenIds == null ? null : (string[])screenIds.Clone();
            modals = modalIds == null ? null : (string[])modalIds.Clone();
            initialScreen = firstScreen;
            rootName = root;
        }

        public void Validate()
        {
            ValidateId(pluginId, "plugin ID");
            ValidateId(adapterId, "adapter ID");
            if (hostApiVersion != CurrentHostApiVersion)
                throw new InvalidDataException("UI plugin requires unsupported host API " + hostApiVersion + ".");
            if (prefab == null) throw new InvalidDataException("UI plugin has no presentation prefab.");
            if (string.IsNullOrWhiteSpace(rootName)) throw new InvalidDataException("UI plugin has no document root name.");
            if (modules == null || modules.Length == 0 || modules.Length > MaximumModules)
                throw new InvalidDataException("UI plugin must contain 1–" + MaximumModules + " Lua source modules.");
            var names = new HashSet<string>(StringComparer.Ordinal);
            int total = 0;
            foreach (UILuaModule module in modules)
            {
                if (module == null || module.source == null) throw new InvalidDataException("UI plugin contains a missing Lua module.");
                ValidateId(module.moduleName, "module ID");
                if (!names.Add(module.moduleName)) throw new InvalidDataException("Duplicate UI Lua module: " + module.moduleName);
                string source = module.source.text;
                if (string.IsNullOrWhiteSpace(source)) throw new InvalidDataException("Empty UI Lua module: " + module.moduleName);
                total = checked(total + Encoding.UTF8.GetByteCount(source));
                if (total > MaximumSourceBytes) throw new InvalidDataException("UI plugin exceeds its 4 MiB total Lua source budget.");
            }
            if (entryModule == null || !names.Contains(entryModule)) throw new InvalidDataException("UI plugin entry module is missing.");
            ValidateWindowIds(screens, "screen");
            ValidateWindowIds(modals, "modal");
            if (Array.IndexOf(screens, initialScreen) < 0) throw new InvalidDataException("UI plugin initial screen is not registered.");
            foreach (string modal in modals)
                if (Array.IndexOf(screens, modal) >= 0) throw new InvalidDataException("UI window ID is both screen and modal: " + modal);
        }

        public string GetModuleSource(string name)
        {
            foreach (UILuaModule module in modules)
                if (module.moduleName == name) return module.source.text;
            throw new InvalidDataException("UI plugin module is not registered: " + name);
        }

        public static void ValidateId(string value, string description)
        {
            if (string.IsNullOrEmpty(value) || value.Length > 96)
                throw new InvalidDataException("Invalid UI " + description + ".");
            foreach (char character in value)
                if (!(character >= 'a' && character <= 'z') && !(character >= '0' && character <= '9') &&
                    character != '-' && character != '_' && character != '.')
                    throw new InvalidDataException("Invalid UI " + description + ": " + value);
            if (value.Contains("..") || value[0] == '.')
                throw new InvalidDataException("Invalid UI " + description + ": " + value);
        }
        #endregion

        #region Private Methods
        private static void ValidateWindowIds(string[] ids, string kind)
        {
            if (ids == null || ids.Length > MaximumWindows)
                throw new InvalidDataException("UI " + kind + " registry is missing or exceeds its budget.");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string id in ids)
            {
                ValidateId(id, kind + " ID");
                if (!seen.Add(id)) throw new InvalidDataException("Duplicate UI " + kind + ": " + id);
            }
        }
        #endregion
    }
}
