#if FIREBASE_ANALYTICS && FIREBASE_REMOTE && !CREATIVE_WEBGL && !PLA_CREATIVE_BUILD

using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Com.Scheherazade.Common.Integration.RemoteConfig;
using Com.Scheherazade.Common.Integration.Segmentation;
using Com.Scheherazade.Common.Integration.Tracking;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Com.Scheherazade.Common.Integration.Editor.Tests
{
    public sealed class FirebaseSharedStartupIntegrationTests
    {
        [Test]
        public async Task SharedCoreDoesNotReplayRevokedSegmentationOrConflateProductReadiness()
        {
            var coreGate = new TaskCompletionSource<bool>();
            var analyticsGate = new TaskCompletionSource<bool>();
            int coreCalls = 0;
            int analyticsCalls = 0;
            int configAcquisitions = 0;
            int sessionCaptures = 0;
            var writes = new List<(string Key, string Value)>();
            var events = new List<string>();
            using var owner = new ThirdPartyManager(() =>
            {
                ++coreCalls;
                return coreGate.Task;
            });
            var session = new FirebaseProviderSession(owner);
            FirebaseProviderSession CaptureSession()
            {
                ++sessionCaptures;
                return session;
            }

            var consent = ScriptableObject.CreateInstance<RecordingTrackingManager>();
            var configClient = new ConfigClient();
            var tracking = ScriptableObject.CreateInstance<FirebaseTrackingProvider>();
            var segmentation = ScriptableObject.CreateInstance<FirebaseUserSegmentationTracker>();
            var config = ScriptableObject.CreateInstance<FirebaseRemoteConfigProvider>();
            Task pendingA = Task.CompletedTask;
            Task configStartup = Task.CompletedTask;

            try
            {
                consent.ActivateWithoutRegistration();
                var source = (IFirebaseTrackingConsentSource)consent;
                tracking.TrackingManager = consent;
                segmentation.GetTrackingManager = () => consent;
                segmentation.CaptureSession = CaptureSession;
                segmentation.SetUserProperty = (key, value) => writes.Add((key, value));
                config.Manager = new ConfigManager();
                config.CaptureSession = CaptureSession;
                config.CachePath = () => null; // No cache file on the initialization path.
                config.AcquireClient = () =>
                {
                    ++configAcquisitions;
                    return configClient;
                };

                IEnumerator StartTracking() => tracking.BeginInitialization(
                    CaptureSession,
                    () =>
                    {
                        ++analyticsCalls;
                        return analyticsGate.Task;
                    },
                    info => events.Add(info.ActionId)
                );

                Task Update(string label) => segmentation.UpdateAsync(
                    new SegmentationInformation
                    {
                        TrackerId = label + "-id",
                        TrackerName = label + "-tracker",
                        AdGroup = label + "-group",
                        CreativeName = label + "-creative",
                        CampaignName = label + "-campaign",
                        Network = label + "-network"
                    },
                    new SegmentationDeclaration { SegmentName = label }
                );

                var denied = Update("D");
                Assert.That(denied.IsCompletedSuccessfully, Is.True);
                Assert.That(sessionCaptures, Is.Zero);
                Assert.That(coreCalls, Is.Zero);
                Assert.That(writes, Is.Empty);

                consent.AllowTracking = true;
                pendingA = Update("A");
                var staleTracking = StartTracking();
                Assert.That(staleTracking, Is.Not.Null);
                Assert.That(staleTracking.MoveNext(), Is.True);
                configStartup = config.InitializeAsync();

                Assert.That(sessionCaptures, Is.EqualTo(3));
                Assert.That(coreCalls, Is.EqualTo(1));
                Assert.That(pendingA.IsCompleted, Is.False);
                Assert.That(configStartup.IsCompleted, Is.False);
                Assert.That(configAcquisitions, Is.Zero);
                Assert.That(analyticsCalls, Is.Zero);
                Assert.That(writes, Is.Empty);
                Assert.That(config.IsInitialized, Is.False);
                Assert.That(tracking.IsInitialized, Is.False);

                long admittedEpoch = source.ConsentEpoch;
                consent.AllowTracking = false;
                long deniedEpoch = source.ConsentEpoch;
                Assert.That(deniedEpoch, Is.GreaterThan(admittedEpoch));
                consent.AllowTracking = true;
                Assert.That(source.ConsentEpoch, Is.GreaterThan(deniedEpoch));
                coreGate.SetResult(true);
                await Task.WhenAll(pendingA, configStartup);
                Assert.That(staleTracking.MoveNext(), Is.False);
                Assert.That(analyticsCalls, Is.Zero);
                Assert.That(writes, Is.Empty, "Neither denied D nor revoked A can replay after Core.");

                Assert.That(configAcquisitions, Is.EqualTo(1));
                Assert.That(configClient.InitializationCalls, Is.EqualTo(new[] { "activate", "defaults", "subscribe" }));
                Assert.That(config.IsInitialized, Is.True);
                Assert.That(config.IsReady, Is.False, "Config has initialized, not fetched.");
                Assert.That(config.TryGetConfig<int>("startup_test", out int value), Is.True);
                Assert.That(value, Is.EqualTo(17));
                Assert.That(tracking.IsTrackingEnabled, Is.False);

                var freshTracking = StartTracking();
                Assert.That(freshTracking, Is.Not.Null);
                Assert.That(freshTracking.MoveNext(), Is.True);
                Assert.That(analyticsCalls, Is.EqualTo(1));
                Assert.That(tracking.IsInitialized, Is.False, "Core success is not Analytics readiness.");
                tracking.TrackAction(new TrackingActionInfo { ActionId = "before-analytics" });
                Assert.That(events, Is.Empty);

                await Update("B");
                Assert.That(writes, Is.EqualTo(new[]
                {
                    ("user_segment", "B"),
                    ("attrib_tracker_id", "B-id"),
                    ("attrib_tracker_name", "B-tracker"),
                    ("attrib_ad_group", "B-group"),
                    ("attrib_creative", "B-creative"),
                    ("attrib_campaign", "B-campaign"),
                    ("attrib_network", "B-network")
                }));
                Assert.That(tracking.IsTrackingEnabled, Is.False);

                analyticsGate.SetResult(true);
                Assert.That(freshTracking.MoveNext(), Is.False);
                Assert.That(tracking.IsInitialized, Is.True);
                Assert.That(tracking.IsTrackingEnabled, Is.True);
                tracking.TrackAction(new TrackingActionInfo { ActionId = "after-analytics" });
                Assert.That(events, Is.EqualTo(new[] { "after-analytics" }));
                Assert.That(writes, Has.Count.EqualTo(7));
                Assert.That(analyticsCalls, Is.EqualTo(1));
                Assert.That(coreCalls, Is.EqualTo(1));

                long readyEpoch = source.ConsentEpoch;
                Object.DestroyImmediate(consent);
                Assert.That(source.ConsentEpoch, Is.GreaterThan(readyEpoch));
                Assert.That(source.IsConsentSourceActive, Is.False);
                Assert.That(tracking.IsTrackingEnabled, Is.False);
            }
            finally
            {
                Object.DestroyImmediate(config);
                Object.DestroyImmediate(segmentation);
                Object.DestroyImmediate(tracking);
                if (consent != null) Object.DestroyImmediate(consent);
                owner.Dispose();
                coreGate.TrySetResult(true);
                analyticsGate.TrySetResult(true);
                await Task.WhenAll(pendingA, configStartup);
            }
        }

        [Test]
        public async Task ConfigOnlyInitializesWhileTrackingConsentStaysDenied()
        {
            var coreGate = new TaskCompletionSource<bool>();
            int coreCalls = 0;
            using var owner = new ThirdPartyManager(() =>
            {
                ++coreCalls;
                return coreGate.Task;
            });
            var session = new FirebaseProviderSession(owner);
            var consent = ScriptableObject.CreateInstance<RecordingTrackingManager>();
            var tracking = ScriptableObject.CreateInstance<FirebaseTrackingProvider>();
            var config = ScriptableObject.CreateInstance<FirebaseRemoteConfigProvider>();
            var client = new ConfigClient();
            int acquisitions = 0;
            Task startup = Task.CompletedTask;

            try
            {
                consent.ActivateWithoutRegistration();
                var source = (IFirebaseTrackingConsentSource)consent;
                long deniedEpoch = source.ConsentEpoch;
                tracking.TrackingManager = consent;
                Assert.That(consent.AllowTracking, Is.False);
                Assert.That(tracking.BeginInitialization(
                    () => throw new AssertionException("Denied Tracking captured Core."),
                    () => throw new AssertionException("Denied Tracking requested Analytics.")
                ), Is.Null);
                Assert.That(coreCalls, Is.Zero);

                config.Manager = new ConfigManager();
                config.CaptureSession = () => session;
                config.CachePath = () => null;
                config.AcquireClient = () =>
                {
                    ++acquisitions;
                    return client;
                };
                startup = config.InitializeAsync();
                Assert.That(coreCalls, Is.EqualTo(1));
                Assert.That(startup.IsCompleted, Is.False);
                Assert.That(acquisitions, Is.Zero);

                coreGate.SetResult(true);
                await startup;
                Assert.That(config.IsInitialized, Is.True);
                Assert.That(acquisitions, Is.EqualTo(1));
                Assert.That(client.InitializationCalls, Is.EqualTo(new[] { "activate", "defaults", "subscribe" }));
                Assert.That(consent.AllowTracking, Is.False);
                Assert.That(source.ConsentEpoch, Is.EqualTo(deniedEpoch));
                Assert.That(tracking.IsInitialized, Is.False);
                Assert.That(coreCalls, Is.EqualTo(1));
            }
            finally
            {
                Object.DestroyImmediate(config);
                Object.DestroyImmediate(tracking);
                Object.DestroyImmediate(consent);
                owner.Dispose();
                coreGate.TrySetResult(true);
                await startup;
            }
        }

        private sealed class ConfigData : IRemoteConfigData
        {
            [RemoteConfigAttribute(Key = "startup_test", DefaultValue = 17)]
            public int TestValue => 17;
        }

        private sealed class ConfigManager : IRemoteConfigManager
        {
            public object Config { get; } = new ConfigData();
            public Type RemoteConfigType => typeof(ConfigData);
            public RemoteConfigStatus Status => RemoteConfigStatus.Initialized;
            public IEnumerable<IRemoteConfigProvider> Providers => Array.Empty<IRemoteConfigProvider>();
            public IReadOnlyDictionary<string, IRemoteConfigProvider> ResolvedProviders => null;
            public event Action<IRemoteConfigData> ConfigAcquired { add { } remove { } }
            public bool TryGetSourceProvider(string key, out IRemoteConfigProvider provider)
            {
                provider = null;
                return false;
            }
            public void RegisterProvider(IRemoteConfigProvider provider) => throw new NotSupportedException();
            public void Initialize(float timeOut) => throw new NotSupportedException();
            public IEnumerator InitializeCoroutine(float timeOut) => throw new NotSupportedException();
        }

        private sealed class ConfigClient : FirebaseRemoteConfigProvider.IConfigClient
        {
            private Dictionary<string, object> _defaults;
            internal List<string> InitializationCalls { get; } = new();

            public Task<bool> ActivateAsync()
            {
                InitializationCalls.Add("activate");
                return Task.FromResult(true);
            }

            public Task SetDefaultsAsync(Dictionary<string, object> defaults)
            {
                InitializationCalls.Add("defaults");
                _defaults = defaults;
                return Task.CompletedTask;
            }

            public Action Subscribe(Action<string, string> callback)
            {
                InitializationCalls.Add("subscribe");
                return () => { };
            }

            public object GetValue(string key, FirebaseRemoteValueType type) => _defaults[key];
            public Task FetchAsync(TimeSpan expiration) => throw new NotSupportedException();
            public FirebaseRemoteConfigProvider.ConfigFetchStatus FetchStatus => throw new NotSupportedException();
        }

        private sealed class RecordingTrackingManager : TrackingManagerBase<RecordingTrackingManager>
        {
            // Base OnEnable registers globally and invalidates any previous manager.
            // Skip registration and seed only the active bit on this test instance.
            protected override void OnEnable() { }
            // Unity also sends Reset on CreateInstance in Edit Mode. This
            // consent-only fixture deliberately has no serialized provider config.
            public override void Reset() { }

            internal void ActivateWithoutRegistration()
            {
                var active = typeof(TrackingManagerBase<RecordingTrackingManager>).GetField(
                    "_firebaseConsentSourceActive", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.That(active, Is.Not.Null, "Update the isolated activation seam if the field changes.");
                active.SetValue(this, true);
            }
        }
    }
}

#endif
