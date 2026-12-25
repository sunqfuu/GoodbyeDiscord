using GoodbyeDiscord.Models;
using System.IO;
using System.Text.Json;
using System.Globalization;
using System.Linq;

namespace GoodbyeDiscord.Services
{
    public class SettingsService
    {
        private static string FilePath => AppPaths.SettingsFilePath;

        // Hard cap to defend against malicious/oversized JSON files.
        private const long MaxSettingsBytes = 1 * 1024 * 1024; // 1 MB
        private static readonly JsonSerializerOptions ReadOptions = new() { MaxDepth = 8 };
        private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

        public SettingsFile Data { get; private set; }

        public SettingsService()
        {
            Data = new SettingsFile();
        }

        public void Load()
        {
            if (!File.Exists(FilePath))
            {
                Data = new SettingsFile();
                ApplyDefaults();
                return;
            }

            try
            {
                var info = new FileInfo(FilePath);
                if (info.Length > MaxSettingsBytes)
                {
                    Logger.Error($"Settings file too large ({info.Length} bytes). Using defaults.");
                    Data = new SettingsFile();
                    ApplyDefaults();
                    return;
                }

                string content = File.ReadAllText(FilePath);
                Data = JsonSerializer.Deserialize<SettingsFile>(content, ReadOptions) ?? new SettingsFile();
                Sanitize(Data);
            }
            catch (Exception ex)
            {
                Logger.Error($"Error loading settings from '{FilePath}'. Using defaults.", ex);
                Data = new SettingsFile();
                ApplyDefaults();
            }
        }

        private static void Sanitize(SettingsFile data)
        {
            if (!InputValidator.IsValidLanguageCode(data.Language)) data.Language = "en-US";
            if (!string.IsNullOrEmpty(data.Modeset) && !InputValidator.IsModeset(data.Modeset)) data.Modeset = "";
            if (!string.IsNullOrEmpty(data.TTL) && !InputValidator.IsTtl(data.TTL)) data.TTL = "";
            if (!string.IsNullOrEmpty(data.V4Address) && !InputValidator.IsIp(data.V4Address)) data.V4Address = "";
            if (!string.IsNullOrEmpty(data.V6Address) && !InputValidator.IsIp(data.V6Address)) data.V6Address = "";
            if (!string.IsNullOrEmpty(data.V4Port) && !InputValidator.IsPort(data.V4Port)) data.V4Port = "";
            if (!string.IsNullOrEmpty(data.V6Port) && !InputValidator.IsPort(data.V6Port)) data.V6Port = "";
            data.ExtraArgs = InputValidator.TryNormalizeExtraArgs(data.ExtraArgs, out var extra) ? extra : "";
            data.TargetSites ??= "";
        }

        /// <summary>Returns to factory settings, keeping only the language.</summary>
        public void ResetToDefaults()
        {
            var language = Data.Language;
            Data = new SettingsFile();
            ApplyDefaults();
            Data.Language = InputValidator.IsValidLanguageCode(language) ? language : "en-US";
        }

        private void ApplyDefaults()
        {
            try
            {
                var culture = CultureInfo.CurrentUICulture;
                var available = LocalizationService.Instance.AvailableLanguages;

                var exact = available.FirstOrDefault(x => x.Code.Equals(culture.Name, StringComparison.OrdinalIgnoreCase));
                if (exact != null)
                {
                    Data.Language = exact.Code;
                }
                else
                {
                    var twoLetter = culture.TwoLetterISOLanguageName;
                    var match = available.FirstOrDefault(l => l.Code.StartsWith(twoLetter, StringComparison.OrdinalIgnoreCase));
                    if (match != null)
                    {
                        Data.Language = match.Code;
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Warn("Auto-detect language failed.", ex);
            }

            Data.UsePreset(PresetService.Recommended);
        }

        public void Save()
        {
            Data ??= new SettingsFile();
            Sanitize(Data);

            try
            {
                Directory.CreateDirectory(AppPaths.UserDataDirectory);
                string content = JsonSerializer.Serialize(Data, WriteOptions);

                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, content);
                if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null);
                else File.Move(tmp, FilePath);
            }
            catch (Exception ex)
            {
                Logger.Error($"Error saving settings to '{FilePath}'.", ex);
                throw;
            }
        }
    }
}
