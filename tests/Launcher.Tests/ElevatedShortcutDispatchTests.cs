using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Threading;

namespace Launcher.Tests;

[Collection("IPC")]
public sealed class ElevatedShortcutDispatchTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(8);
    private sealed class UiThread : IAsyncDisposable
    {
        private readonly TaskCompletionSource<Dispatcher> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Thread thread;
        internal UiThread()
        {
            thread = new Thread(() => { ready.SetResult(Dispatcher.CurrentDispatcher); Dispatcher.Run(); }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }
        internal Task<Dispatcher> Ready => ready.Task.WaitAsync(Deadline);
        public async ValueTask DisposeAsync()
        {
            var ui = await Ready;
            await ui.InvokeAsync(() => ui.BeginInvokeShutdown(DispatcherPriority.Send)).Task.WaitAsync(Deadline);
            Assert.True(thread.Join(Deadline));
        }
    }
    private sealed class MemoryStore : ISettingsStore
    {
        public SettingsSaveResult Save(LauncherSettings settings) => new(true, []);
        public SettingsLoadResult Load() => throw new NotSupportedException();
    }

    [Theory]
    [InlineData(false, 0)] [InlineData(false, 1223)] [InlineData(false, 5)]
    [InlineData(true, 0)] [InlineData(true, 1223)] [InlineData(true, 5)]
    public async Task RealLinkParsingAndControlledElevationKeepUiResponsiveAndCacheLateResult(bool timeout, int error)
    {
        await using var host = new UiThread();
        var ui = await host.Ready;
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var exited = new ManualResetEventSlim();
        var uiThread = await ui.InvokeAsync(() => Environment.CurrentManagedThreadId).Task.WaitAsync(Deadline);
        var calls = 0;
        var reads = 0;
        var readerThread = 0;
        var service = new ItemLaunchService(readShortcut: path =>
        {
            Assert.NotEqual(uiThread, Environment.CurrentManagedThreadId);
            Assert.Equal(ApartmentState.MTA, Thread.CurrentThread.GetApartmentState());
            readerThread = Environment.CurrentManagedThreadId;
            Interlocked.Increment(ref reads);
            // Real COM creation/read/release occurs in this worker; only record values leave it.
            return ShellLinkReader.Read(path);
        }, start: info =>
        {
            Assert.NotEqual(uiThread, Environment.CurrentManagedThreadId);
            Assert.Equal(readerThread, Environment.CurrentManagedThreadId);
            Assert.True(info.UseShellExecute);
            Assert.Equal("runas", info.Verb);
            Interlocked.Increment(ref calls);
            started.Set();
            try
            {
                if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Elevation test was not released.");
                if (error != 0) throw new Win32Exception(error);
                return null; // Simulated Shell acceptance without a process handle.
            }
            finally { exited.Set(); }
        });
        GroupController groups = null!;
        MainWindow window = null!;
        RunItemDispatch routes = null!;
        var applied = 0;
        await ui.InvokeAsync(() =>
        {
            groups = new GroupController(ElevatedShortcutLaunchTests.Settings());
            var lists = new JumpListService(groups,
                new M2JumpTasksAdapter(new SampleJumpTasks(IpcIntegrationTests.Helper)), new MemoryStore(),
                _ => { Assert.True(ui.CheckAccess()); applied++; }, _ => { });
            window = new MainWindow(groups, lists);
            routes = new RunItemDispatch(ui, groups, service);
        }).Task.WaitAsync(Deadline);
        var ipc = new IpcV2Dispatcher(async (request, token) =>
        {
            if (request.Command == "RunItem") return await routes.DispatchAsync(request, token).ConfigureAwait(false);
            await ui.InvokeAsync(() => window.ChangeGroup(request.Command == "NextGroup" ? GroupCommand.Next : GroupCommand.Previous, token),
                DispatcherPriority.Normal, token).Task.ConfigureAwait(false);
            return IpcReply.Accepted(request.RequestId);
        });
        using var responseDeadline = new CancellationTokenSource();
        var request = ElevatedShortcutLaunchTests.Request();
        var first = ipc.DispatchAsync(request, responseDeadline.Token);
        try
        {
            Assert.True(started.Wait(Deadline));
            Assert.False(first.IsCompleted);
            Assert.True(await ui.InvokeAsync(() => ui.CheckAccess()).Task.WaitAsync(Deadline));
            Assert.Equal("Busy", (await ipc.DispatchAsync(request, default)).Error!.Code);
            Assert.Equal("accepted", (await ipc.DispatchAsync(new(Guid.NewGuid(), "NextGroup", null), default).WaitAsync(Deadline)).Status);
            Assert.Equal(M2Settings.SecondGroupId, await ui.InvokeAsync(() => groups.ActiveGroupId).Task.WaitAsync(Deadline));
            Assert.Equal("accepted", (await ipc.DispatchAsync(new(Guid.NewGuid(), "PreviousGroup", null), default).WaitAsync(Deadline)).Status);
            Assert.Equal(M2Settings.FirstGroupId, await ui.InvokeAsync(() => groups.ActiveGroupId).Task.WaitAsync(Deadline));
            Assert.Equal(2, applied);
            if (timeout)
            {
                // Deterministically expire the server's response token after OS start begins.
                responseDeadline.Cancel();
                Assert.Equal("Timeout", (await first.WaitAsync(Deadline)).Error!.Code);
                Assert.Equal("Busy", (await ipc.DispatchAsync(request, default)).Error!.Code);
            }
            var stop = routes.StopAsync();
            Assert.False(stop.IsCompleted);
            Assert.False(exited.IsSet);
            Assert.Equal("NotReady", (await routes.DispatchAsync(ElevatedShortcutLaunchTests.Request(), default)).Error!.Code);
            Assert.True(await ui.InvokeAsync(() => ui.CheckAccess()).Task.WaitAsync(Deadline));
            release.Set();
            await stop.WaitAsync(Deadline);
            if (!timeout) Assert.Equal(error == 0 ? "accepted" : "failed", (await first.WaitAsync(Deadline)).Status);
            IpcReply cached;
            var elapsed = Stopwatch.StartNew();
            do
            {
                cached = await ipc.DispatchAsync(request, default);
                if (cached.Error?.Code != "Busy") break;
                Assert.True(elapsed.Elapsed < Deadline, "Late elevation result was not cached.");
                await Task.Yield();
            } while (true);
            Assert.Equal(error == 0 ? "accepted" : "failed", cached.Status);
            if (error != 0) Assert.Equal(error == 1223 ? "UacCancelled" : "AccessDenied", cached.Error!.Code);
            Assert.Equal(cached, await ipc.DispatchAsync(request, default));
            Assert.Equal("InvalidRequestId", (await ipc.DispatchAsync(request with { ItemId = Guid.NewGuid() }, default)).Error!.Code);
            Assert.Equal(1, calls);
            Assert.Equal(1, reads);
            Assert.True(exited.IsSet);
        }
        finally
        {
            release.Set();
            await routes.StopAsync().WaitAsync(Deadline);
            await ui.InvokeAsync(window.Close).Task.WaitAsync(Deadline);
        }
    }
}
