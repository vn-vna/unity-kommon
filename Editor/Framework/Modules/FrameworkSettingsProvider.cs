using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;
using UnityEngine.UIElements;

namespace Com.Scheherazade.Common.Frameworks.Editor
{
    public sealed class FrameworkSettingsProvider : SettingsProvider
    {
        private static readonly HashSet<string> LoadedAssemblies = new HashSet<string>(
            AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetName().Name), StringComparer.Ordinal
        );

        private NamedBuildTarget _target;
        private string _expectedDefines;
        private string _draftDefines;
        private string _error;
        private Vector2 _scrollOffset;
        private VisualElement _root;
        private VisualElement _grid;
        private ScrollView _scroll;
        private Button _apply;
        private Button _discard;
        private Label _state;
        private Label _changes;
        private HelpBox _notice;
        private IVisualElementScheduledItem _refresh;
        private int _activation;
        private readonly Dictionary<string, Toggle> _toggles = new Dictionary<string, Toggle>();
        private readonly Dictionary<string, Label> _states = new Dictionary<string, Label>();

        private bool IsDirty => _expectedDefines != null && !FrameworkModuleSettings.ParseDefines(_expectedDefines)
            .SetEquals(FrameworkModuleSettings.ParseDefines(_draftDefines));

        private static bool IsBusy => EditorApplication.isCompiling || EditorApplication.isUpdating
            || EditorApplication.isPlayingOrWillChangePlaymode;

        private FrameworkSettingsProvider() : base("Project/Framework", SettingsScope.Project)
        {
            keywords = new HashSet<string>(new[] { "framework", "module", "enable", "disable", "define", "compile", "Scheherazade" });
        }

        [SettingsProvider]
        public static SettingsProvider CreateSettingsProvider() => new FrameworkSettingsProvider();

        public static bool IsCompiled(FrameworkModuleDefinition module) => LoadedAssemblies.Contains(module.RuntimeAssembly);

        public static string DisabledMessage(FrameworkModuleDefinition module) => module.DisplayName.ToUpperInvariant() + " IS DISABLED";

        [SettingsProviderGroup]
        public static SettingsProvider[] CreateModulePages()
        {
            return FrameworkModuleSettings.Modules
                .Where(module => module.HasSettingsProvider && !IsCompiled(module))
                .Select(CreateModulePage).ToArray();
        }

        private static SettingsProvider CreateModulePage(FrameworkModuleDefinition module)
        {
            return new SettingsProvider(module.SettingsPath, SettingsScope.Project)
            {
                label = module.DisplayName,
                keywords = new HashSet<string>(new[] { module.DisplayName, module.DisableSymbol, "framework", "disabled" }),
                guiHandler = _ =>
                {
                    EditorGUILayout.LabelField(DisabledMessage(module), EditorStyles.boldLabel);
                }
            };
        }

        public override void OnActivate(string searchContext, VisualElement rootElement)
        {
            _refresh?.Pause();
            int activation = ++_activation;
            _root = rootElement;
            _root.Clear();
            _root.style.flexGrow = 1;
            _root.style.minHeight = 0;
            _root.style.paddingLeft = 8;
            _root.style.paddingRight = 8;
            _toggles.Clear();
            _states.Clear();
            if (_expectedDefines == null || !IsDirty) ReadSavedState();

            var actions = new VisualElement { name = "framework-actions" };
            actions.style.flexDirection = FlexDirection.Row;
            actions.style.flexShrink = 0;
            _apply = new Button(() => { if (_root != null && _activation == activation) ApplyDraft(); })
            {
                name = "framework-apply", text = Text("Apply", "Áp dụng"),
                tooltip = Text("Save all staged module changes and recompile this target.", "Lưu mọi thay đổi module đang chờ và biên dịch lại nền tảng này.")
            };
            _discard = new Button(() => { if (_root != null && _activation == activation) DiscardDraft(); })
            {
                name = "framework-discard", text = Text("Discard", "Bỏ thay đổi"),
                tooltip = Text("Discard the draft and reload the active target's saved settings.", "Bỏ bản nháp và tải lại thiết lập đã lưu của nền tảng đang hoạt động.")
            };
            actions.Add(_apply);
            actions.Add(_discard);
            _root.Add(actions);
            _state = WrappedLabel("framework-state");
            _state.style.flexShrink = 0;
            _root.Add(_state);
            _notice = new HelpBox { name = "framework-notice" };
            _notice.style.flexShrink = 0;
            _root.Add(_notice);

            _scroll = new ScrollView(ScrollViewMode.Vertical) { name = "framework-scroll" };
            _scroll.style.flexGrow = 1;
            _scroll.style.minHeight = 0;
            _scroll.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            _root.Add(_scroll);
            _changes = WrappedLabel("framework-changes");
            _scroll.Add(_changes);
            _grid = new VisualElement { name = "framework-grid" };
            _grid.style.flexDirection = FlexDirection.Row;
            _grid.style.flexWrap = Wrap.Wrap;
            _grid.style.flexShrink = 0;
            _grid.style.paddingTop = 8;
            _scroll.Add(_grid);
            foreach (FrameworkModuleDefinition module in FrameworkModuleSettings.Modules)
            {
                AddModule(module, activation);
            }

            _scroll.Add(new HelpBox(Text(
                "Apply recompiles this target once, including dependent frameworks and game assemblies. Assets are retained; re-enable to restore code. Do not remove missing scripts or save affected scenes while modules are disabled. Changes do not use Unity Undo.",
                "Áp dụng sẽ biên dịch lại nền tảng này một lần, gồm framework và assembly trò chơi phụ thuộc. Tài nguyên được giữ lại; bật lại để khôi phục mã. Không xóa script bị thiếu hoặc lưu cảnh bị ảnh hưởng khi module đang tắt. Thay đổi không dùng Undo của Unity."
            ), HelpBoxMessageType.Info));
            var lifetime = WrappedLabel("framework-draft-lifetime");
            lifetime.text = Text(
                "Toggles are a local draft until Apply. Escape and changing pages do not apply it. Unapplied changes are not saved across script reloads or closing Project Settings.",
                "Các nút bật/tắt chỉ là bản nháp cho đến khi Áp dụng. Escape và đổi trang không áp dụng bản nháp. Thay đổi chưa áp dụng không được lưu qua lần tải lại script hoặc đóng Project Settings."
            );
            _scroll.Add(lifetime);
            ScrollView scroll = _scroll;
            Vector2 savedOffset = _scrollOffset;
            scroll.contentContainer.RegisterCallbackOnce<GeometryChangedEvent>(_ =>
            {
                // Scroller ranges are zero until layout; restoring earlier clamps the saved offset away.
                scroll.schedule.Execute(() =>
                {
                    if (_root != null && _activation == activation) scroll.scrollOffset = savedOffset;
                });
            });
            RefreshState();
            _refresh = _root.schedule.Execute(RefreshState).Every(250);
        }

        public override void OnDeactivate()
        {
            _activation++;
            _refresh?.Pause();
            _refresh = null;
            if (_scroll != null) _scrollOffset = _scroll.scrollOffset;
            _root = null;
        }

        private void AddModule(FrameworkModuleDefinition module, int activation)
        {
            var cell = new VisualElement { name = "framework-cell-" + module.Id };
            cell.style.flexBasis = 240;
            cell.style.flexGrow = 1;
            cell.style.flexShrink = 1;
            cell.style.minWidth = 0;
            cell.style.maxWidth = Length.Percent(100);
            cell.style.paddingRight = 8;
            cell.style.paddingBottom = 8;
            var card = new Box { name = "framework-card-" + module.Id };
            card.AddToClassList(HelpBox.ussClassName);
            card.style.flexDirection = FlexDirection.Column;
            card.style.flexGrow = 1;
            card.style.minHeight = 112;
            card.style.paddingLeft = 12;
            card.style.paddingRight = 12;
            card.style.paddingTop = 12;
            card.style.paddingBottom = 12;
            card.style.borderTopLeftRadius = 0;
            card.style.borderTopRightRadius = 0;
            card.style.borderBottomLeftRadius = 0;
            card.style.borderBottomRightRadius = 0;
            string tooltip = module.DisableSymbol;
            if (module.Dependencies.Count != 0)
            {
                tooltip += "\n" + Text("Requires: ", "Yêu cầu: ")
                    + string.Join(", ", module.Dependencies.Select(id => FrameworkModuleSettings.Find(id).DisplayName));
            }

            var toggle = new Toggle { name = "framework-toggle-" + module.Id, text = module.DisplayName, tooltip = tooltip };
            toggle.Query<Label>().ForEach(label =>
            {
                label.style.whiteSpace = WhiteSpace.Normal;
                label.style.minWidth = 0;
                label.style.flexShrink = 1;
                label.style.unityFontStyleAndWeight = FontStyle.Bold;
            });
            toggle.RegisterValueChangedCallback(change =>
            {
                if (_root == null || _activation != activation) return;
                if (!IsBusy && !IsStale())
                {
                    _draftDefines = FrameworkModuleSettings.ChangeDefines(_draftDefines, module.Id, change.newValue);
                    _error = null;
                }
                RefreshState();
            });
            var state = WrappedLabel("framework-module-state-" + module.Id);
            state.style.marginTop = 8;
            card.Add(toggle);
            card.Add(state);
            if (module.Dependencies.Count != 0)
            {
                var requirements = WrappedLabel("framework-requirements-" + module.Id);
                requirements.text = Text("Requires: ", "Yêu cầu: ")
                    + string.Join(", ", module.Dependencies.Select(id => FrameworkModuleSettings.Find(id).DisplayName));
                requirements.style.marginTop = 4;
                card.Add(requirements);
            }
            cell.Add(card);
            _toggles.Add(module.Id, toggle);
            _states.Add(module.Id, state);
            _grid.Add(cell);
        }

        private void ApplyDraft()
        {
            try
            {
                FrameworkModuleSettings.ApplyChanges(_draftDefines, _target, _expectedDefines);
                ReadSavedState();
                _error = null;
            }
            catch (Exception exception)
            {
                _error = Text("Framework change could not be completed. Review the target and Console. ",
                    "Không thể hoàn tất thay đổi framework. Kiểm tra nền tảng và Console. ") + exception.Message;
            }
            RefreshState();
        }

        private void DiscardDraft()
        {
            ReadSavedState();
            _error = null;
            RefreshState();
        }

        private void ReadSavedState()
        {
            _target = FrameworkModuleSettings.ActiveTarget;
            _expectedDefines = PlayerSettings.GetScriptingDefineSymbols(_target);
            _draftDefines = _expectedDefines;
        }

        private bool IsStale()
        {
            return !_target.Equals(FrameworkModuleSettings.ActiveTarget)
                || !FrameworkModuleSettings.ParseDefines(_expectedDefines).SetEquals(FrameworkModuleSettings.ParseDefines(
                    PlayerSettings.GetScriptingDefineSymbols(_target)));
        }

        private void RefreshState()
        {
            if (_root == null) return;
            if (!IsDirty) ReadSavedState();
            bool stale = IsStale();
            bool busy = IsBusy;
            _apply.SetEnabled(IsDirty && !stale && !busy);
            _discard.SetEnabled(IsDirty || stale || !string.IsNullOrEmpty(_error));
            _grid.SetEnabled(!stale && !busy);
            _state.text = Text("Target: ", "Nền tảng: ") + _target.TargetName + " — "
                + (IsDirty ? Text("Unapplied changes", "Thay đổi chưa áp dụng") : Text("No unapplied changes", "Không có thay đổi chưa áp dụng"));

            string message = _error;
            if (stale)
            {
                message = Text("The target or saved scripting definitions changed. Your draft is retained. Discard to reload the active target before editing again.",
                    "Nền tảng hoặc định nghĩa script đã lưu đã thay đổi. Bản nháp được giữ lại. Bỏ thay đổi để tải lại nền tảng đang hoạt động trước khi sửa tiếp.");
            }
            else if (busy && string.IsNullOrEmpty(message))
            {
                message = Text("Wait for compilation/import to finish and exit Play Mode to apply changes.",
                    "Chờ biên dịch/nhập tài nguyên hoàn tất và thoát Play Mode để áp dụng thay đổi.");
            }
            _notice.text = message ?? string.Empty;
            _notice.messageType = !string.IsNullOrEmpty(_error) && !stale ? HelpBoxMessageType.Error : HelpBoxMessageType.Warning;
            _notice.style.display = string.IsNullOrEmpty(message) ? DisplayStyle.None : DisplayStyle.Flex;

            HashSet<string> draft = FrameworkModuleSettings.ParseDefines(_draftDefines);
            HashSet<string> saved = FrameworkModuleSettings.ParseDefines(_expectedDefines);
            foreach (FrameworkModuleDefinition module in FrameworkModuleSettings.Modules)
            {
                bool enabled = FrameworkModuleSettings.IsEnabled(module, draft);
                bool savedEnabled = FrameworkModuleSettings.IsEnabled(module, saved);
                bool preferenceChanged = draft.Contains(module.DisableSymbol) != saved.Contains(module.DisableSymbol);
                _toggles[module.Id].SetValueWithoutNotify(enabled);
                _states[module.Id].text = enabled != savedEnabled || preferenceChanged
                    ? Text("Draft: ", "Bản nháp: ") + (enabled ? Text("enabled", "bật") : Text("disabled", "tắt"))
                    : savedEnabled != IsCompiled(module)
                        ? Text("Saved; awaiting compilation / check Console", "Đã lưu; chờ biên dịch / xem Console")
                        : IsCompiled(module) ? Text("Compiled", "Đã biên dịch") : Text("Excluded", "Đã loại trừ");
            }
            string affected = string.Join(", ", FrameworkModuleSettings.GetAffected(_expectedDefines, _draftDefines).Select(module => module.DisplayName));
            _changes.text = affected.Length != 0
                ? Text("Compilation changes on Apply: ", "Thay đổi biên dịch khi Áp dụng: ") + affected
                : IsDirty ? Text("Module preferences changed; effective compilation is unchanged.", "Tùy chọn module thay đổi; kết quả biên dịch không đổi.")
                    : Text("Stage module switches below, then Apply once.", "Chọn trạng thái module bên dưới, rồi Áp dụng một lần.");
        }

        private static Label WrappedLabel(string name)
        {
            var label = new Label { name = name };
            label.style.whiteSpace = WhiteSpace.Normal;
            label.style.flexShrink = 0;
            return label;
        }

        private static string Text(string english, string vietnamese)
            => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "vi" ? vietnamese : english;
    }
}
