#if FIREBASE_ANALYTICS && !CREATIVE_WEBGL && !PLA_CREATIVE_BUILD && (UNITY_EDITOR || (!CREATIVE_SIMULATOR_BUILD && !CREATIVE_CORE_GAME))

using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using Com.Scheherazade.Common.Integration.Ads;
using Com.Scheherazade.Common.Integration.Converter;
using Com.Scheherazade.Common.Logging;
using Com.Scheherazade.Common.Threading;
using UnityEngine;

namespace Com.Scheherazade.Common.Integration.Tracking
{
    [Flags]
    public enum FirebaseRevenueTrackingOptions
    {
        None = 0,
        BannerAdsRevenue = 1 << 0,
        InterstitialAdsRevenue = 1 << 1,
        RewardedAdsRevenue = 1 << 2,
        AppOpenAdsRevenue = 1 << 3,
        IapRevenue = 1 << 4,
    }

    [Serializable]
    public struct FirebaseRevenueTrackingEvent
    {
        public string eventName;
        public FirebaseRevenueTrackingOptions trackingOptions;
    }

    [CreateAssetMenu(
        fileName = "FirebaseTrackingProvider",
        menuName = "Scheherazade/Tracking Providers/Firebase"
    )]
    public class FirebaseTrackingProvider :
        ScriptableObject,
        ITrackingProvider
    {
        public bool IsInitialized => IsReady(_request);
        public ITrackingManager TrackingManager
        {
            get => _trackingManager;
            set
            {
                if (ReferenceEquals(_trackingManager, value)) return;
                CleanUp();
                _trackingManager = value;
            }
        }
        public bool IsTrackingEnabled => IsInitialized;
        public TrackingProviderFeatures Features => TrackingProviderFeatures.AllFeatures;
        public TrackingProviderFeatures EnabledFeatures => enabledFeatures;
        public int Priority => 0;
        public ActionSeverity MinimumActionSeverity => minimumActionSeverity;
        public FirebaseRevenueTrackingEvent[] RevenueTrackingConfig => adsRevenueTrackingConfig;
        public float IapMultiplier => iapMultiplier;

        [SerializeField]
        private FirebaseRevenueTrackingEvent[] adsRevenueTrackingConfig;

        [SerializeField]
        private float iapMultiplier = 0.7f;

        [SerializeField]
        [TrackingFeatureFilter]
        private TrackingProviderFeatures enabledFeatures = TrackingProviderFeatures.AllFeatures;

        [SerializeField]
        private ActionSeverity minimumActionSeverity = ActionSeverity.Debug;

        [SerializeField]
        private int providerMaskNumber = 0;

        [SerializeField]
        private float initializationTimeout = 10f;

        [SerializeField]
        private int retryAttempt = 3;

        [SerializeField]
        private float retryDelay = 1.0f;

        private ITrackingManager _trackingManager;
        private StartupRequest _request;

        private sealed class StartupRequest
        {
            internal FirebaseProviderSession Session;
            internal FirebaseTrackingConsent Consent;
            internal Action<TrackingActionInfo> EventSink;
            internal bool AnalyticsReady;
        }

        public ProviderIdentity ProviderIdentity => (ProviderIdentity)(1 << providerMaskNumber);


        public void Initialize()
        {
            var startup = BeginInitialization(
                FirebaseProviderSession.Capture,
                () => Firebase.Analytics.FirebaseAnalytics.GetSessionIdAsync()
            );
            if (startup != null) Dispatcher.DispatchCoroutine(startup);
        }

        public void CleanUp() => _request = null;

        private void OnDisable() => CleanUp();

        // Capture ownership and consent at admission, before the coroutine runs.
        internal IEnumerator BeginInitialization(
            Func<FirebaseProviderSession> captureSession,
            Func<Task> getAnalyticsSession,
            Action<TrackingActionInfo> eventSink = null
        )
        {
            CleanUp();
            if (TrackingManager?.AllowTracking != true) return null;
            var consent = FirebaseTrackingConsent.Capture(TrackingManager);
            if (!consent.CanAuthorizeCurrent(TrackingManager)) return null;
            FirebaseProviderSession session;
            try
            {
                session = captureSession();
            }
            catch (InvalidOperationException ex)
            {
                QuickLog.Warning<FirebaseTrackingProvider>(
                    "Firebase Tracking startup unavailable: {0}", ex.Message
                );
                return null;
            }

            _request = new StartupRequest
            {
                Session = session,
                Consent = consent,
                EventSink = eventSink
            };
            return InitializeInternal(_request, getAnalyticsSession);
        }

        private bool IsCurrent(StartupRequest request) =>
            request != null &&
            ReferenceEquals(request, _request) &&
            request.Session.IsCurrent &&
            (request.Consent.HasHistory
                ? request.Consent.IsCurrent(TrackingManager)
                : request.Consent.CanAuthorizeCurrent(TrackingManager));

        private bool IsReady(StartupRequest request) =>
            request?.AnalyticsReady == true && IsCurrent(request);

        private IEnumerator InitializeInternal(StartupRequest request, Func<Task> getAnalyticsSession)
        {
            if (!IsCurrent(request)) yield break;
            var core = StartTask(request.Session.EnsureAsync);
            while (IsCurrent(request) && core != null && !core.IsCompleted) yield return null;
            if (!IsCurrent(request)) yield break;
            if (core?.IsCompletedSuccessfully != true)
            {
                QuickLog.Warning<FirebaseTrackingProvider>(
                    "Firebase Tracking startup stopped because Firebase Core did not become ready."
                );
                yield break;
            }

            // Core owns its retry budget. Only Analytics session failures use these retries.
            for (int attempt = 0; attempt <= retryAttempt && IsCurrent(request); attempt++)
            {
                var task = StartTask(getAnalyticsSession);
                float countdown = initializationTimeout;
                while (IsCurrent(request) && task != null && !task.IsCompleted && countdown >= 0)
                {
                    countdown -= Time.unscaledDeltaTime;
                    yield return null;
                }

                if (!IsCurrent(request)) yield break;
                if (task?.IsCompletedSuccessfully == true)
                {
                    request.AnalyticsReady = true;
                    QuickLog.Info<FirebaseTrackingProvider>("Firebase Tracking initialized successfully.");
                    yield break;
                }

                if (attempt == retryAttempt) break;
                QuickLog.Warning<FirebaseTrackingProvider>(
                    "Firebase Analytics session failed or timed out. Retrying..."
                );
                yield return new WaitForSeconds(retryDelay);
            }

            if (IsCurrent(request))
                QuickLog.Error<FirebaseTrackingProvider>(
                    "Firebase Analytics initialization failed after multiple attempts."
                );
        }

        private static Task StartTask(Func<Task> start)
        {
            try
            {
                Task task = start();
                // Observe late faults without letting continuations mutate provider state.
                _ = task.ContinueWith(faulted =>
                {
                    _ = faulted.Exception;
                }, default, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
                return task;
            }
            catch (Exception ex)
            {
                QuickLog.Error<FirebaseTrackingProvider>(
                    "Firebase SDK initialization error: {0}",
                    ex.Message
                );
                return null;
            }
        }

        public void TrackScreen(string screenId)
        {
            var request = _request;
            if (!IsReady(request)) return;

            QuickLog.Debug<FirebaseTrackingProvider>(
                "Start pushing screen event: {0}", screenId
            );

            SendAction(request, new TrackingActionInfo
            {
                ActionId = Firebase.Analytics.FirebaseAnalytics.EventScreenView,
                Parameters = new Dictionary<string, object>
                {
                    { Firebase.Analytics.FirebaseAnalytics.ParameterScreenName, screenId }
                }
            });

            QuickLog.Debug<FirebaseTrackingProvider>(
                "Finished pushing screen event: {0}", screenId
            );
        }

        public void TrackAction(TrackingActionInfo info) => SendAction(_request, info);

        private void SendAction(StartupRequest request, TrackingActionInfo info)
        {
            if (!IsReady(request)) return;
            if (request.EventSink != null)
            {
                request.EventSink(info);
                return;
            }

            QuickLog.Debug<FirebaseTrackingProvider>(
                "Start pushing action event: {0}", info.ActionId
            );

            List<Firebase.Analytics.Parameter> parameters = new List<Firebase.Analytics.Parameter>();
            CollectTrackingParameters(info, parameters);

            try
            {
                if (!IsReady(request)) return;
                Firebase.Analytics.FirebaseAnalytics.LogEvent(info.ActionId, parameters.ToArray());
            }
            catch (Exception ex)
            {
                QuickLog.Warning<FirebaseTrackingProvider>(
                    "Failed to log event {0} to Firebase Analytics: {1}",
                    info.ActionId, ex.Message
                );
            }

            QuickLog.Debug<FirebaseTrackingProvider>(
                "Finished pushing action event: {0}", info.ActionId
            );
        }

        private static void CollectTrackingParameters(
            TrackingActionInfo info,
            List<Firebase.Analytics.Parameter> parameters
        )
        {
            if (info.Parameters == null) return;

            foreach (KeyValuePair<string, object> kvp in info.Parameters)
            {
                CollectSingleTrackingVariable(parameters, kvp);
            }
        }

        private static void CollectSingleTrackingVariable(
            List<Firebase.Analytics.Parameter> parameters,
            KeyValuePair<string, object> kvp
        )
        {
            switch (kvp.Value)
            {
                case string strValue:
                    parameters.Add(new Firebase.Analytics.Parameter(kvp.Key, strValue));
                    break;
                case int intValue:
                    parameters.Add(new Firebase.Analytics.Parameter(kvp.Key, intValue));
                    break;
                case float floatValue:
                    parameters.Add(new Firebase.Analytics.Parameter(kvp.Key, floatValue));
                    break;
                case double doubleValue:
                    parameters.Add(new Firebase.Analytics.Parameter(kvp.Key, doubleValue));
                    break;
                case long longValue:
                    parameters.Add(new Firebase.Analytics.Parameter(kvp.Key, longValue));
                    break;
                case decimal decimalValue:
                    parameters.Add(new Firebase.Analytics.Parameter(kvp.Key, (double)decimalValue));
                    break;
                case bool boolValue:
                    parameters.Add(new Firebase.Analytics.Parameter(kvp.Key, boolValue ? 1 : 0));
                    break;
                default:
                    parameters.Add(new Firebase.Analytics.Parameter(kvp.Key, kvp.Value.ToString()));
                    break;
            }
        }

        public void TrackAdRevenue(AdTrackingInfo info)
        {
            var request = _request;
            if (!IsReady(request)) return;

            QuickLog.Debug<FirebaseTrackingProvider>(
                "Start pushing ad revenue event: {0} ({1} {2})",
                info.NetworkName, info.Revenue, info.RevenueUnit
            );

            Dictionary<string, object> parameters = new Dictionary<string, object>
            {
                {"ad_platform",     info.NetworkName},
                {"ad_source",       info.NetworkName},
                {"ad_unit_name",    info.RevenueUnit},
                {"ad_format",       info.AdFormat},
                {"ad_creative",     info.CreativeIdentifier},
                {"country",         info.Country},
                {"value",           info.Revenue},
                {"currency",        CurrencyCode.USD.ToUpper()},
            };

            foreach (FirebaseRevenueTrackingEvent conf in RevenueTrackingConfig)
            {
                if (!CheckAvailableTrackingFlag(info.AdType, conf.trackingOptions))
                {
                    continue;
                }

                SendAction(request, new TrackingActionInfo
                {
                    ActionId = conf.eventName,
                    Parameters = parameters
                });
            }

            QuickLog.Debug<FirebaseTrackingProvider>(
                "Finished pushing ad revenue event: {0}", info.NetworkName
            );
        }

        public void TrackPurchaseRevenue(PurchaseTrackingInfo info)
        {
            var request = _request;
            if (!IsReady(request)) return;

            QuickLog.Debug<FirebaseTrackingProvider>(
                "Start pushing purchase revenue event: {0} ({1} {2})",
                info.ProductId, info.Price, info.Currency
            );

            if (Integration.CurrencyConverter != null)
            {
                TryConvertRevenueToUsd(ref info);
            }

            info.Price *= IapMultiplier;

            Dictionary<string, object> parameters = new Dictionary<string, object>
            {
                {"product_id",      info.ProductId},
                {"value",           info.Price},
                {"currency",        info.Currency},
            };

            foreach (FirebaseRevenueTrackingEvent conf in RevenueTrackingConfig)
            {
                if (!conf.trackingOptions.HasFlag(FirebaseRevenueTrackingOptions.IapRevenue))
                {
                    continue;
                }

                SendAction(request, new TrackingActionInfo
                {
                    ActionId = conf.eventName,
                    Parameters = parameters
                });
            }

            QuickLog.Debug<FirebaseTrackingProvider>(
                "Finished pushing purchase revenue event: {0}", info.ProductId
            );
        }

        private void TryConvertRevenueToUsd(ref PurchaseTrackingInfo info)
        {
            if (Integration.CurrencyConverter == null) return;
            if (info.Currency == CurrencyCode.USD) return;

            decimal? usdAmount = Integration.CurrencyConverter
                .Convert(
                    info.Currency, CurrencyCode.USD, (decimal)info.Price
                );

            if (usdAmount.HasValue)
            {
                info.Price = (double)usdAmount.Value;
                info.Currency = CurrencyCode.USD.ToUpper();
            }
        }

        private bool CheckAvailableTrackingFlag(
            AdsType adType, FirebaseRevenueTrackingOptions options
        )
        {
            return adType switch
            {
                AdsType.Interstitial
                    => options.HasFlag(FirebaseRevenueTrackingOptions.InterstitialAdsRevenue),
                AdsType.Rewarded
                    => options.HasFlag(FirebaseRevenueTrackingOptions.RewardedAdsRevenue),
                AdsType.OpenApp
                    => options.HasFlag(FirebaseRevenueTrackingOptions.AppOpenAdsRevenue),
                AdsType.Banner
                    => options.HasFlag(FirebaseRevenueTrackingOptions.BannerAdsRevenue),

                _ => false,
            };
        }
    }
}

#endif
