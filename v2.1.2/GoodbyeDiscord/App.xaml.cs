using System.Security.Principal;
using System.Windows;
using GoodbyeDiscord.Services;
using GoodbyeDiscord.ViewModels;

namespace GoodbyeDiscord;

public partial class App : System.Windows.Application
{
    private Mutex? _mutex;
    private bool _mutexOwned;
    private EventWaitHandle? _showSignal;
    private RegisteredWaitHandle? _showRegistration;
    private MainViewModel? _viewModel;

    public static bool IsAdmin { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        InstallExceptionHandlers();

        using (var identity = WindowsIdentity.GetCurrent())
            IsAdmin = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);

        var autostarted = e.Args.Contains(AutostartService.Argument, StringComparer.OrdinalIgnoreCase);
        var updated = e.Args.Contains(UpdateService.UpdatedArgument, StringComparer.OrdinalIgnoreCase);

        if (!ClaimSingleInstance(waitForPrevious: updated))
        {
            if (!autostarted)
            {
                try { _showSignal?.Set(); }
                catch (Exception ex) { Logger.Debug($"Could not signal existing instance: {ex.Message}"); }
            }
            DisposeSyncHandles();
            Shutdown();
            return;
        }

        Logger.Info($"Application starting. Name=Goodbye Discord, Version={UpdateService.CurrentVersion}, Admin={IsAdmin}, Autostarted={autostarted}");

        var viewModel = _viewModel = new MainViewModel();
        var window = new MainWindow(viewModel);
        MainWindow = window;

        _showRegistration = ThreadPool.RegisterWaitForSingleObject(_showSignal!,
            (_, _) => Dispatcher.InvokeAsync(window.ShowFromTray), null, Timeout.Infinite, executeOnlyOnce: false);

        if (autostarted) NotificationService.Instance.EnsureVisible();
        else window.Show();

        // Warm OS file cache for GoodbyeDPI integrity check so the first click connects faster.
        _ = Task.Run(() =>
        {
            var archDir = System.IO.Path.Combine(
                AppPaths.AppBaseDirectory, "essentials", "goodbyedpi",
                Environment.Is64BitOperatingSystem ? "x86_64" : "x86");
            _ = BinaryIntegrityService.VerifyDirectory(archDir);
        });

        _ = InitializeViewModelAsync(viewModel, autostarted, e.Args.Contains(UpdateService.ActivateArgument, StringComparer.OrdinalIgnoreCase));
    }

    private static async Task InitializeViewModelAsync(MainViewModel viewModel, bool autostarted, bool forceActivate)
    {
        try
        {
            await viewModel.InitializeAsync(autostarted, forceActivate);
        }
        catch (Exception ex)
        {
            Logger.Error("Initialization failed.", ex);
        }
    }

    private bool ClaimSingleInstance(bool waitForPrevious)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User?.Value ?? "anon";
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\GoodbyeDiscord_Show_{sid}");
        _mutex = new Mutex(false, $@"Local\GoodbyeDiscord_{sid}");
        try
        {
            _mutexOwned = _mutex.WaitOne(waitForPrevious ? TimeSpan.FromSeconds(20) : TimeSpan.Zero);
        }
        catch (AbandonedMutexException)
        {
            _mutexOwned = true;
        }
        return _mutexOwned;
    }

    private void InstallExceptionHandlers()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Logger.Error("AppDomain unhandled exception.", args.ExceptionObject as Exception);

        DispatcherUnhandledException += (_, args) =>
        {
            Logger.Error("Dispatcher unhandled exception.", args.Exception);
            args.Handled = true;
            if (MainWindow != null && _viewModel != null)
            {
                _viewModel.ShowToast(LocalizationService.Instance["UnexpectedError"]);
                return;
            }
            System.Windows.MessageBox.Show(
                $"{LocalizationService.Instance["UnexpectedError"]}\n\n{Logger.LogDirectory}",
                "Goodbye Discord",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Logger.Error("Unobserved task exception.", args.Exception);
            args.SetObserved();
        };
    }

    private void DisposeSyncHandles()
    {
        try { _showRegistration?.Unregister(null); } catch { }
        _showRegistration = null;

        if (_mutexOwned && _mutex != null)
        {
            try { _mutex.ReleaseMutex(); } catch { }
            _mutexOwned = false;
        }

        _mutex?.Dispose();
        _mutex = null;
        _showSignal?.Dispose();
        _showSignal = null;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_viewModel != null)
        {
            _viewModel.Dispose();
            NotificationService.Instance.Dispose();
        }
        Logger.Info($"Application exiting with code {e.ApplicationExitCode}.");
        DisposeSyncHandles();
        base.OnExit(e);
    }
}
