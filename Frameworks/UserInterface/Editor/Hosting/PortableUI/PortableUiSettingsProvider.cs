using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Com.Scheherazade.Common.UserInterface.Hosting.Editor
{
    public sealed class PortableUiSettingsProvider : SettingsProvider
    {
        public const string SettingsPage = "Project/Portable UI";
        private const string StylePath = "Assets/Plugins/Scheherazade/Frameworks/UserInterface/Editor/Hosting/PortableUI/PortableUiSettings.uss";
        private static readonly string[] Targets = { "StandaloneWindows64", "StandaloneOSX", "StandaloneLinux64", "Android", "iOS", "WebGL" };
        private PortableUiSettingsSession _session;
        private VisualElement _root, _body, _footer, _details;
        private Button _apply, _revert;
        private Label _state;
        private PortableUiInspection _inspection;
        private PortableUiArtifact _artifact;
        private PortableUiArtifact _defaultArtifact;
        private readonly List<Button> _savedActions = new List<Button>();
        private string _selected, _filter = "", _target, _message, _verification;
        private int _tab, _activation, _viewGeneration;
        private bool _committing;
        private PortableUiSettingsStore _store;
        private readonly string _sessionScope;
        private readonly bool _includeProjectDefault;
        private string SessionKey => _sessionScope ?? "PortableUI.Settings." + Application.dataPath;
        private PortableUiPackageProfile Selected => _session?.Draft.packages.Find(profile => profile.definitionGuid == _selected);

        public PortableUiSettingsProvider() : this(null, null) { }

        public PortableUiSettingsProvider(PortableUiSettingsStore store, string sessionScope, bool includeProjectDefault = true) : base(SettingsPage, SettingsScope.Project)
        {
            _store = store;
            _sessionScope = sessionScope;
            _includeProjectDefault = includeProjectDefault;
            label = "Portable UI";
            keywords = new HashSet<string>(new[] { "portable", "UI", "plugin", "bundle", "Lua", "release", "delivery", "cache", "prefab", "config" });
        }

        [SettingsProvider]
        public static SettingsProvider CreateSettingsProvider() => new PortableUiSettingsProvider();

        public override void OnActivate(string searchContext, VisualElement rootElement)
        {
            Detach();
            _root = rootElement;
            _root.Clear();
            _root.AddToClassList("portable-ui-root");
            _root.RemoveFromClassList("portable-ui-light");
            for (int index = _root.styleSheets.count - 1; index >= 0; index--)
            {
                StyleSheet existing = _root.styleSheets[index];
                if (existing != null && existing.name == "PortableUiTheme") _root.styleSheets.Remove(existing);
            }
            StyleSheet sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(StylePath);
            if (sheet != null && !_root.styleSheets.Contains(sheet)) _root.styleSheets.Add(sheet);
            try
            {
                if (_store == null) _store = PortableUiProjectSettings.instance;
                string saved = _store.ReadJson();
                string baseline = SessionState.GetString(SessionKey + ".baseline", saved);
                _session = new PortableUiSettingsSession(baseline, _includeProjectDefault ? PortableUiPackageActions.DefaultProfile : null);
                string draft = SessionState.GetString(SessionKey + ".draft", "");
                if (!string.IsNullOrEmpty(draft)) _session.RestoreDraft(draft);
                if (!_session.IsDirty) _session.Revert(saved);
                _selected = SessionState.GetString(SessionKey + ".selected", "");
                _tab = Mathf.Clamp(SessionState.GetInt(SessionKey + ".tab", 0), 0, 3);
                _target = SessionState.GetString(SessionKey + ".target", UIPluginCatalog.CurrentTarget);
                if (!Targets.Contains(_target)) _target = UIPluginCatalog.CurrentTarget;
                _filter = SessionState.GetString(SessionKey + ".filter", "");
                _root.RegisterCallback<GeometryChangedEvent>(HandleGeometry);
                _root.RegisterCallback<FocusInEvent>(HandleFocus);
                EditorApplication.projectChanged += HandleProjectChanged;
                EditorApplication.playModeStateChanged += HandlePlayMode;
                _store.Changed += HandleSettingsChanged;
                BuildPage();
            }
            catch (Exception error)
            {
                _root.Add(new HelpBox(T("Portable UI settings could not be read. Existing files were not changed: ",
                    "Không thể đọc thiết lập Portable UI. Tệp hiện có không bị thay đổi: ") + error.Message, HelpBoxMessageType.Error));
            }
        }

        public override void OnDeactivate()
        {
            SaveSession();
            Detach();
        }

        private void Detach()
        {
            ++_activation;
            EditorApplication.projectChanged -= HandleProjectChanged;
            EditorApplication.playModeStateChanged -= HandlePlayMode;
            if (_store != null) _store.Changed -= HandleSettingsChanged;
            _root?.UnregisterCallback<GeometryChangedEvent>(HandleGeometry);
            _root?.UnregisterCallback<FocusInEvent>(HandleFocus);
            _root = null;
            _body = _footer = _details = null;
            _apply = _revert = null;
            _state = null;
            _savedActions.Clear();
        }

        private void BuildPage()
        {
            if (_root == null || _session == null) return;
            _root.Clear();
            ++_viewGeneration;
            _details = null;
            _savedActions.Clear();
            var headerCard = Card(null, "portableHeader");
            var header = Row(null);
            header.Add(Text("Portable UI", "portableTitle", "portable-title"));
            header.Add(ActionButton(T("Documentation", "Tài liệu"), "portableDocs",
                () => EditorUtility.DisplayDialog("Portable UI", T(
                    "Select a package and platform. Apply settings, Validate, then build the shipped default or a private package. Runtime loading selects its platform automatically. Scene hosts and running UI are never changed here. Network delivery and signing are unavailable.",
                    "Chọn gói và nền tảng. Áp dụng thiết lập, Kiểm tra, rồi đóng gói mặc định hoặc bản riêng. Khi chạy, tự chọn nền tảng để tải. Trang này không đổi host trong cảnh hoặc UI đang chạy. Chưa có phân phối mạng và ký số."), T("Close", "Đóng"))));
            headerCard.Add(header);
            headerCard.Add(Text(T("Local UI packages · Platform builds · Host API 1",
                "Gói UI cục bộ · Đóng gói theo nền tảng · Host API 1"), "portableCapability"));
            _root.Add(headerCard);
            var tabs = new Toolbar { name = "portableTabs" };
            string[] names = { T("Packages", "Gói UI"), T("Delivery", "Phân phối"), T("Trust & Cache", "Tin cậy & Bộ nhớ đệm"), T("Diagnostics", "Chẩn đoán") };
            for (int index = 0; index < names.Length; index++)
            {
                int tab = index;
                var button = new ToolbarToggle { name = "portableTab" + index, text = names[index], value = index == _tab, focusable = true };
                int generation = _viewGeneration;
                button.RegisterValueChangedCallback(change =>
                {
                    if (_root == null || generation != _viewGeneration || !_root.Contains(button)) return;
                    if (!change.newValue) { button.SetValueWithoutNotify(tab == _tab); return; }
                    _tab = tab;
                    SaveSession();
                    BuildPage();
                });
                tabs.Add(button);
            }
            _root.Add(tabs);
            _body = new VisualElement { name = "portableBody" };
            _body.AddToClassList("portable-body");
            _root.Add(_body);
            if (_tab == 0) DrawPackages();
            else if (_tab == 1) DrawDelivery();
            else if (_tab == 2) DrawTrust();
            else DrawDiagnostics();
            if (_details != null)
            {
                string scrollKey = SessionKey + ".scroll." + (_selected ?? "");
                var scroll = _details as ScrollView;
                if (scroll != null)
                {
                    int generation = _viewGeneration;
                    float savedOffset = SessionState.GetFloat(scrollKey, 0);
                    scroll.contentContainer.RegisterCallbackOnce<GeometryChangedEvent>(_ =>
                        scroll.schedule.Execute(() =>
                        {
                            if (_root != null && generation == _viewGeneration) scroll.scrollOffset = new Vector2(0, savedOffset);
                        }));
                    scroll.verticalScroller.valueChanged += value => SessionState.SetFloat(scrollKey, value);
                }
            }
            _footer = Row("portableFooter");
            _state = Text("", "portableState");
            _state.AddToClassList("portable-grow");
            _footer.Add(_state);
            _revert = ActionButton(T("Revert", "Hoàn tác bản nháp"), "portableRevert", () => Run(() =>
            {
                _session.Revert(_store.ReadJson());
                _inspection = null;
                _message = T("Reloaded saved settings. Assets and running UI were not changed.", "Đã tải lại thiết lập đã lưu. Không thay đổi tài nguyên hoặc UI đang chạy.");
                SaveSession();
                BuildPage();
            }));
            _apply = ActionButton(T("Apply Settings", "Áp dụng thiết lập"), "portableApply", Apply);
            _apply.AddToClassList("primary");
            _footer.Add(_revert);
            _footer.Add(_apply);
            _root.Add(_footer);
            UpdateAvailability();
        }

        private void DrawPackages()
        {
            var split = Row("portableSplit");
            split.AddToClassList("portable-split");
            var browser = Card(T("Packages", "Gói UI"), "portableBrowser");
            browser.AddToClassList("portable-browser");
            var search = new ToolbarSearchField { name = "portableSearch", value = _filter };
            search.RegisterValueChangedCallback(change =>
            {
                if (_root == null || !_root.Contains(search)) return;
                _filter = change.newValue;
                SaveSession();
                RefreshPackageList(browser.Q<ListView>("portablePackageList"));
            });
            browser.Add(search);
            var list = new ListView { name = "portablePackageList", selectionType = SelectionType.Single, fixedItemHeight = 40 };
            list.AddToClassList("portable-package-list");
            list.makeItem = () => new Label();
            list.bindItem = (element, index) =>
            {
                var profile = (PortableUiPackageProfile)list.itemsSource[index];
                UIPluginDefinition definition = PortableUiPackageActions.Resolve(profile);
                string caption = definition != null ? definition.name : T("Missing definition", "Thiếu định nghĩa");
                string badge = PortableUiPackageActions.IsDefaultPackage(profile) ? T("Shipped default", "Gói mặc định đi kèm")
                    : profile.testOnly ? T("Test-only", "Chỉ thử nghiệm")
                    : _session.Draft.preferredPackageGuid == profile.definitionGuid ? T("Preferred", "Ưu tiên") : "";
                ((Label)element).text = caption + (badge.Length == 0 ? "" : "\n" + badge);
                element.tooltip = definition != null ? definition.PluginId : profile.definitionGuid;
            };
            int generation = _viewGeneration;
            list.selectionChanged += selection =>
            {
                if (_root == null || generation != _viewGeneration || !_root.Contains(list)) return;
                var profile = selection.OfType<PortableUiPackageProfile>().FirstOrDefault();
                if (profile == null || profile.definitionGuid == _selected) return;
                _selected = profile.definitionGuid;
                _inspection = null;
                _verification = null;
                SaveSession();
                BuildPage();
            };
            browser.Add(list);
            var add = new ObjectField(T("Definition", "Định nghĩa")) { name = "portableAddDefinition", objectType = typeof(UIPluginDefinition), allowSceneObjects = false };
            add.AddToClassList("portable-stacked-field");
            browser.Add(add);
            browser.Add(ActionButton(T("+ Add existing", "+ Thêm tài nguyên"), "portableAdd", () => Run(() =>
            {
                var definition = add.value as UIPluginDefinition;
                if (definition == null) throw new InvalidOperationException(T("Choose a saved definition asset first.", "Chọn tài nguyên định nghĩa đã lưu trước."));
                if (_session.Draft.packages.Count >= 64)
                    throw new InvalidOperationException(T("The registry is limited to 64 packages.", "Danh sách có giới hạn 64 gói."));
                string path = AssetDatabase.GetAssetPath(definition);
                string guid = AssetDatabase.AssetPathToGUID(path);
                if (_session.Draft.packages.Any(profile => profile.definitionGuid == guid))
                    throw new InvalidOperationException(T("This definition is already registered.", "Định nghĩa này đã được đăng ký."));
                _session.Draft.packages.Add(new PortableUiPackageProfile
                {
                    definitionGuid = guid,
                    bundleFile = string.IsNullOrEmpty(definition.PluginId) ? "plugin.bundle" : definition.PluginId + ".bundle",
                    testOnly = path.Contains("/Tests/") || path.Contains("/Fixtures/")
                });
                _selected = guid;
                _inspection = null;
                ChangedDraft(true);
            })));
            browser.Add(ActionButton(T("Create definition...", "Tạo định nghĩa..."), "portableCreate", CreateDefinition));
            split.Add(browser);
            _details = new ScrollView(ScrollViewMode.Vertical) { name = "portableDetails" };
            _details.AddToClassList("portable-details");
            split.Add(_details);
            _body.Add(split);
            if (Selected == null && _session.Draft.packages.Count != 0) _selected = _session.Draft.packages[0].definitionGuid;
            RefreshPackageList(list);
            DrawDetails();
        }

        private void RefreshPackageList(ListView list)
        {
            if (list == null) return;
            _root?.Q("portableBrowser")?.EnableInClassList("portable-browser-empty", _session.Draft.packages.Count == 0);
            var profiles = new List<PortableUiPackageProfile>();
            foreach (PortableUiPackageProfile profile in _session.Draft.packages)
            {
                UIPluginDefinition definition = PortableUiPackageActions.Resolve(profile);
                string caption = definition != null ? definition.name : T("Missing definition", "Thiếu định nghĩa");
                string id = definition != null ? definition.PluginId : profile.definitionGuid;
                if ((_filter ?? "").Length != 0 && (caption + " " + id).IndexOf(_filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                profiles.Add(profile);
            }
            list.itemsSource = profiles;
            list.SetSelectionWithoutNotify(new[] { profiles.FindIndex(profile => profile.definitionGuid == _selected) });
            list.RefreshItems();
        }

        private void DrawDetails()
        {
            _details.Clear();
            PortableUiPackageProfile profile = Selected;
            if (profile == null)
            {
                var empty = Card(null, "portableEmptyCard");
                empty.Add(Text(T("Register your first UI package", "Đăng ký gói UI đầu tiên"), "portableEmptyTitle", "portable-card-title"));
                empty.Add(Text(T("1. Choose an existing UIPluginDefinition in the Definition field.\n2. Add the package, then Apply Settings.\n3. Validate its contents and build for the intended platform.",
                    "1. Chọn UIPluginDefinition hiện có trong trường Định nghĩa.\n2. Thêm gói rồi Áp dụng thiết lập.\n3. Kiểm tra nội dung và đóng gói cho nền tảng mong muốn.")));
                empty.Add(Text(T("Definitions remain asset-owned. Nothing is created or saved until you explicitly request it.",
                    "Định nghĩa vẫn thuộc tài nguyên. Không tạo hoặc lưu gì cho đến khi bạn yêu cầu rõ ràng."), null, "portable-muted"));
                _details.Add(empty);
                return;
            }
            UIPluginDefinition definition = PortableUiPackageActions.Resolve(profile);
            bool shippedDefault = PortableUiPackageActions.IsDefaultPackage(profile);
            var identity = Card(null, "portableIdentityCard");
            var identityHeading = Row(null);
            identityHeading.Add(Text(definition != null ? definition.name : T("Missing definition", "Thiếu định nghĩa"), "portablePackageTitle", "portable-card-title"));
            identityHeading.Add(Text(shippedDefault ? T("Shipped default", "Gói mặc định đi kèm")
                : profile.testOnly ? T("Test-only", "Chỉ thử nghiệm") : T("Optional package", "Gói tùy chọn"), "portablePackageRole", "portable-badge"));
            identity.Add(identityHeading);
            identity.Add(Text(definition != null ? definition.PluginId + "  /  " + definition.AdapterId : profile.definitionGuid, "portableIdentity", "portable-mono"));
            var objectField = new ObjectField(T("Definition", "Định nghĩa")) { name = "portableDefinition", objectType = typeof(UIPluginDefinition), allowSceneObjects = false, value = definition };
            objectField.SetEnabled(false);
            identity.Add(objectField);
            var definitionActions = Row("portableDefinitionActions");
            if (definition != null)
            {
                definitionActions.Add(ActionButton(T("Open definition", "Mở định nghĩa"), "portableOpenDefinition", () => { Selection.activeObject = definition; EditorGUIUtility.PingObject(definition); }));
                definitionActions.Add(ActionButton(T("Authoring preview", "Xem bản tác giả"), "portableAuthoringPreview", () => { if (definition.Prefab != null) AssetDatabase.OpenAsset(definition.Prefab); }));
                identity.Add(Text(T("Host API: ", "Host API: ") + definition.HostApiVersion + " · " + T("Root: ", "Gốc: ") + definition.RootName));
            }
            definitionActions.Add(SavedAction(T("Validate", "Kiểm tra"), "portableValidate", ValidateSelected));
            identity.Add(definitionActions);
            identity.Add(Text(T("Definition-owned content. Authoring preview does not verify bundle loading or Lua execution.",
                "Nội dung thuộc định nghĩa. Xem bản tác giả không xác minh việc tải bundle hoặc chạy Lua."), null, "portable-muted"));
            _details.Add(identity);

            var platform = Card(T("Platform & loading", "Nền tảng & tải gói"), "portablePlatformCard");
            var target = new DropdownField(T("Build target", "Nền tảng đóng gói"), Targets.ToList(), _target) { name = "portableTarget" };
            target.RegisterValueChangedCallback(change =>
            {
                if (_root == null || !_root.Contains(target)) return;
                _target = change.newValue; _artifact = null; _verification = null; SaveSession(); BuildPage();
            });
            platform.Add(target);
            platform.Add(Text(T("Automatic loading · This Editor loads ", "Tải tự động · Editor này tải ") + UIPluginCatalog.CurrentTarget,
                "portableRuntimePlatform"));
            platform.Add(Text(T("Build selection only; it does not switch the active Editor target or override runtime loading.",
                "Chỉ chọn nền tảng để đóng gói; không đổi nền tảng Editor đang hoạt động hoặc ghi đè việc tải khi chạy."), null, "portable-muted"));
            _details.Add(platform);

            var buildCards = Row("portableBuildCards");
            buildCards.AddToClassList("portable-card-grid");
            if (shippedDefault) DrawShippedDefault(profile, buildCards);
            var build = Card(T("Private build", "Bản đóng gói riêng"), "portableBuild");
            build.AddToClassList("portable-build-card");
            build.Add(Text(T("Versioned output outside Assets. Does not replace the shipped default.",
                "Đầu ra có phiên bản, nằm ngoài Assets. Không thay thế gói mặc định.")));
            AddDraftField(build, T("Version", "Phiên bản"), "portableVersion", profile.version, value => profile.version = value);
            AddDraftField(build, T("Bundle file", "Tên tệp gói"), "portableBundleFile", profile.bundleFile, value => profile.bundleFile = value);
            AddDraftField(build, T("Output root", "Thư mục đầu ra"), "portableOutput", _session.Draft.outputRoot, value => _session.Draft.outputRoot = value);
            build.Add(Text(T("Target folder: ", "Thư mục nền tảng: ") + _target, "portablePrivateTarget", "portable-mono"));
            var actions = Row("portablePackageActions");
            actions.Add(SavedAction(T("Build Bundle", "Đóng gói"), "portableBuildBundle", BuildSelected));
            actions.Add(SavedAction(T("Inspect Built Package", "Kiểm tra gói đã tạo"), "portableVerify", VerifySelected));
            build.Add(actions);
            buildCards.Add(build);
            _details.Add(buildCards);

            DrawPrivateArtifact(profile);
            var contents = Section(T("Contents", "Nội dung"), "portableContents", false);
            contents.Add(Text(T("Referenced assets only. Validate to refresh dependencies and packaged Lua modules.",
                "Chỉ gồm tài nguyên được tham chiếu. Kiểm tra để cập nhật phụ thuộc và module Lua đóng gói.")));
            if (definition != null) contents.Add(Text(T("Prefab: ", "Prefab: ") + AssetDatabase.GetAssetPath(definition.Prefab), null, "portable-mono"));
            if (_inspection != null)
                foreach (string line in _inspection.Contents) contents.Add(Text(line, null, "portable-mono"));
            else contents.Add(Text(T("Not inspected yet.", "Chưa kiểm tra."), null, "portable-muted"));
            _details.Add(contents);

            var preferences = Section(T("Tool preferences", "Tùy chọn công cụ"), "portablePreferences", false);
            var role = new Toggle(T("Test-only (never preferred)", "Chỉ thử nghiệm (không ưu tiên)")) { name = "portableTestOnly", value = profile.testOnly };
            role.RegisterValueChangedCallback(change =>
            {
                if (_root == null || !_root.Contains(role)) return;
                profile.testOnly = change.newValue;
                if (profile.testOnly && _session.Draft.preferredPackageGuid == profile.definitionGuid) _session.Draft.preferredPackageGuid = null;
                ChangedDraft(false);
            });
            preferences.Add(role);
            role.SetEnabled(!shippedDefault || profile.testOnly);
            var preferred = new Toggle(T("Preferred package for this tool", "Gói ưu tiên cho công cụ này")) { name = "portablePreferred", value = _session.Draft.preferredPackageGuid == profile.definitionGuid };
            preferred.SetEnabled(!profile.testOnly);
            preferred.RegisterValueChangedCallback(change =>
            {
                if (_root == null || !_root.Contains(preferred)) return;
                if (profile.testOnly) return;
                _session.Draft.preferredPackageGuid = change.newValue ? profile.definitionGuid : null;
                ChangedDraft(false);
            });
            preferences.Add(preferred);
            preferences.Add(Text(T("These preferences do not change scene hosts, Player build entry points or the running UI.",
                "Tùy chọn này không thay đổi host trong cảnh, cảnh khởi động Player hoặc UI đang chạy."), null, "portable-muted"));
            _details.Add(preferences);
            Button remove = ActionButton(T("Remove registration...", "Bỏ đăng ký..."), "portableRemove", () =>
            {
                if (!EditorUtility.DisplayDialog("Portable UI", T("Remove this registration? Definition, source assets and build files will not be deleted.",
                    "Bỏ đăng ký này? Không xóa định nghĩa, tài nguyên nguồn hoặc tệp đóng gói."), T("Remove", "Bỏ đăng ký"), T("Cancel", "Hủy"))) return;
                _session.Draft.packages.Remove(profile);
                if (_session.Draft.preferredPackageGuid == profile.definitionGuid) _session.Draft.preferredPackageGuid = null;
                _selected = null;
                _inspection = null;
                ChangedDraft(true);
            });
            remove.AddToClassList("danger");
            remove.SetEnabled(!shippedDefault);
            if (shippedDefault) remove.tooltip = T("The application registers its shipped default. It cannot be removed from this catalog.",
                "Ứng dụng đăng ký gói mặc định đi kèm. Không thể bỏ gói này khỏi catalog.");
            preferences.Add(remove);
        }

        private void DrawPrivateArtifact(PortableUiPackageProfile profile)
        {
            try { _artifact = PortableUiPackageActions.ReadArtifact(profile.definitionGuid, _target); }
            catch (Exception error) { _message = error.Message; }
            var artifact = Section(T("Private build artifact", "Kết quả đóng gói riêng"), "portableArtifact", true);
            if (_artifact == null) artifact.Add(Text(T("No recorded build for this package and target.", "Chưa có bản đóng gói cho gói và nền tảng này.")));
            else
            {
                artifact.Add(Text(_artifact.target + " · " + _artifact.builtUtc));
                artifact.Add(Text(_artifact.sizeBytes + " bytes · CRC " + _artifact.crc));
                artifact.Add(Text("SHA-256 " + _artifact.sha256, null, "portable-mono"));
                artifact.Add(Text(_artifact.bundlePath, null, "portable-mono"));
                PortableUiArtifact captured = _artifact;
                artifact.Add(ActionButton(T("Open output", "Mở đầu ra"), "portableOpenOutput", () => EditorUtility.RevealInFinder(captured.bundlePath)));
                artifact.Add(ActionButton(T("Copy report", "Sao chép báo cáo"), "portableCopyReport", () => EditorGUIUtility.systemCopyBuffer = JsonUtility.ToJson(captured, true)));
            }
            artifact.Add(Text(_verification ?? T("Not runtime-tested. Validate before inspecting artifact freshness.", "Chưa thử nghiệm khi chạy. Kiểm tra trước để đánh giá độ mới của bản đóng gói."), "portableVerification"));
            var export = ActionButton(T("Export Signed Release...", "Xuất bản phát hành có chữ ký..."), "portableExport", () => { });
            export.SetEnabled(false);
            export.tooltip = T("External signing and remote release publishing are not implemented. Local builds remain usable.", "Chưa triển khai ký số bên ngoài và phát hành từ xa. Gói cục bộ vẫn dùng được.");
            artifact.Add(export);
            artifact.Add(Text(export.tooltip, null, "portable-muted"));
            _details.Add(artifact);
        }

        private void DrawShippedDefault(PortableUiPackageProfile profile, VisualElement parent)
        {
            var section = Card(T("Shipped default", "Gói mặc định đi kèm"), "portableShippedDefault");
            section.AddToClassList("portable-build-card");
            var registration = PortableUiPackageActions.DefaultPackage;
            section.Add(Text(T("Application-owned pack. Updates only ", "Gói thuộc ứng dụng. Chỉ cập nhật ") + _target
                + T("; other platforms are preserved.", "; giữ nguyên các nền tảng khác.")));
            section.Add(Text(Path.Combine(PortableUiPackageActions.ShippedOutputFolder(_target), registration.BundleFile), "portableShippedPath", "portable-mono"));
            section.Add(Text(T("Destination is registered by the application, not the private output root.",
                "Đích do ứng dụng đăng ký, không dùng thư mục đầu ra riêng."), null, "portable-muted"));
            var actions = Row(null);
            actions.Add(SavedAction(T("Build Shipped Default", "Đóng gói mặc định"), "portableBuildDefault", () =>
            {
                if (!EditorUtility.DisplayDialog("Portable UI", T("Replace the shipped default bundle and catalog for ", "Thay thế bundle và catalog mặc định cho ")
                    + _target + "?\n" + Path.Combine(PortableUiPackageActions.ShippedOutputFolder(_target), registration.BundleFile),
                    T("Build", "Đóng gói"), T("Cancel", "Hủy"))) return;
                _defaultArtifact = PortableUiPackageActions.BuildShippedDefault(_session.Draft, Selected, (BuildTarget)Enum.Parse(typeof(BuildTarget), _target));
                _message = T("Shipped default built. Running UI and scene hosts were not changed.", "Đã đóng gói mặc định. Không thay đổi UI đang chạy hoặc host trong cảnh.");
                BuildPage();
            }));
            actions.Add(SavedAction(T("Inspect Shipped Default", "Kiểm tra gói mặc định"), "portableVerifyDefault", () =>
            {
                PortableUiInspection inspection = PortableUiPackageActions.Inspect(PortableUiPackageActions.Resolve(Selected));
                if (!inspection.Valid || !PortableUiPackageActions.IsCurrent(_defaultArtifact, _session.Draft, Selected, inspection.InputHash, _target))
                    throw new InvalidOperationException(T("The shipped default is stale or missing. Build it first.", "Gói mặc định cũ hoặc thiếu. Hãy đóng gói trước."));
                _message = PortableUiPackageActions.Verify(_defaultArtifact);
                BuildPage();
            }));
            section.Add(actions);
            try { _defaultArtifact = PortableUiPackageActions.ReadArtifact(profile.definitionGuid, _target, true); }
            catch (Exception error) { _defaultArtifact = null; _message = error.Message; }
            section.Add(Text(_defaultArtifact == null ? T("No recorded shipped-default build for this target.", "Chưa có báo cáo đóng gói mặc định cho nền tảng này.")
                : _defaultArtifact.builtUtc + "\nSHA-256 " + _defaultArtifact.sha256, "portableDefaultArtifact"));
            parent.Add(section);
        }

        private void DrawDelivery()
        {
            var scroll = new ScrollView();
            _body.Add(scroll);
            var local = Card(T("Local delivery", "Phân phối cục bộ"), "portableLocalDeliveryCard");
            local.Add(Text(T("StreamingAssets packages · Automatic platform selection",
                "Gói trong StreamingAssets · Tự chọn nền tảng")));
            local.Add(Text(T("Scene hosts keep their logical catalog paths. Build the required platform from Packages.",
                "Host trong cảnh giữ đường dẫn catalog logic. Đóng gói nền tảng cần dùng trong tab Gói UI."), null, "portable-muted"));
            var mode = new DropdownField(T("Delivery mode", "Chế độ phân phối"), new List<string> { T("Shipped only", "Chỉ gói đi kèm"), T("Network + verified cache + shipped fallback", "Mạng + bộ đệm xác minh + gói dự phòng") }, 0);
            mode.SetEnabled(false);
            local.Add(mode);
            scroll.Add(local);
            var remote = Card(T("Remote delivery · Unavailable", "Phân phối từ xa · Chưa có"), "portableRemoteDeliveryCard");
            DisabledField(remote, T("HTTPS release endpoint", "Địa chỉ HTTPS phát hành"), "https://...");
            DisabledField(remote, T("Activation boundary", "Thời điểm kích hoạt"), T("Next startup / new session only", "Lần khởi động / phiên mới tiếp theo"));
            DisabledField(remote, T("Recovery", "Khôi phục"), T("Verified compatible cache, then shipped default", "Bộ đệm tương thích đã xác minh, rồi gói đi kèm"));
            remote.Add(Text(T("Unavailable: verified downloader, cache selection and game startup configuration binding. No automatic downloads or hot-swapping.",
                "Chưa có: tải có xác minh, chọn bộ đệm và gắn cấu hình vào khởi động game. Không tự tải hoặc đổi UI trực tiếp."), null, "portable-muted"));
            scroll.Add(remote);
        }

        private void DrawTrust()
        {
            var scroll = new ScrollView();
            _body.Add(scroll);
            var publisher = Card(T("Publisher trust · Unavailable", "Tin cậy nhà phát hành · Chưa có"), "portablePublisherCard");
            publisher.Add(Text(T("Signature verification and an external signer are not installed. No private keys, passwords or tokens are stored by this page.",
                "Chưa có xác minh chữ ký và bộ ký bên ngoài. Trang không lưu khóa riêng, mật khẩu hoặc token.")));
            DisabledField(publisher, T("Trusted key ID", "ID khóa tin cậy"), T("Not configured", "Chưa cấu hình"));
            DisabledField(publisher, T("Public fingerprint", "Dấu vân tay công khai"), "—");
            DisabledField(publisher, T("External signer", "Bộ ký bên ngoài"), T("Unavailable", "Chưa có"));
            scroll.Add(publisher);
            var cache = Card(T("Runtime cache · Unavailable", "Bộ đệm runtime · Chưa có"), "portableCacheCard");
            DisabledField(cache, T("Runtime cache", "Bộ đệm runtime"), T("Unavailable until delivery is implemented", "Chưa có cho đến khi triển khai phân phối"));
            var clear = ActionButton(T("Remove unused cached releases", "Xóa bản phát hành đệm không dùng"), "portableClearCache", () => { });
            clear.SetEnabled(false);
            cache.Add(clear);
            cache.Add(Text(T("Local build reports are not a trusted runtime cache. CRC and SHA-256 do not authenticate a publisher.",
                "Báo cáo đóng gói cục bộ không phải bộ đệm runtime tin cậy. CRC và SHA-256 không xác thực nhà phát hành."), null, "portable-muted"));
            scroll.Add(cache);
        }

        private void DrawDiagnostics()
        {
            var scroll = new ScrollView();
            _body.Add(scroll);
            var diagnostics = Card(T("Diagnostics", "Chẩn đoán"), "portableDiagnosticsCard");
            scroll.Add(diagnostics);
            diagnostics.Add(Text(T("Validate a selected package in Packages. Results are tied to that input snapshot, not a claim of runtime readiness.",
                "Kiểm tra gói đã chọn trong Gói UI. Kết quả gắn với ảnh chụp đầu vào, không khẳng định sẵn sàng khi chạy.")));
            string[] gates =
            {
                T("Definition / dependencies: ", "Định nghĩa / phụ thuộc: ") + (_inspection == null ? T("Not checked", "Chưa kiểm tra") : _inspection.Valid ? T("Valid at inspection", "Hợp lệ lúc kiểm tra") : T("Blocked", "Bị chặn")),
                T("Host API: validate definition; adapter registration requires the application registry.", "Host API: kiểm tra định nghĩa; đăng ký adapter cần registry của ứng dụng."),
                T("Game integration: Not verified. Mounting a generic plugin does not prove compatibility with the game's Home bindings.", "Tích hợp game: Chưa xác minh. Gắn plugin chung không chứng minh tương thích với liên kết Home của game."),
                T("Publisher signature: Unavailable", "Chữ ký nhà phát hành: Chưa có"),
                T("Runtime observation: Not connected. No scene or running UI is changed here.", "Quan sát runtime: Chưa kết nối. Không thay đổi cảnh hoặc UI đang chạy ở đây.")
            };
            var filter = new ToolbarSearchField { name = "portableDiagnosticFilter" };
            diagnostics.Add(filter);
            var table = new VisualElement { name = "portableDiagnosticTable" };
            diagnostics.Add(table);
            Action redraw = () =>
            {
                table.Clear();
                var heading = Row("portableDiagnosticHeading");
                heading.AddToClassList("portable-diagnostic-heading");
                heading.Add(Text(T("Check / Package / Target", "Kiểm tra / Gói / Nền tảng"), null, "portable-diagnostic-check"));
                heading.Add(Text(T("Result", "Kết quả"), null, "portable-grow"));
                table.Add(heading);
                var lines = new List<string>(gates);
                if (_inspection != null) lines.AddRange(_inspection.Issues);
                foreach (string line in lines)
                {
                    if (!string.IsNullOrEmpty(filter.value) && line.IndexOf(filter.value, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    var row = Row(null);
                    row.AddToClassList("portable-diagnostic-row");
                    int separator = line.IndexOf(':');
                    row.Add(Text((separator >= 0 ? line.Substring(0, separator) : T("Issue", "Vấn đề")) + "\n"
                        + (Selected != null ? AssetDatabase.GUIDToAssetPath(Selected.definitionGuid) : "—") + "\n" + _target, null, "portable-diagnostic-check"));
                    row.Add(Text(separator >= 0 ? line.Substring(separator + 1).Trim() : line, null, "portable-grow"));
                    if (Selected != null)
                        row.Add(ActionButton(T("Locate", "Định vị"), null, () =>
                        {
                            UIPluginDefinition definition = PortableUiPackageActions.Resolve(Selected);
                            if (definition != null) EditorGUIUtility.PingObject(definition);
                        }));
                    table.Add(row);
                }
            };
            filter.RegisterValueChangedCallback(_ => { if (_root != null && _root.Contains(filter)) redraw(); });
            redraw();
            if (!string.IsNullOrEmpty(_verification)) diagnostics.Add(Text(_verification));
            if (!string.IsNullOrEmpty(_message)) diagnostics.Add(new HelpBox(_message, HelpBoxMessageType.Info));
            diagnostics.Add(ActionButton(T("Copy diagnostics", "Sao chép chẩn đoán"), "portableCopyDiagnostics",
                () => EditorGUIUtility.systemCopyBuffer = string.Join("\n", gates) + "\n" + _message + "\n" + _verification));
        }

        private void ValidateSelected()
        {
            _inspection = PortableUiPackageActions.Inspect(PortableUiPackageActions.Resolve(Selected));
            _verification = null;
            _message = _inspection.Valid ? T("Definition valid. Adapter and game integration remain unverified.",
                "Định nghĩa hợp lệ. Adapter và tích hợp game vẫn chưa được xác minh.") : string.Join("\n", _inspection.Issues);
            if (_artifact != null && Selected != null)
                _message += "\n" + (PortableUiPackageActions.IsCurrent(_artifact, _session.Draft, Selected, _inspection.InputHash, _target)
                    ? T("Artifact matches inspected inputs.", "Bản đóng gói khớp đầu vào đã kiểm tra.")
                    : T("Artifact is stale or missing. Rebuild before use.", "Bản đóng gói cũ hoặc thiếu. Đóng gói lại trước khi dùng."));
            BuildPage();
        }

        private void BuildSelected()
        {
            var target = (BuildTarget)Enum.Parse(typeof(BuildTarget), _target);
            _artifact = PortableUiPackageActions.Build(_session.Draft, Selected, target);
            _inspection = PortableUiPackageActions.Inspect(PortableUiPackageActions.Resolve(Selected));
            _verification = null;
            _message = T("Native bundle built. This is not runtime initialization or publisher verification.",
                "Đã đóng gói native. Đây không phải khởi tạo runtime hoặc xác minh nhà phát hành.");
            BuildPage();
        }

        private void VerifySelected()
        {
            _inspection = PortableUiPackageActions.Inspect(PortableUiPackageActions.Resolve(Selected));
            if (!_inspection.Valid || !PortableUiPackageActions.IsCurrent(_artifact, _session.Draft, Selected, _inspection.InputHash, _target))
                throw new InvalidOperationException(T("Artifact is stale, missing or invalid. Validate and rebuild first.",
                    "Bản đóng gói cũ, thiếu hoặc không hợp lệ. Kiểm tra và đóng gói lại trước."));
            _verification = PortableUiPackageActions.Verify(_artifact);
            _message = _verification;
            BuildPage();
        }

        private void Apply() => Run(() =>
        {
            _committing = true;
            try
            {
                _store.Commit(_session.Draft, _session.ExpectedRevision);
                _session.Revert(_store.ReadJson());
                _message = T("Settings saved. Scene hosts and active UI were not changed.", "Đã lưu thiết lập. Không thay đổi host trong cảnh hoặc UI hiện tại.");
                SaveSession();
            }
            finally { _committing = false; }
            BuildPage();
        });

        private void CreateDefinition() => Run(() =>
        {
            if (PortableUiPackageActions.IsBusy) throw new InvalidOperationException(T("Wait for an idle Editor.", "Chờ Editor rảnh."));
            string path = EditorUtility.SaveFilePanelInProject(T("Create UI plugin definition", "Tạo định nghĩa plugin UI"), "UIPlugin", "asset", T("Choose a new asset path. No existing asset will be overwritten.", "Chọn đường dẫn mới. Không ghi đè tài nguyên hiện có."));
            if (string.IsNullOrEmpty(path)) return;
            if (File.Exists(path)) throw new IOException(T("Refusing to overwrite an existing asset.", "Không ghi đè tài nguyên hiện có."));
            var definition = ScriptableObject.CreateInstance<UIPluginDefinition>();
            try { AssetDatabase.CreateAsset(definition, path); }
            catch { UnityEngine.Object.DestroyImmediate(definition); throw; }
            Selection.activeObject = definition;
            _message = T("Definition created. Configure its prefab and Lua modules in the Inspector, then add it here.",
                "Đã tạo định nghĩa. Cấu hình prefab và module Lua trong Inspector rồi thêm vào đây.");
            UpdateAvailability();
        });

        private void ChangedDraft(bool rebuild)
        {
            _message = null;
            SaveSession();
            if (rebuild) BuildPage();
            else UpdateAvailability();
            RefreshPackageList(_root?.Q<ListView>("portablePackageList"));
        }

        private void UpdateAvailability()
        {
            if (_root == null || _session == null || _state == null) return;
            bool stale;
            try { stale = _session.IsStale(_store.ReadJson()); }
            catch (Exception error) { stale = true; _message = error.Message; }
            bool busy = PortableUiPackageActions.IsBusy;
            _apply.SetEnabled(_session.IsDirty && !stale && !busy);
            _revert.SetEnabled(_session.IsDirty || stale);
            foreach (Button action in _savedActions)
            {
                bool allowed = Selected != null && !_session.IsDirty && !stale && !busy;
                if (action.name == "portableVerify") allowed &= _artifact != null && _target == UIPluginCatalog.CurrentTarget;
                if (action.name == "portableBuildDefault") allowed &= PortableUiPackageActions.IsDefaultPackage(Selected) && !Selected.testOnly;
                if (action.name == "portableVerifyDefault") allowed &= _defaultArtifact != null && _target == UIPluginCatalog.CurrentTarget && !Selected.testOnly;
                action.SetEnabled(allowed);
                action.tooltip = T("Requires applied settings and an idle Editor. Native inspection requires the Editor platform.",
                    "Cần áp dụng thiết lập và Editor rảnh. Kiểm tra native cần nền tảng Editor.");
            }
            _state.text = stale ? T("Changed elsewhere · draft retained · Revert to reload", "Đã đổi bên ngoài · giữ bản nháp · Hoàn tác để tải lại")
                : _message ?? _store.LastError
                ?? (_session.IsDirty ? T("Unapplied settings · Build/Inspect disabled", "Chưa áp dụng · Tắt Đóng gói/Kiểm tra")
                    : T("No unapplied changes · Local packages only", "Không có thay đổi chưa áp dụng · Chỉ gói cục bộ"));
            _root.EnableInClassList("portable-dirty", _session.IsDirty || stale);
            if (_details != null)
            {
                Toggle testOnly = _details.Q<Toggle>("portableTestOnly");
                if (testOnly != null) testOnly.SetEnabled(!PortableUiPackageActions.IsDefaultPackage(Selected) || Selected.testOnly);
                Label role = _details.Q<Label>("portablePackageRole");
                if (role != null) role.text = PortableUiPackageActions.IsDefaultPackage(Selected) ? T("Shipped default", "Gói mặc định đi kèm")
                    : Selected != null && Selected.testOnly ? T("Test-only", "Chỉ thử nghiệm") : T("Optional package", "Gói tùy chọn");
                Toggle preferred = _details.Q<Toggle>("portablePreferred");
                if (preferred != null)
                {
                    preferred.SetEnabled(Selected != null && !Selected.testOnly);
                    preferred.SetValueWithoutNotify(Selected != null && _session.Draft.preferredPackageGuid == Selected.definitionGuid);
                }
            }
        }

        private void HandleSettingsChanged()
        {
            if (_root == null || _committing) return;
            if (!_session.IsDirty) _session.Revert(_store.ReadJson());
            SaveSession();
            BuildPage();
        }

        private void HandleProjectChanged()
        {
            if (_root == null) return;
            _inspection = null;
            _verification = null;
            _message = T("Assets changed. Previous inspection is stale; Validate again.", "Tài nguyên đã đổi. Kết quả cũ hết hiệu lực; Kiểm tra lại.");
            BuildPage();
        }

        private void HandlePlayMode(PlayModeStateChange state) => UpdateAvailability();
        private void HandleFocus(FocusInEvent change) => UpdateAvailability();

        private void HandleGeometry(GeometryChangedEvent change)
            => _root?.EnableInClassList("portable-narrow", change.newRect.width < 640);

        private void SaveSession()
        {
            if (_session == null) return;
            SessionState.SetString(SessionKey + ".baseline", _session.BaselineJson);
            SessionState.SetString(SessionKey + ".draft", JsonUtility.ToJson(_session.Draft));
            SessionState.SetString(SessionKey + ".selected", _selected ?? "");
            SessionState.SetString(SessionKey + ".target", _target ?? UIPluginCatalog.CurrentTarget);
            SessionState.SetString(SessionKey + ".filter", _filter ?? "");
            SessionState.SetInt(SessionKey + ".tab", _tab);
        }

        private void AddDraftField(VisualElement parent, string label, string name, string value, Action<string> set)
        {
            var field = new TextField(label) { name = name, value = value };
            field.RegisterValueChangedCallback(change =>
            {
                if (_root == null || !_root.Contains(field)) return;
                set(change.newValue); ChangedDraft(false);
            });
            parent.Add(field);
        }

        private Foldout Section(string text, string name, bool expanded)
        {
            string key = SessionKey + ".foldout." + (_selected ?? "") + "." + name;
            var foldout = new Foldout { text = text, name = name, value = SessionState.GetBool(key, expanded) };
            foldout.AddToClassList(HelpBox.ussClassName);
            foldout.AddToClassList("portable-card");
            foldout.AddToClassList("portable-foldout-card");
            foldout.RegisterValueChangedCallback(change =>
            {
                if (_root != null && _root.Contains(foldout) && ReferenceEquals(change.target, foldout))
                    SessionState.SetBool(key, change.newValue);
            });
            return foldout;
        }

        private Button SavedAction(string text, string name, Action action)
        {
            Button button = ActionButton(text, name, () => Run(() =>
            {
                if (_session.IsDirty || _session.IsStale(_store.ReadJson()) || PortableUiPackageActions.IsBusy)
                    throw new InvalidOperationException(T("Apply or revert settings and wait for an idle Editor.", "Áp dụng hoặc hoàn tác thiết lập và chờ Editor rảnh."));
                action();
            }));
            _savedActions.Add(button);
            return button;
        }

        private void Run(Action action)
        {
            try { action(); }
            catch (Exception error) { _message = T("Operation failed: ", "Thao tác thất bại: ") + error.Message; }
            UpdateAvailability();
        }

        private Button ActionButton(string text, string name, Action action)
        {
            int activation = _activation;
            int generation = _viewGeneration;
            var button = new Button(() => { if (_root != null && activation == _activation && generation == _viewGeneration) action(); }) { name = name, text = text };
            button.AddToClassList("portable-action");
            return button;
        }

        private static VisualElement Row(string name)
        {
            var row = new VisualElement { name = name };
            row.AddToClassList("portable-row");
            return row;
        }

        private static Box Card(string title, string name)
        {
            var card = new Box { name = name };
            card.AddToClassList(HelpBox.ussClassName);
            card.AddToClassList("portable-card");
            if (!string.IsNullOrEmpty(title)) card.Add(Text(title, null, "portable-card-title"));
            return card;
        }

        private static Label Text(string text, string name = null, string className = null)
        {
            var label = new Label(text) { name = name };
            label.AddToClassList("portable-label");
            if (className != null) label.AddToClassList(className);
            return label;
        }

        private static void DisabledField(VisualElement parent, string label, string value)
        {
            var field = new TextField(label) { value = value };
            field.SetEnabled(false);
            parent.Add(field);
        }

        private static string T(string english, string vietnamese)
            => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "vi" ? vietnamese : english;
    }
}
