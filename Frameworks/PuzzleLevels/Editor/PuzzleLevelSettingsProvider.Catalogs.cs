using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Com.Scheherazade.Common.Editor.Toolkit;
using Com.Scheherazade.Common.Frameworks.PuzzleLevels.Editor.Catalogs;
using UnityEditor;
using UnityEngine;

namespace Com.Scheherazade.Common.Frameworks.PuzzleLevels.Editor
{
    [InitializeOnLoad]
    internal static class CatalogSettingsDraftStore
    {
        private const string DraftKey = "PuzzleLevels.Catalogs.Draft";
        private const string BaseKey = "PuzzleLevels.Catalogs.Base";
        private static PuzzleLevelCatalogDraft _draft;
        private static string _lastObservedSavedJson;
        private static CatalogSettingsNavigation _navigation;
        public static CatalogSettingsNavigation Navigation
        {
            get
            {
                if (_navigation != null) return _navigation;
                _navigation = new CatalogSettingsNavigation();
                _navigation.SelectCatalog(SessionState.GetString("PuzzleLevels.Catalogs.SelectedCatalog", ""));
                int section = SessionState.GetInt("PuzzleLevels.Catalogs.SelectedSection", 0);
                if (Enum.IsDefined(typeof(CatalogSettingsSection), section)) _navigation.SelectSection((CatalogSettingsSection)section);
                _navigation.SelectPlugin(SessionState.GetString("PuzzleLevels.Catalogs.SelectedPlugin", ""));
                return _navigation;
            }
        }
        public static string Base { get; set; }
        public static PuzzleLevelCatalogDraft Draft
        {
            get
            {
                if (_draft != null) return _draft;
                _draft = CatalogProjectActions.CreateDraft();
                _lastObservedSavedJson = JsonUtility.ToJson(PuzzleLevelCatalogSettings.instance);
                Base = SessionState.GetString(BaseKey, JsonUtility.ToJson(PuzzleLevelCatalogSettings.instance));
                string json = SessionState.GetString(DraftKey, "");
                if (!string.IsNullOrEmpty(json)) JsonUtility.FromJsonOverwrite(json, _draft);
                return _draft;
            }
        }

        static CatalogSettingsDraftStore()
        {
            AssemblyReloadEvents.beforeAssemblyReload += () =>
            {
                Save();
                if (_draft != null) UnityEngine.Object.DestroyImmediate(_draft);
            };
            Undo.undoRedoPerformed += () =>
            {
                if (_draft == null) return;
                string saved = JsonUtility.ToJson(PuzzleLevelCatalogSettings.instance);
                if (_lastObservedSavedJson != null && saved != _lastObservedSavedJson)
                    PuzzleLevelCatalogSettings.instance.Persist();
                Save();
            };
        }

        public static void Save()
        {
            if (_draft == null) return;
            SessionState.SetString(DraftKey, JsonUtility.ToJson(_draft));
            SessionState.SetString(BaseKey, Base ?? "");
            _lastObservedSavedJson = JsonUtility.ToJson(PuzzleLevelCatalogSettings.instance);
            SaveNavigation();
        }

        public static void SaveNavigation()
        {
            if (_navigation == null) return;
            SessionState.SetString("PuzzleLevels.Catalogs.SelectedCatalog", _navigation.CatalogId ?? "");
            SessionState.SetInt("PuzzleLevels.Catalogs.SelectedSection", (int)_navigation.Section);
            SessionState.SetString("PuzzleLevels.Catalogs.SelectedPlugin", _navigation.SelectedPluginId ?? "");
        }

        public static void Revert()
        {
            Undo.RecordObject(Draft, "Revert Catalog Draft");
            JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(PuzzleLevelCatalogSettings.instance), Draft);
            Base = JsonUtility.ToJson(PuzzleLevelCatalogSettings.instance);
            Save();
        }
    }

    public partial class PuzzleLevelSettingsProvider
    {
        private SerializedObject _catalogSerialized;
        private CatalogSettingsNavigation CatalogNavigation => CatalogSettingsDraftStore.Navigation;
        private string _catalogSelection
        {
            get => CatalogNavigation.CatalogId;
            set { CatalogNavigation.SelectCatalog(value); CatalogSettingsDraftStore.SaveNavigation(); }
        }
        private CatalogCollectionPlan _catalogPlan;
        private string _catalogStatus;
        private string _catalogObservedJson;
        private CancellationTokenSource _catalogCancellation;
        private Task _catalogOperation;
        private int _catalogGeneration;
        private int _catalogPreviewTab { get => CatalogNavigation.PreviewTab; set => CatalogNavigation.PreviewTab = value; }
        private int _catalogPreviewPage { get => CatalogNavigation.PreviewPage; set => CatalogNavigation.PreviewPage = value; }
        private int _catalogFileSelection { get => CatalogNavigation.FileSelection; set => CatalogNavigation.FileSelection = value; }
        private bool _catalogPreviewInvalidated;
        private readonly Dictionary<string, CatalogPublishReceipt> _catalogReceipts = new Dictionary<string, CatalogPublishReceipt>();
        private static readonly string[] StageProperties = { "collectors", "validators", "transformers", "packers", "uploaders" };
        private bool CatalogBusy => _catalogOperation != null && !_catalogOperation.IsCompleted;
        private string CatalogJson => JsonUtility.ToJson(CatalogSettingsDraftStore.Draft);
        private bool CatalogDirty => CatalogJson != CatalogSettingsDraftStore.Base;
        private bool CatalogPlanCurrent => !_catalogPreviewInvalidated && _catalogPlan != null && _catalogPlan.Configuration == CatalogJson;

        private void DrawCatalogsTab()
        {
            PuzzleLevelCatalogDraft draft = CatalogSettingsDraftStore.Draft;
            if (_catalogSerialized == null || _catalogSerialized.targetObject != draft) _catalogSerialized = new SerializedObject(draft);
            _catalogSerialized.Update();
            string json = CatalogJson;
            if (_catalogObservedJson != null && json != _catalogObservedJson) InvalidateCatalogPlan();
            _catalogObservedJson = json;
            UpdateCatalogPresentation(json);
            if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Escape && CatalogBusy)
            {
                CancelCatalogOperation();
                Event.current.Use();
            }
            if (CatalogNavigation.Reconcile(draft.catalogs))
            {
                CancelCatalogOperation();
                CatalogSettingsDraftStore.SaveNavigation();
            }
            EnsureCatalogLayoutStyles();
            DrawCatalogActions();
            DrawCatalogCollectionFeedback();
            DrawCatalogWorkspace(draft);
            if (CatalogBusy) Repaint();
        }

        private void DrawCatalogActions()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                GUILayout.Label(Text("All catalogs", "Toàn bộ catalog"), EditorStyles.boldLabel);
                GUILayout.FlexibleSpace();
                using (new EditorGUI.DisabledScope(CatalogBusy || EditorApplication.isCompiling || EditorApplication.isPlayingOrWillChangePlaymode))
                {
                    if (GUILayout.Button(new GUIContent(Text("Preview All", "Xem trước tất cả"), Text("Prepare the entire collection. Does not publish.", "Chuẩn bị toàn bộ danh sách. Không xuất bản.")), EditorStyles.toolbarButton)) StartCatalogOperation(false, false);
                    if (GUILayout.Button(new GUIContent(Text("Apply All", "Áp dụng tất cả"), Text("Validate and save the entire collection configuration only.", "Kiểm tra và chỉ lưu cấu hình toàn bộ danh sách.")), EditorStyles.toolbarButton)) StartCatalogOperation(true, false);
                }
                if (CatalogBusy && GUILayout.Button(Text("Cancel", "Hủy"), EditorStyles.toolbarButton)) CancelCatalogOperation();
                using (new EditorGUI.DisabledScope(CatalogBusy))
                    if (GUILayout.Button(Text("More…", "Thêm…"), EditorStyles.toolbarDropDown)) ShowCatalogActionsMenu();
            }
        }

        private void DrawCatalogStage(PuzzleLevelCatalog catalog, SerializedProperty catalogProperty, CatalogStage stage)
        {
            SerializedProperty list = catalogProperty.FindPropertyRelative(StageProperties[(int)stage]);
            List<CatalogPluginEntry> entries = catalog.GetStage(stage);
            using (new EditorGUILayout.VerticalScope(EditorGuiStyles.Card))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField(((int)stage + 1).ToString("00") + "  " + CatalogStageLabel(stage), _catalogCardTitle, GUILayout.MinWidth(0));
                    using (new EditorGUI.DisabledScope(CatalogBusy || entries.Count >= CatalogPipeline.MaximumPluginsPerStage))
                    {
                        if (GUILayout.Button(Text("+ Plugin", "+ Plugin"), EditorStyles.miniButton, GUILayout.ExpandWidth(false))) ShowCatalogPluginMenu(catalog.id, stage);
                        DrawCatalogActionUnderline(GUILayoutUtility.GetLastRect());
                    }
                }
                int enabled = entries.Count(entry => entry != null && entry.enabled);
                EditorGUILayout.LabelField(enabled == 0 ? Text("SKIPPED · no enabled plugins", "BỎ QUA · không có plugin đang bật")
                    : enabled + " / " + entries.Count + Text(" enabled", " đang bật"), EditorStyles.miniLabel);
                EditorGUILayout.LabelField(CatalogStageDescription(stage), EditorStyles.wordWrappedMiniLabel);
                for (int index = 0; index < entries.Count; index++)
                    DrawCatalogPluginCard(catalog, stage, entries, index, list.GetArrayElementAtIndex(index));
                if (stage == CatalogStage.Uploader && GUILayout.Button(Text("Review destinations and publication…", "Kiểm tra đích và xuất bản…"), EditorStyles.miniButton))
                {
                    _catalogPreviewTab = 2;
                    CatalogNavigation.ResultsTab = 2;
                    NavigateCatalogSection(CatalogSettingsSection.Preview);
                }
            }
            if (Event.current.type == EventType.Repaint)
            {
                Rect bounds = GUILayoutUtility.GetLastRect();
                _catalogStageBounds[(int)stage] = bounds;
                RevealCatalogSection((CatalogSettingsSection)((int)stage + 1), bounds);
            }
        }

        private void ShowCatalogPluginMenu(string catalogId, CatalogStage stage)
        {
            var menu = new GenericMenu();
            foreach (Type type in TypeCache.GetTypesDerivedFrom<CatalogPipelinePlugin>().Where(type => type.IsPublic && !type.IsAbstract && !type.IsGenericType && type.IsSerializable).OrderBy(type => type.FullName, StringComparer.Ordinal))
            {
                if (type.GetConstructor(Type.EmptyTypes) == null) continue;
                var candidate = (CatalogPipelinePlugin)Activator.CreateInstance(type);
                if (candidate.Stage != stage) continue;
                Type captured = type;
                menu.AddItem(new GUIContent(CatalogDisplayName(candidate.DisplayName)), false, () =>
                {
                    PuzzleLevelCatalog catalog = CatalogSettingsDraftStore.Draft.catalogs.Find(item => item.id == catalogId);
                    if (catalog == null || catalog.id != _catalogSelection || CatalogBusy || catalog.GetStage(stage).Count >= CatalogPipeline.MaximumPluginsPerStage) return;
                    var entry = new CatalogPluginEntry((CatalogPipelinePlugin)Activator.CreateInstance(captured));
                    EditCatalogDraft(() => catalog.GetStage(stage).Add(entry), "Add Catalog Plugin");
                    CatalogNavigation.SelectPlugin(entry.id);
                    NavigateCatalogSection((CatalogSettingsSection)((int)stage + 1));
                    _catalogRevealSection = null;
                    _catalogRevealPlugin = entry.id;
                    _catalogPendingFocus = "CatalogPlugin-" + entry.id;
                    Repaint();
                });
            }
            menu.ShowAsContext();
        }

        private void DrawCatalogPluginField(SerializedProperty field, CatalogPipelinePlugin owner)
        {
            string label;
            switch (field.name)
            {
                case "folder": label = CatalogSettingsPresentation.FieldLabel(owner, field.name, CatalogVietnamese) ?? field.displayName; break;
                case "patterns": label = Text("Filename globs (; separated)", "Mẫu tên tệp (phân cách ;)"); break;
                case "recursive": label = Text("Include subfolders", "Gồm thư mục con"); break;
                case "entries": label = Text("Explicit entries", "Tệp chỉ định"); break;
                case "repository": label = Text("HTTPS Git repository", "Kho Git HTTPS"); break;
                case "revision": label = Text("Pinned commit SHA (40 hex)", "SHA commit cố định (40 ký tự hex)"); break;
                case "subdirectory": label = Text("Repository subdirectory", "Thư mục con trong kho"); break;
                case "maximumFileBytes": label = Text("Maximum bytes per file", "Byte tối đa mỗi tệp"); break;
                case "maximumTotalBytes": label = Text("Maximum total bytes", "Tổng byte tối đa"); break;
                case "manifest": label = Text("Catalog path", "Đường dẫn catalog"); break;
                case "payloadPaths": label = Text("Payload path template", "Mẫu đường dẫn dữ liệu"); break;
                case "archivePath": label = Text("Archive path template", "Mẫu đường dẫn gói"); break;
                case "prefix": label = Text("Destination prefix", "Tiền tố đích"); break;
                case "rootFolder": label = Text("Local/shared destination root", "Thư mục gốc cục bộ/chia sẻ"); break;
                case "endpoint": label = Text("HTTPS upload endpoint", "Endpoint tải lên HTTPS"); break;
                case "readBaseUrl": label = Text("Runtime read base URL", "URL gốc để đọc khi chạy"); break;
                case "timeoutSeconds": label = Text("Upload timeout (seconds)", "Hạn tải lên (giây)"); break;
                case "bucket": label = Text("S3 bucket", "Bucket S3"); break;
                case "region": label = Text("S3 region", "Vùng S3"); break;
                case "requireFilenameIdMatch": label = Text("Require filename / authored ID match", "Yêu cầu tên tệp khớp ID đã soạn"); break;
                case "bearerTokenReference": label = Text("Token reference (env:NAME)", "Tham chiếu token (env:NAME)"); break;
                case "accessKeyReference": label = Text("Access-key reference (env:NAME)", "Tham chiếu access-key (env:NAME)"); break;
                case "secretKeyReference": label = Text("Secret-key reference (env:NAME)", "Tham chiếu secret-key (env:NAME)"); break;
                default: label = field.displayName; break;
            }
            bool stacked = CatalogContentWidth < 500;
            if (stacked && field.name != "input") EditorGUILayout.LabelField(label, EditorStyles.wordWrappedLabel);
            if (field.name == "input")
            {
                if (stacked) EditorGUILayout.LabelField(Text("Upload input", "Dữ liệu tải lên"), EditorStyles.wordWrappedLabel);
                field.enumValueIndex = EditorGUILayout.Popup(stacked ? "" : Text("Upload input", "Dữ liệu tải lên"), field.enumValueIndex,
                    new[] { Text("Auto: package, otherwise artifacts", "Tự động: gói, nếu không thì dữ liệu"), Text("Packed outputs only", "Chỉ gói đầu ra"), Text("Artifacts only", "Chỉ dữ liệu") });
                return;
            }
            if (field.name == "bearerTokenReference" || field.name == "accessKeyReference" || field.name == "secretKeyReference")
            {
                string value = EditorGUILayout.DelayedTextField(stacked ? "" : label, field.stringValue);
                if (value == field.stringValue) return;
                try { RemoteCatalogPublisher.RequireEnvironmentReference(value); field.stringValue = value; }
                catch (InvalidDataException)
                {
                    _catalogStatus = Text("Credential fields accept env:VARIABLE_NAME references only. No value was stored.", "Trường xác thực chỉ nhận env:TEN_BIEN. Không lưu giá trị đã nhập.");
                    _catalogStatusType = MessageType.Warning;
                }
                return;
            }
            EditorGUILayout.PropertyField(field, stacked ? GUIContent.none : new GUIContent(label, label), true);
            string hint = CatalogSettingsPresentation.FieldHint(owner, field.name, CatalogVietnamese);
            if (!string.IsNullOrEmpty(hint)) EditorGUILayout.LabelField(hint, EditorStyles.wordWrappedMiniLabel);
        }

        private void ShowCatalogTemplateMenu()
        {
            var menu = new GenericMenu();
            void Add(IReadOnlyList<PuzzleLevelCatalog> catalogs)
            {
                if (CatalogBusy || CatalogSettingsDraftStore.Draft.catalogs.Count + catalogs.Count > CatalogPipeline.MaximumCatalogs)
                { _catalogStatus = Text("Catalog count budget exceeded.", "Vượt giới hạn số catalog."); return; }
                EditCatalogDraft(() => CatalogSettingsDraftStore.Draft.catalogs.AddRange(catalogs), "Add Catalogs");
                if (catalogs.Count > 0) _catalogSelection = catalogs[0].id;
                Repaint();
            }
            menu.AddItem(new GUIContent(Text("Empty catalog", "Catalog rỗng")), false, () => Add(new[] { new PuzzleLevelCatalog() }));
            foreach (Type type in TypeCache.GetTypesDerivedFrom<CatalogTemplate>().Where(type => !type.IsAbstract && type.GetConstructor(Type.EmptyTypes) != null))
            {
                var template = (CatalogTemplate)Activator.CreateInstance(type);
                menu.AddItem(new GUIContent(CatalogDisplayName(template.DisplayName)), false, () =>
                {
                    try { Add(template.Create(Path.GetFullPath(Path.Combine(Application.dataPath, "..")))); }
                    catch (Exception exception) { _catalogStatus = exception.Message; _catalogStatusType = MessageType.Error; Repaint(); }
                });
            }
            menu.ShowAsContext();
        }

        private void MoveCatalogPlugin(PuzzleLevelCatalog catalog, CatalogStage stage, int index, int delta)
        {
            List<CatalogPluginEntry> entries = catalog.GetStage(stage);
            if (index < 0 || index >= entries.Count) return;
            ReorderCatalogPlugin(catalog, stage, entries[index]?.id, index + delta);
        }

        private bool ReorderCatalogPlugin(PuzzleLevelCatalog catalog, CatalogStage stage, string pluginId, int target)
        {
            if (CatalogBusy || !CatalogPipelineReorder.CanMove(catalog, stage, pluginId, target, out int origin)) return false;
            EditCatalogDraft(() =>
            {
                List<CatalogPluginEntry> list = catalog.GetStage(stage);
                CatalogPluginEntry entry = list[origin];
                list.RemoveAt(origin);
                list.Insert(target, entry);
            }, "Reorder Catalog Plugin");
            return true;
        }

        private void DuplicateCatalog(int index)
        {
            var snapshot = CatalogProjectActions.Snapshot(CatalogSettingsDraftStore.Draft);
            PuzzleLevelCatalog copy = snapshot.catalogs[index];
            copy.id = Guid.NewGuid().ToString("N");
            copy.name += Text(" copy", " bản sao");
            foreach (CatalogStage stage in Enum.GetValues(typeof(CatalogStage)))
                foreach (CatalogPluginEntry entry in copy.GetStage(stage)) entry.id = Guid.NewGuid().ToString("N");
            EditCatalogDraft(() => CatalogSettingsDraftStore.Draft.catalogs.Add(copy), "Duplicate Catalog");
            UnityEngine.Object.DestroyImmediate(snapshot);
            _catalogSelection = copy.id;
        }

        private void EditCatalogDraft(Action edit, string label)
        {
            Undo.RecordObject(CatalogSettingsDraftStore.Draft, label);
            edit();
            _catalogSerialized?.Update();
            CatalogSettingsDraftStore.Save();
            InvalidateCatalogPlan();
        }

        private void DrawCatalogPreview()
        {
            if (CatalogNavigation.ResultsTab == 5)
            {
                DrawCatalogReceipt();
                if (!_catalogReceipts.ContainsKey(_catalogSelection)) EditorGUILayout.LabelField(Text("No publication receipt for this catalog in this session.", "Chưa có biên nhận xuất bản cho catalog này trong phiên."), EditorStyles.wordWrappedLabel);
                return;
            }
            if (_catalogPlan == null)
            {
                EditorGUILayout.HelpBox(CatalogPublicationReason(CatalogPublicationState), MessageType.Info);
                return;
            }
            if (!CatalogPlanCurrent) EditorGUILayout.HelpBox(Text("Stale preview. Prepare again before publication.", "Bản xem trước đã cũ. Chuẩn bị lại trước khi xuất."), MessageType.Warning);
            if (CatalogNavigation.ResultsTab == 4)
            {
                DrawCatalogIssues();
                if (_catalogIssues.Count == 0) EditorGUILayout.LabelField(Text("No issues in this prepared collection.", "Không có lỗi trong danh sách đã chuẩn bị."), EditorStyles.wordWrappedLabel);
                return;
            }
            CatalogPlan plan = _catalogPlan.Catalogs.FirstOrDefault(item => item.Id == _catalogSelection);
            if (plan == null) return;
            _catalogPreviewTab = CatalogNavigation.ResultsTab;
            if (_catalogPreviewTab == 2) DrawCatalogPublicationActions(plan);
            if (_catalogPreviewTab == 3)
            {
                _catalogTracePage = Mathf.Clamp(_catalogTracePage, 0, CatalogSettingsPresentation.PageCount(plan.Trace.Count, 10) - 1);
                foreach (string trace in plan.Trace.Skip(_catalogTracePage * 10).Take(10))
                {
                    string translated = trace;
                    foreach (CatalogStage stage in Enum.GetValues(typeof(CatalogStage)))
                    {
                        foreach (CatalogPluginEntry entry in CatalogSettingsDraftStore.Draft.catalogs.First(item => item.id == _catalogSelection).GetStage(stage))
                        {
                            if (entry?.plugin != null) translated = translated.Replace(entry.plugin.DisplayName, CatalogDisplayName(entry.plugin.DisplayName));
                        }
                    }
                    translated = translated.Replace("skipped / bỏ qua", Text("skipped", "bỏ qua")).Replace("Disabled / Đã tắt", Text("Disabled", "Đã tắt"));
                    EditorGUILayout.LabelField(translated, EditorStyles.wordWrappedMiniLabel);
                }
                DrawCatalogPager(ref _catalogTracePage, plan.Trace.Count, 10);
            }
            else DrawCatalogPreviewFiles(plan);
        }

        private void DrawCatalogPreviewFiles(CatalogPlan plan)
        {
            bool upload = _catalogPreviewTab == 2;
            IReadOnlyList<CatalogArtifact> files = upload ? plan.Deliveries.Select(item => item.Artifact).ToArray() : _catalogPreviewTab == 0 ? plan.Artifacts : plan.Outputs;
            int pages = Math.Max(1, (files.Count + 9) / 10);
            _catalogPreviewPage = Mathf.Clamp(_catalogPreviewPage, 0, pages - 1);
            for (int index = _catalogPreviewPage * 10; index < Math.Min(files.Count, (_catalogPreviewPage + 1) * 10); index++)
            {
                CatalogArtifact file = files[index];
                string label = file.Path + " · " + file.Size + " B" + (file.IsCatalog ? Text(" · catalog last", " · catalog cuối") : "");
                if (_catalogFileEntry == null) _catalogFileEntry = new GUIStyle(EditorStyles.miniButton) { wordWrap = true };
                if (GUILayout.Toggle(_catalogFileSelection == index, new GUIContent(label, file.Hash), _catalogFileEntry, GUILayout.MinWidth(0))) _catalogFileSelection = index;
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(_catalogPreviewPage == 0)) if (GUILayout.Button(Text("Previous", "Trước"))) { _catalogPreviewPage--; _catalogFileSelection = _catalogPreviewPage * 10; }
                GUILayout.Label((_catalogPreviewPage + 1) + "/" + pages + " · " + files.Count);
                using (new EditorGUI.DisabledScope(_catalogPreviewPage == pages - 1)) if (GUILayout.Button(Text("Next", "Sau"))) { _catalogPreviewPage++; _catalogFileSelection = _catalogPreviewPage * 10; }
            }
            if (files.Count > 0)
            {
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    _catalogFileSelection = Mathf.Clamp(_catalogFileSelection, 0, files.Count - 1);
                    EditorGUILayout.LabelField(Text("SELECTED FILE", "TỆP ĐANG CHỌN"), EditorStyles.miniBoldLabel);
                    EditorGUILayout.LabelField(files[_catalogFileSelection].Path, EditorStyles.wordWrappedLabel);
                    EditorGUILayout.LabelField("SHA-256", files[_catalogFileSelection].Hash, EditorStyles.wordWrappedMiniLabel);
                    if (upload)
                    {
                        CatalogDelivery delivery = plan.Deliveries[_catalogFileSelection];
                        EditorGUILayout.SelectableLabel(delivery.Destination, EditorStyles.wordWrappedLabel, GUILayout.MinHeight(36));
                        if (!string.IsNullOrEmpty(delivery.ReadUrl)) EditorGUILayout.SelectableLabel(delivery.ReadUrl, EditorStyles.wordWrappedLabel, GUILayout.MinHeight(36));
                        EditorGUILayout.LabelField(delivery.Trigger == CatalogPublishTrigger.PlayerBuild ? Text("Build-only plan · inclusion is not observed here", "Kế hoạch chỉ khi build · không theo dõi kết quả build tại đây")
                            : Text("Planned transfer · see receipt for accepted/partial writes", "Kế hoạch truyền tệp · xem biên nhận để biết phần đã ghi"), EditorStyles.wordWrappedMiniLabel);
                    }
                }
            }
        }

        private void DrawCatalogPublicationActions(CatalogPlan plan)
        {
            CatalogPublicationAvailability state = CatalogPublicationState;
            string reason = CatalogPublicationReason(state);
            EditorGUILayout.HelpBox(reason, state == CatalogPublicationAvailability.Invalid || state == CatalogPublicationAvailability.Conflict ? MessageType.Warning : MessageType.Info);
            if (state == CatalogPublicationAvailability.BuildOnly || state == CatalogPublicationAvailability.NoManualFiles) return;
            using (new EditorGUI.DisabledScope(state != CatalogPublicationAvailability.Ready))
            {
                if (!GUILayout.Button(new GUIContent(Text("Publish selected catalog…", "Xuất bản catalog đang chọn…"), reason))) return;
            }
            PuzzleLevelCatalog catalog = CatalogSettingsDraftStore.Draft.catalogs.First(item => item.id == _catalogSelection);
            CatalogDelivery[] deliveries = plan.Deliveries.Where(item => item.Trigger == CatalogPublishTrigger.Manual).ToArray();
            string summary = catalog.name + " · " + catalog.branch + "\n" + deliveries.Length + Text(" prepared deliveries · ", " tệp đã chuẩn bị · ") + deliveries.Sum(item => item.Artifact.Size) + " B\n\n";
            string message = summary + Text(
                "Send these exact reviewed files to their configured manual destinations? Payloads precede catalogs. No automatic deletion. Cancellation can leave partial writes; Undo cannot roll them back. HTTP acceptance is not remote byte verification.",
                "Gửi các tệp chính xác đã kiểm tra tới đích thủ công? Dữ liệu trước catalog. Không tự xóa. Hủy có thể để lại dữ liệu đã ghi; Hoàn tác không thu hồi. HTTP chấp nhận không có nghĩa đã xác minh byte từ xa.");
            if (EditorUtility.DisplayDialog(Text("Publish exact prepared files", "Xuất các tệp đã chuẩn bị"), message, Text("Publish", "Xuất bản"), Text("Cancel", "Hủy"))) StartCatalogPublication();
        }

        // GUI callbacks own the task, cancellation and all exceptions; workers receive detached managed settings only.
        private void StartCatalogOperation(bool apply, bool refresh)
        {
            if (CatalogBusy) return;
            CancelCatalogReorder();
            _catalogPublishingId = null;
            _catalogOperationLabel = refresh ? Text("Refreshing Git sources · all catalogs", "Đang làm mới nguồn Git · toàn bộ catalog")
                : apply ? Text("Validating and applying configuration · all catalogs", "Đang kiểm tra và áp dụng cấu hình · toàn bộ catalog")
                : Text("Preparing exact files · all catalogs", "Đang chuẩn bị tệp chính xác · toàn bộ catalog");
            _catalogStatus = _catalogOperationLabel;
            _catalogStatusType = MessageType.Info;
            _catalogCancellation?.Dispose();
            _catalogCancellation = new CancellationTokenSource();
            int generation = ++_catalogGeneration;
            var snapshot = CatalogProjectActions.Snapshot(CatalogSettingsDraftStore.Draft);
            string json = JsonUtility.ToJson(snapshot);
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            _catalogOperation = RunCatalogOperationAsync(snapshot, json, projectRoot, generation, apply, refresh, _catalogCancellation.Token);
        }

        private async Task RunCatalogOperationAsync(PuzzleLevelCatalogDraft snapshot, string json, string projectRoot, int generation, bool apply, bool refresh, CancellationToken token)
        {
            try
            {
                if (refresh)
                    await Task.Run(async () =>
                    {
                        foreach (PuzzleLevelCatalog catalog in snapshot.catalogs.Where(item => item.enabled))
                            foreach (CatalogPluginEntry entry in catalog.collectors.Where(entry => entry.enabled))
                                if (entry.plugin is GitCatalogCollector git)
                                    await git.RefreshAsync(new CatalogPipelineContext(projectRoot, catalog.id, catalog.branch, token)).ConfigureAwait(false);
                    }, token);
                CatalogCollectionPlan plan = await Task.Run(() => CatalogPipeline.PrepareAsync(snapshot.catalogs, projectRoot, json, token), token);
                if (generation != _catalogGeneration || token.IsCancellationRequested || CatalogJson != json) return;
                _catalogPlan = plan;
                _catalogPreviewInvalidated = false;
                CatalogNavigation.ResultsExpanded = true;
                CatalogNavigation.ResultsTab = plan.IsValid ? 0 : 4;
                CatalogNavigation.ResultsScroll = Vector2.zero;
                if (apply && plan.IsValid)
                {
                    CatalogProjectActions.Apply(plan, CatalogSettingsDraftStore.Draft, CatalogSettingsDraftStore.Base);
                    CatalogSettingsDraftStore.Base = json;
                    CatalogSettingsDraftStore.Save();
                }
                _catalogStatus = !plan.IsValid ? Text("Preparation rejected; draft preserved.", "Chuẩn bị bị từ chối; giữ bản nháp.")
                    : apply ? Text("Configuration applied. Nothing published.", "Đã áp dụng cấu hình. Chưa xuất bản.")
                    : Text("Exact bytes prepared without publishing or changing a player build.", "Đã chuẩn bị byte chính xác, không xuất bản hay thay đổi bản build.");
                _catalogStatusType = plan.IsValid ? MessageType.Info : MessageType.Error;
            }
            catch (OperationCanceledException) { if (generation == _catalogGeneration) _catalogStatus = Text("Cancelled; draft preserved.", "Đã hủy; giữ bản nháp."); }
            catch (Exception exception)
            {
                if (generation == _catalogGeneration)
                {
                    _catalogStatus = exception.Message;
                    _catalogStatusType = MessageType.Error;
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(snapshot); Repaint(); }
        }

        private void StartCatalogPublication()
        {
            if (!CanPublishCatalog()) return;
            CancelCatalogReorder();
            _catalogCancellation?.Dispose();
            _catalogCancellation = new CancellationTokenSource();
            var receipt = new CatalogPublishReceipt();
            _catalogReceipts[_catalogSelection] = receipt;
            CatalogCollectionPlan plan = _catalogPlan;
            string selected = _catalogSelection;
            _catalogPublishingId = selected;
            PuzzleLevelCatalog catalog = CatalogSettingsDraftStore.Draft.catalogs.First(item => item.id == selected);
            _catalogOperationLabel = Text("Publishing · ", "Đang xuất bản · ") + catalog.name + " · " + catalog.branch
                + Text(". Cancel and wait before switching catalogs or settings tabs.", ". Hủy và chờ trước khi đổi catalog hoặc tab cài đặt.");
            _catalogStatus = Text("Publication receipt is shown with the selected catalog. Accepted writes are not reversible.", "Biên nhận hiển thị cùng catalog đang chọn. Không thể thu hồi dữ liệu đã ghi.");
            _catalogStatusType = MessageType.Info;
            _catalogReceiptPage = 0;
            CancellationToken token = _catalogCancellation.Token;
            _catalogOperation = Task.Run(() => CatalogPipeline.PublishAsync(plan, selected, receipt, token));
        }

        private bool CanPublishCatalog() => CatalogPublicationState == CatalogPublicationAvailability.Ready;

        private void CancelCatalogOperation()
        {
            CancelCatalogReorder();
            _catalogGeneration++;
            _catalogCancellation?.Cancel();
            if (CatalogBusy) _catalogStatus = Text("Cancellation requested; accepted writes may remain.", "Đã yêu cầu hủy; dữ liệu đã ghi có thể còn.");
        }

        private void InvalidateCatalogPlan()
        {
            _catalogPreviewInvalidated = true;
            _catalogObservedJson = CatalogJson;
            CancelCatalogOperation();
            CatalogSettingsDraftStore.Save();
        }

        private void DeactivateCatalogs()
        {
            CancelCatalogOperation();
            CancellationTokenSource cancellation = _catalogCancellation;
            _catalogCancellation = null;
            if (cancellation != null)
            {
                if (_catalogOperation != null && !_catalogOperation.IsCompleted)
                    _catalogOperation.ContinueWith(_ => cancellation.Dispose(), TaskScheduler.Default);
                else cancellation.Dispose();
            }
            _catalogSerialized?.Dispose();
            _catalogSerialized = null;
            CatalogSettingsDraftStore.Save();
        }

        private void HandleCatalogPlayModeChange(PlayModeStateChange state) => CancelCatalogOperation();
    }
}
