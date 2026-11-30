using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Security.AccessControl;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Launcher.Tests;

[Collection("IPC")]
public sealed class IpcV2IntegrationTests
{
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr handle);
    private static string Data() => IpcIntegrationTests.ChannelData(Path.Combine(IpcIntegrationTests.Root, "artifacts", "test-data", "v2-" + Guid.NewGuid().ToString("N")));
    private static NamedPipeClientStream Client(string name) => new(".", name, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
    private static async Task<JsonDocument> Exchange(string name, object request)
    {
        using var client = Client(name);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        await client.ConnectAsync(deadline.Token);
        await IpcV2Protocol.WriteAsync(client, IpcV2ProtocolTests.Hello(), deadline.Token);
        using var hello = await IpcV2Protocol.ReadAsync(client, new(), deadline.Token);
        Assert.Equal("helloResponse", hello.RootElement.GetProperty("type").GetString());
        await IpcV2Protocol.WriteAsync(client, request, deadline.Token);
        return await IpcV2Protocol.ReadAsync(client, new(), deadline.Token);
    }
    [Fact]
    public async Task NativeV2ClientNegotiatesAndChangesGroupsWithoutUsingV1()
    {
        var groups = new GroupController();
        var logs = new ConcurrentQueue<string>();
        var dispatcher = new IpcV2Dispatcher((request, _) =>
        {
            groups.ChangeGroup(request.Command == "NextGroup" ? GroupCommand.Next : GroupCommand.Previous);
            return Task.FromResult(IpcReply.Accepted(request.RequestId));
        });
        await using var server = new IpcV2Server(dispatcher, logs.Enqueue) { Ready = true };
        Assert.Equal(0, await IpcIntegrationTests.InvokeHelper("--next", useV2: true));
        Assert.Equal(1, groups.CurrentGroup);
        Assert.Equal(0, await IpcIntegrationTests.InvokeHelper("--prev", useV2: true));
        Assert.Equal(0, groups.CurrentGroup);
        Assert.Contains(logs, line => line.Contains("command=NextGroup") && line.Contains("status=accepted"));
    }
    [Fact]
    public async Task RepeatedRequestIsNotRepeatedAndSecondBusinessFrameIsIgnored()
    {
        var name = "JumpListLauncher.v2-test." + Guid.NewGuid();
        var calls = 0;
        await using var server = new IpcV2Server(new((request, _) => { calls++; return Task.FromResult(IpcReply.Accepted(request.RequestId)); }), _ => { }, name) { Ready = true };
        var id = Guid.NewGuid();
        using (var first = await Exchange(name, IpcV2ProtocolTests.Request(id: id))) Assert.Equal("accepted", first.RootElement.GetProperty("status").GetString());
        using (var second = await Exchange(name, IpcV2ProtocolTests.Request(id: id))) Assert.Equal("accepted", second.RootElement.GetProperty("status").GetString());
        Assert.Equal(1, calls);
        using var client = Client(name);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await client.ConnectAsync(deadline.Token);
        await IpcV2Protocol.WriteAsync(client, IpcV2ProtocolTests.Hello(), deadline.Token);
        using var hello = await IpcV2Protocol.ReadAsync(client, new(), deadline.Token);
        await IpcV2Protocol.WriteAsync(client, IpcV2ProtocolTests.Request(), deadline.Token);
        using var reply = await IpcV2Protocol.ReadAsync(client, new(), deadline.Token);
        try { await IpcV2Protocol.WriteAsync(client, IpcV2ProtocolTests.Request(), deadline.Token); Assert.Equal(0, await client.ReadAsync(new byte[1], deadline.Token)); }
        catch (IOException) { }
        Assert.Equal(2, calls);
    }
    [Theory]
    [InlineData("beforeHello")]
    [InlineData("doubleHello")]
    public async Task InvalidHandshakeOrderIsRejected(string kind)
    {
        var name = "JumpListLauncher.v2-test." + Guid.NewGuid();
        var calls = 0;
        await using var server = new IpcV2Server(new((request, _) => { calls++; return Task.FromResult(IpcReply.Accepted(request.RequestId)); }), _ => { }, name) { Ready = true };
        using var client = Client(name);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await client.ConnectAsync(deadline.Token);
        await IpcV2Protocol.WriteAsync(client, kind == "beforeHello" ? IpcV2ProtocolTests.Request() : IpcV2ProtocolTests.Hello(), deadline.Token);
        using var first = await IpcV2Protocol.ReadAsync(client, new(), deadline.Token);
        if (kind == "doubleHello")
        {
            await IpcV2Protocol.WriteAsync(client, IpcV2ProtocolTests.Hello(), deadline.Token);
            using var rejected = await IpcV2Protocol.ReadAsync(client, new(), deadline.Token);
            Assert.Equal("ProtocolViolation", rejected.RootElement.GetProperty("error").GetProperty("code").GetString());
        }
        else Assert.Equal("ProtocolViolation", first.RootElement.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(0, calls);
    }
    [Fact]
    public async Task NotReadyIsExplicitAndDoesNotEnterDedupCache()
    {
        var name = "JumpListLauncher.v2-test." + Guid.NewGuid();
        var calls = 0;
        await using var server = new IpcV2Server(new((request, _) => { calls++; return Task.FromResult(IpcReply.Accepted(request.RequestId)); }), _ => { }, name);
        var id = Guid.NewGuid();
        using (var reply = await Exchange(name, IpcV2ProtocolTests.Request(id: id)))
            Assert.Equal("NotReady", reply.RootElement.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(0, calls);
        server.Ready = true;
        using var accepted = await Exchange(name, IpcV2ProtocolTests.Request(id: id));
        Assert.Equal(1, calls);
    }
    [Fact]
    public async Task StopCancelsReadAndAllowsSameEndpointToRestart()
    {
        var name = "JumpListLauncher.v2-test." + Guid.NewGuid();
        var dispatcher = new IpcV2Dispatcher((request, _) => Task.FromResult(IpcReply.Accepted(request.RequestId)));
        var server = new IpcV2Server(dispatcher, _ => { }, name);
        using (var client = Client(name))
        {
            await client.ConnectAsync(1000);
            await server.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        }
        await using var restarted = new IpcV2Server(dispatcher, _ => { }, name) { Ready = true };
        using var reply = await Exchange(name, IpcV2ProtocolTests.Request());
        Assert.Equal("accepted", reply.RootElement.GetProperty("status").GetString());
    }
    [Theory]
    [InlineData("helloId")]
    [InlineData("version")]
    [InlineData("responseId")]
    [InlineData("lostResponse")]
    public async Task NativeClientNeverFallsBackOrResendsAfterNegotiationOrResponseFailure(string kind)
    {
        using var server = CommandPipeServer.CreateSecuredPipe(IpcV2Protocol.PipeName, PipeTransmissionMode.Byte);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var legacyCalls = 0;
        await using var legacy = new CommandPipeServer((_, _) => { legacyCalls++; return Task.CompletedTask; }, _ => { });
        var helper = IpcIntegrationTests.InvokeHelper("--next", useV2: true);
        await server.WaitForConnectionAsync(timeout.Token);
        using var hello = await IpcV2Protocol.ReadAsync(server, new(), timeout.Token);
        var helloId = hello.RootElement.GetProperty("requestId").GetGuid();
        var response = new { type = "helloResponse", requestId = kind == "helloId" ? Guid.NewGuid() : helloId,
            selectedVersion = new { major = kind == "version" ? 3 : 2, minor = 0 }, server = "Launcher" };
        // Fragmented server writes also exercise the native exact-read loop.
        foreach (var b in IpcV2Protocol.Frame(response)) await server.WriteAsync(new[] { b }, timeout.Token);
        if (kind is "responseId" or "lostResponse")
        {
            using var request = await IpcV2Protocol.ReadAsync(server, new(), timeout.Token);
            if (kind == "lostResponse") server.Disconnect();
            else await IpcV2Protocol.WriteAsync(server, IpcReply.Accepted(Guid.NewGuid()), timeout.Token);
        }
        Assert.Equal(6, await helper);
        Assert.Equal(0, legacyCalls);
    }

    private static async Task Wait(Func<bool> condition)
    {
        var timer = Stopwatch.StartNew();
        while (!condition()) { if (timer.Elapsed > TimeSpan.FromSeconds(8)) throw new TimeoutException(); await Task.Delay(50); }
    }
    private static string ReadLog(string path)
    {
        if (!File.Exists(path)) return "";
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream); return reader.ReadToEnd();
    }
    private static Process Start(string directory, bool background)
    {
        var exe = Path.Combine(AppContext.BaseDirectory, AppIdentity.ExecutableName);
        var start = new ProcessStartInfo(exe) { UseShellExecute = false };
        start.Environment[AppDataPaths.OverrideVariable] = IpcIntegrationTests.DataOverride(directory);
        if (background) start.ArgumentList.Add("--background");
        return Process.Start(start)!;
    }
    private static async Task Close(Process process)
    {
        process.Refresh();
        if (!process.HasExited)
        {
            await Wait(() => { process.Refresh(); return process.HasExited || process.MainWindowHandle != IntPtr.Zero; });
            if (process.HasExited) return;
            process.CloseMainWindow();
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (TimeoutException) { process.Kill(); await process.WaitForExitAsync(); throw; }
            Assert.Equal(0, process.ExitCode);
        }
    }
    [Fact]
    public async Task NativeWaitsForReadinessWithoutSendingBusinessEarly()
    {
        var calls = 0;
        await using var server = new IpcV2Server(new((request, _) => { calls++; return Task.FromResult(IpcReply.Accepted(request.RequestId)); }), _ => { });
        var helper = IpcIntegrationTests.InvokeHelper("--next", Data(), useV2: true);
        await Task.Delay(1200);
        Assert.Equal(0, calls);
        server.Ready = true;
        Assert.Equal(0, await helper);
        Assert.Equal(1, calls);
    }
    [Fact]
    public async Task NativeReadinessTimeoutDoesNotLaunchDuplicateWpf()
    {
        var calls = 0;
        var data = Data();
        var logs = new ConcurrentQueue<string>();
        await using var server = new IpcV2Server(new((request, _) => { calls++; return Task.FromResult(IpcReply.Accepted(request.RequestId)); }), logs.Enqueue);
        var timer = Stopwatch.StartNew();
        Assert.Equal(4, await IpcIntegrationTests.InvokeHelper("--next", data, useV2: true));
        Assert.InRange(timer.Elapsed.TotalSeconds, 4.8, 8);
        Assert.True(logs.Count(line => line.Contains("Hello-only connection closed")) >= 10,
            "Repeated Hello reconnects must not extend the Ready deadline.");
        Assert.Equal(0, calls);
        Assert.False(File.Exists(Path.Combine(data, "settings.json")));
    }
    [Theory]
    [InlineData("--next", "NextGroup")]
    [InlineData("--prev", "PreviousGroup")]
    public async Task NativeSlowRecoveryPreservesReadyWaitAndProcessesBusinessOnce(string argument, string command)
    {
        using var acquired = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            using var instance = new SingleInstance();
            acquired.Set(); release.Wait();
        });
        thread.Start(); acquired.Wait();
        var data = Data();
        Task<int>? helper = null;
        try
        {
            helper = IpcIntegrationTests.InvokeHelper(argument, data, useV2: true);
            // Exercise recovery without starting WPF or touching Shell/user settings.
            await Task.Delay(3500);
            Assert.False(helper.IsCompleted);
            var calls = new ConcurrentQueue<string>();
            var logs = new ConcurrentQueue<string>();
            await using var server = new IpcV2Server(new((request, _) =>
            {
                calls.Enqueue(request.Command);
                return Task.FromResult(IpcReply.Accepted(request.RequestId));
            }), logs.Enqueue);
            await Wait(() => logs.Any(line => line.Contains("Hello-only connection closed")));
            // Cross the old deadline, while staying inside the connection-relative deadline.
            await Task.Delay(2200);
            Assert.False(helper.IsCompleted);
            Assert.Empty(calls);
            server.Ready = true;
            Assert.Equal(0, await helper);
            Assert.Equal(command, Assert.Single(calls));
            Assert.False(File.Exists(Path.Combine(data, "settings.json")));
            var log = Directory.GetFiles(Path.Combine(data, "logs"), "native-*.log").Single();
            Assert.DoesNotContain("LauncherStarted", ReadLog(log));
        }
        finally
        {
            // Keep the fake owner alive until the helper exits, including assertion failures.
            try { if (helper is not null) await helper; }
            finally { release.Set(); thread.Join(); }
        }
    }
    [Fact]
    public async Task V2AclIsLogonScopedAndDeniesNetwork()
    {
        var name = "JumpListLauncher.v2-test." + Guid.NewGuid();
        await using var server = new IpcV2Server(new((request, _) => Task.FromResult(IpcReply.Accepted(request.RequestId))), _ => { }, name);
        using var client = Client(name);
        await client.ConnectAsync(1000);
        var acl = client.GetAccessControl();
        Assert.True(acl.AreAccessRulesProtected);
        using var identity = WindowsIdentity.GetCurrent();
        Assert.Equal(identity.User, acl.GetOwner(typeof(SecurityIdentifier)));
        var rules = acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).OfType<PipeAccessRule>().ToArray();
        Assert.Equal(CommandPipeServer.LogonSid(), Assert.Single(rules, rule => rule.AccessControlType == AccessControlType.Allow).IdentityReference);
        Assert.Equal(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), Assert.Single(rules, rule => rule.AccessControlType == AccessControlType.Deny).IdentityReference);
    }
    [Fact]
    public async Task OwnedInstanceWithoutPipeWaitsForStartupInsteadOfLaunchingAgain()
    {
        using var acquired = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            using var instance = new SingleInstance();
            acquired.Set(); release.Wait();
        });
        thread.Start(); acquired.Wait();
        var data = Data();
        try
        {
            var helper = IpcIntegrationTests.InvokeHelper("--next", data, useV2: true);
            await Task.Delay(300);
            Assert.False(helper.IsCompleted);
            Assert.False(File.Exists(Path.Combine(data, "settings.json")));
            var calls = 0;
            await using var server = new IpcV2Server(new((request, _) => { calls++; return Task.FromResult(IpcReply.Accepted(request.RequestId)); }), _ => { }) { Ready = true };
            Assert.Equal(0, await helper);
            Assert.Equal(1, calls);
            var log = Directory.GetFiles(Path.Combine(data, "logs"), "native-*.log").Single();
            Assert.DoesNotContain("LauncherStarted", ReadLog(log));
        }
        finally { release.Set(); thread.Join(); }
    }
    [Fact]
    public async Task StartupGateHasBoundedWaitAndNeverLaunchesWhileHeld()
    {
        using var acquired = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var name = IpcV2Protocol.GateName(IpcV2Protocol.CurrentSid, IpcV2Protocol.CurrentSession);
        var thread = new Thread(() =>
        {
            using var mutex = new Mutex(false, name);
            mutex.WaitOne(); acquired.Set(); release.Wait(); mutex.ReleaseMutex();
        });
        thread.Start(); acquired.Wait();
        var data = Data();
        try
        {
            Assert.Equal(4, await IpcIntegrationTests.InvokeHelper("--next", data, useV2: true));
            Assert.False(File.Exists(Path.Combine(data, "settings.json")));
        }
        finally { release.Set(); thread.Join(); }
    }
    [Fact]
    public async Task NativeStructuredTimeoutUsesCodeInsteadOfMessage()
    {
        await using var server = new IpcV2Server(new((request, _) => Task.FromResult(IpcReply.Reject(request.RequestId, "Timeout", "arbitrary diagnostic text"))), _ => { }) { Ready = true };
        Assert.Equal(4, await IpcIntegrationTests.InvokeHelper("--next", Data(), useV2: true));
    }
    [Fact]
    public async Task NativeAccessDeniedDoesNotLaunchOrFallBackToV1()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(true, false);
        security.SetOwner(identity.User!);
        security.AddAccessRule(new PipeAccessRule(identity.User!, PipeAccessRights.FullControl, AccessControlType.Deny));
        using var denied = NamedPipeServerStreamAcl.Create(IpcV2Protocol.PipeName, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 64, 64, security);
        var legacyCalls = 0;
        await using var legacy = new CommandPipeServer((_, _) => { legacyCalls++; return Task.CompletedTask; }, _ => { });
        var data = Data();
        Assert.Equal(6, await IpcIntegrationTests.InvokeHelper("--next", data, useV2: true));
        Assert.Equal(0, legacyCalls);
        Assert.False(File.Exists(Path.Combine(data, "settings.json")));
        var log = Directory.GetFiles(Path.Combine(data, "logs"), "native-*.log").Single();
        Assert.Contains("win32=5", ReadLog(log));
        Assert.DoesNotContain("LauncherStarted", ReadLog(log));
    }
    [Fact]
    public async Task BusyV2PipeTimesOutWithoutLaunchingOrFallingBack()
    {
        using var server = CommandPipeServer.CreateSecuredPipe(IpcV2Protocol.PipeName, PipeTransmissionMode.Byte);
        using var held = Client(IpcV2Protocol.PipeName);
        var connected = server.WaitForConnectionAsync();
        await held.ConnectAsync(1000); await connected;
        var legacyCalls = 0;
        await using var legacy = new CommandPipeServer((_, _) => { legacyCalls++; return Task.CompletedTask; }, _ => { });
        var data = Data();
        Assert.Equal(4, await IpcIntegrationTests.InvokeHelper("--next", data, useV2: true));
        Assert.Equal(0, legacyCalls);
        Assert.False(File.Exists(Path.Combine(data, "settings.json")));
    }
    [Fact]
    public void AbandonedInstanceMutexCanBeAcquiredAgain()
    {
        var name = "Local\\JumpListLauncher.test." + Guid.NewGuid();
        Mutex? abandoned = null;
        var thread = new Thread(() => { abandoned = new Mutex(false, name); abandoned.WaitOne(); });
        thread.Start(); thread.Join();
        try { using var instance = new SingleInstance(name); Assert.True(instance.OwnsInstance); }
        finally { abandoned!.Dispose(); }
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RealWpfSingleInstanceActivatesExistingWindowAndLeavesSettingsUntouched(bool background)
    {
        var data = Data();
        using var first = Start(data, background);
        try
        {
            await Wait(() => { first.Refresh(); Assert.False(first.HasExited); return first.MainWindowHandle != IntPtr.Zero && ReadLog(Path.Combine(data, "logs", $"ipc-{first.Id}.log")).Contains("IPC v2 ready"); });
            Assert.Equal(background, IsIconic(first.MainWindowHandle));
            var settings = File.ReadAllBytes(Path.Combine(data, "settings.json"));
            using (var second = Start(data, !background))
            {
                await second.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(0, second.ExitCode);
                Assert.False(File.Exists(Path.Combine(data, "logs", $"ipc-{second.Id}.log")));
            }
            Assert.False(IsIconic(first.MainWindowHandle));
            Assert.Contains("Instance activated", ReadLog(Path.Combine(data, "logs", $"ipc-{first.Id}.log")));
            Assert.Equal(settings, File.ReadAllBytes(Path.Combine(data, "settings.json")));
            Assert.Equal(0, await IpcIntegrationTests.InvokeHelper("--next", data, useV2: true));
        }
        finally { await Close(first); }
    }
    [Theory]
    [InlineData("--next", 1)]
    [InlineData("--prev", 1)]
    public async Task NativeHelperRecoversStoppedWpfAndProcessesOriginalCommandExactlyOnce(string option, int expected)
    {
        var data = Data();
        Process? launched = null;
        try
        {
            Assert.Equal(0, await IpcIntegrationTests.InvokeHelper(option, data, useV2: true));
            var log = Directory.GetFiles(Path.Combine(data, "logs"), "ipc-*.log").Single();
            launched = Process.GetProcessById(int.Parse(Path.GetFileNameWithoutExtension(log)[4..]));
            await Wait(() => { launched.Refresh(); return launched.MainWindowHandle != IntPtr.Zero; });
            Assert.True(IsIconic(launched.MainWindowHandle));
            var state = new JsonSettingsStore(data, _ => { }).Load();
            Assert.Equal(expected == 1 ? M2Settings.SecondGroupId : M2Settings.FirstGroupId, state.Settings!.ActiveGroupId);
            Assert.Single(ReadLog(log).Split('\n'), line => line.Contains("JumpList Shell Apply skipped:"));
            await Close(launched);
            using var restarted = Start(data, false);
            try { await Wait(() => ReadLog(Path.Combine(data, "logs", $"ipc-{restarted.Id}.log")).Contains("IPC v2 ready")); }
            finally { await Close(restarted); }
        }
        finally { if (launched is not null) { await Close(launched); launched.Dispose(); } }
    }
    [Fact]
    public async Task SimultaneousHelpersLaunchOneWpfAndEachRequestIsHandledOnce()
    {
        var data = Data(); Process? launched = null;
        try
        {
            var results = await Task.WhenAll(IpcIntegrationTests.InvokeHelper("--next", data, useV2: true), IpcIntegrationTests.InvokeHelper("--prev", data, useV2: true));
            Assert.All(results, result => Assert.Equal(0, result));
            var log = Directory.GetFiles(Path.Combine(data, "logs"), "ipc-*.log").Single();
            launched = Process.GetProcessById(int.Parse(Path.GetFileNameWithoutExtension(log)[4..]));
            Assert.Equal(2, ReadLog(log).Split('\n').Count(line => line.Contains("JumpList Shell Apply skipped:")));
            Assert.Equal(M2Settings.FirstGroupId, new JsonSettingsStore(data, _ => { }).Load().Settings!.ActiveGroupId);
            Assert.Equal(1, Directory.GetFiles(Path.Combine(data, "logs"), "native-*.log").Sum(file => ReadLog(file).Split('\n').Count(line => line.Contains("LauncherStarted pid="))));
        }
        finally { if (launched is not null) { await Close(launched); launched.Dispose(); } }
    }
    [Fact]
    public async Task RealWpfV2CyclesThreeGroupsAndRejectsInvalidShortcutReference()
    {
        var data = Data();
        var groups = new GroupController();
        var third = groups.AddGroup("追加");
        groups.MoveItemToGroup(M2Settings.ItemIds[0], third);
        var initial = groups.Settings;
        var store = new JsonSettingsStore(data, _ => { });
        // Keep the sample EXE path deliberately: Shortcut requires an absolute .lnk reference.
        Assert.True(store.Save(initial with { Items = initial.Items.Select(i => i.Id == M2Settings.ItemIds[0] ? i with { Enabled = false }
            : i.Id == M2Settings.ItemIds[1] ? i with { TargetType = TargetType.Shortcut } : i).ToArray() }).Success);
        using var process = Start(data, true);
        try
        {
            await Wait(() => ReadLog(Path.Combine(data, "logs", $"ipc-{process.Id}.log")).Contains("IPC v2 ready"));
            foreach (var step in new[] { ("NextGroup", M2Settings.SecondGroupId), ("NextGroup", third), ("NextGroup", M2Settings.FirstGroupId), ("PreviousGroup", third) })
            {
                using var reply = await Exchange(IpcV2Protocol.PipeName, IpcV2ProtocolTests.Request(step.Item1));
                Assert.Equal("accepted", reply.RootElement.GetProperty("status").GetString());
                Assert.Equal(step.Item2, store.Load().Settings!.ActiveGroupId);
            }
            foreach (var item in new[] { (Guid.NewGuid(), "ItemNotFound"), (M2Settings.ItemIds[0], "ItemDisabled"), (M2Settings.ItemIds[1], "LaunchRejected") })
            {
                using var reply = await Exchange(IpcV2Protocol.PipeName, IpcV2ProtocolTests.Request("RunItem", payload: new { itemId = item.Item1 }));
                Assert.Equal("rejected", reply.RootElement.GetProperty("status").GetString());
                Assert.Equal(item.Item2, reply.RootElement.GetProperty("error").GetProperty("code").GetString());
            }
            using (var reserved = await Exchange(IpcV2Protocol.PipeName, IpcV2ProtocolTests.Request("SelectGroup")))
                Assert.Equal("UnsupportedCommand", reserved.RootElement.GetProperty("error").GetProperty("code").GetString());
            process.Refresh();
            Assert.True(IsIconic(process.MainWindowHandle));
            Assert.Equal(0, await IpcIntegrationTests.InvokeHelper("--next", data)); // Explicit legacy client, same controller.
            Assert.Equal(M2Settings.FirstGroupId, store.Load().Settings!.ActiveGroupId);
        }
        finally { await Close(process); }
    }
    [Fact]
    public async Task DefaultNativeClientFallsBackToAvailableV1OnlyWhenV2IsAbsent()
    {
        var calls = 0;
        await using var legacy = new CommandPipeServer((_, _) => { calls++; return Task.CompletedTask; }, _ => { });
        Assert.Equal(0, await IpcIntegrationTests.InvokeHelper("--next", Data(), useV2: true));
        Assert.Equal(1, calls);
    }
    [Fact]
    public async Task V2PreservesAcceptedStateWhenSettingsSaveThrows()
    {
        var groups = new GroupController();
        var applied = new List<string>();
        var logs = new List<string>();
        var service = new JumpListService(groups, new M2JumpTasksAdapter(new SampleJumpTasks(IpcIntegrationTests.Helper)),
            new ThrowingStore(), tasks => applied.Add(tasks[0].Title), logs.Add);
        var name = "JumpListLauncher.v2-test." + Guid.NewGuid();
        await using var server = new IpcV2Server(new((request, token) =>
        {
            service.ChangeGroup(GroupCommand.Next, token);
            return Task.FromResult(IpcReply.Accepted(request.RequestId));
        }), _ => { }, name) { Ready = true };
        using var reply = await Exchange(name, IpcV2ProtocolTests.Request());
        Assert.Equal("accepted", reply.RootElement.GetProperty("status").GetString());
        Assert.Equal(M2Settings.SecondGroupId, groups.ActiveGroupId);
        Assert.Equal(new[] { "PowerShell" }, applied);
        Assert.Contains(logs, line => line.Contains("injected save exception"));
    }
    private sealed class ThrowingStore : ISettingsStore
    {
        public SettingsLoadResult Load() => throw new NotSupportedException();
        public SettingsSaveResult Save(LauncherSettings settings) => throw new InvalidOperationException("injected save exception");
    }
    [Fact]
    public async Task RealWpfAbnormalExitReleasesInstanceForNativeRecovery()
    {
        var data = Data();
        using var original = Start(data, true);
        Process? recovered = null;
        try
        {
            await Wait(() => ReadLog(Path.Combine(data, "logs", $"ipc-{original.Id}.log")).Contains("IPC v2 ready"));
            original.Kill(); await original.WaitForExitAsync(); // Only this test's process.
            var result = await IpcIntegrationTests.InvokeHelper("--next", data, useV2: true);
            var log = Directory.GetFiles(Path.Combine(data, "logs"), "ipc-*.log").Single(file => Path.GetFileNameWithoutExtension(file) != $"ipc-{original.Id}");
            recovered = Process.GetProcessById(int.Parse(Path.GetFileNameWithoutExtension(log)[4..]));
            Assert.Equal(0, result);
            Assert.Equal(M2Settings.SecondGroupId, new JsonSettingsStore(data, _ => { }).Load().Settings!.ActiveGroupId);
        }
        finally { await Close(original); if (recovered is not null) { await Close(recovered); recovered.Dispose(); } }
    }
    [Fact]
    public async Task LauncherStartupFailurePreservesBadSettingsAndDoesNotReplay()
    {
        var data = Data(); Directory.CreateDirectory(data);
        var settings = Path.Combine(data, "settings.json"); File.WriteAllText(settings, "broken");
        Assert.Equal(3, await IpcIntegrationTests.InvokeHelper("--next", data, useV2: true));
        Assert.Equal("broken", File.ReadAllText(settings));
        var log = Directory.GetFiles(Path.Combine(data, "logs"), "ipc-*.log").Single();
        Assert.Contains("Settings load failed: InvalidJson", ReadLog(log));
        Assert.DoesNotContain("JumpList committed", ReadLog(log));
    }
    [Fact]
    public async Task InvalidSiblingLauncherReportsStartFailureWithoutSearchingPath()
    {
        var data = Data(); Directory.CreateDirectory(data);
        var helper = Path.Combine(data, "JumpCommand.exe"); File.Copy(IpcIntegrationTests.Helper, helper);
        File.WriteAllText(Path.Combine(data, AppIdentity.ExecutableName), "not an executable");
        var start = new ProcessStartInfo(helper) { UseShellExecute = false, ArgumentList = { "--next" } };
        start.Environment[AppDataPaths.OverrideVariable] = IpcIntegrationTests.DataOverride(data);
        using var process = Process.Start(start)!;
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Equal(3, process.ExitCode);
        Assert.Contains("LauncherStartFailed", ReadLog(Path.Combine(data, "logs", $"native-{process.Id}.log")));
    }
    [Theory]
    [InlineData("not-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task NativeRunItemRejectsInvalidGuidBeforeStartingLauncher(string id)
    {
        var data = Data();
        var start = new ProcessStartInfo(IpcIntegrationTests.Helper) { UseShellExecute = false, ArgumentList = { "--run-item", id } };
        start.Environment[AppDataPaths.OverrideVariable] = IpcIntegrationTests.DataOverride(data);
        using var process = Process.Start(start)!;
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, process.ExitCode);
        Assert.False(Directory.Exists(data));
    }
    [Fact]
    public async Task NativeRunItemValidGuidGetsExplicitRejectedNonNamespaceResponse()
    {
        var settings = M2Settings.Create();
        // General URIs are not accepted through the Shell namespace launch route.
        settings = settings with { Items = settings.Items.Select(i => i with
            { TargetType = TargetType.ShellItem, Target = "https://example.com", WorkingDirectory = null }).ToArray() };
        SettingsValidation.EnsureValid(settings);
        var groups = new GroupController(settings);
        var launches = new ItemLaunchService(_ => throw new Xunit.Sdk.XunitException("Non-namespace ShellItem reached process start."));
        var calls = 0;
        await using var server = new IpcV2Server(new((request, _) =>
        {
            calls++;
            Assert.Equal("RunItem", request.Command);
            Assert.Equal(M2Settings.ItemIds[0], request.ItemId);
            return Task.FromResult(IpcV2Dispatcher.RunItem(groups, request, launches));
        }), _ => { }) { Ready = true };
        var data = Data();
        var start = new ProcessStartInfo(IpcIntegrationTests.Helper)
        { UseShellExecute = false, ArgumentList = { "--run-item", M2Settings.ItemIds[0].ToString("D") } };
        start.Environment[AppDataPaths.OverrideVariable] = IpcIntegrationTests.DataOverride(data);
        using var process = Process.Start(start)!;
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Equal(5, process.ExitCode);
        Assert.Equal(1, calls);
        Assert.Contains("LaunchRejected", ReadLog(Path.Combine(data, "logs", $"native-{process.Id}.log")));
    }
    [Fact]
    public async Task HelloOnlyConnectionIsValidAndDoesNotDispatch()
    {
        var name = "JumpListLauncher.v2-test." + Guid.NewGuid();
        var logs = new ConcurrentQueue<string>();
        var calls = 0;
        await using var server = new IpcV2Server(new((request, _) => { calls++; return Task.FromResult(IpcReply.Accepted(request.RequestId)); }), logs.Enqueue, name) { Ready = true };
        using (var client = Client(name))
        {
            await client.ConnectAsync(1000);
            await IpcV2Protocol.WriteAsync(client, IpcV2ProtocolTests.Hello(), default);
            using var hello = await IpcV2Protocol.ReadAsync(client, new(), default);
        }
        using var accepted = await Exchange(name, IpcV2ProtocolTests.Request());
        Assert.Equal(1, calls);
        Assert.Contains("IPC v2 Hello-only connection closed", logs);
        Assert.DoesNotContain(logs, line => line.Contains("code=InvalidFrame"));
    }
    [Fact]
    public async Task SilentHeaderDeadlineReleasesConnectionForNextClient()
    {
        var name = "JumpListLauncher.v2-test." + Guid.NewGuid();
        var timeouts = new IpcTimeouts { Hello = TimeSpan.FromMilliseconds(150), Header = TimeSpan.FromMilliseconds(150) };
        await using var server = new IpcV2Server(new((request, _) => Task.FromResult(IpcReply.Accepted(request.RequestId))), _ => { }, name, timeouts) { Ready = true };
        using (var client = Client(name))
        {
            await client.ConnectAsync(1000);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            using var reply = await IpcV2Protocol.ReadAsync(client, new(), deadline.Token);
            Assert.Equal("Timeout", reply.RootElement.GetProperty("error").GetProperty("code").GetString());
        }
        using var accepted = await Exchange(name, IpcV2ProtocolTests.Request());
        Assert.Equal("accepted", accepted.RootElement.GetProperty("status").GetString());
    }
    [Fact]
    public async Task MissingSiblingLauncherDoesNotSearchElsewhere()
    {
        var data = Data(); Directory.CreateDirectory(data);
        var helper = Path.Combine(data, "JumpCommand.exe"); File.Copy(IpcIntegrationTests.Helper, helper);
        var start = new ProcessStartInfo(helper) { UseShellExecute = false, ArgumentList = { "--next" } };
        start.Environment[AppDataPaths.OverrideVariable] = IpcIntegrationTests.DataOverride(data);
        using var process = Process.Start(start)!;
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Equal(3, process.ExitCode);
        Assert.Contains("LauncherMissing", ReadLog(Path.Combine(data, "logs", $"native-{process.Id}.log")));
        Assert.False(File.Exists(Path.Combine(data, "settings.json")));
    }
}
