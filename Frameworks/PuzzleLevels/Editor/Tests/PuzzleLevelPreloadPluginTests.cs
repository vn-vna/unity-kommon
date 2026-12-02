using System;
using System.Collections.Generic;
using System.Reflection;
using Com.Scheherazade.Common.AsyncResourceLoader;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Com.Scheherazade.Common.Frameworks.PuzzleLevels.Tests
{
    public sealed class PuzzleLevelPreloadPluginTests
    {
        private readonly List<Object> _owned = new List<Object>();
        private PuzzleLevelScheduledTestManager _manager;
        private PuzzleLevelLifecycleProvider _provider;
        private PuzzleLevelPreloadConfiguration _config;

        [SetUp]
        public void SetUp()
        {
            _manager = Own(ScriptableObject.CreateInstance<PuzzleLevelScheduledTestManager>());
            _provider = Own(ScriptableObject.CreateInstance<PuzzleLevelLifecycleProvider>());
            Set(_manager, "initialProviders", new ScriptableObject[] { _provider });
            _manager.Reset();
            _config = Own(ScriptableObject.CreateInstance<PuzzleLevelPreloadConfiguration>());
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
        public void NumericPatternUsesExplicitPaddingAndInvariantStepping()
        {
            var plugin = Numeric();
            Set(plugin, "idPattern", "chapter2_level_{index:000}.json");
            Hooks(Hook(plugin));
            Assert.That(Plan("chapter2_level_007.json").CandidateIds,
                Is.EqualTo(new[] { "chapter2_level_008.json", "chapter2_level_009.json" }));
        }

        [Test]
        public void NumericPatternSkipsCurrentIdAndRespectsConfiguredRange()
        {
            var plugin = Numeric();
            Set(plugin, "offset", -1);
            Set(plugin, "count", 3);
            Hooks(Hook(plugin));
            Assert.That(Plan("level_7").CandidateIds, Is.EqualTo(new[] { "level_6", "level_8" }));
            Set(plugin, "minimumIndex", 7L);
            Set(plugin, "maximumIndex", 8L);
            Assert.That(Plan("level_7").CandidateIds, Is.EqualTo(new[] { "level_8" }));
        }

        [TestCase("unrelated")]
        [TestCase("level_-1")]
        [TestCase("level_007")]
        [TestCase("level_ 7")]
        public void NonmatchingNumericIdDoesNotInventProgression(string id)
        {
            Hooks(Hook(Numeric()));
            Assert.That(Plan(id).CandidateIds, Is.Empty);
        }

        [TestCase("level_{id}")]
        [TestCase("level_{index}_{index}")]
        [TestCase("level_{index:D3}")]
        [TestCase("level_{index:}")]
        [TestCase("level_{index")]
        public void InvalidPatternReportsActionableDiagnostic(string pattern)
        {
            var plugin = Numeric();
            Set(plugin, "idPattern", pattern);
            Hooks(Hook(plugin));
            var plan = Plan("level_7");
            Assert.That(plan.CandidateIds, Is.Empty);
            Assert.That(plan.Diagnostics.Count, Is.EqualTo(1));
        }

        [Test]
        public void NumericOverflowCannotWrapToAnotherLevel()
        {
            var plugin = Numeric();
            Set(plugin, "maximumIndex", long.MaxValue);
            Hooks(Hook(plugin));
            Assert.That(Plan("level_9223372036854775807").CandidateIds, Is.Empty);
        }

        [Test]
        public void AuthoredSequenceUsesDeclaredOrderAndStopsAtTheEnd()
        {
            var plugin = Own(ScriptableObject.CreateInstance<PuzzleLevelSequencePreloadPlugin>());
            Set(plugin, "levelIds", new[] { "level_100", "level_3", "special" });
            Hooks(Hook(plugin));
            Assert.That(Plan("level_100").CandidateIds, Is.EqualTo(new[] { "level_3", "special" }));
            Assert.That(Plan("special").CandidateIds, Is.Empty);
            Assert.That(Plan("missing").CandidateIds, Is.Empty);
        }

        [Test]
        public void DuplicateSequenceAnchorIsRejectedRatherThanSelectingAnArbitraryOccurrence()
        {
            var plugin = Own(ScriptableObject.CreateInstance<PuzzleLevelSequencePreloadPlugin>());
            Set(plugin, "levelIds", new[] { "one", "two", "one", "three" });
            Hooks(Hook(plugin));
            Assert.That(Plan("one").CandidateIds, Is.Empty);
            Assert.That(Plan("one").Diagnostics[0], Does.Contain("more than once"));
        }

        [Test]
        public void OversizedSequenceIsRejectedBeforeScanning()
        {
            var plugin = Own(ScriptableObject.CreateInstance<PuzzleLevelSequencePreloadPlugin>());
            Set(plugin, "levelIds", new string[4097]);
            Hooks(Hook(plugin));
            Assert.That(Plan("one").Diagnostics[0], Does.Contain("4096"));
        }

        [TestCase(PuzzleLevelPreloadAnchor.TriggeringLevel, "event")]
        [TestCase(PuzzleLevelPreloadAnchor.LastRequestedLevel, "requested")]
        [TestCase(PuzzleLevelPreloadAnchor.LastLoadedLevel, "loaded")]
        public void HookSelectsConfiguredHistoryAnchor(PuzzleLevelPreloadAnchor anchor, string expected)
        {
            var plugin = Recorder();
            var hook = Hook(plugin);
            hook.anchor = anchor;
            Hooks(hook);
            new PuzzleLevelPreloadHost().BuildPlan(_config, new PuzzleLevelPreloadContext(
                PuzzleLevelPreloadTrigger.LevelLoaded, "event", "requested", "loaded"));
            Assert.That(plugin.Contexts[0].AnchorLevelId, Is.EqualTo(expected));
        }

        [Test]
        public void MissingHistoryAnchorDoesNotCallPlugin()
        {
            var plugin = Recorder();
            var hook = Hook(plugin);
            hook.anchor = PuzzleLevelPreloadAnchor.LastLoadedLevel;
            Hooks(hook);
            var plan = new PuzzleLevelPreloadHost().BuildPlan(_config, new PuzzleLevelPreloadContext(
                PuzzleLevelPreloadTrigger.LevelLoaded, "event", "requested", null));
            Assert.That(plugin.Contexts, Is.Empty);
            Assert.That(plan.Diagnostics[0], Does.Contain("unavailable"));
        }

        [Test]
        public void HostFiltersTriggersDisabledAndMissingPlugins()
        {
            var plugin = Recorder();
            var disabled = Hook(plugin);
            disabled.enabled = false;
            Hooks(disabled, Hook(null), Hook(plugin, PuzzleLevelPreloadTrigger.LevelRequested));
            var loaded = Plan("one");
            Assert.That(plugin.Contexts, Is.Empty);
            Assert.That(loaded.Diagnostics.Count, Is.EqualTo(1));
            new PuzzleLevelPreloadHost().BuildPlan(_config, new PuzzleLevelPreloadContext(
                PuzzleLevelPreloadTrigger.LevelRequested, "one", "one", null));
            Assert.That(plugin.Contexts.Count, Is.EqualTo(1));
            Set(_config, "enabled", false);
            Assert.That(Plan("one").CandidateIds, Is.Empty);
            Assert.That(plugin.Contexts.Count, Is.EqualTo(1));
        }

        [Test]
        public void PluginFailureRollsBackPartialCandidatesAndDoesNotBlockOtherHooks()
        {
            var broken = Recorder("partial");
            broken.ThrowAfterCollecting = true;
            var good = Recorder("good");
            Set(_config, "maxCandidatesPerEvent", 1);
            Hooks(Hook(broken), Hook(good));
            var plan = Plan("one");
            Assert.That(plan.CandidateIds, Is.EqualTo(new[] { "good" }));
            Assert.That(plan.Diagnostics[0], Does.Contain("test plugin failure"));
        }

        [Test]
        public void HostDeduplicatesAndExcludesSelfBlankAndOversizedIds()
        {
            var plugin = Recorder("one", " ", "next", "next", new string('x', 513), "other");
            Hooks(Hook(plugin));
            Assert.That(Plan("one").CandidateIds, Is.EqualTo(new[] { "next", "other" }));
        }

        [TestCase((PuzzleLevelPreloadTrigger)0)]
        [TestCase((PuzzleLevelPreloadTrigger)3)]
        [TestCase((PuzzleLevelPreloadTrigger)4)]
        public void InvalidPreviewEventIsRejected(PuzzleLevelPreloadTrigger trigger)
        {
            var plugin = Recorder("two");
            Hooks(Hook(plugin));
            var plan = new PuzzleLevelPreloadHost().BuildPlan(_config,
                new PuzzleLevelPreloadContext(trigger, "one", "one", "one"));
            Assert.That(plan.CandidateIds, Is.Empty);
            Assert.That(plan.Diagnostics.Count, Is.EqualTo(1));
            Assert.That(plugin.Contexts, Is.Empty);
        }

        [Test]
        public void RecursivePlannerInvocationIsRejectedWithoutRecursingIntoPlugin()
        {
            var plugin = Recorder("two");
            var host = new PuzzleLevelPreloadHost();
            var context = new PuzzleLevelPreloadContext(PuzzleLevelPreloadTrigger.LevelLoaded, "one", "one", "one");
            PuzzleLevelPreloadPlan recursive = null;
            plugin.Callback = () => recursive = host.BuildPlan(_config, context);
            Hooks(Hook(plugin));
            Assert.That(host.BuildPlan(_config, context).CandidateIds, Is.EqualTo(new[] { "two" }));
            Assert.That(recursive.CandidateIds, Is.Empty);
            Assert.That(recursive.Diagnostics[0], Does.Contain("Recursive"));
            Assert.That(plugin.Contexts.Count, Is.EqualTo(1));
        }

        [Test]
        public void UnknownHookTriggerFlagsAreDiagnosed()
        {
            var plugin = Recorder("two");
            Hooks(Hook(plugin, (PuzzleLevelPreloadTrigger)6));
            Assert.That(Plan("one").Diagnostics[0], Does.Contain("unknown"));
            Assert.That(plugin.Contexts, Is.Empty);
        }

        [Test]
        public void CandidateAndHookBudgetsRemainBounded()
        {
            var plugin = Recorder();
            var ids = new string[100];
            for (int i = 0; i < ids.Length; i++) ids[i] = "candidate_" + i;
            plugin.Ids = ids;
            Set(_config, "maxCandidatesPerEvent", 1000);
            Hooks(Hook(plugin));
            var plan = Plan("one");
            Assert.That(plan.CandidateIds.Count, Is.EqualTo(32));
            Assert.Throws<NotSupportedException>(() => ((IList<string>)plan.CandidateIds)[0] = "changed");

            var hooks = new PuzzleLevelPreloadHook[33];
            for (int i = 0; i < 32; i++) hooks[i] = new PuzzleLevelPreloadHook { enabled = false };
            hooks[32] = Hook(plugin);
            Hooks(hooks);
            Assert.That(Plan("one").CandidateIds, Is.Empty);
            Assert.That(Plan("one").Diagnostics[0], Does.Contain("first 32"));
        }

        [Test]
        public void LoadedHookPreloadsOnceWithoutRecursivePredictionsOrHistoryPollution()
        {
            var numeric = Numeric();
            Set(numeric, "count", 1);
            Hooks(Hook(numeric));
            _manager.PreloadConfiguration = _config;
            var foreground = _manager.GetLevelAsync("level_1");
            _manager.Step();
            Complete(0);
            _manager.Step();
            Assert.That(foreground.ResourceStatus, Is.EqualTo(ResourceStatus.Loaded));
            Assert.That(_provider.Requests.Count, Is.EqualTo(2));
            Complete(1);
            _manager.Drain();
            Assert.That(_provider.Requests.Count, Is.EqualTo(2));
            Assert.That(_manager.LastRequestedLevelId, Is.EqualTo("level_1"));
            Assert.That(_manager.LastLoadedLevelId, Is.EqualTo("level_1"));
            Assert.That(_manager.TryGetPreloadedLevel("level_2", out _), Is.True);
        }

        [Test]
        public void RequestedHookRunsBeforeCompletionAndReceivesPriorLoadedAnchor()
        {
            LoadForeground("previous");
            var plugin = Recorder();
            var hook = Hook(plugin, PuzzleLevelPreloadTrigger.LevelRequested);
            hook.anchor = PuzzleLevelPreloadAnchor.LastLoadedLevel;
            Hooks(hook);
            _manager.PreloadConfiguration = _config;
            var handle = _manager.GetLevelAsync("current");
            Assert.That(handle.IsCompleted, Is.False);
            Assert.That(plugin.Contexts[0].AnchorLevelId, Is.EqualTo("previous"));
            Assert.That(plugin.Contexts[0].LastRequestedLevelId, Is.EqualTo("current"));
            handle.Cancel();
            _manager.Drain();
            Assert.That(_manager.LastLoadedLevelId, Is.EqualTo("previous"));
        }

        [Test]
        public void CacheHitFiresRequestedThenLoadedWithoutAnotherProviderLoad()
        {
            LoadForeground("one");
            var plugin = Recorder();
            Hooks(Hook(plugin, PuzzleLevelPreloadTrigger.LevelRequested | PuzzleLevelPreloadTrigger.LevelLoaded));
            _manager.PreloadConfiguration = _config;
            var handle = _manager.GetLevelAsync("one");
            Assert.That(handle.ResourceStatus, Is.EqualTo(ResourceStatus.Loaded));
            Assert.That(plugin.Contexts.Count, Is.EqualTo(2));
            Assert.That(plugin.Contexts[0].Trigger, Is.EqualTo(PuzzleLevelPreloadTrigger.LevelRequested));
            Assert.That(plugin.Contexts[1].Trigger, Is.EqualTo(PuzzleLevelPreloadTrigger.LevelLoaded));
            Assert.That(_provider.Requests.Count, Is.EqualTo(1));
        }

        [Test]
        public void FailedCanceledAndInvalidRequestsDoNotBecomeLastLoaded()
        {
            var plugin = Recorder();
            Hooks(Hook(plugin));
            _manager.PreloadConfiguration = _config;
            _manager.RejectDispatch = true;
            Assert.That(_manager.GetLevelAsync("failed").ResourceStatus, Is.EqualTo(ResourceStatus.Failed));
            Assert.That(_manager.LastRequestedLevelId, Is.EqualTo("failed"));
            _manager.GetLevelAsync(" ");
            Assert.That(_manager.LastRequestedLevelId, Is.EqualTo("failed"));
            _manager.RejectDispatch = false;
            var canceled = _manager.GetLevelAsync("canceled");
            _manager.Step();
            canceled.Cancel();
            _manager.Drain();
            Assert.That(_manager.LastLoadedLevelId, Is.Null);
            Assert.That(plugin.Contexts, Is.Empty);
        }

        [Test]
        public void LastLoadedTracksCompletionOrderSeparatelyFromLastRequested()
        {
            _manager.GetLevelAsync("first");
            _manager.GetLevelAsync("second");
            _manager.Step();
            Complete(1);
            _manager.Step();
            Assert.That(_manager.LastLoadedLevelId, Is.EqualTo("second"));
            Complete(0);
            _manager.Drain();
            Assert.That(_manager.LastLoadedLevelId, Is.EqualTo("first"));
            Assert.That(_manager.LastRequestedLevelId, Is.EqualTo("second"));
        }

        [Test]
        public void MemoryOnlyRecordsForegroundHistoryButDoesNotEvaluatePlugins()
        {
            LoadForeground("one");
            var plugin = Recorder("two");
            Hooks(Hook(plugin, PuzzleLevelPreloadTrigger.LevelRequested | PuzzleLevelPreloadTrigger.LevelLoaded));
            _manager.PreloadConfiguration = _config;
            _manager.MemoryOnly = true;
            _manager.GetLevelAsync("one");
            Assert.That(plugin.Contexts, Is.Empty);
            Assert.That(_provider.Requests.Count, Is.EqualTo(1));
            Assert.That(_manager.LastLoadedLevelId, Is.EqualTo("one"));
        }

        [Test]
        public void RebindingConfigurationCancelsBackgroundInterestButNotForegroundSubscriber()
        {
            _manager.PreloadConfiguration = _config;
            var background = _manager.PreloadLevelAsync("one");
            _manager.Step();
            var foreground = _manager.GetLevelAsync("one");
            _manager.Step();
            _manager.PreloadConfiguration = Own(ScriptableObject.CreateInstance<PuzzleLevelPreloadConfiguration>());
            Assert.That(background.ResourceStatus, Is.EqualTo(ResourceStatus.Canceled));
            Complete(0);
            _manager.Drain();
            Assert.That(foreground.ResourceStatus, Is.EqualTo(ResourceStatus.Loaded));
        }

        [Test]
        public void ResetDuringPluginEvaluationFencesProposalsAndClearsHistory()
        {
            var plugin = Recorder("stale");
            plugin.Callback = _manager.Reset;
            Hooks(Hook(plugin, PuzzleLevelPreloadTrigger.LevelRequested));
            _manager.PreloadConfiguration = _config;
            var foreground = _manager.GetLevelAsync("one");
            Assert.That(foreground.ResourceStatus, Is.EqualTo(ResourceStatus.Canceled));
            Assert.That(_manager.OutstandingPreloadCount, Is.Zero);
            Assert.That(_manager.LastRequestedLevelId, Is.Null);
            Assert.That(_manager.LastAutomaticPreloadPlan.CandidateIds, Is.Empty);
        }

        [Test]
        public void RebindingDuringEvaluationDiscardsOldPlanWithoutCancelingForegroundDemand()
        {
            var replacement = Own(ScriptableObject.CreateInstance<PuzzleLevelPreloadConfiguration>());
            var plugin = Recorder("stale");
            plugin.Callback = () => _manager.PreloadConfiguration = replacement;
            Hooks(Hook(plugin, PuzzleLevelPreloadTrigger.LevelRequested));
            _manager.PreloadConfiguration = _config;
            var foreground = _manager.GetLevelAsync("one");
            Assert.That(_manager.OutstandingPreloadCount, Is.Zero);
            _manager.Step();
            Complete(0);
            _manager.Drain();
            Assert.That(foreground.ResourceStatus, Is.EqualTo(ResourceStatus.Loaded));
            Assert.That(_provider.Requests.Count, Is.EqualTo(1));
        }

        [Test]
        public void PluginContextRetainsItsRequestTagSnapshotAcrossIdentityChanges()
        {
            var plugin = Recorder();
            Hooks(Hook(plugin, PuzzleLevelPreloadTrigger.LevelRequested));
            _manager.PreloadConfiguration = _config;
            _manager.SetCustomTag("locale", "en");
            var old = _manager.GetLevelAsync("one");
            _manager.SetCustomTag("locale", "vi");
            var current = _manager.GetLevelAsync("one");
            Assert.That(plugin.Contexts[0].CustomTags["locale"], Is.EqualTo("en"));
            Assert.That(plugin.Contexts[1].CustomTags["locale"], Is.EqualTo("vi"));
            old.Cancel();
            current.Cancel();
            _manager.Drain();
        }

        [Test]
        public void AutomaticCandidatesRespectExistingQueueCapacityAndDoNotBlockForeground()
        {
            Set(_manager, "_maxQueuedPreloads", 1);
            var plugin = Recorder("two", "three");
            Hooks(Hook(plugin, PuzzleLevelPreloadTrigger.LevelRequested));
            _manager.PreloadConfiguration = _config;
            var foreground = _manager.GetLevelAsync("one");
            Assert.That(_manager.OutstandingPreloadCount, Is.EqualTo(1));
            Assert.That(_manager.LastPreloadException.Message, Does.Contain("queue is full"));
            _manager.Step();
            Assert.That(_provider.Requests.Count, Is.EqualTo(2));
            Complete(0);
            Complete(1);
            _manager.Drain();
            Assert.That(foreground.ResourceStatus, Is.EqualTo(ResourceStatus.Loaded));
        }

        [Test]
        public void InternalCatalogRestorationDoesNotFireForegroundHooks()
        {
            var plugin = Recorder();
            Hooks(Hook(plugin, PuzzleLevelPreloadTrigger.LevelRequested | PuzzleLevelPreloadTrigger.LevelLoaded));
            _manager.PreloadConfiguration = _config;
            LoadForeground("one");
            Assert.That(plugin.Contexts.Count, Is.EqualTo(2));
            _manager.Schedule(_manager.RefreshCatalogsCoroutine());
            _manager.Step();
            Complete(1);
            _manager.Drain();
            Assert.That(plugin.Contexts.Count, Is.EqualTo(2));
        }

        private PuzzleLevelPreloadPlan Plan(string id)
            => new PuzzleLevelPreloadHost().BuildPlan(_config, new PuzzleLevelPreloadContext(
                PuzzleLevelPreloadTrigger.LevelLoaded, id, id, id));
        private PuzzleLevelNumericPreloadPlugin Numeric() => Own(ScriptableObject.CreateInstance<PuzzleLevelNumericPreloadPlugin>());
        private PuzzleLevelRecordingPreloadPlugin Recorder(params string[] ids)
        {
            var plugin = Own(ScriptableObject.CreateInstance<PuzzleLevelRecordingPreloadPlugin>());
            plugin.Ids = ids;
            return plugin;
        }
        private static PuzzleLevelPreloadHook Hook(PuzzleLevelPreloadPlugin plugin,
            PuzzleLevelPreloadTrigger trigger = PuzzleLevelPreloadTrigger.LevelLoaded)
            => new PuzzleLevelPreloadHook { plugin = plugin, triggers = trigger };
        private void Hooks(params PuzzleLevelPreloadHook[] hooks) => Set(_config, "hooks", new List<PuzzleLevelPreloadHook>(hooks));
        private T Own<T>(T value) where T : Object { _owned.Add(value); return value; }
        private void Complete(int index)
        {
            var handler = _provider.Requests[index];
            handler.Resouce = Own(new TextAsset("{\"valid\":true}"));
            handler.ResourceStatus = ResourceStatus.Loaded;
            handler.LoadingStatus = LoadingStatus.Completed;
        }
        private void LoadForeground(string id)
        {
            var handle = _manager.GetLevelAsync(id);
            _manager.Step();
            Complete(_provider.Requests.Count - 1);
            _manager.Drain();
            Assert.That(handle.ResourceStatus, Is.EqualTo(ResourceStatus.Loaded));
        }
        private static void Set(object target, string name, object value)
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

    public sealed class PuzzleLevelRecordingPreloadPlugin : PuzzleLevelPreloadPlugin
    {
        public readonly List<PuzzleLevelPreloadContext> Contexts = new List<PuzzleLevelPreloadContext>();
        public string[] Ids = Array.Empty<string>();
        public bool ThrowAfterCollecting;
        public Action Callback;

        public override void CollectCandidates(PuzzleLevelPreloadContext context, PuzzleLevelPreloadCandidates candidates)
        {
            Contexts.Add(context);
            foreach (string id in Ids) candidates.TryAdd(id);
            Callback?.Invoke();
            if (ThrowAfterCollecting) throw new InvalidOperationException("test plugin failure");
        }
    }
}
