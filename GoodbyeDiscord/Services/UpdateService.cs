using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace GoodbyeDiscord.Services
{
    /// <summary>
    /// Hardened updater for GitHub Releases.
    ///
    /// Upstream GoodbyeAhmet releases are intentionally NOT polled by default so
    /// this renamed/hardened build cannot be silently overwritten by an upstream
    /// binary. Set <see cref="ReleasesUrl"/> when publishing your own repository.
    /// </summary>
    public static partial class UpdateService
    {
        // Leave empty until you publish your own GoodbyeDiscord GitHub Releases feed.
        // Example: "https://api.github.com/repos/<owner>/<repo>/releases?per_page=30"
        private const string ReleasesUrl = "";
        private const string ExeName = "GoodbyeDiscord.exe";
        private const string BackupSuffix = ".gdold";
        private const long MaxPackageBytes = 500L * 1024 * 1024;
        private const long MaxExtractedBytes = 750L * 1024 * 1024;
        private const int MaxZipEntries = 500;
        private const int MaxRedirects = 5;

        private static readonly HashSet<string> AllowedHosts = new(StringComparer.OrdinalIgnoreCase)
        {
            "api.github.com",
            "github.com",
            "objects.githubusercontent.com",
            "release-assets.githubusercontent.com",
        };

        public const string UpdatedArgument = "--updated";
        public const string ActivateArgument = "--activate";

        [GeneratedRegex(@"^GoodbyeDiscord-v(\d+\.\d+\.\d+)-win-x64\.zip$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex AssetName();

        public sealed record UpdateInfo(Version Version, string DownloadUrl, string Sha256);

        public static bool IsConfigured => !string.IsNullOrWhiteSpace(ReleasesUrl) && IsAllowedHttpsUrl(ReleasesUrl);

        public static Version CurrentVersion { get; } =
            ThreePart(Assembly.GetExecutingAssembly().GetName().Version ?? new Version(2, 0, 0));

        private static string StagingDirectory => Path.Combine(AppPaths.UserDataDirectory, "update");

        private static Version ThreePart(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));

        public static bool IsAllowedHttpsUrl(string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
            return uri.Scheme == Uri.UriSchemeHttps && AllowedHosts.Contains(uri.Host);
        }

        /// <summary>Returns the newest version above <paramref name="current"/>, or null.</summary>
        public static async Task<UpdateInfo?> CheckAsync(Version? current = null)
        {
            if (!IsConfigured)
            {
                Logger.Info("[Update] Update feed not configured; skipping check.");
                return null;
            }

            using var http = HttpClientFactory.Create(TimeSpan.FromSeconds(15), allowAutoRedirect: false);
            using var response = await GetWithValidatedRedirectsAsync(http, ReleasesUrl, HttpCompletionOption.ResponseContentRead).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            var best = SelectNewest(json, current ?? CurrentVersion);
            Logger.Info(best == null ? $"[Update] Up to date ({CurrentVersion})." : $"[Update] Found {best.Version}.");
            return best;
        }

        public static UpdateInfo? SelectNewest(string releasesJson, Version current)
        {
            var releases = JsonSerializer.Deserialize<List<GitHubRelease>>(
                releasesJson,
                new JsonSerializerOptions { MaxDepth = 8 }) ?? [];

            return releases
                .Where(r => !r.Draft && !r.Prerelease)
                .SelectMany(r => r.Assets ?? [])
                .Select(a => (Asset: a, Match: AssetName().Match(a.Name ?? "")))
                .Where(x => x.Match.Success
                    && IsAllowedHttpsUrl(x.Asset.Url)
                    && x.Asset.Digest?.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) == true
                    && x.Asset.Digest.Length == 7 + 64)
                .Select(x => new UpdateInfo(Version.Parse(x.Match.Groups[1].Value), x.Asset.Url!, x.Asset.Digest![7..]))
                .Where(u => u.Version > current)
                .MaxBy(u => u.Version);
        }

        private static async Task<HttpResponseMessage> GetWithValidatedRedirectsAsync(
            HttpClient http, string initialUrl, HttpCompletionOption completionOption)
        {
            var currentUrl = initialUrl;
            for (int i = 0; i <= MaxRedirects; i++)
            {
                if (!IsAllowedHttpsUrl(currentUrl))
                    throw new InvalidOperationException($"Blocked non-allowlisted update URL: {currentUrl}");

                var response = await http.GetAsync(currentUrl, completionOption).ConfigureAwait(false);
                if (IsRedirect(response.StatusCode) && response.Headers.Location != null)
                {
                    var next = response.Headers.Location.IsAbsoluteUri
                        ? response.Headers.Location
                        : new Uri(new Uri(currentUrl), response.Headers.Location);
                    response.Dispose();
                    currentUrl = next.ToString();
                    continue;
                }
                return response;
            }
            throw new InvalidOperationException("Too many redirects while contacting update server.");
        }

        private static bool IsRedirect(HttpStatusCode status) =>
            status is HttpStatusCode.MovedPermanently
                or HttpStatusCode.Found
                or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect
                or HttpStatusCode.PermanentRedirect;

        /// <summary>
        /// Downloads, verifies SHA-256, and safely unpacks the update archive
        /// with Zip Slip and decompression-bomb checks.
        /// </summary>
        public static async Task<string> DownloadAsync(UpdateInfo update, IProgress<double>? progress = null)
        {
            if (!IsAllowedHttpsUrl(update.DownloadUrl))
                throw new InvalidDataException("Update download URL is not allowed.");

            if (Directory.Exists(StagingDirectory)) Directory.Delete(StagingDirectory, true);
            Directory.CreateDirectory(StagingDirectory);
            var zipPath = Path.Combine(StagingDirectory, "package.zip");

            using (var http = HttpClientFactory.Create(TimeSpan.FromMinutes(20), allowAutoRedirect: false))
            using (var response = await GetWithValidatedRedirectsAsync(http, update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var total = response.Content.Headers.ContentLength ?? 0;
                if (total > MaxPackageBytes) throw new InvalidDataException("Update package is too large.");

                await using var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                await using var target = File.Create(zipPath);
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[128 * 1024];
                long done = 0;
                int read, lastPercent = -1;
                while ((read = await source.ReadAsync(buffer).ConfigureAwait(false)) > 0)
                {
                    done += read;
                    if (done > MaxPackageBytes) throw new InvalidDataException("Update package is too large.");
                    sha.AppendData(buffer, 0, read);
                    await target.WriteAsync(buffer.AsMemory(0, read)).ConfigureAwait(false);
                    var percent = total > 0 ? (int)(done * 100 / total) : 0;
                    if (percent != lastPercent) progress?.Report((lastPercent = percent) / 100.0);
                }

                var actual = sha.GetHashAndReset();
                var expected = Convert.FromHexString(update.Sha256);
                if (!CryptographicOperations.FixedTimeEquals(actual, expected))
                    throw new InvalidDataException("Update package failed its SHA-256 check.");
            }

            var unpacked = Path.Combine(StagingDirectory, "files");
            await Task.Run(() => SafeExtractZip(zipPath, unpacked)).ConfigureAwait(false);
            File.Delete(zipPath);

            var exe = Directory.GetFiles(unpacked, ExeName, SearchOption.AllDirectories).FirstOrDefault()
                ?? throw new InvalidDataException($"Update package does not contain {ExeName}.");

            var info = FileVersionInfo.GetVersionInfo(exe);
            var packaged = new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
            if (packaged != update.Version)
                throw new InvalidDataException($"Release says {update.Version} but contains {packaged}.");

            Logger.Info($"[Update] {update.Version} downloaded and verified.");
            return Path.GetDirectoryName(exe)!;
        }

        /// <summary>
        /// Safely extracts a zip archive while blocking Zip Slip path traversal,
        /// excessive entry counts, and decompression bombs.
        /// </summary>
        public static void SafeExtractZip(string zipPath, string destinationDir)
        {
            Directory.CreateDirectory(destinationDir);
            var destRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destinationDir)) + Path.DirectorySeparatorChar;

            using var archive = ZipFile.OpenRead(zipPath);
            if (archive.Entries.Count > MaxZipEntries)
                throw new InvalidDataException($"Update archive has too many entries ({archive.Entries.Count}).");

            long totalExtracted = 0;
            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name) && entry.FullName.EndsWith('/')) continue;

                // Block symlinks encoded in Unix external attributes (S_IFLNK = 0xA000).
                var unixMode = (entry.ExternalAttributes >> 16) & 0xF000;
                if (unixMode == 0xA000)
                    throw new InvalidDataException($"Refusing symlink entry in archive: {entry.FullName}");

                var destPath = Path.GetFullPath(Path.Combine(destRoot, entry.FullName));
                if (!destPath.StartsWith(destRoot, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Zip Slip blocked: {entry.FullName}");

                if (entry.Length < 0 || totalExtracted + entry.Length > MaxExtractedBytes)
                    throw new InvalidDataException("Update archive exceeds uncompressed size limit.");

                Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                using var input = entry.Open();
                using var output = File.Create(destPath);
                var buffer = new byte[81920];
                int n;
                while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    totalExtracted += n;
                    if (totalExtracted > MaxExtractedBytes)
                        throw new InvalidDataException("Update archive exceeds uncompressed size limit.");
                    output.Write(buffer, 0, n);
                }
            }
        }

        public static bool CanInstall =>
            string.Equals(Path.GetFileName(Environment.ProcessPath), ExeName, StringComparison.OrdinalIgnoreCase);

        public static void ReplaceFiles(string sourceDir, string targetDir)
        {
            var targetRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetDir)) + Path.DirectorySeparatorChar;
            var replaced = new List<(string Target, string? Backup)>();
            try
            {
                foreach (var source in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
                {
                    var rel = Path.GetRelativePath(sourceDir, source);
                    var target = Path.GetFullPath(Path.Combine(targetRoot, rel));
                    if (!target.StartsWith(targetRoot, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"Target path escapes install folder: {rel}");

                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);

                    string? backup = null;
                    if (File.Exists(target))
                    {
                        if (SameContent(source, target)) continue;
                        backup = target + BackupSuffix;
                        File.Delete(backup);
                        File.Move(target, backup);
                    }
                    replaced.Add((target, backup));
                    File.Copy(source, target);
                }
                Logger.Info($"[Update] Replaced {replaced.Count} file(s).");
            }
            catch
            {
                for (var i = replaced.Count - 1; i >= 0; i--)
                {
                    var (target, backup) = replaced[i];
                    try
                    {
                        File.Delete(target);
                        if (backup != null) File.Move(backup, target);
                    }
                    catch (Exception ex) { Logger.Error($"[Update] Could not restore '{target}'.", ex); }
                }
                throw;
            }
        }

        private static bool SameContent(string a, string b)
        {
            if (new FileInfo(a).Length != new FileInfo(b).Length) return false;
            using var fa = File.OpenRead(a);
            using var fb = File.OpenRead(b);
            return CryptographicOperations.FixedTimeEquals(SHA256.HashData(fa), SHA256.HashData(fb));
        }

        public static void Relaunch(bool hidden, bool activate)
        {
            var exePath = Path.Combine(AppPaths.AppBaseDirectory, ExeName);
            if (!File.Exists(exePath)) throw new FileNotFoundException("Updated executable missing.", exePath);
            var psi = new ProcessStartInfo(exePath) { UseShellExecute = false };
            psi.ArgumentList.Add(UpdatedArgument);
            if (hidden) psi.ArgumentList.Add(AutostartService.Argument);
            if (activate) psi.ArgumentList.Add(ActivateArgument);
            using var _ = Process.Start(psi);
        }

        public static void CleanUp()
        {
            try
            {
                if (Directory.Exists(StagingDirectory)) Directory.Delete(StagingDirectory, true);
                foreach (var folder in new[] { "", "essentials", "local" })
                {
                    var dir = Path.Combine(AppPaths.AppBaseDirectory, folder);
                    if (!Directory.Exists(dir)) continue;
                    var depth = folder == "" ? SearchOption.TopDirectoryOnly : SearchOption.AllDirectories;
                    foreach (var file in Directory.GetFiles(dir, "*" + BackupSuffix, depth))
                    {
                        try { File.Delete(file); } catch (Exception ex) { Logger.Debug("[Update] " + ex.Message); }
                    }
                }
            }
            catch (Exception ex) { Logger.Warn("[Update] Clean-up failed.", ex); }
        }

        private sealed class GitHubRelease
        {
            [JsonPropertyName("draft")] public bool Draft { get; set; }
            [JsonPropertyName("prerelease")] public bool Prerelease { get; set; }
            [JsonPropertyName("assets")] public List<GitHubAsset>? Assets { get; set; }
        }

        private sealed class GitHubAsset
        {
            [JsonPropertyName("name")] public string? Name { get; set; }
            [JsonPropertyName("browser_download_url")] public string? Url { get; set; }
            [JsonPropertyName("digest")] public string? Digest { get; set; }
        }
    }
}
