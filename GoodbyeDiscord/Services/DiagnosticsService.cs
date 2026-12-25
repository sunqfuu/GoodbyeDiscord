using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GoodbyeDiscord.Models;

namespace GoodbyeDiscord.Services
{
    public static class DiagnosticsService
    {
        private static readonly Regex UserProfilePath = new(
            @"(?i)\b[A-Z]:\\Users\\[^\\/:*?""<>|\r\n]+",
            RegexOptions.CultureInvariant);
        private static readonly Regex SecurityIdentifier = new(
            @"(?i)\bS-1-\d+(?:-\d+)+\b",
            RegexOptions.CultureInvariant);

        public static void Export(string destination, SettingsFile settings)
        {
            if (string.IsNullOrWhiteSpace(destination)) throw new ArgumentException("Destination is required.", nameof(destination));

            var destinationFull = Path.GetFullPath(destination);
            var directory = Path.GetDirectoryName(destinationFull);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            if (File.Exists(destinationFull)) File.Delete(destinationFull);

            var report = new
            {
                GeneratedAtUtc = DateTime.UtcNow,
                App = new
                {
                    Name = "Goodbye Discord",
                    Version = UpdateService.CurrentVersion.ToString(),
                    Administrator = App.IsAdmin,
                    Architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                },
                Windows = new
                {
                    OSVersion = Environment.OSVersion.VersionString,
                    OSType = RuntimeInformation.OSDescription,
                    Culture = System.Globalization.CultureInfo.CurrentUICulture.Name,
                },
                Configuration = new
                {
                    settings.Language,
                    settings.TargetedMode,
                    settings.AdBlockEnabled,
                    settings.AutoRestartOnCrash,
                    settings.CheckForUpdates,
                    TargetProfile = SanitizeDiagnosticText(settings.TargetProfile),
                    TargetSiteCount = InputValidator.ParseHosts(settings.TargetSites).Count,
                },
                Logs = ReadRecentLogLines(),
            };

            using var archive = ZipFile.Open(destinationFull, ZipArchiveMode.Create);
            var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
            var reportEntry = archive.CreateEntry("diagnostics.json");
            using (var writer = new StreamWriter(reportEntry.Open(), new UTF8Encoding(false)))
                writer.Write(json);

            foreach (var file in Directory.Exists(Logger.LogDirectory)
                         ? new DirectoryInfo(Logger.LogDirectory).GetFiles("app-*.log").OrderByDescending(f => f.LastWriteTimeUtc).Take(3)
                         : [])
            {
                var entry = archive.CreateEntry("logs/" + file.Name);
                using var source = new StreamReader(file.OpenRead(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                using var target = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                string? line;
                while ((line = source.ReadLine()) != null)
                    target.WriteLine(SanitizeDiagnosticText(line));
            }
        }

        public static string SanitizeDiagnosticText(string? value)
        {
            var sanitized = InputValidator.SanitizeForLog(value, 4096);
            sanitized = ReplacePath(sanitized, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            sanitized = ReplacePath(sanitized, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            sanitized = ReplacePath(sanitized, Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
            sanitized = sanitized.Replace("%USERPROFILE%", "[REDACTED-USER-PATH]", StringComparison.OrdinalIgnoreCase)
                .Replace("%LOCALAPPDATA%", "[REDACTED-USER-PATH]", StringComparison.OrdinalIgnoreCase)
                .Replace("%APPDATA%", "[REDACTED-USER-PATH]", StringComparison.OrdinalIgnoreCase);
            sanitized = UserProfilePath.Replace(sanitized, "[REDACTED-USER-PATH]");

            var machineName = Environment.MachineName;
            if (!string.IsNullOrWhiteSpace(machineName))
                sanitized = sanitized.Replace(machineName, "[REDACTED-MACHINE]", StringComparison.OrdinalIgnoreCase);

            var userName = Environment.UserName;
            if (!string.IsNullOrWhiteSpace(userName))
                sanitized = Regex.Replace(sanitized,
                    $@"(?<![\p{{L}}\p{{N}}_.-]){Regex.Escape(userName)}(?![\p{{L}}\p{{N}}_.-])",
                    "[REDACTED-USER]",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

            return SecurityIdentifier.Replace(sanitized, "[REDACTED-SID]");
        }

        private static string ReplacePath(string value, string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return value;
            return value.Replace(Path.TrimEndingDirectorySeparator(path), "[REDACTED-USER-PATH]", StringComparison.OrdinalIgnoreCase);
        }

        private static string[] ReadRecentLogLines()
        {
            var file = Directory.Exists(Logger.LogDirectory)
                ? new DirectoryInfo(Logger.LogDirectory).GetFiles("app-*.log")
                    .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()
                : null;
            if (file == null) return [];
            return File.ReadLines(file.FullName).TakeLast(40).Select(SanitizeDiagnosticText).ToArray();
        }
    }
}
