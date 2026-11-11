using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics;
using System.Security.Principal;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using WindowzTabManager.Services;
using WindowzTabManager.ViewModels;

namespace WindowzTabManager;

public partial class App : Application
{
    private readonly IServiceProvider _serviceProvider;
    // 所有している（＝自分が最初のインスタンスである）ときだけ保持する。
    // 所有していない Mutex に ReleaseMutex を呼ぶと例外になるため。
    private Mutex? _instanceMutex;

    internal static SettingsManager SettingsManager => GetService<SettingsManager>();

    public App()
    {
        var services = new ServiceCollection();
        ConfigureServices(services);
        _serviceProvider = services.BuildServiceProvider();
    }

    private void ConfigureServices(IServiceCollection services)
    {
        // Services
        services.AddSingleton<WindowManager>();
        services.AddSingleton<ProcessTracker>();
        services.AddSingleton<TabManager>();
        services.AddSingleton<SettingsManager>();
        services.AddSingleton<HotkeyManager>();
        services.AddSingleton<WebViewEnvironmentService>();

        // ViewModels
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<WindowPickerViewModel>();
        services.AddSingleton<GeneralSettingsViewModel>();
        services.AddSingleton<HotkeySettingsViewModel>();
        services.AddSingleton<StartupSettingsViewModel>();
        services.AddSingleton<QuickLaunchSettingsViewModel>();
        services.AddSingleton<ApplicationLaunchSettingsViewModel>();
        services.AddSingleton<ProcessInfoViewModel>(sp =>
        {
            var tabManager = sp.GetRequiredService<TabManager>();
            return new ProcessInfoViewModel(() =>
                tabManager.Tabs
                    .Where(t => !t.IsContentTab && !t.IsWebTab && t.Window != null)
                    .Select(t => new ManagedWindow
                    {
                        Handle = t.Window!.Handle,
                        Title = t.Window!.Title,
                        ProcessId = t.Window!.ProcessId,
                        ProcessName = t.Window!.ProcessName,
                        ExecutablePath = t.Window!.ExecutablePath
                    })
                    .ToList());
        });
        services.AddSingleton<CommandPaletteViewModel>();

        // Views
        services.AddSingleton<MainWindow>();
        services.AddSingleton<Views.Settings.GeneralSettingsPage>();
        services.AddSingleton<Views.Settings.HotkeySettingsPage>();
        services.AddSingleton<Views.Settings.StartupSettingsPage>();
        services.AddSingleton<Views.Settings.QuickLaunchSettingsPage>();
        services.AddSingleton<Views.Settings.ApplicationLaunchSettingsPage>();
        services.AddSingleton<Views.Settings.ProcessInfoPage>();
        services.AddSingleton<Views.Settings.SettingsTabsPage>();
    }

    public static bool IsRunningAsAdmin()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var instanceMutex = new Mutex(true, "WindowzTabManager_SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            instanceMutex.Dispose();
            ActivateExistingInstance();
            Shutdown();
            return;
        }
        _instanceMutex = instanceMutex;

        // 想定外の例外でアプリごと落ちると、非表示・最小化にした管理ウィンドウが
        // そのまま取り残される。記録して処理を続ける。
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        // サインアウト・シャットダウンでは Window.Closing が来ない。
        // Windows がアプリを閉じていくので、ここでは管理を解除するだけにする（強制終了しない）。
        SessionEnding += OnSessionEnding;

        var settingsManager = _serviceProvider.GetRequiredService<SettingsManager>();
        var settings = settingsManager.Settings;

        // Re-launch as admin if the setting is enabled and we're not already elevated
        if (settings.RunAsAdmin && !IsRunningAsAdmin())
        {
            // 昇格後のプロセスが起動したとき、まだこちらが Mutex を握っていると
            // 「二重起動」と判定されて終了してしまうため、先に手放す。
            ReleaseInstanceMutex();

            try
            {
                var exePath = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exePath))
                {
                    var startInfo = new ProcessStartInfo
                    {
                        FileName = exePath,
                        UseShellExecute = true,
                        Verb = "runas"
                    };
                    Process.Start(startInfo);
                }
            }
            catch
            {
                // User cancelled UAC prompt - continue without admin.
            }

            Shutdown();
            return;
        }

        Wpf.Ui.Appearance.ApplicationThemeManager.Apply(Wpf.Ui.Appearance.ApplicationTheme.Dark);

        if (settings.UseSystemAccent)
        {
            Wpf.Ui.Appearance.ApplicationAccentColorManager.ApplySystemAccent();
        }
        else
        {
            try
            {
                var color = (Color)ColorConverter.ConvertFromString(settings.AccentColor);
                Wpf.Ui.Appearance.ApplicationAccentColorManager.Apply(color, Wpf.Ui.Appearance.ApplicationTheme.Dark);
            }
            catch
            {
                // Ignore invalid colors and keep default accent.
            }
        }

        GeneralSettingsViewModel.ApplyBackgroundColorStatic(settings.BackgroundColor);

        var processTracker = _serviceProvider.GetRequiredService<ProcessTracker>();
        processTracker.CleanupZombies();

        var mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
        mainWindow.Show();

        // Snapshot existing handles before startup launches, to detect new windows.
        var windowManager = _serviceProvider.GetRequiredService<WindowManager>();
        var preExistingWindows = new HashSet<IntPtr>(
            windowManager.EnumerateWindows(resolveIconAndElevation: false).Select(w => w.Handle));

        var (processConfigs, urlApps) = settingsManager.LaunchStartupApplications();

        var viewModel = _serviceProvider.GetRequiredService<MainViewModel>();
        var tabManager = _serviceProvider.GetRequiredService<TabManager>();

        foreach (var urlApp in urlApps)
        {
            var webTab = tabManager.AddWebTab(urlApp.Path, activate: false);
            webTab.IsLaunchedAtStartup = true;
        }

        if (urlApps.Count > 0 || processConfigs.Count > 0)
        {
            await viewModel.EmbedStartupProcessesAsync(
                processConfigs,
                urlApps,
                settingsManager.Settings,
                preExistingWindows);
            viewModel.ApplyStartupTabOrder(settingsManager.Settings.StartupApplications);
        }

        var windowHandle = new WindowInteropHelper(mainWindow).Handle;
        if (windowHandle != IntPtr.Zero)
        {
            NativeMethods.ForceForegroundWindow(windowHandle);
        }

        mainWindow.Activate();
        mainWindow.Focus();
    }

    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        try
        {
            if (Current?.MainWindow is MainWindow mainWindow)
                mainWindow.PerformSessionEndCleanup();
        }
        catch (Exception ex)
        {
            WriteErrorLog("SessionEnding", ex);
        }
    }

    private void OnDispatcherUnhandledException(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
    {
        WriteErrorLog("Dispatcher", e.Exception);
        e.Handled = true;
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        WriteErrorLog("UnobservedTask", e.Exception);
        e.SetObserved();
    }

    private static void WriteErrorLog(string source, Exception ex)
    {
        try
        {
            string dir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WindowzTabManager",
                "logs");
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.AppendAllText(
                System.IO.Path.Combine(dir, "error.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{source}] {ex}{Environment.NewLine}");
        }
        catch
        {
            // ログの失敗で処理を止めない
        }

        Debug.WriteLine($"[{source}] {ex}");
    }

    private void ReleaseInstanceMutex()
    {
        if (_instanceMutex == null)
            return;

        try
        {
            _instanceMutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // 別スレッドからの解放などで所有していない場合
        }

        _instanceMutex.Dispose();
        _instanceMutex = null;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ReleaseInstanceMutex();
        base.OnExit(e);
    }

    private static void ActivateExistingInstance()
    {
        var current = Process.GetCurrentProcess();
        foreach (var proc in Process.GetProcessesByName(current.ProcessName))
        {
            if (proc.Id == current.Id)
                continue;
            var hwnd = proc.MainWindowHandle;
            if (hwnd == IntPtr.Zero)
                continue;
            if (NativeMethods.IsIconic(hwnd))
                NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);
            NativeMethods.ForceForegroundWindow(hwnd);
            break;
        }
    }

    public static T GetService<T>() where T : class
    {
        var app = (App)Current;
        return app._serviceProvider.GetRequiredService<T>();
    }
}
