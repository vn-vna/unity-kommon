using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text.RegularExpressions;
using Com.Scheherazade.Common.AsyncResourceLoader;
using Com.Scheherazade.Common.Logging;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Com.Scheherazade.Common.Frameworks.PuzzleLevels.Tests
{
    public sealed class PuzzleLevelLifecycleTests
    {
        private readonly List<Object> _owned = new List<Object>();
        private PuzzleLevelScheduledTestManager _manager;
        private PuzzleLevelLifecycleProvider _provider;

        [SetUp]
        public void SetUp()
        {
            _manager = Own(ScriptableObject.CreateInstance<PuzzleLevelScheduledTestManager>());
            _provider = Provider();
            Configure(_provider);
        }

        [TearDown]
        public void TearDown()
        {
            _manager.StopOperations();
            for (int i = _owned.Count - 1; i >= 0; i--)
                if (_owned[i] != null) Object.DestroyImmediate(_owned[i]);
            _owned.Clear();
        }

        [Test]
        public void DuplicateLoadsShareWorkAndOneSubscriberCanCancel()
        {
            var first = _manager.GetLevelAsync("one");
            var second = _manager.GetLevelAsync("one");
            _manager.Step();
            Assert.That(_provider.Requests.Count, Is.EqualTo(1));
            first.Cancel();
            _manager.Step();
            Assert.That(_provider.Requests[0].IsCancellationRequested, Is.False);
            Complete(_provider, 0, "content");
            _manager.Drain();
            Assert.That(first.ResourceStatus, Is.EqualTo(ResourceStatus.Canceled));
            Assert.That(second.Resouce.GetText(), Is.EqualTo("content"));
            Assert.That(_provider.ReleaseCount, Is.EqualTo(1));
            Assert.That(_manager.PendingLevelCount, Is.Zero);
        }

        [Test]
        public void LastSubscriberCancellationCancelsActualProviderAndNeverCaches()
        {
            var handle = _manager.GetLevelAsync("one");
            _manager.Step();
            handle.Cancel();
            _manager.Drain();
            Assert.That(_provider.Requests[0].IsCancellationRequested, Is.True);
            Assert.That(_manager.TryGetPreloadedLevel("one", out _), Is.False);
            Assert.That(_manager.PendingLevelCount, Is.Zero);
        }

        [Test]
        public void CancellationAtCompletionBoundaryReleasesInsteadOfCaching()
        {
            var handle = _manager.GetLevelAsync("one");
            _manager.Step();
            Complete(_provider, 0, "late");
            handle.Cancel();
            _manager.Drain();
            Assert.That(_provider.ReleaseCount, Is.EqualTo(1));
            Assert.That(handle.ResourceStatus, Is.EqualTo(ResourceStatus.Canceled));
            Assert.That(_manager.CachedLevelIds, Is.Empty);
        }

        [Test]
        public void NewSubscriberDoesNotJoinAnAbandonedOperation()
        {
            var first = _manager.GetLevelAsync("one");
            _manager.Step();
            first.Cancel();
            var replacement = _manager.GetLevelAsync("one");
            _manager.Step();
            Complete(_provider, 1, "replacement");
            _manager.Drain();
            Assert.That(replacement.Resouce.GetText(), Is.EqualTo("replacement"));
            Assert.That(_provider.Requests.Count, Is.EqualTo(2));
        }

        [TestCase("reset")]
        [TestCase("clear")]
        [TestCase("tags")]
        [TestCase("disable")]
        [TestCase("memory")]
        [TestCase("lifecycle")]
        public void OwnershipChangesCancelProviderAndFenceLatePublication(string change)
        {
            var handle = _manager.GetLevelAsync("one");
            _manager.Step();
            switch (change)
            {
                case "reset": _manager.Reset(); break;
                case "clear": _manager.ClearCache(); break;
                case "tags": _manager.SetCustomTag("locale", "vi"); break;
                case "disable": _manager.AllowLoadLevels = false; break;
                case "memory": _manager.MemoryOnly = true; break;
                default: _manager.DisableForTest(); break;
            }
            Assert.That(handle.ResourceStatus, Is.EqualTo(ResourceStatus.Canceled));
            Assert.That(_provider.Requests[0].IsCancellationRequested, Is.True);
            _manager.Drain();
            Assert.That(_manager.CachedLevelIds, Is.Empty);
        }

        [Test]
        public void RequestQueuedBeforeResetCannotStartInNewGeneration()
        {
            var handle = _manager.GetLevelAsync("one");
            _manager.Reset();
            _manager.Drain();
            Assert.That(handle.ResourceStatus, Is.EqualTo(ResourceStatus.Canceled));
            Assert.That(_provider.Requests, Is.Empty);
        }

        [Test]
        public void HardDisableBlocksMemoryAndRawProviderEntryPoints()
        {
            LoadAndCache("one", "cached");
            _manager.AllowLoadLevels = false;
            Assert.That(_manager.GetLevelAsync("one").ResourceStatus, Is.EqualTo(ResourceStatus.Failed));
            Assert.That(_manager.TryGetPreloadedLevel("one", out _), Is.False);
            var raw = _manager.LoadRaw("one");
            _manager.Drain();
            Assert.That(raw.ResourceStatus, Is.EqualTo(ResourceStatus.Canceled));
            Assert.That(_provider.Requests.Count, Is.EqualTo(1));
            _manager.AllowLoadLevels = true;
            Assert.That(_manager.GetLevelAsync("one").Resouce.GetText(), Is.EqualTo("cached"));
        }

        [Test]
        public void MemoryOnlyUsesCopiedCacheAndFailsMissWithoutProviderOrDispatcher()
        {
            LoadAndCache("one", "cached");
            _manager.MemoryOnly = true;
            _manager.RejectDispatch = true;
            Assert.That(_manager.GetLevelAsync("one").Resouce.GetText(), Is.EqualTo("cached"));
            var missing = _manager.GetLevelAsync("missing");
            Assert.That(missing.ResourceStatus, Is.EqualTo(ResourceStatus.Failed));
            Assert.That(missing.Exception.Message, Does.Contain("does not invoke providers"));
            Assert.That(_provider.Requests.Count, Is.EqualTo(1));
        }

        [Test]
        public void EmptyCandidateFallsBackAndBothProviderLeasesAreReleased()
        {
            PuzzleLevelLifecycleProvider fallback = Provider();
            Configure(_provider, fallback);
            var handle = _manager.GetLevelAsync("one");
            _manager.Step();
            Complete(_provider, 0, "");
            _manager.Step();
            Assert.That(fallback.Requests.Count, Is.EqualTo(1));
            Complete(fallback, 0, "valid");
            _manager.Drain();
            Assert.That(handle.Resouce.GetText(), Is.EqualTo("valid"));
            Assert.That(_provider.ReleaseCount, Is.EqualTo(1));
            Assert.That(fallback.ReleaseCount, Is.EqualTo(1));
        }

        [Test]
        public void InvalidUtf8CandidateFallsBackWithoutPublishingReplacementCharacters()
        {
            PuzzleLevelLifecycleProvider fallback = Provider();
            Configure(_provider, fallback);
            var handle = _manager.GetLevelAsync("one");
            _manager.Step();
            var bad = _provider.Requests[0];
            bad.Resouce = Own(new TextAsset(new ReadOnlySpan<byte>(new byte[] { 0xC3, 0x28 })));
            bad.ResourceStatus = ResourceStatus.Loaded;
            bad.LoadingStatus = LoadingStatus.Completed;
            _manager.Step();
            Complete(fallback, 0, "valid");
            _manager.Drain();
            Assert.That(handle.Resouce.GetText(), Is.EqualTo("valid"));
            Assert.That(_provider.ReleaseCount, Is.EqualTo(1));
        }

        [Test]
        public void ExhaustedCascadeReturnsContextualFailureInsteadOfLeavingHandlerPending()
        {
            _provider.ThrowOnLoad = true;
#if !NO_LOGGING
            QuickLog logger = QuickLog.Instance;
            LoggingConfiguration config = logger != null ? logger.Configuration : null;
            if (config == null || config.minimumLogLevel <= LogLevel.Error)
            {
                LogType type = config == null ? LogType.Log
                    : config.modificationBehavior == LogModificationBehavior.ErrorAsWarning ? LogType.Warning : LogType.Error;
                LogAssert.Expect(type, new Regex("All 1 provider\\(s\\) failed to load resource 'one'"));
            }
#endif
            var handle = _manager.GetLevelAsync("one");
            _manager.Drain();
            Assert.That(handle.IsCompleted, Is.True);
            Assert.That(handle.ResourceStatus, Is.EqualTo(ResourceStatus.Failed));
            Assert.That(handle.Exception, Is.TypeOf<AggregateException>());
            var error = ((AggregateException)handle.Exception).InnerExceptions[0];
            Assert.That(error.Message, Does.Contain(nameof(PuzzleLevelLifecycleProvider)).And.Contain("one"));
            Assert.That(error.InnerException.Message, Is.EqualTo("test failure"));
        }

        [Test]
        public void ThrowingCandidateFallsBackAndDuplicateProviderReferenceRunsOnlyOnce()
        {
            _provider.ThrowOnLoad = true;
            PuzzleLevelLifecycleProvider fallback = Provider();
            Configure(_provider, _provider, fallback);
            var handle = _manager.GetLevelAsync("one");
            _manager.Step();
            Assert.That(_provider.Requests.Count, Is.EqualTo(1));
            Complete(fallback, 0, "valid");
            _manager.Drain();
            Assert.That(handle.ResourceStatus, Is.EqualTo(ResourceStatus.Loaded));
        }

        [Test]
        public void ResetDuringInitializationCannotPublishInitializedIntoNewLifecycle()
        {
            _provider.CompleteInitialization = false;
            _manager.Schedule(_manager.InitializeCoroutine());
            _manager.Step();
            _manager.Reset();
            _provider.CompleteInitialization = true;
            _provider.Initialize();
            _manager.Drain();
            Assert.That(_manager.Status, Is.EqualTo(ResourceManagerStatus.Uninitialized));
        }

        [Test]
        public void InterruptedInitializationIsRetryableInsteadOfStuckInitializing()
        {
            _provider.CompleteInitialization = false;
            _manager.Schedule(_manager.InitializeCoroutine());
            _manager.Step();
            _manager.StopOperations();
            Assert.That(_manager.Status, Is.EqualTo(ResourceManagerStatus.Uninitialized));
            Assert.That(_manager.InitializationException, Is.TypeOf<OperationCanceledException>());
            _provider.CompleteInitialization = true;
            _manager.Schedule(_manager.InitializeCoroutine());
            _manager.Drain();
            Assert.That(_manager.Status, Is.EqualTo(ResourceManagerStatus.Initialized));
            Assert.That(_manager.InitializationException, Is.Null);
        }

        [Test]
        public void ApplyingProviderConfigurationCancelsOldWorkAndUsesNewReferences()
        {
            var old = _manager.GetLevelAsync("one");
            _manager.Step();
            PuzzleLevelLifecycleProvider replacement = Provider();
            SetField(_manager, "initialProviders", new ScriptableObject[] { replacement });
            _manager.ApplyProviderConfiguration();
            Assert.That(old.ResourceStatus, Is.EqualTo(ResourceStatus.Canceled));
            Assert.That(_provider.Requests[0].IsCancellationRequested, Is.True);
            var current = _manager.GetLevelAsync("one");
            _manager.Step();
            Complete(replacement, 0, "new configuration");
            _manager.Drain();
            Assert.That(current.Resouce.GetText(), Is.EqualTo("new configuration"));
        }

        [Test]
        public void LruBudgetEvictsLeastRecentlyUsedAndPreservesReturnedData()
        {
            SetField(_manager, "_maxCachedLevels", 2);
            LoadAndCache("one", "one");
            LoadAndCache("two", "two");
            var retained = _manager.GetLevelAsync("one").Resouce;
            LoadAndCache("three", "three");
            Assert.That(_manager.TryGetPreloadedLevel("one", out _), Is.True);
            Assert.That(_manager.TryGetPreloadedLevel("two", out _), Is.False);
            Assert.That(retained.GetText(), Is.EqualTo("one"));
        }

        [Test]
        public void CancelingBackgroundSubscriberDoesNotCancelForegroundSubscriber()
        {
            var background = _manager.PreloadLevelAsync("one");
            _manager.Step();
            var foreground = _manager.GetLevelAsync("one");
            _manager.Step();
            background.Cancel();
            _manager.Step();
            Assert.That(_provider.Requests[0].IsCancellationRequested, Is.False);
            Complete(_provider, 0, "foreground");
            _manager.Drain();
            Assert.That(foreground.ResourceStatus, Is.EqualTo(ResourceStatus.Loaded));
            Assert.That(background.ResourceStatus, Is.EqualTo(ResourceStatus.Canceled));
        }

        [Test]
        public void MemoryOnlyAllowsExplicitOverridesButHardDisableStillBlocksThem()
        {
            var gameObject = Own(new GameObject("PuzzleLevelLifecycleTestRegistry") { hideFlags = HideFlags.HideAndDontSave });
            _manager.Registry = gameObject.AddComponent<PuzzleLevelOverrideRegistry>();
            _manager.Registry.SetOverride("one", new PuzzleLevelData("one", new byte[] { 65 }, DataType.Text));
            _manager.MemoryOnly = true;
            Assert.That(_manager.GetLevelAsync("one").ProviderSource, Is.EqualTo("Override"));
            _manager.AllowLoadLevels = false;
            Assert.That(_manager.GetLevelAsync("one").ResourceStatus, Is.EqualTo(ResourceStatus.Failed));
            Assert.That(_provider.Requests, Is.Empty);
        }

        [Test]
        public void ExplicitOverrideOptOutUsesProviderAndCancelsIncompatibleRequests()
        {
            var gameObject = Own(new GameObject("OverridePolicyTest") { hideFlags = HideFlags.HideAndDontSave });
            _manager.Registry = gameObject.AddComponent<PuzzleLevelOverrideRegistry>();
            _manager.Registry.SetOverride("one", new PuzzleLevelData("one", new byte[] { 65 }, DataType.Text));
            Assert.That(_manager.GetLevelAsync("one").ProviderSource, Is.EqualTo("Override"));
            _manager.AllowOverrides = false;
            var handle = _manager.GetLevelAsync("one");
            _manager.Step();
            Assert.That(_provider.Requests.Count, Is.EqualTo(1));
            _manager.AllowOverrides = true;
            Assert.That(handle.ResourceStatus, Is.EqualTo(ResourceStatus.Canceled));
            Assert.That(_provider.Requests[0].IsCancellationRequested, Is.True);
            _manager.Drain();
        }

        [TestCase(float.PositiveInfinity)]
        [TestCase(float.NaN)]
        [TestCase(-1f)]
        public void InvalidProviderTimeoutIsNormalizedToFiniteDefault(float timeout)
        {
            _provider.Timeout = timeout;
            var method = typeof(AsyncResourceManagerBase<PuzzleLevelManager, TextAsset>)
                .GetMethod("GetEffectiveProviderTimeout", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That((float)method.Invoke(null, new object[] { _provider }), Is.EqualTo(30f));
        }

        [Test]
        public void BackgroundQueueIsBoundedSerialAndDuplicatesShareHandle()
        {
            SetField(_manager, "_maxQueuedPreloads", 2);
            var first = _manager.PreloadLevelAsync("one");
            Assert.That(_manager.PreloadLevelAsync("one"), Is.SameAs(first));
            var second = _manager.PreloadLevelAsync("two");
            var overflow = _manager.PreloadLevelAsync("three");
            Assert.That(overflow.ResourceStatus, Is.EqualTo(ResourceStatus.Failed));
            Assert.That(_manager.OutstandingPreloadCount, Is.EqualTo(2));
            _manager.Step();
            Assert.That(_provider.Requests.Count, Is.EqualTo(1));
            Complete(_provider, 0, "first");
            _manager.Step();
            _manager.Step();
            Assert.That(_provider.Requests.Count, Is.EqualTo(2));
            Complete(_provider, 1, "second");
            _manager.Drain();
            Assert.That(first.IsCompleted && second.IsCompleted, Is.True);
            Assert.That(_manager.OutstandingPreloadCount, Is.Zero);
        }

        [Test]
        public void ForegroundBypassesBackgroundQueueAndSharesAnActivePreload()
        {
            var preload = _manager.PreloadLevelAsync("one");
            _manager.PreloadLevelAsync("two");
            _manager.Step();
            var foreground = _manager.GetLevelAsync("one");
            var urgent = _manager.GetLevelAsync("urgent");
            _manager.Step();
            Assert.That(_provider.Requests.Count, Is.EqualTo(2));
            Complete(_provider, 0, "shared");
            Complete(_provider, 1, "urgent");
            _manager.Step();
            _manager.Step();
            Assert.That(foreground.Resouce, Is.SameAs(preload.Resouce));
            Assert.That(urgent.ResourceStatus, Is.EqualTo(ResourceStatus.Loaded));
            Complete(_provider, 2, "queued");
            _manager.Drain();
        }

        [Test]
        public void CanceledQueuedPreloadsDoNotConsumeBudgetOrAccumulateQueueNodes()
        {
            SetField(_manager, "_maxQueuedPreloads", 1);
            for (int i = 0; i < 30; i++) _manager.PreloadLevelAsync("one").Cancel();
            var handle = _manager.PreloadLevelAsync("final");
            Assert.That(_manager.OutstandingPreloadCount, Is.EqualTo(1));
            _manager.Step();
            Assert.That(_provider.Requests.Count, Is.EqualTo(1));
            Complete(_provider, 0, "final");
            _manager.Drain();
            Assert.That(handle.ResourceStatus, Is.EqualTo(ResourceStatus.Loaded));
        }

        [Test]
        public void MissingDispatcherReturnsCompletedFailureAndLeavesNoQueue()
        {
            _manager.RejectDispatch = true;
            Assert.That(_manager.GetLevelAsync("one").ResourceStatus, Is.EqualTo(ResourceStatus.Failed));
            Assert.That(_manager.PreloadLevelAsync("one").ResourceStatus, Is.EqualTo(ResourceStatus.Failed));
            Assert.That(_manager.OutstandingPreloadCount, Is.Zero);
        }

        [Test]
        public void UnrelatedInspectorValidationDoesNotEraseRuntimeCustomTags()
        {
            _manager.SetCustomTag("runtime-locale", "vi");
            typeof(PuzzleLevelManager).GetMethod("OnValidate", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(_manager, null);
            Assert.That(_manager.CustomTags["runtime-locale"], Is.EqualTo("vi"));
        }

        [Test]
        public void DisposingCoroutineStackCancelsSubscribersAndActualProvider()
        {
            var handle = _manager.GetLevelAsync("one");
            _manager.Step();
            _manager.StopOperations();
            Assert.That(handle.ResourceStatus, Is.EqualTo(ResourceStatus.Canceled));
            Assert.That(_provider.Requests[0].IsCancellationRequested, Is.True);
            Assert.That(_manager.PendingLevelCount, Is.Zero);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void CompletedButUnconsumedProviderLeaseIsReleasedOnDisposal(bool resetFirst)
        {
            var handle = _manager.GetLevelAsync("one");
            _manager.Step();
            Complete(_provider, 0, "unconsumed");
            if (resetFirst) _manager.Reset();
            _manager.StopOperations();
            Assert.That(_provider.ReleaseCount, Is.EqualTo(1));
            Assert.That(handle.ResourceStatus, Is.EqualTo(ResourceStatus.Canceled));
            Assert.That(_manager.CachedLevelIds, Is.Empty);
        }

        private void LoadAndCache(string id, string content)
        {
            var handle = _manager.GetLevelAsync(id);
            _manager.Step();
            Complete(_provider, _provider.Requests.Count - 1, content);
            _manager.Drain();
            Assert.That(handle.ResourceStatus, Is.EqualTo(ResourceStatus.Loaded));
        }

        private void Complete(PuzzleLevelLifecycleProvider provider, int index, string content)
        {
            var handler = provider.Requests[index];
            handler.Resouce = Own(new TextAsset(content));
            handler.ResourceStatus = ResourceStatus.Loaded;
            handler.LoadingStatus = LoadingStatus.Completed;
        }

        private PuzzleLevelLifecycleProvider Provider() => Own(ScriptableObject.CreateInstance<PuzzleLevelLifecycleProvider>());
        private T Own<T>(T value) where T : Object { _owned.Add(value); return value; }

        private void Configure(params ScriptableObject[] providers)
        {
            SetField(_manager, "initialProviders", providers);
            _manager.Reset();
        }

        private static void SetField(object target, string name, object value)
        {
            for (Type type = target.GetType(); type != null; type = type.BaseType)
            {
                FieldInfo field = type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
                if (field == null) continue;
                field.SetValue(target, value);
                return;
            }
            Assert.Fail("Missing field " + name);
        }
    }

    public sealed class PuzzleLevelScheduledTestManager : PuzzleLevelManager
    {
        private readonly List<Stack<IEnumerator>> _operations = new List<Stack<IEnumerator>>();
        public bool RejectDispatch;
        public PuzzleLevelOverrideRegistry Registry;
        public override PuzzleLevelOverrideRegistry GetOverrideRegistry() => Registry;

        protected override bool DispatchLevelOperation(IEnumerator operation)
        {
            if (RejectDispatch) return false;
            Schedule(operation);
            return true;
        }

        public void Schedule(IEnumerator operation)
        {
            var stack = new Stack<IEnumerator>();
            stack.Push(operation);
            _operations.Add(stack);
        }

        public ResourceLoadingHandler<TextAsset> LoadRaw(string id)
        {
            var handler = new ResourceLoadingHandler<TextAsset>();
            Schedule(PerformLoadResourceCoroutine((PuzzleLevelId)id, handler));
            return handler;
        }

        public void DisableForTest() => OnDisable();

        public void Step()
        {
            for (int i = 0; i < _operations.Count; i++)
            {
                Stack<IEnumerator> stack = _operations[i];
                while (stack.Count > 0)
                {
                    IEnumerator current = stack.Peek();
                    if (!current.MoveNext()) { (stack.Pop() as IDisposable)?.Dispose(); continue; }
                    if (current.Current is IEnumerator nested) { stack.Push(nested); continue; }
                    break;
                }
                if (stack.Count == 0) _operations.RemoveAt(i--);
            }
        }

        public void Drain()
        {
            for (int i = 0; i < 50 && _operations.Count > 0; i++) Step();
            Assert.That(_operations, Is.Empty, "Operations did not complete within 50 deterministic steps.");
        }

        public void StopOperations()
        {
            foreach (Stack<IEnumerator> stack in _operations)
                while (stack.Count > 0) (stack.Pop() as IDisposable)?.Dispose();
            _operations.Clear();
        }
    }

    public sealed class PuzzleLevelLifecycleProvider : ScriptableObject,
        IAsyncResourceProvider<TextAsset>, IAsyncResourceReleaseProvider<TextAsset>
    {
        public readonly List<ResourceLoadingHandler<TextAsset>> Requests = new List<ResourceLoadingHandler<TextAsset>>();
        public int ReleaseCount;
        public bool ThrowOnLoad;
        public bool CompleteInitialization = true;
        public float Timeout = 30f;
        public int Priority => 0;
        public bool IsInitialized { get; private set; }
        public float ResourceLoadingTimeout => Timeout;
        public void Initialize() => IsInitialized = CompleteInitialization;
        public void ReleaseResource(TextAsset resource) => ReleaseCount++;
        public void TryLoadResource(IAsyncResourceId id, ResourceLoadingHandler<TextAsset> handler)
        {
            Requests.Add(handler);
            if (ThrowOnLoad) throw new InvalidOperationException("test failure");
        }
    }
}
