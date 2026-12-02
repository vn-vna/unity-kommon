using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Com.Scheherazade.Common.Frameworks.PuzzleLevels.Editor.Catalogs
{
    public enum CatalogStage { Collector, Validator, Transformer, Packer, Uploader }
    public enum CatalogUploadInput { Auto, PackedOutputs, Artifacts }
    public enum CatalogPublishTrigger { Manual, PlayerBuild }

    /// <summary>Optional project-owned setup recipes. Invoked only through the explicit Add Catalog menu.</summary>
    public abstract class CatalogTemplate
    {
        public abstract string DisplayName { get; }
        public abstract IReadOnlyList<PuzzleLevelCatalog> Create(string projectRoot);
    }

    [FilePath("ProjectSettings/PuzzleLevelCatalogs.asset", FilePathAttribute.Location.ProjectFolder)]
    public sealed class PuzzleLevelCatalogSettings : ScriptableSingleton<PuzzleLevelCatalogSettings>
    {
        public List<PuzzleLevelCatalog> catalogs = new List<PuzzleLevelCatalog>();
        public void Persist() => Save(true);
    }

    [Serializable]
    public sealed class PuzzleLevelCatalog
    {
        public string id = Guid.NewGuid().ToString("N");
        public string name = "Level catalog";
        public string branch = "Test";
        public bool enabled = true;
        public List<CatalogPluginEntry> collectors = new List<CatalogPluginEntry>();
        public List<CatalogPluginEntry> validators = new List<CatalogPluginEntry>();
        public List<CatalogPluginEntry> transformers = new List<CatalogPluginEntry>();
        public List<CatalogPluginEntry> packers = new List<CatalogPluginEntry>();
        public List<CatalogPluginEntry> uploaders = new List<CatalogPluginEntry>();

        public List<CatalogPluginEntry> GetStage(CatalogStage stage)
        {
            switch (stage)
            {
                case CatalogStage.Collector: return collectors;
                case CatalogStage.Validator: return validators;
                case CatalogStage.Transformer: return transformers;
                case CatalogStage.Packer: return packers;
                case CatalogStage.Uploader: return uploaders;
                default: throw new ArgumentOutOfRangeException(nameof(stage));
            }
        }
    }

    [Serializable]
    public sealed class CatalogPluginEntry
    {
        public string id = Guid.NewGuid().ToString("N");
        public bool enabled = true;
        [SerializeReference] public CatalogPipelinePlugin plugin;

        public CatalogPluginEntry() { }
        public CatalogPluginEntry(CatalogPipelinePlugin plugin) { this.plugin = plugin; }
    }

    /// <summary>Editor-only extension point. Implementations must not use Unity objects on worker threads.</summary>
    [Serializable]
    public abstract class CatalogPipelinePlugin
    {
        public abstract CatalogStage Stage { get; }
        public virtual string DisplayName => GetType().Name;
    }

    [Serializable]
    public abstract class CatalogCollector : CatalogPipelinePlugin
    {
        public sealed override CatalogStage Stage => CatalogStage.Collector;
        public abstract System.Threading.Tasks.Task<IReadOnlyList<CatalogArtifact>> CollectAsync(CatalogPipelineContext context);
    }

    [Serializable]
    public abstract class CatalogValidator : CatalogPipelinePlugin
    {
        public sealed override CatalogStage Stage => CatalogStage.Validator;
        public abstract void Validate(CatalogPipelineContext context, IReadOnlyList<CatalogArtifact> artifacts);
    }

    [Serializable]
    public abstract class CatalogTransformer : CatalogPipelinePlugin
    {
        public sealed override CatalogStage Stage => CatalogStage.Transformer;
        public abstract IReadOnlyList<CatalogArtifact> Transform(CatalogPipelineContext context, IReadOnlyList<CatalogArtifact> artifacts);
    }

    [Serializable]
    public abstract class CatalogPacker : CatalogPipelinePlugin
    {
        public sealed override CatalogStage Stage => CatalogStage.Packer;
        public abstract IReadOnlyList<CatalogArtifact> Pack(CatalogPipelineContext context, IReadOnlyList<CatalogArtifact> artifacts);
    }

    [Serializable]
    public abstract class CatalogUploader : CatalogPipelinePlugin
    {
        public CatalogUploadInput input = CatalogUploadInput.Auto;
        public sealed override CatalogStage Stage => CatalogStage.Uploader;
        public abstract CatalogPublishTrigger Trigger { get; }
        public abstract IReadOnlyList<CatalogDelivery> Plan(CatalogPipelineContext context, IReadOnlyList<CatalogArtifact> files);
        public abstract System.Threading.Tasks.Task<string> PublishAsync(CatalogDelivery delivery, System.Threading.CancellationToken cancellationToken);
    }
}
