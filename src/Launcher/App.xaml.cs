using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;

namespace Launcher;

public partial class App : Application
{
    private CommandPipeServer? server;
    private IpcV2Server? v2Server;
    private SingleInstance? instance;
    private IpcLog? log;
    private RunItemDispatch? runItems;
    private bool stopping;
    private bool stopped;
    private int exitCode;

    protected override void OnStartup(StartupEventArgs e)
    {
        try
        {
            var background = e.Args.SequenceEqual(new[] { "--background" });
            if (e.Args.Length != 0 && !background) { Shutdown(1); return; }
            instance = new SingleInstance();
            if (!instance.OwnsInstance) { Shutdown(0); return; }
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
            var shell = new ShellJumpList(this, log.Write);
            var jumpLists = new JumpListService(groups,
                new M2JumpTasksAdapter(new SampleJumpTasks(System.IO.Path.Combine(AppContext.BaseDirectory, "JumpCommand.exe"))),
                store, shell.Apply, log.Write);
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
            server = new CommandPipeServer(ChangeGroup, log.Write);
            var dispatcher = new IpcV2Dispatcher(async (request, cancellation) =>
            {
                if (request.Command == "RunItem")
                    return await runItems.DispatchAsync(request, cancellation).ConfigureAwait(false);
                return await Dispatcher.InvokeAsync(async () =>
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (request.Command is not ("NextGroup" or "PreviousGroup"))
                        return IpcReply.Reject(request.RequestId, "UnsupportedCommand", "Command is not implemented.");
                    await ChangeGroup(request.Command == "NextGroup" ? GroupCommand.Next : GroupCommand.Previous, cancellation);
                    return IpcReply.Accepted(request.RequestId);
                }, DispatcherPriority.Normal, cancellation).Task.Unwrap().ConfigureAwait(false);
            }, log: log.Write);
            v2Server = new IpcV2Server(dispatcher, log.Write);
            ObserveServer();
            try { jumpLists.Initialize(); v2Server.Ready = true; log.Write("IPC v2 ready"); }
            catch (Exception exception)
            {
                log.Write($"JumpList initialization failed; Shell state UNKNOWN: {exception}");
                window.StatusText.Text = $"JumpList登録に失敗しました: {exception.Message}";
            }
            if (background)
            {
                window.WindowState = WindowState.Minimized;
                window.ShowActivated = false;
            }
            window.Show();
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

    private async void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (stopped) return;
        e.Cancel = true;
        if (stopping) return;
        stopping = true;
        try
        {
            try
            {
                await Task.WhenAll(server?.DisposeAsync().AsTask() ?? Task.CompletedTask,
                    v2Server?.DisposeAsync().AsTask() ?? Task.CompletedTask);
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
        log?.Dispose();
        instance?.Dispose();
        base.OnExit(e);
    }
}
