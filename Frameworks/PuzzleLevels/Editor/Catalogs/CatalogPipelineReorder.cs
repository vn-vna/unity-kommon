using System;

namespace Com.Scheherazade.Common.Frameworks.PuzzleLevels.Editor.Catalogs
{
    /// <summary>Uncommitted drag candidate. No draft mutation until the caller records one Undo edit.</summary>
    public sealed class CatalogPipelineReorder
    {
        public string CatalogId { get; }
        public string PluginId { get; }
        public CatalogStage Stage { get; }
        private readonly string _configuration;
        private readonly int _origin;
        private bool _cancelled;

        public CatalogPipelineReorder(PuzzleLevelCatalog catalog, CatalogStage stage, string pluginId, string configuration)
        {
            if (!TryLocate(catalog, stage, pluginId, out int origin)) throw new ArgumentException("Invalid reorder source.");
            CatalogId = catalog.id;
            Stage = stage;
            PluginId = pluginId;
            _configuration = configuration;
            _origin = origin;
        }

        public void Cancel() => _cancelled = true;

        public bool TryResolve(PuzzleLevelCatalog catalog, string configuration, int target, out int origin)
        {
            origin = -1;
            return !_cancelled && catalog != null && catalog.id == CatalogId && configuration == _configuration
                && CanMove(catalog, Stage, PluginId, target, out origin) && origin == _origin;
        }

        public static bool CanMove(PuzzleLevelCatalog catalog, CatalogStage stage, string pluginId, int target, out int origin)
        {
            origin = -1;
            return TryLocate(catalog, stage, pluginId, out origin)
                && target >= 0 && target < catalog.GetStage(stage).Count && target != origin;
        }

        private static bool TryLocate(PuzzleLevelCatalog catalog, CatalogStage stage, string pluginId, out int origin)
        {
            origin = -1;
            if (catalog == null || string.IsNullOrEmpty(pluginId) || !Enum.IsDefined(typeof(CatalogStage), stage)) return false;
            var entries = catalog.GetStage(stage);
            if (entries == null || entries.Count > CatalogPipeline.MaximumPluginsPerStage) return false;
            for (int index = 0; index < entries.Count; index++)
            {
                if (entries[index]?.id != pluginId) continue;
                if (origin >= 0) return false;
                if (entries[index].plugin != null && entries[index].plugin.Stage != stage) return false;
                origin = index;
            }
            return origin >= 0;
        }
    }
}
