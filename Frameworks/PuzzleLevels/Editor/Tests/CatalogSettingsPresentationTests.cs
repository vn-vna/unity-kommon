using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Com.Scheherazade.Common.Frameworks.PuzzleLevels.Editor;
using Com.Scheherazade.Common.Frameworks.PuzzleLevels.Editor.Catalogs;
using NUnit.Framework;
using UnityEngine;

namespace Com.Scheherazade.Common.Frameworks.PuzzleLevels.Tests
{
    public sealed class CatalogSettingsPresentationTests
    {
        [Test]
        public void SelectedDirtyStateDoesNotBorrowChangesFromAnotherCatalog()
        {
            var draft = ScriptableObject.CreateInstance<PuzzleLevelCatalogDraft>();
            try
            {
                draft.catalogs.Add(new PuzzleLevelCatalog { id = "first", name = "One" });
                draft.catalogs.Add(new PuzzleLevelCatalog { id = "second", name = "Two" });
                draft.catalogs[1].collectors.Add(new CatalogPluginEntry(new FolderCatalogCollector { folder = "Assets/fixture" }));
                string baseline = JsonUtility.ToJson(draft);
                draft.catalogs.Reverse();
                Assert.That(CatalogSettingsPresentation.ChangedCatalogIds(draft.catalogs, baseline), Is.Empty);
                draft.catalogs[0].name = "Changed";
                Assert.That(CatalogSettingsPresentation.ChangedCatalogIds(draft.catalogs, baseline), Is.EquivalentTo(new[] { "second" }));
                draft.catalogs.Add(new PuzzleLevelCatalog { id = "new" });
                Assert.That(CatalogSettingsPresentation.ChangedCatalogIds(draft.catalogs, baseline), Is.EquivalentTo(new[] { "second", "new" }));
            }
            finally { UnityEngine.Object.DestroyImmediate(draft); }
        }

        [Test]
        public async Task EveryIssueRemainsReachableAcrossPagesWithReadableTargets()
        {
            PuzzleLevelCatalog[] catalogs = Enumerable.Range(0, 13).Select(index => new PuzzleLevelCatalog
            {
                id = "id-" + index, name = "Readable " + index, branch = "Test",
                collectors = { new CatalogPluginEntry() }
            }).ToArray();
            CatalogCollectionPlan plan = await CatalogPipeline.PrepareAsync(catalogs, Application.dataPath, "fixture", CancellationToken.None);
            var issues = CatalogSettingsPresentation.Issues(plan, catalogs);
            Assert.That(issues.Count, Is.EqualTo(13));
            Assert.That(CatalogSettingsPresentation.PageCount(issues.Count), Is.EqualTo(3));
            Assert.That(issues.Skip(10).Select(item => item.CatalogName), Is.EquivalentTo(new[] { "Readable 10 · Test", "Readable 11 · Test", "Readable 12 · Test" }));
            Assert.That(issues.All(item => item.CatalogId.StartsWith("id-") && !string.IsNullOrEmpty(item.Message)), Is.True);
        }

        [Test]
        public async Task BuildOnlyAndNoDeliveriesHaveDistinctExplanations()
        {
            var catalog = new PuzzleLevelCatalog { id = "build" };
            catalog.collectors.Add(new CatalogPluginEntry(new CatalogPipelineTests.FixtureCollector()));
            catalog.uploaders.Add(new CatalogPluginEntry(new StreamingAssetsCatalogPublisher()));
            CatalogCollectionPlan plan = await CatalogPipeline.PrepareAsync(new[] { catalog }, Application.dataPath, "fixture", CancellationToken.None);
            Assert.That(Availability(plan, "build"), Is.EqualTo(CatalogPublicationAvailability.BuildOnly));
            catalog.uploaders.Clear();
            plan = await CatalogPipeline.PrepareAsync(new[] { catalog }, Application.dataPath, "fixture", CancellationToken.None);
            Assert.That(Availability(plan, "build"), Is.EqualTo(CatalogPublicationAvailability.NoManualFiles));
        }

        [Test]
        public async Task PublicationReasonsPreserveAllExistingReadinessGuards()
        {
            var catalog = new PuzzleLevelCatalog { id = "manual" };
            catalog.collectors.Add(new CatalogPluginEntry(new CatalogPipelineTests.FixtureCollector()));
            catalog.uploaders.Add(new CatalogPluginEntry(new LocalFolderCatalogPublisher()));
            CatalogCollectionPlan plan = await CatalogPipeline.PrepareAsync(new[] { catalog }, Application.dataPath, "fixture", CancellationToken.None);
            Assert.That(plan.IsValid, Is.True);
            Assert.That(Availability(plan, "manual"), Is.EqualTo(CatalogPublicationAvailability.Ready));
            Assert.That(Availability(plan, "missing"), Is.EqualTo(CatalogPublicationAvailability.NoSelection));
            Assert.That(CatalogSettingsPresentation.PublicationAvailability(plan, "manual", true, false, false, true, false), Is.EqualTo(CatalogPublicationAvailability.Busy));
            Assert.That(CatalogSettingsPresentation.PublicationAvailability(plan, "manual", false, true, false, true, false), Is.EqualTo(CatalogPublicationAvailability.EditorUnavailable));
            Assert.That(CatalogSettingsPresentation.PublicationAvailability(plan, "manual", false, false, true, true, false), Is.EqualTo(CatalogPublicationAvailability.Conflict));
            Assert.That(CatalogSettingsPresentation.PublicationAvailability(null, "manual", false, false, false, true, false), Is.EqualTo(CatalogPublicationAvailability.NotPrepared));
            Assert.That(CatalogSettingsPresentation.PublicationAvailability(plan, "manual", false, false, false, false, false), Is.EqualTo(CatalogPublicationAvailability.Stale));
            Assert.That(CatalogSettingsPresentation.PublicationAvailability(plan, "manual", false, false, false, true, true), Is.EqualTo(CatalogPublicationAvailability.Unapplied));
            plan.Catalogs[0].Errors.Add("Fixture error");
            Assert.That(Availability(plan, "manual"), Is.EqualTo(CatalogPublicationAvailability.Invalid));
        }

        private static CatalogPublicationAvailability Availability(CatalogCollectionPlan plan, string selected)
            => CatalogSettingsPresentation.PublicationAvailability(plan, selected, false, false, false, true, false);

        [Test]
        public void SettingsProviderActuallyGuardsNavigationUntilPublicationDrains()
        {
            var provider = PuzzleLevelSettingsProvider.CreateSettingsProvider();
            Type type = provider.GetType();
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
            var completion = new TaskCompletionSource<bool>();
            type.GetField("_catalogOperation", flags).SetValue(provider, completion.Task);
            type.GetField("_catalogPublishingId", flags).SetValue(provider, "fixture-target");
            MethodInfo guard = type.GetMethod("CanLeaveCatalogContext", flags);
            try
            {
                Assert.That(guard.Invoke(provider, null), Is.False);
                string before = (string)type.GetProperty("_catalogSelection", flags).GetValue(provider);
                type.GetMethod("NavigateCatalog", flags).Invoke(provider, new object[] { "another-target" });
                Assert.That(type.GetProperty("_catalogSelection", flags).GetValue(provider), Is.EqualTo(before));
                type.GetMethod("CancelCatalogOperation", flags).Invoke(provider, null);
                Assert.That(guard.Invoke(provider, null), Is.False, "A cancellation request is not task completion.");
            }
            finally { completion.TrySetResult(true); }
            Assert.That(guard.Invoke(provider, null), Is.True);
        }

        [TestCase(false, false, true)]
        [TestCase(true, false, true)]
        [TestCase(false, true, true)]
        [TestCase(true, true, false)]
        public void PublicationLocksContextUntilTheActualTaskFinishes(bool busy, bool publishing, bool expected)
            => Assert.That(CatalogSettingsPresentation.CanSwitchContext(busy, publishing), Is.EqualTo(expected));

        [TestCase(0, 100, 200, 40, 140)]
        [TestCase(200, 100, 20, 40, 20)]
        [TestCase(20, 100, 30, 40, 20)]
        [TestCase(20, 0, 500, 40, 20)]
        public void KeyboardRevealKeepsTheTargetInsideItsOwnListViewport(float scroll, float viewport, float top, float height, float expected)
            => Assert.That(CatalogSettingsPresentation.RevealScroll(scroll, viewport, top, height), Is.EqualTo(expected));

        [TestCase("Folder / Thư mục", false, "Folder")]
        [TestCase("Folder / Thư mục", true, "Thư mục")]
        [TestCase("JSON / BSON", true, "JSON / BSON")]
        [TestCase("Custom plugin", false, "Custom plugin")]
        public void ExistingBilingualLabelsUseOneLocaleWithoutChangingCustomNames(string value, bool vietnamese, string expected)
            => Assert.That(CatalogSettingsPresentation.DisplayName(value, vietnamese), Is.EqualTo(expected));

        [Test]
        public void FolderHelpDoesNotPromiseCollectorTemplateExpansion()
        {
            Assert.That(CatalogSettingsPresentation.FieldLabel(new FolderCatalogCollector(), "folder", false), Is.EqualTo("Source folder"));
            StringAssert.Contains("does not expand", CatalogSettingsPresentation.FieldHint(new FolderCatalogCollector(), "folder", false));
            StringAssert.Contains("{release}", CatalogSettingsPresentation.FieldHint(new LocalFolderCatalogPublisher(), "folder", false));
            Assert.That(CatalogSettingsPresentation.FieldHint(new FolderCatalogCollector(), "patterns", false), Is.Null);
        }

        [TestCase(0, 1)]
        [TestCase(5, 1)]
        [TestCase(6, 2)]
        [TestCase(13, 3)]
        public void IssuePagingHasNoHiddenOverflow(int count, int expected)
            => Assert.That(CatalogSettingsPresentation.PageCount(count), Is.EqualTo(expected));
    }
}
