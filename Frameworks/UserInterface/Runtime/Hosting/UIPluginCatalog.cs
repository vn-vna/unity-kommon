using System;
using System.IO;
using System.Text;
using UnityEngine;

namespace Com.Scheherazade.Common.UserInterface.Hosting
{
    [Serializable]
    public class UIPluginCatalog
    {
        public const int MaximumCatalogBytes = 8 * 1024;
        public const long MaximumBundleBytes = 64 * 1024 * 1024;
        public int schemaVersion;
        public string target;
        public string unityVersion;
        public string bundleFile;
        public string prefabAsset;
        public uint crc;
        public long sizeBytes;
        public string dependencyHash;
        public string pluginId;
        public int hostApiVersion;
        public string definitionAsset;

        public static string CurrentTarget => TargetForPlatform(Application.platform);

        public static string TargetForPlatform(RuntimePlatform platform)
        {
            switch (platform)
            {
                case RuntimePlatform.WindowsEditor: case RuntimePlatform.WindowsPlayer: return "StandaloneWindows64";
                case RuntimePlatform.OSXEditor: case RuntimePlatform.OSXPlayer: return "StandaloneOSX";
                case RuntimePlatform.LinuxEditor: case RuntimePlatform.LinuxPlayer: return "StandaloneLinux64";
                case RuntimePlatform.Android: return "Android";
                case RuntimePlatform.IPhonePlayer: return "iOS";
                case RuntimePlatform.WebGLPlayer: return "WebGL";
                default: throw new NotSupportedException("UI plugins are not configured for " + platform);
            }
        }

        public static void ValidateTarget(string target)
        {
            if (!IsPlatformDirectory(target))
                throw new NotSupportedException("UI bundles are not configured for target '" + target + "'.");
        }

        /// <summary>Serialized host paths are logical; an explicit platform directory must match the runtime.</summary>
        public static string ResolveCatalogPath(string catalogPath, string target)
        {
            ValidateRelativePath(catalogPath);
            ValidateTarget(target);
            int separator = catalogPath.LastIndexOf('/');
            string directory = catalogPath.Substring(0, separator);
            string parent = directory.Substring(directory.LastIndexOf('/') + 1);
            if (IsPlatformDirectory(parent))
            {
                if (parent != target)
                    throw new InvalidDataException("UI catalog path targets '" + parent + "', expected '" + target + "'. Use a logical catalog path or rebuild for this platform.");
                return catalogPath;
            }
            return directory + "/" + target + catalogPath.Substring(separator);
        }

        public static string ToStreamingAssetsUri(string streamingAssetsRoot, string relativePath)
        {
            ValidateRelativePath(relativePath);
            if (string.IsNullOrEmpty(streamingAssetsRoot)) throw new ArgumentException("StreamingAssets root is required.", nameof(streamingAssetsRoot));
            string path = streamingAssetsRoot.TrimEnd('/', '\\') + "/" + relativePath;
            return path.Contains("://") || path.StartsWith("jar:", StringComparison.Ordinal) ? path : new Uri(path).AbsoluteUri;
        }

        private static bool IsPlatformDirectory(string target)
            => target == "StandaloneWindows64" || target == "StandaloneOSX" || target == "StandaloneLinux64"
                || target == "Android" || target == "iOS" || target == "WebGL";

        public static UIPluginCatalog Parse(string json, string expectedTarget)
        {
            ValidateJson(json);
            UIPluginCatalog catalog = JsonUtility.FromJson<UIPluginCatalog>(json) ?? throw new InvalidDataException("UI package catalog is missing.");
            catalog.Validate(expectedTarget);
            return catalog;
        }

        public void Validate(string expectedTarget)
        {
            if (schemaVersion != 1 && schemaVersion != 2) throw new InvalidDataException("Unsupported UI package catalog version: " + schemaVersion);
            if (string.IsNullOrEmpty(expectedTarget) || target != expectedTarget)
                throw new InvalidDataException("UI bundle target is '" + target + "', expected '" + expectedTarget + "'. Rebuild the UI bundle for this platform.");
            if (unityVersion != Application.unityVersion)
                throw new InvalidDataException("UI bundle was built with Unity " + unityVersion + "; rebuild with " + Application.unityVersion + ".");
            if (string.IsNullOrEmpty(bundleFile) || !bundleFile.EndsWith(".bundle", StringComparison.Ordinal) ||
                bundleFile.IndexOfAny(new[] { '/', '\\', ':', '?', '#', '%' }) >= 0)
                throw new InvalidDataException("UI bundle filename must be a local .bundle filename.");
            ValidateRelativePath("UI/" + bundleFile);
            ValidateAssetPath(prefabAsset, ".prefab");
            if (crc == 0 || sizeBytes <= 0 || sizeBytes > MaximumBundleBytes || string.IsNullOrEmpty(dependencyHash))
                throw new InvalidDataException("UI package integrity metadata is missing or exceeds the 64 MiB compressed-size budget.");
            if (schemaVersion == 1) return;
            UIPluginDefinition.ValidateId(pluginId, "plugin ID");
            if (hostApiVersion != UIPluginDefinition.CurrentHostApiVersion)
                throw new InvalidDataException("UI package requires unsupported host API " + hostApiVersion + ".");
            ValidateAssetPath(definitionAsset, ".asset");
        }

        public static void ValidateJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json) || Encoding.UTF8.GetByteCount(json) > MaximumCatalogBytes)
                throw new InvalidDataException("UI package catalog is empty or exceeds the 8 KiB budget.");
        }

        public static void ValidateRelativePath(string path)
        {
            if (string.IsNullOrEmpty(path) || !path.StartsWith("UI/", StringComparison.Ordinal) ||
                path.IndexOfAny(new[] { '\\', ':', '?', '#', '%' }) >= 0)
                throw new ArgumentException("UI content must use a local StreamingAssets/UI relative path.", nameof(path));
            foreach (string segment in path.Split('/'))
                if (string.IsNullOrEmpty(segment) || segment == "." || segment == "..")
                    throw new ArgumentException("UI content paths cannot contain empty or traversal segments.", nameof(path));
        }

        private static void ValidateAssetPath(string path, string extension)
        {
            if (string.IsNullOrEmpty(path) || !path.StartsWith("assets/", StringComparison.Ordinal) ||
                !path.EndsWith(extension, StringComparison.Ordinal) || path != path.ToLowerInvariant() ||
                path.Contains("..") || path.Contains("\\"))
                throw new InvalidDataException("UI package entry must be a lower-case Assets " + extension + " path.");
        }
    }
}
