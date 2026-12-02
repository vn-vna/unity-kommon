using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Com.Scheherazade.Common.AsyncResourceLoader.Editor;

namespace Com.Scheherazade.Common.Frameworks.PuzzleLevels.Editor.Catalogs
{
    [Serializable]
    public sealed class StreamingAssetsCatalogPublisher : CatalogUploader
    {
        public string prefix = "";
        public override string DisplayName => "StreamingAssets · build only / chỉ khi build";
        public override CatalogPublishTrigger Trigger => CatalogPublishTrigger.PlayerBuild;
        public override IReadOnlyList<CatalogDelivery> Plan(CatalogPipelineContext context, IReadOnlyList<CatalogArtifact> files)
        {
            if (files.Any(file => file.IsArchive)) throw new InvalidDataException("The StreamingAssets provider has no ZIP reader. Use loose files or a compatible custom publisher.");
            return files.Select(file =>
            {
                string key = string.IsNullOrEmpty(prefix) ? file.Path : context.Resolve(prefix) + "/" + file.Path;
                return new CatalogDelivery(file, "streamingassets:/" + key, key, this);
            }).ToArray();
        }
        public override Task<string> PublishAsync(CatalogDelivery delivery, CancellationToken cancellationToken)
            => throw new InvalidOperationException("StreamingAssets publication is build-only.");
    }

    [Serializable]
    public sealed class LocalFolderCatalogPublisher : CatalogUploader
    {
        public string rootFolder = "../artifacts/puzzlelevels/published";
        public string folder = "CatalogReleases/{catalog}/{branch}/{release}";
        public override string DisplayName => "Local folder / Thư mục cục bộ";
        public override CatalogPublishTrigger Trigger => CatalogPublishTrigger.Manual;
        public override IReadOnlyList<CatalogDelivery> Plan(CatalogPipelineContext context, IReadOnlyList<CatalogArtifact> files)
        {
            if (files.Count == 0) return Array.Empty<CatalogDelivery>();
            string root = Path.GetFullPath(Path.Combine(context.ProjectRoot, rootFolder));
            CatalogPaths.RejectLinks(root);
            foreach (string protectedFolder in new[] { "Assets", "Packages", "ProjectSettings", ".git" })
            {
                string protectedRoot = Path.Combine(context.ProjectRoot, protectedFolder);
                if (root.Equals(protectedRoot, StringComparison.OrdinalIgnoreCase) || root.StartsWith(protectedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Manual publication cannot write into project assets, package/configuration files or Git metadata.");
            }
            string destination = context.Resolve(folder, release: CatalogPaths.Release(files));
            return files.Select(file => new CatalogDelivery(file,
                new Uri(CatalogPaths.UnderRoot(root, destination + "/" + file.Path)).AbsoluteUri, file.Path, this)).ToArray();
        }
        public override async Task<string> PublishAsync(CatalogDelivery delivery, CancellationToken cancellationToken)
        {
            string path = new Uri(delivery.Destination).LocalPath;
            CatalogPaths.RejectLinks(path);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            if (File.Exists(path))
            {
                if (FolderCatalogCollector.Read(path, delivery.Key).Hash != delivery.Artifact.Hash)
                    throw new IOException("Refusing to overwrite a different existing publication: " + path);
                return "Already present; SHA-256 verified / Đã có; xác minh SHA-256";
            }
            string temporary = Path.Combine(Path.GetDirectoryName(path), "." + Guid.NewGuid().ToString("N").Substring(0, 12) + ".pending");
            try
            {
                byte[] bytes = delivery.Artifact.ReadBytes();
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192, true))
                    await stream.WriteAsync(bytes, 0, bytes.Length, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(temporary, path);
                return "Local bytes written / Đã ghi cục bộ";
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }

    [Serializable]
    public abstract class RemoteCatalogPublisher : CatalogUploader
    {
        public string endpoint = "https://objects.example.invalid";
        public string prefix = "catalogs/{catalog}/{branch}/{release}";
        public string readBaseUrl = "";
        public int timeoutSeconds = 60;
        public override CatalogPublishTrigger Trigger => CatalogPublishTrigger.Manual;
        protected virtual string DestinationBase => endpoint;
        protected virtual void ValidateReferences() { }

        public override IReadOnlyList<CatalogDelivery> Plan(CatalogPipelineContext context, IReadOnlyList<CatalogArtifact> files)
        {
            if (timeoutSeconds < 1 || timeoutSeconds > 300) throw new InvalidDataException("Upload timeout must be between 1 and 300 seconds.");
            CatalogPaths.Https(DestinationBase);
            if (!string.IsNullOrWhiteSpace(readBaseUrl)) CatalogPaths.Https(readBaseUrl);
            ValidateReferences();
            if (files.Count == 0) return Array.Empty<CatalogDelivery>();
            // Immutable release paths are mandatory in built-in remote publishers. No mutable pointer promotion or deletion.
            if (prefix == null || !prefix.Split('/').Contains("{release}")) throw new InvalidDataException("Remote prefix must contain a separate {release} path segment.");
            string resolved = context.Resolve(prefix, release: CatalogPaths.Release(files));
            return files.OrderBy(file => file.IsCatalog).ThenBy(file => file.Path, StringComparer.Ordinal).Select(file =>
            {
                string key = resolved + "/" + file.Path;
                return new CatalogDelivery(file, CatalogPaths.Url(DestinationBase, key), key, this,
                    string.IsNullOrWhiteSpace(readBaseUrl) ? "" : CatalogPaths.Url(readBaseUrl, key));
            }).ToArray();
        }

        protected internal static void RequireEnvironmentReference(string value)
        {
            if (value == null || !value.StartsWith("env:", StringComparison.Ordinal) || value.Length > 128 || value.Length <= 4
                || value.Substring(4).Any(character => !(char.IsLetterOrDigit(character) || character == '_')))
                throw new InvalidDataException("Use an env:VARIABLE_NAME credential reference, never a secret value.");
        }

        protected static string ResolveCredential(string reference)
        {
            RequireEnvironmentReference(reference);
            string value = Environment.GetEnvironmentVariable(reference.Substring(4));
            if (string.IsNullOrWhiteSpace(value)) throw new InvalidOperationException("Credential environment variable is unavailable: " + reference);
            return value;
        }
    }

    [Serializable]
    public sealed class HttpPutCatalogPublisher : RemoteCatalogPublisher
    {
        public string bearerTokenReference = "env:CATALOG_UPLOAD_TOKEN";
        public override string DisplayName => "HTTPS PUT / Tải lên HTTPS PUT";
        protected override void ValidateReferences() => RequireEnvironmentReference(bearerTokenReference);
        public override async Task<string> PublishAsync(CatalogDelivery delivery, CancellationToken cancellationToken)
        {
            using var handler = new HttpClientHandler { AllowAutoRedirect = false };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(timeoutSeconds) };
            using var request = new HttpRequestMessage(HttpMethod.Put, CatalogPaths.Https(delivery.Destination));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ResolveCredential(bearerTokenReference));
            request.Content = new ByteArrayContent(delivery.Artifact.ReadBytes());
            request.Content.Headers.ContentType = new MediaTypeHeaderValue(delivery.Artifact.IsCatalog ? "application/json" : "application/octet-stream");
            using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw new IOException("PUT rejected, HTTP " + (int)response.StatusCode + "; remote state is unverified.");
            return "HTTP accepted; remote bytes unverified / HTTP chấp nhận; chưa xác minh dữ liệu từ xa";
        }
    }

    [Serializable]
    public sealed class S3CatalogPublisher : RemoteCatalogPublisher
    {
        public string bucket = "puzzle-levels";
        public string region = "us-east-1";
        public string accessKeyReference = "env:AWS_ACCESS_KEY_ID";
        public string secretKeyReference = "env:AWS_SECRET_ACCESS_KEY";
        public override string DisplayName => "S3-compatible / Tương thích S3";
        protected override string DestinationBase => CatalogPaths.Url(endpoint, bucket);
        protected override void ValidateReferences()
        {
            CatalogPaths.RequireSegment(bucket);
            CatalogPaths.RequireSegment(region);
            RequireEnvironmentReference(accessKeyReference);
            RequireEnvironmentReference(secretKeyReference);
        }
        public override async Task<string> PublishAsync(CatalogDelivery delivery, CancellationToken cancellationToken)
        {
            // Resolve only during explicit publication. Settings and receipts retain references, never keys.
            ResolveCredential(accessKeyReference);
            ResolveCredential(secretKeyReference);
            var settings = new S3UploadSettings
            {
                Enabled = true, Endpoint = endpoint, Region = region, Bucket = bucket,
                UseEnvironmentCredentials = true, AccessKeyEnvironmentVariable = accessKeyReference.Substring(4),
                SecretKeyEnvironmentVariable = secretKeyReference.Substring(4), BasePrefix = "", PublicRead = false
            };
            S3Result result = await S3Uploader.PutObjectCancellableAsync(settings, delivery.Key, delivery.Artifact.ReadBytes(),
                delivery.Artifact.IsCatalog ? "application/json" : "application/octet-stream", timeoutSeconds, cancellationToken).ConfigureAwait(false);
            if (!result.IsSuccess) throw new IOException("S3 PUT failed, HTTP " + result.HttpStatusCode + "; remote state is unverified.");
            return "S3 accepted; remote bytes unverified / S3 chấp nhận; chưa xác minh dữ liệu từ xa";
        }
    }
}
