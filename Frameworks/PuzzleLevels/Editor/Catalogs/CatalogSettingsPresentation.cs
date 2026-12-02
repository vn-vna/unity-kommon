using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using UnityEngine;

namespace Com.Scheherazade.Common.Frameworks.PuzzleLevels.Editor.Catalogs
{
    public enum CatalogPublicationAvailability
    {
        Ready, Busy, EditorUnavailable, Conflict, NotPrepared, Stale, Invalid,
        Unapplied, NoSelection, BuildOnly, NoManualFiles
    }

    public sealed class CatalogSettingsIssue
    {
        public string CatalogId { get; }
        public string CatalogName { get; }
        public string Message { get; }

        public CatalogSettingsIssue(string catalogId, string catalogName, string message)
        {
            CatalogId = catalogId;
            CatalogName = catalogName;
            Message = message;
        }
    }

    /// <summary>Derived presentation only; settings, validation and operations retain their existing owners.</summary>
    public static class CatalogSettingsPresentation
    {
        public const int IssuesPerPage = 5;

        [Serializable]
        private sealed class SavedCollection
        {
            public List<PuzzleLevelCatalog> catalogs = new List<PuzzleLevelCatalog>();
        }

        public static HashSet<string> ChangedCatalogIds(IReadOnlyList<PuzzleLevelCatalog> catalogs, string savedJson)
        {
            SavedCollection saved = string.IsNullOrEmpty(savedJson) ? new SavedCollection() : JsonUtility.FromJson<SavedCollection>(savedJson);
            var changed = new HashSet<string>(StringComparer.Ordinal);
            foreach (PuzzleLevelCatalog catalog in catalogs)
            {
                if (catalog == null) continue;
                PuzzleLevelCatalog baseline = saved?.catalogs?.Find(item => item != null && item.id == catalog.id);
                if (baseline == null || JsonUtility.ToJson(catalog) != JsonUtility.ToJson(baseline))
                {
                    changed.Add(catalog.id);
                }
            }
            return changed;
        }

        public static CatalogPublicationAvailability PublicationAvailability(
            CatalogCollectionPlan collection, string selectedId, bool busy, bool editorUnavailable,
            bool conflict, bool current, bool dirty)
        {
            if (busy) return CatalogPublicationAvailability.Busy;
            if (editorUnavailable) return CatalogPublicationAvailability.EditorUnavailable;
            if (conflict) return CatalogPublicationAvailability.Conflict;
            if (collection == null) return CatalogPublicationAvailability.NotPrepared;
            if (!current) return CatalogPublicationAvailability.Stale;
            if (!collection.IsValid) return CatalogPublicationAvailability.Invalid;
            if (dirty) return CatalogPublicationAvailability.Unapplied;
            CatalogPlan plan = collection.Catalogs.FirstOrDefault(item => item.Id == selectedId);
            if (plan == null) return CatalogPublicationAvailability.NoSelection;
            if (plan.Deliveries.Any(item => item.Trigger == CatalogPublishTrigger.Manual)) return CatalogPublicationAvailability.Ready;
            return plan.Deliveries.Any(item => item.Trigger == CatalogPublishTrigger.PlayerBuild)
                ? CatalogPublicationAvailability.BuildOnly : CatalogPublicationAvailability.NoManualFiles;
        }

        public static IReadOnlyList<CatalogSettingsIssue> Issues(CatalogCollectionPlan plan, IReadOnlyList<PuzzleLevelCatalog> catalogs)
        {
            var issues = new List<CatalogSettingsIssue>();
            if (plan == null) return issues;
            foreach (CatalogPlan catalog in plan.Catalogs)
            {
                PuzzleLevelCatalog target = catalogs.FirstOrDefault(item => item != null && item.id == catalog.Id);
                string name = target == null ? catalog.Id ?? "?" : target.name + " · " + target.branch;
                foreach (string error in catalog.Errors)
                {
                    issues.Add(new CatalogSettingsIssue(catalog.Id, name, error));
                }
            }
            return issues;
        }

        public static int PageCount(int count, int pageSize = IssuesPerPage)
        {
            if (pageSize < 1) throw new ArgumentOutOfRangeException(nameof(pageSize));
            return Math.Max(1, (Math.Max(0, count) + pageSize - 1) / pageSize);
        }

        public static float RevealScroll(float scroll, float viewportHeight, float top, float height)
        {
            if (viewportHeight <= 0) return Math.Max(0, scroll);
            if (top < scroll) return Math.Max(0, top);
            if (top + height > scroll + viewportHeight) return Math.Max(0, top + height - viewportHeight);
            return Math.Max(0, scroll);
        }

        public static bool CanSwitchContext(bool busy, bool publishing) => !busy || !publishing;

        public static CatalogUploadInput ResolveUploadInput(PuzzleLevelCatalog catalog, CatalogUploader uploader)
        {
            if (uploader.input != CatalogUploadInput.Auto) return uploader.input;
            bool packed = catalog.packers != null && catalog.packers.Any(entry => entry != null && entry.enabled && entry.plugin is CatalogPacker);
            return packed ? CatalogUploadInput.PackedOutputs : CatalogUploadInput.Artifacts;
        }

        public static string PluginSummary(CatalogPipelinePlugin plugin, bool vietnamese)
        {
            switch (plugin)
            {
                case FolderCatalogCollector folder: return folder.folder + " · " + folder.patterns;
                case ExplicitCatalogCollector files: return (files.entries?.Count ?? 0) + (vietnamese ? " tệp chỉ định" : " explicit files");
                case GitCatalogCollector git: return git.repository + " · " + git.revision;
                case LooseCatalogPacker loose: return loose.manifest;
                case ZipCatalogPacker zip: return zip.archivePath;
                case StreamingAssetsCatalogPublisher build: return "StreamingAssets/" + build.prefix;
                case LocalFolderCatalogPublisher local: return local.rootFolder + " / " + local.folder;
                case RemoteCatalogPublisher remote: return remote.endpoint + " / " + remote.prefix;
                default: return vietnamese ? "Mở để cấu hình" : "Expand to configure";
            }
        }

        public static string DisplayName(string value, bool vietnamese)
        {
            if (string.IsNullOrEmpty(value)) return value ?? "";
            int separator = value.IndexOf(" / ", StringComparison.Ordinal);
            if (separator < 0) return value;
            string translation = value.Substring(separator + 3);
            // Adapt the existing bilingual labels, not arbitrary custom names such as "JSON / BSON".
            bool hasDiacritics = translation.Normalize(NormalizationForm.FormD)
                .Any(character => CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark);
            if (!hasDiacritics && translation.IndexOf('đ') < 0 && translation.IndexOf('Đ') < 0) return value;
            return vietnamese ? translation : value.Substring(0, separator);
        }

        public static string FieldLabel(CatalogPipelinePlugin plugin, string fieldName, bool vietnamese)
        {
            if (fieldName != "folder") return null;
            if (plugin is FolderCatalogCollector) return vietnamese ? "Thư mục nguồn" : "Source folder";
            if (plugin is LocalFolderCatalogPublisher) return vietnamese ? "Mẫu thư mục đích" : "Destination subfolder template";
            return null;
        }

        public static string FieldHint(CatalogPipelinePlugin plugin, string fieldName, bool vietnamese)
        {
            if (plugin is FolderCatalogCollector && fieldName == "folder")
            {
                return vietnamese ? "Đường dẫn tương đối từ thư mục dự án Unity, ví dụ Assets/__Project/Levels. Không hỗ trợ token mẫu."
                    : "Relative to the Unity project folder, e.g. Assets/__Project/Levels. This source path does not expand template tokens.";
            }
            if (plugin is LocalFolderCatalogPublisher && fieldName == "rootFolder")
            {
                return vietnamese ? "Đường dẫn tuyệt đối hoặc tương đối từ dự án Unity. Xuất thủ công không được ghi vào Assets, Packages hoặc ProjectSettings."
                    : "Absolute or relative to the Unity project folder. Manual publication cannot write into Assets, Packages or ProjectSettings.";
            }
            if ((fieldName == "folder" && plugin is LocalFolderCatalogPublisher) || (fieldName == "prefix" && plugin is RemoteCatalogPublisher))
            {
                return vietnamese ? "Token: {catalog}, {branch}, {release}. Kiểm tra đường dẫn đã giải quyết trong bản xem trước Upload."
                    : "Tokens: {catalog}, {branch}, {release}. Inspect resolved destinations in the Upload preview.";
            }
            if (fieldName == "payloadPaths" || fieldName == "manifest" || fieldName == "archivePath")
            {
                return vietnamese ? "Đường dẫn tương đối trong gói. Token: {catalog}, {branch}; đường dẫn dữ liệu thêm {id}, {ext}. Xem đường dẫn chính xác trong Package."
                    : "Package-relative path. Tokens: {catalog}, {branch}; payload paths also support {id}, {ext}. Inspect exact paths in Package.";
            }
            return null;
        }
    }
}
