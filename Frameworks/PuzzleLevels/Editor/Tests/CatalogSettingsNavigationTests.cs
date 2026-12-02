using System;
using System.Collections.Generic;
using Com.Scheherazade.Common.Frameworks.PuzzleLevels.Editor.Catalogs;
using NUnit.Framework;
using UnityEngine;

namespace Com.Scheherazade.Common.Frameworks.PuzzleLevels.Tests
{
    public sealed class CatalogSettingsNavigationTests
    {
        [Test]
        public void CatalogAndSectionSwitchesRetainIndependentViewState()
        {
            var navigation = new CatalogSettingsNavigation();
            navigation.SelectCatalog("first");
            navigation.SelectSection(CatalogSettingsSection.Collectors);
            navigation.ScrollPosition = new Vector2(0, 120);
            navigation.PreviewTab = 1;
            navigation.PreviewPage = 3;
            navigation.FileSelection = 34;

            navigation.SelectCatalog("second");
            Assert.That(navigation.Section, Is.EqualTo(CatalogSettingsSection.Overview));
            Assert.That(navigation.PreviewPage, Is.Zero);
            navigation.SelectSection(CatalogSettingsSection.Uploaders);
            navigation.ScrollPosition = new Vector2(0, 50);

            navigation.SelectCatalog("first");
            Assert.That(navigation.Section, Is.EqualTo(CatalogSettingsSection.Collectors));
            Assert.That(navigation.ScrollPosition.y, Is.EqualTo(120));
            Assert.That(navigation.PreviewTab, Is.EqualTo(1));
            Assert.That(navigation.PreviewPage, Is.EqualTo(3));
            Assert.That(navigation.FileSelection, Is.EqualTo(34));
            navigation.SelectSection(CatalogSettingsSection.Preview);
            Assert.That(navigation.ScrollPosition, Is.EqualTo(Vector2.zero));
            navigation.ScrollPosition = new Vector2(0, 80);
            navigation.SelectSection(CatalogSettingsSection.Collectors);
            Assert.That(navigation.ScrollPosition.y, Is.EqualTo(120));
            navigation.SelectCatalog("second");
            Assert.That(navigation.Section, Is.EqualTo(CatalogSettingsSection.Uploaders));
            Assert.That(navigation.ScrollPosition.y, Is.EqualTo(50));
        }

        [Test]
        public void PreviewTabsRetainTheirOwnPageAndFileSelection()
        {
            var navigation = new CatalogSettingsNavigation();
            navigation.SelectCatalog("one");
            navigation.PreviewPage = 1;
            navigation.FileSelection = 12;
            navigation.PreviewTab = 2;
            Assert.That(navigation.PreviewPage, Is.Zero);
            navigation.PreviewPage = 4;
            navigation.FileSelection = 45;
            navigation.PreviewTab = 0;
            Assert.That(navigation.PreviewPage, Is.EqualTo(1));
            Assert.That(navigation.FileSelection, Is.EqualTo(12));
            navigation.PreviewTab = 2;
            Assert.That(navigation.PreviewPage, Is.EqualTo(4));
            Assert.That(navigation.FileSelection, Is.EqualTo(45));
        }

        [Test]
        public void SelectionUsesStableIdsAndRecoversFromRemovedCatalogs()
        {
            var first = new PuzzleLevelCatalog { id = "first" };
            var second = new PuzzleLevelCatalog { id = "second" };
            var catalogs = new List<PuzzleLevelCatalog> { first, second };
            var navigation = new CatalogSettingsNavigation();
            Assert.That(navigation.Reconcile(catalogs), Is.True);
            Assert.That(navigation.CatalogId, Is.EqualTo("first"));
            navigation.SelectCatalog("second");
            catalogs.Reverse();
            Assert.That(navigation.Reconcile(catalogs), Is.False);
            Assert.That(navigation.CatalogId, Is.EqualTo("second"));
            catalogs.Remove(second);
            Assert.That(navigation.Reconcile(catalogs), Is.True);
            Assert.That(navigation.CatalogId, Is.EqualTo("first"));
            catalogs.Clear();
            Assert.That(navigation.Reconcile(catalogs), Is.True);
            Assert.That(navigation.CatalogId, Is.Null);
            Assert.That(navigation.Reconcile(catalogs), Is.False);
        }

        [Test]
        public void ReselectingTheSameTargetDoesNotResetItsState()
        {
            var navigation = new CatalogSettingsNavigation();
            Assert.That(navigation.SelectCatalog("one"), Is.True);
            navigation.SelectSection(CatalogSettingsSection.Transformers);
            navigation.ScrollPosition = new Vector2(0, 27);
            Assert.That(navigation.SelectCatalog("one"), Is.False);
            Assert.That(navigation.SelectSection(CatalogSettingsSection.Transformers), Is.False);
            Assert.That(navigation.ScrollPosition.y, Is.EqualTo(27));
        }

        [Test]
        public void NavigationDoesNotMutateTheDraftOrPluginConfiguration()
        {
            var draft = ScriptableObject.CreateInstance<PuzzleLevelCatalogDraft>();
            try
            {
                var catalog = new PuzzleLevelCatalog { name = "Unapplied draft", branch = "DraftBranch", enabled = false };
                catalog.collectors.Add(new CatalogPluginEntry(new FolderCatalogCollector { folder = "Unapplied/source" }));
                draft.catalogs.Add(catalog);
                string before = JsonUtility.ToJson(draft);
                var navigation = new CatalogSettingsNavigation();
                navigation.Reconcile(draft.catalogs);
                foreach (CatalogSettingsSection section in Enum.GetValues(typeof(CatalogSettingsSection))) navigation.SelectSection(section);
                navigation.PreviewPage = 3;
                navigation.ScrollPosition = new Vector2(0, 500);
                Assert.That(JsonUtility.ToJson(draft), Is.EqualTo(before));
            }
            finally { UnityEngine.Object.DestroyImmediate(draft); }
        }

        [Test]
        public void InvalidSectionsAreRejectedAndPreviewIndicesAreBounded()
        {
            var navigation = new CatalogSettingsNavigation();
            Assert.Throws<ArgumentOutOfRangeException>(() => navigation.SelectSection((CatalogSettingsSection)99));
            navigation.PreviewTab = 100;
            Assert.That(navigation.PreviewTab, Is.EqualTo(3));
            navigation.PreviewTab = -1;
            navigation.PreviewPage = -1;
            navigation.FileSelection = -1;
            Assert.That(navigation.PreviewTab, Is.Zero);
            Assert.That(navigation.PreviewPage, Is.Zero);
            Assert.That(navigation.FileSelection, Is.Zero);
        }

        [Test]
        public void VerticalPipelineSelectionAndDockStateAreIndependentPerCatalog()
        {
            var navigation = new CatalogSettingsNavigation();
            navigation.SelectCatalog("first");
            navigation.SelectPlugin("plugin-a");
            navigation.PipelineScroll = new Vector2(0, 123);
            navigation.ResultsScroll = new Vector2(0, 45);
            navigation.ResultsExpanded = true;
            navigation.ResultsTab = 5;
            navigation.ConfigurationExpanded = true;
            navigation.SelectSection(CatalogSettingsSection.Uploaders);
            Assert.That(navigation.PipelineScroll.y, Is.EqualTo(123), "A stage jump is not a different pipeline document.");
            navigation.SelectCatalog("second");
            Assert.That(navigation.SelectedPluginId, Is.Null);
            Assert.That(navigation.ResultsExpanded, Is.False);
            navigation.SelectPlugin("plugin-b");
            navigation.SelectCatalog("first");
            Assert.That(navigation.SelectedPluginId, Is.EqualTo("plugin-a"));
            Assert.That(navigation.PipelineScroll.y, Is.EqualTo(123));
            Assert.That(navigation.ResultsScroll.y, Is.EqualTo(45));
            Assert.That(navigation.ResultsTab, Is.EqualTo(5));
            Assert.That(navigation.ConfigurationExpanded, Is.True);
        }

        [Test]
        public void ExpandedPluginUsesStableIdentityAndReconcilesDeletionWithoutDraftWrites()
        {
            var catalog = new PuzzleLevelCatalog { id = "one" };
            var first = new CatalogPluginEntry(new FolderCatalogCollector()) { id = "first" };
            var second = new CatalogPluginEntry(new FolderCatalogCollector()) { id = "second" };
            catalog.collectors.Add(first);
            catalog.collectors.Add(second);
            var navigation = new CatalogSettingsNavigation();
            navigation.Reconcile(new[] { catalog });
            navigation.SelectPlugin(second.id);
            catalog.collectors.Reverse();
            navigation.Reconcile(new[] { catalog });
            Assert.That(navigation.SelectedPluginId, Is.EqualTo(second.id));
            catalog.collectors.Remove(second);
            string before = JsonUtility.ToJson(catalog);
            navigation.Reconcile(new[] { catalog });
            Assert.That(navigation.SelectedPluginId, Is.Null);
            Assert.That(JsonUtility.ToJson(catalog), Is.EqualTo(before));
        }

        [TestCase(-1, 0)]
        [TestCase(99, 5)]
        public void ResultsDockTabIsBounded(int value, int expected)
        {
            var navigation = new CatalogSettingsNavigation { ResultsTab = value };
            Assert.That(navigation.ResultsTab, Is.EqualTo(expected));
        }

        [TestCase(0, false)]
        [TestCase(500, false)]
        [TestCase(759, false)]
        [TestCase(760, true)]
        [TestCase(1040, true)]
        public void NarrowPanelsUseCompactNavigationWithoutChangingTheHierarchy(float width, bool expected)
            => Assert.That(CatalogSettingsNavigation.ShowsSidebar(width), Is.EqualTo(expected));
    }
}
