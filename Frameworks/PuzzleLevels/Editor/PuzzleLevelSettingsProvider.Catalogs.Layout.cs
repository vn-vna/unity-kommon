using System;
using System.Collections.Generic;
using System.Linq;
using Com.Scheherazade.Common.Editor.Toolkit;
using Com.Scheherazade.Common.Frameworks.PuzzleLevels.Editor.Catalogs;
using UnityEditor;
using UnityEngine;

namespace Com.Scheherazade.Common.Frameworks.PuzzleLevels.Editor
{
    public partial class PuzzleLevelSettingsProvider
    {
        private float _catalogViewportWidth;
        private bool _catalogSidebarVisible;
        private bool _catalogStyleSkin;
        private GUIStyle _catalogSidebarEntry;
        private GUIStyle _catalogSelectedSidebarEntry;
        private GUIStyle _catalogCatalogEntry;
        private GUIStyle _catalogSelectedCatalogEntry;
        private GUIStyle _catalogCardTitle;
        private Vector2 _catalogSidebarScroll;
        private bool _catalogRevealSelection;
        private float _catalogListViewportHeight = 160;
        private string _catalogSearch = "";
        private string _catalogPendingFocus;
        private bool _catalogShowIdentity;
        private float _catalogContentWidth = 600;
        private float CatalogContentWidth => _catalogContentWidth;

        private void EnsureCatalogLayoutStyles()
        {
            if (_catalogSidebarEntry != null && _catalogStyleSkin == EditorGUIUtility.isProSkin) return;
            _catalogStyleSkin = EditorGUIUtility.isProSkin;
            Color text = EditorStyles.label.normal.textColor;
            _catalogSidebarEntry = EditorGuiStyles.CreateSidebarEntryStyle(EditorGUIUtility.singleLineHeight + 10, text, text);
            _catalogSidebarEntry.font = EditorStyles.label.font;
            _catalogSidebarEntry.fontSize = EditorStyles.label.fontSize;
            _catalogSidebarEntry.focused = EditorStyles.miniButton.focused;
            _catalogSidebarEntry.onFocused = EditorStyles.miniButton.onFocused;
            _catalogSelectedSidebarEntry = new GUIStyle(_catalogSidebarEntry) { fontStyle = FontStyle.Bold };
            _catalogCatalogEntry = new GUIStyle(_catalogSidebarEntry) { fixedHeight = EditorGUIUtility.singleLineHeight * 2 + 8 };
            _catalogSelectedCatalogEntry = new GUIStyle(_catalogCatalogEntry) { fontStyle = FontStyle.Bold };
            _catalogCardTitle = new GUIStyle(EditorStyles.boldLabel) { wordWrap = true };
            _catalogPluginTitle = new GUIStyle(EditorStyles.foldout) { fontStyle = FontStyle.Bold, wordWrap = true };
            _catalogFileEntry = new GUIStyle(EditorStyles.miniButton) { wordWrap = true };
        }

        private void DrawCatalogWorkspace(PuzzleLevelCatalogDraft draft)
        {
            PrepareCatalogPipelineInput();
            Rect marker = GUILayoutUtility.GetRect(0, 0, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint && Math.Abs(marker.width - _catalogViewportWidth) > 1)
            {
                _catalogViewportWidth = marker.width;
                Repaint();
            }
            if (Event.current.type == EventType.Layout)
            {
                float width = _catalogViewportWidth > 0 ? _catalogViewportWidth : EditorGUIUtility.currentViewWidth;
                _catalogSidebarVisible = CatalogSettingsNavigation.ShowsSidebar(width);
                _catalogContentWidth = width - (_catalogSidebarVisible ? CatalogSettingsNavigation.SidebarWidth : 0) - 32;
            }

            using (new EditorGUILayout.HorizontalScope(GUILayout.ExpandHeight(true)))
            {
                if (_catalogSidebarVisible) DrawCatalogSidebar(draft);
                using (new EditorGUILayout.VerticalScope(GUILayout.ExpandWidth(true), GUILayout.MinWidth(0)))
                {
                    if (!_catalogSidebarVisible) DrawCompactCatalogNavigation(draft);
                    DrawCatalogStageJump(draft);
                    CatalogNavigation.PipelineScroll = EditorGUILayout.BeginScrollView(CatalogNavigation.PipelineScroll, GUILayout.ExpandHeight(true));
                    try
                    {
                        if (Event.current.type == EventType.Repaint) _catalogPluginBounds.Clear();
                        DrawCatalogContent(draft);
                        HandleCatalogPipelineDrag(draft);
                    }
                    finally { EditorGUILayout.EndScrollView(); }
                    if (Event.current.type == EventType.Repaint) _catalogPipelineViewport = GUILayoutUtility.GetLastRect();
                    ScrollCatalogPipelineDrag();
                    if (draft.catalogs.Any(catalog => catalog?.id == _catalogSelection)) DrawCatalogResultsDock();
                }
            }
            if (Event.current.type == EventType.Repaint && !string.IsNullOrEmpty(_catalogPendingFocus))
            {
                GUI.FocusControl(_catalogPendingFocus);
                _catalogPendingFocus = null;
            }
        }

        private void DrawCatalogSidebar(PuzzleLevelCatalogDraft draft)
        {
            using (new EditorGUILayout.VerticalScope(EditorGuiStyles.Card, GUILayout.Width(CatalogSettingsNavigation.SidebarWidth), GUILayout.ExpandHeight(true)))
            {
                EditorGUILayout.LabelField(Text("CATALOGS", "CATALOG"), EditorStyles.miniBoldLabel);
                GUI.SetNextControlName("CatalogSearch");
                _catalogSearch = EditorGUILayout.TextField(new GUIContent("", Text("Filter catalogs", "Lọc catalog")), _catalogSearch, EditorStyles.toolbarSearchField);
                PuzzleLevelCatalog[] visible = draft.catalogs.Where(catalog => catalog != null && (string.IsNullOrWhiteSpace(_catalogSearch)
                    || (catalog.name ?? "").IndexOf(_catalogSearch.Trim(), StringComparison.OrdinalIgnoreCase) >= 0
                    || (catalog.branch ?? "").IndexOf(_catalogSearch.Trim(), StringComparison.OrdinalIgnoreCase) >= 0)).ToArray();
                _catalogSidebarScroll = EditorGUILayout.BeginScrollView(_catalogSidebarScroll, GUILayout.ExpandHeight(true));
                try
                {
                    foreach (PuzzleLevelCatalog catalog in visible)
                    {
                        bool selected = catalog.id == _catalogSelection;
                        string subtitle = catalog.branch + " · " + (catalog.enabled ? Text("Enabled", "Bật") : Text("Disabled", "Tắt"))
                            + (_catalogChangedIds.Contains(catalog.id) ? " *" : "");
                        string label = (selected ? "› " : "") + catalog.name + "\n" + subtitle;
                        if (DrawCatalogNavigationRow("CatalogRow-" + catalog.id, label, selected, true))
                        {
                            NavigateCatalog(catalog.id);
                            GUIUtility.ExitGUI();
                        }
                    }
                    if (visible.Length == 0) EditorGUILayout.LabelField(Text("No matching catalogs", "Không có catalog phù hợp"), EditorStyles.wordWrappedMiniLabel);
                }
                finally { EditorGUILayout.EndScrollView(); }
                if (Event.current.type == EventType.Repaint) _catalogListViewportHeight = GUILayoutUtility.GetLastRect().height;
                HandleCatalogNavigationKeys(visible);
                using (new EditorGUI.DisabledScope(CatalogBusy || draft.catalogs.Count >= CatalogPipeline.MaximumCatalogs))
                    if (GUILayout.Button(Text("Add catalog…", "Thêm catalog…"), GUILayout.Height(EditorGUIUtility.singleLineHeight + 6))) ShowCatalogTemplateMenu();
            }
        }

        private bool DrawCatalogNavigationRow(string controlName, string label, bool selected, bool catalog)
        {
            GUIStyle style = catalog ? selected ? _catalogSelectedCatalogEntry : _catalogCatalogEntry
                : selected ? _catalogSelectedSidebarEntry : _catalogSidebarEntry;
            Rect rect = GUILayoutUtility.GetRect(new GUIContent(label), style, GUILayout.ExpandWidth(true));
            if (catalog && selected && _catalogRevealSelection && Event.current.type == EventType.Repaint)
            {
                _catalogSidebarScroll.y = CatalogSettingsPresentation.RevealScroll(_catalogSidebarScroll.y, _catalogListViewportHeight, rect.y, rect.height);
                _catalogRevealSelection = false;
                Repaint();
            }
            if (selected && Event.current.type == EventType.Repaint)
                EditorGUI.DrawRect(new Rect(rect.x, rect.y, 3, rect.height), EditorWorkbenchTokens.Selection);
            GUI.SetNextControlName(controlName);
            return GUI.Toggle(rect, selected, new GUIContent(label, label.Replace('\n', ' ')), style) && !selected;
        }

        private void HandleCatalogNavigationKeys(IReadOnlyList<PuzzleLevelCatalog> visible)
        {
            Event input = Event.current;
            if (input.type != EventType.KeyDown || (input.keyCode != KeyCode.UpArrow && input.keyCode != KeyCode.DownArrow
                && input.keyCode != KeyCode.Home && input.keyCode != KeyCode.End)) return;
            string focus = GUI.GetNameOfFocusedControl();
            bool catalogs = focus.StartsWith("CatalogRow-", StringComparison.Ordinal);
            bool sections = focus.StartsWith("CatalogSection-", StringComparison.Ordinal);
            if (!catalogs && !sections) return; // Do not steal arrows/Home/End from text fields.
            int count = catalogs ? visible.Count : Enum.GetValues(typeof(CatalogSettingsSection)).Length;
            if (count == 0) return;
            int index = catalogs ? visible.ToList().FindIndex(catalog => "CatalogRow-" + catalog.id == focus) : (int)CatalogNavigation.Section;
            if (sections && int.TryParse(focus.Substring("CatalogSection-".Length), out int focusedSection)) index = focusedSection;
            int next = input.keyCode == KeyCode.Home ? 0 : input.keyCode == KeyCode.End ? count - 1
                : Mathf.Clamp(index + (input.keyCode == KeyCode.DownArrow ? 1 : -1), 0, count - 1);
            if (catalogs) NavigateCatalog(visible[next].id); else NavigateCatalogSection((CatalogSettingsSection)next);
            input.Use();
            GUIUtility.ExitGUI();
        }

        private void DrawCompactCatalogNavigation(PuzzleLevelCatalogDraft draft)
        {
            using (new EditorGUILayout.VerticalScope(EditorGuiStyles.Card))
            {
                if (draft.catalogs.Count > 0)
                {
                    int selected = draft.catalogs.FindIndex(catalog => catalog?.id == _catalogSelection);
                    GUI.SetNextControlName("CatalogCompactTarget");
                    int next = EditorGUILayout.Popup(Text("Catalog", "Catalog"), selected, draft.catalogs.Select(catalog => catalog == null ? "—"
                        : catalog.name + " · " + catalog.branch + (catalog.enabled ? "" : Text(" [disabled]", " [đã tắt]")) + (_catalogChangedIds.Contains(catalog.id) ? " *" : "")).ToArray());
                    if (next != selected && next >= 0) { NavigateCatalog(draft.catalogs[next].id); GUIUtility.ExitGUI(); }
                }
                using (new EditorGUI.DisabledScope(CatalogBusy || draft.catalogs.Count >= CatalogPipeline.MaximumCatalogs))
                    if (GUILayout.Button(Text("Add catalog…", "Thêm catalog…"))) ShowCatalogTemplateMenu();
            }
        }

        private void DrawCatalogContent(PuzzleLevelCatalogDraft draft)
        {
            if (JsonUtility.ToJson(PuzzleLevelCatalogSettings.instance) != CatalogSettingsDraftStore.Base)
                EditorGUILayout.HelpBox(Text("Saved settings changed externally. Revert and review before Apply/Publish.",
                    "Cấu hình đã lưu thay đổi bên ngoài. Khôi phục và kiểm tra trước khi Áp dụng/Xuất bản."), MessageType.Warning);
            int selected = draft.catalogs.FindIndex(catalog => catalog?.id == _catalogSelection);
            if (selected < 0)
            {
                using (new EditorGUILayout.VerticalScope(EditorGuiStyles.Card))
                {
                    EditorGuiLayout.DrawSectionHeader(Text("No catalogs yet", "Chưa có catalog"));
                    EditorGUILayout.LabelField(Text("Add a catalog to configure its pipeline. An empty collection is valid and produces no files or uploads.",
                        "Thêm catalog để cấu hình pipeline. Danh sách rỗng hợp lệ, không tạo tệp hay tải lên."), EditorStyles.wordWrappedLabel);
                }
                return;
            }
            PuzzleLevelCatalog catalog = draft.catalogs[selected];
            using (new EditorGUILayout.VerticalScope(EditorGuiStyles.Card))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    CatalogNavigation.ConfigurationExpanded = EditorGUILayout.Foldout(CatalogNavigation.ConfigurationExpanded, catalog.name, true, _catalogPluginTitle);
                    GUILayout.Label(_catalogChangedIds.Contains(catalog.id) ? Text("UNAPPLIED", "CHƯA ÁP DỤNG") : Text("UNCHANGED", "KHÔNG ĐỔI"), EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
                }
                EditorGUILayout.LabelField(catalog.branch + " · " + (catalog.enabled ? Text("Enabled", "Bật") : Text("Disabled", "Tắt")), EditorStyles.miniLabel);
            }
            GUILayout.Space(6);
            SerializedProperty property = _catalogSerialized.FindProperty("catalogs").GetArrayElementAtIndex(selected);
            if (CatalogNavigation.ConfigurationExpanded) DrawCatalogOverview(catalog, property, selected);
            RevealCatalogSection(CatalogSettingsSection.Overview, GUILayoutUtility.GetLastRect());
            for (int stageIndex = 0; stageIndex < StageProperties.Length; stageIndex++)
            {
                if (stageIndex > 0) DrawCatalogPipelineConnector();
                DrawCatalogStage(catalog, property, (CatalogStage)stageIndex);
            }
            HandleCatalogPluginKeys(catalog);
        }

        private void DrawCatalogOverview(PuzzleLevelCatalog catalog, SerializedProperty property, int index)
        {
            using (new EditorGUILayout.VerticalScope(EditorGuiStyles.Card))
            {
                EditorGuiLayout.DrawSectionHeader(Text("Catalog configuration", "Cấu hình catalog"));
                using (new EditorGUI.DisabledScope(CatalogBusy))
                {
                    EditorGUI.BeginChangeCheck();
                    EditorGUILayout.PropertyField(property.FindPropertyRelative("name"), new GUIContent(Text("Name", "Tên")));
                    EditorGUILayout.PropertyField(property.FindPropertyRelative("branch"), new GUIContent(Text("Branch", "Nhánh")));
                    EditorGUILayout.PropertyField(property.FindPropertyRelative("enabled"), new GUIContent(Text("Enabled", "Bật")));
                    if (EditorGUI.EndChangeCheck()) ApplyCatalogFieldChanges();
                    _catalogShowIdentity = EditorGUILayout.Foldout(_catalogShowIdentity, Text("Stable identity", "Định danh cố định"), true);
                    if (_catalogShowIdentity) EditorGUILayout.SelectableLabel(catalog.id, EditorStyles.miniLabel, GUILayout.Height(EditorGUIUtility.singleLineHeight));
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        if (GUILayout.Button(Text("Duplicate catalog", "Nhân bản catalog"))) { DuplicateCatalog(index); GUIUtility.ExitGUI(); }
                        if (GUILayout.Button(Text("Remove catalog", "Xóa catalog")))
                        { EditCatalogDraft(() => CatalogSettingsDraftStore.Draft.catalogs.RemoveAt(index), "Remove Catalog"); GUIUtility.ExitGUI(); }
                    }
                }
            }
        }

        private void DrawCatalogPluginCard(PuzzleLevelCatalog catalog, CatalogStage stage, List<CatalogPluginEntry> entries, int index, SerializedProperty property)
        {
            DrawCatalogPipelinePlugin(catalog, stage, entries, index, property);
        }

        private void ApplyCatalogFieldChanges()
        {
            _catalogSerialized.ApplyModifiedProperties();
            CatalogSettingsDraftStore.Save();
            InvalidateCatalogPlan();
        }

        private void NavigateCatalog(string id)
        {
            if (_catalogSelection != id && !CanLeaveCatalogContext()) return;
            if (CatalogNavigation.SelectCatalog(id))
            {
                CancelCatalogOperation();
                _catalogRevealSection = null;
            }
            CatalogSettingsDraftStore.SaveNavigation();
            _catalogRevealSelection = true;
            _catalogReceiptPage = 0;
            _catalogPendingFocus = _catalogSidebarVisible ? "CatalogRow-" + id : "CatalogCompactTarget";
            Repaint();
        }

        private void NavigateCatalogSection(CatalogSettingsSection section)
        {
            CatalogNavigation.SelectSection(section);
            CancelCatalogReorder();
            if (section == CatalogSettingsSection.Preview) CatalogNavigation.ResultsExpanded = true;
            else
            {
                _catalogRevealSection = section;
                if (section == CatalogSettingsSection.Overview) CatalogNavigation.ConfigurationExpanded = true;
            }
            CatalogSettingsDraftStore.SaveNavigation();
            _catalogPendingFocus = "CatalogStageJump";
            Repaint();
        }

        private void ShowCatalogActionsMenu()
        {
            var menu = new GenericMenu();
            bool canPrepare = !CatalogBusy && !EditorApplication.isCompiling && !EditorApplication.isPlayingOrWillChangePlaymode;
            var refresh = new GUIContent(Text("Refresh All Git Sources…", "Làm mới mọi nguồn Git…"));
            if (canPrepare) menu.AddItem(refresh, false, () =>
            {
                if (!EditorUtility.DisplayDialog(Text("Fetch pinned sources", "Tải nguồn cố định"),
                    Text("Fetch configured HTTPS repositories at pinned commits into the local artifact cache? No user checkout is changed.", "Tải kho HTTPS tại commit cố định vào bộ đệm? Không đổi bản sao Git của người dùng."),
                    Text("Fetch", "Tải"), Text("Cancel", "Hủy"))) return;
                StartCatalogOperation(false, true);
            });
            else menu.AddDisabledItem(refresh);
            var revert = new GUIContent(Text("Revert All Changes…", "Khôi phục mọi thay đổi…"));
            if (!CatalogBusy) menu.AddItem(revert, false, () =>
            {
                if (!EditorUtility.DisplayDialog(Text("Revert all catalog changes", "Khôi phục mọi thay đổi catalog"),
                    Text("Replace the entire draft collection with the saved configuration? This affects every catalog. Unity Undo can restore this draft; published files are unchanged.",
                        "Thay toàn bộ bản nháp bằng cấu hình đã lưu? Thao tác ảnh hưởng mọi catalog. Unity Undo có thể khôi phục bản nháp; không đổi tệp đã xuất."),
                    Text("Revert All", "Khôi phục tất cả"), Text("Cancel", "Hủy"))) return;
                CatalogSettingsDraftStore.Revert();
                _catalogSerialized.Update();
                InvalidateCatalogPlan();
                _catalogStatus = Text("All catalog draft changes reverted. Published files are unchanged.", "Đã khôi phục mọi thay đổi bản nháp catalog. Không đổi tệp đã xuất.");
                _catalogStatusType = MessageType.Info;
                Repaint();
            });
            else menu.AddDisabledItem(revert);
            menu.ShowAsContext();
        }

        private static string CatalogSectionLabel(CatalogSettingsSection section)
        {
            switch (section)
            {
                case CatalogSettingsSection.Overview: return Text("Overview", "Tổng quan");
                case CatalogSettingsSection.Collectors: return Text("Collect", "Thu thập");
                case CatalogSettingsSection.Validators: return Text("Validate", "Kiểm tra");
                case CatalogSettingsSection.Transformers: return Text("Transform", "Chuyển đổi");
                case CatalogSettingsSection.Packers: return Text("Pack", "Đóng gói");
                case CatalogSettingsSection.Uploaders: return Text("Deliver", "Giao tệp");
                case CatalogSettingsSection.Preview: return Text("Prepared preview", "Bản xem trước");
                default: throw new ArgumentOutOfRangeException(nameof(section));
            }
        }

        private static string CatalogStageDescription(CatalogStage stage)
        {
            switch (stage)
            {
                case CatalogStage.Collector: return Text("Gather sources in order. No collectors means no input.", "Thu thập nguồn theo thứ tự. Không có plugin nghĩa là nguồn rỗng.");
                case CatalogStage.Validator: return Text("Optional content checks before conversion.", "Kiểm tra nội dung tùy chọn trước khi chuyển đổi.");
                case CatalogStage.Transformer: return Text("Convert or compress artifacts. Omit to preserve their bytes.", "Chuyển đổi hoặc nén. Bỏ qua để giữ nguyên byte.");
                case CatalogStage.Packer: return Text("Choose file/catalog layout inside staging, not the final destination.", "Chọn cấu trúc tệp/catalog trong vùng tạm, không phải đích cuối.");
                case CatalogStage.Uploader: return Text("Choose build-only or explicit publication destinations. Preview/Apply never publish.", "Chọn đích chỉ khi build hoặc xuất bản rõ ràng. Xem trước/Áp dụng không xuất bản.");
                default: throw new ArgumentOutOfRangeException(nameof(stage));
            }
        }
    }
}
