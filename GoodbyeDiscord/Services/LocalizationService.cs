using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Globalization;
using GoodbyeDiscord.Models;

namespace GoodbyeDiscord.Services
{
    public class LocalizationService : INotifyPropertyChanged
    {
        private static LocalizationService? _instance;
        public static LocalizationService Instance => _instance ??= new LocalizationService();

        private Dictionary<string, string> _strings = new Dictionary<string, string>();
        private Dictionary<string, string> _fallback = new Dictionary<string, string>();
        private const string FallbackLanguage = "en-US";
        private readonly HashSet<string> _missingKeysReported = new();

        private string LocalFolder => Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "local"));

        public string this[string key]
        {
            get
            {
                if (_strings.TryGetValue(key, out var value)) return value;
                if (_fallback.TryGetValue(key, out var fallback))
                {
                    ReportMissing(key);
                    return fallback;
                }
                ReportMissing(key);
                return key;
            }
        }

        private void ReportMissing(string key)
        {
            if (_missingKeysReported.Add(key))
            {
                Logger.Warn($"Localization key missing in '{_currentLanguage}': {key}");
            }
        }

        private string _currentLanguage = FallbackLanguage;
        public string CurrentLanguage
        {
            get => _currentLanguage;
            set
            {
                var next = InputValidator.IsValidLanguageCode(value) ? value : FallbackLanguage;
                if (_currentLanguage != next)
                {
                    _currentLanguage = next;
                    LoadLanguage(_currentLanguage);
                    OnPropertyChanged();
                    OnPropertyChanged(string.Empty);
                }
            }
        }

        public List<LanguageInfo> AvailableLanguages
        {
            get
            {
                if (Directory.Exists(LocalFolder))
                {
                    return Directory.GetFiles(LocalFolder, "*.json")
                        .Select(path =>
                        {
                            var code = Path.GetFileNameWithoutExtension(path);
                            if (!InputValidator.IsValidLanguageCode(code)) return null;
                            string name = code;
                            try
                            {
                                var culture = CultureInfo.GetCultureInfo(code);
                                name = culture.NativeName;
                                if (name.Length > 0)
                                    name = char.ToUpper(name[0], culture) + name[1..];
                            }
                            catch { }

                            return new LanguageInfo { Code = code, Name = name };
                        })
                        .Where(x => x != null)
                        .Select(x => x!)
                        .OrderBy(x => x.Name)
                        .ToList();
                }
                return new List<LanguageInfo> { new LanguageInfo { Code = FallbackLanguage, Name = "English (United States)" } };
            }
        }

        private LocalizationService()
        {
            _fallback = LoadDictionary(FallbackLanguage) ?? new Dictionary<string, string>();
            LoadLanguage(_currentLanguage);
        }

        private Dictionary<string, string>? LoadDictionary(string languageCode)
        {
            if (!InputValidator.IsValidLanguageCode(languageCode))
            {
                Logger.Warn($"Rejected invalid language code: '{languageCode}'.");
                return null;
            }

            try
            {
                var root = Path.TrimEndingDirectorySeparator(LocalFolder) + Path.DirectorySeparatorChar;
                var path = Path.GetFullPath(Path.Combine(root, $"{languageCode}.json"));
                if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                {
                    Logger.Warn($"Blocked localization path traversal attempt: '{languageCode}'.");
                    return null;
                }

                if (!File.Exists(path)) return null;
                var json = File.ReadAllText(path);
                return JsonSerializer.Deserialize<Dictionary<string, string>>(json, new JsonSerializerOptions { MaxDepth = 4 });
            }
            catch (Exception ex)
            {
                Logger.Warn($"Failed to load language file '{languageCode}'.", ex);
                return null;
            }
        }

        public void LoadLanguage(string languageCode)
        {
            var dict = LoadDictionary(languageCode);
            if (dict != null)
            {
                _strings = dict;
            }
            else if (languageCode != FallbackLanguage)
            {
                Logger.Warn($"Language '{languageCode}' not found. Falling back to {FallbackLanguage}.");
                _strings = _fallback;
            }

            _missingKeysReported.Clear();
            OnPropertyChanged(string.Empty);
        }

        public void RefreshAvailableLanguages() => OnPropertyChanged(nameof(AvailableLanguages));

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
