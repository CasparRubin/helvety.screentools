using Microsoft.UI.Xaml;
using System;
using System.Threading;
using System.Threading.Tasks;
using helvety.screentools.Capture;
using helvety.screentools.Services;

namespace helvety.screentools
{
    public partial class App : Application
    {
        private const int DesktopShellWaitTimeoutMilliseconds = 15000;
        private const int DesktopShellPollMilliseconds = 250;
        private const int TrayCreateRetryCount = 3;
        private const int TrayCreateRetryDelayMilliseconds = 500;

        private const string SingleInstanceMutexName = @"Local\Helvety.ScreenTools";

        private MainWindow? _window;
        private CaptureCoordinator? _captureCoordinator;
        private LiveDrawCoordinator? _liveDrawCoordinator;
        private TrayIconService? _trayIconService;
        private Mutex? _singleInstanceMutex;
        internal static Window? MainAppWindow { get; private set; }
        internal static HotkeyService? HotkeyService { get; private set; }
        internal static event Action<string>? SessionStatusPublished;

        public App()
        {
            InitializeComponent();
            UnhandledException += (_, e) =>
            {
                // A tray-resident tool should survive a stray UI-thread exception (e.g. from an async void handler).
                AppLog.Error("Unhandled UI exception.", e.Exception);
                e.Handled = true;
            };
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
                AppLog.Error("Unhandled exception (terminating).", e.ExceptionObject as Exception);
            TaskScheduler.UnobservedTaskException += (_, e) =>
            {
                AppLog.Error("Unobserved task exception.", e.Exception);
                e.SetObserved();
            };
        }

        protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
        {
            if (StartupLaunchService.ShouldYieldStartupToForeignRunKey())
            {
                AppLog.Info("Packaged startup task disabled: an enabled Run key already launches a different executable.");
                DisablePackagedStartupAndExit();
                return;
            }

            if (!TryAcquireSingleInstance())
            {
                AppLog.Info("Another Helvety Screen Tools instance is already running; exiting.");
                Exit();
                return;
            }

            var silentLaunch = StartupLaunchService.IsSilentStartupLaunch();
            AppLog.Info(silentLaunch ? "Launching from Windows startup (hidden to tray)." : "Launching with main window.");

            try
            {
                SettingsService.InitializeSaveFolderOnStartup();
            }
            catch (Exception ex)
            {
                AppLog.Warn("Save folder init failed.", ex);
            }

            try
            {
                _window = new MainWindow();
                MainAppWindow = _window;
                _window.Closed += MainWindow_Closed;
            }
            catch (Exception ex)
            {
                AppLog.Error("Main window failed to create.", ex);
                return;
            }

            if (silentLaunch)
            {
                _window.MarkHiddenToTray();
            }
            else
            {
                _window.Activate();
            }

            try
            {
                var freezeFrameProvider = new GdiFreezeFrameProvider();
                var imageSaveService = new ImageSaveService();
                _captureCoordinator = new CaptureCoordinator(
                    freezeFrameProvider,
                    imageSaveService,
                    _window.DispatcherQueue);

                _liveDrawCoordinator = new LiveDrawCoordinator(_window.DispatcherQueue);

                HotkeyService = new HotkeyService();
                HotkeyService.HotkeyPressed += HotkeyService_HotkeyPressed;
                HotkeyService.Start();
            }
            catch (Exception ex)
            {
                AppLog.Error("Launch services failed.", ex);
            }

            _window.DispatcherQueue.TryEnqueue(() => _ = FinishTrayAndStartupAsync(silentLaunch));
        }

        private void DisablePackagedStartupAndExit()
        {
            // WinRT startup-task calls stay off this UI thread so waiting here cannot deadlock the dispatcher.
            Task.Run(async () => await StartupLaunchService.DisableAsync()).GetAwaiter().GetResult();
            Exit();
        }

        private bool TryAcquireSingleInstance()
        {
            // Named mutex, not AppInstance: the Run-key exe and the packaged exe do not share package identity.
            try
            {
                _singleInstanceMutex = new Mutex(false, SingleInstanceMutexName);
            }
            catch (Exception ex)
            {
                AppLog.Warn("Single-instance mutex could not be created; continuing.", ex);
                return true;
            }

            try
            {
                if (_singleInstanceMutex.WaitOne(0))
                {
                    return true;
                }
            }
            catch (AbandonedMutexException)
            {
                return true;
            }

            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            return false;
        }

        private async Task FinishTrayAndStartupAsync(bool silentLaunch)
        {
            await ApplyStartupLaunchPreferenceAsync();

            if (silentLaunch)
            {
                await WaitForDesktopShellAsync();
            }

            var trayCreated = await TryCreateTrayIconAsync();
            if (!trayCreated && silentLaunch)
            {
                AppLog.Warn("Tray icon unavailable after retries; showing main window.");
                RestoreMainWindowFromTray();
            }
        }

        private async Task<bool> TryCreateTrayIconAsync()
        {
            for (var attempt = 1; attempt <= TrayCreateRetryCount; attempt++)
            {
                try
                {
                    _trayIconService?.Dispose();
                    _trayIconService = null;
                    _trayIconService = new TrayIconService(
                        openMainWindow: QueueRestoreMainWindowFromTray,
                        exitApplication: ExitApplication);
                    return true;
                }
                catch (Exception ex)
                {
                    AppLog.Warn($"Tray icon create attempt {attempt} failed.", ex);
                    if (attempt < TrayCreateRetryCount)
                    {
                        await Task.Delay(TrayCreateRetryDelayMilliseconds);
                    }
                }
            }

            return false;
        }

        private static async Task WaitForDesktopShellAsync()
        {
            var elapsedMilliseconds = 0;
            while (elapsedMilliseconds < DesktopShellWaitTimeoutMilliseconds)
            {
                if (NativeInterop.FindWindow("Shell_TrayWnd", null) != nint.Zero)
                {
                    return;
                }

                await Task.Delay(DesktopShellPollMilliseconds);
                elapsedMilliseconds += DesktopShellPollMilliseconds;
            }

            AppLog.Warn("Desktop shell tray window not found before timeout.");
        }

        private void MainWindow_Closed(object sender, WindowEventArgs args)
        {
            if (args.Handled)
            {
                return;
            }

            if (HotkeyService is not null)
            {
                HotkeyService.HotkeyPressed -= HotkeyService_HotkeyPressed;
                HotkeyService.Dispose();
                HotkeyService = null;
            }

            _trayIconService?.Dispose();
            _trayIconService = null;
        }

        private void HotkeyService_HotkeyPressed(HotkeySessionKind kind, string hotkeyDisplay)
        {
            MainAppWindow?.DispatcherQueue.TryEnqueue(() => _ = RunHotkeySessionAsync(kind, hotkeyDisplay));
        }

        private async Task RunHotkeySessionAsync(HotkeySessionKind kind, string hotkeyDisplay)
        {
            var sessionLabel = kind switch
            {
                HotkeySessionKind.Screenshot => "Screenshot",
                HotkeySessionKind.LiveDraw => "Live Draw",
                _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown hotkey session kind.")
            };
            SessionStatusPublished?.Invoke($"{sessionLabel} hotkey {hotkeyDisplay} pressed.");
            try
            {
                if (kind == HotkeySessionKind.Screenshot)
                {
                    await RunCaptureAsync();
                }
                else
                {
                    await RunLiveDrawAsync();
                }
            }
            catch (Exception ex)
            {
                AppLog.Error($"{sessionLabel} session failed.", ex);
                SessionStatusPublished?.Invoke($"{sessionLabel} failed ({ex.Message}).");
            }
        }

        private async Task RunCaptureAsync()
        {
            if (_captureCoordinator is null)
            {
                SessionStatusPublished?.Invoke("Screenshot failed: screenshot coordinator is not initialized.");
                return;
            }

            var restoreWindowAfterCapture = _window?.IsHiddenToTray == true;
            var sessionResult = await _captureCoordinator.StartSelectionAsync(message => SessionStatusPublished?.Invoke(message));
            if (restoreWindowAfterCapture && sessionResult.SavedScreenshotCount > 0)
            {
                _window?.DispatcherQueue.TryEnqueue(RestoreMainWindowFromTray);
            }
        }

        private async Task RunLiveDrawAsync()
        {
            if (_liveDrawCoordinator is null)
            {
                SessionStatusPublished?.Invoke("Live Draw failed: coordinator is not initialized.");
                return;
            }

            await _liveDrawCoordinator.RunLiveDrawAsync(message => SessionStatusPublished?.Invoke(message));
        }

        private void QueueRestoreMainWindowFromTray()
        {
            _window?.DispatcherQueue.TryEnqueue(RestoreMainWindowFromTray);
        }

        private void RestoreMainWindowFromTray()
        {
            _window?.RestoreFromTray();
        }

        private void ExitApplication()
        {
            _window?.DispatcherQueue.TryEnqueue(() =>
            {
                _window?.RequestFullExit();
                _window?.Close();
                Exit();
            });
        }

        private static async Task ApplyStartupLaunchPreferenceAsync()
        {
            if (!StartupLaunchService.IsSupported)
            {
                return;
            }

            try
            {
                if (SettingsService.Load().RunAtWindowsStartup)
                {
                    await StartupLaunchService.RequestEnableAsync();
                }
                else
                {
                    await StartupLaunchService.DisableAsync();
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("Startup launch preference apply failed.", ex);
            }
        }
    }
}
