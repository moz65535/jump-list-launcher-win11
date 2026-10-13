using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;

namespace Launcher;

public partial class App : Application
{
    private CommandPipeServer? server;
    private IpcLog? log;
    private bool stopping;
    private bool stopped;
    private int exitCode;

    protected override void OnStartup(StartupEventArgs e)
    {
        try
        {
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
            var shell = new ShellJumpList(this, log.Write);
            var jumpLists = new JumpListService(groups,
                new M2JumpTasksAdapter(new SampleJumpTasks(System.IO.Path.Combine(AppContext.BaseDirectory, "JumpCommand.exe"))),
                store, shell.Apply, log.Write);
            var window = new MainWindow(groups, jumpLists);
            MainWindow = window;
            window.Closing += WindowClosing;
            server = new CommandPipeServer(async (command, cancellation) =>
            {
                var received = Stopwatch.GetTimestamp();
                await Dispatcher.InvokeAsync(() =>
                {
                    cancellation.ThrowIfCancellationRequested();
                    log.Write($"IPC dispatcher_queue_ms={Stopwatch.GetElapsedTime(received).TotalMilliseconds:F3}");
                    var group = window.ChangeGroup(command, cancellation);
                    log.Write($"{(command == GroupCommand.Next ? "NEXT" : "PREVIOUS")} -> group {group}");
                }, DispatcherPriority.Normal, cancellation).Task.ConfigureAwait(false);
            }, log.Write);
            ObserveServer();
            try { jumpLists.Initialize(); }
            catch (Exception exception)
            {
                log.Write($"JumpList initialization failed; Shell state UNKNOWN: {exception}");
                window.StatusText.Text = $"JumpList登録に失敗しました: {exception.Message}";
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
        try { await server!.Completion; }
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
            if (server is not null) await server.DisposeAsync();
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
        base.OnExit(e);
    }
}
