using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using GoodbyeDiscord.Models;

namespace GoodbyeDiscord.Services
{
    public static class DiagnosticsService
    {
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
                    BaseDirectory = AppPaths.AppBaseDirectory,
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
                    TargetProfile = settings.TargetProfile,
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
                try
                {
                    var entry = archive.CreateEntry("logs/" + file.Name);
                    using var source = file.OpenRead();
                    using var target = entry.Open();
                    source.CopyTo(target);
                }
                catch (Exception ex)
                {
                    Logger.Warn("[Diagnostics] Could not include a log file.", ex);
                }
            }
        }

        private static string[] ReadRecentLogLines()
        {
            try
            {
                var file = Directory.Exists(Logger.LogDirectory)
                    ? new DirectoryInfo(Logger.LogDirectory).GetFiles("app-*.log")
                        .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()
                    : null;
                if (file == null) return [];
                return File.ReadLines(file.FullName).TakeLast(40).Select(line => InputValidator.SanitizeForLog(line, 4096)).ToArray();
            }
            catch
            {
                return [];
            }
        }
    }
}
