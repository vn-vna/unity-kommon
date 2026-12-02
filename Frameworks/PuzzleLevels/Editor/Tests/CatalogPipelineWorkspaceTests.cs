using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Com.Scheherazade.Common.Frameworks.PuzzleLevels.Editor;
using Com.Scheherazade.Common.Frameworks.PuzzleLevels.Editor.Catalogs;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Com.Scheherazade.Common.Frameworks.PuzzleLevels.Tests
{
    public sealed class CatalogPipelineWorkspaceTests
    {
        private static PuzzleLevelCatalog Catalog()
        {
            var catalog = new PuzzleLevelCatalog { id = "catalog" };
            for (int index = 0; index < 3; index++)
                catalog.collectors.Add(new CatalogPluginEntry(new FolderCatalogCollector()) { id = "step-" + index });
            return catalog;
        }

        [TestCase(0, 2, true)]
        [TestCase(2, 0, true)]
        [TestCase(1, 1, false)]
        [TestCase(0, -1, false)]
        [TestCase(0, 3, false)]
        public void ReorderPreviewValidatesFinalIndexWithoutMutating(int from, int target, bool valid)
        {
            PuzzleLevelCatalog catalog = Catalog();
            string json = JsonUtility.ToJson(catalog);
            var candidate = new CatalogPipelineReorder(catalog, CatalogStage.Collector, catalog.collectors[from].id, json);
            Assert.That(candidate.TryResolve(catalog, json, target, out int origin), Is.EqualTo(valid));
            if (valid) Assert.That(origin, Is.EqualTo(from));
            Assert.That(JsonUtility.ToJson(catalog), Is.EqualTo(json));
        }

        [Test]
        public void CancelledCandidateCannotCommitOnALaterRelease()
        {
            PuzzleLevelCatalog catalog = Catalog();
            var candidate = new CatalogPipelineReorder(catalog, CatalogStage.Collector, "step-0", "original");
            candidate.Cancel();
            Assert.That(candidate.TryResolve(catalog, "original", 2, out _), Is.False);
            Assert.That(catalog.collectors[0].id, Is.EqualTo("step-0"));
        }

        [Test]
        public void CandidateRejectsChangedConfigurationTargetAndSourcePosition()
        {
            PuzzleLevelCatalog catalog = Catalog();
            var candidate = new CatalogPipelineReorder(catalog, CatalogStage.Collector, "step-0", "original");
            Assert.That(candidate.TryResolve(catalog, "different", 2, out _), Is.False);
            var another = Catalog();
            another.id = "another";
            Assert.That(candidate.TryResolve(another, "original", 2, out _), Is.False);
            catalog.collectors.Reverse();
            Assert.That(candidate.TryResolve(catalog, "original", 0, out _), Is.False);
        }

        [Test]
        public void MissingIncompatibleOrDuplicateIdentityCannotStartAnAmbiguousDrag()
        {
            PuzzleLevelCatalog catalog = Catalog();
            Assert.Throws<ArgumentException>(() => new CatalogPipelineReorder(catalog, CatalogStage.Transformer, "step-0", "config"));
            Assert.Throws<ArgumentException>(() => new CatalogPipelineReorder(catalog, (CatalogStage)99, "step-0", "config"));
            catalog.collectors[1].id = "step-0";
            Assert.Throws<ArgumentException>(() => new CatalogPipelineReorder(catalog, CatalogStage.Collector, "step-0", "config"));
        }

        [TestCase(CatalogUploadInput.Auto, true, CatalogUploadInput.PackedOutputs)]
        [TestCase(CatalogUploadInput.Auto, false, CatalogUploadInput.Artifacts)]
        [TestCase(CatalogUploadInput.Artifacts, true, CatalogUploadInput.Artifacts)]
        [TestCase(CatalogUploadInput.PackedOutputs, false, CatalogUploadInput.PackedOutputs)]
        public void RouteReflectsConfiguredInputNotAVisualSerialChain(CatalogUploadInput input, bool packerEnabled, CatalogUploadInput expected)
        {
            var catalog = new PuzzleLevelCatalog();
            catalog.packers.Add(new CatalogPluginEntry(new EmptyPacker()) { enabled = packerEnabled });
            var uploader = new StreamingAssetsCatalogPublisher { input = input };
            Assert.That(CatalogSettingsPresentation.ResolveUploadInput(catalog, uploader), Is.EqualTo(expected));
        }

        [Test]
        public async Task AutoDoesNotFallbackWhenAnEnabledPackerProducesZeroFiles()
        {
            var catalog = new PuzzleLevelCatalog();
            catalog.collectors.Add(new CatalogPluginEntry(new CatalogPipelineTests.FixtureCollector()));
            catalog.packers.Add(new CatalogPluginEntry(new EmptyPacker()));
            var uploader = new StreamingAssetsCatalogPublisher();
            catalog.uploaders.Add(new CatalogPluginEntry(uploader));
            CatalogCollectionPlan plan = await CatalogPipeline.PrepareAsync(new[] { catalog }, Application.dataPath, "config", CancellationToken.None);
            Assert.That(plan.IsValid, Is.True);
            Assert.That(plan.Catalogs[0].Artifacts, Is.Not.Empty);
            Assert.That(plan.Catalogs[0].Outputs, Is.Empty);
            Assert.That(plan.Catalogs[0].Deliveries, Is.Empty);
            Assert.That(CatalogSettingsPresentation.ResolveUploadInput(catalog, uploader), Is.EqualTo(CatalogUploadInput.PackedOutputs));
        }

        [Test]
        public void SummariesOnlyReadConfigurationAndNeverInvokeThePipeline()
        {
            var folder = new FolderCatalogCollector { folder = "Absent/source", patterns = "*.json" };
            StringAssert.Contains("Absent/source", CatalogSettingsPresentation.PluginSummary(folder, false));
            Assert.That(CatalogSettingsPresentation.PluginSummary(new EmptyPacker(), true), Is.Not.Empty);
        }

        [Serializable]
        private sealed class EmptyPacker : CatalogPacker
        {
            public override System.Collections.Generic.IReadOnlyList<CatalogArtifact> Pack(CatalogPipelineContext context,
                System.Collections.Generic.IReadOnlyList<CatalogArtifact> artifacts) => Array.Empty<CatalogArtifact>();
        }
    }

    public sealed class CatalogPipelineProviderIntegrationTests
    {
        private const BindingFlags InstanceFlags = BindingFlags.NonPublic | BindingFlags.Instance;
        private const BindingFlags StaticFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        private static readonly string[] SessionKeys = { "PuzzleLevels.Catalogs.Draft", "PuzzleLevels.Catalogs.Base", "PuzzleLevels.Catalogs.SelectedCatalog", "PuzzleLevels.Catalogs.SelectedPlugin" };
        private readonly object[] _original = new object[4];
        private readonly string[] _session = new string[SessionKeys.Length];
        private int _section;
        private Type _store;
        private PuzzleLevelCatalogDraft _draft;
        private SettingsProvider _provider;

        [SetUp]
        public void SetUp()
        {
            _store = typeof(PuzzleLevelSettingsProvider).Assembly.GetType("Com.Scheherazade.Common.Frameworks.PuzzleLevels.Editor.CatalogSettingsDraftStore");
            _original[0] = _store.GetField("_draft", StaticFlags).GetValue(null);
            _original[1] = _store.GetField("_navigation", StaticFlags).GetValue(null);
            _original[2] = _store.GetProperty("Base", StaticFlags).GetValue(null);
            _original[3] = _store.GetField("_lastObservedSavedJson", StaticFlags).GetValue(null);
            for (int index = 0; index < SessionKeys.Length; index++) _session[index] = SessionState.GetString(SessionKeys[index], "");
            _section = SessionState.GetInt("PuzzleLevels.Catalogs.SelectedSection", 0);
            _draft = ScriptableObject.CreateInstance<PuzzleLevelCatalogDraft>();
            _draft.hideFlags = HideFlags.HideAndDontSave & ~HideFlags.NotEditable;
            var catalog = new PuzzleLevelCatalog { id = "isolated" };
            for (int index = 0; index < 3; index++) catalog.collectors.Add(new CatalogPluginEntry(new FolderCatalogCollector()) { id = "item-" + index });
            _draft.catalogs.Add(catalog);
            _store.GetField("_draft", StaticFlags).SetValue(null, _draft);
            _store.GetField("_navigation", StaticFlags).SetValue(null, new CatalogSettingsNavigation());
            _store.GetProperty("Base", StaticFlags).SetValue(null, JsonUtility.ToJson(_draft));
            Navigation.SelectCatalog(catalog.id);
            _provider = PuzzleLevelSettingsProvider.CreateSettingsProvider();
        }

        private CatalogSettingsNavigation Navigation => (CatalogSettingsNavigation)_store.GetProperty("Navigation", StaticFlags).GetValue(null);

        [TearDown]
        public void TearDown()
        {
            Undo.ClearUndo(_draft);
            _store.GetField("_draft", StaticFlags).SetValue(null, _original[0]);
            _store.GetField("_navigation", StaticFlags).SetValue(null, _original[1]);
            _store.GetProperty("Base", StaticFlags).SetValue(null, _original[2]);
            _store.GetField("_lastObservedSavedJson", StaticFlags).SetValue(null, _original[3]);
            for (int index = 0; index < SessionKeys.Length; index++) SessionState.SetString(SessionKeys[index], _session[index]);
            SessionState.SetInt("PuzzleLevels.Catalogs.SelectedSection", _section);
            UnityEngine.Object.DestroyImmediate(_draft);
        }

        [Test]
        public void ProviderReorderUsesOneUndoBoundaryAndRetainsStableSelection()
        {
            Navigation.SelectPlugin("item-0");
            Undo.IncrementCurrentGroup();
            var method = _provider.GetType().GetMethod("ReorderCatalogPlugin", InstanceFlags);
            Assert.That(method.Invoke(_provider, new object[] { _draft.catalogs[0], CatalogStage.Collector, "item-0", 2 }), Is.True);
            Undo.FlushUndoRecordObjects();
            Assert.That(_draft.catalogs[0].collectors.Select(item => item.id), Is.EqualTo(new[] { "item-1", "item-2", "item-0" }));
            Assert.That(Navigation.SelectedPluginId, Is.EqualTo("item-0"));
            Undo.PerformUndo();
            Assert.That(_draft.catalogs[0].collectors.Select(item => item.id), Is.EqualTo(new[] { "item-0", "item-1", "item-2" }));
            Undo.PerformRedo();
            Assert.That(_draft.catalogs[0].collectors[2].id, Is.EqualTo("item-0"));
        }

        [Test]
        public void ResultsRecoveryOpensDockWithoutReplacingPipelineOrResettingItsScroll()
        {
            Navigation.PipelineScroll = new Vector2(0, 345);
            _provider.GetType().GetMethod("ShowCatalogResults", InstanceFlags).Invoke(_provider, new object[] { true });
            Assert.That(Navigation.ResultsExpanded, Is.True);
            Assert.That(Navigation.ResultsTab, Is.EqualTo(4));
            Assert.That(Navigation.PipelineScroll.y, Is.EqualTo(345));
        }

        [Test]
        public void ProviderRejectsReorderWhileOperationIsPendingAndIgnoresNoOp()
        {
            string before = JsonUtility.ToJson(_draft);
            var completion = new TaskCompletionSource<bool>();
            _provider.GetType().GetField("_catalogOperation", InstanceFlags).SetValue(_provider, completion.Task);
            var method = _provider.GetType().GetMethod("ReorderCatalogPlugin", InstanceFlags);
            try { Assert.That(method.Invoke(_provider, new object[] { _draft.catalogs[0], CatalogStage.Collector, "item-0", 2 }), Is.False); }
            finally { completion.SetResult(true); }
            Assert.That(method.Invoke(_provider, new object[] { _draft.catalogs[0], CatalogStage.Collector, "item-0", 0 }), Is.False);
            Assert.That(JsonUtility.ToJson(_draft), Is.EqualTo(before));
        }
    }
}
