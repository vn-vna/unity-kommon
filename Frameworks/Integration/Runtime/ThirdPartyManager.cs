using System;
using System.Threading;
using System.Threading.Tasks;

namespace Com.Scheherazade.Common.Integration
{
#if UNITY_EDITOR
    public enum FirebaseCoreEditorStatus
    {
        OutsidePlayMode, NoActiveCentre, NotRequested, Starting, Ready,
        FailedCanRetry, FailedFinal, SessionClosed
    }
#endif
    /// <summary>Borrowed session readiness; only the integration centre can change its owner.</summary>
    public sealed class ThirdPartyReadiness
    {
        private ThirdPartyManager _owner;

        internal ThirdPartyReadiness() { }

        internal ThirdPartyManager CurrentOwner => Volatile.Read(ref _owner);

        public Task EnsureFirebaseCoreAsync()
        {
            var owner = Volatile.Read(ref _owner);
            return owner != null
                ? owner.EnsureFirebaseCoreAsync()
                : Task.FromCanceled(new CancellationToken(true));
        }

        internal void Activate(ThirdPartyManager owner) => Volatile.Write(ref _owner, owner);

        internal void Invalidate()
        {
            var owner = Volatile.Read(ref _owner);
            owner?.Dispose();
            Volatile.Write(ref _owner, null);
        }
    }

    /// <summary>Shares on-demand SDK readiness within one integration session.</summary>
    public sealed class ThirdPartyManager : IDisposable
    {
        private const int MaxAttempts = 2;
        private readonly object _gate = new object();
        private readonly Func<Func<bool>, Task> _initializeFirebaseCore;
        private readonly Func<bool> _isCurrentSession;
        private TaskCompletionSource<bool> _attempt;
        private int _attemptCount;
        private bool _canRetry;
        private bool _disposed;

#if UNITY_EDITOR
        internal FirebaseCoreEditorStatus InspectFirebaseCore()
        {
            lock (_gate)
            {
                if (!IsAlive()) return FirebaseCoreEditorStatus.SessionClosed;
                if (_attempt == null) return FirebaseCoreEditorStatus.NotRequested;
                if (!_attempt.Task.IsCompleted) return FirebaseCoreEditorStatus.Starting;
                if (_attempt.Task.Status == TaskStatus.RanToCompletion) return FirebaseCoreEditorStatus.Ready;
                return _canRetry ? FirebaseCoreEditorStatus.FailedCanRetry : FirebaseCoreEditorStatus.FailedFinal;
            }
        }
#endif

        public ThirdPartyManager(Func<Task> coreInitializer)
        {
            if (coreInitializer == null) throw new ArgumentNullException(nameof(coreInitializer));
            _initializeFirebaseCore = _ => coreInitializer();
        }

        internal ThirdPartyManager(Func<bool> isCurrentSession)
        {
            _initializeFirebaseCore = FirebaseCoreAdapter.InitializeAsync;
            _isCurrentSession = isCurrentSession;
        }

        /// <summary>
        /// Shares the current attempt and caches success or terminal failure. A retryable
        /// failure allows one more attempt, only on a subsequent explicit request.
        /// The faulted task carries the failure reason; session disposal cancels pending work.
        /// </summary>
        public Task EnsureFirebaseCoreAsync()
        {
            TaskCompletionSource<bool> attempt;
            lock (_gate)
            {
                if (!IsAlive()) return Task.FromCanceled(new CancellationToken(true));
                if (_attempt != null && !_canRetry) return _attempt.Task;

                _attemptCount++;
                _canRetry = false;
                attempt = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _attempt = attempt;
            }

            _ = RunAttemptAsync(attempt);
            return attempt.Task;
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _disposed = true;
                _attempt?.TrySetCanceled();
            }
        }

        internal bool IsAlive()
        {
            lock (_gate)
            {
                return !_disposed && (_isCurrentSession?.Invoke() ?? true);
            }
        }

        private async Task RunAttemptAsync(TaskCompletionSource<bool> attempt)
        {
            Exception failure = null;
            try
            {
                if (IsAlive()) await _initializeFirebaseCore(IsAlive).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                failure = exception;
            }

            lock (_gate)
            {
                if (!IsAlive()) attempt.TrySetCanceled();
                else if (failure == null) attempt.TrySetResult(true);
                else
                {
                    _canRetry = _attemptCount < MaxAttempts && !(failure is NotSupportedException);
                    attempt.TrySetException(failure);
                }
            }
        }
    }
}
