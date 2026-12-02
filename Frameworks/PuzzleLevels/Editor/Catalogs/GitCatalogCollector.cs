using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Com.Scheherazade.Common.Frameworks.PuzzleLevels.Editor.Catalogs
{
    [Serializable]
    public sealed class GitCatalogCollector : CatalogCollector
    {
        public string repository = "https://example.invalid/studio/levels.git";
        public string revision = "";
        public string subdirectory = "Levels";
        public override string DisplayName => "Pinned Git revision / Phiên bản Git cố định";

        private string CacheDirectory(CatalogPipelineContext context)
        {
            CatalogPaths.Https(repository);
            if (revision == null || revision.Length != 40 || revision.Any(character => !Uri.IsHexDigit(character)))
                throw new InvalidDataException("Git collection requires a full 40-character commit SHA. Refresh sources explicitly before Preview/build.");
            CatalogPaths.RequireRelative(subdirectory);
            return CatalogPaths.UnderRoot(context.StagingRoot, "git/" + CatalogPaths.Hash(Encoding.UTF8.GetBytes(repository + "\n" + revision.ToLowerInvariant())));
        }

        public override Task<IReadOnlyList<CatalogArtifact>> CollectAsync(CatalogPipelineContext context)
        {
            string archivePath = Path.Combine(CacheDirectory(context), "source.zip");
            if (!File.Exists(archivePath)) throw new FileNotFoundException("Pinned Git source is not cached. Use Refresh Git Sources explicitly.");
            CatalogPaths.RejectLinks(archivePath);
            if (new FileInfo(archivePath).Length > CatalogPipeline.MaximumTotalBytes) throw new InvalidDataException("Git archive exceeds budget.");
            using var zip = ZipFile.OpenRead(archivePath);
            if (zip.Entries.Count > 32768) throw new InvalidDataException("Git archive entry budget exceeded.");
            var result = new List<CatalogArtifact>();
            long total = 0;
            foreach (ZipArchiveEntry entry in zip.Entries.OrderBy(entry => entry.FullName, StringComparer.Ordinal))
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                if (entry.FullName.EndsWith("/", StringComparison.Ordinal)) continue;
                CatalogPaths.RequireRelative(entry.FullName);
                if (!entry.FullName.StartsWith(subdirectory + "/", StringComparison.Ordinal)) continue;
                string path = entry.FullName.Substring(subdirectory.Length + 1);
                if (path.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) continue;
                if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".bytes", StringComparison.OrdinalIgnoreCase)) continue;
                if (entry.Length > CatalogPipeline.MaximumFileBytes || (total += entry.Length) > CatalogPipeline.MaximumTotalBytes || result.Count >= CatalogPipeline.MaximumFiles)
                    throw new InvalidDataException("Git source exceeds extraction budget.");
                using Stream source = entry.Open();
                using var bytes = new MemoryStream();
                byte[] buffer = new byte[8192];
                int read;
                while ((read = source.Read(buffer, 0, buffer.Length)) != 0)
                {
                    context.CancellationToken.ThrowIfCancellationRequested();
                    if (bytes.Length + read > entry.Length) throw new InvalidDataException("Invalid Git archive entry length.");
                    bytes.Write(buffer, 0, read);
                }
                result.Add(new CatalogArtifact(Path.GetFileNameWithoutExtension(path), path, bytes.ToArray(),
                    path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? AsyncResourceLoader.DataType.Text : AsyncResourceLoader.DataType.Binary));
            }
            return Task.FromResult<IReadOnlyList<CatalogArtifact>>(result.AsReadOnly());
        }

        public async Task RefreshAsync(CatalogPipelineContext context)
        {
            string cache = CacheDirectory(context);
            if (File.Exists(Path.Combine(cache, "source.zip"))) return;
            Directory.CreateDirectory(cache);
            string workspace = CatalogPaths.UnderRoot(cache, "fetch-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workspace);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
            deadline.CancelAfter(TimeSpan.FromMinutes(2));
            try
            {
                await RunAsync(workspace, deadline.Token, "init", "--bare").ConfigureAwait(false);
                await RunAsync(workspace, deadline.Token, "fetch", "--depth=1", "--no-tags", "--no-recurse-submodules", repository, revision).ConfigureAwait(false);
                string archive = Path.Combine(workspace, "source.zip");
                await RunAsync(workspace, deadline.Token, "archive", "--format=zip", "--output=" + archive, revision, "--", subdirectory).ConfigureAwait(false);
                if (new FileInfo(archive).Length > CatalogPipeline.MaximumTotalBytes) throw new InvalidDataException("Git archive exceeds budget.");
                context.CancellationToken.ThrowIfCancellationRequested();
                string destination = Path.Combine(cache, "source.zip");
                if (!File.Exists(destination)) File.Move(archive, destination);
            }
            finally
            {
                // Only this invocation's isolated, agent-owned Git workspace is removed; no user checkout is touched.
                if (Directory.Exists(workspace))
                {
                    foreach (string file in Directory.EnumerateFiles(workspace, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
                    Directory.Delete(workspace, true);
                }
            }
        }

        private static async Task RunAsync(string directory, CancellationToken token, params string[] arguments)
        {
            string Quote(string value)
            {
                if (value.IndexOfAny(new[] { '"', '\r', '\n', '\0' }) >= 0) throw new InvalidDataException("Unsupported Git argument.");
                return "\"" + value.Replace('\\', '/') + "\"";
            }
            var start = new ProcessStartInfo("git", "-c core.hooksPath=NUL -c protocol.file.allow=never -c credential.interactive=false " + string.Join(" ", arguments.Select(Quote)))
            {
                WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            start.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0";
            using var process = Process.Start(start) ?? throw new IOException("Could not start Git.");
            // Drain without retaining untrusted remote output or credential-helper diagnostics in logs.
            process.OutputDataReceived += (_, __) => { };
            process.ErrorDataReceived += (_, __) => { };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            try
            {
                DateTime nextBudgetCheck = DateTime.MinValue;
                while (!process.HasExited)
                {
                    token.ThrowIfCancellationRequested();
                    if (DateTime.UtcNow >= nextBudgetCheck)
                    {
                        long bytes = 0;
                        int count = 0;
                        foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
                        {
                            token.ThrowIfCancellationRequested();
                            if (++count > 32768 || (bytes += new FileInfo(file).Length) > CatalogPipeline.MaximumTotalBytes * 2)
                                throw new InvalidDataException("Git working-cache budget exceeded.");
                        }
                        nextBudgetCheck = DateTime.UtcNow.AddMilliseconds(250);
                    }
                    await Task.Delay(50, token).ConfigureAwait(false);
                }
                if (process.ExitCode != 0) throw new IOException("Git command failed. Check repository access, pinned revision and installed Git; no credentials were logged.");
            }
            finally
            {
                if (!process.HasExited)
                {
                    // Unity's legacy .NET profile lacks Kill(entireProcessTree); terminate only our own Git tree on Windows.
                    if (Environment.OSVersion.Platform == PlatformID.Win32NT)
                    {
                        using var stop = Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "taskkill.exe"),
                            "/PID " + process.Id + " /T /F") { UseShellExecute = false, CreateNoWindow = true });
                        stop?.WaitForExit(5000);
                    }
                    if (!process.HasExited) process.Kill();
                    process.WaitForExit(5000);
                }
            }
        }
    }
}
