using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using System.Diagnostics;
using ShellInterop.Core;
using System.Security.Principal;
namespace Launcher.AvaloniaApp;
internal static class Program
{
    internal const string IpcName = "Moz.JumpListLauncher.Avalonia.App02.IPC";
    internal static string Pipe => IpcName + "." + WindowsIdentity.GetCurrent().User!.Value + "." + Process.GetCurrentProcess().SessionId;
    internal static bool ShellMode { get; private set; }
    internal static bool IdentityOk { get; private set; }
    internal static string IdentityStatus { get; private set; } = "未設定";
    [STAThread] public static void Main(string[] args)
    {
        try
        {
            int hr = ProcessAppIdentity.Set(ShellUpdates.AppId, id => id == ShellUpdates.AppId);
            IdentityOk = hr >= 0 && ProcessAppIdentity.TryGet() == ShellUpdates.AppId;
            IdentityStatus = $"HRESULT=0x{unchecked((uint)hr):X8}, 一致={IdentityOk}";
        }
        catch (Exception ex) { IdentityStatus = ex.GetType().Name + ": " + ex.Message; }
        ShellMode = args is ["--shell-vm"];
        if (ShellMode) args = [];
        string? command = args.Length == 0 ? "activate" : args is ["--activate"] ? "activate" : args is ["--next"] ? "next" : args is ["--previous"] ? "previous" :
            args is ["--run-item", var value] && Guid.TryParseExact(value, "N", out var id) && id != Guid.Empty ? "run-item " + id.ToString("N") : null;
        if (command is null) { Environment.ExitCode = 2; return; }
        using var mutex = new Mutex(true, @"Local\Moz.JumpListLauncher.Avalonia.App02.Instance." + WindowsIdentity.GetCurrent().User!.Value + "." + Process.GetCurrentProcess().SessionId, out bool owner);
        if (!owner)
        {
            try { using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2)); Environment.ExitCode = AppIpc.SendAsync(Pipe, command, timeout.Token).GetAwaiter().GetResult() ? 0 : 1; }
            catch (Exception e) when (e is IOException or OperationCanceledException or UnauthorizedAccessException) { Environment.ExitCode = 1; }
            return;
        }
        try
        {
            if (args.Length == 0) AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
            else if (IpcCommand.TryParse(command, out var parsed) && parsed.Verb == "run-item" && parsed.ItemId is Guid itemId)
            {
                var failure = RunItemService.TryRun(itemId, new SettingsStore(SettingsStore.DefaultPath));
                if (failure is not null) { RunItemService.ReportColdError(failure); Environment.ExitCode = 1; }
            }
            else Environment.ExitCode = 1;
        }
        finally { mutex.ReleaseMutex(); }
    }
}
public sealed class App : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.MainWindow = new MainWindow();
        base.OnFrameworkInitializationCompleted();
    }
}
