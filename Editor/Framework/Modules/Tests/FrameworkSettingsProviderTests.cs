using System;
using System.Collections;
using System.Globalization;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace Com.Scheherazade.Common.Frameworks.Editor.Tests
{
    public sealed class FrameworkSettingsProviderTests
    {
        private FrameworkSettingsProvider _provider;
        private VisualElement _root;
        private string _saved;
        private NamedBuildTarget _target;
        private FrameworkSettingsLayoutWindow _window;

        [SetUp]
        public void SetUp()
        {
            _target = FrameworkModuleSettings.ActiveTarget;
            _saved = PlayerSettings.GetScriptingDefineSymbols(_target);
            _provider = (FrameworkSettingsProvider)FrameworkSettingsProvider.CreateSettingsProvider();
            _root = new VisualElement();
            // BaseField only dispatches value-change events when attached to a panel.
            _window = ScriptableObject.CreateInstance<FrameworkSettingsLayoutWindow>();
            _window.ShowUtility();
            _window.position = new Rect(50, 50, 900, 400);
            _window.rootVisualElement.Add(_root);
            _provider.OnActivate(string.Empty, _root);
        }

        [TearDown]
        public void TearDown()
        {
            _provider.OnDeactivate();
            _window.Close();
            Assert.That(PlayerSettings.GetScriptingDefineSymbols(_target), Is.EqualTo(_saved), "UI tests must never write live settings.");
        }

        private Toggle Toggle(string id) => _root.Q<Toggle>("framework-toggle-" + id);
        private Button Apply => _root.Q<Button>("framework-apply");
        private Button Discard => _root.Q<Button>("framework-discard");

        private void Invoke(string name) => typeof(FrameworkSettingsProvider)
            .GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(_provider, null);

        private void SetField(string name, object value) => typeof(FrameworkSettingsProvider)
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(_provider, value);

        private string Draft => (string)typeof(FrameworkSettingsProvider)
            .GetField("_draftDefines", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(_provider);

        [Test]
        public void GridIncludesEveryModule_ButEmptyConfigurationPagesAreAbsent()
        {
            Assert.That(_root.Query<Toggle>().ToList().Count, Is.EqualTo(FrameworkModuleSettings.Modules.Count));
            SettingsProvider[] pages = FrameworkSettingsProvider.CreateModulePages();
            foreach (FrameworkModuleDefinition module in FrameworkModuleSettings.Modules.Where(module => !module.HasSettingsProvider))
            {
                Assert.That(Toggle(module.Id), Is.Not.Null);
                Assert.That(pages.Any(page => page.settingsPath == module.SettingsPath), Is.False, module.Id);
            }
        }

        [Test]
        public void ActionButtonsStayOutsideTheScrollingGrid()
        {
            var scroll = _root.Q<ScrollView>("framework-scroll");
            Assert.That(scroll.Contains(_root.Q("framework-grid")), Is.True);
            Assert.That(scroll.Contains(Apply), Is.False);
            Assert.That(scroll.Contains(Discard), Is.False);
            Assert.That(Apply.focusable && Discard.focusable, Is.True);
            Assert.That(Apply.enabledSelf || Discard.enabledSelf, Is.False);
        }

        [Test]
        public void EveryModuleHasANativeCard_WithItsLabeledToggleAndStatus()
        {
            Assert.That(_root.Query<Box>().ToList().Count, Is.EqualTo(FrameworkModuleSettings.Modules.Count));
            foreach (FrameworkModuleDefinition module in FrameworkModuleSettings.Modules)
            {
                Box card = _root.Q<Box>("framework-card-" + module.Id);
                Assert.That(card, Is.Not.Null, module.Id);
                Assert.That(card.Contains(Toggle(module.Id)), Is.True);
                Assert.That(Toggle(module.Id).text, Is.EqualTo(module.DisplayName));
                Assert.That(card.Q<Label>("framework-module-state-" + module.Id), Is.Not.Null);
                Assert.That(card.style.borderTopLeftRadius.value.value, Is.Zero);
                Assert.That(card.style.minHeight.value.value, Is.GreaterThan(0));
            }
        }

        [Test]
        public void CardRequirementsAreVisible_NotOnlyInTooltips()
        {
            foreach (FrameworkModuleDefinition module in FrameworkModuleSettings.Modules)
            {
                Label requirements = _root.Q<Label>("framework-requirements-" + module.Id);
                if (module.Dependencies.Count == 0)
                {
                    Assert.That(requirements, Is.Null);
                    continue;
                }
                Assert.That(requirements, Is.Not.Null);
                foreach (string dependency in module.Dependencies)
                {
                    Assert.That(requirements.text, Does.Contain(FrameworkModuleSettings.Find(dependency).DisplayName));
                }
            }
        }

        [Test]
        public void MultipleTogglesAreOnlyADraft_DiscardRestoresAllOfThem()
        {
            bool sound = Toggle("SOUND").value;
            bool grid = Toggle("GRID_SYSTEM").value;
            Toggle("SOUND").value = !sound;
            Toggle("GRID_SYSTEM").value = !grid;
            Assert.That(Apply.enabledSelf && Discard.enabledSelf, Is.True);
            Assert.That(PlayerSettings.GetScriptingDefineSymbols(_target), Is.EqualTo(_saved));
            Invoke("DiscardDraft");
            Assert.That(Toggle("SOUND").value, Is.EqualTo(sound));
            Assert.That(Toggle("GRID_SYSTEM").value, Is.EqualTo(grid));
            Assert.That(Apply.enabledSelf || Discard.enabledSelf, Is.False);
        }

        [Test]
        public void DependencyPreviewMatchesTheSharedPolicy()
        {
            Toggle("GRID_SYSTEM").value = false;
            Assert.That(Toggle("SAND_ENGINE").value, Is.False);
            Toggle("SAND_ENGINE").value = true;
            Assert.That(Toggle("GRID_SYSTEM").value, Is.True);
            Assert.That(Toggle("SAND_ENGINE").value, Is.True);
            Assert.That(FrameworkModuleSettings.ParseDefines(Draft).Contains(
                FrameworkModuleSettings.Find("GRID_SYSTEM").DisableSymbol), Is.False);
        }

        [Test]
        public void RevertingAToggleClearsDirtyStateWithoutApplying()
        {
            bool original = Toggle("SOUND").value;
            Toggle("SOUND").value = !original;
            Toggle("SOUND").value = original;
            Assert.That(Apply.enabledSelf || Discard.enabledSelf, Is.False);
            Assert.That(FrameworkModuleSettings.ParseDefines(Draft), Is.EquivalentTo(FrameworkModuleSettings.ParseDefines(_saved)));
        }

        [Test]
        public void EscapeRetainsTheDraft_AndNativeSubmitDiscardsWithoutWriting()
        {
            bool original = Toggle("SOUND").value;
            Toggle("SOUND").value = !original;
            string draft = Draft;
            Apply.Focus();
            using (KeyDownEvent escape = KeyDownEvent.GetPooled('\0', KeyCode.Escape, EventModifiers.None))
            {
                Apply.SendEvent(escape);
            }
            Assert.That(Draft, Is.EqualTo(draft));
            Discard.Focus();
            using (NavigationSubmitEvent submit = NavigationSubmitEvent.GetPooled())
            {
                Discard.SendEvent(submit);
            }
            Assert.That(Toggle("SOUND").value, Is.EqualTo(original));
            Assert.That(Apply.enabledSelf || Discard.enabledSelf, Is.False);
        }

        [Test]
        public void PageSwitchRetainsDraft_AndDetachedControlsCannotEditIt()
        {
            Toggle old = Toggle("SOUND");
            bool original = old.value;
            old.value = !original;
            _provider.OnDeactivate();
            _provider.OnActivate(string.Empty, _root);
            Assert.That(Toggle("SOUND").value, Is.EqualTo(!original));
            Assert.That(Apply.enabledSelf, Is.True);
            old.value = original;
            Assert.That(Toggle("SOUND").value, Is.EqualTo(!original));
            Assert.That(Apply.enabledSelf, Is.True);
        }

        [Test]
        public void StaleBasePreservesDraftAndBlocksApply_UntilDiscard()
        {
            Toggle("SOUND").value = !Toggle("SOUND").value;
            string draft = Draft;
            SetField("_expectedDefines", _saved + ";FRAMEWORK_TEST_STALE_EXPECTATION");
            Invoke("RefreshState");
            Assert.That(Apply.enabledSelf, Is.False);
            Assert.That(Discard.enabledSelf, Is.True);
            Assert.That(_root.Q("framework-grid").enabledSelf, Is.False);
            Assert.That(Draft, Is.EqualTo(draft));
            Invoke("ApplyDraft");
            Assert.That(Draft, Is.EqualTo(draft));
            Invoke("DiscardDraft");
            Assert.That(_root.Q("framework-grid").enabledSelf, Is.True);
            Assert.That(Apply.enabledSelf, Is.False);
        }

        [Test]
        public void StaleTargetBlocksTheDraftWithoutSwitchingTheRealTarget()
        {
            Toggle("SOUND").value = !Toggle("SOUND").value;
            SetField("_target", NamedBuildTarget.Unknown);
            Invoke("RefreshState");
            Assert.That(Apply.enabledSelf, Is.False);
            Assert.That(Discard.enabledSelf, Is.True);
            Invoke("DiscardDraft");
            Assert.That(FrameworkModuleSettings.ActiveTarget, Is.EqualTo(_target));
            Assert.That(Apply.enabledSelf, Is.False);
        }

        [Test]
        public void ApplyFailureRetainsTheDraftAndShowsAnError()
        {
            Toggle("SOUND").value = !Toggle("SOUND").value;
            string draft = Draft + ";FRAMEWORK_TEST_UNRELATED_CHANGE";
            SetField("_draftDefines", draft);
            Invoke("ApplyDraft");
            Assert.That(Draft, Is.EqualTo(draft));
            Assert.That(_root.Q<HelpBox>("framework-notice").messageType, Is.EqualTo(HelpBoxMessageType.Error));
            Assert.That(Discard.enabledSelf, Is.True);
        }

        [Test]
        public void VietnameseActionsHaveMatchingVisibleLabels()
        {
            CultureInfo original = CultureInfo.CurrentUICulture;
            try
            {
                CultureInfo.CurrentUICulture = new CultureInfo("vi-VN");
                _provider.OnDeactivate();
                _provider.OnActivate(string.Empty, _root);
                Assert.That(Apply.text, Is.EqualTo("Áp dụng"));
                Assert.That(Discard.text, Is.EqualTo("Bỏ thay đổi"));
                Assert.That(_root.Q<Label>("framework-state").text, Does.StartWith("Nền tảng: "));
            }
            finally { CultureInfo.CurrentUICulture = original; }
        }

        [UnityTest]
        public IEnumerator GridReflowsAndScrolls_WithoutMovingTheActionRow()
        {
            yield return null;
            yield return null;
            VisualElement first = _root.Q("framework-cell-" + FrameworkModuleSettings.Modules[0].Id);
            VisualElement second = _root.Q("framework-cell-" + FrameworkModuleSettings.Modules[1].Id);
            Assert.That(Mathf.Abs(first.worldBound.y - second.worldBound.y), Is.LessThan(1), "Wide panels should use multiple columns.");
            Box firstCard = first.Q<Box>();
            Box secondCard = second.Q<Box>();
            Assert.That(firstCard.worldBound.xMax, Is.LessThan(secondCard.worldBound.xMin), "Cards need visible gutters.");
            Assert.That(firstCard.resolvedStyle.backgroundColor.a, Is.GreaterThan(0), "Cards need a native themed surface, not a bare cell.");
            Assert.That(firstCard.resolvedStyle.borderTopWidth, Is.GreaterThan(0));
            Assert.That(firstCard.resolvedStyle.borderTopColor.a, Is.GreaterThan(0), "Card boundaries must remain visible in the host theme.");

            _window.position = new Rect(50, 50, 280, 300);
            yield return null;
            yield return null;
            Assert.That(second.worldBound.y, Is.GreaterThan(first.worldBound.y), "Narrow panels should wrap to one column.");
            var scroll = _root.Q<ScrollView>("framework-scroll");
            float actionTop = Apply.worldBound.y;
            Assert.That(scroll.verticalScroller.highValue, Is.GreaterThan(0));
            scroll.scrollOffset = new Vector2(0, scroll.verticalScroller.highValue);
            yield return null;
            Assert.That(Apply.worldBound.y, Is.EqualTo(actionTop).Within(1));
            Assert.That(Apply.worldBound.yMax, Is.LessThanOrEqualTo(scroll.worldBound.yMin));
            Assert.That(first.worldBound.xMin, Is.GreaterThanOrEqualTo(scroll.worldBound.xMin));
            Assert.That(first.worldBound.xMax, Is.LessThanOrEqualTo(scroll.worldBound.xMax + 1));
            float savedOffset = scroll.scrollOffset.y;
            _provider.OnDeactivate();
            _provider.OnActivate(string.Empty, _root);
            yield return null;
            yield return null;
            yield return null;
            Assert.That(_root.Q<ScrollView>("framework-scroll").scrollOffset.y, Is.EqualTo(savedOffset).Within(1),
                "Switching settings pages should preserve the scroll position after layout.");
        }
    }

    internal sealed class FrameworkSettingsLayoutWindow : EditorWindow { }
}
