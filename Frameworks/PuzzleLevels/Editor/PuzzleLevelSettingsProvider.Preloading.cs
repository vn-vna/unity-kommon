using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Com.Scheherazade.Common.Frameworks.PuzzleLevels.Editor
{
    public partial class PuzzleLevelSettingsProvider
    {
        private string _previewLevelId = "level_1";
        private string _previewLastRequestedId = string.Empty;
        private string _previewLastLoadedId = string.Empty;
        private PuzzleLevelPreloadTrigger _previewTrigger = PuzzleLevelPreloadTrigger.LevelLoaded;
        private PuzzleLevelPreloadPlan _preloadPreview;

        private void InvalidatePreloadPreview() => _preloadPreview = null;

        private void DrawPreloadingTab()
        {
            PuzzleLevelManager manager = _managerInfo?.AttachedAsset as PuzzleLevelManager;
            if (manager == null)
            {
                EditorGUILayout.HelpBox(Text("Attach a manager in the Manager tab first.",
                    "Gắn manager trong tab Manager trước."), MessageType.Info);
                return;
            }

            EditorGUILayout.HelpBox(Text(
                "Optional prediction hooks run on foreground requests or successful loads. Choose the triggering, last requested or last loaded ID as the anchor. Background preloads never fire hooks. Candidates use the existing bounded queue; a proposal is not proof of a queued or loaded level.",
                "Hook dự đoán tùy chọn chạy khi yêu cầu tải trực tiếp hoặc tải thành công. Chọn ID kích hoạt, yêu cầu gần nhất hoặc tải thành công gần nhất làm mốc. Tải trước nền không kích hoạt hook. ID đề xuất dùng hàng đợi giới hạn hiện có; đề xuất không có nghĩa là đã xếp hàng hay tải thành công."
            ), MessageType.Info);

            PuzzleLevelPreloadConfiguration config = manager.PreloadConfiguration;
            EditorGUI.BeginChangeCheck();
            var selected = (PuzzleLevelPreloadConfiguration)EditorGUILayout.ObjectField(
                Text("Hook configuration", "Cấu hình Hook"), config, typeof(PuzzleLevelPreloadConfiguration), false);
            if (EditorGUI.EndChangeCheck())
            {
                SetManagerConfigValue("_preloadConfiguration", selected);
                if (Application.isPlaying) manager.ApplyPreloadConfiguration();
                config = selected;
            }

            if (config == null)
            {
                EditorGUILayout.HelpBox(Text("No configuration: automatic preloading is off. Manual preloading is unchanged.",
                    "Không có cấu hình: tắt tải trước tự động. Tải trước thủ công không thay đổi."), MessageType.Info);
                using (new EditorGUI.DisabledScope(EditorApplication.isCompiling || EditorApplication.isPlayingOrWillChangePlaymode))
                {
                    if (GUILayout.Button(Text("Create Hook Configuration", "Tạo cấu hình Hook"))) CreatePreloadConfiguration();
                }
                return;
            }

            EditorGUILayout.HelpBox(Text(
                "Edits affect future evaluations. Swapping configuration cancels outstanding background preloads, including manual ones, but not foreground subscribers. To discard work admitted before an in-place edit, use Cancel Background Preloads below. Create plugins via Assets > Create > Scheherazade > Puzzle Levels > Preload Plugins.",
                "Chỉnh sửa áp dụng cho lần đánh giá tiếp theo. Đổi cấu hình hủy tải trước nền đang chờ, kể cả yêu cầu thủ công, nhưng không hủy tải trực tiếp. Để bỏ yêu cầu đã nhận trước khi sửa trong cùng tài nguyên, dùng Hủy tải trước nền bên dưới. Tạo plugin qua Assets > Create > Scheherazade > Puzzle Levels > Preload Plugins."
            ), MessageType.Info);

            EditorGUI.BeginChangeCheck();
            DrawCachedPreloadInspector(config, Text("Hooks and budgets", "Hook và giới hạn"));
            var inspected = new HashSet<PuzzleLevelPreloadPlugin>();
            for (int i = 0; i < config.Hooks.Count && i < PuzzleLevelPreloadHost.MaximumHooks; i++)
            {
                PuzzleLevelPreloadPlugin plugin = config.Hooks[i]?.plugin;
                if (plugin != null && inspected.Add(plugin)) DrawCachedPreloadInspector(plugin, plugin.name);
            }
            if (EditorGUI.EndChangeCheck()) InvalidatePreloadPreview();

            DrawPreloadPreview(manager, config);
            if (!Application.isPlaying) return;
            EditorGUILayout.LabelField(Text("Last foreground requested", "Yêu cầu trực tiếp gần nhất"), manager.LastRequestedLevelId ?? "—");
            EditorGUILayout.LabelField(Text("Last foreground loaded", "Tải trực tiếp thành công gần nhất"), manager.LastLoadedLevelId ?? "—");
            EditorGUILayout.LabelField(Text("Outstanding background preloads", "Yêu cầu tải trước nền đang chờ"),
                manager.OutstandingPreloadCount + " / " + manager.MaxQueuedPreloads);
            DrawPreloadPlan(manager.LastAutomaticPreloadPlan, Text("Last runtime proposal", "Đề xuất khi chạy gần nhất"));
            if (manager.LastPreloadException != null) EditorGUILayout.HelpBox(manager.LastPreloadException.Message, MessageType.Warning);
            if (GUILayout.Button(Text("Cancel Background Preloads", "Hủy tải trước nền"))
                && EditorUtility.DisplayDialog(Text("Cancel Background Preloads", "Hủy tải trước nền"),
                    Text("Cancel all queued/active background interests on this manager? Foreground subscribers and copied cache data remain.",
                        "Hủy toàn bộ yêu cầu tải trước nền của manager này? Tải trực tiếp và dữ liệu đã sao chép vào bộ đệm vẫn được giữ."),
                    Text("Cancel Preloads", "Hủy tải trước"), Text("Keep", "Giữ lại")))
            {
                if (_managerInfo?.AttachedAsset == manager) manager.ApplyPreloadConfiguration();
            }
        }

        private void DrawPreloadPreview(PuzzleLevelManager manager, PuzzleLevelPreloadConfiguration config)
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField(Text("Candidate preview — no loading", "Xem trước ID — không tải"), EditorStyles.boldLabel);
            EditorGUI.BeginChangeCheck();
            _previewTrigger = (PuzzleLevelPreloadTrigger)EditorGUILayout.EnumPopup(Text("Event", "Sự kiện"), _previewTrigger);
            _previewLevelId = EditorGUILayout.TextField(Text("Triggering ID", "ID kích hoạt"), _previewLevelId);
            _previewLastRequestedId = EditorGUILayout.TextField(Text("Previous requested ID", "ID yêu cầu trước đó"), _previewLastRequestedId);
            _previewLastLoadedId = EditorGUILayout.TextField(Text("Previous loaded ID", "ID tải thành công trước đó"), _previewLastLoadedId);
            if (EditorGUI.EndChangeCheck()) InvalidatePreloadPreview();
            if (GUILayout.Button(Text("Preview Candidates", "Xem trước ID")))
            {
                var context = new PuzzleLevelPreloadContext(_previewTrigger, _previewLevelId,
                    _previewTrigger == PuzzleLevelPreloadTrigger.LevelRequested ? _previewLevelId : _previewLastRequestedId,
                    _previewTrigger == PuzzleLevelPreloadTrigger.LevelLoaded ? _previewLevelId : _previewLastLoadedId,
                    manager.CustomTags);
                _preloadPreview = new PuzzleLevelPreloadHost().BuildPlan(config, context);
            }
            if (_preloadPreview != null) DrawPreloadPlan(_preloadPreview, Text("Preview snapshot", "Bản xem trước"));
        }

        private static void DrawPreloadPlan(PuzzleLevelPreloadPlan plan, string label)
        {
            EditorGUILayout.LabelField(label, EditorStyles.miniBoldLabel);
            if (plan.CandidateIds.Count == 0)
                EditorGUILayout.LabelField(Text("No candidates.", "Không có ID đề xuất."), EditorStyles.wordWrappedLabel);
            foreach (string id in plan.CandidateIds) EditorGUILayout.LabelField(id, EditorStyles.wordWrappedLabel);
            foreach (string diagnostic in plan.Diagnostics) EditorGUILayout.HelpBox(diagnostic, MessageType.Warning);
        }

        private void DrawCachedPreloadInspector(ScriptableObject asset, string header)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField(header, EditorStyles.boldLabel);
                if (!_cachedEditors.TryGetValue(asset, out UnityEditor.Editor editor) || editor == null)
                {
                    editor = UnityEditor.Editor.CreateEditor(asset);
                    _cachedEditors[asset] = editor;
                }
                if (editor != null) editor.OnInspectorGUI();
            }
        }

        private void CreatePreloadConfiguration()
        {
            var target = _managerInfo?.AttachedAsset as PuzzleLevelManager;
            if (target == null) return;
            string path = EditorUtility.SaveFilePanelInProject(Text("Create Preload Configuration", "Tạo cấu hình tải trước"),
                "PuzzleLevelPreloadConfiguration", "asset", Text("Choose where to store this configuration.", "Chọn nơi lưu cấu hình."), "Assets");
            if (string.IsNullOrEmpty(path) || target == null || _managerInfo?.AttachedAsset != target) return;
            var config = ScriptableObject.CreateInstance<PuzzleLevelPreloadConfiguration>();
            AssetDatabase.CreateAsset(config, path);
            Undo.RegisterCreatedObjectUndo(config, "Create Preload Configuration");
            SetManagerConfigValue("_preloadConfiguration", config);
            EditorGUIUtility.PingObject(config);
        }
    }
}
