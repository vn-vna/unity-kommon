using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Com.Scheherazade.Common.Logging;
using Com.Scheherazade.Common.Singleton;
using UnityEngine;

namespace Com.Scheherazade.Common.Integration
{
    [CreateAssetMenu(fileName = "IntegrationCentre", menuName = "Scheherazade/Integration/Integration Centre")]
    public class IntegrationCentre :
        SingletonScriptableObject<IntegrationCentre>
    {
        public IReadOnlyList<IIntegrationModule> Modules { get; private set; }
        public IReadOnlyDictionary<Type, IIntegrationModule> ModulesByType { get; private set; }
        /// <summary>Gets the session-owned SDK startup coordinator on Unity's main thread.</summary>
        public ThirdPartyReadiness ThirdPartyManager
        {
            get
            {
                if (!thirdPartyAccessEnabled || !Application.isPlaying || !ReferenceEquals(Instance, this))
                    throw new InvalidOperationException("Firebase startup requires the active IntegrationCentre in Play Mode.");

                var exitToken = Application.exitCancellationToken;
                exitToken.ThrowIfCancellationRequested();
                if (thirdPartySessionClosed)
                    throw new InvalidOperationException("The IntegrationCentre play session has closed.");
#if UNITY_EDITOR
                var session = playSession;
#endif
                if (thirdPartyManager == null)
                {
#if UNITY_EDITOR
                    var manager = new ThirdPartyManager(
                        () => !thirdPartySessionClosed && !exitToken.IsCancellationRequested
                            && ReferenceEquals(session, playSession));
#else
                    var manager = new ThirdPartyManager(
                        () => !thirdPartySessionClosed && !exitToken.IsCancellationRequested);
#endif
                    thirdPartyReadiness ??= new ThirdPartyReadiness();
                    thirdPartyExitRegistration = exitToken.Register(manager.Dispose);
                    thirdPartyManager = manager;
                    thirdPartyReadiness.Activate(manager);
                }
                return thirdPartyReadiness;
            }
        }
        private static ThirdPartyManager thirdPartyManager;
        private static ThirdPartyReadiness thirdPartyReadiness;
        private static CancellationTokenRegistration thirdPartyExitRegistration;
        private static bool thirdPartyQuitHookRegistered;
        private static volatile bool thirdPartySessionClosed;
        private bool thirdPartyAccessEnabled;

        /// <summary>The centre completed its module reset pass, not vendor service readiness.</summary>
        public bool IsInitialized
        {
            get
            {
#if UNITY_EDITOR
                if (!ReferenceEquals(initializationSession, playSession)) return false;
#endif
                return isInitialized;
            }
            private set => isInitialized = value;
        }
        private bool isInitialized;

#if UNITY_EDITOR
        private static volatile object playSession = new object();
        private object initializationSession;

        // Unlike Instance and ThirdPartyManager, this never loads an asset or creates a session owner.
        public static FirebaseCoreEditorStatus InspectFirebaseCore()
        {
            if (!Application.isPlaying) return FirebaseCoreEditorStatus.OutsidePlayMode;
            if (thirdPartySessionClosed) return FirebaseCoreEditorStatus.SessionClosed;
            var centre = CachedInstance;
            if (centre == null || !centre.thirdPartyAccessEnabled) return FirebaseCoreEditorStatus.NoActiveCentre;
            return thirdPartyManager?.InspectFirebaseCore() ?? FirebaseCoreEditorStatus.NotRequested;
        }

        // With domain reload disabled, the asset can survive Play Mode but its ticker cannot.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void BeginPlaySession()
        {
            playSession = new object();
            InvalidateThirdPartyAuthority();
            thirdPartyReadiness = null;
            thirdPartySessionClosed = false;
        }
#endif

        [SerializeField]
        [Tooltip("Start before the first scene. Disable when the application owns SDK startup.")]
        private bool automaticStartup = true;

        public bool AutomaticStartup => automaticStartup;
        private bool initializationStarted;

        [SerializeField]
        private ScriptableObject[] moduleScriptableObjects;

        [SerializeField]
        [Tooltip("Name of the ticker GameObject spawned at runtime.")]
        private string tickerGameObjectName = "[Scheherazade Integration Ticker]";

        [SerializeField]
        [Tooltip("Hide the ticker GameObject in the hierarchy.")]
        private bool hideTickerGameObject = true;

#if !CREATIVE_CORE_GAME && !CREATIVE_SIMULATOR_BUILD
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
#endif
        private static void Bootstrap()
        {
#if PLA_CREATIVE_BUILD
            return;
#endif
            var centre = Instance;
            if (centre == null)
            {
                QuickLog.Warning<IntegrationCentre>("No IntegrationCentre asset found in resources or project. Skipping bootstrap.");
                return;
            }

            if (centre.AutomaticStartup) centre.Initialize();
        }

        /// <summary>
        /// Starts this centre once per play session, on Unity's main thread. A failed
        /// attempt is not repeated within that session, since modules may already
        /// have performed external side effects.
        /// </summary>
        public void Initialize()
        {
#if UNITY_EDITOR
            if (!ReferenceEquals(initializationSession, playSession))
            {
                initializationSession = playSession;
                initializationStarted = false;
                IsInitialized = false;
                Modules = null;
                ModulesByType = null;
            }
#endif
            if (initializationStarted) return;
            initializationStarted = true;
            Modules = (moduleScriptableObjects ?? Array.Empty<ScriptableObject>())
                .OfType<IIntegrationModule>()
                .ToList();

            ModulesByType = Modules
                .ToDictionary(module => module.GetType(), module => module);


            // Call the static RegisterManager method via reflection for all implemented interfaces
            var registerMethod = typeof(Integration)
                .GetMethod(
                    "RegisterManager",
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic
                );

            if (registerMethod == null)
            {
                QuickLog.Critical<IntegrationCentre>(
                    "A problem occured while injecting dependencies to integration shortcut"
                );
                return;
            }

            foreach (var moduleObj in moduleScriptableObjects ?? Array.Empty<ScriptableObject>())
            {
                if (moduleObj == null) continue;

                foreach (var iface in moduleObj.GetType().GetInterfaces())
                {
                    try
                    {
                        var genericMethod = registerMethod.MakeGenericMethod(iface);
                        genericMethod.Invoke(null, new object[] { moduleObj });
                    }
                    catch { /* Skip interfaces that don't match the generic constraint */ }
                }
            }

            // Spawn Ticker to drive Update loops for SOs
            var tickerGo = new GameObject(tickerGameObjectName);
            DontDestroyOnLoad(tickerGo);
            tickerGo.hideFlags = hideTickerGameObject ? HideFlags.HideInHierarchy : HideFlags.None;
            var ticker = tickerGo.AddComponent<IntegrationCentreTicker>();
            ticker.Setup(this);

            foreach (IIntegrationModule module in Modules)
            {
                try
                {
                    module.Reset();
                }
                catch (Exception mrex)
                {
                    QuickLog.Critical<IntegrationCentre>(
                        "Trying reset module {0} thrown an exception: {1}",
                        module.GetType().Name,
                        mrex.ToString()
                    );
                }
            }
            IsInitialized = true;
        }

        protected override void OnEnable()
        {
            base.OnEnable();
            thirdPartyAccessEnabled = true;
            if (thirdPartyQuitHookRegistered) return;
            Application.quitting += CloseThirdPartySession;
            thirdPartyQuitHookRegistered = true;
        }

        protected override void OnDisable()
        {
            thirdPartyAccessEnabled = false;
            base.OnDisable();
            var current = CachedInstance;
            if (current == null || !current.thirdPartyAccessEnabled)
                InvalidateThirdPartyAuthority();
        }

        private static void CloseThirdPartySession()
        {
            thirdPartySessionClosed = true;
            InvalidateThirdPartyAuthority();
        }

        private static void InvalidateThirdPartyAuthority()
        {
            thirdPartyReadiness?.Invalidate();
            thirdPartyManager = null;
            thirdPartyExitRegistration.Dispose();
        }

        public T GetModule<T>() where T : class, IIntegrationModule
        {
            if (ModulesByType != null && ModulesByType.TryGetValue(typeof(T), out IIntegrationModule module))
            {
                return module as T;
            }

            QuickLog.Warning<IntegrationCentre>(
                "Integration module of type {0} not found.",
                typeof(T).Name
            );

            return null;
        }
    }

    internal class IntegrationCentreTicker : MonoBehaviour
    {
        private IntegrationCentre _centre;
        private ITickableModule[] _tickables;

        internal void Setup(IntegrationCentre centre)
        {
            _centre = centre;
            UpdateTickables();
        }

        private void UpdateTickables()
        {
            if (_centre != null && _centre.Modules != null)
            {
                _tickables = _centre.Modules.OfType<ITickableModule>().ToArray();
            }
        }

        private void Update()
        {
            if (_tickables == null) return;
            float dt = Time.deltaTime;
            for (int i = 0; i < _tickables.Length; i++)
            {
                _tickables[i].Tick(dt);
            }
        }
    }

    public interface ITickableModule
    {
        void Tick(float deltaTime);
    }
}
