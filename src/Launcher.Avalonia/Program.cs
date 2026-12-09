using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform;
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
    internal static string Pipe => PipeName(WindowsIdentity.GetCurrent().User!.Value, Process.GetCurrentProcess().SessionId);
    private static string PipeName(string sid, int session) => IpcName + "." + sid + "." + session;
    internal static bool IdentityOk { get; private set; }
    internal static bool ShellMode => GeneralShellSetup.IsGeneralUser();
    private static void InitializeShellIdentity()
    {
        try
        {
            int hr = ProcessAppIdentity.Set(ShellProfile.AppId, id => id == ShellProfile.AppId);
            IdentityOk = hr >= 0 && ProcessAppIdentity.TryGet() == ShellProfile.AppId;
        }
        catch (Exception) { IdentityOk = false; }
    }

    [STAThread] public static void Main(string[] args)
    {
        if (args is ["--no-op"]) return;
        using var identity = WindowsIdentity.GetCurrent();
        string sid = identity.User!.Value;
        using var process = Process.GetCurrentProcess();
        int session = process.SessionId;
        string profile = ShellProfile.SettingsDirectory;
        string scope = ShellProfile.DirectScope(profile, sid);
        string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), profile);
        string pipe = PipeName(sid, session);
        string command = args.Length == 0 ? "--activate" : string.Join(' ', args);
        if (command != "--activate" && args is not [DirectShellProjection.RunVerb or DirectShellService.MeasurementVerb, _, _, _]
            and not [DirectShellProjection.Previous or DirectShellProjection.Next, _])
        {
            Environment.ExitCode = 2;
            return;
        }

        string instance = ShellProfile.IpcPrefix + ".Instance." + sid + "." + session;
        using var mutex = new Mutex(true, @"Local\" + instance, out bool owner);
        bool itemCommand = args is [DirectShellProjection.RunVerb, _, _, _];
        string? coldLaunchError = null;
        var request = Guid.NewGuid();
        if (!owner)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            var receipt = AppIpc.SendDirectAsync(pipe, request, command, timeout.Token).GetAwaiter().GetResult();
            Trace.WriteLine($"Direct command IPC receipt: {receipt}");
            if (receipt != DirectIpcReceipt.Unsubmitted || !TryAcquire(mutex))
            {
                Environment.ExitCode = receipt == DirectIpcReceipt.Accepted ? 0 : 1;
                if (itemCommand && receipt == DirectIpcReceipt.Rejected)
                    DirectLaunchFeedback.ShowColdError(DirectLaunchFeedback.Refused);
                return;
            }
            // No bytes were submitted. Only the next elected owner may handle this request.
        }
        try
        {
            InitializeShellIdentity();
            var store = new DirectJumpListStore(Path.Combine(directory, DirectJumpListStore.FileName));
            string appId = ShellProfile.AppId;
            var service = new ShellSession().CreateDirectService(scope, message => Trace.WriteLine(message));
            int activate = 0;
            var activation = new object();
            DirectEditorWindow? window = null;
            bool closing = false;
            void ReportLaunchError(string message)
            {
                lock (activation)
                {
                    if (closing) return;
                    if (window is not { } current)
                    {
                        coldLaunchError ??= message;
                        return;
                    }
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (closing) return;
                        current.ShowLaunchError(message);
                        if (current.WindowState == WindowState.Minimized) current.WindowState = WindowState.Normal;
                        current.Activate();
                    });
                }
            }

            void Activate()
            {
                lock (activation)
                {
                    if (closing) return;
                    Interlocked.Exchange(ref activate, 1);
                    if (window is { } current)
                        Dispatcher.UIThread.Post(() =>
                        {
                            // A post queued before Close can become obsolete before it runs.
                            if (closing) return;
                            if (current.WindowState == WindowState.Minimized) current.WindowState = WindowState.Normal;
                            current.Activate();
                        });
                }
            }

            var dispatcher = new DirectCommandDispatcher(service, ItemLauncher.Start, Activate, ReportLaunchError);
            if (service.IsCurrentMeasurementCommand(command)) Activate();
            var initial = command == "--activate" ? dispatcher.Accept(request, command) :
                ColdCommand.RunDirectAsync(command, request, dispatcher);
            if (initial is null)
            {
                if (itemCommand) coldLaunchError = DirectLaunchFeedback.Refused;
                Environment.ExitCode = 2;
                return;
            }

            AppIpc OpenIpc() => new(pipe, action => action(), _ =>
            {
                Activate();
            }, dispatcher.AcceptEnvelope);
            var ipc = OpenIpc();
            Task? pending = null;
            void BeginShutdown()
            {
                if (pending is not null) return;
                try { ipc.StopListening(); }
                finally
                {
                    lock (activation) closing = true;
                    pending = dispatcher.StopAccepting();
                    service.StopPublishing();
                }
            }

            try
            {
                var result = initial.GetAwaiter().GetResult();
                if (command != "--activate" && Volatile.Read(ref activate) == 0)
                {
                    ipc.DisposeAsync().AsTask().GetAwaiter().GetResult();
                    dispatcher.Drain().GetAwaiter().GetResult();
                    if (Volatile.Read(ref activate) != 0) ipc = OpenIpc();
                }
                if (Volatile.Read(ref activate) != 0)
                {
                    AppBuilder.Configure(() => new App(() =>
                    {
                        // General and Dev can change the same HKCU value, even across sessions.
                        string slotDirectory = Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                            "JumpListLauncher.Avalonia.SlotRegistry", sid);
                        var slots = new JumpListSlotSettings(new WindowsJumpListSlotRegistry(),
                            new(Path.Combine(slotDirectory, "slot-registry.json"), sid));
                        slots.MeasurementActive = () => service.ReadMeasurement().Session is not null;
                        var editor = new DirectEditorWindow(store, service, appId, scope, slots);
                        editor.Closed += (_, _) => BeginShutdown();
                        lock (activation)
                        {
                            window = editor;
                            if (coldLaunchError is { } message)
                            {
                                editor.ShowLaunchError(message);
                                coldLaunchError = null;
                            }
                        }
                        return editor;
                    })).UsePlatformDetect().StartWithClassicDesktopLifetime([]);
                }
                Trace.WriteLine($"Direct command owner result: {result}");
                Environment.ExitCode = result is DirectShellOutcome.Skipped or DirectShellOutcome.Launched
                    or DirectShellOutcome.Normal or DirectShellOutcome.Alternative ? 0 : 1;
            }
            finally
            {
                try { BeginShutdown(); }
                finally
                {
                    // Both waits are independent of the dispatcher after the UI loop ends.
                    try { ipc.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
                    finally { pending!.GetAwaiter().GetResult(); }
                }
            }
        }
        finally
        {
            mutex.ReleaseMutex();
            if (coldLaunchError is { } message) DirectLaunchFeedback.ShowColdError(message);
        }
    }
    private static bool TryAcquire(Mutex mutex)
    {
        try { return mutex.WaitOne(0); }
        catch (AbandonedMutexException) { return true; }
    }

}
public sealed class App : Application
{
    private readonly Func<Window>? createWindow;

    public App() { }
    internal App(Func<Window> createWindow) => this.createWindow = createWindow;

    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        // Avalonia の既定アイコンではなく、製品アイコンを全ウィンドウの既定にする。失敗しても起動は継続する。
        try
        {
            using var stream = AssetLoader.Open(new Uri("avares://Launcher.Avalonia/Assets/ProductIcon.ico"));
            var icon = new WindowIcon(stream);
            Styles.Add(new Style(x => x.OfType<Window>()) { Setters = { new Setter(Window.IconProperty, icon) } });
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            Trace.WriteLine($"Product window icon unavailable: {ex.Message}");
        }
    }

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
            desktop.MainWindow = createWindow?.Invoke();
        base.OnFrameworkInitializationCompleted();
    }
}
