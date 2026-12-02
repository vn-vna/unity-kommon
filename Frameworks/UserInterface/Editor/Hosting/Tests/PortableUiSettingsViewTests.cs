using System;
using System.Collections;
using System.Globalization;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using UnityEngine.TestTools;

namespace Com.Scheherazade.Common.UserInterface.Hosting.Editor.Tests
{
    public sealed class PortableUiSettingsViewTests
    {
        private const string GuidA = "0123456789abcdef0123456789abcdef";
        private PortableUiSettingsStore _store;
        private PortableUiSettingsProvider _provider;
        private PortableUiSettingsHarnessWindow _window;
        private string _folder, _path, _scope;
        private CultureInfo _culture;

        [SetUp]
        public void SetUp()
        {
            _culture = CultureInfo.CurrentUICulture;
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
            _folder = Path.Combine(Path.GetTempPath(), "opencode", "PortableUiViewTests-" + Guid.NewGuid().ToString("N"));
            _path = Path.Combine(_folder, "settings.json");
            _scope = "PortableUI.Tests." + Guid.NewGuid().ToString("N");
            _store = PortableUiSettingsStore.Open(_path);
            var draft = new PortableUiSettingsData();
            draft.packages.Add(new PortableUiPackageProfile { definitionGuid = GuidA });
            SessionState.SetString(_scope + ".baseline", "");
            SessionState.SetString(_scope + ".draft", JsonUtility.ToJson(draft));
            SessionState.SetString(_scope + ".selected", GuidA);
            _provider = new PortableUiSettingsProvider(_store, _scope, false);
            _window = ScriptableObject.CreateInstance<PortableUiSettingsHarnessWindow>();
            _window.ShowUtility();
            _provider.OnActivate("", _window.rootVisualElement);
        }

        [TearDown]
        public void TearDown()
        {
            _provider.OnDeactivate();
            _window.Close();
            _store.Dispose();
            foreach (string suffix in new[] { ".baseline", ".draft", ".selected", ".target", ".filter" }) SessionState.EraseString(_scope + suffix);
            SessionState.EraseInt(_scope + ".tab");
            SessionState.EraseFloat(_scope + ".scroll." + GuidA);
            foreach (string name in new[] { "portableContents", "portableBuild", "portableArtifact", "portablePreferences" })
                SessionState.EraseBool(_scope + ".foldout." + GuidA + "." + name);
            if (File.Exists(_path)) File.Delete(_path);
            if (Directory.Exists(_folder)) Directory.Delete(_folder);
            CultureInfo.CurrentUICulture = _culture;
        }

        [Test]
        public void RequestedPageBuildsFourTabsAndOpeningCreatesNoProjectFile()
        {
            VisualElement root = _window.rootVisualElement;
            for (int index = 0; index < 4; index++)
            {
                ToolbarToggle tab = root.Q<ToolbarToggle>("portableTab" + index);
                Assert.That(tab, Is.Not.Null);
                Assert.That(tab.focusable, Is.True, "ToolbarToggle is pointer-only by default; these page tabs must support keyboard navigation.");
            }
            Assert.That(root.Q<ListView>("portablePackageList"), Is.Not.Null);
            Assert.That(root.Q("portableBrowser"), Is.Not.Null);
            Assert.That(root.Q("portableDetails"), Is.Not.Null);
            Assert.That(File.Exists(_path), Is.False);
        }

        [Test]
        public void DirtyDraftDisablesBuildAndSignedExportIsHonestlyUnavailable()
        {
            VisualElement root = _window.rootVisualElement;
            Assert.That(root.Q<Button>("portableApply").enabledSelf, Is.True);
            Assert.That(root.Q<Button>("portableBuildBundle").enabledSelf, Is.False);
            Assert.That(root.Q<Button>("portableVerify").enabledSelf, Is.False);
            Assert.That(root.Q<Button>("portableExport").enabledSelf, Is.False);
            Assert.That(root.Q<Button>("portableExport").tooltip, Does.Contain("not implemented"));
        }

        [Test]
        public void NativeCardsGroupIdentityPlatformAndPrivateBuildWithoutHidingTheTarget()
        {
            VisualElement root = _window.rootVisualElement;
            foreach (string name in new[] { "portableHeader", "portableBrowser", "portableIdentityCard", "portablePlatformCard", "portableBuild" })
            {
                Box card = root.Q<Box>(name);
                Assert.That(card, Is.Not.Null, name);
                Assert.That(card.ClassListContains(HelpBox.ussClassName), Is.True, name);
                Assert.That(card.ClassListContains("portable-card"), Is.True, name);
                Assert.That(card.style.backgroundColor.keyword, Is.EqualTo(StyleKeyword.Null), name);
            }
            Assert.That(root.Q("portablePlatformCard").Contains(root.Q<DropdownField>("portableTarget")), Is.True);
            Assert.That(root.Q("portablePlatformCard").GetFirstAncestorOfType<Foldout>(), Is.Null,
                "Platform selection must not disappear inside a persisted collapsed Build foldout.");
            Assert.That(root.Q("portableBuild").Contains(root.Q<TextField>("portableOutput")), Is.True);
            Assert.That(root.Q("portableBuild").Contains(root.Q<Button>("portableBuildBundle")), Is.True);
            Assert.That(root.Q("portableIdentityCard").Contains(root.Q<Button>("portableValidate")), Is.True);
            Assert.That(root.Q("portableFooter").GetFirstAncestorOfType<ScrollView>(), Is.Null);
            Assert.That(root.Q<Label>("portableRuntimePlatform").text, Does.Contain(UIPluginCatalog.CurrentTarget));
        }

        [Test]
        public void PlatformCardRetainsDraftAndIgnoresTheDetachedSelectorAfterRefresh()
        {
            VisualElement root = _window.rootVisualElement;
            string activeTarget = EditorUserBuildSettings.activeBuildTarget.ToString();
            root.Q<TextField>("portableVersion").value = "unfinished/";
            DropdownField old = root.Q<DropdownField>("portableTarget");
            old.value = "Android";
            Assert.That(root.Q<DropdownField>("portableTarget").value, Is.EqualTo("Android"));
            Assert.That(root.Q<TextField>("portableVersion").value, Is.EqualTo("unfinished/"));
            Assert.That(root.Q<Label>("portablePrivateTarget").text, Does.Contain("Android"));
            old.value = "iOS";
            Assert.That(root.Q<DropdownField>("portableTarget").value, Is.EqualTo("Android"));
            Assert.That(root.Q<Button>("portableApply").enabledSelf, Is.True);
            Assert.That(root.Q<Button>("portableBuildBundle").enabledSelf, Is.False);
            Assert.That(EditorUserBuildSettings.activeBuildTarget.ToString(), Is.EqualTo(activeTarget));
            Assert.That(File.Exists(_path), Is.False);
        }

        [Test]
        public void VersionEditSurvivesDeactivateReactivateWithoutSaving()
        {
            var version = _window.rootVisualElement.Q<TextField>("portableVersion");
            version.value = "unfinished/";
            _provider.OnDeactivate();
            _provider.OnActivate("", _window.rootVisualElement);
            Assert.That(_window.rootVisualElement.Q<TextField>("portableVersion").value, Is.EqualTo("unfinished/"));
            Assert.That(File.Exists(_path), Is.False);
            version.value = "stale-callback";
            _provider.OnDeactivate();
            _provider.OnActivate("", _window.rootVisualElement);
            Assert.That(_window.rootVisualElement.Q<TextField>("portableVersion").value, Is.EqualTo("unfinished/"));
        }

        [Test]
        public void TestOnlySwitchImmediatelyDisablesPreferredSelection()
        {
            VisualElement root = _window.rootVisualElement;
            root.Q<Toggle>("portablePreferred").value = true;
            root.Q<Toggle>("portableTestOnly").value = true;
            Assert.That(root.Q<Toggle>("portablePreferred").enabledSelf, Is.False);
            Assert.That(root.Q<Toggle>("portablePreferred").value, Is.False);
            Assert.That(root.Q<Label>("portablePackageRole").text, Is.EqualTo("Test-only"));
        }

        [Test]
        public void PreferenceTogglesDoNotOverwriteTheCardsExpandedState()
        {
            VisualElement root = _window.rootVisualElement;
            root.Q<Foldout>("portablePreferences").value = true;
            root.Q<Toggle>("portablePreferred").value = true;
            root.Q<Toggle>("portablePreferred").value = false;
            _provider.OnDeactivate();
            _provider.OnActivate("", root);
            Assert.That(root.Q<Foldout>("portablePreferences").value, Is.True);
            Assert.That(root.Q<Toggle>("portablePreferred").value, Is.False);
        }

        [Test]
        public void VietnameseLabelsAndNarrowLayoutRetainNativeControls()
        {
            _provider.OnDeactivate();
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("vi");
            _provider.OnActivate("", _window.rootVisualElement);
            Assert.That(_window.rootVisualElement.Q<Button>("portableApply").text, Is.EqualTo("Áp dụng thiết lập"));
            Assert.That(_window.rootVisualElement.Q<ToolbarToggle>("portableTab1").text, Is.EqualTo("Phân phối"));
            Assert.That(_window.rootVisualElement.Q<DropdownField>("portableTarget").label, Is.EqualTo("Nền tảng đóng gói"));
            _window.rootVisualElement.AddToClassList("portable-narrow");
            Assert.That(_window.rootVisualElement.Q("portableDetails"), Is.Not.Null);
        }

        [Test]
        public void KeyboardTabActionsExposeHonestDisabledDeliveryAndTrustWithoutLosingDraft()
        {
            VisualElement root = _window.rootVisualElement;
            root.Q<TextField>("portableVersion").value = "2.3.4";
            Submit(root.Q<ToolbarToggle>("portableTab2"));
            Assert.That(root.Q<Box>("portablePublisherCard"), Is.Not.Null);
            Assert.That(root.Q<Box>("portableCacheCard"), Is.Not.Null);
            Assert.That(root.Q<Button>("portableClearCache").enabledSelf, Is.False);
            Submit(root.Q<ToolbarToggle>("portableTab1"));
            Assert.That(root.Q<Box>("portableLocalDeliveryCard"), Is.Not.Null);
            Assert.That(root.Q<Box>("portableRemoteDeliveryCard"), Is.Not.Null);
            Assert.That(root.Q<DropdownField>(), Is.Not.Null);
            Assert.That(root.Q<DropdownField>().enabledSelf, Is.False);
            Submit(root.Q<ToolbarToggle>("portableTab0"));
            Assert.That(root.Q<TextField>("portableVersion").value, Is.EqualTo("2.3.4"));
        }

        [Test]
        public void ApplyFromViewPersistsOnlyPrivateSettingsAndUndoRedoRefreshesTheView()
        {
            VisualElement root = _window.rootVisualElement;
            Submit(root.Q<Button>("portableApply"));
            Undo.FlushUndoRecordObjects();
            Assert.That(File.Exists(_path), Is.True);
            Assert.That(root.Q<Button>("portableApply").enabledSelf, Is.False);
            Undo.PerformUndo();
            Assert.That(PortableUiSettingsData.Parse(_store.ReadJson()).packages, Is.Empty);
            Assert.That(root.Q<TextField>("portableVersion"), Is.Null);
            Undo.PerformRedo();
            Assert.That(root.Q<TextField>("portableVersion"), Is.Not.Null);
        }

        [UnityTest]
        public IEnumerator EmptyBrowserKeepsNativeSearchAndPickerInsideItsColumnAndSetupNearTheTop()
        {
            _window.position = new Rect(50, 50, 1000, 720);
            VisualElement root = _window.rootVisualElement;
            Submit(root.Q<Button>("portableRevert"));
            yield return null;
            yield return null;
            VisualElement browser = root.Q("portableBrowser");
            VisualElement search = root.Q("portableSearch");
            VisualElement picker = root.Q("portableAddDefinition");
            Assert.That(search.worldBound.xMax, Is.LessThanOrEqualTo(browser.worldBound.xMax + 1));
            Assert.That(search.worldBound.width, Is.GreaterThan(100));
            Assert.That(picker.worldBound.height, Is.LessThan(58), "Object-field value must not wrap its type name into four lines.");
            Assert.That(picker.worldBound.yMin - browser.worldBound.yMin, Is.LessThan(170), "An empty list must not push setup to the bottom.");
            Assert.That(root.Q("portableEmptyTitle"), Is.Not.Null);
        }

        [UnityTest]
        public IEnumerator NarrowLayoutRetainsUsableDetailsAndKeepsFooterInsideTheWindow()
        {
            _window.position = new Rect(50, 50, 560, 760);
            yield return null;
            yield return null;
            VisualElement root = _window.rootVisualElement;
            VisualElement browser = root.Q("portableBrowser");
            VisualElement details = root.Q("portableDetails");
            VisualElement footer = root.Q("portableFooter");
            Assert.That(root.ClassListContains("portable-narrow"), Is.True);
            Assert.That(details.worldBound.yMin, Is.GreaterThanOrEqualTo(browser.worldBound.yMax - 1));
            Assert.That(details.worldBound.height, Is.GreaterThan(100));
            Assert.That(footer.worldBound.yMax, Is.LessThanOrEqualTo(root.worldBound.yMax + 1));
            Assert.That(root.Q("portableSearch").worldBound.xMax, Is.LessThanOrEqualTo(browser.worldBound.xMax + 1));
        }

        [UnityTest]
        public IEnumerator ControlsRetainTheNativeEditorThemeWithoutBackgroundOrColorOverrides()
        {
            VisualElement root = _window.rootVisualElement;
            var reference = new Button { text = "Native reference" };
            root.Add(reference);
            yield return null;
            yield return null;
            Button action = root.Q<Button>("portableApply");
            Assert.That(action.resolvedStyle.backgroundColor, Is.EqualTo(reference.resolvedStyle.backgroundColor));
            Assert.That(action.resolvedStyle.color, Is.EqualTo(reference.resolvedStyle.color));
            Assert.That(root.style.backgroundColor.keyword, Is.EqualTo(StyleKeyword.Null), "The Settings page must inherit the native window surface.");
            Assert.That(root.ClassListContains("portable-ui-light"), Is.False);
            string styles = File.ReadAllText("Assets/Plugins/Scheherazade/Frameworks/UserInterface/Editor/Hosting/PortableUI/PortableUiSettings.uss");
            Assert.That(styles, Does.Not.Contain("background"));
            Assert.That(styles, Does.Not.Contain("color:"));
            Assert.That(styles, Does.Not.Contain("--portable-"));
            root.Remove(reference);
        }

        [UnityTest]
        public IEnumerator CardsUseTheNativeHelpBoxSurfaceAndKeepSquareFrameworkChrome()
        {
            VisualElement root = _window.rootVisualElement;
            var reference = new Box();
            reference.AddToClassList(HelpBox.ussClassName);
            root.Add(reference);
            yield return null;
            yield return null;
            foreach (Box card in root.Query<Box>(className: "portable-card").ToList())
            {
                Assert.That(card.resolvedStyle.backgroundColor, Is.EqualTo(reference.resolvedStyle.backgroundColor), card.name);
                Assert.That(card.resolvedStyle.borderTopLeftRadius, Is.Zero, card.name);
                Assert.That(card.worldBound.width, Is.GreaterThan(0), card.name);
            }
            root.Remove(reference);
        }

        [UnityTest]
        public IEnumerator BuildCardsWrapWithinTheDetailsAtWideNarrowAndLargerTextSizes()
        {
            string[] definitions = AssetDatabase.FindAssets("t:UIPluginDefinition", new[] { "Assets" });
            if (definitions.Length == 0) Assert.Ignore("A saved plugin definition is required.");
            string path = AssetDatabase.GUIDToAssetPath(definitions[0]);
            _provider.OnDeactivate();
            using (PortableUiPackageActions.RegisterDefaultPackage(path, "default.bundle", _folder))
            {
                _provider = new PortableUiSettingsProvider(_store, _scope);
                SessionState.SetString(_scope + ".selected", definitions[0]);
                _provider.OnActivate("", _window.rootVisualElement);
                VisualElement root = _window.rootVisualElement;
                foreach (Vector2 size in new[] { new Vector2(1280, 720), new Vector2(1366, 768), new Vector2(560, 760) })
                {
                    _window.position = new Rect(50, 50, size.x, size.y);
                    foreach (int textSize in new[] { 12, 18, 24 })
                    {
                        root.style.fontSize = textSize;
                        yield return null;
                        yield return null;
                        VisualElement details = root.Q("portableDetails");
                        Box shipped = root.Q<Box>("portableShippedDefault");
                        Box privateBuild = root.Q<Box>("portableBuild");
                        foreach (Box card in new[] { root.Q<Box>("portableIdentityCard"), root.Q<Box>("portablePlatformCard"), shipped, privateBuild })
                        {
                            Assert.That(card.worldBound.width, Is.GreaterThan(100), card.name);
                            Assert.That(card.worldBound.xMin, Is.GreaterThanOrEqualTo(details.worldBound.xMin - 1), card.name);
                            Assert.That(card.worldBound.xMax, Is.LessThanOrEqualTo(details.worldBound.xMax + 1), card.name);
                        }
                        Assert.That(root.Q<DropdownField>("portableTarget").worldBound.width,
                            Is.GreaterThan(root.Q("portablePlatformCard").worldBound.width * 0.85f),
                            "Native HelpBox cards must stretch their controls, not center narrow intrinsic fields.");
                        Assert.That(root.Q("portableFooter").worldBound.yMax, Is.LessThanOrEqualTo(root.worldBound.yMax + 1));
                        if (size.x == 560)
                            Assert.That(privateBuild.worldBound.yMin, Is.GreaterThanOrEqualTo(shipped.worldBound.yMax - 1));
                    }
                }
                root.style.fontSize = StyleKeyword.Null;
                _provider.OnDeactivate();
            }
            _provider = new PortableUiSettingsProvider(_store, _scope, false);
            _provider.OnActivate("", _window.rootVisualElement);
        }

        [Test]
        public void RegisteredDefaultAppearsWithoutSavingAndCannotBeRemovedOrMarkedTestOnly()
        {
            string[] definitions = AssetDatabase.FindAssets("t:UIPluginDefinition", new[] { "Assets" });
            if (definitions.Length == 0) Assert.Ignore("A saved plugin definition is required.");
            string path = AssetDatabase.GUIDToAssetPath(definitions[0]);
            _provider.OnDeactivate();
            using (PortableUiPackageActions.RegisterDefaultPackage(path, "default.bundle", _folder))
            {
                _provider = new PortableUiSettingsProvider(_store, _scope);
                SessionState.SetString(_scope + ".selected", definitions[0]);
                _provider.OnActivate("", _window.rootVisualElement);
                VisualElement root = _window.rootVisualElement;
                Assert.That(root.Q("portableShippedDefault"), Is.Not.Null);
                Box shipped = root.Q<Box>("portableShippedDefault");
                Assert.That(shipped.ClassListContains(HelpBox.ussClassName), Is.True);
                Assert.That(shipped.Contains(root.Q<Button>("portableBuildDefault")), Is.True);
                Assert.That(shipped.Contains(root.Q<Label>("portableShippedPath")), Is.True);
                Assert.That(shipped.Contains(root.Q<TextField>("portableOutput")), Is.False,
                    "Private output fields must not appear to configure the application-owned shipped destination.");
                var details = root.Q<ScrollView>("portableDetails");
                Assert.That(details.contentContainer.IndexOf(root.Q("portablePlatformCard")),
                    Is.LessThan(details.contentContainer.IndexOf(root.Q("portableBuildCards"))));
                Assert.That(root.Q<Button>("portableRemove").enabledSelf, Is.False);
                Assert.That(root.Q<Toggle>("portableTestOnly").enabledSelf, Is.False);
                Assert.That(root.Q<Label>("portableShippedPath").text, Does.Contain("default.bundle"));
                Assert.That(root.Q<Label>("portableShippedPath").text, Does.Contain(UIPluginCatalog.CurrentTarget));
                root.Q<DropdownField>("portableTarget").value = "Android";
                Assert.That(root.Q<Label>("portableShippedPath").text, Does.Contain("Android"));
                Assert.That(root.Q<Button>("portableBuildDefault").enabledSelf, Is.False, "Retained optional draft must still block publication.");
                Submit(root.Q<Button>("portableRevert"));
                Assert.That(root.Q<Button>("portableApply").enabledSelf, Is.False, "Default discovery alone is not an edit.");
                Assert.That(root.Q<Button>("portableBuildDefault").enabledSelf, Is.True);
                Assert.That(File.Exists(_path), Is.False);
                _provider.OnDeactivate();
            }
            _provider = new PortableUiSettingsProvider(_store, _scope, false);
            _provider.OnActivate("", _window.rootVisualElement);
        }

        private static void Submit(VisualElement button)
        {
            Assert.That(button, Is.Not.Null);
            button.Focus();
            using (NavigationSubmitEvent submit = NavigationSubmitEvent.GetPooled()) button.SendEvent(submit);
        }
    }

    internal sealed class PortableUiSettingsHarnessWindow : EditorWindow { }
}
