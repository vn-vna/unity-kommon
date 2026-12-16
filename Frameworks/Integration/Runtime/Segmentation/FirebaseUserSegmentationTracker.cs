#if FIREBASE_ANALYTICS && !CREATIVE_WEBGL && !PLA_CREATIVE_BUILD && (UNITY_EDITOR || (!CREATIVE_SIMULATOR_BUILD && !CREATIVE_CORE_GAME))

using System;
using System.Threading;
using System.Threading.Tasks;
using Com.Scheherazade.Common.Integration.Tracking;
using Com.Scheherazade.Common.Logging;
using Firebase.Analytics;
using UnityEngine;

namespace Com.Scheherazade.Common.Integration.Segmentation
{
    [CreateAssetMenu(
        fileName = "FirebaseUserSegmentationTracker",
        menuName = "Scheherazade/Segmentation Trackers/Firebase"
    )]
    public class FirebaseUserSegmentationTracker :
        ScriptableObject,
        IUserSegmentationTracker
    {
        // Includes the in-flight update and work from disabled/replaced lifecycles.
        // Drop the newest update at capacity so already-admitted updates keep order.
        internal const int MaxRetainedUpdates = 32;

        private IUserSegmentation _manager;
        private Task _tail = Task.CompletedTask;
        private Task _observedLegacyReadiness;
        private int _generation;
        private int _entryThreadId;
        private CancellationTokenSource _lifetime;
        private int _retainedUpdates;
        private bool _loggedOverflow;
        private bool _active;

        public IUserSegmentation Manager
        {
            get => _manager;
            set
            {
                if (ReferenceEquals(_manager, value)) return;
                _manager = value;
                InvalidatePendingUpdates();
            }
        }

        internal Func<ITrackingManager> GetTrackingManager { get; set; } = () => Integration.TrackingManager;
        internal Func<FirebaseProviderSession> CaptureSession { get; set; } = FirebaseProviderSession.Capture;
        internal Action<string, string> SetUserProperty { get; set; } =
            (name, value) => FirebaseAnalytics.SetUserProperty(name, value);

        private void OnEnable()
        {
            _active = true;
            Volatile.Write(ref _entryThreadId, Environment.CurrentManagedThreadId);
        }

        private void OnDisable()
        {
            Volatile.Write(ref _entryThreadId, 0);
            _active = false;
            InvalidatePendingUpdates();
        }

        private void InvalidatePendingUpdates()
        {
            ++_generation;
            _tail = Task.CompletedTask;
            var previous = _lifetime;
            _lifetime = null;
            previous?.Cancel();
            previous?.Dispose();
        }

        public void SegmentationDataUpdated(SegmentationInformation info, SegmentationDeclaration declaration)
        {
            _ = UpdateAsync(info, declaration);
        }

        internal Task UpdateAsync(SegmentationInformation info, SegmentationDeclaration declaration)
        {
            // Unity-owned state and the framework consent observer are main-thread only.
            // Never marshal a call across an unobserved consent transition.
            if (Volatile.Read(ref _entryThreadId) != Environment.CurrentManagedThreadId)
                return Task.CompletedTask;

            if (declaration == null)
            {
                QuickLog.Warning<FirebaseUserSegmentationTracker>(
                    "Segmentation declaration is null. Cannot update Firebase user property."
                );
                return Task.CompletedTask;
            }

            if (!_active) return Task.CompletedTask;
            var trackingManager = GetTrackingManager();
            var consent = FirebaseTrackingConsent.Capture(trackingManager);
            if (!consent.CanAuthorizeCurrent(trackingManager)) return Task.CompletedTask;

            if (_retainedUpdates >= MaxRetainedUpdates)
            {
                if (!_loggedOverflow)
                {
                    _loggedOverflow = true;
                    QuickLog.Warning<FirebaseUserSegmentationTracker>(
                        "Firebase segmentation update limit ({0}) reached. Dropping new updates until capacity is available.",
                        MaxRetainedUpdates);
                }
                return Task.CompletedTask;
            }

            int generation = _generation;
            FirebaseProviderSession readySession = null;
            if (!consent.HasHistory)
            {
                // Legacy managers can start shared Core, but this invocation must
                // not wait for either Core or a preceding update. Snapshot no data.
                try
                {
                    var session = CaptureSession();
                    Task readiness = session.EnsureAsync();
                    if (readiness.Status != TaskStatus.RanToCompletion)
                    {
                        if (!ReferenceEquals(_observedLegacyReadiness, readiness))
                        {
                            _observedLegacyReadiness = readiness;
                            _ = ObserveLegacyReadinessAsync(readiness);
                        }
                        return Task.CompletedTask;
                    }
                    if (!_tail.IsCompleted || _retainedUpdates >= MaxRetainedUpdates || generation != _generation)
                        return Task.CompletedTask;
                    readySession = session;
                }
                catch (OperationCanceledException) { return Task.CompletedTask; }
                catch (Exception ex)
                {
                    LogFailure(ex);
                    return Task.CompletedTask;
                }
            }

            // Copy only immutable strings, before awaiting Core or any preceding update.
            var values = new (string Name, string Value)[]
            {
                ("user_segment", declaration.SegmentName),
                ("attrib_tracker_id", info?.TrackerId),
                ("attrib_tracker_name", info?.TrackerName),
                ("attrib_ad_group", info?.AdGroup),
                ("attrib_creative", info?.CreativeName),
                ("attrib_campaign", info?.CampaignName),
                ("attrib_network", info?.Network)
            };
            var previous = _tail;
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var lifetime = (_lifetime ??= new CancellationTokenSource()).Token;
            _tail = completion.Task;
            ++_retainedUpdates;
            return ApplyAsync(previous, completion, generation, consent, lifetime, values, info != null, readySession);
        }

        private static async Task ObserveLegacyReadinessAsync(Task readiness)
        {
            try { await readiness; }
            catch (OperationCanceledException) { }
            catch (Exception ex) { LogFailure(ex); }
        }

        private static void LogFailure(Exception ex) =>
            QuickLog.Warning<FirebaseUserSegmentationTracker>(
                "Firebase segmentation update failed: {0}", ex.GetType().Name);

        private async Task ApplyAsync(
            Task previous,
            TaskCompletionSource<bool> completion,
            int generation,
            FirebaseTrackingConsent consent,
            CancellationToken lifetime,
            (string Name, string Value)[] values,
            bool hasAttribution,
            FirebaseProviderSession readySession)
        {
            // Release copied attribution as soon as the tracker or built-in consent
            // owner invalidates it, even if the shared Core task never completes.
            void ClearValues() => Array.Clear(values, 0, values.Length);
            using var onDisable = lifetime.Register(ClearValues);
            using var onRevoke = consent.Invalidation.Register(ClearValues);
            try
            {
                // Start Core for this request now rather than turning queued work into
                // a later retry. All pending requests share the owner's Core attempt.
                var session = readySession ?? CaptureSession();
                if (readySession == null)
                    await Task.WhenAll(previous, session.EnsureAsync());
                bool CanWrite()
                {
                    if (!_active || generation != _generation || !session.IsCurrent) return false;
                    var manager = GetTrackingManager();
                    return consent.HasHistory ? consent.IsCurrent(manager) : consent.CanAuthorizeCurrent(manager);
                }

                if (!CanWrite()) return;
                QuickLog.Info<FirebaseUserSegmentationTracker>(
                    "Updating Firebase user property for segmentation: [Segment = {0}]",
                    values[0].Value
                );
                for (int i = 0; i < (hasAttribution ? values.Length : 1); ++i)
                {
                    if (!CanWrite()) return;
                    SetUserProperty(values[i].Name, values[i].Value);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (_active && generation == _generation && consent.CanAuthorizeCurrent(GetTrackingManager()))
                    LogFailure(ex);
            }
            finally
            {
                // Even a synchronous startup failure must not let later work
                // overtake a still-pending earlier request.
                await previous;
                if (ReferenceEquals(_tail, completion.Task)) _tail = Task.CompletedTask;
                --_retainedUpdates;
                _loggedOverflow = false;
                completion.SetResult(true);
            }
        }
    }
}

#endif
