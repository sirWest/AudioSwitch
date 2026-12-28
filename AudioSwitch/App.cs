using System.IO;
using System.Windows;
using AudioSwitch.Core.Audio;
using AudioSwitch.Core.Settings;
using AudioSwitch.Flyout;
using AudioSwitch.Input;
using AudioSwitch.Osd;
using AudioSwitch.Settings;
using AudioSwitch.Shell;

namespace AudioSwitch;

public sealed partial class App : Application
{
    private SettingsStore store = new();
    internal AppSettings Settings { get; private set; } = new();
    internal AudioService Audio { get; private set; } = null!;
    internal OsdWindow Osd { get; private set; } = null!;

    private TrayIcon tray = null!;
    private Shortcuts shortcuts = null!;
    private FlyoutWindow flyout = null!;
    private AudioRefreshQueue? audioRefresh;
    private SettingsWindow? settingsWindow;
    private FileSystemWatcher? watcher;
    private string? iconKey;
    private string settingsPath = SettingsStore.DefaultPath;
    internal bool IsDefaultProfile => settingsPath == SettingsStore.DefaultPath;
    private Imaging.DeviceIcons? deviceIcons;
    internal Imaging.DeviceIcons DeviceIcons => deviceIcons ??= new(settingsPath);

    private bool exitWithSettings;
    private DateTime closedFromTray;
    private DateTime lastScroll;

    [STAThread]
    public static int Main(string[] args)
    {
        var configIndex = Array.IndexOf(args, "--config");
        if (configIndex >= 0 && configIndex + 1 >= args.Length)
        {
            MessageBox.Show("--config requires a file path.", "AudioSwitch");
            return 2;
        }

        var path =
            configIndex >= 0 ? Path.GetFullPath(args[configIndex + 1]) : SettingsStore.DefaultPath;
        var instanceKey = Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(path.ToUpperInvariant())
            )
        );
        var mutexName = string.Equals(
            path,
            SettingsStore.DefaultPath,
            StringComparison.OrdinalIgnoreCase
        )
            ? "Local\\AudioSwitch.Tray"
            : "Local\\AudioSwitch.Tray." + instanceKey;
        using var singleton = new Mutex(true, mutexName, out var first);
        if (!first)
        {
            if (args.Contains("--show-tray-icon"))
                return TrayVisibility.PromoteAsync().GetAwaiter().GetResult() ? 0 : 1;
            return 0;
        }

        var app = new App
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown,
            settingsPath = path,
            store = new SettingsStore(path),
        };
        app.Startup += (_, _) => app.Start(args);
        app.DispatcherUnhandledException += (_, e) =>
        {
            app.Report(e.Exception);
            e.Handled = true;
        };
        app.installed = ReleaseInstaller.IsInstalled();
        if (!app.installed)
            return app.Run();

        // Setup waits for the last installed profile to release its handle.
        using var running = new Mutex(false, @"Local\AudioSwitch.Installed");
        using var stop = new EventWaitHandle(
            false,
            EventResetMode.ManualReset,
            @"Local\AudioSwitch.StopForUpdate"
        );
        var wait = ThreadPool.RegisterWaitForSingleObject(
            stop,
            (_, _) => app.Dispatcher.BeginInvoke(() => app.Shutdown()),
            null,
            Timeout.Infinite,
            true
        );
        try
        {
            return app.Run();
        }
        finally
        {
            wait.Unregister(null);
        }
    }

    private async void Start(string[] args)
    {
        try
        {
            if (args.Contains("--exit"))
            {
                if (args.Contains("--show-tray-icon"))
                {
                    // Register the icon without initializing audio, hotkeys, or settings.
                    tray = new();
                    Shutdown(await TrayVisibility.PromoteAsync() ? 0 : 1);
                }
                else
                    Shutdown();
                return;
            }

            exitWithSettings = args.Contains("--exit-with-settings");
            Settings = store.Load();
            if (
                settingsPath == SettingsStore.DefaultPath
                && !File.Exists(store.FilePath)
                && File.Exists(LegacySettings.DefaultPath)
            )
            {
                Settings = LegacySettings.Import(LegacySettings.DefaultPath, ParseLegacyKey);
                store.Save(Settings);
            }

            ApplyTheme(Settings.Theme);

            Audio = new();
            Osd = new();
            tray = new(Settings.TrayDesign);
            if (args.Contains("--show-tray-icon"))
                _ = TrayVisibility.PromoteAsync();
            shortcuts = new(tray, Dispatcher);
            flyout = new(this);
            SubscribeTrayEvents();
            ConfigureUpdateChecks(skipInitial: args.Contains("--update-failed"));
            try
            {
                shortcuts.Apply(Settings);
            }
            catch (Exception ex)
            {
                Report(ex);
            }

            audioRefresh = new AudioRefreshQueue(Dispatcher, () => RunSafely(flyout.Refresh));
            Audio.Changed += _ => audioRefresh.Request();
            flyout.Refresh();
            Directory.CreateDirectory(Path.GetDirectoryName(store.FilePath)!);
            watcher = new(Path.GetDirectoryName(store.FilePath)!, Path.GetFileName(store.FilePath))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName,
                EnableRaisingEvents = true,
            };
            watcher.Changed += SettingsChanged;
            watcher.Created += SettingsChanged;
            watcher.Renamed += SettingsChanged;
            if (args.Contains("/startup") || args.Contains("--startup"))
            {
                RunSafely(() =>
                {
                    Audio.ApplyStartup(Settings);
                    audioRefresh?.Request();
                });
            }

            if (args.Contains("--settings"))
            {
                OpenSettings();
            }

            if (args.Contains("--show") || Settings.AlwaysVisible)
            {
                flyout.Open();
            }

            if (store.RecoveryNotice is { } notice)
            {
                tray.Notify(notice);
            }
            _ = AfterSetupAsync(args);
        }
        catch (Exception ex)
        {
            Report(ex);
            Shutdown(1);
        }
    }

    internal void RunSafely(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            // Refresh once, without recursively routing a failed refresh through this command.
            try
            {
                flyout?.RefreshAfterFailure();
            }
            catch (Exception refreshError)
            {
                AudioDiagnostics.Log.Failure("refresh after failed command", refreshError);
            }
            Report(ex);
        }
    }

    private string? lastFailure;
    private DateTime lastFailureAt;

    private void Report(Exception ex)
    {
        AudioDiagnostics.Log.Failure("application command", ex);
        var key = $"{ex.GetType().Name}:{ex.HResult:X8}";
        if (key == lastFailure && DateTime.UtcNow - lastFailureAt < TimeSpan.FromSeconds(10))
            return;
        lastFailure = key;
        lastFailureAt = DateTime.UtcNow;
        try
        {
            tray?.Notify("Operation failed: " + ex.Message);
        }
        catch (Exception notificationError)
        {
            AudioDiagnostics.Log.Failure("show failure notification", notificationError);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        updateTimer?.Stop();
        updateCancellation?.Cancel();
        updateCancellation?.Dispose();
        watcher?.Dispose();
        audioRefresh?.Dispose();
        flyout?.Dispose();
        shortcuts?.Dispose();
        tray?.Dispose();
        Audio?.Dispose();
        Osd?.Close();
        base.OnExit(e);
    }
}
