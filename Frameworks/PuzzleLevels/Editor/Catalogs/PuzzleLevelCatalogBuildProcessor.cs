using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace Com.Scheherazade.Common.Frameworks.PuzzleLevels.Editor.Catalogs
{
    public sealed class PuzzleLevelCatalogDraft : ScriptableObject
    {
        public List<PuzzleLevelCatalog> catalogs = new List<PuzzleLevelCatalog>();
    }

    public static class CatalogProjectActions
    {
        public static PuzzleLevelCatalogDraft CreateDraft()
        {
            var draft = ScriptableObject.CreateInstance<PuzzleLevelCatalogDraft>();
            // HideAndDontSave includes NotEditable, which disables every native SerializedProperty field.
            draft.hideFlags = HideFlags.HideAndDontSave & ~HideFlags.NotEditable;
            JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(PuzzleLevelCatalogSettings.instance), draft);
            return draft;
        }

        public static PuzzleLevelCatalogDraft Snapshot(PuzzleLevelCatalogDraft draft)
        {
            var copy = ScriptableObject.CreateInstance<PuzzleLevelCatalogDraft>();
            copy.hideFlags = HideFlags.HideAndDontSave & ~HideFlags.NotEditable;
            JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(draft), copy);
            return copy;
        }

        public static void Apply(CatalogCollectionPlan plan, PuzzleLevelCatalogDraft draft, string expectedBase)
        {
            string current = JsonUtility.ToJson(PuzzleLevelCatalogSettings.instance);
            if (current != expectedBase) throw new InvalidOperationException("Saved catalog settings changed. Revert/review before applying this draft.");
            if (plan == null || !plan.IsValid || plan.Configuration != JsonUtility.ToJson(draft))
                throw new InvalidOperationException("The prepared configuration is stale or invalid.");
            Undo.RecordObject(PuzzleLevelCatalogSettings.instance, "Apply Level Catalog Settings");
            JsonUtility.FromJsonOverwrite(plan.Configuration, PuzzleLevelCatalogSettings.instance);
            PuzzleLevelCatalogSettings.instance.Persist();
        }

        public static CatalogCollectionPlan PrepareBuild()
        {
            var snapshot = CreateDraft();
            try
            {
                SelectBuildCatalogs(snapshot);
                string root = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
                string configuration = JsonUtility.ToJson(snapshot);
                CatalogCollectionPlan plan = Task.Run(() => CatalogPipeline.PrepareAsync(snapshot.catalogs, root, configuration, CancellationToken.None)).GetAwaiter().GetResult();
                CatalogPipeline.NotifyBuildPlanValidated(plan);
                return plan;
            }
            finally { UnityEngine.Object.DestroyImmediate(snapshot); }
        }

        private static void SelectBuildCatalogs(PuzzleLevelCatalogDraft snapshot)
        {
            foreach (PuzzleLevelCatalog catalog in snapshot.catalogs)
            {
                if (catalog == null) throw new InvalidDataException("Missing catalog configuration.");
                if (!catalog.enabled) continue;
                if (catalog.uploaders == null || catalog.uploaders.Any(entry => entry == null || (entry.enabled && !(entry.plugin is CatalogUploader))))
                    throw new InvalidDataException("Restore or explicitly remove the missing/incompatible uploader before building: " + catalog.id);
            }
            // An empty uploader stage is valid. An unknown enabled type is not evidence that a catalog is manual-only.
            snapshot.catalogs.RemoveAll(catalog => !catalog.enabled || !catalog.uploaders.Any(entry =>
                entry.enabled && entry.plugin is CatalogUploader uploader && uploader.Trigger == CatalogPublishTrigger.PlayerBuild));
            foreach (PuzzleLevelCatalog catalog in snapshot.catalogs)
                catalog.uploaders.RemoveAll(entry => !entry.enabled || !(entry.plugin is CatalogUploader uploader) || uploader.Trigger != CatalogPublishTrigger.PlayerBuild);
        }

        /// <summary>Prepare immutable payload files and deduplicate identical legacy StreamingAssets without modifying them.</summary>
        public static IReadOnlyList<KeyValuePair<string, string>> StageBuild(CatalogCollectionPlan plan, string projectRoot)
        {
            CatalogPipeline.ValidateBuildPlan(plan);
            string staging = Path.GetFullPath(Path.Combine(projectRoot, "../artifacts/puzzlelevels/catalogs/build"));
            var result = new List<KeyValuePair<string, string>>();
            foreach (CatalogDelivery delivery in plan.Deliveries.Where(file => file.Trigger == CatalogPublishTrigger.PlayerBuild))
            {
                string physical = CatalogPaths.UnderRoot(Path.Combine(projectRoot, "Assets/StreamingAssets"), delivery.Key);
                if (File.Exists(physical))
                {
                    if (FolderCatalogCollector.Read(physical, delivery.Key).Hash != delivery.Artifact.Hash)
                        throw new InvalidDataException("Build output conflicts with an existing StreamingAssets file: " + delivery.Key);
                    continue;
                }
                string file = CatalogPaths.UnderRoot(staging, delivery.Artifact.Hash + "/" + delivery.Key);
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                if (!File.Exists(file)) File.WriteAllBytes(file, delivery.Artifact.ReadBytes());
                else if (FolderCatalogCollector.Read(file, delivery.Key).Hash != delivery.Artifact.Hash)
                    throw new InvalidDataException("Prepared build file changed: " + delivery.Key);
                result.Add(new KeyValuePair<string, string>(file, delivery.Key));
            }
            return result.AsReadOnly();
        }
    }

    public sealed class PuzzleLevelCatalogBuildProcessor : BuildPlayerProcessor
    {
        public override int callbackOrder => -1000;
        public override void PrepareForBuild(BuildPlayerContext buildPlayerContext)
        {
#if !CREATIVE_SIMULATOR_BUILD
            // The creative simulator consumes the host's accepted snapshot, not product catalogs.
            try
            {
                CatalogCollectionPlan plan = CatalogProjectActions.PrepareBuild();
                string root = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
                foreach (var path in CatalogProjectActions.StageBuild(plan, root))
                    buildPlayerContext.AddAdditionalPathToStreamingAssets(path.Key, path.Value);
            }
            catch (Exception exception) { throw new BuildFailedException("Level catalog preparation failed: " + exception.Message); }
#endif
        }
    }
}
