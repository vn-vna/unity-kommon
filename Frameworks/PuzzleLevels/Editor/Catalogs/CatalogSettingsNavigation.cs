using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Com.Scheherazade.Common.Frameworks.PuzzleLevels.Editor.Catalogs
{
    public enum CatalogSettingsSection { Overview, Collectors, Validators, Transformers, Packers, Uploaders, Preview }

    /// <summary>View state only. Navigation never edits a catalog or starts pipeline work.</summary>
    public sealed class CatalogSettingsNavigation
    {
        public const float SidebarWidth = 208f;
        public const float MinimumSidebarLayoutWidth = 760f;

        private readonly Dictionary<string, CatalogView> _views = new Dictionary<string, CatalogView>(StringComparer.Ordinal);
        private readonly CatalogView _empty = new CatalogView();
        public string CatalogId { get; private set; }
        private CatalogView Current => string.IsNullOrEmpty(CatalogId) ? _empty : _views[CatalogId];
        public CatalogSettingsSection Section => Current.Section;
        public Vector2 ScrollPosition { get => Current.Scroll[(int)Section]; set => Current.Scroll[(int)Section] = value; }
        public int PreviewTab { get => Current.PreviewTab; set => Current.PreviewTab = Math.Max(0, Math.Min(3, value)); }
        public int PreviewPage { get => Current.PreviewPages[PreviewTab]; set => Current.PreviewPages[PreviewTab] = Math.Max(0, value); }
        public int FileSelection { get => Current.FileSelections[PreviewTab]; set => Current.FileSelections[PreviewTab] = Math.Max(0, value); }
        public Vector2 PipelineScroll { get => Current.PipelineScroll; set => Current.PipelineScroll = value; }
        public Vector2 ResultsScroll { get => Current.ResultsScroll; set => Current.ResultsScroll = value; }
        public string SelectedPluginId => Current.SelectedPluginId;
        public bool ConfigurationExpanded { get => Current.ConfigurationExpanded; set => Current.ConfigurationExpanded = value; }
        public bool ResultsExpanded { get => Current.ResultsExpanded; set => Current.ResultsExpanded = value; }
        public int ResultsTab { get => Current.ResultsTab; set => Current.ResultsTab = Math.Max(0, Math.Min(5, value)); }

        public static bool ShowsSidebar(float width) => width >= MinimumSidebarLayoutWidth;

        public bool SelectCatalog(string id)
        {
            id = string.IsNullOrEmpty(id) ? null : id;
            if (CatalogId == id) return false;
            CatalogId = id;
            if (id != null && !_views.ContainsKey(id)) _views.Add(id, new CatalogView());
            return true;
        }

        public bool SelectSection(CatalogSettingsSection section)
        {
            if (!Enum.IsDefined(typeof(CatalogSettingsSection), section)) throw new ArgumentOutOfRangeException(nameof(section));
            if (Current.Section == section) return false;
            Current.Section = section;
            return true;
        }

        public bool SelectPlugin(string id)
        {
            id = string.IsNullOrEmpty(id) ? null : id;
            if (Current.SelectedPluginId == id) return false;
            Current.SelectedPluginId = id;
            return true;
        }

        public bool Reconcile(IReadOnlyList<PuzzleLevelCatalog> catalogs)
        {
            var ids = new HashSet<string>(catalogs.Where(catalog => catalog != null).Select(catalog => catalog.id), StringComparer.Ordinal);
            bool changed = !ids.Contains(CatalogId) && SelectCatalog(catalogs.FirstOrDefault(catalog => catalog != null)?.id);
            foreach (string id in _views.Keys.Where(id => !ids.Contains(id)).ToArray()) _views.Remove(id);
            foreach (PuzzleLevelCatalog catalog in catalogs)
            {
                if (catalog == null || !_views.TryGetValue(catalog.id, out CatalogView view) || view.SelectedPluginId == null) continue;
                bool present = Enum.GetValues(typeof(CatalogStage)).Cast<CatalogStage>()
                    .Any(stage => catalog.GetStage(stage)?.Any(entry => entry != null && entry.id == view.SelectedPluginId) == true);
                if (!present) view.SelectedPluginId = null;
            }
            return changed;
        }

        private sealed class CatalogView
        {
            public CatalogSettingsSection Section;
            public readonly Vector2[] Scroll = new Vector2[7];
            public int PreviewTab;
            public readonly int[] PreviewPages = new int[4];
            public readonly int[] FileSelections = new int[4];
            public Vector2 PipelineScroll;
            public Vector2 ResultsScroll;
            public string SelectedPluginId;
            public bool ConfigurationExpanded;
            public bool ResultsExpanded;
            public int ResultsTab;
        }
    }
}
