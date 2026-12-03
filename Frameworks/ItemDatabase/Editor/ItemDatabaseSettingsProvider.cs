using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Com.Scheherazade.Common.Editor.Toolkit;
using Com.Scheherazade.Common.ItemDatabase;
using Com.Scheherazade.Common.Logging;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace Com.Scheherazade.Common.ItemDatabase.Editor
{
    /// <summary>
    /// Project Settings > Frameworks > Item Database.
    /// Card-based management of item definitions, discoverable tags,
    /// the middleware pipeline, and a read-only configuration preview.
    /// </summary>
    internal sealed partial class ItemDatabaseSettingsProvider : SettingsProvider
    {
        #region Constants

        private const string ConfigAssetPath =
            "Assets/Resources/Integration/Managers/ItemDatabaseConfiguration.asset";

        private const string ConfigFolder =
            "Assets/Resources/Integration/Managers";

        private const string TabPrefKey =
            "ItemDatabaseSettingsProvider_SelectedTab";

        private const string OwnerFilterPrefKey =
            "ItemDatabaseSettingsProvider_OwnerFilter";

        private static readonly string[] TabNames =
            { L10n.Tr("Definitions"), L10n.Tr("Tags"), L10n.Tr("Middlewares"),
              L10n.Tr("Validation"), L10n.Tr("Live Preview") };

        private static readonly string[] DefinitionSortOptions =
            { L10n.Tr("ID (A-Z)"), L10n.Tr("ID (Z-A)"), L10n.Tr("Most Direct Issues"), L10n.Tr("Tag Count") };

        #endregion

        #region Private Fields

        private ItemDatabaseConfiguration _config;
        private int _selectedTabIndex;
        private int _ownerFilterIndex;
        private readonly Vector2[] _tabScrollPositions = new Vector2[TabNames.Length];
        private float _contentWidth;
        private float _measuredWidth;
        private bool _showValidationActions;
        private bool _focusNavigation;
        private static GUIStyle _wrappedFoldout;
        private const string NavigationControl = "ItemDatabase.Dashboard.Tab";
        private Vector2 _liveScrollPosition;
        private string _searchText = string.Empty;
        private string _newDefinitionId = string.Empty;
        private string _tagSearchText = string.Empty;
        private string _middlewareSearchText = string.Empty;
        private string _liveSearchText = string.Empty;
        private int _definitionSortIndex;
        private bool _showOnlyValidationErrors;
        private IReadOnlyList<ItemDatabaseDiagnostic> _diagnostics
            = Array.Empty<ItemDatabaseDiagnostic>();
        private readonly Dictionary<Object, int> _issuesByContext = new Dictionary<Object, int>();
        private readonly Dictionary<Object, int> _observedDirtyCounts = new Dictionary<Object, int>();
        private bool _diagnosticsDirty = true;
        private bool _projectStateChanged;
        private string _lastGuiError;
        private string[] _configurationConflictPaths = Array.Empty<string>();

        private readonly Dictionary<int, UnityEditor.Editor> _cachedEditors
            = new Dictionary<int, UnityEditor.Editor>();

        private static Type[] _cachedTagTypes;
        private static Type[] _cachedMiddlewareTypes;
        private static readonly Dictionary<Type, int> MiddlewarePriorityCache
            = new Dictionary<Type, int>();

        #endregion

        #region Constructor

        private ItemDatabaseSettingsProvider(
            string path,
            SettingsScope scopes,
            IEnumerable<string> keywords = null
        ) : base(path, scopes, keywords)
        {
            _selectedTabIndex = Mathf.Clamp(
                EditorPrefs.GetInt(TabPrefKey, 0),
                0, TabNames.Length - 1);
            _ownerFilterIndex = EditorPrefs.GetInt(OwnerFilterPrefKey, 0);
        }

        #endregion

        #region SettingsProvider Registration

        [SettingsProvider]
        public static SettingsProvider CreateSettingsProvider()
        {
            return new ItemDatabaseSettingsProvider(
                "Project/Framework/Item Database",
                SettingsScope.Project,
                new[]
                {
                    "item", "inventory", "tag", "definition",
                    "stackable", "currency", "armor", "weapon",
                    "middleware", "sync"
                }
            );
        }

        #endregion

        #region GUI

        public override void OnGUI(string searchContext)
        {
            try
            {
                base.OnGUI(searchContext);
                MeasureContentWidth();

                if (Event.current.type == EventType.Layout)
                {
                    RefreshProjectStateIfNeeded();
                    if (_config != null) ObserveConfigurationChanges();
                    RefreshDiagnosticsIfNeeded();
                }
                if (_config == null)
                {
                    DrawManagerCardHeader();
                    EditorGUILayout.Space();
                    DrawMissingConfiguration();
                    return;
                }

                DrawManagerCardHeader();
                DrawConfigurationConflicts();

                EditorGUILayout.Space();
                DrawNavigation();
                EditorGUILayout.Space();

                EditorGUI.DrawRect(EditorGUILayout.GetControlRect(false, 1f),
                    EditorWorkbenchTokens.Divider);
                EditorGUILayout.Space();

                using (var scrollView = new EditorGUILayout.ScrollViewScope(
                           _tabScrollPositions[_selectedTabIndex]))
                {
                    _tabScrollPositions[_selectedTabIndex] = scrollView.scrollPosition;
                    switch (_selectedTabIndex)
                    {
                        case 0: DrawDefinitionsTab(); break;
                        case 1: DrawTagsTab(); break;
                        case 2: DrawMiddlewaresTab(); break;
                        case 3: DrawValidationTab(); break;
                        case 4: DrawPreviewTab(); break;
                    }
                }
                _lastGuiError = null;
            }
            catch (ExitGUIException)
            {
                throw;
            }
            catch (Exception ex)
            {
                if (_lastGuiError != ex.ToString())
                {
                    _lastGuiError = ex.ToString();
                    QuickLog.Error<ItemDatabaseSettingsProvider>(
                        "Failed to draw Item Database settings: {0}",
                        ex
                    );
                }

                EditorGUILayout.HelpBox(
                    $"Item Database settings could not be rendered: {ex.Message}",
                    MessageType.Error
                );
            }
        }

        public override void OnActivate(
            string searchContext,
            VisualElement rootElement)
        {
            base.OnActivate(searchContext, rootElement);
            Undo.undoRedoPerformed += HandleProjectStateChanged;
            EditorApplication.projectChanged += HandleProjectStateChanged;
            HandleProjectStateChanged();
        }

        public override void OnDeactivate()
        {
            DeactivateSavedDataDebugger();
            Undo.undoRedoPerformed -= HandleProjectStateChanged;
            EditorApplication.projectChanged -= HandleProjectStateChanged;
            base.OnDeactivate();
            DestroyInlineEditors();
            EditorPrefs.SetInt(TabPrefKey, _selectedTabIndex);
            EditorPrefs.SetInt(OwnerFilterPrefKey, _ownerFilterIndex);
        }

        partial void DrawSavedDataDebugger();
        partial void DeactivateSavedDataDebugger();

        private void MeasureContentWidth()
        {
            // Use the SettingsProvider's actual allocated rect, not the host
            // window width (which also includes the Project Settings tree).
            var rect = EditorGUILayout.GetControlRect(false, 1f, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
                _measuredWidth = rect.width;
            else if (Event.current.type == EventType.Layout)
                _contentWidth = _measuredWidth;
        }

        private bool FitsRow(float reserve, GUIStyle style, params string[] labels)
        {
            return _contentWidth >= reserve + labels.Sum(label =>
                style.CalcSize(new GUIContent(label)).x + style.margin.horizontal);
        }

        private void DrawNavigation()
        {
            // Native popup keeps a single keyboard focus target across widths;
            // a GUILayout.Toolbar button grid does not provide that contract.
            string section = L10n.Tr("Section");
            float widest = TabNames.Max(name =>
                EditorStyles.popup.CalcSize(new GUIContent(name)).x);
            float labelWidth = EditorStyles.label.CalcSize(new GUIContent(section)).x + 10f;
            float width = widest + labelWidth + 20f;
            bool inline = _contentWidth >= width + 12f;
            int next;
            if (inline)
            {
                float previousLabelWidth = EditorGUIUtility.labelWidth;
                try
                {
                    EditorGUIUtility.labelWidth = labelWidth;
                    GUI.SetNextControlName(NavigationControl);
                    next = EditorGUILayout.Popup(section, _selectedTabIndex, TabNames, GUILayout.Width(width));
                }
                finally
                {
                    EditorGUIUtility.labelWidth = previousLabelWidth;
                }
            }
            else
            {
                EditorGUILayout.LabelField(section, EditorStyles.miniBoldLabel);
                GUI.SetNextControlName(NavigationControl);
                next = EditorGUILayout.Popup(_selectedTabIndex, TabNames);
            }
            if (_focusNavigation && Event.current.type == EventType.Repaint)
            {
                GUI.FocusControl(NavigationControl);
                _focusNavigation = false;
            }
            SelectTab(next);
        }

        private void SelectTab(int tab, bool redraw = false)
        {
            if (tab != _selectedTabIndex)
            {
                _selectedTabIndex = tab;
                EditorPrefs.SetInt(TabPrefKey, tab);
            }
            else if (!redraw) return;
            _focusNavigation = true;
            GUIUtility.ExitGUI();
        }

        #endregion

        #region Manager Card Header

        private void DrawManagerCardHeader()
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGuiLayout.DrawSectionHeader(L10n.Tr("Item Database Configuration"));
                if (_config == null) return;

                bool dirty = IsConfigurationAssetDirty();
                string state = L10n.Tr("Configured");
                string assetState = dirty
                    ? L10n.Tr("Unsaved configuration changes")
                    : L10n.Tr("No unsaved configuration changes");
                EditorGUILayout.LabelField($"{state}  ·  {assetState}", EditorStyles.wordWrappedLabel);
                EditorGUILayout.LabelField(string.Format(
                    L10n.Tr("Definitions: {0}  |  Tags: {1}  |  Middlewares: {2}  |  Errors: {3}  |  Warnings: {4}"),
                    _config.ItemDefinitions.Length, _config.TagDefinitions.Length,
                    _config.MiddlewareTypeNames.Length, CountBlockingErrors(),
                    CountDiagnostics(ItemDatabaseDiagnosticSeverity.Warning)), EditorStyles.wordWrappedMiniLabel);

                string ping = L10n.Tr("Ping");
                string validate = L10n.Tr("Validate");
                string save = L10n.Tr("Save");
                using (new ActionStripScope(FitsRow(32f, EditorStyles.miniButton, ping, validate, save)))
                {
                    if (GUILayout.Button(ping, EditorStyles.miniButton))
                        EditorGUIUtility.PingObject(_config);
                    if (GUILayout.Button(validate, EditorStyles.miniButton))
                        ValidateFromDashboard();
                    using (new EditorGUI.DisabledScope(!dirty || !CanEditConfiguration))
                    {
                        if (GUILayout.Button(save, EditorStyles.miniButton))
                            SaveConfigurationAsset();
                    }
                }
            }
        }

        private sealed class ActionStripScope : IDisposable
        {
            private readonly bool _horizontal;

            internal ActionStripScope(bool horizontal)
            {
                _horizontal = horizontal;
                if (horizontal) EditorGUILayout.BeginHorizontal();
                else EditorGUILayout.BeginVertical();
            }

            public void Dispose()
            {
                if (_horizontal) EditorGUILayout.EndHorizontal();
                else EditorGUILayout.EndVertical();
            }
        }

        #endregion

        #region Tab — Definitions

        private void DrawDefinitionsTab()
        {
            EditorGUILayout.LabelField(L10n.Tr("Search definitions"), EditorStyles.miniBoldLabel);
            using (new ActionStripScope(FitsRow(195f, EditorStyles.popup, DefinitionSortOptions)))
            {
                GUI.SetNextControlName("ItemDatabase.Dashboard.DefinitionSearch");
                _searchText = EditorGUILayout.TextField(_searchText, EditorStyles.toolbarSearchField);
                _definitionSortIndex = EditorGUILayout.Popup(
                    _definitionSortIndex,
                    DefinitionSortOptions,
                    GUILayout.MinWidth(0)
                );
            }

            EditorGUILayout.LabelField(L10n.Tr("New Item ID"), EditorStyles.boldLabel);
            _newDefinitionId = EditorGUILayout.TextField(_newDefinitionId);
            string generate = L10n.Tr("Generate");
            string create = L10n.Tr("Create");
            using (new ActionStripScope(FitsRow(48f, EditorStyles.miniButton, generate, create)))
            {
                if (GUILayout.Button(generate, EditorStyles.miniButton))
                {
                    _newDefinitionId = GenerateUniqueItemId();
                }

                bool canCreate = CanEditConfiguration
                    && IsNewDefinitionIdValid(_newDefinitionId);
                using (new EditorGUI.DisabledScope(!canCreate))
                {
                    if (GUILayout.Button(create, EditorStyles.miniButton))
                    {
                        CreateNewDefinition(_newDefinitionId);
                    }
                }
            }
            EditorGUILayout.Space();

            ItemDefinition[] definitions = SortDefinitions(
                _config.ItemDefinitions
                    .Where(definition => definition != null
                        && MatchesSearch(definition, _searchText))
                    .ToArray()
            );
            foreach (ItemDefinition def in definitions)
            {
                DrawDefinitionCard(def);
            }

            if (_config.ItemDefinitions.Length == 0)
            {
                EditorGUILayout.HelpBox(
                    L10n.Tr("No item definitions yet. Enter an ID and choose Create."),
                    MessageType.Info);
            }
            else if (definitions.Length == 0)
            {
                EditorGUILayout.HelpBox(
                    "No definitions match the current search.",
                    MessageType.Info
                );
            }
            else
            {
                EditorGUILayout.LabelField(
                    $"Showing {definitions.Length} / {_config.ItemDefinitions.Length}",
                    EditorStyles.miniLabel
                );
            }
        }

        private void DrawDefinitionCard(ItemDefinition def)
        {
            string owner = ItemDatabase.GetDefinitionOwner(def);
            bool isOwned = !string.IsNullOrEmpty(owner);
            bool isExternal = !ItemDefinitionTagUtils.IsOwnedSubAsset(
                _config,
                def
            );
            int issueCount = CountDiagnosticsFor(def);

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                string id = string.IsNullOrEmpty(def.ItemId) ? L10n.Tr("(unnamed)") : def.ItemId;
                bool expanded = IsFolded(def);
                _wrappedFoldout ??= new GUIStyle(EditorStyles.foldout)
                {
                    wordWrap = true,
                    fixedHeight = 0,
                    clipping = TextClipping.Clip
                };
                var title = new GUIContent(WrapIdentifier(id), id);
                var titleRect = GUILayoutUtility.GetRect(title, _wrappedFoldout, GUILayout.ExpandWidth(true));
                bool foldout = EditorGUI.Foldout(titleRect, expanded, title, true, _wrappedFoldout);
                if (foldout != expanded)
                {
                    SetFolded(def, foldout);
                    GUIUtility.ExitGUI();
                }

                if (issueCount > 0)
                    EditorGUILayout.LabelField(string.Format(
                        L10n.Tr("Direct definition issues: {0}"), issueCount), EditorStyles.wordWrappedMiniLabel);
                if (HasRelatedObjectDiagnostics(def))
                    EditorGUILayout.LabelField(
                        L10n.Tr("Related object diagnostics — may concern another definition or a default. See Validation."),
                        EditorStyles.wordWrappedMiniLabel);
                if (isOwned)
                    EditorGUILayout.LabelField(string.Format(L10n.Tr("Managed by {0}"), owner),
                        EditorStyles.wordWrappedMiniLabel);

                if (expanded)
                {
                    string ping = L10n.Tr("Ping");
                    string copy = L10n.Tr("Copy ID");
                    string unlink = L10n.Tr("Unlink…");
                    using (new ActionStripScope(FitsRow(48f, EditorStyles.miniButton, ping, copy, unlink)))
                    {
                        if (GUILayout.Button(ping, EditorStyles.miniButton))
                            EditorGUIUtility.PingObject(def);
                        using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(def.ItemId)))
                        {
                            if (GUILayout.Button(copy, EditorStyles.miniButton))
                                EditorGUIUtility.systemCopyBuffer = def.ItemId;
                        }
                        using (new EditorGUI.DisabledScope(
                                   (isOwned && !isExternal) || !CanEditConfiguration))
                        {
                            if (GUILayout.Button(new GUIContent(unlink, L10n.Tr(
                                "Unlink this definition; retained sub-assets protect incoming references.")),
                                EditorStyles.miniButton))
                            {
                                DeleteDefinition(def);
                                return;
                            }
                        }
                    }

                    if (isExternal)
                    {
                        EditorGUILayout.HelpBox(
                            "This definition belongs to another asset and is "
                            + "read-only here. Unlink it to repair the configuration.",
                            MessageType.Warning
                        );
                    }
                    else
                    {
                        DrawInlineInspectorFor(def);
                    }
                }
            }
        }

        // Never mutate the canonical ID used by filtering, tooltips or Copy ID.
        private static string WrapIdentifier(string id)
        {
            if (id.Length < 16) return id;
            var text = new StringBuilder(id.Length);
            var elements = StringInfo.GetTextElementEnumerator(id);
            int run = 0;
            while (elements.MoveNext())
            {
                string part = elements.GetTextElement();
                text.Append(part);
                if (++run == 12 || part == "." || part == "-" || part == "_" || part == "/")
                {
                    text.Append('\u200B');
                    run = 0;
                }
            }
            return text.ToString();
        }

        private void MarkConfigDirty()
        {
            ItemDefinitionTagUtils.MarkDirty(_config);
            _diagnosticsDirty = true;
        }

        private void ObserveConfigurationChanges()
        {
            // Observe changes already applied by SerializedObject or authoring
            // commands, including deferred tag-menu actions and child edits.
            // No dirty writes or Undo records belong to this observer.
            var targets = GetConfigurationObjects();
            foreach (Object target in targets)
            {
                int count = EditorUtility.GetDirtyCount(target);
                if (_observedDirtyCounts.TryGetValue(target, out int previous) && count == previous)
                    continue;
                _observedDirtyCounts[target] = count;
                _diagnosticsDirty = true;
            }
            if (_observedDirtyCounts.Count != targets.Count)
            {
                foreach (Object previous in _observedDirtyCounts.Keys.ToArray())
                    if (!targets.Contains(previous)) _observedDirtyCounts.Remove(previous);
                _diagnosticsDirty = true;
            }
        }

        private void RefreshDiagnosticsIfNeeded()
        {
            if (!_diagnosticsDirty) return;

            _diagnostics = _config != null
                ? ItemDatabaseConfigurationValidator.Validate(_config)
                : Array.Empty<ItemDatabaseDiagnostic>();
            _issuesByContext.Clear();
            foreach (ItemDatabaseDiagnostic diagnostic in _diagnostics)
            {
                if (diagnostic.Severity == ItemDatabaseDiagnosticSeverity.Info || diagnostic.Context == null)
                    continue;
                _issuesByContext.TryGetValue(diagnostic.Context, out int count);
                _issuesByContext[diagnostic.Context] = count + 1;
            }
            _diagnosticsDirty = false;
        }

        private bool IsConfigurationAssetDirty()
        {
            return GetConfigurationObjects().Any(EditorUtility.IsDirty);
        }

        private void SaveConfigurationAsset()
        {
            foreach (Object target in GetConfigurationObjects())
            {
                AssetDatabase.SaveAssetIfDirty(target);
            }

            _diagnosticsDirty = true;
        }

        private HashSet<Object> GetConfigurationObjects()
        {
            var targets = new HashSet<Object>();
            if (_config == null) return targets;

            targets.Add(_config);
            foreach (TagDefinition tag in _config.TagDefinitions)
            {
                if (ItemDefinitionTagUtils.IsOwnedSubAsset(_config, tag))
                {
                    targets.Add(tag);
                }
            }

            foreach (ItemDefinition definition in _config.ItemDefinitions)
            {
                if (!ItemDefinitionTagUtils.IsOwnedSubAsset(
                        _config,
                        definition
                    ))
                {
                    continue;
                }

                targets.Add(definition);
                if (ItemDefinitionTagUtils.IsOwnedSubAsset(
                        _config,
                        definition.Metadata
                    ))
                {
                    targets.Add(definition.Metadata);
                }

                foreach (TagDefinition tag in definition.Tags)
                {
                    if (ItemDefinitionTagUtils.IsOwnedSubAsset(_config, tag))
                    {
                        targets.Add(tag);
                    }
                }
            }

            return targets;
        }

        private void CreateNewDefinition(string requestedItemId)
        {
            if (!CanEditConfiguration) return;

            string itemId = requestedItemId?.Trim();
            if (!IsNewDefinitionIdValid(itemId)) return;
            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Create Item Definition");

            var def = ScriptableObject.CreateInstance<ItemDefinition>();
            var metadata = ScriptableObject.CreateInstance<ItemMetadata>();
            AssetDatabase.AddObjectToAsset(metadata, _config);
            AssetDatabase.AddObjectToAsset(def, _config);

            def.name = $"ItemDefinition_{itemId}";
            def.ItemId = itemId;
            metadata.name = $"{def.ItemId}_meta";
            def.Metadata = metadata;
            Undo.RegisterCreatedObjectUndo(metadata, "Create Item Metadata");
            Undo.RegisterCreatedObjectUndo(def, "Create Item Definition");
            Undo.RegisterCompleteObjectUndo(_config, "Create Item Definition");

            var list = new List<ItemDefinition>(_config.ItemDefinitions ?? Array.Empty<ItemDefinition>())
            { def };
            _config.ItemDefinitions = list.ToArray();

            MarkConfigDirty();
            ItemDefinitionTagUtils.MarkDirty(def, metadata);
            Undo.CollapseUndoOperations(undoGroup);
            SetFolded(def, true);
            Selection.activeObject = def;
            _newDefinitionId = string.Empty;
        }

        private void DeleteDefinition(ItemDefinition def)
        {
            bool confirm = EditorUtility.DisplayDialog(
                "Unlink Definition",
                $"Remove item definition '{def.ItemId}' from the active "
                + "configuration?\n\nIts sub-assets are retained to protect "
                + "incoming references and may appear as orphan warnings.",
                "Unlink", "Cancel");
            if (!confirm) return;

            ItemDefinitionTagUtils.DeleteDefinition(_config, def);
            DestroyInlineEditors();
            MarkConfigDirty();
        }

        #endregion

        #region Tab — Tags

        private void DrawTagsTab()
        {
            string[] ownerFilterOptions = BuildOwnerFilterOptions();
            string refresh = L10n.Tr("Refresh");
            float refreshWidth = EditorStyles.miniButton.CalcSize(new GUIContent(refresh)).x;
            using (new ActionStripScope(FitsRow(190f + refreshWidth, EditorStyles.popup, ownerFilterOptions)))
            {
                _tagSearchText = EditorGUILayout.TextField(_tagSearchText,
                    EditorStyles.toolbarSearchField);

                if (GUILayout.Button(refresh, EditorStyles.miniButton))
                {
                    _cachedTagTypes = null;
                    GUIUtility.ExitGUI();
                }

                _ownerFilterIndex = Mathf.Clamp(
                    _ownerFilterIndex,
                    0,
                    ownerFilterOptions.Length - 1
                );
                _ownerFilterIndex = EditorGUILayout.Popup(_ownerFilterIndex,
                    ownerFilterOptions, GUILayout.MinWidth(0));
            }
            EditorGUILayout.Space();

            Type[] tagTypes = GetDashboardTagTypes();

            foreach (var type in tagTypes)
            {
                if (type == null) continue;
                Type dataType = TagDataRegistry.GetDataType(type);
                if (!string.IsNullOrEmpty(_tagSearchText)
                    && type.FullName.IndexOf(
                        _tagSearchText,
                        StringComparison.OrdinalIgnoreCase) < 0
                    && (dataType == null
                        || dataType.FullName.IndexOf(
                            _tagSearchText,
                            StringComparison.OrdinalIgnoreCase) < 0))
                    continue;
                if (!MatchesOwnerFilter(type, ownerFilterOptions)) continue;

                DrawTagInfoCard(type);
            }
        }

        /// <summary>
        /// Info + defaults card. The default template (stored in
        /// config.TagDefinitions) is the seed applied to every newly
        /// created per-definition tag scriptable of this type.
        /// </summary>
        private void DrawTagInfoCard(Type type)
        {
            bool hasData = TagDataRegistry.GetDataType(type) != null;
            string owner = ItemDatabase.GetTagOwner(type);
            var defaults = FindDefaultTemplate(type);

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField(WrapIdentifier(type.Name), EditorStyles.wordWrappedLabel);
                if (!string.IsNullOrEmpty(owner))
                    EditorGUILayout.LabelField(string.Format(L10n.Tr("Managed by {0}"), owner),
                        EditorStyles.wordWrappedMiniLabel);

                var dataType = TagDataRegistry.GetDataType(type);
                EditorGUILayout.LabelField(
                    dataType != null
                        ? $"[TagData] → {WrapIdentifier(dataType.Name)}"
                        : L10n.Tr("Marker tag — no runtime data"),
                    EditorStyles.wordWrappedMiniLabel);

                EditorGUILayout.Space();
                DrawTagDefaultsEditor(
                    type,
                    defaults,
                    hasData,
                    !string.IsNullOrEmpty(owner),
                    defaults != null
                        && !ItemDefinitionTagUtils.IsOwnedSubAsset(
                            _config,
                            defaults
                        )
                );
            }
        }

        private void DrawTagDefaultsEditor(
            Type type,
            TagDefinition defaults,
            bool hasData,
            bool isOwned,
            bool isExternal)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField("Default Values",
                    EditorStyles.miniBoldLabel, GUILayout.Width(90));
                GUILayout.FlexibleSpace();

                if (defaults != null)
                {
                    using (new EditorGUI.DisabledScope(
                               !CanEditConfiguration
                               || (isOwned && !isExternal)))
                    {
                        if (GUILayout.Button(
                                new GUIContent(
                                    "Clear",
                                    "Remove this default safely. Existing references must be cloned first."
                                ),
                                EditorStyles.miniButton,
                                GUILayout.Width(50)))
                        {
                            ClearDefaultTemplate(defaults);
                            return;
                        }
                    }
                }
                else
                {
                    using (new EditorGUI.DisabledScope(
                               !CanEditConfiguration || isOwned))
                    {
                        if (GUILayout.Button(
                                "Create Defaults",
                                EditorStyles.miniButton,
                                GUILayout.Width(110)))
                        {
                            CreateDefaultTemplate(type);
                        }
                    }
                }
            }

            if (defaults != null)
            {
                if (isExternal)
                {
                    EditorGUILayout.HelpBox(
                        "This default belongs to another asset. It is read-only; "
                        + "clear it to unlink the reference.",
                        MessageType.Warning
                    );
                }

                if (HasEditableSerializedFields(defaults))
                {
                    using (new EditorGUI.DisabledScope(isOwned || isExternal))
                    {
                        DrawInlineInspectorFor(defaults);
                    }
                }
                else
                {
                    EditorGUILayout.LabelField(
                        "Marker tag — no configurable values.",
                        EditorStyles.miniLabel);
                }
            }
            else
            {
                EditorGUILayout.LabelField(
                    "No defaults set — new tags use the type's built-in defaults.",
                    EditorStyles.miniLabel);
            }
        }

        private TagDefinition FindDefaultTemplate(Type type)
            => ItemDefinitionTagUtils.FindDefaultTemplate(_config, type);

        private void CreateDefaultTemplate(Type type)
        {
            if (FindDefaultTemplate(type) != null) return;
            ItemDefinitionTagUtils.CreateDefaultTemplate(_config, type);
            MarkConfigDirty();
        }

        private void ClearDefaultTemplate(TagDefinition tag)
        {
            ItemDefinition[] references = ItemDefinitionTagUtils
                .GetDefinitionReferences(_config, tag);
            string owner = ItemDatabase.GetTagOwner(tag.GetType());
            if (references.Length > 0 && !string.IsNullOrEmpty(owner))
            {
                EditorUtility.DisplayDialog(
                    "Managed Default Is In Use",
                    $"'{tag.GetType().Name}' is managed by '{owner}' and is "
                    + $"referenced by {references.Length} definitions. The "
                    + "owning module must repair these references.",
                    "OK"
                );
                Selection.activeObject = references[0];
                EditorGUIUtility.PingObject(references[0]);
                return;
            }

            bool materializeReferences = false;
            if (references.Length > 0)
            {
                int choice = EditorUtility.DisplayDialogComplex(
                    "Default Is In Use",
                    $"'{tag.GetType().Name}' is referenced by {references.Length} "
                    + "definitions. Clearing it directly would create missing references.",
                    $"Clone {references.Length} References & Clear",
                    "Cancel",
                    "Ping First Reference"
                );
                if (choice == 1) return;
                if (choice == 2)
                {
                    Selection.activeObject = references[0];
                    EditorGUIUtility.PingObject(references[0]);
                    return;
                }

                materializeReferences = true;
            }
            else if (!EditorUtility.DisplayDialog(
                         "Clear Tag Defaults",
                         $"Remove the '{tag.GetType().Name}' default template?",
                         "Clear",
                         "Cancel"))
            {
                return;
            }

            ItemDefinitionTagUtils.ClearDefaultTemplate(
                _config,
                tag,
                materializeReferences
            );
            MarkConfigDirty();
        }

        private bool MatchesOwnerFilter(Type type, string[] options)
        {
            if (_ownerFilterIndex <= 0) return true;

            string owner = ItemDatabase.GetTagOwner(type);
            if (_ownerFilterIndex == 1) return string.IsNullOrEmpty(owner);

            string selected = options[_ownerFilterIndex];
            const string prefix = "Managed by ";
            return selected.StartsWith(prefix, StringComparison.Ordinal)
                && owner == selected.Substring(prefix.Length);
        }

        #endregion

        #region Tab — Middlewares

        private void DrawMiddlewaresTab()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                _middlewareSearchText = EditorGUILayout.TextField(_middlewareSearchText,
                    EditorStyles.toolbarSearchField);

                if (GUILayout.Button("Refresh", GUILayout.Width(90)))
                {
                    _cachedMiddlewareTypes = null;
                    GUIUtility.ExitGUI();
                }
            }
            EditorGUILayout.Space();

            Type[] middlewareTypes = GetDashboardMiddlewareTypes();
            var configured = new List<string>(_config.MiddlewareTypeNames ?? Array.Empty<string>());

            string[] unresolved = configured
                .Where(typeName => ScheherazadeTypeNameMigration.ResolveType(typeName) == null)
                .ToArray();
            if (unresolved.Length > 0)
            {
                EditorGUILayout.HelpBox(
                    $"{unresolved.Length} configured middleware type(s) cannot be resolved. "
                    + "Remove stale entries before Play Mode or build.",
                    MessageType.Error
                );
                foreach (string typeName in unresolved)
                {
                    using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
                    {
                        EditorGUILayout.SelectableLabel(
                            typeName,
                            EditorStyles.miniLabel,
                            GUILayout.Height(EditorGUIUtility.singleLineHeight)
                        );
                        using (new EditorGUI.DisabledScope(!CanEditConfiguration))
                        {
                            if (GUILayout.Button("Remove", GUILayout.Width(64)))
                            {
                                configured.Remove(typeName);
                                SaveMiddlewareList(configured);
                                return;
                            }
                        }
                    }
                }

                EditorGUILayout.Space();
            }

            middlewareTypes = middlewareTypes
                .OrderByDescending(type => configured.Contains(type.AssemblyQualifiedName))
                .ThenBy(GetMiddlewarePriority)
                .ThenBy(type => type.FullName, StringComparer.Ordinal)
                .ToArray();
            foreach (Type type in middlewareTypes)
            {
                if (type == null) continue;
                ItemDatabaseMiddlewareAttribute attribute = type
                    .GetCustomAttribute<ItemDatabaseMiddlewareAttribute>();
                if (!string.IsNullOrEmpty(_middlewareSearchText)
                    && type.FullName.IndexOf(
                        _middlewareSearchText,
                        StringComparison.OrdinalIgnoreCase) < 0
                    && (attribute?.Description?.IndexOf(
                            _middlewareSearchText,
                            StringComparison.OrdinalIgnoreCase) ?? -1) < 0)
                    continue;

                DrawMiddlewareCard(type, configured);
            }
        }

        private void DrawMiddlewareCard(Type type, List<string> configured)
        {
            string typeName = type.AssemblyQualifiedName;
            bool isEnabled = configured.Contains(typeName);
            var attr = type.GetCustomAttribute<ItemDatabaseMiddlewareAttribute>();

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField(WrapIdentifier(type.Name), EditorStyles.wordWrappedLabel);
                string state = isEnabled ? L10n.Tr("Enabled") : L10n.Tr("Disabled");
                string summary = string.Format(L10n.Tr("{0}  ·  Priority: {1}"), state, GetMiddlewarePriority(type));
                string action = isEnabled ? L10n.Tr("Disable") : L10n.Tr("Enable");
                using (new ActionStripScope(FitsRow(220f, EditorStyles.miniButton, action)))
                {
                    EditorGUILayout.LabelField(summary, EditorStyles.wordWrappedMiniLabel);
                    using (new EditorGUI.DisabledScope(!CanEditConfiguration))
                    {
                        if (GUILayout.Button(action, EditorStyles.miniButton))
                        {
                            if (isEnabled) configured.Remove(typeName);
                            else configured.Add(typeName);
                            SaveMiddlewareList(configured);
                            GUIUtility.ExitGUI();
                        }
                    }
                }

                if (!string.IsNullOrEmpty(attr?.Description))
                {
                    EditorGUILayout.LabelField(attr.Description,
                        EditorStyles.wordWrappedMiniLabel);
                }

                DrawMiddlewareHooks(type);
            }
        }

        private void SaveMiddlewareList(List<string> configured)
        {
            Undo.RegisterCompleteObjectUndo(_config, "Configure Item Database Middleware");
            _config.MiddlewareTypeNames = configured.ToArray();
            MarkConfigDirty();
        }

        private void DrawMiddlewareHooks(Type type)
        {
            var interfaces = new List<string>();
            foreach (var iface in type.GetInterfaces())
            {
                if (iface.Name.StartsWith("IItemDatabase")) interfaces.Add(iface.Name);
            }

            if (interfaces.Count == 0)
            {
                EditorGUILayout.LabelField(
                    L10n.Tr("No hooks — call this middleware directly (e.g. ExpireNow())."),
                    EditorStyles.wordWrappedMiniLabel);
                return;
            }

            EditorGUILayout.LabelField(string.Format(L10n.Tr("Hooks: {0}"),
                string.Join(", ", interfaces.Select(WrapIdentifier))), EditorStyles.wordWrappedMiniLabel);
        }

        #endregion

        #region Tab — Validation

        private void DrawValidationTab()
        {
            int errorCount = CountBlockingErrors();
            int warningCount = CountDiagnostics(ItemDatabaseDiagnosticSeverity.Warning);

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGuiLayout.DrawSectionHeader(L10n.Tr("Configuration Validation"));
                EditorGUILayout.LabelField(string.Format(
                    L10n.Tr("Errors: {0}  |  Warnings: {1}"), errorCount, warningCount),
                    EditorStyles.wordWrappedLabel);

                EditorGUILayout.LabelField(
                    errorCount > 0
                        ? L10n.Tr("Build is blocked by validation errors; runtime also rejects invalid schema invariants.")
                        : L10n.Tr("No blocking configuration errors were found."),
                    EditorStyles.wordWrappedMiniLabel
                );
            }

            bool errorsOnly = EditorGUILayout.ToggleLeft(L10n.Tr("Errors only"), _showOnlyValidationErrors);
            if (errorsOnly != _showOnlyValidationErrors)
            {
                _showOnlyValidationErrors = errorsOnly;
                GUIUtility.ExitGUI();
            }
            bool showActions = EditorGUILayout.Foldout(_showValidationActions, L10n.Tr("Repair actions"), true);
            if (showActions != _showValidationActions)
            {
                _showValidationActions = showActions;
                GUIUtility.ExitGUI();
            }
            if (_showValidationActions)
            {
                string defaults = L10n.Tr("Clone Shared Defaults");
                string metadata = L10n.Tr("Clone Shared Metadata");
                string names = L10n.Tr("Normalize Names");
                using (new ActionStripScope(FitsRow(48f, EditorStyles.miniButton, defaults, metadata, names)))
                using (new EditorGUI.DisabledScope(!CanEditConfiguration))
                {
                    if (GUILayout.Button(defaults, EditorStyles.miniButton))
                    {
                        MaterializeSharedDefaultReferences();
                    }

                    if (GUILayout.Button(metadata, EditorStyles.miniButton))
                    {
                        MaterializeSharedMetadata();
                    }

                    if (GUILayout.Button(names, EditorStyles.miniButton))
                    {
                        NormalizeSubAssetNames();
                    }
                }
            }

            EditorGUILayout.Space();
            IEnumerable<ItemDatabaseDiagnostic> visibleDiagnostics = _diagnostics;
            if (_showOnlyValidationErrors)
            {
                visibleDiagnostics = visibleDiagnostics.Where(diagnostic =>
                    diagnostic.Severity == ItemDatabaseDiagnosticSeverity.Error);
            }

            ItemDatabaseDiagnostic[] diagnostics = visibleDiagnostics.ToArray();
            if (diagnostics.Length == 0)
            {
                EditorGUILayout.HelpBox(
                    L10n.Tr("No diagnostics match the current filter."),
                    MessageType.Info
                );
                return;
            }

            foreach (ItemDatabaseDiagnostic diagnostic in diagnostics)
            {
                DrawDiagnostic(diagnostic);
            }
        }

        private void DrawDiagnostic(ItemDatabaseDiagnostic diagnostic)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                string severity = diagnostic.Severity == ItemDatabaseDiagnosticSeverity.Error
                    ? L10n.Tr("Error") : diagnostic.Severity == ItemDatabaseDiagnosticSeverity.Warning
                        ? L10n.Tr("Warning") : L10n.Tr("Info");
                string heading = $"{severity}  ·  {WrapIdentifier(diagnostic.Code)}";
                string ping = L10n.Tr("Ping");
                bool inline = FitsRow(48f, EditorStyles.miniLabel, heading)
                    && FitsRow(100f + EditorStyles.miniLabel.CalcSize(new GUIContent(heading)).x,
                        EditorStyles.miniButton, ping);
                using (new ActionStripScope(inline))
                {
                    EditorGUILayout.LabelField(heading, EditorStyles.wordWrappedMiniLabel);
                    if (diagnostic.Context != null && GUILayout.Button(ping, EditorStyles.miniButton))
                    {
                        Selection.activeObject = diagnostic.Context;
                        EditorGUIUtility.PingObject(diagnostic.Context);
                    }
                }
                EditorGUILayout.LabelField(diagnostic.Message, EditorStyles.wordWrappedLabel);
            }
        }

        private void MaterializeSharedDefaultReferences()
        {
            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Materialize Item Database Defaults");
            int metadataCopies;
            int materialized = 0;
            try
            {
                metadataCopies = CloneSharedMetadataReferences();
                foreach (TagDefinition template in _config.TagDefinitions.ToArray())
                {
                    if (template == null
                        || !string.IsNullOrEmpty(
                            ItemDatabase.GetTagOwner(template.GetType())))
                    {
                        continue;
                    }

                    foreach (ItemDefinition definition in ItemDefinitionTagUtils
                                 .GetDefinitionReferences(_config, template))
                    {
                        if (!ItemDefinitionTagUtils.IsOwnedSubAsset(
                                _config,
                                definition
                            )
                            || !string.IsNullOrEmpty(
                                ItemDatabase.GetDefinitionOwner(definition)))
                        {
                            continue;
                        }

                        ItemDefinitionTagUtils.CloneTagIntoDefinition(
                            _config,
                            definition,
                            template
                        );
                        materialized++;
                    }
                }
            }
            finally
            {
                Undo.CollapseUndoOperations(undoGroup);
            }

            MarkConfigDirty();
            EditorUtility.DisplayDialog(
                "Shared Defaults Materialized",
                $"Created {materialized} per-definition tag copies. "
                + $"Also isolated {metadataCopies} shared metadata references. "
                + "Review validation, then save the configuration.",
                "OK"
            );
        }

        private void MaterializeSharedMetadata()
        {
            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Materialize Item Database Metadata");
            int materialized;
            try
            {
                materialized = CloneSharedMetadataReferences();
            }
            finally
            {
                Undo.CollapseUndoOperations(undoGroup);
            }

            MarkConfigDirty();
            EditorUtility.DisplayDialog(
                "Shared Metadata Materialized",
                $"Created {materialized} isolated metadata copies. "
                + "Review validation, then save the configuration.",
                "OK"
            );
        }

        private int CloneSharedMetadataReferences()
        {
            int materialized = 0;
            foreach (ItemDefinition definition in _config.ItemDefinitions)
            {
                if (definition == null || definition.Metadata == null) continue;
                if (!ItemDefinitionTagUtils.IsOwnedSubAsset(
                        _config,
                        definition
                    )
                    || !string.IsNullOrEmpty(
                        ItemDatabase.GetDefinitionOwner(definition)))
                {
                    continue;
                }

                ItemMetadata source = definition.Metadata;
                ItemMetadata result = ItemDefinitionTagUtils
                    .CloneSharedMetadataForDefinition(_config, definition);
                if (result != source) materialized++;
            }

            return materialized;
        }

        private void NormalizeSubAssetNames()
        {
            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Normalize Item Database Names");

            foreach (ItemDefinition definition in _config.ItemDefinitions)
            {
                if (definition == null || string.IsNullOrWhiteSpace(definition.ItemId))
                {
                    continue;
                }
                if (!string.IsNullOrEmpty(
                        ItemDatabase.GetDefinitionOwner(definition)))
                {
                    continue;
                }

                if (!ItemDefinitionTagUtils.IsOwnedSubAsset(
                        _config,
                        definition
                    ))
                {
                    continue;
                }

                Undo.RegisterCompleteObjectUndo(definition, "Normalize Item Database Names");
                definition.name = $"ItemDefinition_{definition.ItemId}";
                ItemDefinitionTagUtils.MarkDirty(definition);

                if (definition.Metadata == null
                    || !ItemDefinitionTagUtils.IsOwnedSubAsset(
                        _config,
                        definition.Metadata
                    ))
                {
                    continue;
                }
                Undo.RegisterCompleteObjectUndo(
                    definition.Metadata,
                    "Normalize Item Database Names"
                );
                definition.Metadata.name = $"{definition.ItemId}_meta";
                ItemDefinitionTagUtils.MarkDirty(definition.Metadata);

                foreach (TagDefinition tag in definition.Tags)
                {
                    if (tag == null
                        || ItemDefinitionTagUtils.IsSharedTemplate(_config, tag)
                        || !ItemDefinitionTagUtils.IsOwnedSubAsset(_config, tag))
                    {
                        continue;
                    }

                    Undo.RegisterCompleteObjectUndo(
                        tag,
                        "Normalize Item Database Names"
                    );
                    tag.name = $"{tag.GetType().Name}_{definition.ItemId}";
                    ItemDefinitionTagUtils.MarkDirty(tag);
                }
            }

            Undo.CollapseUndoOperations(undoGroup);
            MarkConfigDirty();
        }

        #endregion

        #region Tab — Preview

        private void DrawPreviewTab()
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("Configuration Summary",
                    EditorStyles.boldLabel);
                EditorGUILayout.Space();

                int tagTypeCount = GetDashboardTagTypes().Length;
                int middlewareTypeCount = GetDashboardMiddlewareTypes().Length;

                DrawPreviewRow("Item Definitions",
                    $"{_config.ItemDefinitions?.Length ?? 0}");
                DrawPreviewRow("Tag Types (code)", $"{tagTypeCount}");
                DrawPreviewRow("Tag Assets", $"{_config.TagDefinitions?.Length ?? 0}");
                DrawPreviewRow("Middlewares",
                    $"{_config.MiddlewareTypeNames?.Length ?? 0} / {middlewareTypeCount}");
                DrawPreviewRow("Save Key", "item_db");
                DrawPreviewRow("Config Asset", "ItemDatabaseConfiguration.asset");
                DrawPreviewRow(
                    "Validation",
                    $"{CountBlockingErrors()} errors, "
                    + $"{CountDiagnostics(ItemDatabaseDiagnosticSeverity.Warning)} warnings"
                );

                EditorGUILayout.Space();
                DrawPreviewRow(L10n.Tr("Runtime status"),
                    Application.isPlaying
                        ? ItemDatabase.State.ToString()
                        : L10n.Tr("Not running — enter Play Mode to inspect memory"));
            }

            if (Application.isPlaying)
            {
                EditorGUILayout.Space();
                DrawLiveDatabase();
            }
            else
            {
                EditorGUILayout.Space();
                EditorGUILayout.HelpBox(
                    "Enter Play Mode to inspect the live in-memory database.",
                    MessageType.Info);
            }
            DrawSavedDataDebugger();
        }

        /// <summary>
        /// Read-only view of the runtime database. Only enabled while in
        /// Play Mode, when the ItemDatabase director has booted.
        /// </summary>
        private void DrawLiveDatabase()
        {
            bool enabled = ItemDatabase.IsEnabled;
            ItemDatabaseLifecycleState state = ItemDatabase.State;
            bool directorReady = enabled
                && state == ItemDatabaseLifecycleState.Ready
                && ItemDatabaseDirector.Instance != null;

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGuiLayout.DrawSectionHeader(L10n.Tr("Live Database (Play Mode)"));
                EditorGUILayout.LabelField(string.Format(L10n.Tr("Runtime state: {0}"),
                    enabled ? state.ToString() : L10n.Tr("Disabled")), EditorStyles.wordWrappedLabel);

                EditorGUILayout.Space();

                if (!enabled || !directorReady)
                {
                    EditorGUILayout.HelpBox(
                        enabled
                            ? state == ItemDatabaseLifecycleState.Failed
                                ? $"Initialization failed: {ItemDatabase.InitializationException?.Message}"
                                : $"Item Database runtime state is {state}."
                            : "ItemDatabase is disabled (no configuration asset found).",
                        state == ItemDatabaseLifecycleState.Failed
                            ? MessageType.Error
                            : MessageType.Warning);
                    return;
                }

                int itemCount = ItemDatabase.Count;
                DrawPreviewRow("Items in memory", $"{itemCount}");

                if (itemCount == 0)
                {
                    EditorGUILayout.LabelField(
                        "(inventory is empty)", EditorStyles.miniLabel);
                    return;
                }

                EditorGUILayout.Space();
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField(
                        "Inventory",
                        EditorStyles.miniBoldLabel,
                        GUILayout.Width(70)
                    );
                    _liveSearchText = EditorGUILayout.TextField(
                        _liveSearchText,
                        EditorStyles.toolbarSearchField
                    );
                }

                _liveScrollPosition = EditorGUILayout.BeginScrollView(
                    _liveScrollPosition, GUILayout.MaxHeight(300));

                InventoryItem[] visibleItems = ItemDatabase.AllItems
                    .Where(item => MatchesLiveSearch(item, _liveSearchText))
                    .OrderBy(item => item.itemId, StringComparer.Ordinal)
                    .ThenBy(item => item.key, StringComparer.Ordinal)
                    .ToArray();
                foreach (InventoryItem item in visibleItems)
                {
                    DrawLiveItemRow(item);
                }

                if (visibleItems.Length == 0)
                {
                    EditorGUILayout.LabelField(
                        "No live items match the search.",
                        EditorStyles.miniLabel
                    );
                }

                EditorGUILayout.EndScrollView();
            }
        }

        private void DrawLiveItemRow(InventoryItem item)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField(WrapIdentifier(item.itemId ?? string.Empty),
                    EditorStyles.wordWrappedLabel);
                string copyKey = L10n.Tr("Copy Key");
                using (new ActionStripScope(FitsRow(225f, EditorStyles.miniButton, copyKey)))
                {
                    EditorGUILayout.LabelField(ShortKey(item.key), EditorStyles.wordWrappedMiniLabel);

                    if (GUILayout.Button(
                            new GUIContent(copyKey, L10n.Tr("Copy the complete item key.")),
                            EditorStyles.miniButton))
                    {
                        EditorGUIUtility.systemCopyBuffer = item.key;
                    }

                }

                var stack = ItemDatabase.GetTag<StackableData>(item.key);
                var exp = ItemDatabase.GetTag<ExpirableData>(item.key);
                if (stack != null)
                    EditorGUILayout.LabelField(string.Format(L10n.Tr("Quantity: {0}"), stack.count),
                        EditorStyles.wordWrappedMiniLabel);
                if (exp != null)
                    EditorGUILayout.LabelField(exp.IsExpired ? L10n.Tr("Expired") : L10n.Tr("Expires"),
                        EditorStyles.wordWrappedMiniLabel);

                if (!string.IsNullOrEmpty(item.customName))
                {
                    EditorGUILayout.LabelField($"Name: {item.customName}",
                        EditorStyles.miniLabel);
                }

                EditorGUILayout.LabelField(
                    $"Created: {item.createdAt:yyyy-MM-dd HH:mm:ss} UTC",
                    EditorStyles.miniLabel);
            }
        }

        private string ShortKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return "?";
            return key.Length <= 28 ? key : key.Substring(0, 28) + "…";
        }

        private void DrawPreviewRow(string label, string value)
        {
            bool inline = FitsRow(185f, EditorStyles.miniBoldLabel, label);
            using (new ActionStripScope(inline))
            {
                if (inline)
                {
                    float labelWidth = EditorStyles.miniBoldLabel.CalcSize(new GUIContent(label)).x;
                    EditorGUILayout.LabelField(label, EditorStyles.miniBoldLabel, GUILayout.Width(labelWidth));
                }
                else EditorGUILayout.LabelField(label, EditorStyles.wordWrappedMiniLabel);
                EditorGUILayout.LabelField(value, EditorStyles.wordWrappedLabel, GUILayout.ExpandWidth(true));
            }
        }

        #endregion

        #region Shared Editor Helpers

        private void DrawInlineInspectorFor(ScriptableObject target)
        {
            if (target == null) return;

            int id = target.GetInstanceID();
            if (!_cachedEditors.TryGetValue(id, out var editor) || editor == null)
            {
                // Creating the inspector runs OnEnable, which may resolve assets.
                if (Event.current.type != EventType.Layout) return;
                _cachedEditors[id] = UnityEditor.Editor.CreateEditor(target);
                editor = _cachedEditors[id];
            }

            if (editor == null) return;
            using (new EditorGUI.DisabledScope(!CanEditConfiguration))
            {
                editor.OnInspectorGUI();
            }

        }

        private bool IsFolded(Object target)
        {
            return SessionState.GetBool(GetFoldoutKey(target), false);
        }

        private void SetFolded(Object target, bool value)
        {
            SessionState.SetBool(GetFoldoutKey(target), value);
        }

        private bool MatchesSearch(ItemDefinition def, string search)
        {
            if (string.IsNullOrEmpty(search)) return true;
            if ((def.ItemId?.IndexOf(search, StringComparison.OrdinalIgnoreCase) ?? -1) >= 0
                || (def.Description?.IndexOf(search, StringComparison.OrdinalIgnoreCase) ?? -1) >= 0
                || (def.name?.IndexOf(search, StringComparison.OrdinalIgnoreCase) ?? -1) >= 0)
            {
                return true;
            }

            string owner = ItemDatabase.GetDefinitionOwner(def);
            if ((owner?.IndexOf(search, StringComparison.OrdinalIgnoreCase) ?? -1) >= 0)
            {
                return true;
            }

            foreach (TagDefinition tag in def.Tags)
            {
                if (tag != null
                    && tag.GetType().Name.IndexOf(
                        search,
                        StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            return _diagnostics.Any(diagnostic =>
                diagnostic.Context == def
                && (diagnostic.Code.IndexOf(
                        search,
                        StringComparison.OrdinalIgnoreCase) >= 0
                    || diagnostic.Message.IndexOf(
                        search,
                        StringComparison.OrdinalIgnoreCase) >= 0));
        }

        private void DestroyInlineEditors()
        {
            foreach (var editor in _cachedEditors.Values)
            {
                if (editor != null) Object.DestroyImmediate(editor);
            }
            _cachedEditors.Clear();
        }

        #endregion

        #region Config Asset Management

        private void ReadConfigurationSnapshot()
        {
            var conflicts = ItemDatabaseBuildValidator.FindAlternativeConfigurationPaths();
            var configuration = AssetDatabase.LoadAssetAtPath<ItemDatabaseConfiguration>(ConfigAssetPath);
            if (!ReferenceEquals(_config, configuration))
            {
                DestroyInlineEditors();
                _observedDirtyCounts.Clear();
            }
            _configurationConflictPaths = conflicts;
            _config = configuration;
            _diagnosticsDirty = true;
        }

        private void ValidateFromDashboard()
        {
            // Force a fresh validator pass on the next Layout, even when the
            // Validation tab is already selected.
            ReadConfigurationSnapshot();
            SelectTab(3, redraw: true);
        }

        private void DrawMissingConfiguration()
        {
            EditorGUILayout.HelpBox(
                "Item Database is disabled. Opening this page does not create, move, or enable assets.",
                MessageType.Info
            );

            string[] candidatePaths = _configurationConflictPaths;

            using (new EditorGUI.DisabledScope(
                       !CanEditConfiguration || candidatePaths.Length > 0))
            {
                if (GUILayout.Button(
                        "Create Item Database Configuration",
                        GUILayout.Height(28)))
                {
                    CreateConfiguration();
                    GUIUtility.ExitGUI();
                }
            }

            if (candidatePaths.Length == 0) return;

            EditorGUILayout.Space();
            EditorGUILayout.HelpBox(
                "Resolve the existing configuration before creating another. "
                + "Package-owned candidates cannot be adopted and must be "
                + "removed or relocated in their package.",
                MessageType.Error
            );
            EditorGUILayout.LabelField(
                "Existing Candidates",
                EditorStyles.boldLabel
            );
            foreach (string path in candidatePaths)
            {
                using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
                {
                    EditorGUILayout.SelectableLabel(
                        path,
                        EditorStyles.miniLabel,
                        GUILayout.Height(EditorGUIUtility.singleLineHeight)
                    );
                    if (GUILayout.Button("Ping", GUILayout.Width(48)))
                    {
                        PingConfigurationAtPath(path);
                    }

                    using (new EditorGUI.DisabledScope(!CanEditConfiguration))
                    {
                        if (GUILayout.Button("Adopt", GUILayout.Width(54)))
                        {
                            AdoptConfiguration(path);
                            GUIUtility.ExitGUI();
                        }
                    }
                }
            }
        }

        private void DrawConfigurationConflicts()
        {
            string[] alternativePaths = _configurationConflictPaths;
            if (alternativePaths.Length == 0) return;

            EditorGUILayout.Space();
            EditorGUILayout.HelpBox(
                "Multiple Item Database configurations were found. Builds are "
                + "blocked until every non-canonical configuration is removed "
                + "or relocated.",
                MessageType.Error
            );
            foreach (string path in alternativePaths)
            {
                using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
                {
                    EditorGUILayout.SelectableLabel(
                        path,
                        EditorStyles.miniLabel,
                        GUILayout.Height(EditorGUIUtility.singleLineHeight)
                    );
                    if (GUILayout.Button("Ping", GUILayout.Width(48)))
                    {
                        PingConfigurationAtPath(path);
                    }
                }
            }
        }

        private static void PingConfigurationAtPath(string path)
        {
            var candidate = AssetDatabase.LoadMainAssetAtPath(path);
            if (candidate != null) EditorGUIUtility.PingObject(candidate);
        }

        #endregion

        #region Reflection Scans

        // Availability scanning can resolve MonoScript assets. On repaint
        // consume the cache populated by Layout rather than starting a scan.
        private static Type[] GetDashboardTagTypes() =>
            Event.current.type == EventType.Layout ? ScanTagTypes() : _cachedTagTypes ?? Array.Empty<Type>();

        private static Type[] GetDashboardMiddlewareTypes() =>
            Event.current.type == EventType.Layout ? ScanMiddlewareTypes() : _cachedMiddlewareTypes ?? Array.Empty<Type>();

        internal static Type[] ScanTagTypes()
        {
            if (_cachedTagTypes != null) return _cachedTagTypes;

            _cachedTagTypes = TypeCache.GetTypesDerivedFrom<TagDefinition>()
                .Where(type => !type.IsAbstract
                    && !type.IsInterface
                    && ItemDatabaseConfigurationValidator.IsAvailableInPlayer(type))
                .OrderBy(type => type.Name, StringComparer.Ordinal)
                .ThenBy(type => type.FullName, StringComparer.Ordinal)
                .ToArray();
            return _cachedTagTypes;
        }

        private static Type[] ScanMiddlewareTypes()
        {
            if (_cachedMiddlewareTypes != null) return _cachedMiddlewareTypes;

            _cachedMiddlewareTypes = TypeCache
                .GetTypesWithAttribute<ItemDatabaseMiddlewareAttribute>()
                .Where(type => !type.IsAbstract
                    && !type.IsInterface
                    && ItemDatabaseConfigurationValidator.IsAvailableInPlayer(type)
                    && InventoryMiddlewarePipeline.ImplementsSupportedHook(type))
                .OrderBy(GetMiddlewarePriority)
                .ThenBy(type => type.FullName, StringComparer.Ordinal)
                .ToArray();
            return _cachedMiddlewareTypes;
        }

        private bool CanEditConfiguration
        {
            get
            {
                if (Application.isPlaying
                    || EditorApplication.isCompiling
                    || EditorApplication.isUpdating)
                {
                    return false;
                }

                if (_config == null) return true;
                string path = AssetDatabase.GetAssetPath(_config);
                return !string.IsNullOrEmpty(path)
                    && AssetDatabase.IsOpenForEdit(
                        path,
                        StatusQueryOptions.UseCachedIfPossible
                    );
            }
        }

        private void HandleProjectStateChanged()
        {
            _projectStateChanged = true;
        }

        private void RefreshProjectStateIfNeeded()
        {
            if (!_projectStateChanged) return;
            DestroyInlineEditors();
            ReadConfigurationSnapshot();
            _cachedTagTypes = null;
            _cachedMiddlewareTypes = null;
            MiddlewarePriorityCache.Clear();
            _projectStateChanged = false;
        }

        private int CountDiagnostics(ItemDatabaseDiagnosticSeverity severity)
        {
            return _diagnostics.Count(diagnostic => diagnostic.Severity == severity);
        }

        private int CountBlockingErrors()
        {
            return CountDiagnostics(ItemDatabaseDiagnosticSeverity.Error)
                + _configurationConflictPaths.Length;
        }

        private int CountDiagnosticsFor(ItemDefinition definition)
        {
            return _issuesByContext.TryGetValue(definition, out int count) ? count : 0;
        }

        private bool HasRelatedObjectDiagnostics(ItemDefinition definition)
        {
            // Context is a Ping target, not an owner. In particular, a shared
            // object's diagnostics may be emitted for another definition or a
            // default template. Surface their existence but never count them
            // as this row's issues without typed attribution from the validator.
            ItemMetadata metadata = definition.Metadata;
            return (metadata != null && _issuesByContext.ContainsKey(metadata))
                || definition.Tags.Any(tag => tag != null && _issuesByContext.ContainsKey(tag));
        }

        private ItemDefinition[] SortDefinitions(ItemDefinition[] definitions)
        {
            IEnumerable<ItemDefinition> sorted = definitions;
            switch (_definitionSortIndex)
            {
                case 1:
                    sorted = sorted.OrderByDescending(
                        definition => definition.ItemId,
                        StringComparer.OrdinalIgnoreCase
                    );
                    break;
                case 2:
                    sorted = sorted
                        .OrderByDescending(CountDiagnosticsFor)
                        .ThenBy(
                            definition => definition.ItemId,
                            StringComparer.OrdinalIgnoreCase
                        );
                    break;
                case 3:
                    sorted = sorted
                        .OrderByDescending(definition => definition.Tags.Length)
                        .ThenBy(
                            definition => definition.ItemId,
                            StringComparer.OrdinalIgnoreCase
                        );
                    break;
                default:
                    sorted = sorted.OrderBy(
                        definition => definition.ItemId,
                        StringComparer.OrdinalIgnoreCase
                    );
                    break;
            }

            return sorted.ToArray();
        }

        private string GenerateUniqueItemId()
        {
            var existingIds = new HashSet<string>(
                _config.ItemDefinitions
                    .Where(definition => definition != null)
                    .Select(definition => definition.ItemId),
                StringComparer.Ordinal
            );
            string candidate;
            do
            {
                candidate = $"item_{Guid.NewGuid():N}";
            }
            while (existingIds.Contains(candidate));

            return candidate;
        }

        private bool IsNewDefinitionIdValid(string itemId)
        {
            if (string.IsNullOrWhiteSpace(itemId)) return false;

            string normalized = itemId.Trim();
            return !_config.ItemDefinitions.Any(definition =>
                definition != null
                && string.Equals(
                    definition.ItemId,
                    normalized,
                    StringComparison.Ordinal
                ));
        }

        private static string[] BuildOwnerFilterOptions()
        {
            string[] owners = GetDashboardTagTypes()
                .Select(ItemDatabase.GetTagOwner)
                .Where(owner => !string.IsNullOrEmpty(owner))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(owner => owner, StringComparer.Ordinal)
                .Select(owner => $"Managed by {owner}")
                .ToArray();
            return new[] { "All", "Unowned" }.Concat(owners).ToArray();
        }

        private static int GetMiddlewarePriority(Type type)
        {
            if (type == null) return int.MaxValue;
            if (MiddlewarePriorityCache.TryGetValue(type, out int cachedPriority))
            {
                return cachedPriority;
            }

            int priority = type
                .GetCustomAttribute<ItemDatabaseMiddlewareAttribute>()
                ?.DefaultPriority ?? 500;

            MiddlewarePriorityCache[type] = priority;
            return priority;
        }

        private static bool HasEditableSerializedFields(Object target)
        {
            if (target == null) return false;
            var serializedTarget = new SerializedObject(target);
            SerializedProperty iterator = serializedTarget.GetIterator();
            bool enterChildren = true;
            while (iterator.NextVisible(enterChildren))
            {
                enterChildren = false;
                if (iterator.propertyPath != "m_Script") return true;
            }

            return false;
        }

        private static bool MatchesLiveSearch(InventoryItem item, string search)
        {
            if (string.IsNullOrWhiteSpace(search)) return true;
            return (item.itemId?.IndexOf(
                       search,
                       StringComparison.OrdinalIgnoreCase) ?? -1) >= 0
                || (item.key?.IndexOf(
                        search,
                        StringComparison.OrdinalIgnoreCase) ?? -1) >= 0
                || (item.customName?.IndexOf(
                        search,
                        StringComparison.OrdinalIgnoreCase) ?? -1) >= 0;
        }

        private static string GetFoldoutKey(Object target)
        {
            GlobalObjectId id = GlobalObjectId.GetGlobalObjectIdSlow(target);
            return $"ItemDb_Fold_{id}";
        }

        private void CreateConfiguration()
        {
            if (AssetDatabase.LoadAssetAtPath<Object>(ConfigAssetPath) != null) return;

            EnsureAssetFolder(ConfigFolder);
            var config = ScriptableObject.CreateInstance<ItemDatabaseConfiguration>();
            AssetDatabase.CreateAsset(config, ConfigAssetPath);
            Undo.RegisterCreatedObjectUndo(
                config,
                "Create Item Database Configuration"
            );
            ItemDatabaseConfiguration.SetCanonical(config);
            AssetDatabase.SaveAssetIfDirty(config);
            ReadConfigurationSnapshot();
        }

        private void AdoptConfiguration(string sourcePath)
        {
            if (string.IsNullOrEmpty(sourcePath)
                || !sourcePath.StartsWith("Assets/", StringComparison.Ordinal))
            {
                EditorUtility.DisplayDialog(
                    "Adoption Not Allowed",
                    "Only project-owned configurations under Assets can be adopted.",
                    "OK"
                );
                return;
            }

            if (!EditorUtility.DisplayDialog(
                    "Adopt Item Database Configuration",
                    $"Move '{sourcePath}' to the canonical Resources path?\n\n"
                    + ConfigAssetPath
                    + "\n\nAsset moves cannot be undone through the Unity Undo stack.",
                    "Move",
                    "Cancel"))
            {
                return;
            }

            EnsureAssetFolder(ConfigFolder);
            string error = AssetDatabase.MoveAsset(sourcePath, ConfigAssetPath);
            if (!string.IsNullOrEmpty(error))
            {
                EditorUtility.DisplayDialog("Move Failed", error, "OK");
                return;
            }

            ReadConfigurationSnapshot();
            if (_config != null)
            {
                ItemDatabaseConfiguration.SetCanonical(_config);
                AssetDatabase.SaveAssetIfDirty(_config);
            }
        }

        private static void EnsureAssetFolder(string folderPath)
        {
            string[] segments = folderPath.Split('/');
            string current = segments[0];
            for (int i = 1; i < segments.Length; i++)
            {
                string next = $"{current}/{segments[i]}";
                if (!AssetDatabase.IsValidFolder(next))
                {
                    AssetDatabase.CreateFolder(current, segments[i]);
                }

                current = next;
            }
        }

        #endregion
    }
}
