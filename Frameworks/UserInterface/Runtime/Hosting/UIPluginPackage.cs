using System;
using System.IO;
using System.Threading;
using UnityEngine;
using UnityEngine.Networking;

namespace Com.Scheherazade.Common.UserInterface.Hosting
{
    /// <summary>Validated native assets; ownership transfers to one UIHost or explicit caller.</summary>
    public sealed class UIPluginPackage : IUIPluginPackage
    {
        private AssetBundle _bundle;
        public GameObject Prefab { get; private set; }
        public UIPluginDefinition Definition { get; private set; }
        public static int PendingLoadCount { get; private set; }

        private UIPluginPackage(AssetBundle bundle, GameObject prefab, UIPluginDefinition definition)
        {
            _bundle = bundle;
            Prefab = prefab;
            Definition = definition;
        }

        public static async Awaitable<UIPluginPackage> LoadAsync(string catalogPath, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string target = UIPluginCatalog.CurrentTarget;
            catalogPath = UIPluginCatalog.ResolveCatalogPath(catalogPath, target);
            AssetBundle bundle = null;
            PendingLoadCount++;
            try
            {
                string json = await ReadCatalogAsync(ToUri(catalogPath), token);
                UIPluginCatalog catalog = UIPluginCatalog.Parse(json, target);
                string directory = catalogPath.Substring(0, catalogPath.LastIndexOf('/') + 1);
                bundle = await ReadBundleAsync(ToUri(directory + catalog.bundleFile), catalog.crc, token);
                token.ThrowIfCancellationRequested();
                AssetBundleRequest request = bundle.LoadAssetAsync<GameObject>(catalog.prefabAsset);
                while (!request.isDone) await Awaitable.NextFrameAsync();
                token.ThrowIfCancellationRequested();
                var prefab = request.asset as GameObject;
                if (prefab == null) throw new InvalidDataException("UI bundle has no prefab entry '" + catalog.prefabAsset + "'.");
                UIPluginDefinition definition = null;
                if (catalog.schemaVersion == 2)
                {
                    request = bundle.LoadAssetAsync<UIPluginDefinition>(catalog.definitionAsset);
                    while (!request.isDone) await Awaitable.NextFrameAsync();
                    token.ThrowIfCancellationRequested();
                    definition = request.asset as UIPluginDefinition;
                    if (definition == null) throw new InvalidDataException("UI bundle has no plugin definition '" + catalog.definitionAsset + "'.");
                    definition.Validate();
                    if (definition.PluginId != catalog.pluginId || definition.HostApiVersion != catalog.hostApiVersion || definition.Prefab != prefab)
                        throw new InvalidDataException("UI catalog and bundled plugin identity/prefab do not match.");
                }
                var package = new UIPluginPackage(bundle, prefab, definition);
                bundle = null;
                return package;
            }
            finally
            {
                if (bundle != null) bundle.Unload(true);
                PendingLoadCount--;
            }
        }

        public void Dispose()
        {
            Prefab = null;
            Definition = null;
            AssetBundle bundle = _bundle;
            _bundle = null;
            if (bundle != null) bundle.Unload(true);
        }

        private static string ToUri(string relativePath)
            => UIPluginCatalog.ToStreamingAssetsUri(Application.streamingAssetsPath, relativePath);

        private static async Awaitable<string> ReadCatalogAsync(string uri, CancellationToken token)
        {
            using (UnityWebRequest request = UnityWebRequest.Get(uri))
            {
                request.timeout = 15;
                UnityWebRequestAsyncOperation operation = request.SendWebRequest();
                try
                {
                    while (!operation.isDone)
                    {
                        if (request.downloadedBytes > UIPluginCatalog.MaximumCatalogBytes)
                            throw new InvalidDataException("UI package catalog exceeds the 8 KiB budget.");
                        await Awaitable.NextFrameAsync(token);
                    }
                    token.ThrowIfCancellationRequested();
                    if (request.result != UnityWebRequest.Result.Success)
                        throw new IOException("Cannot read UI package catalog '" + uri + "': " + request.error + ". Build the UI bundle before loading it.");
                    return request.downloadHandler.text;
                }
                catch { request.Abort(); throw; }
            }
        }

        private static async Awaitable<AssetBundle> ReadBundleAsync(string uri, uint crc, CancellationToken token)
        {
            AssetBundle bundle = null;
            using (UnityWebRequest request = UnityWebRequestAssetBundle.GetAssetBundle(uri, crc))
            {
                request.timeout = 15;
                UnityWebRequestAsyncOperation operation = request.SendWebRequest();
                bool oversized = false;
                try
                {
                    while (!operation.isDone)
                    {
                        oversized |= request.downloadedBytes > UIPluginCatalog.MaximumBundleBytes;
                        if (token.IsCancellationRequested || oversized) request.Abort();
                        await Awaitable.NextFrameAsync();
                    }
                    if (request.result == UnityWebRequest.Result.Success) bundle = DownloadHandlerAssetBundle.GetContent(request);
                    token.ThrowIfCancellationRequested();
                    if (oversized || request.downloadedBytes > UIPluginCatalog.MaximumBundleBytes)
                        throw new InvalidDataException("UI bundle exceeds the 64 MiB compressed-size budget.");
                    if (request.result != UnityWebRequest.Result.Success || bundle == null)
                        throw new IOException("Cannot load UI bundle '" + uri + "': " + request.error);
                    AssetBundle result = bundle;
                    bundle = null;
                    return result;
                }
                finally { if (bundle != null) bundle.Unload(true); }
            }
        }
    }
}
