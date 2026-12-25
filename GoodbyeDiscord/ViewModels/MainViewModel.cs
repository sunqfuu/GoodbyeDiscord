using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Windows;
using Microsoft.Win32;
using System.Windows.Input;
using System.Windows.Threading;
using GoodbyeDiscord.Models;
using GoodbyeDiscord.Services;
using ToolTipIcon = System.Windows.Forms.ToolTipIcon;

namespace GoodbyeDiscord.ViewModels
{
    public sealed class MainViewModel : ViewModelBase, IDisposable
    {
        private const string AppDisplayName = "Goodbye Discord";
        private const int MaxRestartsPerWindow = 3;
        private static readonly TimeSpan RestartWindow = TimeSpan.FromMinutes(2);
        private static readonly TimeSpan UpdateInterval = TimeSpan.FromHours(6);

        private readonly SettingsService _settingsService = new();
        private readonly GoodbyeDpiService _dpi = new();
        private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
        private readonly DispatcherTimer _clock;
        private readonly DispatcherTimer _toastTimer;
        private readonly DispatcherTimer _updateTimer;

        private string _activeArgumentSignature = "";
        private DateTime _connectedAt;
        private bool _wantRunning;
        private int _restartAttempts;
        private DateTime _restartWindowStart;
        private bool _autostartApplied;
        private bool _disposed;
        private CancellationTokenSource? _finderCts;
        private CancellationTokenSource? _networkReconnectCts;

        private UpdateService.UpdateInfo? _update;
        private string? _stagedUpdate;

        public MainViewModel()
        {
            _settingsService.Load();
            LocalizationService.Instance.CurrentLanguage = Settings.Language;
            _autostartApplied = Settings.LaunchOnStart;
            _dpi.UnexpectedExit += OnUnexpectedExit;

            Presets = new ObservableCollection<Preset>(PresetService.GetPresets());
            foreach (var custom in PresetImportExportService.LoadCustom()) Presets.Add(Starred(custom));
            _selectedPreset = Presets.FirstOrDefault(Settings.Matches);
            ProfileHistory = ProfileHistoryService.Load();

            ToggleCommand = new RelayCommand(async _ => await ToggleAsync(), _ => !IsBusy);
            OpenSettingsCommand = new RelayCommand(_ => IsSettingsOpen = true, _ => !IsBusy);
            CloseSettingsCommand = new RelayCommand(async _ => await CloseSettingsAsync());
            ResetSettingsCommand = new RelayCommand(_ => ResetSettings());
            FindProfileCommand = new RelayCommand(async _ => await FindProfileAsync(), _ => !IsBusy);
            CancelFinderCommand = new RelayCommand(_ => CancelFinder(), _ => IsFindingProfile);
            CheckUpdateCommand = new RelayCommand(async _ => await CheckForUpdateAsync(manual: true), _ => !IsUpdating);
            InstallUpdateCommand = new RelayCommand(async _ => await InstallUpdateAsync(hidden: false), _ => !IsUpdating && !IsBusy);
            ImportPresetsCommand = new RelayCommand(_ => ImportPresets());
            ExportPresetsCommand = new RelayCommand(_ => ExportPresets());
            OpenLogFolderCommand = new RelayCommand(_ => OpenLogFolder());
            ExportDiagnosticsCommand = new RelayCommand(_ => ExportDiagnostics());
            CheckHealthCommand = new RelayCommand(async _ => await CheckHealthAsync(), _ => !IsCheckingHealth);
            RollbackUpdateCommand = new RelayCommand(_ => RollbackUpdate(), _ => HasRollbackAvailable);

            _clock = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background,
                (_, _) => OnPropertyChanged(nameof(StatusDetail)), _dispatcher) { IsEnabled = false };
            _toastTimer = new DispatcherTimer(TimeSpan.FromSeconds(6), DispatcherPriority.Background,
                (_, _) => HideToast(), _dispatcher) { IsEnabled = false };
            _updateTimer = new DispatcherTimer(UpdateInterval, DispatcherPriority.Background,
                async (_, _) => { if (Settings.CheckForUpdates && UpdateService.IsConfigured) await CheckForUpdateAsync(manual: false); }, _dispatcher) { IsEnabled = false };

            NetworkChange.NetworkAddressChanged += OnNetworkChanged;
            NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
        }

        /// <summary>Runs once after launch, whether or not the window is shown.</summary>
        public async Task InitializeAsync(bool autostarted, bool forceActivate)
        {
            _ = Task.Run(UpdateService.CleanUp);

            if (Settings.LaunchOnStart) await ApplyAutostartAsync();
            if (Settings.ActivateOnStart || forceActivate) await StartAsync(userInitiated: true);

            if (!UpdateService.IsConfigured) return;

            _updateTimer.Start();
            if (!Settings.CheckForUpdates) return;
            await CheckForUpdateAsync(manual: false);

        }

        private static string L(string key) => LocalizationService.Instance[key];
        private static string L(string key, params object[] args) => string.Format(L(key), args);

        // ── Commands ──────────────────────────────────────────

        public ICommand ToggleCommand { get; }
        public ICommand OpenSettingsCommand { get; }
        public ICommand CloseSettingsCommand { get; }
        public ICommand ResetSettingsCommand { get; }
        public ICommand FindProfileCommand { get; }
        public ICommand CancelFinderCommand { get; }
        public ICommand CheckUpdateCommand { get; }
        public ICommand InstallUpdateCommand { get; }
        public ICommand ImportPresetsCommand { get; }
        public ICommand ExportPresetsCommand { get; }
        public ICommand OpenLogFolderCommand { get; }
        public ICommand ExportDiagnosticsCommand { get; }
        public ICommand CheckHealthCommand { get; }
        public ICommand RollbackUpdateCommand { get; }

        // ── State ─────────────────────────────────────────────

        public SettingsFile Settings => _settingsService.Data;
        public ObservableCollection<Preset> Presets { get; }
        public IReadOnlyList<ProfileHistoryEntry> ProfileHistory { get; private set; }
        public List<LanguageInfo> AvailableLanguages => LocalizationService.Instance.AvailableLanguages;
        public IReadOnlyList<string> TargetProfiles => ["Custom", "Discord", "Gaming", "Social"];
        public bool HasRollbackAvailable => UpdateService.HasPreviousFiles(AppPaths.AppBaseDirectory);
        public string VersionText => $"{AppDisplayName} {UpdateService.CurrentVersion}";
        public bool IsUpdateConfigured => UpdateService.IsConfigured;
        public string ActiveModeText => Settings.TargetedMode ? L("ModeTargetedBadge") : L("ModeAllSitesBadge");
        public string ActivePresetName => _selectedPreset?.Name ?? L("CustomProfile");

        private bool _isRunning;
        public bool IsRunning
        {
            get => _isRunning;
            private set
            {
                if (!SetProperty(ref _isRunning, value)) return;
                _connectedAt = DateTime.UtcNow;
                _clock.IsEnabled = value;
                RefreshStatus();
                NotificationService.Instance.SetStatus($"{AppDisplayName}: {L(value ? "Connected" : "Disconnected")}");
            }
        }

        private ConnectionHealth _connectionHealth = ConnectionHealth.Unknown;
        public ConnectionHealth ConnectionHealth
        {
            get => _connectionHealth;
            private set
            {
                if (!SetProperty(ref _connectionHealth, value)) return;
                OnPropertyChanged(nameof(ConnectionHealthText));
            }
        }

        public string ConnectionHealthText => ConnectionHealth switch
        {
            ConnectionHealth.Healthy => L("HealthHealthy"),
            ConnectionHealth.Degraded => L("HealthDegraded"),
            _ => L("HealthUnknown"),
        };

        private int _healthSuccessful;
        private int _healthTotal;
        public string HealthDetail => !IsRunning
            ? L("HealthDisconnected")
            : IsCheckingHealth
                ? L("HealthChecking")
                : L("HealthDetail", _healthSuccessful, _healthTotal);

        private bool _isCheckingHealth;
        public bool IsCheckingHealth
        {
            get => _isCheckingHealth;
            private set
            {
                if (!SetProperty(ref _isCheckingHealth, value)) return;
                OnPropertyChanged(nameof(HealthDetail));
                CommandManager.InvalidateRequerySuggested();
            }
        }

        private bool _isBusy;
        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (!SetProperty(ref _isBusy, value)) return;
                RefreshStatus();
                CommandManager.InvalidateRequerySuggested();
            }
        }

        private bool _isFindingProfile;
        public bool IsFindingProfile
        {
            get => _isFindingProfile;
            private set
            {
                if (!SetProperty(ref _isFindingProfile, value)) return;
                CommandManager.InvalidateRequerySuggested();
            }
        }

        private string? _finderStatus;
        public string StatusTitle =>
            _finderStatus != null ? L("FinderTitle") :
            IsBusy && _wantRunning ? L("Connecting") :
            L(IsRunning ? "Connected" : "Disconnected");

        public string StatusDetail =>
            _finderStatus ?? (IsBusy ? (_wantRunning ? L("ConnectingDetail") : "") :
            IsRunning ? L("ConnectedFor", FormatElapsed(DateTime.UtcNow - _connectedAt)) : L("PressToConnect"));

        private static string FormatElapsed(TimeSpan t) =>
            t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";

        private void RefreshStatus()
        {
            OnPropertyChanged(nameof(StatusTitle));
            OnPropertyChanged(nameof(StatusDetail));
            OnPropertyChanged(nameof(ActiveModeText));
            OnPropertyChanged(nameof(ActivePresetName));
        }

        private bool _isSettingsOpen;
        public bool IsSettingsOpen
        {
            get => _isSettingsOpen;
            private set => SetProperty(ref _isSettingsOpen, value);
        }

        public string SelectedLanguage
        {
            get => Settings.Language;
            set
            {
                if (value == null || Settings.Language == value) return;
                Settings.Language = value;
                LocalizationService.Instance.CurrentLanguage = value;
                OnPropertyChanged();
                RefreshStatus();
                TrySave();
            }
        }

        public string SelectedTargetProfile
        {
            get => Settings.TargetProfile;
            set
            {
                if (string.IsNullOrWhiteSpace(value) || Settings.TargetProfile == value) return;
                Settings.TargetProfile = value;
                Settings.TargetedMode = value != "Custom";
                Settings.TargetSites = value switch
                {
                    "Discord" => "discord.com\ndiscord.gg\ndiscordapp.com\ndiscordapp.net\ndiscord.media\ndiscordcdn.com\ndiscord.app\ndiscordstatus.com\ndis.gd",
                    "Gaming" => "roblox.com\nrbxcdn.com\ndiscord.com\ndiscord.gg",
                    "Social" => "discord.com\ndiscord.gg\nwww.youtube.com\nwattpad.com\npastebin.com",
                    _ => Settings.TargetSites,
                };
                OnPropertyChanged();
                TrySave();
            }
        }

        private Preset? _selectedPreset;
        public Preset? SelectedPreset
        {
            get => _selectedPreset;
            set
            {
                if (!SetProperty(ref _selectedPreset, value) || value == null) return;
                Settings.UsePreset(value);
                OnPropertyChanged(nameof(ActivePresetName));
                if (!IsSettingsOpen) _ = CommitAsync();
            }
        }

        // ── Toast ─────────────────────────────────────────────

        private string _toast = "";
        public string Toast { get => _toast; private set => SetProperty(ref _toast, value); }

        private bool _isToastVisible;
        public bool IsToastVisible { get => _isToastVisible; private set => SetProperty(ref _isToastVisible, value); }

        public void ShowToast(string message)
        {
            Toast = message;
            IsToastVisible = true;
            _toastTimer.Stop();
            _toastTimer.Start();
        }

        private void HideToast()
        {
            _toastTimer.Stop();
            IsToastVisible = false;
        }

        // ── Connection ────────────────────────────────────────

        private async Task ToggleAsync()
        {
            if (IsRunning)
            {
                await StopAsync();
                Notify(L("Disconnected"), ToolTipIcon.Info);
            }
            else
            {
                await StartAsync(userInitiated: true);
            }
        }

        private async Task StartAsync(bool userInitiated)
        {
            if (IsBusy) return;
            _wantRunning = true;
            IsBusy = true;
            if (userInitiated) _restartAttempts = 0;

            try
            {
                var arguments = CurrentArguments();
                await Task.Run(() => _dpi.Start(arguments));
                _activeArgumentSignature = SignatureOf(arguments);
                IsRunning = true;
                ConnectionHealth = ConnectionHealth.Unknown;
                _ = CheckConnectionHealthAsync();
                Notify(L("Connected"), ToolTipIcon.Info);
            }
            catch (Exception ex)
            {
                Logger.Error("Error starting GoodbyeDPI.", ex);
                _wantRunning = false;
                IsRunning = false;
                var message = App.IsAdmin
                    ? L("StartFailed", DescribeDriverError(ex))
                    : L("NotAdminWarning");
                ShowToast(message);
                Notify(message, ToolTipIcon.Error);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task StopAsync()
        {
            _wantRunning = false;
            IsBusy = true;
            try { await Task.Run(_dpi.Stop); }
            finally
            {
                IsRunning = false;
                ConnectionHealth = ConnectionHealth.Unknown;
                _healthSuccessful = 0;
                _healthTotal = 0;
                OnPropertyChanged(nameof(HealthDetail));
                IsBusy = false;
            }
        }

        private List<string> CurrentArguments() =>
            GoodbyeDpiService.BuildArguments(Settings, GoodbyeDpiService.WriteTargetList(Settings));

        private static string SignatureOf(IReadOnlyList<string> args) => string.Join('\0', args);

        private static void Notify(string message, ToolTipIcon icon)
        {
            if (System.Windows.Application.Current?.MainWindow?.IsVisible == true) return;
            NotificationService.Instance.ShowNotification(AppDisplayName, message, icon);
        }

        private static string DescribeDriverError(Exception ex)
        {
            var text = ex.Message;
            var nativeCode = ex is System.ComponentModel.Win32Exception win32
                ? win32.NativeErrorCode
                : ex.InnerException is System.ComponentModel.Win32Exception innerWin32
                    ? innerWin32.NativeErrorCode
                    : 0;
            if (nativeCode == 5 || text.Contains("access denied", StringComparison.OrdinalIgnoreCase))
                return "WinDivert access denied (Win32 5). Run the app elevated and close other filtering software.";
            if (nativeCode == 577 || text.Contains("577", StringComparison.OrdinalIgnoreCase) || text.Contains("signature", StringComparison.OrdinalIgnoreCase))
                return "WinDivert driver could not be verified (Win32 577). Enable Secure Boot/driver signature checks or reinstall Windows updates.";
            if (nativeCode == 740 || text.Contains("740", StringComparison.OrdinalIgnoreCase))
                return "Elevation required (Win32 740). Run Goodbye Discord as administrator.";
            if (nativeCode == 2 || text.Contains("not found", StringComparison.OrdinalIgnoreCase))
                return "WinDivert or GoodbyeDPI files are missing. Reinstall the portable package.";
            return text;
        }

        private void OnNetworkChanged(object? sender, EventArgs e) => _dispatcher.InvokeAsync(
            () => ScheduleReconnect(TimeSpan.FromSeconds(2), "network change"));

        private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e) =>
            _dispatcher.InvokeAsync(() => ScheduleReconnect(TimeSpan.FromSeconds(2), "network availability change"));

        private void ScheduleReconnect(TimeSpan delay, string reason)
        {
            if (_disposed || !_wantRunning || !IsRunning) return;
            _networkReconnectCts?.Cancel();
            _networkReconnectCts?.Dispose();
            _networkReconnectCts = new CancellationTokenSource();
            _ = ReconnectAfterDelayAsync(_networkReconnectCts, delay, reason);
        }

        private async Task ReconnectAfterDelayAsync(CancellationTokenSource cts, TimeSpan delay, string reason)
        {
            try
            {
                await Task.Delay(delay, cts.Token);
                if (_disposed || !_wantRunning || !IsRunning) return;
                Logger.Info($"[Reliability] {reason}; refreshing DNS and connection.");
                GoodbyeDpiService.FlushDns();
                await StartAsync(userInitiated: false);
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
            }
            finally
            {
                if (ReferenceEquals(_networkReconnectCts, cts))
                    _networkReconnectCts = null;
                cts.Dispose();
            }
        }

        private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e) => _dispatcher.InvokeAsync(() =>
        {
            if (e.Mode != PowerModes.Resume) return;
            ScheduleReconnect(TimeSpan.FromSeconds(3), "system resume");
        });

        private async Task CheckConnectionHealthAsync(bool manual = false)
        {
            if (manual && !IsRunning)
            {
                ShowToast(L("HealthDisconnected"));
                return;
            }
            if (manual && IsCheckingHealth) return;

            if (manual)
            {
                IsCheckingHealth = true;
                ConnectionHealth = ConnectionHealth.Unknown;
                ShowToast(L("HealthChecking"));
            }

            try
            {
                var result = await HealthCheckService.CheckAsync();
                if (!IsRunning) return;
                _healthSuccessful = result.Successful;
                _healthTotal = result.Total;
                ConnectionHealth = result.Health;
                OnPropertyChanged(nameof(HealthDetail));
                if (result.Health == ConnectionHealth.Degraded)
                {
                    var message = L("HealthDegraded");
                    ShowToast(manual ? L("HealthCheckResult", result.Successful, result.Total) : message);
                    Notify(message, ToolTipIcon.Warning);
                }
                else if (manual)
                {
                    ShowToast(L("HealthCheckResult", result.Successful, result.Total));
                }
            }
            catch (OperationCanceledException)
            {
                // Shutdown or a new connection attempt cancelled the check.
            }
            catch (Exception ex)
            {
                Logger.Warn("[Health] Connection health check failed.", ex);
                if (manual) ShowToast(L("HealthCheckFailed", ex.Message));
            }
            finally
            {
                if (manual) IsCheckingHealth = false;
            }
        }

        private Task CheckHealthAsync() => CheckConnectionHealthAsync(manual: true);

        private void OnUnexpectedExit(object? sender, GoodbyeDpiExitedEventArgs e) => _dispatcher.InvokeAsync(async () =>
        {
            if (_disposed || !_wantRunning) return;
            IsRunning = false;
            ConnectionHealth = ConnectionHealth.Unknown;
            _healthSuccessful = 0;
            _healthTotal = 0;
            OnPropertyChanged(nameof(HealthDetail));
            var message = L("GoodbyeDpiCrashed", e.ExitCode);
            ShowToast(message);
            Notify(message, ToolTipIcon.Warning);

            if (!Settings.AutoRestartOnCrash) return;
            var now = DateTime.UtcNow;
            if (now - _restartWindowStart > RestartWindow)
            {
                _restartWindowStart = now;
                _restartAttempts = 0;
            }
            if (_restartAttempts >= MaxRestartsPerWindow)
            {
                Logger.Warn("[Watchdog] Restart limit reached.");
                return;
            }

            _restartAttempts++;
            await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, _restartAttempts)));
            if (_wantRunning && !IsRunning && !_disposed) await StartAsync(userInitiated: false);
        });

        // ── Profile finder ────────────────────────────────────

        private void CancelFinder()
        {
            try { _finderCts?.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        private async Task FindProfileAsync()
        {
            if (IsSettingsOpen && !await CloseSettingsAsync()) return;
            if (IsBusy) return;

            var wasRunning = IsRunning;
            if (wasRunning) await StopAsync();
            IsBusy = true;
            IsFindingProfile = true;
            _finderCts = new CancellationTokenSource();
            Preset? best = null;
            var finderScore = 0;
            var finderCompleted = false;
            string message;
            try
            {
                var candidates = PresetService.GetPresets();
                var progress = new Progress<(int Index, Preset Preset)>(p =>
                {
                    if (!IsBusy) return;
                    _finderStatus = $"{p.Preset.Name} ({p.Index + 1}/{candidates.Count})";
                    RefreshStatus();
                });
                (best, var score) = await ProfileFinder.FindAsync(_dpi, candidates, progress, _finderCts.Token);
                finderScore = score;
                finderCompleted = true;
                message = L("FinderDone", best?.Name ?? "", score, ProfileFinder.MaxScore);
            }
            catch (OperationCanceledException)
            {
                Logger.Info("[Finder] Cancelled by user.");
                best = null;
                message = L("FinderCancelled");
            }
            catch (Exception ex)
            {
                Logger.Error("[Finder] Failed.", ex);
                best = null;
                message = App.IsAdmin ? L("StartFailed", ex.Message) : L("NotAdminWarning");
            }
            finally
            {
                _finderCts?.Dispose();
                _finderCts = null;
                _finderStatus = null;
                IsFindingProfile = false;
                IsBusy = false;
            }

            if (finderCompleted)
            {
                ProfileHistoryService.Record(best?.Name ?? L("NoProfileSucceeded"), finderScore, ProfileFinder.MaxScore);
                ProfileHistory = ProfileHistoryService.Load();
                OnPropertyChanged(nameof(ProfileHistory));
            }

            if (best != null)
            {
                Settings.UsePreset(best);
                SyncSelectedPreset();
                TrySave();
            }
            if (best != null || wasRunning) await StartAsync(userInitiated: true);
            ShowToast(message);
        }

        // ── Settings ──────────────────────────────────────────

        private async Task<bool> CloseSettingsAsync()
        {
            var error = ValidateSettings();
            if (error != null)
            {
                ShowToast(error);
                return false;
            }
            HideToast();
            IsSettingsOpen = false;
            SyncSelectedPreset();
            await CommitAsync();
            return true;
        }

        private async Task CommitAsync()
        {
            TrySave();
            if (Settings.LaunchOnStart != _autostartApplied) await ApplyAutostartAsync();
            if (IsRunning && !IsBusy && SignatureOf(CurrentArguments()) != _activeArgumentSignature)
                await StartAsync(userInitiated: true);
        }

        private async Task ApplyAutostartAsync()
        {
            var enabled = Settings.LaunchOnStart;
            try
            {
                await Task.Run(() => AutostartService.Apply(enabled));
                _autostartApplied = enabled;
            }
            catch (Exception ex)
            {
                Logger.Error("[Autostart] Could not update the scheduled task.", ex);
                ShowToast(L("AutostartFailed"));
            }
        }

        private void SyncSelectedPreset()
        {
            _selectedPreset = Presets.FirstOrDefault(Settings.Matches);
            OnPropertyChanged(nameof(SelectedPreset));
            OnPropertyChanged(nameof(ActivePresetName));
            OnPropertyChanged(nameof(ActiveModeText));
        }

        private bool TrySave()
        {
            try
            {
                _settingsService.Save();
                return true;
            }
            catch (Exception ex)
            {
                ShowToast(L("ErrorSavingSettings", ex.Message));
                return false;
            }
        }

        private string? ValidateSettings()
        {
            static bool Bad(string value, Func<string?, bool> check) => !string.IsNullOrWhiteSpace(value) && !check(value);

            if (Bad(Settings.Modeset, InputValidator.IsModeset)) return L("ValidationModeset");
            if (Bad(Settings.TTL, InputValidator.IsTtl)) return L("ValidationTtl");
            if (!InputValidator.TryNormalizeExtraArgs(Settings.ExtraArgs, out _)) return L("ValidationExtraArgs");
            if (Bad(Settings.V4Address, InputValidator.IsIp)) return L("ValidationIpV4");
            if (Bad(Settings.V6Address, InputValidator.IsIp)) return L("ValidationIpV6");
            if (Bad(Settings.V4Port, InputValidator.IsPort)) return L("ValidationPortV4");
            if (Bad(Settings.V6Port, InputValidator.IsPort)) return L("ValidationPortV6");
            if (Settings.TargetedMode && InputValidator.ParseHosts(Settings.TargetSites).Count == 0) return L("ValidationTargets");
            return null;
        }

        private void ResetSettings()
        {
            _settingsService.ResetToDefaults();
            OnPropertyChanged(nameof(Settings));
            SyncSelectedPreset();
            ShowToast(L("SettingsReset"));
        }

        private void OpenLogFolder()
        {
            try
            {
                Directory.CreateDirectory(Logger.LogDirectory);
                var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
                psi.ArgumentList.Add(Logger.LogDirectory);
                using var _ = Process.Start(psi);
            }
            catch (Exception ex)
            {
                Logger.Warn("Could not open log folder.", ex);
                ShowToast(L("UnexpectedError"));
            }
        }

        private void ExportDiagnostics()
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "ZIP (*.zip)|*.zip",
                FileName = $"GoodbyeDiscord-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
            };
            if (dialog.ShowDialog() != true) return;
            try
            {
                DiagnosticsService.Export(dialog.FileName, Settings);
                ShowToast(L("DiagnosticsExported"));
            }
            catch (Exception ex)
            {
                Logger.Error("[Diagnostics] Export failed.", ex);
                ShowToast(L("DiagnosticsFailed", ex.Message));
            }
        }

        // ── Presets ───────────────────────────────────────────

        private static Preset Starred(Preset p)
        {
            var copy = new SettingsFile();
            copy.UsePreset(p);
            return Snapshot(copy, $"★ {p.Name}");
        }

        private static Preset Snapshot(SettingsFile s, string name) => new()
        {
            Name = name,
            Modeset = s.Modeset,
            TTL = s.TTL,
            ExtraArgs = s.ExtraArgs,
            DNSV4Address = s.V4Address,
            DNSV4Port = s.V4Port,
            DNSV6Address = s.V6Address,
            DNSV6Port = s.V6Port,
        };

        private void ImportPresets()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "JSON (*.json)|*.json" };
            if (dialog.ShowDialog() != true) return;
            try
            {
                var imported = PresetImportExportService.ImportFromFile(dialog.FileName);
                var stored = PresetImportExportService.LoadCustom();
                stored.AddRange(imported);
                PresetImportExportService.SaveCustom(stored);
                foreach (var p in imported) Presets.Add(Starred(p));
                ShowToast(L("PresetsImported", imported.Count));
            }
            catch (Exception ex)
            {
                Logger.Error("Preset import failed.", ex);
                ShowToast(L("ImportFailed", ex.Message));
            }
        }

        private void ExportPresets()
        {
            var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "JSON (*.json)|*.json", FileName = "goodbye-discord-presets.json" };
            if (dialog.ShowDialog() != true) return;
            try
            {
                var presets = PresetImportExportService.LoadCustom();
                presets.Add(Snapshot(Settings, "Exported Configuration"));
                PresetImportExportService.ExportToFile(dialog.FileName, presets);
                ShowToast(L("PresetsExported"));
            }
            catch (Exception ex)
            {
                Logger.Error("Preset export failed.", ex);
                ShowToast(L("ExportFailed", ex.Message));
            }
        }

        // ── Updates ───────────────────────────────────────────

        private bool _isUpdateAvailable;
        public bool IsUpdateAvailable { get => _isUpdateAvailable; private set => SetProperty(ref _isUpdateAvailable, value); }

        private string _updateText = "";
        public string UpdateText { get => _updateText; private set => SetProperty(ref _updateText, value); }

        private double _updateProgress;
        public double UpdateProgress { get => _updateProgress; private set => SetProperty(ref _updateProgress, value); }

        private bool _isUpdating;
        public bool IsUpdating
        {
            get => _isUpdating;
            private set
            {
                if (SetProperty(ref _isUpdating, value)) CommandManager.InvalidateRequerySuggested();
            }
        }

        private async Task CheckForUpdateAsync(bool manual)
        {
            if (IsUpdating) return;
            if (!UpdateService.IsConfigured)
            {
                if (manual) ShowToast(L("UpToDate"));
                return;
            }

            IsUpdating = true;
            try
            {
                var found = await UpdateService.CheckAsync();
                if (found == null)
                {
                    if (manual) ShowToast(L("UpToDate"));
                    return;
                }
                if (found.Version != _update?.Version) _stagedUpdate = null;
                _update = found;
                UpdateText = L("UpdateAvailable", found.Version);
                IsUpdateAvailable = true;

                if (Settings.CheckForUpdates && _stagedUpdate == null) await DownloadUpdateAsync(found);
            }
            catch (Exception ex)
            {
                Logger.Warn("[Update] Check or download failed.", ex);
                if (manual) ShowToast(L("UpdateFailed", ex.Message));
            }
            finally
            {
                IsUpdating = false;
            }
        }

        private async Task DownloadUpdateAsync(UpdateService.UpdateInfo update)
        {
            try
            {
                UpdateText = L("UpdateDownloading", update.Version);
                _stagedUpdate = await UpdateService.DownloadAsync(update, new Progress<double>(p => UpdateProgress = p));
                UpdateText = L("UpdateReady", update.Version);
            }
            catch
            {
                UpdateText = L("UpdateAvailable", update.Version);
                throw;
            }
            finally
            {
                UpdateProgress = 0;
            }
        }

        private async Task InstallUpdateAsync(bool hidden)
        {
            if (_update == null || IsUpdating) return;
            if (!hidden && System.Windows.MessageBox.Show(
                    L("ConfirmUpdate"),
                    AppDisplayName,
                    System.Windows.MessageBoxButton.YesNo,
                    System.Windows.MessageBoxImage.Question) != System.Windows.MessageBoxResult.Yes)
                return;
            if (!UpdateService.CanInstall &&
                _update.PackageKind != UpdateService.UpdatePackageKind.Setup)
            {
                ShowToast(L("UpdateNeedsExe"));
                return;
            }

            IsUpdating = true;
            var wasRunning = IsRunning;
            try
            {
                if (_stagedUpdate == null) await DownloadUpdateAsync(_update);
                if (IsRunning) await StopAsync();
                var staged = _stagedUpdate!;
                if (_update.PackageKind == UpdateService.UpdatePackageKind.Setup)
                {
                    var psi = new ProcessStartInfo(staged) { UseShellExecute = true };
                    if (Process.Start(psi) == null)
                        throw new InvalidOperationException("Could not launch the setup package.");
                    System.Windows.Application.Current.Shutdown();
                    return;
                }
                await Task.Run(() => UpdateService.ReplaceFiles(staged, AppPaths.AppBaseDirectory));
                UpdateService.Relaunch(hidden, wasRunning);
                System.Windows.Application.Current.Shutdown();
            }
            catch (Exception ex)
            {
                Logger.Error("[Update] Installation failed.", ex);
                _stagedUpdate = null;
                ShowToast(L("UpdateFailed", ex.Message));
                if (wasRunning && !IsRunning) await StartAsync(userInitiated: true);
            }
            finally
            {
                IsUpdating = false;
            }
        }

        private void RollbackUpdate()
        {
            if (!UpdateService.RestorePreviousFiles(AppPaths.AppBaseDirectory))
            {
                ShowToast(L("RollbackFailed"));
                return;
            }
            OnPropertyChanged(nameof(HasRollbackAvailable));
            CommandManager.InvalidateRequerySuggested();
            ShowToast(L("RollbackReady"));
            UpdateService.Relaunch(hidden: false, activate: true);
            System.Windows.Application.Current.Shutdown();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            CancelFinder();
            _finderCts?.Dispose();
            _finderCts = null;
            _clock.Stop();
            _toastTimer.Stop();
            _updateTimer.Stop();
            _dpi.UnexpectedExit -= OnUnexpectedExit;
            NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
            NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            _networkReconnectCts?.Cancel();
            _networkReconnectCts?.Dispose();
            _networkReconnectCts = null;
            _dpi.Dispose();
        }
    }
}
