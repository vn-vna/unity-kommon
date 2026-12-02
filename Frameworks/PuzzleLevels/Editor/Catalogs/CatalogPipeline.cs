using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Com.Scheherazade.Common.AsyncResourceLoader;

namespace Com.Scheherazade.Common.Frameworks.PuzzleLevels.Editor.Catalogs
{
    public sealed class CatalogArtifact
    {
        private readonly byte[] _bytes;
        public string Id { get; }
        public string Path { get; }
        public DataType DataType { get; }
        public bool IsCatalog { get; }
        public bool IsArchive { get; }
        public string Hash { get; }
        public long Size => _bytes.LongLength;
        public byte[] ReadBytes() => (byte[])_bytes.Clone();

        public CatalogArtifact(string id, string path, byte[] bytes, DataType dataType = DataType.Binary,
            bool isCatalog = false, bool isArchive = false)
        {
            if (bytes == null || bytes.LongLength > CatalogPipeline.MaximumFileBytes)
                throw new InvalidDataException("Artifact exceeds the file byte budget.");
            CatalogPaths.RequireRelative(path);
            if (string.IsNullOrWhiteSpace(id) || id.Length > 256) throw new InvalidDataException("Invalid artifact ID.");
            Id = id;
            Path = path;
            _bytes = (byte[])bytes.Clone();
            DataType = dataType;
            IsCatalog = isCatalog;
            IsArchive = isArchive;
            Hash = CatalogPaths.Hash(_bytes);
        }
    }

    public sealed class CatalogPipelineContext
    {
        public string ProjectRoot { get; }
        public string CatalogId { get; }
        public string Branch { get; }
        public string StagingRoot { get; }
        public CancellationToken CancellationToken { get; }

        public CatalogPipelineContext(string projectRoot, string catalogId, string branch, CancellationToken cancellationToken)
        {
            ProjectRoot = System.IO.Path.GetFullPath(projectRoot);
            CatalogPaths.RequireSegment(catalogId);
            CatalogPaths.RequireSegment(branch);
            CatalogId = catalogId;
            Branch = branch;
            StagingRoot = System.IO.Path.GetFullPath(System.IO.Path.Combine(ProjectRoot, "../artifacts/puzzlelevels/catalogs"));
            CancellationToken = cancellationToken;
        }

        public string Resolve(string template, CatalogArtifact artifact = null, string release = null)
        {
            string value = (template ?? "").Replace("{catalog}", CatalogId).Replace("{branch}", Branch)
                .Replace("{release}", release ?? "{release}");
            if (artifact != null) value = value.Replace("{id}", artifact.Id).Replace("{ext}", System.IO.Path.GetExtension(artifact.Path));
            CatalogPaths.RequireRelative(value);
            return value;
        }
    }

    public sealed class CatalogDelivery
    {
        public CatalogArtifact Artifact { get; }
        public string Destination { get; }
        public string ReadUrl { get; }
        public string Key { get; }
        public CatalogUploader Uploader { get; }
        public CatalogPublishTrigger Trigger => Uploader.Trigger;
        public CatalogDelivery(CatalogArtifact artifact, string destination, string key, CatalogUploader uploader, string readUrl = "")
        {
            Artifact = artifact ?? throw new ArgumentNullException(nameof(artifact));
            if (string.IsNullOrWhiteSpace(destination) || destination.Length > 4096) throw new InvalidDataException("Invalid delivery destination.");
            CatalogPaths.RequireRelative(key);
            Destination = destination;
            Key = key;
            Uploader = uploader ?? throw new ArgumentNullException(nameof(uploader));
            ReadUrl = readUrl;
        }
    }

    public sealed class CatalogPlan
    {
        public string Id { get; internal set; }
        public IReadOnlyList<CatalogArtifact> Inputs { get; internal set; } = Array.Empty<CatalogArtifact>();
        public IReadOnlyList<CatalogArtifact> Artifacts { get; internal set; } = Array.Empty<CatalogArtifact>();
        public IReadOnlyList<CatalogArtifact> Outputs { get; internal set; } = Array.Empty<CatalogArtifact>();
        public IReadOnlyList<CatalogDelivery> Deliveries { get; internal set; } = Array.Empty<CatalogDelivery>();
        public List<string> Trace { get; } = new List<string>();
        public List<string> Errors { get; } = new List<string>();
    }

    public sealed class CatalogCollectionPlan
    {
        public string Configuration { get; internal set; }
        public IReadOnlyList<CatalogPlan> Catalogs { get; internal set; }
        public bool IsValid => Catalogs.All(catalog => catalog.Errors.Count == 0);
        public IEnumerable<CatalogDelivery> Deliveries => Catalogs.SelectMany(catalog => catalog.Deliveries);
    }

    public sealed class CatalogPublishReceipt
    {
        private readonly List<string> _completed = new List<string>();
        public IReadOnlyList<string> Completed { get { lock (_completed) return _completed.ToArray(); } }
        internal void RecordCompleted(string value) { lock (_completed) _completed.Add(value); }
        public string Status { get; internal set; } = "Pending";
        public string Error { get; internal set; }
        public string PlanHash { get; internal set; }
    }

    public static class CatalogPipeline
    {
        public const int MaximumCatalogs = 32;
        public const int MaximumPluginsPerStage = 16;
        public const int MaximumFiles = 4096;
        public const long MaximumFileBytes = 32 * 1024 * 1024;
        public const long MaximumTotalBytes = 128 * 1024 * 1024;
        public static event Action<CatalogCollectionPlan> BuildPlanValidated;

        // Callers snapshot managed-reference settings on the main thread before entering this worker-only host.
        public static async Task<CatalogCollectionPlan> PrepareAsync(IReadOnlyList<PuzzleLevelCatalog> catalogs,
            string projectRoot, string configuration, CancellationToken cancellationToken)
        {
            if (catalogs == null || catalogs.Count > MaximumCatalogs) throw new InvalidDataException("Catalog collection budget exceeded.");
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var plans = new List<CatalogPlan>();
            long collectionBytes = 0;
            foreach (PuzzleLevelCatalog catalog in catalogs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var plan = new CatalogPlan { Id = catalog?.id };
                plans.Add(plan);
                try
                {
                    if (catalog == null || !ids.Add(catalog.id)) throw new InvalidDataException("Null catalog or duplicate stable catalog ID.");
                    if (!catalog.enabled) { plan.Trace.Add("Disabled / Đã tắt"); continue; }
                    var context = new CatalogPipelineContext(projectRoot, catalog.id, catalog.branch, cancellationToken);
                    await PrepareCatalogAsync(catalog, context, plan).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception exception) { plan.Errors.Add(exception.Message); }
                collectionBytes += plan.Inputs.Sum(file => file.Size) + plan.Artifacts.Sum(file => file.Size) + plan.Outputs.Sum(file => file.Size);
                if (collectionBytes > MaximumTotalBytes * 2)
                {
                    plan.Errors.Add("Collection byte budget exceeded.");
                    break;
                }
            }
            ValidateDestinations(plans);
            return new CatalogCollectionPlan { Configuration = configuration, Catalogs = plans.AsReadOnly() };
        }

        private static async Task PrepareCatalogAsync(PuzzleLevelCatalog catalog, CatalogPipelineContext context, CatalogPlan plan)
        {
            IReadOnlyList<CatalogArtifact> artifacts = Array.Empty<CatalogArtifact>();
            var outputs = new List<CatalogArtifact>();
            var deliveries = new List<CatalogDelivery>();
            bool packed = false;
            var stepIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (CatalogStage stage in Enum.GetValues(typeof(CatalogStage)))
            {
                List<CatalogPluginEntry> steps = catalog.GetStage(stage);
                if (steps == null || steps.Count > MaximumPluginsPerStage) throw new InvalidDataException("Plugin stage budget exceeded.");
                int count = 0;
                foreach (CatalogPluginEntry entry in steps)
                {
                    context.CancellationToken.ThrowIfCancellationRequested();
                    if (entry == null || !stepIds.Add(entry.id)) throw new InvalidDataException("Null step or duplicate plugin ID.");
                    if (!entry.enabled) continue;
                    if (entry.plugin == null || entry.plugin.Stage != stage) throw new InvalidDataException("Missing or incompatible configured plugin in " + stage);
                    count++;
                    int before = artifacts.Count;
                    switch (stage)
                    {
                        case CatalogStage.Collector:
                            artifacts = artifacts.Concat(await ((CatalogCollector)entry.plugin).CollectAsync(context).ConfigureAwait(false)).ToArray();
                            plan.Inputs = artifacts;
                            break;
                        case CatalogStage.Validator: ((CatalogValidator)entry.plugin).Validate(context, artifacts); break;
                        case CatalogStage.Transformer: artifacts = ((CatalogTransformer)entry.plugin).Transform(context, artifacts); break;
                        case CatalogStage.Packer:
                            packed = true;
                            outputs.AddRange(((CatalogPacker)entry.plugin).Pack(context, artifacts));
                            break;
                        case CatalogStage.Uploader:
                            var uploader = (CatalogUploader)entry.plugin;
                            if (!Enum.IsDefined(typeof(CatalogUploadInput), uploader.input)) throw new InvalidDataException("Invalid uploader input policy.");
                            IReadOnlyList<CatalogArtifact> selected = uploader.input == CatalogUploadInput.PackedOutputs
                                || (uploader.input == CatalogUploadInput.Auto && packed) ? outputs : artifacts;
                            deliveries.AddRange(uploader.Plan(context, selected));
                            break;
                    }
                    ValidateFiles(artifacts, true);
                    ValidateFiles(outputs, false);
                    if (deliveries.Count > MaximumFiles || deliveries.Sum(file => file.Artifact.Size) > MaximumTotalBytes)
                        throw new InvalidDataException("Delivery budget exceeded.");
                    plan.Trace.Add(stage + " · " + entry.plugin.DisplayName + " · " + before + " → "
                        + (stage == CatalogStage.Uploader ? deliveries.Count : stage == CatalogStage.Packer ? outputs.Count : artifacts.Count));
                }
                if (count == 0) plan.Trace.Add(stage + " · skipped / bỏ qua");
            }
            plan.Artifacts = artifacts;
            plan.Outputs = outputs.AsReadOnly();
            plan.Deliveries = deliveries.AsReadOnly();
        }

        public static void ValidateFiles(IReadOnlyList<CatalogArtifact> files, bool uniqueIds)
        {
            if (files == null || files.Count > MaximumFiles) throw new InvalidDataException("Artifact count budget exceeded.");
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ids = new HashSet<string>(StringComparer.Ordinal);
            long total = 0;
            foreach (CatalogArtifact file in files)
            {
                if (file == null || !paths.Add(file.Path) || (uniqueIds && !ids.Add(file.Id))) throw new InvalidDataException("Null artifact or duplicate output path/resource ID.");
                total = checked(total + file.Size);
                if (total > MaximumTotalBytes) throw new InvalidDataException("Total artifact byte budget exceeded.");
            }
            foreach (string path in paths)
            {
                string parent = System.IO.Path.GetDirectoryName(path)?.Replace('\\', '/');
                while (!string.IsNullOrEmpty(parent))
                {
                    if (paths.Contains(parent)) throw new InvalidDataException("Output file/directory conflict: " + path);
                    parent = System.IO.Path.GetDirectoryName(parent)?.Replace('\\', '/');
                }
            }
        }

        private static void ValidateDestinations(IReadOnlyList<CatalogPlan> plans)
        {
            var destinations = new Dictionary<string, CatalogPlan>(StringComparer.Ordinal);
            foreach (CatalogPlan plan in plans)
            {
                foreach (CatalogDelivery delivery in plan.Deliveries)
                {
                    string key = delivery.Trigger == CatalogPublishTrigger.PlayerBuild || delivery.Destination.StartsWith("file:", StringComparison.Ordinal)
                        ? delivery.Destination.ToUpperInvariant() : delivery.Destination;
                    if (destinations.TryGetValue(key, out CatalogPlan previous))
                    {
                        string error = "Conflicting publisher destination: " + delivery.Destination;
                        previous.Errors.Add(error);
                        if (previous != plan) plan.Errors.Add(error);
                    }
                    else destinations.Add(key, plan);
                }
            }
            foreach (var entry in destinations)
            {
                int separator = entry.Key.LastIndexOf('/');
                while (separator > entry.Key.IndexOf(':') + 1)
                {
                    string parent = entry.Key.Substring(0, separator);
                    if (destinations.TryGetValue(parent, out CatalogPlan other))
                    {
                        entry.Value.Errors.Add("Publisher file/directory conflict: " + entry.Key);
                        other.Errors.Add("Publisher file/directory conflict: " + parent);
                    }
                    separator = entry.Key.LastIndexOf('/', separator - 1);
                }
            }
        }

        public static async Task PublishAsync(CatalogCollectionPlan plan, string catalogId, CatalogPublishReceipt receipt, CancellationToken token)
        {
            if (plan == null || !plan.IsValid) throw new InvalidOperationException("Prepare a valid collection before publishing.");
            var deliveries = plan.Catalogs.Single(catalog => catalog.Id == catalogId).Deliveries
                .Where(file => file.Trigger == CatalogPublishTrigger.Manual).OrderBy(file => file.Artifact.IsCatalog).ToArray();
            receipt.PlanHash = DeliveryHash(plan.Catalogs.Single(catalog => catalog.Id == catalogId));
            try
            {
                foreach (CatalogDelivery delivery in deliveries)
                {
                    token.ThrowIfCancellationRequested();
                    string result = await delivery.Uploader.PublishAsync(delivery, token).ConfigureAwait(false);
                    receipt.RecordCompleted(delivery.Destination + " · " + result);
                }
                receipt.Status = "Completed / Hoàn tất";
            }
            catch (OperationCanceledException) { receipt.Status = "Cancelled; writes may remain / Đã hủy; có thể đã ghi dữ liệu"; }
            catch (Exception exception) { receipt.Status = "Failed; partial writes may remain / Lỗi; có thể đã ghi một phần"; receipt.Error = exception.Message; }
        }

        public static string DeliveryHash(CatalogPlan plan) => CatalogPaths.Hash(Encoding.UTF8.GetBytes(string.Join("\n",
            plan.Deliveries.Select(file => file.Destination + "\t" + file.Artifact.Hash))));

        public static void ValidateBuildPlan(CatalogCollectionPlan plan)
        {
            if (!plan.IsValid) throw new InvalidDataException(string.Join("\n", plan.Catalogs.SelectMany(catalog => catalog.Errors)));
        }

        internal static void NotifyBuildPlanValidated(CatalogCollectionPlan plan)
        {
            ValidateBuildPlan(plan);
            BuildPlanValidated?.Invoke(plan);
        }
    }

    public static class CatalogPaths
    {
        public static string Hash(byte[] bytes)
        {
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }

        public static void RequireSegment(string value)
        {
            RequireRelative(value);
            if (value.Contains("/")) throw new InvalidDataException("Expected a single safe path segment.");
        }

        public static void RequireRelative(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > 1024 || System.IO.Path.IsPathRooted(value)
                || value.IndexOfAny(new[] { '\\', ':', '{', '}', '?', '#', '%', '*', '"', '<', '>', '|' }) >= 0)
                throw new InvalidDataException("Unsafe relative path: " + value);
            foreach (string part in value.Split('/'))
            {
                string stem = part.Split('.')[0].ToUpperInvariant();
                if (part.Length == 0 || part.Length > 255 || part == "." || part == ".." || part.EndsWith(".") || part.Trim() != part
                    || part.Any(char.IsControl) || new[] { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" }.Contains(stem))
                    throw new InvalidDataException("Unsafe path segment: " + value);
            }
        }

        public static string UnderRoot(string root, string relative)
        {
            RequireRelative(relative);
            string fullRoot = System.IO.Path.GetFullPath(root);
            string full = System.IO.Path.GetFullPath(System.IO.Path.Combine(fullRoot, relative));
            if (!full.StartsWith(fullRoot.TrimEnd(System.IO.Path.DirectorySeparatorChar, '/') + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Path escapes its root.");
            RejectLinks(full);
            return full;
        }

        public static void RejectLinks(string path)
        {
            for (string current = System.IO.Path.GetFullPath(path); current != null; current = System.IO.Path.GetDirectoryName(current))
                if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Symbolic links/junctions are not allowed: " + current);
        }

        public static Uri Https(string value)
        {
            if (!Uri.TryCreate(value, UriKind.Absolute, out Uri uri) || uri.Scheme != "https" || !string.IsNullOrEmpty(uri.UserInfo)
                || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment)) throw new InvalidDataException("Use an HTTPS base URL without credentials/query/fragment.");
            return uri;
        }

        public static string Url(string baseUrl, string key) => Https(baseUrl).AbsoluteUri.TrimEnd('/') + "/" + string.Join("/", key.Split('/').Select(Uri.EscapeDataString));
        public static string Release(IReadOnlyList<CatalogArtifact> files) => Hash(Encoding.UTF8.GetBytes(string.Join("\n", files.OrderBy(file => file.Path, StringComparer.Ordinal).Select(file => file.Path + "\t" + file.Hash))));
    }
}
