using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using UnityEditor;
using UnityEngine;

namespace Com.Scheherazade.Common.UserInterface.Hosting.Editor
{
    [Serializable]
    public sealed class PortableUiArtifact
    {
        public string definitionGuid;
        public string version;
        public string target;
        public string inputHash;
        public string assetDependencyHash;
        public string bundlePath;
        public string catalogPath;
        public string sha256;
        public string builtUtc;
        public long sizeBytes;
        public uint crc;
        public bool shippedDefault;
    }

    public sealed class PortableUiInspection
    {
        public readonly List<string> Issues = new List<string>();
        public readonly List<string> Contents = new List<string>();
        public string InputHash;
        public string AssetDependencyHash;
        public bool Valid => Issues.Count == 0;
    }

    /// <summary>Explicit cold-path work only. Never called from repaint or a periodic scheduler.</summary>
    public static class PortableUiPackageActions
    {
        public sealed class DefaultPackageRegistration : IDisposable
        {
            public string DefinitionPath { get; internal set; }
            public string BundleFile { get; internal set; }
            public string OutputFolder { get; internal set; }
            internal DefaultPackageRegistration Previous;

            public void Dispose()
            {
                if (ReferenceEquals(DefaultPackage, this)) DefaultPackage = Previous;
            }
        }

        public static DefaultPackageRegistration DefaultPackage { get; private set; }

        /// <summary>The application owns its shipped default identity and destination, not the generic host.</summary>
        public static IDisposable RegisterDefaultPackage(string definitionPath, string bundleFile, string outputFolder)
        {
            if (string.IsNullOrEmpty(definitionPath) || !definitionPath.StartsWith("Assets/", StringComparison.Ordinal)
                || string.IsNullOrWhiteSpace(outputFolder))
                throw new ArgumentException("A project definition path and explicit shipped output folder are required.");
            PortableUiSettingsData.ValidateSegment(bundleFile, "default bundle filename");
            if (!bundleFile.EndsWith(".bundle", StringComparison.Ordinal))
                throw new ArgumentException("The default bundle filename must end in .bundle.");
            var registration = new DefaultPackageRegistration
            {
                DefinitionPath = definitionPath, BundleFile = bundleFile, OutputFolder = outputFolder, Previous = DefaultPackage
            };
            DefaultPackage = registration;
            return registration;
        }

        public static PortableUiPackageProfile DefaultProfile
        {
            get
            {
                if (DefaultPackage == null) return null;
                string guid = AssetDatabase.AssetPathToGUID(DefaultPackage.DefinitionPath);
                return string.IsNullOrEmpty(guid) ? null : new PortableUiPackageProfile
                {
                    definitionGuid = guid, bundleFile = DefaultPackage.BundleFile
                };
            }
        }

        public static bool IsDefaultPackage(PortableUiPackageProfile profile)
            => profile != null && DefaultPackage != null
                && AssetDatabase.GUIDToAssetPath(profile.definitionGuid) == DefaultPackage.DefinitionPath;

        private sealed class AuthoringPreparation : IDisposable
        {
            public Action Prepare;
            public string[] SourcePaths;
            public string DefinitionPath;
            public AuthoringPreparation Previous;
            public void Dispose()
            {
                if (!Preparations.TryGetValue(DefinitionPath, out AuthoringPreparation current) || !ReferenceEquals(current, this)) return;
                if (Previous == null) Preparations.Remove(DefinitionPath);
                else Preparations[DefinitionPath] = Previous;
            }
        }
        private static readonly Dictionary<string, AuthoringPreparation> Preparations = new Dictionary<string, AuthoringPreparation>(StringComparer.Ordinal);

        /// <summary>Game-owned generated-source capture, invoked only by an explicit Build.</summary>
        public static IDisposable RegisterAuthoringPreparation(string definitionPath, Action prepare, params string[] sourcePaths)
        {
            if (string.IsNullOrEmpty(definitionPath) || prepare == null || sourcePaths == null || sourcePaths.Length > 32)
                throw new ArgumentException("A saved definition, preparation action and bounded source paths are required.");
            Preparations.TryGetValue(definitionPath, out AuthoringPreparation previous);
            var registration = new AuthoringPreparation
            {
                Prepare = prepare, SourcePaths = (string[])sourcePaths.Clone(), DefinitionPath = definitionPath, Previous = previous
            };
            Preparations[definitionPath] = registration;
            return registration;
        }

        public static bool IsBusy => EditorApplication.isCompiling || EditorApplication.isUpdating
            || EditorApplication.isPlayingOrWillChangePlaymode || BuildPipeline.isBuildingPlayer;

        public static UIPluginDefinition Resolve(PortableUiPackageProfile profile)
            => profile == null ? null : AssetDatabase.LoadAssetAtPath<UIPluginDefinition>(AssetDatabase.GUIDToAssetPath(profile.definitionGuid));

        public static PortableUiInspection Inspect(UIPluginDefinition definition)
        {
            var result = new PortableUiInspection();
            if (definition == null) { result.Issues.Add("Assign a saved UIPluginDefinition asset."); return result; }
            try { definition.Validate(); }
            catch (Exception error) { result.Issues.Add(error.Message); }
            string path = AssetDatabase.GetAssetPath(definition);
            if (string.IsNullOrEmpty(path)) { result.Issues.Add("Save the definition asset before building."); return result; }
            result.AssetDependencyHash = AssetDatabase.GetAssetDependencyHash(path).ToString();
            result.InputHash = result.AssetDependencyHash;
            if (Preparations.TryGetValue(path, out AuthoringPreparation preparation))
            {
                string hashInput = result.AssetDependencyHash;
                foreach (string source in preparation.SourcePaths)
                {
                    if (!File.Exists(source)) { result.Issues.Add("Authoring input is missing: " + source); continue; }
                    if (new FileInfo(source).Length > UIPluginDefinition.MaximumSourceBytes)
                    {
                        result.Issues.Add("Authoring text input exceeds 64 KiB: " + source);
                        continue;
                    }
                    hashInput += "\n" + source + ":" + FileHash(source);
                    result.Contents.Add("Authoring input (captured on Build)  |  " + source);
                }
                result.InputHash = PortableUiSettingsSession.Hash(hashInput);
            }
            string[] dependencies = AssetDatabase.GetDependencies(path, true);
            Array.Sort(dependencies, StringComparer.Ordinal);
            int count = Math.Min(dependencies.Length, 512);
            for (int index = 0; index < count; index++)
            {
                string asset = dependencies[index];
                string extension = Path.GetExtension(asset).ToLowerInvariant();
                string kind = extension == ".cs" || extension == ".dll" || extension == ".asmdef" ? "Player code reference (not executable bundle source)"
                    : extension == ".prefab" ? "Prefab"
                    : extension == ".uxml" || extension == ".uss" || extension == ".tss" ? "Visuals"
                    : extension == ".lua" || extension == ".txt" ? "Text / Lua"
                    : extension == ".png" || extension == ".jpg" || extension == ".ttf" || extension == ".otf" || extension == ".mat" ? "Visual asset"
                    : "Config / asset";
                result.Contents.Add(kind + "  |  " + asset);
            }
            if (dependencies.Length > 512) result.Contents.Add("Showing first 512 of " + dependencies.Length + " dependencies.");
            foreach (UILuaModule module in definition.Modules ?? Array.Empty<UILuaModule>())
                if (module?.source != null)
                    result.Contents.Add("Lua module  |  " + module.moduleName + "  |  " + module.source.bytes.Length + " bytes"
                        + (module.moduleName == definition.EntryModule ? "  [entry]" : ""));
            return result;
        }

        public static PortableUiArtifact Build(PortableUiSettingsData settings, PortableUiPackageProfile profile, BuildTarget target)
            => BuildPackage(settings, profile, target, false);

        public static PortableUiArtifact BuildShippedDefault(PortableUiSettingsData settings, PortableUiPackageProfile profile, BuildTarget target)
            => BuildPackage(settings, profile, target, true);

        /// <summary>Shared entry for application menus and Player preparation; never saves editor settings.</summary>
        public static PortableUiArtifact BuildShippedDefault(BuildTarget target)
        {
            PortableUiPackageProfile required = DefaultProfile;
            if (required == null) throw new InvalidOperationException("The application's default UI definition is missing or not registered.");
            var session = new PortableUiSettingsSession(PortableUiProjectSettings.instance.ReadJson(), required);
            PortableUiPackageProfile profile = session.Draft.packages.Find(candidate => candidate.definitionGuid == required.definitionGuid);
            return BuildShippedDefault(session.Draft, profile, target);
        }

        private static PortableUiArtifact BuildPackage(PortableUiSettingsData settings, PortableUiPackageProfile profile, BuildTarget target, bool shippedDefault)
        {
            if (IsBusy) throw new InvalidOperationException("Stop Play Mode and wait for imports/builds/compilation to finish.");
            UIPluginCatalog.ValidateTarget(target.ToString());
            settings.Validate();
            if (profile == null || !settings.packages.Contains(profile)) throw new InvalidOperationException("Select a registered package.");
            if (shippedDefault && (!IsDefaultPackage(profile) || profile.testOnly))
                throw new InvalidOperationException("Only the application's registered, non-test default UI pack can be published as the shipped default.");
            UIPluginDefinition definition = Resolve(profile);
            if (definition != null && Preparations.TryGetValue(AssetDatabase.GetAssetPath(definition), out AuthoringPreparation preparation))
            {
                preparation.Prepare();
                definition = Resolve(profile);
            }
            PortableUiInspection inspection = Inspect(definition);
            if (!inspection.Valid) throw new InvalidDataException(string.Join("\n", inspection.Issues));
            string folder = shippedDefault ? ShippedOutputFolder(target.ToString()) : OutputFolder(settings, definition.PluginId, profile.version, target.ToString());
            string bundleFile = shippedDefault ? DefaultPackage.BundleFile : profile.bundleFile;
            UIPluginCatalog catalog = UIPluginBundleBuilder.Build(definition, bundleFile, folder, target);
            PortableUiInspection after = Inspect(definition);
            if (!after.Valid || inspection.InputHash != after.InputHash || catalog.dependencyHash != after.AssetDependencyHash)
                throw new InvalidOperationException("Authoring inputs changed during build. Output is not accepted as current; validate and rebuild.");
            var artifact = new PortableUiArtifact
            {
                definitionGuid = profile.definitionGuid, version = profile.version, target = target.ToString(),
                inputHash = after.InputHash, assetDependencyHash = after.AssetDependencyHash,
                bundlePath = Path.Combine(folder, bundleFile),
                catalogPath = Path.Combine(folder, Path.GetFileNameWithoutExtension(bundleFile) + ".json"),
                shippedDefault = shippedDefault,
                builtUtc = DateTime.UtcNow.ToString("O"), sizeBytes = catalog.sizeBytes, crc = catalog.crc
            };
            artifact.sha256 = FileHash(artifact.bundlePath);
            PortableUiFiles.WriteAtomic(ReportPath(profile.definitionGuid, target.ToString(), shippedDefault), JsonUtility.ToJson(artifact, true));
            return artifact;
        }

        public static string ShippedOutputFolder(string target)
        {
            UIPluginCatalog.ValidateTarget(target);
            if (DefaultPackage == null) throw new InvalidOperationException("The application's default UI pack is not registered.");
            return Path.Combine(DefaultPackage.OutputFolder, target);
        }

        public static string OutputFolder(PortableUiSettingsData settings, string pluginId, string version, string target)
        {
            UIPluginDefinition.ValidateId(pluginId, "plugin ID");
            PortableUiSettingsData.ValidateSegment(version, "version");
            UIPluginCatalog.ValidateTarget(target);
            string project = Directory.GetParent(Application.dataPath).FullName;
            string root = Path.GetFullPath(Path.Combine(project, settings.outputRoot));
            foreach (string protectedFolder in new[] { "Assets", "Packages", "ProjectSettings", "Library", "Temp" })
            {
                string reserved = Path.Combine(project, protectedFolder) + Path.DirectorySeparatorChar;
                if ((root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar).StartsWith(reserved, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Use an output folder outside Assets, Packages, ProjectSettings, Library and Temp.");
            }
            return Path.Combine(root, pluginId, version, target);
        }

        public static PortableUiArtifact ReadArtifact(string guid, string target, bool shippedDefault = false)
        {
            string path = ReportPath(guid, target, shippedDefault);
            if (!File.Exists(path)) return null;
            if (new FileInfo(path).Length > 32 * 1024) throw new InvalidDataException("Artifact report exceeds 32 KiB.");
            var artifact = JsonUtility.FromJson<PortableUiArtifact>(File.ReadAllText(path));
            if (artifact == null || artifact.definitionGuid != guid || artifact.target != target || artifact.shippedDefault != shippedDefault)
                throw new InvalidDataException("Artifact report identity does not match the selected package.");
            return artifact;
        }

        public static bool IsCurrent(PortableUiArtifact artifact, PortableUiSettingsData settings, PortableUiPackageProfile profile, string inputHash, string target)
        {
            if (artifact == null || profile == null || string.IsNullOrEmpty(inputHash)) return false;
            UIPluginDefinition definition = Resolve(profile);
            if (definition == null) return false;
            if (artifact.shippedDefault && (!IsDefaultPackage(profile) || profile.testOnly)) return false;
            string folder = artifact.shippedDefault ? ShippedOutputFolder(target) : OutputFolder(settings, definition.PluginId, profile.version, target);
            string bundleFile = artifact.shippedDefault ? DefaultPackage.BundleFile : profile.bundleFile;
            string expected = Path.GetFullPath(Path.Combine(folder, bundleFile));
            return artifact.definitionGuid == profile.definitionGuid && artifact.version == profile.version
                && artifact.target == target && artifact.inputHash == inputHash
                && Path.GetFullPath(artifact.bundlePath) == expected
                && Path.GetFullPath(artifact.catalogPath) == Path.GetFullPath(Path.Combine(folder, Path.GetFileNameWithoutExtension(bundleFile) + ".json"))
                && File.Exists(artifact.bundlePath) && File.Exists(artifact.catalogPath);
        }

        public static string Verify(PortableUiArtifact artifact)
        {
            if (IsBusy) throw new InvalidOperationException("Verification requires an idle, stopped Editor.");
            if (artifact == null) throw new InvalidOperationException("Build a package first.");
            if (artifact.target != UIPluginCatalog.CurrentTarget)
                throw new InvalidOperationException("Native inspection requires a package built for this Editor platform.");
            if (new FileInfo(artifact.catalogPath).Length > UIPluginCatalog.MaximumCatalogBytes)
                throw new InvalidDataException("Artifact catalog exceeds its 8 KiB budget.");
            UIPluginCatalog catalog = UIPluginCatalog.Parse(File.ReadAllText(artifact.catalogPath), UIPluginCatalog.CurrentTarget);
            if (new FileInfo(artifact.bundlePath).Length != catalog.sizeBytes || FileHash(artifact.bundlePath) != artifact.sha256
                || catalog.crc != artifact.crc || catalog.dependencyHash != artifact.assetDependencyHash)
                throw new InvalidDataException("Artifact integrity metadata or bundle bytes changed.");
            foreach (AssetBundle loaded in AssetBundle.GetAllLoadedAssetBundles())
                if (loaded.name == catalog.bundleFile) throw new InvalidOperationException("This bundle is already in use. Close its preview first.");
            AssetBundle bundle = AssetBundle.LoadFromFile(artifact.bundlePath, catalog.crc);
            if (bundle == null) throw new InvalidDataException("Native CRC bundle loading failed.");
            try
            {
                UIPluginDefinition definition = bundle.LoadAsset<UIPluginDefinition>(catalog.definitionAsset);
                if (definition == null) throw new InvalidDataException("Bundled definition is missing.");
                definition.Validate();
                if (definition.PluginId != catalog.pluginId || definition.HostApiVersion != catalog.hostApiVersion
                    || definition.Prefab != bundle.LoadAsset<GameObject>(catalog.prefabAsset))
                    throw new InvalidDataException("Catalog and bundled definition differ.");
                return "Native CRC, SHA-256 and definition verified. Lua execution and game integration were not tested.";
            }
            finally { bundle.Unload(true); }
        }

        public static string FileHash(string path)
        {
            using (var stream = File.OpenRead(path))
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }

        private static string ReportPath(string guid, string target, bool shippedDefault)
        {
            PortableUiSettingsData.ValidateSegment(guid, "definition GUID");
            PortableUiSettingsData.ValidateSegment(target, "target");
            return Path.Combine("Library", "PortableUI", "Reports", guid + "." + target + (shippedDefault ? ".default" : "") + ".json");
        }
    }
}
