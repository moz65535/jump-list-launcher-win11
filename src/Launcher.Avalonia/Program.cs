using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using System.Diagnostics;
using ShellInterop.Core;
using System.Security.Principal;
namespace Launcher.AvaloniaApp;
internal static class Program
{
#if LAUNCHER_UI_REVIEW
    private const string SlotReviewId = "APP-30-PROCESS-LIFECYCLE-FIX01";
#endif
    internal const string IpcName = ShellProfile.IpcPrefix + ".IPC";
    internal static string Pipe => PipeName(WindowsIdentity.GetCurrent().User!.Value, Process.GetCurrentProcess().SessionId);
    private static string PipeName(string sid, int session) => IpcName + "." + sid + "." + session;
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
        using var identity = WindowsIdentity.GetCurrent();
        string sid = identity.User!.Value;
        using var process = Process.GetCurrentProcess();
        int session = process.SessionId;
#if LAUNCHER_UI_REVIEW
        const bool review = true;
        string profile = "JumpListLauncher.Avalonia." + SlotReviewId;
        if (args is not ([] or ["--ui-review"] or ["--activate"])) { Environment.ExitCode = 2; return; }
#else
        const bool review = false;
        string profile = ShellProfile.SettingsDirectory;
#endif
        string scope = ShellProfile.DirectScope(profile, sid);
        string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), profile);
        string pipe = PipeName(sid, session);
#if LAUNCHER_UI_REVIEW
        pipe += "." + SlotReviewId;
#endif
        string command = args.Length == 0 || review ? "--activate" : string.Join(' ', args);
        if (command != "--activate" && args is not [DirectShellProjection.RunVerb or DirectShellService.MeasurementVerb, _, _, _]
            and not [DirectShellProjection.Previous or DirectShellProjection.Next, _])
        {
            Environment.ExitCode = 2;
            return;
        }

#if LAUNCHER_GENERAL_SHELL_TEST
        var shellSession = new ShellSession();
        bool TestStartAllowed()
        {
            try { shellSession.CheckTestStartup(); return true; }
            catch (Exception ex)
            {
                Trace.WriteLine($"GeneralShellTest startup refused: {ex.GetType().Name}");
                return false;
            }
        }

        try
        {
            if (!GeneralShellSetup.IsTestGuest()) { Environment.ExitCode = 1; return; }
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"GeneralShellTest environment refused: {ex.GetType().Name}");
            Environment.ExitCode = 1;
            return;
        }
        InitializeShellIdentity();
        if (!TestStartAllowed()) { Environment.ExitCode = 1; return; }
#endif

        string instance = ShellProfile.IpcPrefix + ".Instance." + sid + "." + session;
#if LAUNCHER_UI_REVIEW
        instance += "." + SlotReviewId;
#endif
        using var mutex = new Mutex(true, @"Local\" + instance, out bool owner);
        bool itemCommand = args is [DirectShellProjection.RunVerb, _, _, _];
        string? coldLaunchError = null;
        var request = Guid.NewGuid();
        if (!owner)
        {
#if LAUNCHER_GENERAL_SHELL_TEST
            if (!TestStartAllowed()) { Environment.ExitCode = 1; return; }
#endif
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
#if LAUNCHER_GENERAL_SHELL_TEST
            if (!TestStartAllowed()) { Environment.ExitCode = 1; return; }
#else
            InitializeShellIdentity();
#endif
            var store = new DirectJumpListStore(Path.Combine(directory, DirectJumpListStore.FileName));
            string appId = ShellProfile.AppId ?? ShellProfile.IpcPrefix;
#if LAUNCHER_GENERAL_SHELL_TEST
            var service = shellSession.CreateDirectService(scope, message => Trace.WriteLine(message));
#elif LAUNCHER_GENERAL
            var service = new ShellSession().CreateDirectService(scope, message => Trace.WriteLine(message));
#elif LAUNCHER_DEVELOPMENT_VM
            var service = new ShellSession().CreateDirectService(store, scope, message => Trace.WriteLine(message));
#elif LAUNCHER_UI_REVIEW
            var reviewGate = new object();
            var service = new DirectShellService(store, Path.Combine(directory, "shell", "direct-publication.json"),
                appId, Environment.ProcessPath!, scope, (plan, record, _) =>
                {
                    record(plan);
                    return new(DirectShellOutcome.Normal, DirectShellProjection.Describe(plan.Normal), BeginListSlots: 10);
                }, action => { lock (reviewGate) return action(); });
#else
            var service = CreateDisabledService(store, directory, appId, scope);
#endif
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

#if LAUNCHER_GENERAL_SHELL_TEST
            var dispatcher = new DirectCommandDispatcher(service, item =>
            {
                shellSession.CheckTestStartup();
                ItemLauncher.Start(item);
            }, Activate, ReportLaunchError);
#else
            var dispatcher = new DirectCommandDispatcher(service, review ? _ => throw new InvalidOperationException() : ItemLauncher.Start, Activate, ReportLaunchError);
#endif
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
#if LAUNCHER_GENERAL_SHELL_TEST
                if (!TestStartAllowed()) return;
#endif
                Activate();
            }, envelope =>
#if LAUNCHER_GENERAL_SHELL_TEST
                TestStartAllowed() &&
#endif
                (!review || (DirectCommandDispatcher.TryReadEnvelope(envelope, out _, out var verb) && verb == "--activate")) &&
                dispatcher.AcceptEnvelope(envelope));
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
                        JumpListSlotSettings? slots = null;
                        Action<int>? selectSlotScenario = null;
#if LAUNCHER_UI_REVIEW
                        var fakeRegistry = new ReviewJumpListSlotRegistry(Path.Combine(directory, "fake-slot-user.dword"));
                        slots = new(fakeRegistry, new(Path.Combine(directory, "slot-registry.json"), sid));
                        selectSlotScenario = scenario => fakeRegistry.Scenario = scenario;
#elif (LAUNCHER_GENERAL && !LAUNCHER_GENERAL_SHELL_TEST) || LAUNCHER_DEVELOPMENT_VM
                        // General and Dev can change the same HKCU value, even across sessions.
                        string slotDirectory = Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                            "JumpListLauncher.Avalonia.SlotRegistry", sid);
                        slots = new(new WindowsJumpListSlotRegistry(),
                            new(Path.Combine(slotDirectory, "slot-registry.json"), sid));
#endif
#if LAUNCHER_UI_REVIEW || (LAUNCHER_GENERAL && !LAUNCHER_GENERAL_SHELL_TEST)
                        slots!.MeasurementActive = () => service.ReadMeasurement().Session is not null;
#elif LAUNCHER_DEVELOPMENT_VM
                        string generalProfile = "JumpListLauncher.Avalonia.General";
                        string generalState = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                            generalProfile, "shell", "direct-publication.json");
                        slots!.MeasurementActive = () => DirectShellService.HasPersistedMeasurement(generalState);
#endif
                        var editor = new DirectEditorWindow(store, service, appId, scope, review, slots, selectSlotScenario,
                            arguments => dispatcher.Accept(Guid.NewGuid(), arguments));
#if LAUNCHER_GENERAL_SHELL_TEST
                        editor.RequireTestEligibility = shellSession.CheckTestStartup;
#endif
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

    private static DirectShellService CreateDisabledService(DirectJumpListStore store, string directory,
        string appId, string scope) => new(store, Path.Combine(directory, "shell", "direct-publication.json"),
            appId, Environment.ProcessPath!, scope, (_, _, _) => new(DirectShellOutcome.Skipped),
            action => action(), simulated: false);
}
public sealed class App : Application
{
    private readonly Func<Window>? createWindow;

    public App() { }
    internal App(Func<Window> createWindow) => this.createWindow = createWindow;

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
            desktop.MainWindow = createWindow?.Invoke();
        base.OnFrameworkInitializationCompleted();
    }
}
