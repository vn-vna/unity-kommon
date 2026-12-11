using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Com.Scheherazade.Common.ItemDatabase.Middlewares;
using Com.Scheherazade.Common.Logging;
using Com.Scheherazade.Common.Singleton;
using UnityEngine;
using UnityEngine.SceneManagement;
#if UNITY_EDITOR
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
#endif

namespace Com.Scheherazade.Common.ItemDatabase
{
    public interface IItemDatabaseStartupDefinition
    {
        // Return false with a null definition to leave the default startup unchanged.
        bool TryGetItemDatabaseStartupDefinition(out ItemDefinition definition);
    }

#if UNITY_EDITOR
    public interface IItemDatabaseStartupBinding
    {
        bool TryGetItemDatabaseStartupBinding(out ItemDefinition definition, out string saveKey);
    }
#endif

    /// <summary>
    /// Singleton director for the Item Database framework.
    /// Owns the in-memory engine, the commit queue, the middleware pipeline
    /// and the DataSync-backed syncer. Only created when a configuration
    /// asset exists; otherwise the module stays disabled.
    /// </summary>
    [AddComponentMenu("Scheherazade/Item Database Director")]
    [DontDestroyOnLoad]
    public class ItemDatabaseDirector : SingletonBehavior<ItemDatabaseDirector>
    {
        #region Constants

        private const string SaveKey = "item_db";

#if UNITY_EDITOR
        public const string EditorStartupSaveKeyPreference =
            "scheherazade.item-db.editor-required-startup-save-key";
#endif

        private const int QuitFlushTimeoutMs = 5000;

        #endregion

        #region Events & Delegates

        public static event Action<ItemDatabaseLifecycleState> LifecycleStateChanged;

        #endregion

        #region Interfaces & Properties

        private static readonly object StaticStateLock = new object();

        private static TaskCompletionSource<bool> _readySource = CreateReadySource();

        private static TaskCompletionSource<ItemDatabaseInitializationResult>
            _initializationSource = CreateInitializationSource();

        private static ItemDatabaseLifecycleState _state
            = ItemDatabaseLifecycleState.Uninitialized;

        private static Exception _initializationException;

        public static Task<bool> ReadyTask => _readySource.Task;

        public static Task<ItemDatabaseInitializationResult> InitializationTask
            => _initializationSource.Task;

        public static ItemDatabaseLifecycleState State => _state;

        public static Exception InitializationException => _initializationException;

#if UNITY_EDITOR
        public static string RequiredEditorStartupSaveKey =>
            SessionState.GetString(EditorStartupSaveKeyPreference, "");
#endif

        public ItemDatabaseEngine Engine => _engine;

        public ItemDatabaseSyncer Syncer => _syncer;

        public InventoryMiddlewarePipeline MiddlewarePipeline => _pipeline;

        public bool IsReady => _state == ItemDatabaseLifecycleState.Ready
            && _engine != null;

        #endregion

        #region Private Fields

        private ItemDatabaseConfiguration _config;
        private ItemDatabaseEngine _engine;
        private ItemDatabaseCommitQueue _commitQueue;
        private ItemDatabaseSyncer _syncer;
        private InventoryMiddlewarePipeline _pipeline;
        private Dictionary<string, ItemDefinition> _definitionLookup;
        private ItemDatabaseExpiryScheduler _expiryScheduler;
        private CancellationTokenSource _lifetimeSource;
        private Task _initializationTask;
        private Task _shutdownTask;
        private bool _isStopping;
        private bool _quitRequested;
        private bool _allowQuit;
        private int _generation;
        private readonly SemaphoreSlim _reloadGate = new SemaphoreSlim(1, 1);

        private ItemDefinition _defaultStartupDefinition;
        private Exception _defaultStartupError;
        private bool _defaultStartupSchemaValidated;

#if UNITY_EDITOR
        private ItemDefinition _startupDefinition;
        private Exception _startupBindingError;
        private bool _startupSchemaValidated;
        private string _startupSaveKey;
#endif

        private string EffectiveSaveKey =>
#if UNITY_EDITOR
            _startupSaveKey ?? SaveKey;
#else
            SaveKey;
#endif

        #endregion

        #region Unity Callbacks

        protected override void Awake()
        {
#if UNITY_EDITOR
            RecordStartupRequirementFailure();
#endif
            base.Awake();

            if (Instance != this) return;

            _lifetimeSource = new CancellationTokenSource();
            Application.wantsToQuit += HandleWantsToQuit;
            SetState(ItemDatabaseLifecycleState.Initializing);
            _initializationTask = InitializeAsync(_lifetimeSource.Token);
        }

        protected override void OnDestroy()
        {
            Application.wantsToQuit -= HandleWantsToQuit;
            if (Instance == this)
            {
                _isStopping = true;
                _generation++;
                _lifetimeSource?.Cancel();
                SetState(ItemDatabaseLifecycleState.Stopping);
                _shutdownTask ??= ShutdownAsync();
            }

            base.OnDestroy();
        }

        private void OnApplicationPause(bool pause)
        {
            if (pause)
            {
                _ = FlushAsync();
                return;
            }

            _ = ExpireOnResumeAsync();
        }

        private void OnApplicationQuit()
        {
            _ = FlushAsync();
        }

        #endregion

        #region Bootstrap

#if !CREATIVE_CORE_GAME && !CREATIVE_SIMULATOR_BUILD
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
#endif
        private static void Bootstrap()
        {
#if PLA_CREATIVE_BUILD
            CompleteInitialization(ItemDatabaseLifecycleState.Disabled);
            return;
#endif
            if (Instance != null) return;

            ItemDefinition defaultStartupDefinition = null;
            Exception defaultStartupError = null;
            try
            {
                defaultStartupDefinition = ResolveDefaultStartupDefinition(SceneManager.GetActiveScene());
            }
            catch (Exception exception)
            {
                defaultStartupError = exception;
            }

#if UNITY_EDITOR
            ItemDefinition startupDefinition = null;
            string startupSaveKey = null;
            Exception startupBindingError = null;
            if (defaultStartupError == null)
            {
                try
                {
                    string requiredSaveKey = RequiredEditorStartupSaveKey;
                    if (defaultStartupDefinition == null)
                        ResolveStartupBinding(out startupDefinition, out startupSaveKey);
                    startupBindingError = GetStartupRequirementError(requiredSaveKey, startupSaveKey);
                }
                catch (Exception exception)
                {
                    startupBindingError = exception;
                }
            }
#endif

            // A provider must not be able to cause a second startup by creating a director.
            if (Instance != null) return;

            if (defaultStartupDefinition != null || defaultStartupError != null
#if UNITY_EDITOR
                || startupSaveKey != null || startupBindingError != null
#endif
                )
            {
                var startupObject = new GameObject("[Scheherazade ItemDatabase Director]");
                startupObject.SetActive(false);
                startupObject.hideFlags = HideFlags.HideInHierarchy;
                startupObject.AddComponent<KeepAliveComponent>();
                var director = startupObject.AddComponent<ItemDatabaseDirector>();
                director._defaultStartupDefinition = defaultStartupDefinition;
                director._defaultStartupError = defaultStartupError;
#if UNITY_EDITOR
                director._startupDefinition = startupDefinition;
                director._startupSaveKey = startupSaveKey;
                director._startupBindingError = startupBindingError;
#endif
                startupObject.SetActive(true);
                return;
            }

            if (ItemDatabaseConfiguration.LoadCanonical() == null)
            {
                QuickLog.Info<ItemDatabaseDirector>(
                    "ItemDatabase disabled — no configuration found.");
                CompleteInitialization(ItemDatabaseLifecycleState.Disabled);
                return;
            }

            var go = new GameObject("[Scheherazade ItemDatabase Director]");
            go.hideFlags = HideFlags.HideInHierarchy;
            go.AddComponent<KeepAliveComponent>();
            go.AddComponent<ItemDatabaseDirector>();
        }

        private static ItemDefinition ResolveDefaultStartupDefinition(Scene scene)
        {
            if (!scene.IsValid() || !scene.isLoaded) return null;

            MonoBehaviour providerComponent = null;
#if UNITY_EDITOR
            bool hasEditorBinding = false;
#endif
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                if (!root.activeInHierarchy) continue;
                foreach (MonoBehaviour component in root.GetComponents<MonoBehaviour>())
                {
                    if (component == null || !component.isActiveAndEnabled) continue;
#if UNITY_EDITOR
                    hasEditorBinding |= component is IItemDatabaseStartupBinding;
#endif
                    if (!(component is IItemDatabaseStartupDefinition)) continue;
                    if (providerComponent != null)
                        throw new ItemDatabaseException("Multiple active Item Database startup definition providers.");
                    providerComponent = component;
                }
            }

            if (providerComponent == null) return null;
#if UNITY_EDITOR
            if (hasEditorBinding)
                throw new ItemDatabaseException("Item Database startup definition and Editor startup binding cannot both be active.");
#endif

            ItemDefinition definition;
            bool provided;
            try
            {
                provided = ((IItemDatabaseStartupDefinition)providerComponent)
                    .TryGetItemDatabaseStartupDefinition(out definition);
            }
            catch (Exception exception)
            {
                throw new ItemDatabaseException(
                    $"Item Database startup definition provider '{providerComponent.GetType().FullName}' threw.",
                    exception
                );
            }

            if (!provided && ReferenceEquals(definition, null)) return null;
            if (!provided || definition == null || string.IsNullOrWhiteSpace(definition.ItemId))
                throw new ItemDatabaseException("Item Database startup definition provider must supply a definition with a nonempty item ID.");
            return definition;
        }

#if UNITY_EDITOR
        private static void ResolveStartupBinding(out ItemDefinition definition, out string saveKey)
        {
            definition = null;
            saveKey = null;
            Scene scene = SceneManager.GetActiveScene();
            if (!scene.IsValid() || !scene.isLoaded) return;

            foreach (GameObject root in scene.GetRootGameObjects())
            {
                if (!root.activeInHierarchy) continue;
                foreach (MonoBehaviour component in root.GetComponents<MonoBehaviour>())
                {
                    if (component == null || !component.isActiveAndEnabled
                        || !(component is IItemDatabaseStartupBinding provider)) continue;

                    ItemDefinition candidate;
                    string candidateKey;
                    try
                    {
                        if (!provider.TryGetItemDatabaseStartupBinding(out candidate, out candidateKey)) continue;
                    }
                    catch (Exception exception)
                    {
                        throw new ItemDatabaseException(
                            $"Item Database startup binding provider '{component.GetType().FullName}' threw.",
                            exception
                        );
                    }

                    if (saveKey != null)
                        throw new ItemDatabaseException("Multiple Item Database startup binding providers returned true.");
                    if (candidate == null || string.IsNullOrWhiteSpace(candidate.ItemId))
                        throw new ItemDatabaseException("Item Database startup binding requires a definition with a nonempty item ID.");

                    ValidateStartupSaveKey(candidateKey);
                    definition = candidate;
                    saveKey = candidateKey;
                }
            }
        }

        private static void ValidateStartupSaveKey(string saveKey)
        {
            if (string.IsNullOrWhiteSpace(saveKey)
                || saveKey != saveKey.Trim()
                || saveKey.EndsWith(".", StringComparison.Ordinal)
                || saveKey.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || Regex.IsMatch(saveKey, "[\\x00-\\x1f<>:\"/\\\\|?*]")
                || Regex.IsMatch(saveKey, @"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³]) *(?:\.|$)",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            {
                throw new ItemDatabaseException("Item Database startup binding requires a valid save key.");
            }

            if (string.Equals(saveKey, SaveKey, StringComparison.OrdinalIgnoreCase)
                || saveKey.StartsWith(SaveKey + ".commit.", StringComparison.OrdinalIgnoreCase))
            {
                throw new ItemDatabaseException("Item Database startup binding cannot use the default save key or its snapshot namespace.");
            }
        }

        private static ItemDatabaseException GetStartupRequirementError(string requiredSaveKey, string startupSaveKey)
        {
            if (!string.IsNullOrEmpty(requiredSaveKey)
                && !string.Equals(requiredSaveKey, startupSaveKey, StringComparison.Ordinal))
            {
                return new ItemDatabaseException(
                    $"Item Database requires Editor startup save key '{requiredSaveKey}', "
                    + "but no matching startup binding was prepared before Awake."
                );
            }

            return null;
        }

        private void RecordStartupRequirementFailure()
        {
            // Preserve the failure if the latch is cleared before reload or inspection.
            _startupBindingError ??= GetStartupRequirementError(RequiredEditorStartupSaveKey, _startupSaveKey);
        }
#endif

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            lock (StaticStateLock)
            {
                _readySource = CreateReadySource();
                _initializationSource = CreateInitializationSource();
                _state = ItemDatabaseLifecycleState.Uninitialized;
                _initializationException = null;
                LifecycleStateChanged = null;
            }
        }

        #endregion

        #region Public Methods

        public bool HasDefaultStartupDefinition(ItemDefinition definition)
        {
            return _defaultStartupSchemaValidated
                && MatchesDefaultStartupDefinition(definition);
        }

        public bool HasPreparedDefaultStartupDefinition(ItemDefinition definition)
        {
#if UNITY_EDITOR
            if (!CanUsePreparedEditorStartup()) return false;
#endif
            return MatchesDefaultStartupDefinition(definition);
        }

        private bool MatchesDefaultStartupDefinition(ItemDefinition definition)
        {
            return _defaultStartupError == null
                && definition != null
                && ReferenceEquals(_defaultStartupDefinition, definition);
        }

#if UNITY_EDITOR
        public bool HasStartupBinding(ItemDefinition definition, string saveKey)
        {
            return _startupSchemaValidated && MatchesStartupBinding(definition, saveKey);
        }

        public bool HasPreparedStartupBinding(ItemDefinition definition, string saveKey)
        {
            return MatchesStartupBinding(definition, saveKey) && CanUsePreparedEditorStartup();
        }

        private bool MatchesStartupBinding(ItemDefinition definition, string saveKey)
        {
            return _startupBindingError == null
                && definition != null
                && ReferenceEquals(_startupDefinition, definition)
                && string.Equals(_startupSaveKey, saveKey, StringComparison.Ordinal);
        }

        private bool CanUsePreparedEditorStartup()
        {
            string requiredSaveKey = RequiredEditorStartupSaveKey;
            return _startupBindingError == null
                && (string.IsNullOrEmpty(requiredSaveKey)
                    || string.Equals(requiredSaveKey, _startupSaveKey, StringComparison.Ordinal));
        }
#endif

        public ItemDefinition GetDefinition(string itemId)
        {
            if (_definitionLookup == null || string.IsNullOrEmpty(itemId)) return null;
            _definitionLookup.TryGetValue(itemId, out var def);
            return def;
        }

        public async Task AddItemAsync(InventoryItem item, CancellationToken ct = default)
        {
            ItemOperationResult result = await AddItemAsync(
                AddItemRequest.FromInventoryItem(item),
                ct
            );
            result.ThrowIfRejected();
        }

        public async Task<ItemOperationResult> AddItemAsync(
            AddItemRequest request,
            CancellationToken ct = default)
        {
            if (!await WaitUntilReadyAsync(ct)) return CreateUnavailableResult();
            return await _commitQueue.EnqueueAsync(new AddOperation(
                request,
                _pipeline,
                ct
            ));
        }

        public async Task<ItemOperationResult> AddItemAsync(
            AddItemRequest request,
            ItemDatabaseWriteContext context,
            CancellationToken ct = default)
        {
            if (!await WaitUntilReadyAsync(ct)) return CreateUnavailableResult();
            return await _commitQueue.EnqueueAsync(new AddOperation(request, _pipeline, ct, context));
        }

        public ItemDatabaseWriteContext CreateWriteContext(string operationId = null)
        {
            if (!IsReady) throw new ItemDatabaseException("Inventory is not ready for writes.");
            return _syncer.CreateContext(operationId);
        }

        public ItemOperationResult GetOperationResult(string operationId)
        {
            return _syncer?.FindReceipt(operationId)?.Restore(_syncer.StoreId);
        }

        public Task<IReadOnlyList<ItemDatabaseRecoverySnapshot>> InspectRecoverySnapshotsAsync(CancellationToken ct = default)
        {
            if (_defaultStartupError != null
                || (!ReferenceEquals(_defaultStartupDefinition, null) && !_defaultStartupSchemaValidated))
            {
                return Task.FromException<IReadOnlyList<ItemDatabaseRecoverySnapshot>>(
                    _defaultStartupError ?? InitializationException
                        ?? new ItemDatabaseException("Item Database startup definition has not passed validation.")
                );
            }
#if UNITY_EDITOR
            RecordStartupRequirementFailure();
            if (_startupBindingError != null || (_startupSaveKey != null && !_startupSchemaValidated))
            {
                return Task.FromException<IReadOnlyList<ItemDatabaseRecoverySnapshot>>(
                    _startupBindingError ?? InitializationException
                        ?? new ItemDatabaseException("Item Database startup schema has not passed validation.")
                );
            }
#endif
            var reader = new ItemDatabaseSyncer(new DataSyncItemDatabaseTransport(), EffectiveSaveKey);
            return reader.InspectSnapshotsAsync(ct);
        }

        public async Task<ItemOperationResult> ConsumeByItemIdAsync(
            string itemId,
            int quantity,
            ItemDatabaseWriteContext? context = null,
            CancellationToken ct = default)
        {
            if (!await WaitUntilReadyAsync(ct)) return CreateUnavailableResult();
            return await _commitQueue.EnqueueAsync(new ConsumeOperation(itemId, quantity, ct, context));
        }

        public async Task<ItemOperationResult> ExecuteExchangeAsync(
            InventoryExchangeRequest request,
            ItemDatabaseWriteContext context,
            CancellationToken ct = default)
        {
            if (!await WaitUntilReadyAsync(ct)) return CreateUnavailableResult();
            return await _commitQueue.EnqueueAsync(new ExchangeOperation(request, _pipeline, ct, context));
        }

        internal async Task<ItemOperationResult> TrySetTagAndAddNewItemAsync(
            string key, string expectedItemId, CapturedTagData expected, CapturedTagData replacement,
            AddItemRequest newItem, ItemDatabaseWriteContext context, CancellationToken ct)
        {
            if (!await WaitUntilReadyAsync(ct)) return CreateUnavailableResult();
            return await _commitQueue.EnqueueAsync(new SetTagAndAddNewItemOperation(
                key, expectedItemId, expected, replacement, newItem, _pipeline, ct, context));
        }

        public ItemOperationResult PreviewExchange(InventoryExchangeRequest request)
        {
            if (!IsReady) return CreateUnavailableResult();
            return _engine.CreateWorkingCopy().ApplyExchange(request);
        }

        public async Task ReloadAsync(CancellationToken ct = default)
        {
            await _reloadGate.WaitAsync(ct);
            try
            {
                ct.ThrowIfCancellationRequested();
                if (_isStopping) throw new ItemDatabaseException("Inventory is stopping.");
                _generation++;
                SetState(ItemDatabaseLifecycleState.Initializing);
                _expiryScheduler?.Stop();
                if (_commitQueue != null) await _commitQueue.StopAsync();
                if (_syncer != null) await _syncer.StopAsync();
                _lifetimeSource.Token.ThrowIfCancellationRequested();
                _readySource.TrySetResult(false);
                _readySource = CreateReadySource();
                _initializationSource = CreateInitializationSource();
                _initializationTask = InitializeAsync(_lifetimeSource.Token);
                await _initializationTask;
            }
            finally { _reloadGate.Release(); }
        }

        public async Task RemoveItemAsync(string key, CancellationToken ct = default)
        {
            ItemOperationResult result = await TryRemoveItemAsync(key, ct);
            result.ThrowIfRejected();
        }

        public async Task<ItemOperationResult> TryRemoveItemAsync(
            string key,
            CancellationToken ct = default,
            ItemDatabaseWriteContext? context = null)
        {
            if (!await WaitUntilReadyAsync(ct)) return CreateUnavailableResult();
            return await _commitQueue.EnqueueAsync(new RemoveOperation(
                key,
                _pipeline,
                ct,
                context
            ));
        }

        public async Task SetTagAsync(string key, Type tagDefType, ITagData data, CancellationToken ct = default)
        {
            ItemOperationResult result = await TrySetTagAsync(
                key,
                tagDefType,
                data,
                ct
            );
            result.ThrowIfRejected();
        }

        public async Task<ItemOperationResult> TrySetTagAsync(
            string key,
            Type tagDefinitionType,
            ITagData data,
            CancellationToken ct = default,
            ItemDatabaseWriteContext? context = null)
        {
            CapturedTagData capturedData = ItemTagDataSerializer.Capture(data);
            if (capturedData.TagDefinitionType != tagDefinitionType)
            {
                return ItemOperationResult.Rejected(
                    ItemDatabaseErrorCode.InvalidTagData,
                    $"Payload '{data.GetType().Name}' does not map to "
                    + $"'{tagDefinitionType?.Name ?? "null"}'."
                );
            }

            if (!await WaitUntilReadyAsync(ct)) return CreateUnavailableResult();
            return await _commitQueue.EnqueueAsync(new SetTagOperation(
                key,
                tagDefinitionType,
                capturedData,
                _pipeline,
                ct,
                context
            ));
        }

        public async Task RemoveTagAsync(string key, Type tagDefType, CancellationToken ct = default)
        {
            ItemOperationResult result = await TryRemoveTagAsync(key, tagDefType, ct);
            result.ThrowIfRejected();
        }

        public async Task<ItemOperationResult> TryRemoveTagAsync(
            string key,
            Type tagDefinitionType,
            CancellationToken ct = default,
            ItemDatabaseWriteContext? context = null)
        {
            if (!await WaitUntilReadyAsync(ct)) return CreateUnavailableResult();
            return await _commitQueue.EnqueueAsync(new RemoveTagOperation(
                key,
                tagDefinitionType,
                ct,
                context
            ));
        }

        public async Task<ItemOperationResult> RemoveQuantityAsync(
            string key,
            int quantity,
            CancellationToken ct = default,
            ItemDatabaseWriteContext? context = null)
        {
            if (!await WaitUntilReadyAsync(ct)) return CreateUnavailableResult();
            return await _commitQueue.EnqueueAsync(new RemoveQuantityOperation(
                key,
                quantity,
                ct,
                context
            ));
        }

        public async Task<ItemOperationResult> ExpireNowAsync(
            CancellationToken ct = default)
        {
            if (!await WaitUntilReadyAsync(ct)) return CreateUnavailableResult();
            return await ExpireNowInternalAsync(ct);
        }

        public async Task ForceSyncAsync(CancellationToken ct = default)
        {
            if (!await WaitUntilReadyAsync(ct)) return;

            ItemOperationResult barrier = await _commitQueue.DrainAsync(ct);
            barrier.ThrowIfRejected();
            await _syncer.ForceSyncAsync(ct);
        }

        #endregion

        #region Private Methods

        private async Task InitializeAsync(CancellationToken cancellationToken)
        {
            ItemDatabaseSyncer pendingSyncer = null;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                _defaultStartupSchemaValidated = false;
                if (_defaultStartupError != null) throw _defaultStartupError;
#if UNITY_EDITOR
                _startupSchemaValidated = false;
                RecordStartupRequirementFailure();
                if (_startupBindingError != null) throw _startupBindingError;
#endif
                _config = ItemDatabaseConfiguration.LoadCanonical();
                if (_config == null)
                {
                    if (!ReferenceEquals(_defaultStartupDefinition, null))
                    {
                        _defaultStartupError = new ItemDatabaseException(
                            "Item Database startup definition requires a canonical configuration.");
                        throw _defaultStartupError;
                    }
#if UNITY_EDITOR
                    if (_startupSaveKey != null)
                        throw new ItemDatabaseException("Item Database startup binding requires a canonical configuration.");
#endif
                    QuickLog.Info<ItemDatabaseDirector>(
                        "ItemDatabase disabled — no configuration found."
                    );
                    CompleteInitialization(ItemDatabaseLifecycleState.Disabled);
                    return;
                }

                Dictionary<string, ItemDefinition> definitions = _config.BuildDefinitionLookup();
                MergeDefaultStartupDefinition(definitions);
#if UNITY_EDITOR
                if (_startupSaveKey != null)
                {
                    if (_startupDefinition == null || string.IsNullOrWhiteSpace(_startupDefinition.ItemId))
                        throw new ItemDatabaseException("Item Database startup binding requires a definition with a nonempty item ID.");
                    if (!definitions.TryAdd(_startupDefinition.ItemId, _startupDefinition))
                        throw new ItemDatabaseException($"Item Database startup definition ID '{_startupDefinition.ItemId}' already exists.");
                }
#endif
                InventoryMiddlewarePipeline pipeline = InventoryMiddlewarePipeline.FromConfig(_config);
                var engine = new ItemDatabaseEngine(definitions);
                _defaultStartupSchemaValidated = _defaultStartupDefinition != null;
#if UNITY_EDITOR
                _startupSchemaValidated = _startupSaveKey != null;
#endif
                pendingSyncer = new ItemDatabaseSyncer(
                    new DataSyncItemDatabaseTransport(),
                    EffectiveSaveKey
                );

                ItemDatabaseState state = await pendingSyncer.LoadAsync(
                    cancellationToken
                );
                cancellationToken.ThrowIfCancellationRequested();
                engine.Hydrate(state);
                cancellationToken.ThrowIfCancellationRequested();

                if (engine.IsDirty)
                {
                    engine.SetPreparedRevision(checked(state.revision + 1));
                    await pendingSyncer.PersistAsync(engine.CaptureSnapshot().State, null);
                }
                cancellationToken.ThrowIfCancellationRequested();
                if (_isStopping) return;
                _definitionLookup = definitions;
                _pipeline = pipeline;
                _engine = engine;
                _syncer = pendingSyncer;
                pendingSyncer = null;
                _commitQueue = new ItemDatabaseCommitQueue(_engine, _syncer);
                int generation = _generation;
                _commitQueue.PersistenceFailed += exception =>
                {
                    if (_isStopping || generation != _generation) return;
                    _expiryScheduler?.Stop();
                    SetState(ItemDatabaseLifecycleState.RecoveryRequired, exception);
                };
                _commitQueue.Start();
                _expiryScheduler = new ItemDatabaseExpiryScheduler(
                    _engine,
                    ExpireNowInternalAsync
                );
                _expiryScheduler.Start();
                cancellationToken.ThrowIfCancellationRequested();
                if (_isStopping) return;

                CompleteInitialization(ItemDatabaseLifecycleState.Ready);
                QuickLog.Info<ItemDatabaseDirector>(
                    "ItemDatabase ready — {0} definitions, {1} items loaded.",
                    _definitionLookup.Count,
                    _engine.Count
                );
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                await StopServicesAfterFailedInitializationAsync();
            }
            catch (Exception exception)
            {
                await StopServicesAfterFailedInitializationAsync();
                if (_isStopping) return;

                QuickLog.Error<ItemDatabaseDirector>(
                    "ItemDatabase initialization failed: {0}",
                    exception
                );
                CompleteInitialization(
                    ItemDatabaseLifecycleState.RecoveryRequired,
                    exception
                );
            }
            finally
            {
                if (pendingSyncer != null) await pendingSyncer.StopAsync();
            }
        }

        private void MergeDefaultStartupDefinition(Dictionary<string, ItemDefinition> definitions)
        {
            if (ReferenceEquals(_defaultStartupDefinition, null)) return;

            if (_defaultStartupDefinition == null || string.IsNullOrWhiteSpace(_defaultStartupDefinition.ItemId))
                _defaultStartupError = new ItemDatabaseException(
                    "Item Database startup definition requires a definition with a nonempty item ID.");
            else if (!definitions.TryAdd(_defaultStartupDefinition.ItemId, _defaultStartupDefinition))
                _defaultStartupError = new ItemDatabaseException(
                    $"Item Database startup definition ID '{_defaultStartupDefinition.ItemId}' already exists.");

            if (_defaultStartupError != null) throw _defaultStartupError;
        }

        private async Task StopServicesAfterFailedInitializationAsync()
        {
            _expiryScheduler?.Stop();
            if (_commitQueue != null) await _commitQueue.StopAsync();
            if (_syncer != null) await _syncer.StopAsync();
        }

        private static TaskCompletionSource<bool> CreateReadySource()
        {
            return new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
        }

        private static TaskCompletionSource<ItemDatabaseInitializationResult>
            CreateInitializationSource()
        {
            return new TaskCompletionSource<ItemDatabaseInitializationResult>(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
        }

        private static void CompleteInitialization(
            ItemDatabaseLifecycleState state,
            Exception exception = null)
        {
            SetState(state, exception);
            _initializationSource.TrySetResult(
                new ItemDatabaseInitializationResult(state, exception)
            );

            switch (state)
            {
                case ItemDatabaseLifecycleState.Ready:
                    _readySource.TrySetResult(true);
                    break;
                case ItemDatabaseLifecycleState.Disabled:
                case ItemDatabaseLifecycleState.Stopped:
                    _readySource.TrySetResult(false);
                    break;
                case ItemDatabaseLifecycleState.Failed:
                case ItemDatabaseLifecycleState.RecoveryRequired:
                    _readySource.TrySetException(
                        exception ?? new ItemDatabaseException(
                            "Item Database initialization failed."
                        )
                    );
                    break;
            }
        }

        private static void SetState(
            ItemDatabaseLifecycleState state,
            Exception exception = null)
        {
            lock (StaticStateLock)
            {
                _state = state;
                _initializationException = exception;
            }

            Action<ItemDatabaseLifecycleState> handlers = LifecycleStateChanged;
            if (handlers == null) return;

            foreach (Action<ItemDatabaseLifecycleState> handler
                     in handlers.GetInvocationList())
            {
                try
                {
                    handler(state);
                }
                catch (Exception callbackException)
                {
                    QuickLog.Error<ItemDatabaseDirector>(
                        "Lifecycle state callback failed for state {0}: {1}",
                        state,
                        callbackException
                    );
                }
            }
        }

        private async Task<bool> WaitUntilReadyAsync(
            CancellationToken cancellationToken)
        {
            int generation = _generation;
            bool ready = await ItemDatabaseTaskUtility.WaitAsync(
                ReadyTask,
                cancellationToken
            );
            return ready
                && generation == _generation
                && State == ItemDatabaseLifecycleState.Ready
                && Instance != null
                && Instance.IsReady;
        }

        private ItemOperationResult CreateUnavailableResult()
        {
            if (State == ItemDatabaseLifecycleState.RecoveryRequired)
            {
                return ItemOperationResult.Rejected(ItemDatabaseErrorCode.RecoveryRequired, "Reload inventory to resolve the storage outcome.");
            }
            return _config == null
                ? ItemOperationResult.Disabled()
                : ItemOperationResult.Unavailable(
                    $"Item Database is {_state} and cannot accept commands."
                );
        }

        private Task<ItemOperationResult> ExpireNowInternalAsync(
            CancellationToken cancellationToken)
        {
            return _commitQueue.EnqueueAsync(new ExpireItemsOperation(
                DateTime.UtcNow,
                cancellationToken
            ));
        }

        private async Task FlushAsync()
        {
            try
            {
                if (!IsReady) return;
                await ForceSyncAsync();
            }
            catch (Exception exception)
            {
                QuickLog.Error<ItemDatabaseDirector>(
                    "Lifecycle flush failed: {0}",
                    exception
                );
            }
        }

        private async Task ExpireOnResumeAsync()
        {
            try { if (IsReady) await ExpireNowAsync(); }
            catch (Exception exception)
            {
                QuickLog.Error<ItemDatabaseDirector>("Inventory resume expiry failed: {0}", exception);
            }
        }

        private bool HandleWantsToQuit()
        {
#if UNITY_EDITOR
            return true;
#else
            if (_allowQuit) return true;
            if (_quitRequested) return false;
            if (!IsReady) return true;

            _quitRequested = true;
            _isStopping = true;
            SetState(ItemDatabaseLifecycleState.Stopping);
            _ = FlushAndQuitAsync();
            return false;
#endif
        }

        private async Task FlushAndQuitAsync()
        {
            using var timeoutSource = new CancellationTokenSource(
                QuitFlushTimeoutMs
            );
            try
            {
                await SealAndSyncAsync(timeoutSource.Token);
            }
            catch (Exception exception)
            {
                QuickLog.Error<ItemDatabaseDirector>(
                    "Final quit flush failed: {0}",
                    exception
                );
            }
            finally
            {
                _allowQuit = true;
                Application.Quit();
            }
        }

        private async Task ShutdownAsync()
        {
            try
            {
                if (_initializationTask != null)
                {
                    await _initializationTask;
                }

                _expiryScheduler?.Stop();
                await SealAndSyncAsync(CancellationToken.None);
            }
            catch (Exception exception)
            {
                QuickLog.Error<ItemDatabaseDirector>(
                    "Item Database shutdown failed: {0}",
                    exception
                );
            }
            finally
            {
                await StopServicesAsync();
                _lifetimeSource?.Dispose();
                if (Instance == null || Instance == this)
                {
                    CompleteInitialization(ItemDatabaseLifecycleState.Stopped);
                }
            }
        }

        private async Task SealAndSyncAsync(
            CancellationToken cancellationToken)
        {
            _expiryScheduler?.Stop();
            if (_commitQueue != null)
            {
                ItemOperationResult barrier = await ItemDatabaseTaskUtility
                    .WaitAsync(
                        _commitQueue.SealAndDrainAsync(),
                        cancellationToken
                    );
                barrier.ThrowIfRejected();
            }

            if (_syncer != null)
            {
                await ItemDatabaseTaskUtility.WaitAsync(
                    _syncer.ForceSyncAsync(cancellationToken),
                    cancellationToken
                );
            }
        }

        private async Task StopServicesAsync()
        {
            if (_commitQueue != null)
            {
                try { await _commitQueue.StopAsync(); }
                catch (Exception exception)
                {
                    QuickLog.Error<ItemDatabaseDirector>("Inventory writer stop failed: {0}", exception);
                }
            }
            if (_syncer != null)
            {
                try
                {
                    await _syncer.StopAsync();
                }
                catch (Exception exception)
                {
                    QuickLog.Error<ItemDatabaseDirector>(
                        "Item Database syncer stop failed: {0}",
                        exception
                    );
                }
            }
        }

        #endregion
    }
}
