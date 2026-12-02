using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using Com.Scheherazade.Common.AsyncResourceLoader;
using Com.Scheherazade.Common.Frameworks.PuzzleLevels.Providers;
using Com.Scheherazade.Common.Logging;
using Com.Scheherazade.Common.Threading;
using UnityEngine;

namespace Com.Scheherazade.Common.Frameworks.PuzzleLevels
{
    [AsyncResourceManagerHost("Project/Framework/Puzzle Levels")]
    public class PuzzleLevelManager :
        AsyncResourceManagerBase<PuzzleLevelManager, TextAsset>
    {
        #region Serialized Fields

#if UNITY_EDITOR
        [Tooltip("Maximum number of preloaded levels kept in the LRU cache.")]
#endif
        [SerializeField]
        [Min(1)]
        private int _maxCachedLevels = 4;

#if UNITY_EDITOR
        [Tooltip(
            "When false, the manager refuses all level loads "
            + "(remote level loading is disabled).")]
#endif
        [SerializeField]
        private bool _allowLoadLevels = true;

        [SerializeField, Tooltip("Allow explicit level overrides. Turn off when a game requires all levels to come from its provider chain.")]
        private bool _allowOverrides = true;

        [SerializeField, Tooltip("Serve only existing manager-memory levels and overrides. Never invokes providers or reads disk caches.")]
        private bool _memoryOnly;

        [SerializeField, Min(1), Tooltip("Maximum outstanding background preloads, including the one active load. Foreground requests bypass this queue.")]
        private int _maxQueuedPreloads = 8;

        [SerializeField, HideInInspector]
        private PuzzleLevelPreloadConfiguration _preloadConfiguration;

#if UNITY_EDITOR
        [Tooltip("Enable detailed debug logging for preload and cache operations.")]
#endif
        [SerializeField]
        private bool _verboseLogging;

#if UNITY_EDITOR
        [Tooltip("Override configuration applied at startup.")]
#endif
        [SerializeField]
        private PuzzleLevelOverrideConfig _overrideConfig;

#if UNITY_EDITOR
        [Tooltip(
            "Custom tags for interpolating provider format strings. "
            + "Use {key} placeholders in provider path/url/key formats.")]
#endif
        [SerializeField]
        private CustomTagEntry[] _customTags = new CustomTagEntry[0];

        #endregion

        #region Private Fields

        private PuzzleLevelOverrideRegistry _overrideRegistry;
        private PuzzleLevelOverrideRegistry _configuredOverrideRegistry;

        private readonly Dictionary<string, CachedLevel> _cache
            = new Dictionary<string, CachedLevel>();
        private readonly LinkedList<string> _lruOrder
            = new LinkedList<string>();
        private readonly Dictionary<string, LinkedListNode<string>> _lruNodes
            = new Dictionary<string, LinkedListNode<string>>();
        private readonly Dictionary<string, PendingLevelLoad> _pendingLoads
            = new Dictionary<string, PendingLevelLoad>();

        private Dictionary<string, string> _customTagLookup
            = new Dictionary<string, string>();
        private IReadOnlyDictionary<string, string> _customTagsView;
        private int _requestGeneration;
        private readonly Queue<PreloadRequest> _preloadQueue = new Queue<PreloadRequest>();
        private readonly Dictionary<string, PreloadRequest> _preloads = new Dictionary<string, PreloadRequest>();
        private object _preloadRunner;
        private bool _appliedAllowLoadLevels;
        private bool _appliedMemoryOnly;
        private bool _appliedAllowOverrides;
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private readonly PuzzleLevelPreloadHost _preloadHost = new PuzzleLevelPreloadHost();
        private PuzzleLevelPreloadConfiguration _appliedPreloadConfiguration;
        private int _preloadHookRevision;
#if UNITY_EDITOR
        private CustomTagEntry[] _serializedTagSnapshot;
#endif

        #endregion

        #region Properties

        internal PuzzleLevelOverrideConfig OverrideConfig
            => _overrideConfig;

        public IReadOnlyCollection<string> CachedLevelIds
            => CreateCachedLevelIdSnapshot();

        public IReadOnlyDictionary<string, string> CustomTags
            => _customTagsView ??= new ReadOnlyDictionary<string, string>(
                _customTagLookup);

        public bool AllowLoadLevels
        {
            get => _allowLoadLevels;
            set
            {
                if (_allowLoadLevels == value) return;
                _allowLoadLevels = value;
                ApplyLoadingPolicy();
            }
        }

        public bool MemoryOnly
        {
            get => _memoryOnly;
            set
            {
                if (_memoryOnly == value) return;
                _memoryOnly = value;
                ApplyLoadingPolicy();
            }
        }

        public bool AllowOverrides
        {
            get => _allowOverrides;
            set
            {
                if (_allowOverrides == value) return;
                _allowOverrides = value;
                ApplyOverridePolicy();
            }
        }

        public int PendingLevelCount => _pendingLoads.Count;
        public int OutstandingPreloadCount => _preloads.Count;
        public Exception LastPreloadException { get; private set; }
        public int MaxQueuedPreloads => Mathf.Clamp(_maxQueuedPreloads, 1, 128);
        public string LastRequestedLevelId { get; private set; }
        public string LastLoadedLevelId { get; private set; }
        public PuzzleLevelPreloadPlan LastAutomaticPreloadPlan { get; private set; } = PuzzleLevelPreloadPlan.Empty;
        public PuzzleLevelPreloadConfiguration PreloadConfiguration
        {
            get => _preloadConfiguration;
            set
            {
                if (_preloadConfiguration == value) return;
                _preloadConfiguration = value;
                ApplyPreloadConfiguration();
            }
        }
        protected override bool CanLoadResources => base.CanLoadResources && _allowLoadLevels && !_memoryOnly;

        #endregion

        #region Runtime Initialization

        private const string OverrideConfigResourcePath
            = "PuzzleLevelOverrideConfig";

#if !CREATIVE_CORE_GAME && !CREATIVE_SIMULATOR_BUILD
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
#endif
        private static void CreateRuntimeObjects()
        {
#if PLA_CREATIVE_BUILD
            return;
#endif
            PuzzleLevelManager manager = Instance;
            if (manager == null)
            {
                QuickLog.Warning<PuzzleLevelManager>(
                    "PuzzleLevelManager instance not found in Resources. "
                    + "Override registry and preloader will not be initialized.");
                return;
            }

            if (!manager.AllowOverrides) return;

            PuzzleLevelOverrideRegistry registry
                = FindAnyObjectByType<PuzzleLevelOverrideRegistry>();
            if (registry == null)
            {
                registry = CreateOverrideRegistryObject();
            }

            manager._overrideRegistry = registry;
            manager.LoadPreconfiguredOverrides(registry);
        }

        private void LoadPreconfiguredOverrides(
            PuzzleLevelOverrideRegistry registry)
        {
            if (registry == null || _configuredOverrideRegistry == registry)
            {
                return;
            }

            PuzzleLevelOverrideConfig config = _overrideConfig
                ?? Resources.Load<PuzzleLevelOverrideConfig>(OverrideConfigResourcePath);

            if (config == null)
            {
                LogVerbose(
                    this,
                    "No override config found. Proceeding without overrides.");
                _configuredOverrideRegistry = registry;
                return;
            }

            foreach (PuzzleLevelOverrideEntry entry in config.Entries)
            {
                if (
                    string.IsNullOrEmpty(entry.LevelId) ||
                    !entry.OverrideAsset
                ) continue;

                PuzzleLevelData data = new PuzzleLevelData(
                    entry.LevelId,
                    entry.OverrideAsset,
                    entry.DataType
                );

                registry.SetOverride(entry.LevelId, data);
            }

            _configuredOverrideRegistry = registry;
        }

        private static PuzzleLevelOverrideRegistry CreateOverrideRegistryObject()
        {
            GameObject gameObject = new GameObject(
                "[PuzzleLevelOverrideRegistry]");
            DontDestroyOnLoad(gameObject);
            gameObject.hideFlags = HideFlags.HideInHierarchy;
            return gameObject.AddComponent<PuzzleLevelOverrideRegistry>();
        }

        #endregion

        #region Unity Callbacks

        protected override void OnEnable()
        {
            base.OnEnable();
            SyncCustomTags();
            PropagateInterpolationTagsToProviders();
            _appliedAllowLoadLevels = _allowLoadLevels;
            _appliedMemoryOnly = _memoryOnly;
            _appliedPreloadConfiguration = _preloadConfiguration;
            _appliedAllowOverrides = _allowOverrides;
        }

#if UNITY_EDITOR
        private void OnValidate()
        {
            Dictionary<string, string> previousTags = null;
            if (!AreSerializedTagsEqual(_customTags, _serializedTagSnapshot))
            {
                previousTags = new Dictionary<string, string>(_customTagLookup);
                SyncCustomTags();
            }
            _maxCachedLevels = Mathf.Max(1, _maxCachedLevels);
            _maxQueuedPreloads = Mathf.Clamp(_maxQueuedPreloads, 1, 128);
            ValidateSerializedTags();
            if (Application.isPlaying)
            {
                ApplyLoadingPolicy();
                if (_appliedAllowOverrides != _allowOverrides) ApplyOverridePolicy();
                if (_appliedPreloadConfiguration != _preloadConfiguration) ApplyPreloadConfiguration();
                TrimCache();
            }
            if (Application.isPlaying
                && previousTags != null
                && !AreTagsEqual(previousTags, _customTagLookup))
            {
                PropagateInterpolationTagsToProviders();
                HandleRequestIdentityChanged();
            }
        }
#endif

        #endregion

        #region Public Methods

        public ResourceLoadingHandler<TextAsset> LoadResouceAsync(int v)
        {
            return LoadResouceAsync(new PuzzleLevelId()
            {
                ResourceId = v.ToString(),
                CustomTags = _customTagLookup
            });
        }

        public void SetCustomTag(string key, string value)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                return;
            }

            string normalizedValue = value ?? string.Empty;
            if (_customTagLookup.TryGetValue(key, out string currentValue)
                && string.Equals(
                    currentValue,
                    normalizedValue,
                    StringComparison.Ordinal))
            {
                return;
            }

            _customTagLookup[key] = normalizedValue;
            PropagateInterpolationTagsToProviders();
            HandleRequestIdentityChanged();
        }

        public void SetCustomTags(
            IReadOnlyDictionary<string, string> tags)
        {
            if (tags == null)
            {
                return;
            }

            bool changed = false;
            foreach (KeyValuePair<string, string> kvp in tags)
            {
                if (!string.IsNullOrWhiteSpace(kvp.Key))
                {
                    string value = kvp.Value ?? string.Empty;
                    if (!_customTagLookup.TryGetValue(
                            kvp.Key,
                            out string currentValue)
                        || !string.Equals(
                            currentValue,
                            value,
                            StringComparison.Ordinal))
                    {
                        _customTagLookup[kvp.Key] = value;
                        changed = true;
                    }
                }
            }

            if (!changed)
            {
                return;
            }

            PropagateInterpolationTagsToProviders();
            HandleRequestIdentityChanged();
        }

        public void RemoveCustomTag(string key)
        {
            if (string.IsNullOrEmpty(key))
            {
                return;
            }

            if (!_customTagLookup.Remove(key))
            {
                return;
            }

            PropagateInterpolationTagsToProviders();
            HandleRequestIdentityChanged();
        }

        public void ClearCustomTags()
        {
            if (_customTagLookup.Count == 0)
            {
                return;
            }

            _customTagLookup.Clear();
            PropagateInterpolationTagsToProviders();
            HandleRequestIdentityChanged();
        }

        public void InitializeManager(float timeout = 30f)
        {
            Initialize(timeout);
        }

        /// <summary>Applies changed provider references/order, canceling old requests and clearing manager memory.</summary>
        public void ApplyProviderConfiguration()
        {
            Reset();
            PropagateInterpolationTagsToProviders();
        }

        public IEnumerator InitializeManagerCoroutine(
            float timeout = 30f)
        {
            IEnumerator operation = InitializeCoroutine(timeout);
            while (operation.MoveNext())
            {
                yield return operation.Current;
            }

            if (Status != ResourceManagerStatus.Initialized)
            {
                throw InitializationException
                    ?? new InvalidOperationException(
                        "Puzzle level manager failed to initialize.");
            }
        }

        public ResourceLoadingHandler<IPuzzleLevelData> GetLevelAsync(
            string levelId)
        {
            return RequestLevelAsync(levelId, true);
        }

        /// <summary>Rebinds the host reference and discards background predictions, without canceling foreground subscribers.</summary>
        public void ApplyPreloadConfiguration()
        {
            _appliedPreloadConfiguration = _preloadConfiguration;
            unchecked { _preloadHookRevision++; }
            CancelPreloads();
            LastAutomaticPreloadPlan = PuzzleLevelPreloadPlan.Empty;
        }

        private ResourceLoadingHandler<IPuzzleLevelData> RequestLevelAsync(string levelId, bool foreground)
        {
            ResourceLoadingHandler<IPuzzleLevelData> handler
                = new ResourceLoadingHandler<IPuzzleLevelData>();
            LevelRequest request;
            try
            {
                request = CreateRequest(levelId);
            }
            catch (Exception exception)
            {
                FailHandler(handler, exception);
                return handler;
            }

            if (foreground)
            {
                LastRequestedLevelId = levelId;
                unchecked { _preloadHookRevision++; }
                EvaluatePreloadHooks(request, PuzzleLevelPreloadTrigger.LevelRequested);
            }

            if (TryCompleteLocally(request, handler))
            {
                if (foreground) HandleForegroundLevelLoaded(request, handler);
                return handler;
            }

            bool dispatched = DispatchLevelOperation(foreground
                ? PerformForegroundLevelCoroutine(request, handler)
                : PerformGetLevelCoroutine(request, handler));
            if (!dispatched)
            {
                FailHandler(
                    handler,
                    new InvalidOperationException(
                        "Puzzle level loading requires a Dispatcher instance."));
            }

            return handler;
        }

        public virtual PuzzleLevelOverrideRegistry GetOverrideRegistry()
        {
            if (_overrideRegistry != null) return _overrideRegistry;
            _overrideRegistry = FindAnyObjectByType<PuzzleLevelOverrideRegistry>();

            if (_overrideRegistry == null && Application.isPlaying)
            {
                _overrideRegistry = CreateOverrideRegistryObject();
            }

            LoadPreconfiguredOverrides(_overrideRegistry);
            return _overrideRegistry;
        }

        public void PreloadLevel(string levelId)
        {
            ResourceLoadingHandler<IPuzzleLevelData> handler = PreloadLevelAsync(levelId);
            if (handler.ResourceStatus == ResourceStatus.Failed)
            {
                QuickLog.Warning<PuzzleLevelManager>("Preload '{0}' was rejected: {1}", levelId, handler.Exception?.Message);
            }
        }

        /// <summary>Queues one background load. Duplicate outstanding preloads share this cancellable handle.</summary>
        public ResourceLoadingHandler<IPuzzleLevelData> PreloadLevelAsync(string levelId)
        {
            var handler = new ResourceLoadingHandler<IPuzzleLevelData>();
            LevelRequest request;
            try { request = CreateRequest(levelId); }
            catch (Exception exception)
            {
                FailHandler(handler, exception);
                LastPreloadException = exception;
                return handler;
            }

            if (TryCompleteLocally(request, handler))
            {
                LastPreloadException = handler.Exception;
                return handler;
            }

            PruneCompletedPreloads();
            if (_preloads.TryGetValue(request.CacheKey, out PreloadRequest existing)) return existing.Handler;
            if (_preloads.Count >= MaxQueuedPreloads)
            {
                LastPreloadException = new InvalidOperationException(
                    $"Preload queue is full ({MaxQueuedPreloads}); retry '{levelId}' after a queued load completes.");
                FailHandler(handler, LastPreloadException);
                return handler;
            }

            var preload = new PreloadRequest(request, handler);
            _preloads.Add(request.CacheKey, preload);
            _preloadQueue.Enqueue(preload);
            if (_preloadRunner == null)
            {
                object runner = _preloadRunner = new object();
                if (!DispatchLevelOperation(ProcessPreloadsCoroutine(runner)))
                {
                    LastPreloadException = new InvalidOperationException("Level preloading requires a Dispatcher instance.");
                    FailHandler(handler, LastPreloadException);
                    CancelPreloads();
                }
            }

            return handler;
        }

        public bool TryGetPreloadedLevel(
            string levelId, out IPuzzleLevelData data)
        {
            data = null;
            if (!_allowLoadLevels || !base.CanLoadResources) return false;
            LevelRequest request;
            try
            {
                request = CreateRequest(levelId);
            }
            catch (Exception)
            {
                return false;
            }

            if (_cache.TryGetValue(
                    request.CacheKey,
                    out CachedLevel cachedLevel))
            {
                data = cachedLevel.Data;
                TouchLru(request.CacheKey);
                return true;
            }

            return false;
        }

        public void ClearCache()
        {
            CancelResourceLoads();
            AdvanceGeneration();
            CancelPendingLoads(new OperationCanceledException(
                "Puzzle level cache was cleared."));
            ClearManagerCache();
            ClearProviderCaches();

            LogVerbose(
                this,
                "Preloader cache cleared."
            );
        }

        public void RefreshCatalogs(
            CatalogInvalidationMode mode
            = CatalogInvalidationMode.Aggressive)
        {
            if (!CanLoadResources)
            {
                QuickLog.Warning<PuzzleLevelManager>("Catalog refresh is unavailable while level loading is disabled or memory-only.");
                return;
            }
            bool dispatched = Dispatcher.TryDispatchCoroutine(
                RefreshCatalogsCoroutine(mode),
                out _);
            if (!dispatched)
            {
                QuickLog.Error<PuzzleLevelManager>(
                    "Catalog refresh requires a Dispatcher instance.");
            }
        }

        /// <summary>Tracked metadata refresh for consumers; preserves resources by default and reports failures without an unhandled coroutine.</summary>
        public DispatchHandle RefreshCatalogsTracked(CatalogInvalidationMode mode = CatalogInvalidationMode.PreserveResources)
            => Dispatcher.DispatchCoroutine(context => RunGuardedCoroutine(
                RefreshCatalogsCoroutine(mode), error => { context.TrySetException(error); }));

        public IEnumerator RefreshCatalogsCoroutine(
            CatalogInvalidationMode mode
            = CatalogInvalidationMode.Aggressive)
        {
            if (!CanLoadResources)
            {
                throw new InvalidOperationException("Catalog refresh is unavailable while level loading is disabled or memory-only.");
            }
            string[] cachedIds = CreateCachedLevelIdSnapshot();
            if (mode == CatalogInvalidationMode.Aggressive)
            {
                AdvanceGeneration();
                CancelPendingLoads(new OperationCanceledException(
                    "Puzzle level catalogs were refreshed."));
                ClearManagerCache();
            }

            Exception invalidationException = null;
            yield return RunGuardedCoroutine(
                InvalidateProviderCatalogsCoroutine(mode),
                exception => invalidationException = exception);

            if (mode == CatalogInvalidationMode.Aggressive)
            {
                AdvanceGeneration();
                CancelPendingLoads(
                    new OperationCanceledException(
                        "Puzzle level loads started during catalog refresh were canceled."
                    )
                );
                ClearManagerCache();
            }

            if (invalidationException != null)
            {
                throw invalidationException;
            }

            if (mode != CatalogInvalidationMode.Aggressive)
            {
                yield break;
            }

            foreach (string id in cachedIds)
            {
                ResourceLoadingHandler<IPuzzleLevelData> handler
                    = RequestLevelAsync(id, false);
                while (!handler.IsCompleted)
                {
                    yield return null;
                }

                if (handler.ResourceStatus != ResourceStatus.Loaded)
                {
                    QuickLog.Warning<PuzzleLevelManager>(
                        "Failed to restore cached level '{0}' after refresh: {1}",
                        id,
                        handler.Exception?.Message ?? "Unknown error");
                }
            }
        }

        #endregion

        #region Private Methods — Loading

        protected virtual bool DispatchLevelOperation(IEnumerator operation)
            => Dispatcher.TryDispatchCoroutine(operation, out _);

        private IEnumerator PerformForegroundLevelCoroutine(
            LevelRequest request, ResourceLoadingHandler<IPuzzleLevelData> handler)
        {
            yield return RunGuardedCoroutine(PerformGetLevelCoroutine(request, handler),
                exception => FailHandler(handler, exception));
            HandleForegroundLevelLoaded(request, handler);
        }

        private void HandleForegroundLevelLoaded(LevelRequest request, ResourceLoadingHandler<IPuzzleLevelData> handler)
        {
            if (request.Generation != _requestGeneration || handler.IsCancellationRequested
                || handler.ResourceStatus != ResourceStatus.Loaded || handler.Resouce == null) return;
            LastLoadedLevelId = request.LevelId;
            unchecked { _preloadHookRevision++; }
            EvaluatePreloadHooks(request, PuzzleLevelPreloadTrigger.LevelLoaded);
        }

        private void EvaluatePreloadHooks(LevelRequest request, PuzzleLevelPreloadTrigger trigger)
        {
            if (!CanLoadResources || _preloadConfiguration == null) return;
            PuzzleLevelPreloadConfiguration configuration = _preloadConfiguration;
            int revision = _preloadHookRevision;
            PuzzleLevelPreloadPlan plan;
            try
            {
                plan = _preloadHost.BuildPlan(configuration, new PuzzleLevelPreloadContext(
                    trigger, request.LevelId, LastRequestedLevelId, LastLoadedLevelId,
                    request.ResourceId.CustomTags));
            }
            catch (Exception exception)
            {
                plan = new PuzzleLevelPreloadPlan(Array.Empty<string>(), new[] { exception.Message });
            }

            if (request.Generation != _requestGeneration || revision != _preloadHookRevision
                || _preloadConfiguration == null || configuration != _preloadConfiguration) return;
            LastAutomaticPreloadPlan = plan;
            foreach (string id in plan.CandidateIds)
            {
                if (revision != _preloadHookRevision || request.Generation != _requestGeneration || !CanLoadResources) break;
                ResourceLoadingHandler<IPuzzleLevelData> preload = PreloadLevelAsync(id);
                if (preload.ResourceStatus == ResourceStatus.Failed)
                {
                    LogVerbose(this, "Automatic preload '{0}' was not admitted: {1}", id, preload.Exception?.Message);
                    break;
                }
            }
        }

        private void ResetPreloadHistory()
        {
            unchecked { _preloadHookRevision++; }
            LastRequestedLevelId = null;
            LastLoadedLevelId = null;
            LastAutomaticPreloadPlan = PuzzleLevelPreloadPlan.Empty;
        }

        private bool TryCompleteLocally(LevelRequest request, ResourceLoadingHandler<IPuzzleLevelData> handler)
        {
            try { return TryCompleteLocallyCore(request, handler); }
            catch (Exception exception)
            {
                FailHandler(handler, exception);
                return true;
            }
        }

        private bool TryCompleteLocallyCore(LevelRequest request, ResourceLoadingHandler<IPuzzleLevelData> handler)
        {
            if (handler.IsCancellationRequested || request.Generation != _requestGeneration)
            {
                handler.Cancel();
                return true;
            }

            if (!base.CanLoadResources || !_allowLoadLevels)
            {
                FailHandler(handler, new InvalidOperationException(
                    $"Level '{request.LevelId}' loading is disabled. Enable Allow Load Levels before requesting levels."));
                return true;
            }

            PuzzleLevelOverrideRegistry registry = _allowOverrides ? GetOverrideRegistry() : null;
            IPuzzleLevelData overrideLevel = registry ? registry.TryGet(request.LevelId) : null;
            if (overrideLevel != null)
            {
                CompleteHandler(handler, overrideLevel, "Override");
                return true;
            }

            if (_cache.TryGetValue(request.CacheKey, out CachedLevel cached))
            {
                TouchLru(request.CacheKey);
                CompleteHandler(handler, cached.Data, "Preloader");
                return true;
            }

            if (!_memoryOnly) return false;
            FailHandler(handler, new InvalidOperationException(
                $"Level '{request.LevelId}' is not in manager memory or overrides. Memory-only mode does not invoke providers or read disk caches."));
            return true;
        }

        private void ApplyLoadingPolicy()
        {
            if (_appliedAllowLoadLevels == _allowLoadLevels && _appliedMemoryOnly == _memoryOnly) return;
            _appliedAllowLoadLevels = _allowLoadLevels;
            _appliedMemoryOnly = _memoryOnly;
            AdvanceGeneration();
            CancelResourceLoads();
            CancelPendingLoads(new OperationCanceledException("Puzzle level loading policy changed."));
        }

        private void ApplyOverridePolicy()
        {
            _appliedAllowOverrides = _allowOverrides;
            AdvanceGeneration();
            CancelResourceLoads();
            CancelPendingLoads(new OperationCanceledException("Puzzle level override policy changed."));
            ClearManagerCache();
        }

        protected override Exception ValidateLoadedResource(
            IAsyncResourceId id, TextAsset resource, IAsyncResourceProvider provider)
        {
            byte[] bytes = resource.bytes;
            if (bytes == null || bytes.Length == 0)
            {
                return new InvalidDataException($"Level '{id.ResourceId}' contains no data.");
            }

            DataType type = ResolveDataType(id.ResourceId, id, provider);
            if (type == DataType.Text) StrictUtf8.GetCharCount(bytes);
            return null;
        }

        private IEnumerator ProcessPreloadsCoroutine(object runner)
        {
            try
            {
                while (ReferenceEquals(_preloadRunner, runner) && _preloadQueue.Count > 0)
                {
                    PreloadRequest preload = _preloadQueue.Dequeue();
                    if (!preload.Handler.IsCompleted)
                    {
                        yield return RunGuardedCoroutine(
                            PerformGetLevelCoroutine(preload.Request, preload.Handler),
                            exception => FailHandler(preload.Handler, exception));
                    }

                    if (_preloads.TryGetValue(preload.Request.CacheKey, out PreloadRequest registered)
                        && ReferenceEquals(preload, registered))
                    {
                        _preloads.Remove(preload.Request.CacheKey);
                    }

                    if (preload.Handler.ResourceStatus == ResourceStatus.Failed)
                    {
                        LastPreloadException = preload.Handler.Exception;
                        QuickLog.Warning<PuzzleLevelManager>("Preload '{0}' failed: {1}",
                            preload.Request.LevelId, LastPreloadException?.Message);
                    }
                    else if (preload.Handler.ResourceStatus == ResourceStatus.Loaded)
                    {
                        LastPreloadException = null;
                    }

                    // Even cached/failed requests consume at most one background queue slot per frame.
                    yield return null;
                }
            }
            finally
            {
                if (ReferenceEquals(_preloadRunner, runner)) CancelPreloads();
            }
        }

        private void PruneCompletedPreloads()
        {
            int count = _preloadQueue.Count;
            for (int i = 0; i < count; i++)
            {
                PreloadRequest preload = _preloadQueue.Dequeue();
                if (!preload.Handler.IsCompleted) _preloadQueue.Enqueue(preload);
                else if (_preloads.TryGetValue(preload.Request.CacheKey, out var registered)
                    && ReferenceEquals(registered, preload)) _preloads.Remove(preload.Request.CacheKey);
            }
        }

        private void CancelPreloads()
        {
            _preloadRunner = null;
            foreach (PreloadRequest preload in _preloads.Values) preload.Handler.Cancel();
            _preloads.Clear();
            _preloadQueue.Clear();
        }

        private IEnumerator PerformGetLevelCoroutine(
            LevelRequest request,
            ResourceLoadingHandler<IPuzzleLevelData> handler
        )
        {
            if (handler.IsCompleted) yield break;
            handler.LoadingStatus = LoadingStatus.Initiating;
            handler.ResourceStatus = ResourceStatus.Unknown;

            if (TryCompleteLocally(request, handler)) yield break;

            if (_pendingLoads.TryGetValue(
                    request.CacheKey,
                    out PendingLevelLoad pending))
            {
                RemoveCanceledSubscribers(pending);
                if (pending.Source.IsCancellationRequested || pending.Subscribers.Count == 0)
                {
                    pending.AssetHandler?.Cancel();
                    pending.Source.Cancel();
                    _pendingLoads.Remove(request.CacheKey);
                    pending = null;
                }
            }

            if (pending != null)
            {
                pending.Subscribers.Add(handler);
                LogVerbose(
                    this,
                    "In-flight load found for '{0}', waiting...",
                    request.LevelId);

                yield return WaitForPendingLoad(pending, handler);
                yield break;
            }

            pending = new PendingLevelLoad(request.Generation);
            pending.Subscribers.Add(handler);
            _pendingLoads[request.CacheKey] = pending;

            try
            {
                yield return RunGuardedCoroutine(
                    LoadViaProviderChain(request, pending),
                    exception => FailHandler(pending.Source, exception));
            }
            finally
            {
                if (pending.AssetHandler != null && !pending.AssetHandler.IsCompleted)
                    pending.AssetHandler.Cancel();
                if (!pending.Source.IsCompleted) pending.Source.Cancel();
                if (_pendingLoads.TryGetValue(
                        request.CacheKey,
                        out PendingLevelLoad registered)
                    && ReferenceEquals(registered, pending))
                {
                    _pendingLoads.Remove(request.CacheKey);
                }

                RemoveCanceledSubscribers(pending);
                if (pending.Subscribers.Count > 0
                    && !pending.Source.IsCancellationRequested
                    && pending.Source.ResourceStatus == ResourceStatus.Loaded
                    && pending.Source.Resouce != null
                    && request.Generation == _requestGeneration)
                {
                    AddToCache(
                        request.CacheKey,
                        request.LevelId,
                        pending.Source.Resouce);
                }

                CompleteSubscribers(pending);
            }
        }

        private IEnumerator LoadViaProviderChain(
            LevelRequest request,
            PendingLevelLoad pending
        )
        {
            ResourceLoadingHandler<IPuzzleLevelData> handler = pending.Source;
            var assetHandler = pending.AssetHandler = new ResourceLoadingHandler<TextAsset>();
            yield return PerformLoadResourceCoroutine(request.ResourceId, assetHandler, () =>
            {
                RemoveCanceledSubscribers(pending);
                return pending.Source.IsCancellationRequested || pending.Subscribers.Count == 0
                    || request.Generation != _requestGeneration;
            });

            if (assetHandler.ResourceStatus == ResourceStatus.Canceled)
            {
                handler.Cancel();
                yield break;
            }

            if (assetHandler.ResourceStatus != ResourceStatus.Loaded
                || assetHandler.Resouce == null)
            {
                FailHandler(
                    handler,
                    assetHandler.Exception
                    ?? new InvalidOperationException(
                        $"Failed to load level '{request.LevelId}'."));
                yield break;
            }

            TextAsset sourceAsset = assetHandler.Resouce;
            PuzzleLevelData levelData;
            try
            {
                DataType dataType = ResolveDataType(
                    request.LevelId,
                    request.ResourceId,
                    assetHandler.Provider);
                levelData = new PuzzleLevelData(
                    request.LevelId,
                    sourceAsset,
                    dataType);
            }
            finally
            {
                if (assetHandler.Provider
                    is IAsyncResourceReleaseProvider<TextAsset> releaseProvider)
                {
                    releaseProvider.ReleaseResource(sourceAsset);
                }
            }

            CompleteHandler(
                handler,
                levelData,
                assetHandler.ProviderSource,
                assetHandler.Provider);
        }

        private static DataType ResolveDataType(
            string levelId,
            IAsyncResourceId resourceId,
            IAsyncResourceProvider provider)
        {
            DataType dataType = provider is IAsyncResourceDataTypeResolver resolver
                ? resolver.GetDataType(resourceId)
                : DataType.Unknown;
            if (dataType == DataType.Unknown
                && provider is ICatalogAwareAsyncResourceProvider catalogProvider)
            {
                dataType = catalogProvider.GetDataType(levelId);
            }

            if (dataType != DataType.Unknown)
            {
                return EnsureSupportedDataType(
                    provider,
                    dataType,
                    levelId);
            }

            return EnsureSupportedDataType(
                provider,
                DataType.Text,
                levelId);
        }

        private static DataType EnsureSupportedDataType(
            IAsyncResourceProvider provider,
            DataType dataType,
            string levelId)
        {
            if (provider is IAsyncResourceDataTypePolicy policy
                && !policy.SupportsDataType(dataType))
            {
                throw new InvalidDataException(
                    $"Provider '{provider.GetType().Name}' cannot load level "
                    + $"'{levelId}' as {dataType}. TextAsset providers only "
                    + "support UTF-8 text payloads.");
            }

            return dataType;
        }

        #endregion

        #region Private Methods — Handler Helpers

        private static void CompleteHandler(
            ResourceLoadingHandler<IPuzzleLevelData> handler,
            IPuzzleLevelData data,
            string providerSource,
            IAsyncResourceProvider provider = null
        )
        {
            if (handler.IsCancellationRequested)
            {
                handler.Cancel();
                return;
            }

            handler.Resouce = data;
            handler.LoadingStatus = LoadingStatus.Completed;
            handler.ResourceStatus = ResourceStatus.Loaded;
            handler.ProviderSource = providerSource;
            handler.Provider = provider;
            handler.Progress = 1f;
        }

        private static void FailHandler(
            ResourceLoadingHandler<IPuzzleLevelData> handler,
            Exception exception
        )
        {
            if (handler.IsCancellationRequested || exception is OperationCanceledException)
            {
                handler.Cancel();
                return;
            }

            handler.LoadingStatus = LoadingStatus.Completed;
            handler.ResourceStatus = ResourceStatus.Failed;
            handler.Exception = exception;
        }

        private static void CopyHandlerResult(
            ResourceLoadingHandler<IPuzzleLevelData> source,
            ResourceLoadingHandler<IPuzzleLevelData> destination)
        {
            if (destination.IsCancellationRequested)
            {
                destination.Cancel();
                return;
            }

            if (source.ResourceStatus == ResourceStatus.Loaded
                && source.Resouce != null)
            {
                CompleteHandler(
                    destination,
                    source.Resouce,
                    source.ProviderSource,
                    source.Provider);
                return;
            }

            if (source.ResourceStatus == ResourceStatus.Canceled)
            {
                destination.Cancel();
                return;
            }

            FailHandler(
                destination,
                source.Exception
                ?? new InvalidOperationException(
                    "Puzzle level load completed without a result."));
        }

        private IEnumerator WaitForPendingLoad(
            PendingLevelLoad pending,
            ResourceLoadingHandler<IPuzzleLevelData> subscriber)
        {
            while (!pending.Source.IsCompleted)
            {
                if (subscriber.IsCancellationRequested)
                {
                    subscriber.Cancel();
                    pending.Subscribers.Remove(subscriber);
                    if (pending.Subscribers.Count == 0)
                    {
                        pending.Source.Cancel();
                        pending.AssetHandler?.Cancel();
                    }

                    yield break;
                }

                yield return null;
            }

            pending.Subscribers.Remove(subscriber);
            CopyHandlerResult(pending.Source, subscriber);
        }

        private static void CompleteSubscribers(PendingLevelLoad pending)
        {
            for (int i = 0; i < pending.Subscribers.Count; i++)
            {
                CopyHandlerResult(
                    pending.Source,
                    pending.Subscribers[i]);
            }

            pending.Subscribers.Clear();
        }

        private static void RemoveCanceledSubscribers(PendingLevelLoad pending)
        {
            for (int i = pending.Subscribers.Count - 1; i >= 0; i--)
            {
                ResourceLoadingHandler<IPuzzleLevelData> subscriber
                    = pending.Subscribers[i];
                if (!subscriber.IsCancellationRequested)
                {
                    continue;
                }

                subscriber.Cancel();
                pending.Subscribers.RemoveAt(i);
            }
        }

        #endregion

        #region Private Methods — Preloader Cache

        private void AddToCache(
            string cacheKey,
            string levelId,
            IPuzzleLevelData data)
        {
            if (_lruNodes.TryGetValue(
                    cacheKey,
                    out LinkedListNode<string> existingNode))
            {
                _lruOrder.Remove(existingNode);
            }

            LinkedListNode<string> node = _lruOrder.AddLast(cacheKey);
            _lruNodes[cacheKey] = node;
            _cache[cacheKey] = new CachedLevel(levelId, data);

            LogVerbose(
                this,
                "Cached preloaded level '{0}'. Cache size: {1}",
                levelId, _cache.Count);

            TrimCache();
        }

        private void TrimCache()
        {
            while (
                _lruOrder.Count > Mathf.Max(1, _maxCachedLevels) &&
                _lruOrder.First != null
            )
            {
                string evicted = _lruOrder.First.Value;
                _lruOrder.RemoveFirst();
                _lruNodes.Remove(evicted);
                string evictedLevelId = _cache.TryGetValue(
                    evicted,
                    out CachedLevel cachedLevel)
                        ? cachedLevel.LevelId
                        : evicted;
                _cache.Remove(evicted);

                LogVerbose(
                    this,
                    "LRU evicted preloaded level '{0}'.",
                    evictedLevelId);
            }
        }

        private void TouchLru(string cacheKey)
        {
            if (!_lruNodes.TryGetValue(
                    cacheKey,
                    out LinkedListNode<string> node))
            {
                return;
            }

            _lruOrder.Remove(node);
            _lruOrder.AddLast(node);
        }

        private string[] CreateCachedLevelIdSnapshot()
        {
            if (_lruOrder.Count == 0)
            {
                return Array.Empty<string>();
            }

            List<string> levelIds = new List<string>(_lruOrder.Count);
            HashSet<string> uniqueIds = new HashSet<string>();
            foreach (string cacheKey in _lruOrder)
            {
                if (_cache.TryGetValue(cacheKey, out CachedLevel cachedLevel)
                    && uniqueIds.Add(cachedLevel.LevelId))
                {
                    levelIds.Add(cachedLevel.LevelId);
                }
            }

            return levelIds.ToArray();
        }

        private void ClearManagerCache()
        {
            _lruOrder.Clear();
            _lruNodes.Clear();
            _cache.Clear();
        }

        private void ClearProviderCaches()
        {
            foreach (IAsyncResourceProvider<TextAsset> provider in Providers)
            {
                if (provider is IAsyncResourceCache cache)
                {
                    cache.ClearCache();
                }
            }
        }

        private void CancelPendingLoads(Exception exception)
        {
            CancelPreloads();
            foreach (PendingLevelLoad pending in _pendingLoads.Values)
            {
                pending.AssetHandler?.Cancel();
                pending.Source.Cancel();
                for (int i = 0; i < pending.Subscribers.Count; i++)
                {
                    ResourceLoadingHandler<IPuzzleLevelData> subscriber
                        = pending.Subscribers[i];
                    if (subscriber.IsCancellationRequested)
                    {
                        subscriber.Cancel();
                        continue;
                    }

                    subscriber.LoadingStatus = LoadingStatus.Completed;
                    subscriber.ResourceStatus = ResourceStatus.Canceled;
                    subscriber.Exception = exception;
                }

                pending.Subscribers.Clear();
            }

            _pendingLoads.Clear();
        }

        protected override void HandleResetting()
        {
            ResetPreloadHistory();
            AdvanceGeneration();
            CancelPendingLoads(new OperationCanceledException(
                "Puzzle level manager was reset."));
            ClearManagerCache();
        }

        private LevelRequest CreateRequest(string levelId)
        {
            if (string.IsNullOrWhiteSpace(levelId))
            {
                throw new ArgumentException(
                    "Puzzle level ID cannot be null, empty, or whitespace.",
                    nameof(levelId));
            }

            Dictionary<string, string> tagSnapshot
                = new Dictionary<string, string>(_customTagLookup.Count);
            foreach (KeyValuePair<string, string> tag in _customTagLookup)
            {
                if (!string.IsNullOrWhiteSpace(tag.Key))
                {
                    tagSnapshot[tag.Key] = tag.Value ?? string.Empty;
                }
            }

            PuzzleLevelId resourceId = new PuzzleLevelId
            {
                ResourceId = levelId,
                CustomTags = tagSnapshot
            };

            return new LevelRequest(
                levelId,
                resourceId,
                BuildRequestKey(levelId, tagSnapshot),
                _requestGeneration);
        }

        private static string BuildRequestKey(
            string levelId,
            IReadOnlyDictionary<string, string> tags)
        {
            StringBuilder builder = new StringBuilder(levelId.Length + 32);
            // Lifecycle generations fence requests, but do not change compatible memory identity.
            builder.Append(levelId.Length).Append(':').Append(levelId);

            if (tags.Count == 0)
            {
                return builder.ToString();
            }

            List<string> keys = new List<string>(tags.Keys);
            keys.Sort(StringComparer.Ordinal);
            for (int i = 0; i < keys.Count; i++)
            {
                string key = keys[i];
                string value = tags[key] ?? string.Empty;
                builder.Append('|')
                    .Append(key.Length)
                    .Append(':')
                    .Append(key)
                    .Append('=')
                    .Append(value.Length)
                    .Append(':')
                    .Append(value);
            }

            return builder.ToString();
        }

        private void HandleRequestIdentityChanged()
        {
            ResetPreloadHistory();
            CancelResourceLoads();
            AdvanceGeneration();
            CancelPendingLoads(new OperationCanceledException(
                "Puzzle level request identity changed."));
            ClearManagerCache();
            ClearProviderCaches();
        }

        private void AdvanceGeneration()
        {
            unchecked
            {
                _requestGeneration++;
            }
        }

        #endregion

        #region Private Methods — Logging

        private void SyncCustomTags()
        {
#if UNITY_EDITOR
            _serializedTagSnapshot = _customTags == null ? null : (CustomTagEntry[])_customTags.Clone();
#endif
            if (_customTagLookup == null)
            {
                _customTagLookup = new Dictionary<string, string>();
                _customTagsView = null;
                return;
            }

            _customTagLookup.Clear();

            if (_customTags == null)
            {
                return;
            }

            foreach (CustomTagEntry entry in _customTags)
            {
                if (string.IsNullOrWhiteSpace(entry.key))
                {
                    continue;
                }

                _customTagLookup[entry.key] = entry.value ?? string.Empty;
            }
        }

#if UNITY_EDITOR
        private static bool AreSerializedTagsEqual(CustomTagEntry[] first, CustomTagEntry[] second)
        {
            if (ReferenceEquals(first, second)) return true;
            if ((first?.Length ?? 0) != (second?.Length ?? 0)) return false;
            for (int i = 0; i < (first?.Length ?? 0); i++)
            {
                if (!string.Equals(first[i].key, second[i].key, StringComparison.Ordinal)
                    || !string.Equals(first[i].value, second[i].value, StringComparison.Ordinal)) return false;
            }
            return true;
        }

        private void ValidateSerializedTags()
        {
            if (_customTags == null)
            {
                return;
            }

            HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < _customTags.Length; i++)
            {
                string key = _customTags[i].key;
                if (string.IsNullOrWhiteSpace(key))
                {
                    QuickLog.Warning<PuzzleLevelManager>(
                        "Custom tag entry {0} has an empty key.",
                        i);
                    continue;
                }

                if (!keys.Add(key))
                {
                    QuickLog.Error<PuzzleLevelManager>(
                        "Duplicate custom tag key '{0}' at entry {1}.",
                        key,
                        i);
                }
            }
        }

        private static bool AreTagsEqual(
            IReadOnlyDictionary<string, string> first,
            IReadOnlyDictionary<string, string> second)
        {
            if (first.Count != second.Count)
            {
                return false;
            }

            foreach (KeyValuePair<string, string> entry in first)
            {
                if (!second.TryGetValue(entry.Key, out string secondValue)
                    || !string.Equals(
                        entry.Value,
                        secondValue,
                        StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }
#endif

        private void PropagateInterpolationTagsToProviders()
        {
            if (_customTagLookup == null)
            {
                return;
            }

            foreach (IAsyncResourceProvider<TextAsset> provider in Providers)
            {
                if (provider is IAsyncResourceInterpolationTagReceiver receiver)
                {
                    try
                    {
                        AsyncResourceProviderGraph.Validate(provider);
                        receiver.SetInterpolationTags(_customTagLookup);
                    }
                    catch (InvalidOperationException exception)
                    {
                        QuickLog.Warning<PuzzleLevelManager>(
                            "Provider '{0}' rejected interpolation tags: {1}",
                            provider.GetType().Name,
                            exception.Message);
                    }
                }
            }
        }

        private static void LogVerbose(
            PuzzleLevelManager self,
            string message,
            params object[] args)
        {
            if (self == null) return;
            if (!self._verboseLogging) return;
            QuickLog.Debug<PuzzleLevelManager>(message, args);
        }

        #endregion

        #region Nested Types

        private sealed class PreloadRequest
        {
            public LevelRequest Request { get; }
            public ResourceLoadingHandler<IPuzzleLevelData> Handler { get; }

            public PreloadRequest(LevelRequest request, ResourceLoadingHandler<IPuzzleLevelData> handler)
            {
                Request = request;
                Handler = handler;
            }
        }

        private sealed class CachedLevel
        {
            public string LevelId { get; }
            public IPuzzleLevelData Data { get; }

            public CachedLevel(string levelId, IPuzzleLevelData data)
            {
                LevelId = levelId;
                Data = data;
            }
        }

        private sealed class PendingLevelLoad
        {
            public ResourceLoadingHandler<TextAsset> AssetHandler { get; set; }
            public ResourceLoadingHandler<IPuzzleLevelData> Source { get; }
                = new ResourceLoadingHandler<IPuzzleLevelData>();

            public List<ResourceLoadingHandler<IPuzzleLevelData>> Subscribers
                { get; } = new List<ResourceLoadingHandler<IPuzzleLevelData>>();

            public int Generation { get; }

            public PendingLevelLoad(int generation)
            {
                Generation = generation;
            }
        }

        private readonly struct LevelRequest
        {
            public string LevelId { get; }
            public PuzzleLevelId ResourceId { get; }
            public string CacheKey { get; }
            public int Generation { get; }

            public LevelRequest(
                string levelId,
                PuzzleLevelId resourceId,
                string cacheKey,
                int generation)
            {
                LevelId = levelId;
                ResourceId = resourceId;
                CacheKey = cacheKey;
                Generation = generation;
            }
        }

        [System.Serializable]
        internal struct CustomTagEntry
        {
#if UNITY_EDITOR
            [Tooltip("Tag key used in format strings as {key}.")]
#endif
            [SerializeField]
            public string key;

#if UNITY_EDITOR
            [Tooltip("Value that replaces {key} in provider paths/URLs.")]
#endif
            [SerializeField]
            public string value;
        }

        #endregion
    }
}
