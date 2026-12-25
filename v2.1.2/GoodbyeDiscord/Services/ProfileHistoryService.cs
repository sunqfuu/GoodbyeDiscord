using System.Text.Json;
using System.IO;

namespace GoodbyeDiscord.Services
{
    public sealed record ProfileHistoryEntry(string Name, int Score, int MaxScore, DateTime TestedAtUtc);

    public static class ProfileHistoryService
    {
        private static readonly JsonSerializerOptions ReadOptions = new() { MaxDepth = 4 };
        private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };
        private static readonly object Gate = new();
        private static string FilePath => Path.Combine(AppPaths.UserDataDirectory, "profile-history.json");

        public static IReadOnlyList<ProfileHistoryEntry> Load()
        {
            lock (Gate)
            {
                try
                {
                    if (!File.Exists(FilePath)) return [];
                    var info = new FileInfo(FilePath);
                    if (info.Length > 256 * 1024) return [];
                    return JsonSerializer.Deserialize<List<ProfileHistoryEntry>>(File.ReadAllText(FilePath), ReadOptions)?.Take(20).ToList() ?? [];
                }
                catch (Exception ex)
                {
                    Logger.Warn("[ProfileHistory] Could not read history.", ex);
                    return [];
                }
            }
        }

        public static void Record(string name, int score, int maxScore)
        {
            lock (Gate)
            {
                try
                {
                    var entries = Load().ToList();
                    entries.Insert(0, new ProfileHistoryEntry(name, score, maxScore, DateTime.UtcNow));
                    entries = entries.Take(20).ToList();
                    var tmp = FilePath + ".tmp";
                    File.WriteAllText(tmp, JsonSerializer.Serialize(entries, WriteOptions));
                    if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null);
                    else File.Move(tmp, FilePath);
                }
                catch (Exception ex)
                {
                    Logger.Warn("[ProfileHistory] Could not save history.", ex);
                }
            }
        }
    }
}
