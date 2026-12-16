#if FIREBASE_ANALYTICS && !CREATIVE_WEBGL && !PLA_CREATIVE_BUILD

using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using Com.Scheherazade.Common.Integration.Tracking;
using NUnit.Framework;
using UnityEngine;

namespace Com.Scheherazade.Common.Integration.Editor.Tests
{
    public sealed class FirebaseTrackingStartupTests
    {
        private FirebaseTrackingProvider _provider;
        private ConsentManager _manager;
        private int _events;

        [SetUp]
        public void SetUp()
        {
            _provider = ScriptableObject.CreateInstance<FirebaseTrackingProvider>();
            _manager = new ConsentManager { AllowTracking = true };
            _provider.TrackingManager = _manager;
            _events = 0;
        }

        [TearDown]
        public void TearDown()
        {
            if (_provider != null) UnityEngine.Object.DestroyImmediate(_provider);
        }

        [Test]
        public async Task CoreSuccessIsNotAnalyticsReadiness()
        {
            var core = new TaskCompletionSource<bool>();
            var analytics = new TaskCompletionSource<bool>();
            using var owner = new ThirdPartyManager(() => core.Task);
            int analyticsCalls = 0;
            var startup = Start(owner, () =>
            {
                analyticsCalls++;
                return analytics.Task;
            });

            Assert.That(startup.MoveNext(), Is.True);
            Assert.That(analyticsCalls, Is.Zero);
            AssertAllRoutesBlocked();

            var sharedCore = owner.EnsureFirebaseCoreAsync();
            core.SetResult(true);
            await sharedCore;
            Assert.That(startup.MoveNext(), Is.True);
            Assert.That(analyticsCalls, Is.EqualTo(1));
            AssertAllRoutesBlocked();

            analytics.SetResult(true);
            Assert.That(startup.MoveNext(), Is.False);
            Assert.That(_provider.IsInitialized, Is.True);
            Assert.That(_provider.IsTrackingEnabled, Is.True);
            _provider.TrackAction(new TrackingActionInfo { ActionId = "ready" });
            Assert.That(_events, Is.EqualTo(1));
        }

        [Test]
        public void CoreFailureNeverCallsAnalyticsOrAutomaticallyRetries()
        {
            int coreCalls = 0;
            int analyticsCalls = 0;
            using var owner = new ThirdPartyManager(() =>
            {
                coreCalls++;
                return Task.FromException(new InvalidOperationException("fake Core failure"));
            });

            var startup = Start(owner, () =>
            {
                analyticsCalls++;
                return Task.CompletedTask;
            });
            Assert.That(startup.MoveNext(), Is.False);
            Assert.That(coreCalls, Is.EqualTo(1));
            Assert.That(analyticsCalls, Is.Zero);
            AssertAllRoutesBlocked();
        }

        [Test]
        public async Task RegrantWhileCoreIsPendingCannotStartAnalytics()
        {
            var core = new TaskCompletionSource<bool>();
            using var owner = new ThirdPartyManager(() => core.Task);
            int analyticsCalls = 0;
            var startup = Start(owner, () =>
            {
                analyticsCalls++;
                return Task.CompletedTask;
            });
            Assert.That(startup.MoveNext(), Is.True);

            _manager.AllowTracking = false;
            _manager.AllowTracking = true;
            var sharedCore = owner.EnsureFirebaseCoreAsync();
            core.SetResult(true);
            await sharedCore;

            Assert.That(startup.MoveNext(), Is.False);
            Assert.That(analyticsCalls, Is.Zero);
            AssertAllRoutesBlocked();
        }

        [Test]
        public void DeniedAdmissionDoesNotCaptureSessionOrStartOnRegrant()
        {
            _manager.AllowTracking = false;
            bool captured = false;
            var startup = _provider.BeginInitialization(
                () => { captured = true; return null; },
                () => throw new AssertionException("Unexpected Analytics session call"));
            _manager.AllowTracking = true;

            Assert.That(startup, Is.Null);
            Assert.That(captured, Is.False);
            AssertAllRoutesBlocked();
        }

        [Test]
        public void AnalyticsFailureCanRetryWithoutRequestingCoreAgain()
        {
            int coreCalls = 0;
            int analyticsCalls = 0;
            using var owner = new ThirdPartyManager(() =>
            {
                coreCalls++;
                return Task.CompletedTask;
            });
            var startup = Start(owner, () => ++analyticsCalls == 1
                ? Task.FromException(new InvalidOperationException("fake Analytics failure"))
                : Task.CompletedTask);

            Assert.That(startup.MoveNext(), Is.True);
            Assert.That(startup.Current, Is.InstanceOf<WaitForSeconds>());
            AssertAllRoutesBlocked();
            Assert.That(startup.MoveNext(), Is.False);
            Assert.That(coreCalls, Is.EqualTo(1));
            Assert.That(analyticsCalls, Is.EqualTo(2));
            Assert.That(_provider.IsTrackingEnabled, Is.True);
        }

        [TestCase("cleanup")]
        [TestCase("dispose session")]
        [TestCase("revoke and regrant")]
        [TestCase("manager shutdown")]
        [TestCase("disable provider")]
        [TestCase("replace request")]
        public void LateAnalyticsSuccessCannotEnableStaleRequest(string invalidation)
        {
            using var owner = new ThirdPartyManager(() => Task.CompletedTask);
            var analytics = new TaskCompletionSource<bool>();
            var startup = Start(owner, () => analytics.Task);
            Assert.That(startup.MoveNext(), Is.True);

            switch (invalidation)
            {
                case "cleanup": _provider.CleanUp(); break;
                case "dispose session": owner.Dispose(); break;
                case "revoke and regrant":
                    _manager.AllowTracking = false;
                    _manager.AllowTracking = true;
                    break;
                case "manager shutdown": _manager.Shutdown(); break;
                case "disable provider":
                    UnityEngine.Object.DestroyImmediate(_provider);
                    break;
                case "replace request":
                    Start(owner, () => Task.CompletedTask);
                    break;
            }

            analytics.SetResult(true);
            Assert.That(startup.MoveNext(), Is.False);
            AssertAllRoutesBlocked();
        }

        [Test]
        public void RevocationAndRegrantInvalidateAlreadyReadyProvider()
        {
            using var owner = new ThirdPartyManager(() => Task.CompletedTask);
            Assert.That(Start(owner, () => Task.CompletedTask).MoveNext(), Is.False);
            Assert.That(_provider.IsTrackingEnabled, Is.True);

            _manager.AllowTracking = false;
            _manager.AllowTracking = true;
            AssertAllRoutesBlocked();

            Assert.That(Start(owner, () => Task.CompletedTask).MoveNext(), Is.False);
            Assert.That(_provider.IsTrackingEnabled, Is.True);
        }

        [Test]
        public void PlainExternalManagerCanStartAndSendButStopsWhenConsentIsDenied()
        {
            var external = new PlainManager { AllowTracking = true };
            _provider.TrackingManager = external;
            using var owner = new ThirdPartyManager(() => Task.CompletedTask);
            Assert.That(Start(owner, () => Task.CompletedTask).MoveNext(), Is.False);
            Assert.That(_provider.IsTrackingEnabled, Is.True);

            _provider.TrackAction(new TrackingActionInfo { ActionId = "legacy" });
            Assert.That(_events, Is.EqualTo(1));

            external.AllowTracking = false;
            _provider.TrackAction(new TrackingActionInfo { ActionId = "denied" });
            Assert.That(_provider.IsTrackingEnabled, Is.False);
            Assert.That(_events, Is.EqualTo(1));
        }

        private IEnumerator Start(ThirdPartyManager owner, Func<Task> analytics) =>
            _provider.BeginInitialization(
                () => new FirebaseProviderSession(owner),
                analytics,
                _ => _events++);

        private void AssertAllRoutesBlocked()
        {
            Assert.That(_provider.IsInitialized, Is.False);
            Assert.That(_provider.IsTrackingEnabled, Is.False);
            _provider.TrackAction(default);
            _provider.TrackScreen("blocked");
            _provider.TrackAdRevenue(default);
            _provider.TrackPurchaseRevenue(default);
            Assert.That(_events, Is.Zero);
        }

        private sealed class ConsentManager : PlainManager, IFirebaseTrackingConsentSource
        {
            private bool _allowTracking;
            public long ConsentEpoch { get; private set; }
            public bool IsConsentSourceActive => true;
            public override bool AllowTracking
            {
                get => _allowTracking;
                set
                {
                    if (_allowTracking == value) return;
                    _allowTracking = value;
                    InvalidateConsentSnapshots();
                }
            }
            public void InvalidateConsentSnapshots() => ConsentEpoch++;
            public override void Shutdown() => InvalidateConsentSnapshots();
        }

        private class PlainManager : ITrackingManager
        {
            public virtual bool AllowTracking { get; set; }
            public virtual void Shutdown() => throw new NotSupportedException();
            public List<ITrackingProvider> Providers { get; } = new();
            public string DeviceTrackingIdentifier { get; set; }
            public TrackingManagerStatus Status => TrackingManagerStatus.Uninitialized;
            public bool? IsTrackingFiltered => false;
            public void Initialize(float timeOut) => throw new NotSupportedException();
            public IEnumerator InitializeCoroutine(float timeOut) => throw new NotSupportedException();
            public void AssignFilteredTrackingDevices(params string[] ids) => throw new NotSupportedException();
            public void TrackScreen(string screenId) => throw new NotSupportedException();
            public void TrackAction(TrackingActionInfo info) => throw new NotSupportedException();
            public void TrackAdRevenue(AdTrackingInfo info) => throw new NotSupportedException();
            public void TrackPurchaseRevenue(PurchaseTrackingInfo info) => throw new NotSupportedException();
            public void TrackTemplatedEvent(string eventName) => throw new NotSupportedException();
            public void TrackTemplatedEvent(string eventName, ProviderIdentity mask) => throw new NotSupportedException();
        }
    }
}

#endif
