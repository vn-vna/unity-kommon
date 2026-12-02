using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Com.Scheherazade.Common.UserInterface.Hosting.Editor
{
    /// <summary>Shared native packaging for default and alternate first-party UI plugins.</summary>
    public static class UIPluginBundleBuilder
    {
        public static UIPluginCatalog Build(UIPluginDefinition definition, string bundleFile, string outputFolder, BuildTarget target)
        {
            if (BuildPipeline.isBuildingPlayer)
                throw new InvalidOperationException("Build UI plugins before the Player build starts, not from Player preprocessing.");
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Stop Play Mode before building a UI plugin.");
            if (definition == null) throw new ArgumentNullException(nameof(definition));
            definition.Validate();
            string definitionPath = AssetDatabase.GetAssetPath(definition);
            string prefabPath = AssetDatabase.GetAssetPath(definition.Prefab);
            if (string.IsNullOrEmpty(definitionPath) || string.IsNullOrEmpty(prefabPath))
                throw new InvalidOperationException("Save UI plugin definition and prefab assets before packaging.");
            var catalog = new UIPluginCatalog
            {
                schemaVersion = 2,
                target = target.ToString(),
                unityVersion = Application.unityVersion,
                bundleFile = bundleFile,
                prefabAsset = prefabPath.ToLowerInvariant(),
                pluginId = definition.PluginId,
                hostApiVersion = definition.HostApiVersion,
                definitionAsset = definitionPath.ToLowerInvariant(),
                crc = 1,
                sizeBytes = 1,
                dependencyHash = AssetDatabase.GetAssetDependencyHash(definitionPath).ToString()
            };
            catalog.Validate(target.ToString());
            string staging = "Library/Scheherazade/UIPlugins/" + target + "/" + definition.PluginId;
            Directory.CreateDirectory(staging);
            var build = new AssetBundleBuild { assetBundleName = bundleFile, assetNames = new[] { definitionPath, prefabPath } };
            AssetBundleManifest manifest = BuildPipeline.BuildAssetBundles(
                staging, new[] { build }, BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.StrictMode, target
            );
            if (manifest == null) throw new InvalidOperationException("UI plugin bundle build failed for " + target + ".");
            string source = Path.Combine(staging, bundleFile);
            if (!BuildPipeline.GetCRCForAssetBundle(source, out uint crc) || crc == 0)
                throw new InvalidDataException("Cannot compute UI plugin bundle CRC.");
            catalog.crc = crc;
            catalog.sizeBytes = new FileInfo(source).Length;
            catalog.dependencyHash = AssetDatabase.GetAssetDependencyHash(definitionPath).ToString();
            string json = JsonUtility.ToJson(catalog, true);
            UIPluginCatalog.Parse(json, target.ToString());
            Directory.CreateDirectory(outputFolder);
            string destination = Path.Combine(outputFolder, bundleFile);
            string catalogPath = Path.Combine(outputFolder, Path.GetFileNameWithoutExtension(bundleFile) + ".json");
            File.Copy(source, destination + ".tmp", true);
            File.WriteAllText(catalogPath + ".tmp", json);
            Publish(destination + ".tmp", destination);
            Publish(catalogPath + ".tmp", catalogPath);
            if (outputFolder.Replace('\\', '/').StartsWith("Assets/", StringComparison.Ordinal))
            {
                AssetDatabase.ImportAsset(destination.Replace('\\', '/'), ImportAssetOptions.ForceUpdate);
                AssetDatabase.ImportAsset(catalogPath.Replace('\\', '/'), ImportAssetOptions.ForceUpdate);
            }
            return catalog;
        }

        private static void Publish(string source, string destination)
        {
            if (File.Exists(destination)) File.Replace(source, destination, null);
            else File.Move(source, destination);
        }
    }
}
