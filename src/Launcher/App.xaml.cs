using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;

namespace Launcher;

public partial class App : Application
{
#if !JLL_DEV_NAV_ASM
    private CommandPipeServer? server;
    private IpcV2Server? v2Server;
#endif
    private SingleInstance? instance;
    private IpcLog? log;
    private RunItemDispatch? runItems;
#if JLL_DEV_NAV_ASM
    private DevNavigationReceiver? navigationReceiver;
    private readonly DevNavWarmup navigationWarmup = new();
#endif
    private bool stopping;
    private bool stopped;
    private int exitCode;

    protected override async void OnStartup(StartupEventArgs e)
    {
        try
        {
#if JLL_DEV_NAV_ASM
            var startup = DevDirectCommand.Parse(e.Args);
            if (startup.Kind == DevStartupKind.Invalid) { Shutdown(1); return; }
            if (startup.Kind == DevStartupKind.Command)
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                // Client has no owner state, settings, Shell, AUMID, log or window.
                try
                {
                    var result = await DevDirectClient.ExecuteAsync(startup.Command!, Environment.ProcessPath!,
                        DevNavigationReceiver.ClassName(AppIdentity.TestScope is { } commandScope ? Guid.ParseExact(commandScope, "N") : null));
                    Shutdown(result);
                }
                catch { Shutdown(74); }
                return;
            }
#endif
            if (e.Args.SequenceEqual(new[] { "--channel-info" }))
            {
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { AppIdentity.Channel, AppIdentity.DisplayName,
                    AppIdentity.Id, AppIdentity.Prefix, AppIdentity.ExecutableName, AppIdentity.DataDirectory,
                    AppIdentity.DevRegistrationFile, AppIdentity.ShortcutName, AppIdentity.TestScope,
#if JLL_DEV_NAV_ASM
                    Transport = "DevWindowMessages/1",
                    Mutex = AppIdentity.InstanceName(AppSessionIdentity.Sid, AppSessionIdentity.Session) }));
#else
                    V1Pipe = IpcProtocol.PipeName, V2Pipe = IpcV2Protocol.PipeName,
                    Mutex = IpcV2Protocol.InstanceName(IpcV2Protocol.CurrentSid, IpcV2Protocol.CurrentSession) }));
#endif
                Shutdown(0); return;
            }
            var clearDev = e.Args.SequenceEqual(new[] { "--clear-dev-jumplist" });
            if (clearDev)
            {
                if (!AppIdentity.IsDev || AppIdentity.TestScope is not null) { Shutdown(1); return; }
                instance = new SingleInstance();
                if (!instance.OwnsInstance) { Shutdown(1); return; }
                AppIdentity.SetCurrentProcess(_ => { });
                base.OnStartup(e);
                new ShellJumpList(this, _ => { }).Apply([]);
                Shutdown(0); return;
            }
            var background = e.Args.SequenceEqual(new[] { "--background" });
            if (e.Args.Length != 0 && !background) { Shutdown(1); return; }
            instance = new SingleInstance();
            if (!instance.OwnsInstance)
            {
                await InstanceActivation.NotifyAsync();
                Shutdown(0); return;
            }
#if JLL_DEV_NAV_ASM
            // Owner only. Explorer-launched command clients never depend on this selector.
            var transportOverride = Environment.GetEnvironmentVariable(DevTaskTargets.SelectorVariable);
#endif
            log = new IpcLog();
            AppIdentity.SetCurrentProcess(log.Write);
            base.OnStartup(e);
            var store = new JsonSettingsStore(AppDataPaths.DirectoryPath, log.Write);
            var loaded = store.LoadOrMigrate();
            // Never manufacture defaults over corrupt, future, inaccessible or unmigratable data.
            if (!loaded.Success)
                throw new InvalidOperationException($"Settings {loaded.Status}: " +
                    string.Join("; ", loaded.Errors.Select(error => $"{error.Path}: {error.Message}")));
            var groups = new GroupController(loaded.Settings!);
            var itemLaunches = new ItemLaunchService(log: log.Write);
            runItems = new RunItemDispatch(Dispatcher, groups, itemLaunches);
            var shellEnabled = AppIdentity.ShellEnabled;
            if (!shellEnabled) log.Write("Shell registration disabled (Dev opt-in or isolated test scope)");
            var shell = shellEnabled ? new ShellJumpList(this, log.Write) : null;
#if JLL_DEV_NAV_ASM
            var jumpLists = new JumpListService(groups, settings => new M2JumpTasksAdapter(
                new SampleJumpTasks(System.IO.Path.Combine(AppContext.BaseDirectory, "JumpRunAsm.exe"), log.Write,
                    DevTaskTargets.Create(DevTaskTargets.ResolveMode(transportOverride,
                        settings.AppSettings.DevJumpListTransport), Environment.ProcessPath))),
                store, tasks => { if (shell is not null) shell.Apply(tasks); }, log.Write)
            { ShellPublicationEnabled = shellEnabled };
#else
            var jumpLists = new JumpListService(groups,
                new M2JumpTasksAdapter(new SampleJumpTasks(System.IO.Path.Combine(AppContext.BaseDirectory, "JumpCommand.exe"), log.Write)),
                store, tasks => { if (shell is not null) shell.Apply(tasks); }, log.Write)
            { ShellPublicationEnabled = shellEnabled };
#endif
            var window = new MainWindow(groups, jumpLists);
            MainWindow = window;
            window.Closing += WindowClosing;
            async Task ChangeGroup(GroupCommand command, CancellationToken cancellation)
            {
                var received = Stopwatch.GetTimestamp();
                await Dispatcher.InvokeAsync(() =>
                {
                    cancellation.ThrowIfCancellationRequested();
                    log.Write($"IPC dispatcher_queue_ms={Stopwatch.GetElapsedTime(received).TotalMilliseconds:F3}");
                    var group = window.ChangeGroup(command, cancellation);
                    log.Write($"{(command == GroupCommand.Next ? "NEXT" : "PREVIOUS")} -> group {group}");
                }, DispatcherPriority.Normal, cancellation).Task.ConfigureAwait(false);
            }
#if !JLL_DEV_NAV_ASM
            server = new CommandPipeServer(ChangeGroup, log.Write);
            var dispatcher = new IpcV2Dispatcher(async (request, cancellation) =>
            {
                if (request.Command == "RunItem")
                    return await runItems.DispatchAsync(request, cancellation).ConfigureAwait(false);
                return await Dispatcher.InvokeAsync(async () =>
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (request.Command == "Activate")
                    {
                        window.Show();
                        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                        window.Activate();
                        log.Write("Instance activated");
                        return IpcReply.Accepted(request.RequestId);
                    }
                    if (request.Command is not ("NextGroup" or "PreviousGroup"))
                        return IpcReply.Reject(request.RequestId, "UnsupportedCommand", "Command is not implemented.");
                    await ChangeGroup(request.Command == "NextGroup" ? GroupCommand.Next : GroupCommand.Previous, cancellation);
                    return IpcReply.Accepted(request.RequestId);
                }, DispatcherPriority.Normal, cancellation).Task.Unwrap().ConfigureAwait(false);
            }, log: log.Write);
            v2Server = new IpcV2Server(dispatcher, log.Write);
            ObserveServer();
#endif
            try
            {
                jumpLists.Initialize();
#if !JLL_DEV_NAV_ASM
                v2Server.Ready = true; log.Write("IPC v2 ready");
#endif
            }
            catch (Exception exception)
            {
                log.Write($"JumpList initialization failed; Shell state UNKNOWN: {exception}");
                window.StatusText.Text = $"JumpList登録に失敗しました: {exception.Message}";
            }
#if JLL_DEV_NAV_ASM
            navigationReceiver = DevNavigationReceiver.TryCreate(Dispatcher,
                ChangeGroup, log.Write,
                AppIdentity.TestScope is { } scope ? Guid.ParseExact(scope, "N") : null,
                async (id, token) =>
                {
                    var result = await runItems.DispatchAsync(new IpcRequest(Guid.NewGuid(), "RunItem", id), token);
                    log.Write($"RunItem {id:N}: {result.Status} {result.Error?.Code} {result.Error?.Message}");
                }, () =>
                {
                    window.Show();
                    if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                    window.Activate(); // Respect Windows foreground restrictions.
                    log.Write("Instance activation requested (Dev window message)");
                });
#endif
            if (background)
            {
                window.WindowState = WindowState.Minimized;
                window.ShowActivated = false;
            }
            window.Show();
#if JLL_DEV_NAV_ASM
            _ = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                if (DevTaskTargets.ResolveMode(transportOverride, groups.Settings.AppSettings.DevJumpListTransport) == DevLinkMode.Masm && !stopping && !Dispatcher.HasShutdownStarted)
                    _ = navigationWarmup.StartOnce(AppContext.BaseDirectory, log.Write);
            }));
#endif
        }
        catch (Exception exception)
        {
            exitCode = 1;
            Trace.TraceError($"IPC startup failed: {exception}");
            log?.Write($"IPC startup failed: {exception}");
            if (MainWindow is MainWindow window)
            {
                window.StatusText.Text = $"開始に失敗しました: {exception.Message}";
                window.Show();
            }
            else Shutdown(exitCode);
        }
    }

#if !JLL_DEV_NAV_ASM
    private async void ObserveServer()
    {
        try
        {
            var completed = await Task.WhenAny(server!.Completion, v2Server!.Completion);
            await completed;
        }
        catch (Exception exception)
        {
            exitCode = 1;
            Trace.TraceError($"IPC server failed: {exception}");
            log?.Write($"IPC server failed: {exception}");
            MainWindow.Close();
        }
    }

#endif
    private async void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (stopped) return;
        e.Cancel = true;
        if (stopping) return;
        // Ask before stopping IPC/workers; Cancel must leave the running app intact.
        if (sender is MainWindow window && !window.ConfirmClose()) return;
        stopping = true;
#if JLL_DEV_NAV_ASM
        navigationReceiver?.Dispose();
#endif
        try
        {
            try
            {
#if !JLL_DEV_NAV_ASM
                await Task.WhenAll(server?.DisposeAsync().AsTask() ?? Task.CompletedTask,
                    v2Server?.DisposeAsync().AsTask() ?? Task.CompletedTask);
#else
                await Task.CompletedTask;
#endif
            }
            finally
            {
                // A response timeout/server stop can precede native completion.
                // Keep the process alive until the owned launch workers release resources.
                if (runItems is not null) await runItems.StopAsync();
            }
        }
        catch (Exception exception)
        {
            exitCode = 1;
            Trace.TraceError($"IPC shutdown failed: {exception}");
            log?.Write($"IPC shutdown failed: {exception}");
        }
        finally
        {
            stopped = true;
            Shutdown(exitCode);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
#if JLL_DEV_NAV_ASM
        navigationReceiver?.Dispose();
#endif
        log?.Dispose();
        instance?.Dispose();
        base.OnExit(e);
    }
}
