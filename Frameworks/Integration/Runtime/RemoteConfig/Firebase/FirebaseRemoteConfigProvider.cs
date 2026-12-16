#if FIREBASE_REMOTE && !CREATIVE_WEBGL && !PLA_CREATIVE_BUILD && (UNITY_EDITOR || (!CREATIVE_SIMULATOR_BUILD && !CREATIVE_CORE_GAME))
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using Com.Scheherazade.Common.Logging;
using Com.Scheherazade.Common.Threading;
using Firebase.RemoteConfig;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Com.Scheherazade.Common.Integration.RemoteConfig
{
    public enum FirebaseRemoteValueType { String, Boolean, Integer, Float }

    public struct FirebaseRemoteDefaultValue
    {
        public string Key;
        public FirebaseRemoteValueType Type;
        public string Value;
    }

    [CreateAssetMenu(
        fileName = "FirebaseRemoteConfigProvider",
        menuName = "Scheherazade/Remote Config Providers/Firebase"
    )]
    public class FirebaseRemoteConfigProvider :
        ScriptableObject,
        IRemoteConfigProvider
    {
        private const string FirebaseCachedConfigKey = "__firebase_cached_config__";

        [SerializeField]
        [Tooltip("How long (in seconds) Firebase SDK should cache fetched values before re-fetching. Default: 12 hours (43200).")]
        private float sdkCacheExpirationSeconds = 43200f;

        [SerializeField]
        [Tooltip("How long (in seconds) the local on-disk cache is considered valid. After this time, cached values are not applied as defaults. Default: 24 hours (86400).")]
        private float localCacheExpirationSeconds = 86400f;

        public int Priority => 0;
        public bool IsInitialized => IsCurrent(_startup) && _startup.Initialized;
        public bool IsReady
        {
            get => IsCurrent(_startup) && _startup.Ready;
            set { if (IsInitialized) _startup.Ready = value; }
        }

        public IRemoteConfigManager Manager
        {
            get => _manager;
            set
            {
                if (ReferenceEquals(_manager, value)) return;
                _manager = value;
                EndStartup();
            }
        }

        private IRemoteConfigManager _manager;
        private Startup _startup;
        private bool _enabled;

        internal Func<FirebaseProviderSession> CaptureSession = FirebaseProviderSession.Capture;
        internal Func<IConfigClient> AcquireClient = () => new ConfigClient(FirebaseRemoteConfig.DefaultInstance);
        internal Func<string> CachePath = () => GetCacheFilePath(FirebaseCachedConfigKey);
        internal Func<string, byte[], Task> WriteCacheBytesAsync = (path, bytes) => File.WriteAllBytesAsync(path, bytes);
        internal Action<Func<Task>> DispatchUpdate = handle =>
            Dispatcher.DispatchOnMainThread(() => _ = handle());
        internal Action<Action, float> ScheduleRetry = (action, delay) =>
        {
            if (delay > 0f) Dispatcher.DispatchDelayedOnMainThread(action, delay);
            else Dispatcher.DispatchOnMainThread(action);
        };

        // An initialization owns both the client and its listener. Delayed work
        // must match this startup as well as the shared Core authority.
        private sealed class Startup
        {
            internal FirebaseProviderSession Session;
            internal IRemoteConfigManager Manager;
            internal IConfigClient Client;
            internal Action Unsubscribe;
            internal bool Initialized;
            internal bool Ready;
            internal int FetchVersion;
            internal long CacheWriteSequence;
            internal readonly List<(string, FirebaseRemoteValueType)> CachedKeys = new();
        }

        private void OnEnable() => _enabled = true;

        private void OnDisable()
        {
            _enabled = false;
            EndStartup();
        }

        private void EndStartup()
        {
            var previous = _startup;
            _startup = null;
            previous?.Unsubscribe?.Invoke();
        }

        private bool IsCurrent(Startup startup) =>
            startup != null && ReferenceEquals(_startup, startup) && startup.Session?.IsCurrent == true;

        public void Initialize() => _ = InitializeAsync();

        internal async Task InitializeAsync()
        {
            EndStartup();
            if (!_enabled) return;

            var startup = new Startup { Manager = Manager };
            _startup = startup;
            try
            {
                startup.Session = CaptureSession();
                await startup.Session.EnsureAsync();
            }
            catch (Exception ex)
            {
                if (ReferenceEquals(_startup, startup) &&
                    (startup.Session == null || startup.Session.IsCurrent))
                {
                    QuickLog.Warning<FirebaseRemoteConfigProvider>(
                        "Firebase Core unavailable for Remote Config: {0}", ex);
                }
                return;
            }

            if (!IsCurrent(startup)) return;
            try
            {
                startup.Client = AcquireClient();
            }
            catch (Exception ex)
            {
                QuickLog.Warning<FirebaseRemoteConfigProvider>(
                    "Failed to acquire Firebase Remote Config: {0}", ex);
                return;
            }
            await InitializeInternalAsync(startup, 0);
        }

        private async Task<Dictionary<string, object>> GetDefaults(IRemoteConfigManager manager)
        {
            Dictionary<string, object> defaults = new Dictionary<string, object>();
            if (manager?.Config == null)
            {
                QuickLog.Warning<FirebaseRemoteConfigProvider>(
                    "Remote Config manager is not ready while building Firebase defaults."
                );
                return defaults;
            }

            // Find All Types
            PropertyInfo[] properties = manager.Config.GetType().GetProperties();
            foreach (PropertyInfo pi in properties)
            {
                RemoteConfigAttribute attribute = pi.GetCustomAttribute<RemoteConfigAttribute>();
                if (attribute == null) continue;
                defaults.Add(attribute.Key, attribute.DefaultValue);
            }

            // Add Cached Config Key
            string cachePath = CachePath();
            if (File.Exists(cachePath))
            {
                try
                {
                    await TryApplyCachedDefaults(cachePath, defaults);
                }
                catch (Exception ex)
                {
                    QuickLog.Warning<FirebaseRemoteConfigProvider>(
                        "Failed to load cached Firebase Remote Config: {0}",
                        ex
                    );
                }
            }

            return defaults;
        }

        private async Task TryApplyCachedDefaults(
            string filePath,
            Dictionary<string, object> defaults)
        {
            if (!File.Exists(filePath))
                return;

            using Stream stream = File.OpenRead(filePath);
            using var reader = new StreamReader(stream);
            string json = await reader.ReadToEndAsync();
            JObject jObject = JObject.Parse(json);

            JToken metadataToken = jObject["_metadata"];
            if (metadataToken?["cachedAt"] != null)
            {
                DateTime cachedAt =
                    metadataToken["cachedAt"]
                        .ToObject<DateTime>();
                double ageSeconds =
                    (DateTime.UtcNow - cachedAt).TotalSeconds;
                if (ageSeconds > localCacheExpirationSeconds)
                {
                    QuickLog.Info<FirebaseRemoteConfigProvider>(
                        "Local Firebase cache expired "
                        + "({0:F0}s old, max {1:F0}s). "
                        + "Using hardcoded defaults.",
                        ageSeconds,
                        localCacheExpirationSeconds
                    );
                    return;
                }
            }

            List<string> keys = new List<string>(defaults.Keys);
            foreach (string key in keys)
            {
                switch (defaults[key])
                {
                    case string:
                        defaults[key] =
                            jObject[key]?.ToString()
                            ?? defaults[key];
                        break;
                    case bool:
                        defaults[key] =
                            jObject[key]?.ToObject<bool>()
                            ?? defaults[key];
                        break;
                    case int:
                        defaults[key] =
                            jObject[key]?.ToObject<int>()
                            ?? defaults[key];
                        break;
                    case float:
                        defaults[key] =
                            jObject[key]?.ToObject<float>()
                            ?? defaults[key];
                        break;
                }
            }
        }

        private async Task InitializeInternalAsync(Startup startup, int attempt)
        {
            if (!IsCurrent(startup)) return;
            if (attempt >= 4)
            {
                QuickLog.Critical<FirebaseRemoteConfigProvider>(
                    "Firebase Remote Config initialization failed after multiple attempts.");
                return;
            }

            try
            {
                await startup.Client.ActivateAsync();
            }
            catch (Exception ex)
            {
                RetryInitialize(startup, attempt, "activation", ex);
                return;
            }
            if (!IsCurrent(startup)) return;

            Dictionary<string, object> defaults;
            try
            {
                defaults = await GetDefaults(startup.Manager);
            }
            catch (Exception ex)
            {
                if (IsCurrent(startup))
                    QuickLog.Warning<FirebaseRemoteConfigProvider>(
                        "Failed to build Firebase Remote Config defaults: {0}", ex);
                return;
            }
            if (!IsCurrent(startup)) return;

            startup.CachedKeys.Clear();
            foreach ((string key, object value) in defaults)
            {
                if (value is string) startup.CachedKeys.Add((key, FirebaseRemoteValueType.String));
                else if (value is bool) startup.CachedKeys.Add((key, FirebaseRemoteValueType.Boolean));
                else if (value is int) startup.CachedKeys.Add((key, FirebaseRemoteValueType.Integer));
                else if (value is float) startup.CachedKeys.Add((key, FirebaseRemoteValueType.Float));
            }
            try
            {
                await startup.Client.SetDefaultsAsync(defaults);
                if (!IsCurrent(startup)) return;
                startup.Unsubscribe = startup.Client.Subscribe((error, keys) =>
                {
                    if (IsCurrent(startup))
                        DispatchUpdate(() => HandleConfigUpdateAsync(startup, error, keys));
                });
                startup.Initialized = true;
                QuickLog.Info<FirebaseRemoteConfigProvider>("Firebase Remote Config initialized: {0}", true);
            }
            catch (Exception ex)
            {
                RetryInitialize(startup, attempt, "defaults/listener setup", ex);
            }
        }

        private void RetryInitialize(Startup startup, int attempt, string phase, Exception error)
        {
            if (!IsCurrent(startup)) return;
            QuickLog.Warning<FirebaseRemoteConfigProvider>(
                "Firebase Remote Config {0} failed: {1}", phase, error);
            ScheduleRetry(() => _ = InitializeInternalAsync(startup, attempt + 1), 1.0f);
        }

        public void Refresh() => _ = RefreshAsync();

        internal Task RefreshAsync()
        {
            var startup = _startup;
            if (!IsCurrent(startup) || !startup.Initialized) return Task.CompletedTask;

            startup.Ready = false;
            return RefreshInternalAsync(startup, ++startup.FetchVersion, 0);
        }

        private async Task RefreshInternalAsync(Startup startup, int version, int attempt)
        {
            if (!IsCurrent(startup) || version != startup.FetchVersion) return;
            if (attempt >= 4)
            {
                QuickLog.Critical<FirebaseRemoteConfigProvider>(
                    "Firebase Remote Config fetch failed after multiple attempts.");
                return;
            }

            startup.Ready = false;
            Task fetch = null;
            try
            {
                fetch = startup.Client.FetchAsync(TimeSpan.FromSeconds(sdkCacheExpirationSeconds));
                await fetch;
            }
            catch (OperationCanceledException) when (fetch?.IsFaulted != true)
            {
                return;
            }
            catch (Exception ex)
            {
                if (IsCurrent(startup) && version == startup.FetchVersion)
                {
                    QuickLog.Warning<FirebaseRemoteConfigProvider>("Firebase Remote Config fetch failed: {0}", ex);
                    ScheduleRetry(() => _ = RefreshInternalAsync(startup, version, attempt + 1), 0f);
                }
                return;
            }
            if (!IsCurrent(startup) || version != startup.FetchVersion) return;

            switch (startup.Client.FetchStatus)
            {
                case ConfigFetchStatus.Success:
                    startup.Ready = true;
                    break;

                case ConfigFetchStatus.Pending:
                    ScheduleRetry(
                        () => _ = RefreshInternalAsync(startup, version, attempt + 1), 1.0f);
                    return;

                case ConfigFetchStatus.Failure:
                    QuickLog.Warning<FirebaseRemoteConfigProvider>(
                        "Firebase Remote Config fetch failed."
                    );
                    ScheduleRetry(() => _ = RefreshInternalAsync(startup, version, attempt + 1), 0f);
                    return;

                default:
                    return;
            }

            // Save Cached Config
            try
            {
                if (await CacheRemoteConfig(startup, version) &&
                    IsCurrent(startup) && version == startup.FetchVersion)
                    QuickLog.Info<FirebaseRemoteConfigProvider>("Firebase Remote Config cached successfully.");
            }
            catch (Exception ex)
            {
                if (IsCurrent(startup) && version == startup.FetchVersion)
                    QuickLog.Warning<FirebaseRemoteConfigProvider>(
                        "Failed to save cached Firebase Remote Config: {0}", ex);
            }
        }

        private async Task<bool> CacheRemoteConfig(Startup startup, int version)
        {
            if (!IsCurrent(startup) || version != startup.FetchVersion) return false;
            long writeSequence = ++startup.CacheWriteSequence;
            JObject jObject = new JObject();
            foreach ((string key, FirebaseRemoteValueType type) in startup.CachedKeys)
            {
                object value = startup.Client.GetValue(key, type);
                jObject[key] = value == null ? JValue.CreateNull() : JToken.FromObject(value);
            }
            jObject["_metadata"] = new JObject
            {
                ["cachedAt"] = DateTime.UtcNow
            };

            byte[] bytes = Encoding.UTF8.GetBytes(jObject.ToString());
            string filePath = CachePath();

            // Ensure directory exists
            string dir = Path.GetDirectoryName(filePath);
            if (!Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            string temporaryPath = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await WriteCacheBytesAsync(temporaryPath, bytes);

                // Both the authority check and commit run on the main thread, with
                // no yield between them. Stale writes never touch the live cache.
                if (!IsCurrent(startup) || version != startup.FetchVersion ||
                    writeSequence != startup.CacheWriteSequence) return false;
                if (File.Exists(filePath)) File.Replace(temporaryPath, filePath, null);
                else File.Move(temporaryPath, filePath);
                return true;
            }
            finally
            {
                File.Delete(temporaryPath);
            }
        }

        private async Task HandleConfigUpdateAsync(Startup startup, string error, string keys)
        {
            if (!IsCurrent(startup)) return;
            if (error != null)
            {
                QuickLog.Warning<FirebaseRemoteConfigProvider>(
                    "Config update listener error: {0}", error
                );
                return;
            }

            QuickLog.Info<FirebaseRemoteConfigProvider>(
                "Updated keys: {0}", keys
            );

            try
            {
                if (!await startup.Client.ActivateAsync() || !IsCurrent(startup)) return;
                // A newer refresh can supersede the cache write, but must not
                // suppress acquisition of this still-current activated update.
                await CacheRemoteConfig(startup, startup.FetchVersion);
                if (!IsCurrent(startup)) return;

                var method = startup.Manager?.GetType().GetMethod(
                    "AcquireRemoteConfig",
                    System.Reflection.BindingFlags.Public
                    | System.Reflection.BindingFlags.Instance
                );
                method?.Invoke(startup.Manager, null);
            }
            catch (Exception ex)
            {
                if (IsCurrent(startup))
                    QuickLog.Warning<FirebaseRemoteConfigProvider>("Failed to handle config update: {0}", ex);
            }
        }

        public bool TryGetConfig<T>(string key, out T result)
        {
            result = default;
            var startup = _startup;
            if (!IsCurrent(startup) || startup.Client == null) return false;

            try
            {
                switch (typeof(T))
                {
                    case Type t when t == typeof(string):
                        result = (T)startup.Client.GetValue(key, FirebaseRemoteValueType.String);
                        return true;
                    case Type t when t == typeof(bool):
                        result = (T)Convert.ChangeType(startup.Client.GetValue(key, FirebaseRemoteValueType.Boolean), t);
                        return true;
                    case Type t when t == typeof(int):
                        result = (T)Convert.ChangeType(startup.Client.GetValue(key, FirebaseRemoteValueType.Integer), t);
                        return true;
                    case Type t when t == typeof(float):
                        result = (T)Convert.ChangeType(startup.Client.GetValue(key, FirebaseRemoteValueType.Float), t);
                        return true;
                    default:
                        return false;
                }
            }
            catch (Exception ex)
            {
                QuickLog.Warning<FirebaseRemoteConfigProvider>(
                    "Failed to get remote config value for key {0}: {1}",
                    key, ex
                );
                return false;
            }
        }

        internal enum ConfigFetchStatus { Unknown, Success, Pending, Failure }

        internal interface IConfigClient
        {
            Task<bool> ActivateAsync();
            Task SetDefaultsAsync(Dictionary<string, object> defaults);
            Task FetchAsync(TimeSpan expiration);
            ConfigFetchStatus FetchStatus { get; }
            object GetValue(string key, FirebaseRemoteValueType type);
            Action Subscribe(Action<string, string> callback);
        }

        private sealed class ConfigClient : IConfigClient
        {
            private readonly FirebaseRemoteConfig _config;

            internal ConfigClient(FirebaseRemoteConfig config) => _config = config;
            public Task<bool> ActivateAsync() => _config.ActivateAsync();
            public Task SetDefaultsAsync(Dictionary<string, object> defaults) => _config.SetDefaultsAsync(defaults);
            public Task FetchAsync(TimeSpan expiration) => _config.FetchAsync(expiration);
            public ConfigFetchStatus FetchStatus => _config.Info.LastFetchStatus switch
            {
                LastFetchStatus.Success => ConfigFetchStatus.Success,
                LastFetchStatus.Pending => ConfigFetchStatus.Pending,
                LastFetchStatus.Failure => ConfigFetchStatus.Failure,
                _ => ConfigFetchStatus.Unknown
            };
            public object GetValue(string key, FirebaseRemoteValueType type)
            {
                ConfigValue value = _config.GetValue(key);
                return type switch
                {
                    FirebaseRemoteValueType.String => value.StringValue,
                    FirebaseRemoteValueType.Boolean => value.BooleanValue,
                    FirebaseRemoteValueType.Integer => value.LongValue,
                    FirebaseRemoteValueType.Float => value.DoubleValue,
                    _ => throw new ArgumentOutOfRangeException(nameof(type))
                };
            }

            public Action Subscribe(Action<string, string> callback)
            {
                void Handle(object sender, ConfigUpdateEventArgs args)
                {
                    if (args.Error == RemoteConfigError.None)
                        callback(null, string.Join(", ", args.UpdatedKeys));
                    else
                        callback(args.Error.ToString(), null);
                }
                _config.OnConfigUpdateListener += Handle;
                return () => _config.OnConfigUpdateListener -= Handle;
            }
        }

        private static string GetCacheFilePath(string key)
        {
            return Path.Combine(
                Application.persistentDataPath,
                "com.hapiga.cache",
                key + ".json"
            );
        }
    }
}

#endif
