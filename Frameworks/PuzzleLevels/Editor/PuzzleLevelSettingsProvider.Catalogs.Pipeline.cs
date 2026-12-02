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
        private readonly Dictionary<string, Rect> _catalogPluginBounds = new Dictionary<string, Rect>(StringComparer.Ordinal);
        private readonly Rect[] _catalogStageBounds = new Rect[5];
        private Rect _catalogPipelineViewport;
        private CatalogSettingsSection? _catalogRevealSection;
        private string _catalogRevealPlugin;
        private CatalogPipelineReorder _catalogDrag;
        private string _catalogDragConfiguration;
        private EditorWindow _catalogDragWindow;
        private int _catalogPipelineControl;
        private int _catalogDragControl;
        private int _catalogDropIndex = -1;
        private GUIStyle _catalogPluginTitle;
        private GUIStyle _catalogFileEntry;

        private static string CatalogStageLabel(CatalogStage stage)
        {
            switch (stage)
            {
                case CatalogStage.Collector: return Text("COLLECT", "THU THẬP");
                case CatalogStage.Validator: return Text("VALIDATE", "KIỂM TRA");
                case CatalogStage.Transformer: return Text("TRANSFORM", "CHUYỂN ĐỔI");
                case CatalogStage.Packer: return Text("PACK", "ĐÓNG GÓI");
                case CatalogStage.Uploader: return Text("DELIVER", "GIAO TỆP");
                default: throw new ArgumentOutOfRangeException(nameof(stage));
            }
        }

        private void DrawCatalogStageJump(PuzzleLevelCatalogDraft draft)
        {
            using (new EditorGUI.DisabledScope(!draft.catalogs.Any(item => item?.id == _catalogSelection)))
            {
                GUI.SetNextControlName("CatalogStageJump");
                string[] targets = new[] { Text("Choose a card…", "Chọn thẻ…") }.Concat(
                    Enum.GetValues(typeof(CatalogSettingsSection)).Cast<CatalogSettingsSection>().Select(CatalogSectionLabel)).ToArray();
                int next = EditorGUILayout.Popup(Text("Jump to card", "Đến thẻ"), 0, targets);
                if (next > 0) NavigateCatalogSection((CatalogSettingsSection)(next - 1));
            }
        }

        private static void DrawCatalogActionUnderline(Rect rect)
        {
            if (Event.current.type == EventType.Repaint && GUI.enabled)
                EditorGUI.DrawRect(new Rect(rect.x + 2, rect.yMax - 1, Math.Max(0, rect.width - 4), 1), EditorWorkbenchTokens.Action);
        }

        private static void DrawCatalogPipelineConnector()
        {
            Rect rect = GUILayoutUtility.GetRect(0, EditorGUIUtility.singleLineHeight, GUILayout.ExpandWidth(true));
            if (Event.current.type != EventType.Repaint) return;
            EditorGUI.DrawRect(new Rect(rect.center.x, rect.y, 1, rect.height * .45f), EditorWorkbenchTokens.Divider);
            GUI.Label(new Rect(rect.center.x - 8, rect.y + rect.height * .2f, 16, rect.height),
                new GUIContent("↓", Text("Fixed execution order, not an editable connection", "Thứ tự chạy cố định, không phải kết nối có thể sửa")), EditorStyles.centeredGreyMiniLabel);
        }

        private void DrawCatalogPipelinePlugin(PuzzleLevelCatalog catalog, CatalogStage stage, List<CatalogPluginEntry> entries, int index, SerializedProperty property)
        {
            CatalogPluginEntry entry = entries[index];
            bool selected = entry != null && CatalogNavigation.SelectedPluginId == entry.id;
            if (_catalogPluginTitle == null || _catalogPluginTitle.normal.textColor != EditorStyles.foldout.normal.textColor)
                _catalogPluginTitle = new GUIStyle(EditorStyles.foldout) { fontStyle = FontStyle.Bold, wordWrap = true };

            using (new EditorGUILayout.VerticalScope(EditorGuiStyles.Card))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    Rect handle = GUILayoutUtility.GetRect(EditorGuiLayout.SmallButtonWidth, EditorGUIUtility.singleLineHeight, GUILayout.ExpandWidth(false));
                    DrawCatalogDragHandle(catalog, stage, entry, handle);
                    string name = (index + 1).ToString("00") + "  " + (entry?.plugin == null ? Text("Missing plugin", "Thiếu plugin") : CatalogDisplayName(entry.plugin.DisplayName));
                    var title = new GUIContent(name, name);
                    float titleHeight = Mathf.Max(EditorGUIUtility.singleLineHeight, _catalogPluginTitle.CalcHeight(title, Mathf.Max(120, CatalogContentWidth - 80)));
                    Rect titleRect = GUILayoutUtility.GetRect(0, titleHeight, GUILayout.ExpandWidth(true));
                    GUI.SetNextControlName("CatalogPlugin-" + entry?.id);
                    bool expanded = GUI.Toggle(titleRect, selected, title, _catalogPluginTitle);
                    if (expanded != selected && entry != null)
                    {
                        CancelCatalogReorder();
                        CatalogNavigation.SelectPlugin(expanded ? entry.id : null);
                        CatalogSettingsDraftStore.SaveNavigation();
                        Repaint();
                        GUIUtility.ExitGUI();
                    }
                }
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(entry?.plugin == null ? Text("MISSING", "BỊ THIẾU") : entry.enabled ? Text("ENABLED", "ĐANG BẬT") : Text("DISABLED", "ĐÃ TẮT"), EditorStyles.miniLabel);
                    GUILayout.FlexibleSpace();
                    using (new EditorGUI.DisabledScope(CatalogBusy || entry?.plugin == null))
                    {
                        if (GUILayout.Button(entry != null && entry.enabled ? Text("Disable", "Tắt") : Text("Enable", "Bật"), EditorStyles.miniButton, GUILayout.ExpandWidth(false)))
                        {
                            EditCatalogDraft(() => entry.enabled = !entry.enabled, "Toggle Catalog Plugin");
                            GUIUtility.ExitGUI();
                        }
                    }
                }
                if (entry?.plugin == null)
                    EditorGUILayout.HelpBox(Text("Restore the plugin assembly or explicitly remove this entry. Configuration is not silently replaced.",
                        "Khôi phục assembly plugin hoặc xóa mục này rõ ràng. Không tự thay cấu hình."), MessageType.Warning);
                else
                {
                    EditorGUILayout.LabelField(CatalogSettingsPresentation.PluginSummary(entry.plugin, CatalogVietnamese), EditorStyles.wordWrappedMiniLabel, GUILayout.MinWidth(0));
                    if (entry.plugin is CatalogUploader uploader) DrawCatalogUploadRoute(catalog, uploader);
                    if (selected) DrawCatalogInlineConfiguration(entry, property);
                }
                if (selected || entry?.plugin == null) DrawCatalogPluginCommands(catalog, stage, entries, index);
            }
            if (Event.current.type != EventType.Repaint || entry == null) return;
            Rect bounds = GUILayoutUtility.GetLastRect();
            _catalogPluginBounds[entry.id] = bounds;
            if (selected) EditorGUI.DrawRect(new Rect(bounds.x, bounds.y, 2, bounds.height), EditorWorkbenchTokens.Selection);
            if (_catalogRevealPlugin == entry.id)
            {
                RevealCatalogBounds(bounds);
                _catalogRevealPlugin = null;
            }
        }

        private void DrawCatalogInlineConfiguration(CatalogPluginEntry entry, SerializedProperty property)
        {
            if (!entry.enabled)
            {
                EditorGUILayout.LabelField(Text("Retained configuration · enable to edit", "Giữ cấu hình · bật để chỉnh sửa"), EditorStyles.wordWrappedMiniLabel);
            }
            using (new EditorGUI.DisabledScope(CatalogBusy || !entry.enabled))
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField(Text("CONFIGURATION", "CẤU HÌNH"), EditorStyles.miniBoldLabel);
                float labelWidth = EditorGUIUtility.labelWidth;
                try
                {
                    EditorGUIUtility.labelWidth = Mathf.Clamp(CatalogContentWidth * .35f, EditorGuiLayout.DefaultLabelWidth, 230f);
                    EditorGUI.BeginChangeCheck();
                    SerializedProperty plugin = property.FindPropertyRelative("plugin");
                    SerializedProperty field = plugin.Copy();
                    SerializedProperty end = plugin.GetEndProperty();
                    bool enter = true;
                    while (field.NextVisible(enter) && !SerializedProperty.EqualContents(field, end))
                    {
                        DrawCatalogPluginField(field, entry.plugin);
                        enter = false;
                    }
                    if (EditorGUI.EndChangeCheck()) ApplyCatalogFieldChanges();
                }
                finally { EditorGUIUtility.labelWidth = labelWidth; }
            }
        }

        private void DrawCatalogPluginCommands(PuzzleLevelCatalog catalog, CatalogStage stage, List<CatalogPluginEntry> entries, int index)
        {
            using (new EditorGUI.DisabledScope(CatalogBusy))
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(index == 0))
                    if (GUILayout.Button(new GUIContent("↑", Text("Move earlier", "Chuyển lên")), EditorStyles.miniButtonLeft, GUILayout.Width(EditorGuiLayout.SmallButtonWidth)))
                    { MoveCatalogPlugin(catalog, stage, index, -1); GUIUtility.ExitGUI(); }
                using (new EditorGUI.DisabledScope(index == entries.Count - 1))
                    if (GUILayout.Button(new GUIContent("↓", Text("Move later", "Chuyển xuống")), EditorStyles.miniButtonRight, GUILayout.Width(EditorGuiLayout.SmallButtonWidth)))
                    { MoveCatalogPlugin(catalog, stage, index, 1); GUIUtility.ExitGUI(); }
                GUILayout.FlexibleSpace();
                if (GUILayout.Button(Text("Remove plugin", "Xóa plugin"), EditorStyles.miniButton, GUILayout.ExpandWidth(false)))
                {
                    EditCatalogDraft(() => entries.RemoveAt(index), "Remove Catalog Plugin");
                    GUIUtility.ExitGUI();
                }
            }
        }

        private static void DrawCatalogUploadRoute(PuzzleLevelCatalog catalog, CatalogUploader uploader)
        {
            CatalogUploadInput source = CatalogSettingsPresentation.ResolveUploadInput(catalog, uploader);
            string route = source == CatalogUploadInput.PackedOutputs ? Text("Packed outputs", "Gói đầu ra")
                : source == CatalogUploadInput.Artifacts ? Text("Processed artifacts", "Dữ liệu đã xử lý") : Text("Invalid input policy", "Chính sách nguồn không hợp lệ");
            string trigger = uploader.Trigger == CatalogPublishTrigger.PlayerBuild ? Text("Build only", "Chỉ khi build") : Text("Manual publication", "Xuất bản thủ công");
            EditorGUILayout.LabelField(Text("Input: ", "Nguồn: ") + route + (uploader.input == CatalogUploadInput.Auto ? " (Auto)" : "") + " · " + trigger, EditorStyles.wordWrappedMiniLabel);
        }

        private void DrawCatalogResultsDock()
        {
            using (new EditorGUILayout.VerticalScope(EditorGuiStyles.Card))
            {
                CatalogNavigation.ResultsExpanded = EditorGUILayout.Foldout(CatalogNavigation.ResultsExpanded,
                    Text("PREPARED RESULTS", "KẾT QUẢ ĐÃ CHUẨN BỊ") + (_catalogIssues.Count > 0 ? " · " + _catalogIssues.Count + Text(" issues", " lỗi") : ""), true);
                if (!CatalogNavigation.ResultsExpanded) return;
                CatalogPlan plan = _catalogPlan?.Catalogs.FirstOrDefault(item => item.Id == _catalogSelection);
                if (plan != null) EditorGUILayout.LabelField(plan.Artifacts.Count + Text(" artifacts · ", " dữ liệu · ") + plan.Outputs.Count
                    + Text(" package files · ", " tệp gói · ") + plan.Deliveries.Count + Text(" planned deliveries", " tệp dự kiến giao"), EditorStyles.wordWrappedMiniLabel);
                string[] tabs = { Text("Artifacts", "Dữ liệu"), Text("Package", "Gói"), Text("Destinations", "Đích"), Text("Trace", "Các bước"), Text("Issues", "Lỗi"), Text("Receipt", "Biên nhận") };
                if (CatalogContentWidth < 620) CatalogNavigation.ResultsTab = EditorGUILayout.Popup(Text("Results", "Kết quả"), CatalogNavigation.ResultsTab, tabs);
                else CatalogNavigation.ResultsTab = GUILayout.Toolbar(CatalogNavigation.ResultsTab, tabs);
                CatalogNavigation.ResultsScroll = EditorGUILayout.BeginScrollView(CatalogNavigation.ResultsScroll, GUILayout.Height(EditorGUIUtility.singleLineHeight * 10));
                try { DrawCatalogPreview(); }
                finally { EditorGUILayout.EndScrollView(); }
            }
        }

        private void RevealCatalogSection(CatalogSettingsSection section, Rect bounds)
        {
            if (Event.current.type != EventType.Repaint || _catalogRevealSection != section) return;
            CatalogNavigation.PipelineScroll = new Vector2(0, Mathf.Max(0, bounds.y));
            Repaint();
            _catalogRevealSection = null;
        }

        private void RevealCatalogBounds(Rect bounds)
        {
            Vector2 scroll = CatalogNavigation.PipelineScroll;
            scroll.y = bounds.height > _catalogPipelineViewport.height ? bounds.y
                : CatalogSettingsPresentation.RevealScroll(scroll.y, _catalogPipelineViewport.height, bounds.y, bounds.height);
            CatalogNavigation.PipelineScroll = scroll;
            Repaint();
        }

        private void HandleCatalogPluginKeys(PuzzleLevelCatalog catalog)
        {
            Event input = Event.current;
            if (input.type != EventType.KeyDown || !GUI.GetNameOfFocusedControl().StartsWith("CatalogPlugin-", StringComparison.Ordinal)) return;
            if (input.keyCode != KeyCode.UpArrow && input.keyCode != KeyCode.DownArrow && input.keyCode != KeyCode.Home && input.keyCode != KeyCode.End) return;
            var entries = new List<CatalogPluginEntry>();
            for (int stage = 0; stage < StageProperties.Length; stage++)
                entries.AddRange(catalog.GetStage((CatalogStage)stage).Where(entry => entry != null));
            if (entries.Count == 0) return;
            string focus = GUI.GetNameOfFocusedControl();
            int current = Math.Max(0, entries.FindIndex(entry => focus == "CatalogPlugin-" + entry.id));
            int next = input.keyCode == KeyCode.Home ? 0 : input.keyCode == KeyCode.End ? entries.Count - 1
                : Mathf.Clamp(current + (input.keyCode == KeyCode.DownArrow ? 1 : -1), 0, entries.Count - 1);
            CancelCatalogReorder();
            CatalogNavigation.SelectPlugin(entries[next].id);
            _catalogRevealPlugin = entries[next].id;
            _catalogPendingFocus = "CatalogPlugin-" + entries[next].id;
            CatalogSettingsDraftStore.SaveNavigation();
            input.Use();
            Repaint();
            GUIUtility.ExitGUI();
        }

        private void PrepareCatalogPipelineInput()
        {
            _catalogPipelineControl = GUIUtility.GetControlID("CatalogPipelineReorder".GetHashCode(), FocusType.Passive);
            if (_catalogDrag == null) return;
            Event input = Event.current;
            bool cancel = CatalogBusy || _catalogDrag.CatalogId != _catalogSelection || _catalogDragConfiguration != CatalogJson
                || GUIUtility.hotControl != _catalogDragControl || EditorWindow.focusedWindow != _catalogDragWindow
                || input.type == EventType.Ignore || input.type == EventType.MouseLeaveWindow
                || (input.type == EventType.KeyDown && input.keyCode == KeyCode.Escape);
            if (!cancel) return;
            CancelCatalogReorder();
            if (input.type == EventType.KeyDown && input.keyCode == KeyCode.Escape) input.Use();
        }

        private void DrawCatalogDragHandle(PuzzleLevelCatalog catalog, CatalogStage stage, CatalogPluginEntry entry, Rect rect)
        {
            GUI.Label(rect, new GUIContent("≡", Text("Drag within this stage. Release to reorder; Escape cancels. Move buttons are available when expanded.",
                "Kéo trong bước này. Thả để đổi thứ tự; Escape hủy. Có nút chuyển khi mở thẻ.")), EditorStyles.centeredGreyMiniLabel);
            Event input = Event.current;
            if (CatalogBusy || entry == null || input.type != EventType.MouseDown || input.button != 0 || !rect.Contains(input.mousePosition)) return;
            _catalogDragConfiguration = CatalogJson;
            _catalogDrag = new CatalogPipelineReorder(catalog, stage, entry.id, _catalogDragConfiguration);
            _catalogDragWindow = EditorWindow.focusedWindow;
            _catalogDragControl = _catalogPipelineControl;
            _catalogDropIndex = -1;
            GUIUtility.hotControl = _catalogDragControl;
            input.Use();
        }

        private void HandleCatalogPipelineDrag(PuzzleLevelCatalogDraft draft)
        {
            if (_catalogDrag == null) return;
            Event input = Event.current;
            PuzzleLevelCatalog catalog = draft.catalogs.Find(item => item?.id == _catalogDrag.CatalogId);
            if (catalog == null) { CancelCatalogReorder(); return; }
            if (input.type == EventType.MouseDrag || input.type == EventType.MouseUp)
            {
                _catalogDropIndex = -1;
                if (_catalogStageBounds[(int)_catalogDrag.Stage].Contains(input.mousePosition))
                {
                    int target = 0;
                    foreach (CatalogPluginEntry entry in catalog.GetStage(_catalogDrag.Stage))
                    {
                        if (entry == null || entry.id == _catalogDrag.PluginId || !_catalogPluginBounds.TryGetValue(entry.id, out Rect rect)) continue;
                        if (input.mousePosition.y > rect.center.y) target++;
                    }
                    if (_catalogDrag.TryResolve(catalog, CatalogJson, target, out _)) _catalogDropIndex = target;
                }
                if (input.type == EventType.MouseUp)
                {
                    CatalogPipelineReorder candidate = _catalogDrag;
                    int target = _catalogDropIndex;
                    bool valid = candidate.TryResolve(catalog, CatalogJson, target, out _);
                    CancelCatalogReorder();
                    if (valid) ReorderCatalogPlugin(catalog, candidate.Stage, candidate.PluginId, target);
                    input.Use();
                    GUIUtility.ExitGUI();
                }
                input.Use();
                Repaint();
            }
            if (input.type == EventType.Repaint && _catalogDropIndex >= 0) DrawCatalogDropMarker(catalog);
        }

        private void DrawCatalogDropMarker(PuzzleLevelCatalog catalog)
        {
            int position = 0;
            Rect last = default;
            foreach (CatalogPluginEntry entry in catalog.GetStage(_catalogDrag.Stage))
            {
                if (entry == null || entry.id == _catalogDrag.PluginId || !_catalogPluginBounds.TryGetValue(entry.id, out Rect rect)) continue;
                last = rect;
                if (position++ != _catalogDropIndex) continue;
                EditorGUI.DrawRect(new Rect(rect.x, rect.y - 2, rect.width, 2), EditorWorkbenchTokens.Action);
                return;
            }
            if (last.width > 0) EditorGUI.DrawRect(new Rect(last.x, last.yMax, last.width, 2), EditorWorkbenchTokens.Action);
        }

        private void ScrollCatalogPipelineDrag()
        {
            if (_catalogDrag == null || !_catalogPipelineViewport.Contains(Event.current.mousePosition)) return;
            if (Event.current.type != EventType.Repaint && Event.current.type != EventType.MouseDrag) return;
            float margin = EditorGUIUtility.singleLineHeight * 2;
            float mouseY = Event.current.mousePosition.y;
            int direction = mouseY < _catalogPipelineViewport.y + margin ? -1 : mouseY > _catalogPipelineViewport.yMax - margin ? 1 : 0;
            if (direction == 0) return;
            Vector2 scroll = CatalogNavigation.PipelineScroll;
            scroll.y = Mathf.Max(0, scroll.y + direction * EditorGUIUtility.singleLineHeight * .5f);
            CatalogNavigation.PipelineScroll = scroll;
            Repaint();
        }

        private void CancelCatalogReorder()
        {
            if (_catalogDrag == null) return;
            _catalogDrag.Cancel();
            _catalogDrag = null;
            if (GUIUtility.hotControl == _catalogDragControl) GUIUtility.hotControl = 0;
            _catalogDragControl = 0;
            _catalogDropIndex = -1;
            Repaint();
        }
    }
}
