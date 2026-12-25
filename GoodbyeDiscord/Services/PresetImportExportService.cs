using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using GoodbyeDiscord.Models;

namespace GoodbyeDiscord.Services
{
    /// <summary>
    /// Persists user-defined presets to disk and supports import/export
    /// to a user-chosen JSON file for sharing configurations.
    /// </summary>
    public static class PresetImportExportService
    {
        public const long MaxImportBytes = 256 * 1024; // 256 KB defensive cap
        public const int MaxPresetCount = 200;

        private static readonly JsonSerializerOptions ReadOptions = new() { MaxDepth = 4 };
        private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

        public static string CustomPresetsPath =>
            Path.Combine(AppPaths.UserDataDirectory, "presets.json");

        public static List<Preset> LoadCustom()
        {
            try
            {
                if (!File.Exists(CustomPresetsPath)) return new List<Preset>();
                var info = new FileInfo(CustomPresetsPath);
                if (info.Length > MaxImportBytes)
                {
                    Logger.Warn($"[Presets] Custom preset file too large ({info.Length} bytes); ignoring.");
                    return new List<Preset>();
                }
                var json = File.ReadAllText(CustomPresetsPath);
                var list = JsonSerializer.Deserialize<List<Preset>>(json, ReadOptions);
                return Sanitize(list ?? new List<Preset>());
            }
            catch (Exception ex)
            {
                Logger.Warn("[Presets] Failed to load custom presets.", ex);
                return new List<Preset>();
            }
        }

        public static void SaveCustom(IEnumerable<Preset> presets)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.UserDataDirectory);
                var json = JsonSerializer.Serialize(Sanitize(presets.ToList()), WriteOptions);
                var tmp = CustomPresetsPath + ".tmp";
                File.WriteAllText(tmp, json);
                if (File.Exists(CustomPresetsPath)) File.Replace(tmp, CustomPresetsPath, null);
                else File.Move(tmp, CustomPresetsPath);
            }
            catch (Exception ex)
            {
                Logger.Error("[Presets] Failed to save custom presets.", ex);
                throw;
            }
        }

        public static void ExportToFile(string filePath, IEnumerable<Preset> presets)
        {
            var json = JsonSerializer.Serialize(Sanitize(presets.ToList()), WriteOptions);
            File.WriteAllText(filePath, json);
        }

        public static List<Preset> ImportFromFile(string filePath)
        {
            if (!File.Exists(filePath))
                throw new FileNotFoundException("Preset file not found.", filePath);

            var info = new FileInfo(filePath);
            if (info.Length > MaxImportBytes)
                throw new InvalidOperationException($"Preset file is too large ({info.Length} bytes; limit {MaxImportBytes}).");

            var json = File.ReadAllText(filePath);
            var list = JsonSerializer.Deserialize<List<Preset>>(json, ReadOptions) ?? new List<Preset>();
            return Sanitize(list);
        }

        public static List<Preset> Sanitize(List<Preset> input)
        {
            var result = new List<Preset>(Math.Min(input.Count, MaxPresetCount));
            foreach (var p in input)
            {
                if (result.Count >= MaxPresetCount) break;
                if (p == null) continue;
                var name = InputValidator.SanitizeForLog(p.Name?.Trim(), 80);
                if (string.IsNullOrWhiteSpace(name)) continue;

                var clean = new Preset
                {
                    Name = name,
                    Modeset = InputValidator.IsModeset(p.Modeset) ? p.Modeset.Trim() : "",
                    TTL = InputValidator.IsTtl(p.TTL) ? p.TTL.Trim() : "",
                    DNSV4Address = InputValidator.IsIp(p.DNSV4Address) ? p.DNSV4Address.Trim() : "",
                    DNSV6Address = InputValidator.IsIp(p.DNSV6Address) ? p.DNSV6Address.Trim() : "",
                    DNSV4Port = InputValidator.IsPort(p.DNSV4Port) ? p.DNSV4Port.Trim() : "",
                    DNSV6Port = InputValidator.IsPort(p.DNSV6Port) ? p.DNSV6Port.Trim() : "",
                    ExtraArgs = InputValidator.TryNormalizeExtraArgs(p.ExtraArgs, out var extra) ? extra : "",
                };
                result.Add(clean);
            }
            return result;
        }
    }
}
