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
    /// Official GoodbyeDiscord releases are polled only from an allowlisted
    /// GitHub repository and every package is verified before installation.
    /// </summary>
    public static partial class UpdateService
    {
        private const string ReleasesUrl = "https://api.github.com/repos/sunqfuu/GoodbyeDiscord/releases?per_page=30";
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

        [GeneratedRegex(@"^GoodbyeDiscord-v(\d+\.\d+\.\d+)-(Portable-win-x64\.zip|Setup-win-x64\.exe)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex AssetName();

        public enum UpdatePackageKind
        {
            Portable,
            Setup,
        }

        public sealed record UpdateInfo(Version Version, string DownloadUrl, string Sha256, UpdatePackageKind PackageKind);

        public static bool IsConfigured => !string.IsNullOrWhiteSpace(ReleasesUrl) && IsAllowedHttpsUrl(ReleasesUrl);

        public static UpdatePackageKind PreferredPackageKind
        {
            get
            {
                var baseDir = Path.GetFullPath(AppPaths.AppBaseDirectory);
                var setupMarker = Path.Combine(baseDir, "setup.install");
                if (File.Exists(setupMarker))
                    return UpdatePackageKind.Setup;
                try
                {
                    using var registry = Microsoft.Win32.RegistryKey.OpenBaseKey(
                        Microsoft.Win32.RegistryHive.LocalMachine,
                        Microsoft.Win32.RegistryView.Registry64);
                    using var uninstall = registry.OpenSubKey(
                        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{B6AF09A5-45E9-4F3A-9E74-7EB8C7D4E9B1}_is1");
                    var installLocation = uninstall?.GetValue("InstallLocation") as string;
                    if (!string.IsNullOrWhiteSpace(installLocation)
                        && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(installLocation)),
                            Path.TrimEndingDirectorySeparator(baseDir), StringComparison.OrdinalIgnoreCase))
                        return UpdatePackageKind.Setup;
                }
                catch (Exception ex)
                {
                    Logger.Debug($"[Update] Could not inspect installer registration: {ex.Message}");
                }
                var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
                if ((!string.IsNullOrEmpty(programFiles) && baseDir.StartsWith(Path.GetFullPath(programFiles), StringComparison.OrdinalIgnoreCase))
                    || (!string.IsNullOrEmpty(programFilesX86) && baseDir.StartsWith(Path.GetFullPath(programFilesX86), StringComparison.OrdinalIgnoreCase)))
                    return UpdatePackageKind.Setup;
                return UpdatePackageKind.Portable;
            }
        }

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
                .Select(x => new UpdateInfo(
                    Version.Parse(x.Match.Groups[1].Value),
                    x.Asset.Url!,
                    x.Asset.Digest![7..],
                    x.Match.Groups[2].Value.StartsWith("Portable", StringComparison.OrdinalIgnoreCase)
                        ? UpdatePackageKind.Portable
                        : UpdatePackageKind.Setup))
                .Where(u => u.Version > current)
                .OrderByDescending(u => u.Version)
                .ThenBy(u => u.PackageKind == PreferredPackageKind ? 0 : 1)
                .FirstOrDefault();
        }

        private static async Task<HttpResponseMessage> GetWithValidatedRedirectsAsync(
            HttpClient http, string initialUrl, HttpCompletionOption completionOption, long rangeStart = 0)
        {
            var currentUrl = initialUrl;
            for (int i = 0; i <= MaxRedirects; i++)
            {
                if (!IsAllowedHttpsUrl(currentUrl))
                    throw new InvalidOperationException($"Blocked non-allowlisted update URL: {currentUrl}");

                using var request = new HttpRequestMessage(HttpMethod.Get, currentUrl);
                if (rangeStart > 0) request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(rangeStart, null);
                var response = await http.SendAsync(request, completionOption).ConfigureAwait(false);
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

            Directory.CreateDirectory(StagingDirectory);
            var packagePath = Path.Combine(StagingDirectory,
                update.PackageKind == UpdatePackageKind.Setup ? "GoodbyeDiscord-Setup.exe" : "package.zip");
            var partialPath = packagePath + ".part";
            var metadataPath = partialPath + ".meta";
            var metadata = update.DownloadUrl + "\n" + update.Sha256;
            if (File.Exists(partialPath)
                && (!File.Exists(metadataPath)
                    || !string.Equals(File.ReadAllText(metadataPath), metadata, StringComparison.Ordinal)))
                File.Delete(partialPath);
            File.WriteAllText(metadataPath, metadata);

            using (var http = HttpClientFactory.Create(TimeSpan.FromMinutes(20), allowAutoRedirect: false))
            using (var response = await GetWithValidatedRedirectsAsync(http, update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead,
                       File.Exists(partialPath) ? new FileInfo(partialPath).Length : 0).ConfigureAwait(false))
            {
                if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && File.Exists(partialPath))
                {
                    File.Delete(partialPath);
                    File.Delete(metadataPath);
                    throw new InvalidDataException("The saved partial update is no longer valid. Retry the download.");
                }
                response.EnsureSuccessStatusCode();
                var existingLength = File.Exists(partialPath) ? new FileInfo(partialPath).Length : 0;
                var resumed = existingLength > 0 && response.StatusCode == HttpStatusCode.PartialContent;
                if (resumed && response.Content.Headers.ContentRange?.From != existingLength)
                {
                    File.Delete(partialPath);
                    File.Delete(metadataPath);
                    throw new InvalidDataException("Update server returned an invalid partial content range.");
                }
                if (!resumed) existingLength = 0;

                var contentLength = response.Content.Headers.ContentLength ?? 0;
                var total = response.Content.Headers.ContentRange?.Length ?? (contentLength + existingLength);
                if (total > MaxPackageBytes) throw new InvalidDataException("Update package is too large.");

                await using var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[128 * 1024];
                long done = existingLength;
                int read, lastPercent = -1;
                if (resumed)
                {
                    await using var existing = File.OpenRead(partialPath);
                    while ((read = await existing.ReadAsync(buffer).ConfigureAwait(false)) > 0)
                        sha.AppendData(buffer, 0, read);
                }
                await using var target = new FileStream(partialPath, resumed ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None);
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
                {
                    await target.DisposeAsync().ConfigureAwait(false);
                    File.Delete(partialPath);
                    File.Delete(metadataPath);
                    throw new InvalidDataException("Update package failed its SHA-256 check.");
                }
            }
            File.Move(partialPath, packagePath, overwrite: true);
            File.Delete(metadataPath);

            if (update.PackageKind == UpdatePackageKind.Setup)
            {
                var setupInfo = FileVersionInfo.GetVersionInfo(packagePath);
                var setupVersion = new Version(setupInfo.FileMajorPart, setupInfo.FileMinorPart, setupInfo.FileBuildPart);
                if (setupVersion != update.Version)
                    throw new InvalidDataException($"Release says {update.Version} but setup contains {setupVersion}.");

                Logger.Info($"[Update] Setup package {update.Version} downloaded and verified.");
                return packagePath;
            }

            var unpacked = Path.Combine(StagingDirectory, "files");
            await Task.Run(() => SafeExtractZip(packagePath, unpacked)).ConfigureAwait(false);
            File.Delete(packagePath);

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
                if (string.IsNullOrEmpty(entry.Name) && (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))) continue;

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

        public static bool HasPreviousFiles(string targetDir)
        {
            if (!Directory.Exists(targetDir)) return false;
            return Directory.EnumerateFiles(targetDir, "*" + BackupSuffix, SearchOption.AllDirectories).Any();
        }

        public static bool RestorePreviousFiles(string targetDir)
        {
            var targetRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetDir)) + Path.DirectorySeparatorChar;
            var backups = Directory.GetFiles(targetRoot, "*" + BackupSuffix, SearchOption.AllDirectories)
                .Select(backup =>
                {
                    var target = Path.GetFullPath(backup[..^BackupSuffix.Length]);
                    if (!target.StartsWith(targetRoot, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"Rollback path escapes install folder: {backup}");
                    return (Backup: backup, Target: target, StagedCurrent: target + ".gdrollback-" + Guid.NewGuid().ToString("N"));
                })
                .ToArray();
            if (backups.Length == 0) return false;

            var staged = new List<(string Target, string StagedCurrent)>();
            var restored = new List<(string Backup, string Target)>();
            try
            {
                foreach (var item in backups)
                {
                    if (!File.Exists(item.Target)) continue;
                    File.Move(item.Target, item.StagedCurrent);
                    staged.Add((item.Target, item.StagedCurrent));
                }

                foreach (var item in backups)
                {
                    File.Move(item.Backup, item.Target);
                    restored.Add((item.Backup, item.Target));
                }
            }
            catch (Exception ex)
            {
                Logger.Error("[Update] Rollback failed; restoring files to their pre-rollback state.", ex);
                var recoveryFailed = false;
                foreach (var item in restored.AsEnumerable().Reverse())
                {
                    try { File.Move(item.Target, item.Backup); }
                    catch (Exception recoveryError)
                    {
                        recoveryFailed = true;
                        Logger.Error($"[Update] Could not return '{item.Target}' to its rollback backup.", recoveryError);
                    }
                }
                foreach (var item in staged.AsEnumerable().Reverse())
                {
                    try
                    {
                        if (File.Exists(item.Target)) File.Delete(item.Target);
                        File.Move(item.StagedCurrent, item.Target);
                    }
                    catch (Exception recoveryError)
                    {
                        recoveryFailed = true;
                        Logger.Error($"[Update] Could not restore current file '{item.Target}'.", recoveryError);
                    }
                }
                if (recoveryFailed)
                    Logger.Error("[Update] Rollback recovery was incomplete; staged files were retained where possible.");
                return false;
            }

            foreach (var item in staged)
            {
                try { File.Delete(item.StagedCurrent); }
                catch (Exception ex) { Logger.Warn($"[Update] Could not remove staged file '{item.StagedCurrent}'.", ex); }
            }

            Logger.Info("[Update] Previous portable files restored.");
            return true;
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
                if (Directory.Exists(StagingDirectory))
                {
                    foreach (var file in Directory.GetFiles(StagingDirectory, "*", SearchOption.AllDirectories))
                    {
                        if (file.EndsWith(".part", StringComparison.OrdinalIgnoreCase)
                            || file.EndsWith(".part.meta", StringComparison.OrdinalIgnoreCase))
                            continue;
                        try { File.Delete(file); }
                        catch (Exception ex) { Logger.Debug("[Update] " + ex.Message); }
                    }

                    foreach (var dir in Directory.GetDirectories(StagingDirectory, "*", SearchOption.AllDirectories)
                                 .OrderByDescending(path => path.Length))
                    {
                        try
                        {
                            if (!Directory.EnumerateFileSystemEntries(dir).Any())
                                Directory.Delete(dir);
                        }
                        catch (Exception ex) { Logger.Debug("[Update] " + ex.Message); }
                    }
                }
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
