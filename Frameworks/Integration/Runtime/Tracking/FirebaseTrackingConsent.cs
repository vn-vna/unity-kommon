using System.Threading;

namespace Com.Scheherazade.Common.Integration.Tracking
{
    /// <summary>
    /// Optional consent history for custom tracking managers. Advance the revision on
    /// every AllowTracking transition and on consent-owner resets or retirement.
    /// Read and update it on the integration thread; never reuse a revision.
    /// </summary>
    public interface ITrackingConsentRevision
    {
        long ConsentRevision { get; }
    }

    internal interface IFirebaseTrackingConsentSource
    {
        long ConsentEpoch { get; }
        bool IsConsentSourceActive { get; }
        void InvalidateConsentSnapshots();
    }

    internal interface IFirebaseTrackingConsentInvalidation
    {
        CancellationToken ConsentInvalidation { get; }
    }

    // Main-thread observation only, like the integration manager lifecycle.
    // Legacy managers can authorize immediate work, but not deferred payloads.
    internal readonly struct FirebaseTrackingConsent
    {
        private readonly ITrackingManager _manager;
        private readonly long _epoch;
        private readonly bool _hasHistory;
        internal CancellationToken Invalidation { get; }

        private FirebaseTrackingConsent(ITrackingManager manager, long epoch, bool hasHistory)
        {
            _manager = manager;
            _epoch = epoch;
            _hasHistory = hasHistory;
            Invalidation = (manager as IFirebaseTrackingConsentInvalidation)?.ConsentInvalidation ?? default;
        }

        internal static FirebaseTrackingConsent Capture(ITrackingManager manager)
        {
            if (manager == null || !manager.AllowTracking) return default;
            if (manager is IFirebaseTrackingConsentSource source)
                return source.IsConsentSourceActive
                    ? new FirebaseTrackingConsent(manager, source.ConsentEpoch, true)
                    : default;
            if (manager is ITrackingConsentRevision revision)
                return new FirebaseTrackingConsent(manager, revision.ConsentRevision, true);
            return new FirebaseTrackingConsent(manager, 0, false);
        }

        /// <summary>Same authorized owner, allowed now. Not proof of consent continuity.</summary>
        internal bool CanAuthorizeCurrent(ITrackingManager manager) =>
            manager != null && ReferenceEquals(_manager, manager) && manager.AllowTracking
            && (!(manager is IFirebaseTrackingConsentSource source) || source.IsConsentSourceActive);

        internal bool HasHistory => _hasHistory;

        internal bool IsCurrent(ITrackingManager manager)
        {
            if (!_hasHistory || !CanAuthorizeCurrent(manager)) return false;
            return manager is IFirebaseTrackingConsentSource source
                ? source.ConsentEpoch == _epoch
                : manager is ITrackingConsentRevision revision && revision.ConsentRevision == _epoch;
        }
    }
}
