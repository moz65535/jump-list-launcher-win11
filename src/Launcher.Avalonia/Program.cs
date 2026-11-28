using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using System.Diagnostics;
using ShellInterop.Core;
using System.Security.Principal;
namespace Launcher.AvaloniaApp;
internal static class Program
{
    internal const string IpcName = ShellProfile.IpcPrefix + ".IPC";
    internal static string Pipe => IpcName + "." + WindowsIdentity.GetCurrent().User!.Value + "." + Process.GetCurrentProcess().SessionId;
#if LAUNCHER_DEVELOPMENT_VM || LAUNCHER_GENERAL
    internal static bool IdentityOk { get; private set; }
#endif
#if LAUNCHER_GENERAL_SHELL_TEST
    internal static GeneralFileIdentity? LaunchImage { get; private set; }
#endif
#if LAUNCHER_DEVELOPMENT_VM
    internal static bool ShellMode { get; private set; }
#elif LAUNCHER_GENERAL_SHELL_TEST
    internal static bool ShellMode => GeneralShellSetup.IsTestGuest();
#elif LAUNCHER_GENERAL
    internal static bool ShellMode => GeneralShellSetup.IsGeneralUser();
#else
    internal static bool ShellMode => false;
#endif
    private static void InitializeShellIdentity()
    {
#if LAUNCHER_DEVELOPMENT_VM || LAUNCHER_GENERAL
        try
        {
            int hr = ProcessAppIdentity.Set(ShellProfile.AppId, id => id == ShellProfile.AppId);
            IdentityOk = hr >= 0 && ProcessAppIdentity.TryGet() == ShellProfile.AppId;
        }
        catch (Exception) { IdentityOk = false; }
#endif
#if LAUNCHER_GENERAL_SHELL_TEST
        try { LaunchImage = GeneralShellSetup.ReadIdentity(Environment.ProcessPath ?? "", directory: false); }
        catch (Exception ex) when (GeneralShellSetup.IsReadFailure(ex)) { LaunchImage = null; }
#endif
    }

    [STAThread] public static void Main(string[] args)
    {
        if (args is ["--no-op"]) return;
#if LAUNCHER_DEVELOPMENT_VM
        ShellMode = ShellProfile.RequestsVmShell(args);
        if (ShellMode) args = [];
#endif
        string? command = ShellProfile.ParseCommand(args);
        if (command is null) { Environment.ExitCode = 2; return; }
        using var mutex = new Mutex(true, @"Local\" + ShellProfile.IpcPrefix + ".Instance." + WindowsIdentity.GetCurrent().User!.Value + "." + Process.GetCurrentProcess().SessionId, out bool owner);
        if (!owner)
        {
            try { using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2)); Environment.ExitCode = AppIpc.SendAsync(Pipe, command, timeout.Token).GetAwaiter().GetResult() ? 0 : 1; }
            catch (Exception e) when (e is IOException or OperationCanceledException or UnauthorizedAccessException) { Environment.ExitCode = 1; }
            return;
        }
        string? coldError = null;
        try
        {
            if (command == "activate")
            {
                // No resident Launcher: "--activate" starts the normal GUI exactly like a plain launch.
                InitializeShellIdentity();
                AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime([]);
            }
            else if (IpcCommand.TryParse(command, out var parsed) && parsed.Verb == "run-item" && parsed.ItemId is Guid itemId)
            {
                coldError = RunItemService.TryRun(itemId, new SettingsStore(SettingsStore.DefaultPath));
            }
            else if (IpcCommand.TryParse(command, out parsed) && parsed.Verb is "next" or "previous")
            {
                // No resident Launcher: this Owner applies the move and publishes it, without a window.
                InitializeShellIdentity();
                var outcome = ColdCommand.RunAsync(parsed.Verb, new SettingsStore(SettingsStore.DefaultPath), Pipe).GetAwaiter().GetResult();
                Environment.ExitCode = outcome.ExitCode;
                // An "activate" that arrived while this Owner was working still gets its window.
                if (outcome.ActivateRequested) AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime([]);
            }
            else Environment.ExitCode = 1;
        }
        finally { mutex.ReleaseMutex(); }
        if (coldError is not null)
        {
            RunItemService.ReportColdError(coldError);
            AppBuilder.Configure(() => new App(coldError)).UsePlatformDetect().StartWithClassicDesktopLifetime([]);
            Environment.ExitCode = 1;
        }
    }
}
public sealed class App : Application
{
    private readonly string? launchError;

    public App() { }
    internal App(string launchError) => this.launchError = launchError;

    public override void Initialize() => Styles.Add(new FluentTheme());

    internal static void ApplyTheme(LauncherTheme theme)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (Current is not { } app) return;
        app.RequestedThemeVariant = theme switch
        {
            LauncherTheme.Light => ThemeVariant.Light,
            LauncherTheme.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default
        };
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = launchError is null ? new MainWindow() : CreateLaunchErrorWindow(launchError);
        base.OnFrameworkInitializationCompleted();
    }

    private static Window CreateLaunchErrorWindow(string message)
    {
        var close = new Button { Content = "閉じる", IsCancel = true, IsDefault = true };
        var window = new Window
        {
            Title = "JumpList Launcher — 起動エラー",
            Width = 500,
            Height = 230,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = new DockPanel
            {
                Margin = new Thickness(16),
                Children =
                {
                    close,
                    new ScrollViewer { Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap } }
                }
            }
        };
        DockPanel.SetDock(close, Dock.Bottom);
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.Click += (_, _) => window.Close();
        return window;
    }
}
