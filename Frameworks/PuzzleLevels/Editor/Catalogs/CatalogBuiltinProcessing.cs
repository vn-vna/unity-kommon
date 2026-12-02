using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Com.Scheherazade.Common.AsyncResourceLoader;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Com.Scheherazade.Common.Frameworks.PuzzleLevels.Editor.Catalogs
{
    [Serializable]
    public sealed class FolderCatalogCollector : CatalogCollector
    {
        public string folder = "Assets/__Project/Levels";
        public string patterns = "*.json;*.bytes";
        public bool recursive = true;
        public override string DisplayName => "Folder / Thư mục";

        public override Task<IReadOnlyList<CatalogArtifact>> CollectAsync(CatalogPipelineContext context)
        {
            string root = CatalogPaths.UnderRoot(context.ProjectRoot, folder);
            if (!Directory.Exists(root)) throw new DirectoryNotFoundException("Collector folder does not exist: " + folder);
            string[] filters = patterns.Split(';');
            if (filters.Length > 16 || filters.Any(pattern => string.IsNullOrWhiteSpace(pattern) || pattern.IndexOfAny(new[] { '/', '\\', ':' }) >= 0))
                throw new InvalidDataException("Use up to 16 filename globs separated by semicolons.");
            var found = new SortedSet<string>(StringComparer.Ordinal);
            var pending = new Queue<string>();
            pending.Enqueue(root);
            int visited = 0;
            while (pending.Count != 0)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                string directory = pending.Dequeue();
                CatalogPaths.RejectLinks(directory);
                foreach (string path in Directory.EnumerateFileSystemEntries(directory))
                {
                    context.CancellationToken.ThrowIfCancellationRequested();
                    if (++visited > 32768) throw new InvalidDataException("Folder scan budget exceeded; narrow the source folder.");
                    CatalogPaths.RejectLinks(path);
                    if (Directory.Exists(path)) { if (recursive) pending.Enqueue(path); continue; }
                    string name = Path.GetFileName(path);
                    if (name.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!filters.Any(pattern => Glob(pattern, name))) continue;
                    found.Add(path);
                    if (found.Count > CatalogPipeline.MaximumFiles) throw new InvalidDataException("Source file count budget exceeded.");
                }
            }
            var result = new List<CatalogArtifact>();
            long total = 0;
            foreach (string path in found)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                total += new FileInfo(path).Length;
                if (total > CatalogPipeline.MaximumTotalBytes) throw new InvalidDataException("Source bytes exceed budget.");
                result.Add(Read(path, path.Substring(root.Length + 1).Replace('\\', '/')));
            }
            return Task.FromResult<IReadOnlyList<CatalogArtifact>>(result.AsReadOnly());
        }

        private static bool Glob(string pattern, string value)
        {
            if (pattern.Length > 128) throw new InvalidDataException("Glob exceeds budget.");
            return System.Text.RegularExpressions.Regex.IsMatch(value, "^" + System.Text.RegularExpressions.Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        }

        internal static CatalogArtifact Read(string fullPath, string relativePath, string id = null)
        {
            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > CatalogPipeline.MaximumFileBytes) throw new InvalidDataException("Source file exceeds budget: " + relativePath);
            byte[] bytes = new byte[checked((int)stream.Length)];
            int offset = 0;
            while (offset < bytes.Length)
            {
                int read = stream.Read(bytes, offset, bytes.Length - offset);
                if (read == 0) throw new EndOfStreamException("Source changed while reading.");
                offset += read;
            }
            return new CatalogArtifact(id ?? Path.GetFileNameWithoutExtension(relativePath), relativePath, bytes,
                Path.GetExtension(relativePath).Equals(".json", StringComparison.OrdinalIgnoreCase) ? DataType.Text : DataType.Binary);
        }
    }

    [Serializable]
    public sealed class ExplicitCatalogCollector : CatalogCollector
    {
        [Serializable] public sealed class Entry { public string id; public string path; }
        public List<Entry> entries = new List<Entry>();
        public override string DisplayName => "Explicit files / Tệp chỉ định";
        public override Task<IReadOnlyList<CatalogArtifact>> CollectAsync(CatalogPipelineContext context)
        {
            if (entries == null || entries.Count > CatalogPipeline.MaximumFiles) throw new InvalidDataException("Explicit entry budget exceeded.");
            var result = new List<CatalogArtifact>();
            long total = 0;
            foreach (Entry entry in entries)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                string path = CatalogPaths.UnderRoot(context.ProjectRoot, entry.path);
                total += new FileInfo(path).Length;
                if (total > CatalogPipeline.MaximumTotalBytes) throw new InvalidDataException("Source bytes exceed budget.");
                result.Add(FolderCatalogCollector.Read(path, entry.path, entry.id));
            }
            return Task.FromResult<IReadOnlyList<CatalogArtifact>>(result.AsReadOnly());
        }
    }

    [Serializable]
    public sealed class CatalogByteBudgetValidator : CatalogValidator
    {
        public int maximumFileBytes = 8 * 1024 * 1024;
        public int maximumTotalBytes = 64 * 1024 * 1024;
        public override string DisplayName => "Content byte budgets / Giới hạn dữ liệu";
        public override void Validate(CatalogPipelineContext context, IReadOnlyList<CatalogArtifact> artifacts)
        {
            if (maximumFileBytes < 1 || maximumTotalBytes < 1 || artifacts.Any(file => file.Size > maximumFileBytes)
                || artifacts.Sum(file => file.Size) > maximumTotalBytes) throw new InvalidDataException("Configured content byte budget exceeded.");
        }
    }

    [Serializable]
    public sealed class CatalogJsonValidator : CatalogValidator
    {
        public override string DisplayName => "Strict JSON / JSON nghiêm ngặt";
        public override void Validate(CatalogPipelineContext context, IReadOnlyList<CatalogArtifact> artifacts)
        {
            foreach (CatalogArtifact artifact in artifacts)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                using var text = new StringReader(new UTF8Encoding(false, true).GetString(artifact.ReadBytes()).TrimStart('\uFEFF'));
                using var reader = new JsonTextReader(text) { MaxDepth = 64, DateParseHandling = DateParseHandling.None };
                JToken.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                if (reader.Read()) throw new InvalidDataException("Trailing JSON content: " + artifact.Path);
            }
        }
    }

    [Serializable]
    public sealed class CatalogGZipTransformer : CatalogTransformer
    {
        public override string DisplayName => "GZip compression / Nén GZip";
        public override IReadOnlyList<CatalogArtifact> Transform(CatalogPipelineContext context, IReadOnlyList<CatalogArtifact> artifacts)
        {
            var result = new List<CatalogArtifact>();
            foreach (CatalogArtifact artifact in artifacts)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                using var output = new MemoryStream();
                using (var gzip = new GZipStream(output, CompressionLevel.Optimal, true))
                {
                    byte[] bytes = artifact.ReadBytes();
                    gzip.Write(bytes, 0, bytes.Length);
                }
                result.Add(new CatalogArtifact(artifact.Id, artifact.Path + ".gz", output.ToArray()));
            }
            return result.AsReadOnly();
        }
    }

    [Serializable]
    public sealed class LooseCatalogPacker : CatalogPacker
    {
        public string manifest = "LevelCatalogs/{branch}.json";
        public string payloadPaths = "Levels/{branch}/{id}{ext}";
        public override string DisplayName => "Catalog + loose files / Catalog và tệp rời";
        public override IReadOnlyList<CatalogArtifact> Pack(CatalogPipelineContext context, IReadOnlyList<CatalogArtifact> artifacts)
        {
            if (artifacts.Count == 0) return Array.Empty<CatalogArtifact>();
            var result = new List<CatalogArtifact>();
            var entries = new List<CatalogEntry>();
            foreach (CatalogArtifact artifact in artifacts.OrderBy(file => file.Id, StringComparer.Ordinal))
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                string path = context.Resolve(payloadPaths, artifact);
                result.Add(new CatalogArtifact(artifact.Id, path, artifact.ReadBytes(), artifact.DataType));
                entries.Add(new CatalogEntry { Id = artifact.Id, Type = artifact.DataType, RelativePath = path, ContentHash = artifact.Hash });
            }
            byte[] bytes = new UTF8Encoding(false).GetBytes(JsonConvert.SerializeObject(new { Version = 1, Entries = entries }, Formatting.Indented) + "\n");
            result.Add(new CatalogArtifact("@catalog", context.Resolve(manifest), bytes, DataType.Text, isCatalog: true));
            return result.AsReadOnly();
        }
    }

    [Serializable]
    public sealed class ZipCatalogPacker : CatalogPacker
    {
        public string archivePath = "Archives/{catalog}-{branch}.zip";
        public string payloadPaths = "Levels/{branch}/{id}{ext}";
        public override string DisplayName => "ZIP archive / Gói ZIP";
        public override IReadOnlyList<CatalogArtifact> Pack(CatalogPipelineContext context, IReadOnlyList<CatalogArtifact> artifacts)
        {
            if (artifacts.Count == 0) return Array.Empty<CatalogArtifact>();
            var loose = new LooseCatalogPacker { manifest = "catalog.json", payloadPaths = payloadPaths }.Pack(context, artifacts);
            CatalogPipeline.ValidateFiles(loose, false);
            using var output = new MemoryStream();
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
            {
                foreach (CatalogArtifact file in loose)
                {
                    context.CancellationToken.ThrowIfCancellationRequested();
                    ZipArchiveEntry entry = zip.CreateEntry(file.Path, CompressionLevel.Optimal);
                    entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
                    using Stream stream = entry.Open();
                    byte[] bytes = file.ReadBytes();
                    stream.Write(bytes, 0, bytes.Length);
                    if (output.Length > CatalogPipeline.MaximumFileBytes) throw new InvalidDataException("ZIP exceeds file byte budget.");
                }
            }
            return new[] { new CatalogArtifact("@archive", context.Resolve(archivePath), output.ToArray(), isArchive: true) };
        }
    }
}
