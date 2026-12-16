#if FIREBASE_ANALYTICS && !CREATIVE_WEBGL && !PLA_CREATIVE_BUILD
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Com.Scheherazade.Common.Integration.Segmentation;
using Com.Scheherazade.Common.Integration.Tracking;
using NUnit.Framework;
using UnityEngine;

namespace Com.Scheherazade.Common.Integration.Editor.Tests
{
    public sealed class SegmentationConsentTests
    {
        private FirebaseUserSegmentationTracker _tracker;
        private ThirdPartyManager _core;
        private TaskCompletionSource<bool> _coreReady;
        private ITrackingManager _manager;
        private int _coreStarts;
        private readonly List<(string Name, string Value)> _writes = new();

        [SetUp]
        public void SetUp()
        {
            _coreStarts = 0;
            _writes.Clear();
            _coreReady = new TaskCompletionSource<bool>();
            _core = new ThirdPartyManager(() =>
            {
                ++_coreStarts;
                return _coreReady.Task;
            });
            _manager = new ObservedManager { AllowTracking = true };
            _tracker = ScriptableObject.CreateInstance<FirebaseUserSegmentationTracker>();
            _tracker.CaptureSession = () => new FirebaseProviderSession(_core);
            _tracker.GetTrackingManager = () => _manager;
            _tracker.SetUserProperty = (key, value) => _writes.Add((key, value));
        }

        [TearDown]
        public void TearDown()
        {
            if (_tracker != null) Object.DestroyImmediate(_tracker);
            _core.Dispose();
            _coreReady.TrySetResult(true);
        }

        [TestCase("absent")]
        [TestCase("denied")]
        public async Task UnauthorizedUpdateDoesNotStartCoreOrReplay(string scenario)
        {
            switch (scenario)
            {
                case "absent": _manager = null; break;
                case "denied": _manager.AllowTracking = false; break;
            }

            await Update("discard");
            Assert.That(_coreStarts, Is.Zero);
            _manager = new ObservedManager { AllowTracking = true };
            var allowed = Update("keep");
            _coreReady.SetResult(true);
            await Finish(allowed);
            Assert.That(Segments(), Is.EqualTo(new[] { "keep" }));
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task RevocationThenRegrantDoesNotReplayPendingUpdate(bool publicOptIn)
        {
            if (publicOptIn) _manager = new RevisionManager { AllowTracking = true };
            var revoked = Update("discard");
            Assert.That(revoked.IsCompleted, Is.False);
            _manager.AllowTracking = false;
            _manager.AllowTracking = true;
            var allowed = Update("keep");
            _coreReady.SetResult(true);
            await Finish(Task.WhenAll(revoked, allowed));
            Assert.That(Segments(), Is.EqualTo(new[] { "keep" }));
        }

        [Test]
        public async Task LegacyManagerDropsColdUpdateAndWritesFreshWarmUpdateSynchronously()
        {
            _manager = new ExternalManager { AllowTracking = true };
            var snapshot = FirebaseTrackingConsent.Capture(_manager);
            Assert.That(snapshot.CanAuthorizeCurrent(_manager), Is.True);
            Assert.That(snapshot.IsCurrent(_manager), Is.False);
            Assert.That(snapshot.CanAuthorizeCurrent(new ExternalManager { AllowTracking = true }), Is.False);

            Assert.That(Update("discard").IsCompleted, Is.True);
            Assert.That(_coreStarts, Is.EqualTo(1));
            _manager.AllowTracking = false;
            Assert.That(snapshot.CanAuthorizeCurrent(_manager), Is.False);
            _manager.AllowTracking = true;
            _coreReady.SetResult(true);
            await Finish(_core.EnsureFirebaseCoreAsync());
            Assert.That(_writes, Is.Empty);

            var fresh = Update("keep");
            Assert.That(fresh.IsCompleted, Is.True);
            Assert.That(Segments(), Is.EqualTo(new[] { "keep" }));
            Assert.That(_writes.Count, Is.EqualTo(7));
            await fresh;
        }

        [Test]
        public async Task StalledCoreRetainsAtMostTheDocumentedLimitAndDropsNewest()
        {
            int capacity = FirebaseUserSegmentationTracker.MaxRetainedUpdates;
            var pending = Enumerable.Range(0, capacity).Select(i => Update(i.ToString())).ToArray();
            Assert.That(pending.All(task => !task.IsCompleted), Is.True);
            Assert.That(Update("overflow").IsCompleted, Is.True);
            Assert.That(_writes, Is.Empty);
            Assert.That(_coreStarts, Is.EqualTo(1));
            _coreReady.SetResult(true);
            await Finish(Task.WhenAll(pending));
            await Finish(Update("after drain"));
            Assert.That(Segments(), Is.EqualTo(Enumerable.Range(0, capacity)
                .Select(i => i.ToString()).Concat(new[] { "after drain" })));
        }

        [Test]
        public void OffThreadEntryDoesNotReadManagerOrTouchCore()
        {
            int reads = 0;
            _tracker.GetTrackingManager = () =>
            {
                ++reads;
                return _manager;
            };
            // Invoke on an actual worker without depending on NUnit's await context.
            Task.Run(() => Update("off-thread")).GetAwaiter().GetResult();
            Assert.That(reads, Is.Zero);
            Assert.That(_coreStarts, Is.Zero);
            Assert.That(_writes, Is.Empty);
        }

        [Test]
        public async Task ShutdownRejectsFreshUpdatesUntilReopenedAndInvalidatesPendingUpdate()
        {
            var manager = new ObservedManager { AllowTracking = true };
            _manager = manager;
            var pending = Update("before shutdown");
            manager.Shutdown();
            Assert.That(manager.AllowTracking, Is.True);
            Assert.That(Update("during shutdown").IsCompleted, Is.True);
            manager.Initialize(0);
            var reopened = Update("after reopen");
            _coreReady.SetResult(true);
            await Finish(Task.WhenAll(pending, reopened));
            Assert.That(Segments(), Is.EqualTo(new[] { "after reopen" }));
        }

        [Test]
        public async Task AuthorizedUpdatesKeepOrderAndOriginalValues()
        {
            var info = new SegmentationInformation
            {
                TrackerId = "id", TrackerName = "tracker", AdGroup = "group",
                CreativeName = "creative", CampaignName = "campaign", Network = "network"
            };
            var declaration = new SegmentationDeclaration { SegmentName = "first" };
            var first = _tracker.UpdateAsync(info, declaration);
            var second = Update("second");
            info.TrackerId = "changed";
            declaration.SegmentName = "changed";
            _coreReady.SetResult(true);
            await Finish(Task.WhenAll(first, second));

            Assert.That(_coreStarts, Is.EqualTo(1));
            Assert.That(_writes.Take(7), Is.EqualTo(new[]
            {
                ("user_segment", "first"), ("attrib_tracker_id", "id"),
                ("attrib_tracker_name", "tracker"), ("attrib_ad_group", "group"),
                ("attrib_creative", "creative"), ("attrib_campaign", "campaign"), ("attrib_network", "network")
            }));
            Assert.That(Segments(), Is.EqualTo(new[] { "first", "second" }));
        }

        [TestCase("tracker-disabled")]
        [TestCase("manager-replaced")]
        [TestCase("session-retired")]
        public async Task OwnerInvalidationDropsPendingWrite(string scenario)
        {
            var pending = Update("discard");
            switch (scenario)
            {
                case "tracker-disabled": Object.DestroyImmediate(_tracker); break;
                case "manager-replaced": _manager = new ObservedManager { AllowTracking = true }; break;
                default: _core.Dispose(); break;
            }
            _coreReady.SetResult(true);
            await Finish(pending);
            Assert.That(_writes, Is.Empty);
        }

        private Task Update(string segment) => _tracker.UpdateAsync(
            new SegmentationInformation(), new SegmentationDeclaration { SegmentName = segment });

        private IEnumerable<string> Segments() =>
            _writes.Where(write => write.Name == "user_segment").Select(write => write.Value);

        private static async Task Finish(Task task)
        {
            Assert.That(await Task.WhenAny(task, Task.Delay(3000)), Is.SameAs(task));
            await task;
        }

        private class ExternalManager : ITrackingManager
        {
            public List<ITrackingProvider> Providers => null;
            public virtual bool AllowTracking { get; set; }
            public string DeviceTrackingIdentifier { get; set; }
            public TrackingManagerStatus Status => TrackingManagerStatus.Uninitialized;
            public bool? IsTrackingFiltered => null;
            public virtual void Initialize(float timeOut) { }
            public IEnumerator InitializeCoroutine(float timeOut) { yield break; }
            public virtual void Shutdown() { }
            public void AssignFilteredTrackingDevices(params string[] ids) { }
            public void TrackScreen(string screenId) { }
            public void TrackAction(TrackingActionInfo info) { }
            public void TrackAdRevenue(AdTrackingInfo info) { }
            public void TrackPurchaseRevenue(PurchaseTrackingInfo info) { }
            public void TrackTemplatedEvent(string eventName) { }
            public void TrackTemplatedEvent(string eventName, ProviderIdentity mask) { }
        }

        private sealed class ObservedManager : ExternalManager, IFirebaseTrackingConsentSource
        {
            public override bool AllowTracking
            {
                get => base.AllowTracking;
                set
                {
                    if (base.AllowTracking != value) ++ConsentEpoch;
                    base.AllowTracking = value;
                }
            }
            public long ConsentEpoch { get; private set; }
            public bool IsConsentSourceActive { get; private set; } = true;
            public void InvalidateConsentSnapshots() => ++ConsentEpoch;
            public override void Shutdown()
            {
                IsConsentSourceActive = false;
                InvalidateConsentSnapshots();
            }
            public override void Initialize(float timeOut) => IsConsentSourceActive = true;
        }

        private sealed class RevisionManager : ExternalManager, ITrackingConsentRevision
        {
            public override bool AllowTracking
            {
                get => base.AllowTracking;
                set
                {
                    if (base.AllowTracking != value) ++ConsentRevision;
                    base.AllowTracking = value;
                }
            }

            public long ConsentRevision { get; private set; }
        }
    }
}
#endif
