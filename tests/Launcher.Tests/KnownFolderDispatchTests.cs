using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;

namespace Launcher.Tests;

[Collection("IPC")]
public sealed class KnownFolderDispatchTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(8);
    private static LauncherSettings Settings(TargetType type = TargetType.KnownFolder)
    {
        var basis = M2Settings.Create();
        return basis with { Items = [basis.Items[0] with
        {
            TargetType = type, Target = type == TargetType.KnownFolder ? "5E6C858F-0E22-4760-9AFE-EA3317B67173" : "shell:MyComputerFolder",
            Arguments = "", WorkingDirectory = null
        }] };
    }
    private static IpcRequest Request(string command = "RunItem") =>
        new(Guid.NewGuid(), command, command == "RunItem" ? M2Settings.ItemIds[0] : null);

    private static ItemLaunchService NativeService(TargetType type, Action<KnownFolderShell.ExecuteInfo> execute, int uiThread = 0)
        => type == TargetType.KnownFolder
            ? new(openKnownFolder: (id, token) =>
            {
                Assert.NotEqual(uiThread, Environment.CurrentManagedThreadId);
                KnownFolderShell.Open(id, token, execute);
            })
            : new(openShellItem: (name, token) =>
            {
                Assert.NotEqual(uiThread, Environment.CurrentManagedThreadId);
                KnownFolderShell.OpenShellItem(name, token, execute);
            });

    private sealed class UiThread : IAsyncDisposable
    {
        private readonly Thread thread;
        private readonly TaskCompletionSource<Dispatcher> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal UiThread()
        {
            thread = new Thread(() =>
            {
                ready.SetResult(Dispatcher.CurrentDispatcher);
                Dispatcher.Run();
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }
        internal Task<Dispatcher> Ready => ready.Task.WaitAsync(Deadline);
        public async ValueTask DisposeAsync()
        {
            var ui = await Ready;
            await ui.InvokeAsync(() => ui.BeginInvokeShutdown(DispatcherPriority.Send)).Task.WaitAsync(Deadline);
            Assert.True(thread.Join(Deadline), "Test Dispatcher did not stop.");
        }
    }

    private sealed class MemoryStore : ISettingsStore
    {
        internal LauncherSettings? Saved;
        public SettingsSaveResult Save(LauncherSettings settings) { Saved = settings; return new(true, []); }
        public SettingsLoadResult Load() => throw new NotSupportedException();
    }

    [Theory]
    [InlineData(TargetType.KnownFolder, false, false)] [InlineData(TargetType.KnownFolder, false, true)]
    [InlineData(TargetType.KnownFolder, true, false)] [InlineData(TargetType.KnownFolder, true, true)]
    [InlineData(TargetType.ShellItem, false, false)] [InlineData(TargetType.ShellItem, false, true)]
    [InlineData(TargetType.ShellItem, true, false)] [InlineData(TargetType.ShellItem, true, true)]
    public async Task DelayedNativeShellKeepsUiAndNavigationResponsiveAndRetainsRequestAcrossTimeout(TargetType type, bool timeout, bool fail)
    {
        await using var host = new UiThread();
        var ui = await host.Ready;
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var exited = new ManualResetEventSlim();
        var calls = 0;
        var nativeThread = 0;
        var uiThread = await ui.InvokeAsync(() => Environment.CurrentManagedThreadId).Task.WaitAsync(Deadline);
        var launch = NativeService(type, info =>
        {
            Interlocked.Increment(ref calls);
            nativeThread = Environment.CurrentManagedThreadId;
            Assert.NotEqual(uiThread, nativeThread);
            Assert.Equal(ApartmentState.STA, Thread.CurrentThread.GetApartmentState());
            Assert.NotEqual(IntPtr.Zero, info.IdList);
            started.Set();
            try
            {
                if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Shell test was not released.");
                if (fail) throw new Win32Exception(5);
            }
            finally { exited.Set(); }
        }, uiThread);
        var store = new MemoryStore();
        var applyCalls = 0;
        GroupController groups = null!;
        MainWindow window = null!;
        RunItemDispatch routes = null!;
        await ui.InvokeAsync(() =>
        {
            groups = new GroupController(Settings(type));
            var lists = new JumpListService(groups,
                new M2JumpTasksAdapter(new SampleJumpTasks(IpcIntegrationTests.Helper)), store,
                _ => { Assert.True(ui.CheckAccess()); applyCalls++; }, _ => { });
            window = new MainWindow(groups, lists);
            routes = new RunItemDispatch(ui, groups, launch);
        }).Task.WaitAsync(Deadline);
        var ipc = new IpcV2Dispatcher(async (request, token) =>
        {
            if (request.Command == "RunItem") return await routes.DispatchAsync(request, token).ConfigureAwait(false);
            await ui.InvokeAsync(() => window.ChangeGroup(request.Command == "NextGroup" ? GroupCommand.Next : GroupCommand.Previous, token),
                DispatcherPriority.Normal, token).Task.ConfigureAwait(false);
            return IpcReply.Accepted(request.RequestId);
        });
        using var responseDeadline = new CancellationTokenSource();
        var request = Request();
        var pending = ipc.DispatchAsync(request, responseDeadline.Token);
        Task? shutdown = null;
        try
        {
            Assert.True(started.Wait(Deadline), "Shell did not reach the controlled wait.");
            Assert.False(pending.IsCompleted); // No accepted before the Shell boundary returns.
            Assert.True(await ui.InvokeAsync(() => ui.CheckAccess()).Task.WaitAsync(Deadline));
            Assert.Equal("Busy", (await ipc.DispatchAsync(request, default).WaitAsync(Deadline)).Error!.Code);
            Assert.Equal("accepted", (await ipc.DispatchAsync(Request("NextGroup"), default).WaitAsync(Deadline)).Status);
            Assert.Equal(M2Settings.SecondGroupId, await ui.InvokeAsync(() => groups.ActiveGroupId).Task.WaitAsync(Deadline));
            Assert.Equal("accepted", (await ipc.DispatchAsync(Request("PreviousGroup"), default).WaitAsync(Deadline)).Status);
            Assert.Equal(M2Settings.FirstGroupId, await ui.InvokeAsync(() => groups.ActiveGroupId).Task.WaitAsync(Deadline));
            Assert.Equal(2, applyCalls);
            Assert.Equal(M2Settings.FirstGroupId, store.Saved!.ActiveGroupId);
            Assert.False(exited.IsSet);
            if (timeout)
            {
                // Signal the same cancellation used by the server's response deadline,
                // only after the native side effect has started; no fixed Sleep race.
                responseDeadline.Cancel();
                Assert.Equal("Timeout", (await pending.WaitAsync(Deadline)).Error!.Code);
                Assert.Equal("Busy", (await ipc.DispatchAsync(request, default).WaitAsync(Deadline)).Error!.Code);
                shutdown = routes.StopAsync();
                Assert.False(shutdown.IsCompleted);
                Assert.False(exited.IsSet); // Shutdown may not outlive native ownership.
                Assert.Equal("NotReady", (await routes.DispatchAsync(Request(), default)).Error!.Code);
                Assert.True(await ui.InvokeAsync(() => ui.CheckAccess()).Task.WaitAsync(Deadline));
            }
        }
        finally { release.Set(); }
        try
        {
            if (shutdown is not null) await shutdown.WaitAsync(Deadline);
            else Assert.Equal(fail ? "failed" : "accepted", (await pending.WaitAsync(Deadline)).Status);
            IpcReply cached;
            var elapsed = Stopwatch.StartNew();
            do
            {
                cached = await ipc.DispatchAsync(request, default).WaitAsync(Deadline);
                if (cached.Error?.Code != "Busy") break;
                Assert.True(elapsed.Elapsed < Deadline, "Late result was not cached.");
                await Task.Yield();
            } while (true);
            Assert.Equal(fail ? "failed" : "accepted", cached.Status);
            if (fail) Assert.Equal("AccessDenied", cached.Error!.Code);
            Assert.Equal(cached, await ipc.DispatchAsync(request, default).WaitAsync(Deadline));
            Assert.Equal("InvalidRequestId", (await ipc.DispatchAsync(request with { ItemId = Guid.NewGuid() }, default)).Error!.Code);
            Assert.Equal(1, calls);
            Assert.True(exited.IsSet);
            Assert.NotEqual(0, nativeThread);
        }
        finally
        {
            await routes.StopAsync().WaitAsync(Deadline);
            await ui.InvokeAsync(window.Close).Task.WaitAsync(Deadline);
        }
    }

    [Theory]
    [InlineData(TargetType.Executable)] [InlineData(TargetType.Shortcut)]
    [InlineData(TargetType.Uri)] [InlineData(TargetType.InternetShortcut)] [InlineData(TargetType.Folder)]
    public async Task ExistingTargetKindsKeepTheirUiThreadLaunchRoute(TargetType type)
    {
        await using var host = new UiThread();
        var ui = await host.Ready;
        var target = type switch
        {
            TargetType.Executable => IpcIntegrationTests.Helper,
            TargetType.Shortcut => Path.Combine(IpcIntegrationTests.Root, "artifacts", "test-data", "route-" + Guid.NewGuid() + ".lnk"),
            TargetType.InternetShortcut => Path.Combine(IpcIntegrationTests.Root, "artifacts", "test-data", "route-" + Guid.NewGuid() + ".url"),
            TargetType.Folder => IpcIntegrationTests.Root,
            _ => "https://example.com"
        };
        if (type is TargetType.Shortcut or TargetType.InternetShortcut) File.WriteAllText(target, "test boundary");
        var settings = Settings();
        settings = settings with { Items = [settings.Items[0] with { TargetType = type, Target = target }] };
        var starts = 0;
        var service = new ItemLaunchService(readShortcut: _ =>
        {
            Assert.True(ui.CheckAccess());
            return new ShellLinkTarget(IpcIntegrationTests.Helper, "", null, LaunchWindowState.Normal);
        }, start: _ => { Assert.True(ui.CheckAccess()); starts++; return type is TargetType.Executable or TargetType.Shortcut ? new Process() : null; });
        var routes = await ui.InvokeAsync(() => new RunItemDispatch(ui, new GroupController(settings), service)).Task.WaitAsync(Deadline);
        try
        {
            Assert.Equal("accepted", (await routes.DispatchAsync(Request(), default).WaitAsync(Deadline)).Status);
            Assert.Equal(1, starts);
        }
        finally
        {
            await routes.StopAsync().WaitAsync(Deadline);
            if (type is TargetType.Shortcut or TargetType.InternetShortcut) File.Delete(target);
        }
    }

    [Theory]
    [InlineData(TargetType.KnownFolder)] [InlineData(TargetType.ShellItem)]
    public async Task RealPipeDeadlineKeepsLaunchReservedWhileV1NavigationAndShutdownRemainResponsive(TargetType type)
    {
        await using var host = new UiThread();
        var ui = await host.Ready;
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var calls = 0;
        var launch = NativeService(type, _ =>
        {
            Interlocked.Increment(ref calls);
            started.Set();
            if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Pipe test Shell was not released.");
        });
        GroupController groups = null!;
        MainWindow window = null!;
        RunItemDispatch routes = null!;
        await ui.InvokeAsync(() =>
        {
            groups = new GroupController(Settings(type));
            var lists = new JumpListService(groups, new M2JumpTasksAdapter(new SampleJumpTasks(IpcIntegrationTests.Helper)),
                new MemoryStore(), _ => Assert.True(ui.CheckAccess()), _ => { });
            window = new MainWindow(groups, lists);
            routes = new RunItemDispatch(ui, groups, launch);
        }).Task.WaitAsync(Deadline);
        var ipc = new IpcV2Dispatcher(routes.DispatchAsync);
        var v2Name = "JumpListLauncher.r1-v2." + Guid.NewGuid();
        var v1Name = "JumpListLauncher.r1-v1." + Guid.NewGuid();
        var v2 = new IpcV2Server(ipc, _ => { }, v2Name,
            new IpcTimeouts { Response = TimeSpan.FromSeconds(2) }) { Ready = true };
        var v1 = new CommandPipeServer(async (command, token) =>
            await ui.InvokeAsync(() => window.ChangeGroup(command, token), DispatcherPriority.Normal, token).Task.ConfigureAwait(false),
            _ => { }, v1Name);
        var request = Request();
        async Task<JsonElement> ExchangeV2()
        {
            using var client = new NamedPipeClientStream(".", v2Name, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            using var deadline = new CancellationTokenSource(Deadline);
            await client.ConnectAsync(deadline.Token);
            await IpcV2Protocol.WriteAsync(client, IpcV2ProtocolTests.Hello(), deadline.Token);
            using var hello = await IpcV2Protocol.ReadAsync(client, new(), deadline.Token);
            await IpcV2Protocol.WriteAsync(client, IpcV2ProtocolTests.Request("RunItem", request.RequestId, new { itemId = request.ItemId }), deadline.Token);
            using var reply = await IpcV2Protocol.ReadAsync(client,
                new IpcTimeouts { Header = Deadline, Payload = Deadline }, deadline.Token);
            return reply.RootElement.Clone();
        }
        async Task Navigate(string command, Guid expected)
        {
            using var client = new NamedPipeClientStream(".", v1Name, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            using var deadline = new CancellationTokenSource(Deadline);
            await client.ConnectAsync(deadline.Token);
            client.ReadMode = PipeTransmissionMode.Message;
            await client.WriteAsync(Encoding.ASCII.GetBytes(command), deadline.Token);
            var reply = new byte[8];
            await client.ReadExactlyAsync(reply, deadline.Token);
            Assert.Equal("JLC1OKAY", Encoding.ASCII.GetString(reply));
            Assert.Equal(expected, await ui.InvokeAsync(() => groups.ActiveGroupId).Task.WaitAsync(Deadline));
        }
        var first = ExchangeV2();
        try
        {
            Assert.True(started.Wait(Deadline));
            Assert.True(await ui.InvokeAsync(() => ui.CheckAccess()).Task.WaitAsync(Deadline));
            await Navigate("JLC1NEXT", M2Settings.SecondGroupId);
            await Navigate("JLC1PREV", M2Settings.FirstGroupId);
            Assert.Equal("Timeout", (await first.WaitAsync(Deadline)).GetProperty("error").GetProperty("code").GetString());
            Assert.Equal("Busy", (await ExchangeV2()).GetProperty("error").GetProperty("code").GetString());
            await Task.WhenAll(v1.DisposeAsync().AsTask(), v2.DisposeAsync().AsTask()).WaitAsync(Deadline);
            var stopping = routes.StopAsync();
            Assert.False(stopping.IsCompleted); // Server stop must not end native ownership.
            Assert.True(await ui.InvokeAsync(() => ui.CheckAccess()).Task.WaitAsync(Deadline));
            Assert.Equal(1, calls);
            release.Set();
            await stopping.WaitAsync(Deadline);
            IpcReply cached;
            var elapsed = Stopwatch.StartNew();
            do
            {
                cached = await ipc.DispatchAsync(request, default);
                if (cached.Error?.Code != "Busy") break;
                Assert.True(elapsed.Elapsed < Deadline);
                await Task.Yield();
            } while (true);
            Assert.Equal("accepted", cached.Status);
            Assert.Equal(cached, await ipc.DispatchAsync(request, default));
            Assert.Equal(1, calls);
        }
        finally
        {
            release.Set();
            // Servers may already have been disposed above; only dispose unfinished ones.
            if (!v1.Completion.IsCompleted) await v1.DisposeAsync();
            if (!v2.Completion.IsCompleted) await v2.DisposeAsync();
            await routes.StopAsync().WaitAsync(Deadline);
            await ui.InvokeAsync(window.Close).Task.WaitAsync(Deadline);
        }
    }

    [Fact]
    public async Task CancelledQueuedRequestDoesNotStartShellAndShutdownSettles()
    {
        await using var host = new UiThread();
        var ui = await host.Ready;
        var service = new ItemLaunchService(openKnownFolder: (_, _) => throw new Xunit.Sdk.XunitException("Cancelled request started Shell."));
        var routes = await ui.InvokeAsync(() => new RunItemDispatch(ui, new GroupController(Settings()), service)).Task.WaitAsync(Deadline);
        var ipc = new IpcV2Dispatcher(routes.DispatchAsync);
        using var token = new CancellationTokenSource();
        token.Cancel();
        Assert.Equal("Timeout", (await ipc.DispatchAsync(Request(), token.Token).WaitAsync(Deadline)).Error!.Code);
        await routes.StopAsync().WaitAsync(Deadline);
    }
}
