#if FIREBASE_REMOTE && !CREATIVE_WEBGL && !PLA_CREATIVE_BUILD
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Com.Scheherazade.Common.Integration.RemoteConfig;
using NUnit.Framework;
using UnityEngine;

namespace Com.Scheherazade.Common.Integration.Editor.Tests
{
    public sealed class FirebaseRemoteConfigStartupTests
    {
        private FirebaseRemoteConfigProvider _provider;
        private string _cacheDirectory;

        [SetUp]
        public void SetUp()
        {
            _provider = ScriptableObject.CreateInstance<FirebaseRemoteConfigProvider>();
            _cacheDirectory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            _provider.CachePath = () => Path.Combine(_cacheDirectory, "config.json");
        }

        [TearDown]
        public void TearDown()
        {
            if (_provider != null) UnityEngine.Object.DestroyImmediate(_provider);
            if (Directory.Exists(_cacheDirectory)) Directory.Delete(_cacheDirectory, true);
        }

        [Test]
        public void DestroyBeforeInitialize_DoesNotCaptureCoreOrAcquireConfig()
        {
            var captures = 0;
            var acquisitions = 0;
            _provider.CaptureSession = () => { ++captures; return null; };
            _provider.AcquireClient = () => { ++acquisitions; return new Client(); };
            _provider.Refresh();
            Assert.That(_provider.TryGetConfig<int>("key", out _), Is.False);
            UnityEngine.Object.DestroyImmediate(_provider);
            Assert.That(captures, Is.Zero);
            Assert.That(acquisitions, Is.Zero);
        }

        [Test]
        public async Task FailedCore_SettlesWithoutAcquiringConfigOrSettingReadiness()
        {
            var attempts = 0;
            using var owner = new ThirdPartyManager(() =>
            {
                ++attempts;
                return Task.FromException(new InvalidOperationException("Fake Core failure"));
            });
            var acquisitions = 0;
            Bind(owner, () => { ++acquisitions; return new Client(); });

            await _provider.InitializeAsync();
            await _provider.RefreshAsync();
            Assert.That(_provider.TryGetConfig<int>("key", out _), Is.False);
            Assert.That(_provider.IsInitialized, Is.False);
            Assert.That(_provider.IsReady, Is.False);
            UnityEngine.Object.DestroyImmediate(_provider);
            Assert.That(attempts, Is.EqualTo(1));
            Assert.That(acquisitions, Is.Zero);
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task PendingCoreCompletion_DoesNotAcquireAfterAuthorityLossOrDisable(bool disable)
        {
            var core = new TaskCompletionSource<bool>();
            using var owner = new ThirdPartyManager(() => core.Task);
            var acquisitions = 0;
            Bind(owner, () => { ++acquisitions; return new Client(); });
            var init = _provider.InitializeAsync();
            Assert.That(init.IsCompleted, Is.False);
            await _provider.RefreshAsync();
            Assert.That(_provider.TryGetConfig<int>("key", out _), Is.False);
            Assert.That(acquisitions, Is.Zero);

            if (disable) UnityEngine.Object.DestroyImmediate(_provider);
            else owner.Dispose();
            core.SetResult(true);
            await init;
            Assert.That(acquisitions, Is.Zero);
            Assert.That(_provider.IsInitialized, Is.False);
            Assert.That(_provider.IsReady, Is.False);
        }

        [Test]
        public async Task ConfigOnlyInitializationAndFetch_HaveSeparateReadinessAndKeepValues()
        {
            // Only the shared Core owner is installed: no centre, tracking manager, or consent.
            using var owner = new ThirdPartyManager(() => Task.CompletedTask);
            var activation = new TaskCompletionSource<bool>();
            var client = new Client { Activation = activation.Task };
            Bind(owner, () => client);
            var init = _provider.InitializeAsync();
            Assert.That(_provider.IsInitialized, Is.False);
            Assert.That(_provider.IsReady, Is.False);

            activation.SetResult(false); // Nothing new to activate is still successful startup.
            await init;
            Assert.That(_provider.IsInitialized, Is.True);
            Assert.That(_provider.IsReady, Is.False);
            Assert.That(_provider.TryGetConfig<int>("key", out int value), Is.True);
            Assert.That(value, Is.EqualTo(42));

            var fetch = new TaskCompletionSource<bool>();
            client.Fetch = fetch.Task;
            var refresh = _provider.RefreshAsync();
            Assert.That(_provider.IsReady, Is.False);
            fetch.SetResult(true);
            await refresh;
            Assert.That(_provider.IsReady, Is.True);
            Assert.That(client.FetchExpiration, Is.EqualTo(TimeSpan.FromHours(12)));
        }

        [Test]
        public async Task DuplicateInitialization_DetachesExactOldClientAndFencesItsPendingFetch()
        {
            using var owner = new ThirdPartyManager(() => Task.CompletedTask);
            var fetch = new TaskCompletionSource<bool>();
            var first = new Client { Fetch = fetch.Task };
            var second = new Client();
            var client = first;
            Bind(owner, () => client);
            await _provider.InitializeAsync();
            var oldRefresh = _provider.RefreshAsync();

            client = second;
            await _provider.InitializeAsync();
            Assert.That(first.Unsubscribes, Is.EqualTo(1));
            Assert.That(second.Subscriptions, Is.EqualTo(1));
            fetch.SetResult(true);
            await oldRefresh;
            Assert.That(first.StatusReads, Is.Zero);
            Assert.That(_provider.IsInitialized, Is.True);
            Assert.That(_provider.IsReady, Is.False);

            owner.Dispose();
            Assert.That(_provider.TryGetConfig<int>("key", out _), Is.False);
            Assert.That(_provider.IsInitialized, Is.False);
            UnityEngine.Object.DestroyImmediate(_provider);
            Assert.That(first.Unsubscribes, Is.EqualTo(1));
            Assert.That(second.Unsubscribes, Is.EqualTo(1));
        }

        [Test]
        public async Task ManagerChange_FencesActivationBeforeDefaultsOrSubscription()
        {
            using var owner = new ThirdPartyManager(() => Task.CompletedTask);
            var activation = new TaskCompletionSource<bool>();
            var client = new Client { Activation = activation.Task };
            Bind(owner, () => client);
            _provider.Manager = new Manager();
            var init = _provider.InitializeAsync();
            Assert.That(client.Activations, Is.EqualTo(1));

            _provider.Manager = new Manager();
            activation.SetResult(true);
            await init;
            Assert.That(client.DefaultCalls, Is.Zero);
            Assert.That(client.Subscriptions, Is.Zero);
            Assert.That(_provider.IsInitialized, Is.False);
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task UnsuccessfulCurrentFetch_DoesNotUsePreviousSuccessOrCache(bool faulted)
        {
            using var owner = new ThirdPartyManager(() => Task.CompletedTask);
            var client = new Client();
            Bind(owner, () => client);
            var retries = new Queue<Action>();
            _provider.ScheduleRetry = (action, delay) => retries.Enqueue(action);
            await _provider.InitializeAsync();
            await _provider.RefreshAsync();
            Assert.That(_provider.IsReady, Is.True);
            Assert.That(client.StatusReads, Is.EqualTo(1));
            File.WriteAllText(_provider.CachePath(), "previous cache");

            client.Fetch = faulted
                ? Task.FromException(new InvalidOperationException("Fake fetch fault"))
                : Task.FromCanceled(new CancellationToken(true));
            await _provider.RefreshAsync();

            Assert.That(_provider.IsReady, Is.False);
            Assert.That(client.StatusReads, Is.EqualTo(1));
            Assert.That(File.ReadAllText(_provider.CachePath()), Is.EqualTo("previous cache"));
            Assert.That(retries.Count, Is.EqualTo(faulted ? 1 : 0));
            if (faulted)
            {
                // No full delay or network; make the queued retry succeed and commit.
                client.Fetch = Task.CompletedTask;
                _provider.WriteCacheBytesAsync = (path, bytes) =>
                {
                    File.WriteAllBytes(path, bytes);
                    return Task.CompletedTask;
                };
                retries.Dequeue()();
                Assert.That(_provider.IsReady, Is.True);
                Assert.That(File.ReadAllText(_provider.CachePath()), Does.Contain("cachedAt"));
            }
        }

        [Test]
        public async Task CanceledDefaults_DoesNotInitializeOrSubscribe()
        {
            using var owner = new ThirdPartyManager(() => Task.CompletedTask);
            var client = new Client { Defaults = Task.FromCanceled(new CancellationToken(true)) };
            Bind(owner, () => client);
            var retries = new Queue<Action>();
            _provider.ScheduleRetry = (action, delay) => retries.Enqueue(action);
            await _provider.InitializeAsync();

            Assert.That(client.DefaultCalls, Is.EqualTo(1));
            Assert.That(client.Subscriptions, Is.Zero);
            Assert.That(_provider.IsInitialized, Is.False);
            Assert.That(_provider.IsReady, Is.False);
            Assert.That(retries.Count, Is.EqualTo(1));
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task CachedDefaults_KeepDeclaredTypesAndRespectLocalExpiration(bool expired)
        {
            using var owner = new ThirdPartyManager(() => Task.CompletedTask);
            var client = new Client();
            Bind(owner, () => client);
            _provider.Manager = new Manager { Config = new TestDefaults() };
            Directory.CreateDirectory(_cacheDirectory);
            var cachedAt = DateTime.UtcNow.AddHours(expired ? -48 : -1);
            File.WriteAllText(_provider.CachePath(),
                $"{{\"_metadata\":{{\"cachedAt\":\"{cachedAt:O}\"}},\"text\":\"cached\",\"flag\":true,\"int\":42,\"float\":2.5}}");

            await _provider.InitializeAsync();
            Assert.That(client.AppliedDefaults["text"], Is.EqualTo(expired ? "default" : "cached"));
            Assert.That(client.AppliedDefaults["flag"], Is.TypeOf<bool>().And.EqualTo(!expired));
            Assert.That(client.AppliedDefaults["int"], Is.TypeOf<int>().And.EqualTo(expired ? 1 : 42));
            Assert.That(client.AppliedDefaults["float"], Is.TypeOf<float>().And.EqualTo(expired ? 1.5f : 2.5f));
        }

        [TestCase("disable")]
        [TestCase("reinitialize")]
        [TestCase("refresh")]
        public async Task SupersededCacheWrite_DoesNotReplaceLiveFileAndCleansTemp(string replacement)
        {
            using var owner = new ThirdPartyManager(() => Task.CompletedTask);
            var client = new Client();
            Bind(owner, () => client);
            await _provider.InitializeAsync();
            Directory.CreateDirectory(_cacheDirectory);
            string cachePath = _provider.CachePath();
            File.WriteAllText(cachePath, "previous cache");
            var finishWrite = new TaskCompletionSource<bool>();
            string temporaryPath = null;
            _provider.WriteCacheBytesAsync = (path, bytes) =>
            {
                temporaryPath = path;
                File.WriteAllBytes(path, bytes);
                return finishWrite.Task;
            };
            var stale = _provider.RefreshAsync();
            Assert.That(stale.IsCompleted, Is.False);
            Assert.That(temporaryPath, Is.Not.EqualTo(cachePath));
            Assert.That(File.Exists(temporaryPath), Is.True);

            if (replacement == "disable") UnityEngine.Object.DestroyImmediate(_provider);
            else if (replacement == "reinitialize") await _provider.InitializeAsync();
            else
            {
                client.Fetch = Task.FromCanceled(new CancellationToken(true));
                await _provider.RefreshAsync();
            }
            finishWrite.SetResult(true);
            await stale;

            Assert.That(File.ReadAllText(cachePath), Is.EqualTo("previous cache"));
            Assert.That(File.Exists(temporaryPath), Is.False);
        }

        [Test]
        public async Task OlderRealtimeSnapshot_CannotOverwriteNewerCommitWithinSameFetchVersion()
        {
            using var owner = new ThirdPartyManager(() => Task.CompletedTask);
            var client = new Client();
            Bind(owner, () => client);
            _provider.Manager = new Manager { Config = new TestDefaults() };
            var updates = new Queue<Func<Task>>();
            _provider.DispatchUpdate = updates.Enqueue;
            await _provider.InitializeAsync();

            var finishOldWrite = new TaskCompletionSource<bool>();
            var stagedPaths = new List<string>();
            _provider.WriteCacheBytesAsync = (path, bytes) =>
            {
                stagedPaths.Add(path);
                File.WriteAllBytes(path, bytes);
                return stagedPaths.Count == 1 ? finishOldWrite.Task : Task.CompletedTask;
            };
            client.Update("int");
            var oldUpdate = updates.Dequeue()();
            Assert.That(oldUpdate.IsCompleted, Is.False);
            Assert.That(File.Exists(stagedPaths[0]), Is.True);

            client.IntegerValue = 84;
            client.Update("int");
            await updates.Dequeue()();
            string newest = File.ReadAllText(_provider.CachePath());
            Assert.That(newest, Does.Contain("\"int\": 84"));

            finishOldWrite.SetResult(true);
            await oldUpdate;
            Assert.That(File.ReadAllText(_provider.CachePath()), Is.EqualTo(newest));
            Assert.That(stagedPaths.Count, Is.EqualTo(2));
            Assert.That(stagedPaths[0], Is.Not.EqualTo(stagedPaths[1]));
            foreach (string path in stagedPaths) Assert.That(File.Exists(path), Is.False);
        }

        private void Bind(ThirdPartyManager owner, Func<FirebaseRemoteConfigProvider.IConfigClient> acquire)
        {
            _provider.CaptureSession = () => new FirebaseProviderSession(owner);
            _provider.AcquireClient = acquire;
        }

        private sealed class Client : FirebaseRemoteConfigProvider.IConfigClient
        {
            internal Task<bool> Activation = Task.FromResult(true);
            internal Task Fetch = Task.CompletedTask;
            internal Task Defaults = Task.CompletedTask;
            internal Dictionary<string, object> AppliedDefaults;
            internal TimeSpan FetchExpiration;
            internal int StatusReads;
            internal int Subscriptions;
            internal int Unsubscribes;
            internal int Activations;
            internal int DefaultCalls;
            internal long IntegerValue = 42;
            private Action<string, string> _callback;

            public Task<bool> ActivateAsync()
            {
                ++Activations;
                return Activation;
            }
            public Task SetDefaultsAsync(Dictionary<string, object> defaults)
            {
                ++DefaultCalls;
                AppliedDefaults = defaults;
                return Defaults;
            }
            public Task FetchAsync(TimeSpan expiration)
            {
                FetchExpiration = expiration;
                return Fetch;
            }
            public FirebaseRemoteConfigProvider.ConfigFetchStatus FetchStatus
            {
                get { ++StatusReads; return FirebaseRemoteConfigProvider.ConfigFetchStatus.Success; }
            }
            public object GetValue(string key, FirebaseRemoteValueType type) => type switch
            {
                FirebaseRemoteValueType.String => "fake value",
                FirebaseRemoteValueType.Boolean => true,
                FirebaseRemoteValueType.Integer => IntegerValue,
                FirebaseRemoteValueType.Float => 2.5,
                _ => throw new ArgumentOutOfRangeException(nameof(type))
            };
            internal void Update(string keys) => _callback(null, keys);
            public Action Subscribe(Action<string, string> callback)
            {
                ++Subscriptions;
                _callback = callback;
                return () =>
                {
                    ++Unsubscribes;
                    _callback = null;
                };
            }
        }

        private sealed class Manager : IRemoteConfigManager
        {
            public event Action<IRemoteConfigData> ConfigAcquired { add { } remove { } }
            public IEnumerable<IRemoteConfigProvider> Providers => throw new NotSupportedException();
            public Type RemoteConfigType => throw new NotSupportedException();
            public object Config { get; set; }
            public RemoteConfigStatus Status => throw new NotSupportedException();
            public IReadOnlyDictionary<string, IRemoteConfigProvider> ResolvedProviders => throw new NotSupportedException();
            public bool TryGetSourceProvider(string key, out IRemoteConfigProvider provider) =>
                throw new NotSupportedException();
            public void RegisterProvider(IRemoteConfigProvider provider) => throw new NotSupportedException();
            public void Initialize(float timeOut = float.MaxValue) => throw new NotSupportedException();
            public IEnumerator InitializeCoroutine(float timeOut) => throw new NotSupportedException();
        }

        private sealed class TestDefaults
        {
            [RemoteConfig(Key = "text", DefaultValue = "default")] public string Text { get; }
            [RemoteConfig(Key = "flag", DefaultValue = false)] public bool Flag { get; }
            [RemoteConfig(Key = "int", DefaultValue = 1)] public int Integer { get; }
            [RemoteConfig(Key = "float", DefaultValue = 1.5f)] public float Float { get; }
        }
    }
}
#endif
