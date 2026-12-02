using System;
using System.Collections;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Com.Scheherazade.Common.Logging;
using Com.Scheherazade.Common.Singleton;
using Com.Scheherazade.Common.Threading;
using UnityEngine;
using UnityEngine.Events;

namespace Com.Scheherazade.Common.Leaderboard
{
    [AddComponentMenu("")] // Hide Component
    public class LeaderboardDirector : SingletonBehavior<LeaderboardDirector>
    {
        #region Events & Delegates

        public event Action<string, long, string, LeaderboardScoreSubmissionMode> ScoreReported;
        public event Action<string, LeaderboardResult> LeaderboardFetched;
        public event Action<string, LeaderboardEntry> PlayerEntryFetched;
        public event Action<string, string> ErrorOccurred;

        #endregion

        #region Properties

        public LeaderboardManagerStatus Status { get; private set; } = LeaderboardManagerStatus.Uninitialized;

        public LeaderboardProviderFeatures ActiveProviderFeatures =>
            _activeProvider?.Features ?? LeaderboardProviderFeatures.None;

        #endregion

        #region Private Fields

        private LeaderboardConfiguration _config;
        private ILeaderboardProvider _activeProvider;

        #endregion

        #region Bootstrap

#if !CREATIVE_CORE_GAME && !CREATIVE_SIMULATOR_BUILD
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
#endif
        private static void Bootstrap()
        {
#if PLA_CREATIVE_BUILD
            return;
#endif
            LeaderboardConfiguration config = LeaderboardConfiguration.Instance;

            if (config == null)
            {
                QuickLog.Info<LeaderboardDirector>(
                    "Leaderboard disabled — no configuration found."
                );
                return;
            }

            if (!config.HasAnyProvider)
            {
                QuickLog.Info<LeaderboardDirector>(
                    "Leaderboard disabled — no provider configured."
                );
                return;
            }

            var go = new GameObject("[Scheherazade Leaderboard Director]");
            go.hideFlags = HideFlags.HideInHierarchy;
            go.AddComponent<LeaderboardDirector>();
            go.AddComponent<KeepAliveComponent>();
        }

        #endregion

        #region Unity Callbacks

        protected override void Awake()
        {
            base.Awake();

            try
            {
                LoadConfiguration();

                Status = LeaderboardManagerStatus.Uninitialized;

                QuickLog.Info<LeaderboardDirector>(
                    "Leaderboard director ready. Call Initialize() to start."
                );
            }
            catch (Exception ex)
            {
                QuickLog.Error<LeaderboardDirector>(
                    "Awake failed: {0}", ex.Message
                );
                Status = LeaderboardManagerStatus.Uninitialized;
            }
        }

        private void LoadConfiguration()
        {
            _config = LeaderboardConfiguration.Instance;

            if (_config == null) return;
            _activeProvider = _config.Provider;
            if (_activeProvider != null) return;

            QuickLog.Info<LeaderboardDirector>(
                "Leaderboard director created but no provider is configured. "
                + "Call Initialize() after assigning a provider."
            );
        }

        #endregion

        #region Initialization

        public void Initialize(float timeOut = float.MaxValue)
        {
            Dispatcher.DispatchCoroutine(InitializeCoroutine(timeOut));
        }

        public IEnumerator InitializeCoroutine(float timeOut = float.MaxValue)
        {
            if (_activeProvider == null)
            {
                QuickLog.Error<LeaderboardDirector>(
                    "No provider available. Cannot initialize."
                );
                Status = LeaderboardManagerStatus.Uninitialized;
                yield break;
            }

            Status = LeaderboardManagerStatus.Initializing;

            QuickLog.Info<LeaderboardDirector>(
                "Initializing leaderboard with provider '{0}'.",
                _activeProvider.ProviderId
            );

            Task<bool> initTask = _activeProvider.InitializeAsync();
            float timer = 0.0f;

            while (!initTask.IsCompleted && timer < timeOut)
            {
                timer += Time.deltaTime;
                yield return null;
            }

            if (_activeProvider.IsInitialized)
            {
                Status = LeaderboardManagerStatus.Ready;
                QuickLog.Info<LeaderboardDirector>(
                    "Leaderboard initialized successfully with provider '{0}'.",
                    _activeProvider.ProviderId
                );
                yield break;
            }

            if (timer >= timeOut)
            {
                QuickLog.Error<LeaderboardDirector>(
                    "Leaderboard initialization timed out after {0:F1}s.",
                    timeOut
                );
                Status = LeaderboardManagerStatus.Uninitialized;
                yield break;
            }

            QuickLog.Error<LeaderboardDirector>(
                "Leaderboard initialization failed for provider '{0}'.",
                _activeProvider.ProviderId
            );

            Status = LeaderboardManagerStatus.Uninitialized;
        }

        public async Task<bool> InitializeAsync(float timeOut = float.MaxValue)
        {
            if (_activeProvider == null)
            {
                QuickLog.Error<LeaderboardDirector>(
                    "No provider available. Cannot initialize."
                );
                Status = LeaderboardManagerStatus.Uninitialized;
                return false;
            }

            Status = LeaderboardManagerStatus.Initializing;

            QuickLog.Info<LeaderboardDirector>(
                "Initializing leaderboard with provider '{0}'.",
                _activeProvider.ProviderId
            );

            try
            {
                return await InitializeInternalAsyncUnsafe(timeOut);
            }
            catch (Exception ex)
            {
                QuickLog.Error<LeaderboardDirector>(
                    "Leaderboard initialization threw an exception: {0}",
                    ex.Message
                );
                Status = LeaderboardManagerStatus.Uninitialized;
                return false;
            }
        }

        private async Task<bool> InitializeInternalAsyncUnsafe(float timeOut)
        {
            Task<bool> initTask = _activeProvider.InitializeAsync();

            using CancellationTokenSource cts = new CancellationTokenSource();
            Task timeoutTask = Task.Delay(TimeSpan.FromSeconds(timeOut), cts.Token);
            Task completed = await Task.WhenAny(initTask, timeoutTask);

            if (completed != initTask)
            {
                QuickLog.Error<LeaderboardDirector>(
                    "Leaderboard initialization timed out after {0:F1}s.",
                    timeOut
                );
                Status = LeaderboardManagerStatus.Uninitialized;
                return false;
            }

            cts.Cancel();

            if (_activeProvider.IsInitialized)
            {
                Status = LeaderboardManagerStatus.Ready;
                QuickLog.Info<LeaderboardDirector>(
                    "Leaderboard initialized successfully with provider '{0}'.",
                    _activeProvider.ProviderId
                );
                return true;
            }

            QuickLog.Error<LeaderboardDirector>(
                "Leaderboard initialization failed for provider '{0}'.",
                _activeProvider.ProviderId
            );
            Status = LeaderboardManagerStatus.Uninitialized;
            return false;
        }

        public void Shutdown()
        {
            QuickLog.Info<LeaderboardDirector>("Shutting down leaderboard.");

            Status = LeaderboardManagerStatus.Uninitialized;
            _activeProvider = null;
        }

        #endregion

        #region Public Methods

        public async Task ReportScoreAsync(
            string leaderboardId, long score,
            string metadata = null,
            LeaderboardScoreSubmissionMode mode = LeaderboardScoreSubmissionMode.Best,
            CancellationToken ct = default
        )
        {
            EnsureReady();

            if (_activeProvider == null)
            {
                FireError("ReportScore", "No leaderboard provider available");
                return;
            }

            LeaderboardType type = ResolveLeaderboardType(leaderboardId);

            try
            {
                await _activeProvider.ReportScoreAsync(leaderboardId, score, metadata, type, mode, ct);

                QuickLog.Info<LeaderboardDirector>(
                    "Score reported: id='{0}', score={1}, mode={2}, type={3}",
                    leaderboardId, score, mode, type
                );

                ScoreReported?.Invoke(leaderboardId, score, metadata, mode);
            }
            catch (LeaderboardException)
            {
                throw;
            }
            catch (Exception ex)
            {
                QuickLog.Error<LeaderboardDirector>(
                    "ReportScore failed: id='{0}', score={1}, error={2}",
                    leaderboardId, score, ex.Message
                );

                ScoreSubmissionException wrapped = new ScoreSubmissionException(
                    leaderboardId, score,
                    $"Score submission failed via '{_activeProvider.ProviderId}'",
                    ex
                );

                ErrorOccurred?.Invoke("ReportScore", ex.Message);
                throw wrapped;
            }
        }

        public async Task<LeaderboardResult> FetchLeaderboardAsync(
            string leaderboardId, int index, int size,
            CancellationToken ct = default,
            LeaderboardTimeframe timeframe = LeaderboardTimeframe.AllTime
        )
        {
            EnsureReady();

            if (_activeProvider == null)
            {
                FireError("FetchLeaderboard", "No leaderboard provider available");
                return LeaderboardResult.Empty;
            }

            LeaderboardType type = ResolveLeaderboardType(leaderboardId);
            timeframe = ResolveTimeframe(timeframe);

            try
            {
                LeaderboardResult result = await _activeProvider
                    .FetchLeaderboardAsync(leaderboardId, index, size, type, ct, timeframe);

                QuickLog.Info<LeaderboardDirector>(
                    "Fetched leaderboard: id='{0}', index={1}, size={2}, tf={3}, entries={4}, total={5}",
                    leaderboardId, index, size, timeframe, result.Entries.Length, result.TotalPlayers
                );

                LeaderboardFetched?.Invoke(leaderboardId, result);
                return result;
            }
            catch (LeaderboardException)
            {
                throw;
            }
            catch (Exception ex)
            {
                QuickLog.Error<LeaderboardDirector>(
                    "FetchLeaderboard failed: id='{0}', index={1}, size={2}, tf={3}, error={4}",
                    leaderboardId, index, size, timeframe, ex.Message
                );

                ErrorOccurred?.Invoke("FetchLeaderboard", ex.Message);
                throw;
            }
        }

        public async Task<LeaderboardResult> FetchLeaderboardAroundPlayerAsync(
            string leaderboardId,
            int radius,
            CancellationToken ct = default,
            LeaderboardTimeframe timeframe = LeaderboardTimeframe.AllTime)
        {
            EnsureReady();

            if (_activeProvider == null)
            {
                FireError("FetchLeaderboardAroundPlayer", "No leaderboard provider available");
                return LeaderboardResult.Empty;
            }

            LeaderboardType type = ResolveLeaderboardType(leaderboardId);
            timeframe = ResolveTimeframe(timeframe);

            try
            {
                LeaderboardResult result = await _activeProvider
                    .FetchLeaderboardAroundPlayerAsync(leaderboardId, radius, type, ct, timeframe);

                QuickLog.Info<LeaderboardDirector>(
                    "Fetched around player: id='{0}', radius={1}, tf={2}, entries={3}, playerIndex={4}",
                    leaderboardId, radius, timeframe, result.Entries.Length, result.PlayerEntryIndex
                );

                LeaderboardFetched?.Invoke(leaderboardId, result);
                return result;
            }
            catch (LeaderboardException)
            {
                throw;
            }
            catch (Exception ex)
            {
                QuickLog.Error<LeaderboardDirector>(
                    "FetchLeaderboardAroundPlayer failed: id='{0}', radius={1}, tf={2}, error={3}",
                    leaderboardId, radius, timeframe, ex.Message
                );

                ErrorOccurred?.Invoke("FetchLeaderboardAroundPlayer", ex.Message);
                throw;
            }
        }

        public async Task<LeaderboardEntry> FetchPlayerEntryAsync(
            string leaderboardId,
            CancellationToken ct = default,
            LeaderboardTimeframe timeframe = LeaderboardTimeframe.AllTime
        )
        {
            EnsureReady();

            if (_activeProvider == null)
            {
                FireError("FetchPlayerEntry", "No leaderboard provider available");
                return default;
            }

            LeaderboardType type = ResolveLeaderboardType(leaderboardId);
            timeframe = ResolveTimeframe(timeframe);

            try
            {
                LeaderboardEntry entry = await _activeProvider
                    .FetchPlayerEntryAsync(leaderboardId, type, ct, timeframe);

                QuickLog.Info<LeaderboardDirector>(
                    "Fetched player entry: id='{0}', tf={1}, rank={2}, score={3}",
                    leaderboardId, timeframe, entry.Rank, entry.Score
                );

                PlayerEntryFetched?.Invoke(leaderboardId, entry);
                return entry;
            }
            catch (LeaderboardException)
            {
                throw;
            }
            catch (Exception ex)
            {
                QuickLog.Error<LeaderboardDirector>(
                    "FetchPlayerEntry failed: id='{0}', tf={1}, error={2}",
                    leaderboardId, timeframe, ex.Message
                );

                ErrorOccurred?.Invoke("FetchPlayerEntry", ex.Message);
                throw;
            }
        }

        #endregion

        #region Feature Query

        /// <summary>
        /// Returns <c>true</c> if the active provider supports the given feature.
        /// Safe to call before initialization (queries the provider instance directly).
        /// </summary>
        public bool SupportsFeature(LeaderboardProviderFeatures feature)
        {
            return (ActiveProviderFeatures & feature) == feature;
        }

        /// <summary>
        /// Returns <c>true</c> if the active provider natively supports the given timeframe.
        /// See <see cref="LeaderboardProviderFeatures.TimeFrameDaily"/> etc.
        /// </summary>
        public bool SupportsTimeframe(LeaderboardTimeframe timeframe)
        {
            return SupportsFeature(FeatureForTimeframe(timeframe));
        }

        #endregion

        #region Private Methods

        private void EnsureReady()
        {
            if (Status == LeaderboardManagerStatus.Ready) return;
            throw new LeaderboardNotInitializedException();
        }

        private LeaderboardTimeframe ResolveTimeframe(
            LeaderboardTimeframe requested)
        {
            if (requested == LeaderboardTimeframe.AllTime) return LeaderboardTimeframe.AllTime;
            if (SupportsTimeframe(requested)) return requested;

            QuickLog.Warning<LeaderboardDirector>(
                "Provider '{0}' does not natively support timeframe {1}. "
                + "Falling back to AllTime.",
                _activeProvider?.ProviderId ?? "none",
                requested
            );

            return LeaderboardTimeframe.AllTime;
        }

        private static LeaderboardProviderFeatures FeatureForTimeframe(
            LeaderboardTimeframe timeframe)
        {
            switch (timeframe)
            {
                case LeaderboardTimeframe.Daily:
                    return LeaderboardProviderFeatures.TimeFrameDaily;
                case LeaderboardTimeframe.Weekly:
                    return LeaderboardProviderFeatures.TimeFrameWeekly;
                case LeaderboardTimeframe.Monthly:
                    return LeaderboardProviderFeatures.TimeFrameMonthly;
                default:
                    return LeaderboardProviderFeatures.TimeFrameAllTime;
            }
        }

        private void FireError(string operation, string message)
        {
            ErrorOccurred?.Invoke(operation, message);
        }

        private LeaderboardType ResolveLeaderboardType(string leaderboardId)
        {
            if (_config == null) return LeaderboardType.Point;

            LeaderboardDefinition def = _config.Leaderboards
                .FirstOrDefault(d => d != null && d.Id == leaderboardId);

            if (def != null) return def.Type;

            QuickLog.Warning<LeaderboardDirector>(
                "No definition found for leaderboard '{0}'. Defaulting to Point type.",
                leaderboardId
            );

            return LeaderboardType.Point;
        }

        #endregion

        #region Nested Types

        public enum LeaderboardManagerStatus
        {
            Uninitialized,
            Initializing,
            Ready
        }

        #endregion
    }
}
