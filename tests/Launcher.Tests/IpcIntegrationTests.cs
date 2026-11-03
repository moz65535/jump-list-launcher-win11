using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace Launcher.Tests;

// These tests use the production pipe name to exercise the unchanged native command line.
// No Launcher instance may already be running in this logon session during this collection.
[CollectionDefinition("IPC", DisableParallelization = true)]
public sealed class IpcCollection { }

[Collection("IPC")]
public class IpcIntegrationTests
{
    internal static string Helper => Path.Combine(AppContext.BaseDirectory, "JumpCommand.exe");
    internal static string Root
    {
        get
        {
            for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
                if (File.Exists(Path.Combine(directory.FullName, "JumpListLauncher.sln"))) return directory.FullName;
            throw new InvalidOperationException("Project root not found.");
        }
    }
    internal static string Configuration => new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
    internal static string ChannelData(string root) => AppIdentity.IsDev ? Path.Combine(root, "Dev") : root;
    internal static string DataOverride(string directory) => AppIdentity.IsDev ? Directory.GetParent(directory)!.FullName : directory;

    internal static async Task<int> InvokeHelper(string argument, string? dataDirectory = null, bool useV2 = false)
    {
        var start = new ProcessStartInfo(Helper)
        {
            UseShellExecute = false,
            // Intentionally false: the executable itself must be a Windows-subsystem binary.
            CreateNoWindow = false,
        };
        if (!useV2) start.ArgumentList.Add("--ipc-v1");
        start.ArgumentList.Add(argument);
        start.Environment[AppDataPaths.OverrideVariable] = DataOverride(dataDirectory ?? ChannelData(Path.Combine(Root, "artifacts", "test-data", "native")));
        using var process = Process.Start(start)!;
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10)); }
        catch
        {
            if (!process.HasExited) process.Kill();
            await process.WaitForExitAsync();
            throw;
        }
        return process.ExitCode;
    }

    private static NamedPipeClientStream Client(string name) =>
        new(".", name, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);

    private static async Task<byte[]> Exchange(string name, byte[] message)
    {
        using var client = Client(name);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await client.ConnectAsync(timeout.Token);
        client.ReadMode = PipeTransmissionMode.Message;
        await client.WriteAsync(message, timeout.Token);
        var reply = new byte[9];
        var count = await client.ReadAsync(reply, timeout.Token);
        if (count == 0) throw new EndOfStreamException("The receiver rejected the connection.");
        Assert.True(client.IsMessageComplete);
        return reply[..count];
    }

    [Fact]
    public async Task NextPreviousAndRepeatedNativeInvocationsChangeGroup()
    {
        var groups = new GroupController();
        var commands = new ConcurrentQueue<GroupCommand>();
        await using var server = new CommandPipeServer((command, _) =>
        {
            commands.Enqueue(command);
            groups.ChangeGroup(command);
            return Task.CompletedTask;
        }, _ => { });
        Assert.Equal(0, groups.CurrentGroup);
        Assert.Equal(0, await InvokeHelper("--next"));
        Assert.Equal(1, groups.CurrentGroup);
        Assert.Equal(0, await InvokeHelper("--next"));
        Assert.Equal(0, groups.CurrentGroup);
        Assert.Equal(0, await InvokeHelper("--prev"));
        Assert.Equal(1, groups.CurrentGroup);
        Assert.Equal(0, await InvokeHelper("--prev"));
        Assert.Equal(0, groups.CurrentGroup);
        for (var i = 0; i < 20; i++) Assert.Equal(0, await InvokeHelper(i % 2 == 0 ? "--next" : "--prev"));
        Assert.Equal(0, groups.CurrentGroup);
        Assert.Equal(24, commands.Count);
        Assert.Contains(GroupCommand.Previous, commands);
    }

    [Theory]
    [InlineData("--next")]
    [InlineData("--prev")]
    public async Task NoServerReturnsUnavailable(string argument)
    {
        var elapsed = Stopwatch.StartNew();
        Assert.Equal(3, await InvokeHelper(argument));
        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(5), elapsed.Elapsed.ToString());
    }

    [Theory]
    [InlineData("JLC1NOPE", 5)]
    [InlineData("JLC1FAIL", 6)]
    [InlineData("BADREPLY", 6)]
    [InlineData("JLC1OKAYextra", 6)]
    [InlineData("short", 6)]
    public async Task NativeClientValidatesReply(string reply, int exitCode)
    {
        using var server = CommandPipeServer.CreateSecuredPipe(IpcProtocol.PipeName);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var helper = InvokeHelper("--next");
        await server.WaitForConnectionAsync(timeout.Token);
        var buffer = new byte[9];
        Assert.Equal(8, await server.ReadAsync(buffer, timeout.Token));
        Assert.Equal("JLC1NEXT", Encoding.ASCII.GetString(buffer, 0, 8));
        await server.WriteAsync(Encoding.ASCII.GetBytes(reply), timeout.Token);
        Assert.Equal(exitCode, await helper);
    }

    [Fact]
    public async Task SilentServerCausesBoundedNativeReadTimeout()
    {
        using var server = CommandPipeServer.CreateSecuredPipe(IpcProtocol.PipeName);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var elapsed = Stopwatch.StartNew();
        var helper = InvokeHelper("--next");
        await server.WaitForConnectionAsync(timeout.Token);
        Assert.Equal(8, await server.ReadAsync(new byte[9], timeout.Token));
        Assert.Equal(4, await helper);
        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(5), elapsed.Elapsed.ToString());
    }

    [Fact]
    public async Task BusyServerCausesBoundedConnectionTimeout()
    {
        using var server = CommandPipeServer.CreateSecuredPipe(IpcProtocol.PipeName);
        using var client = Client(IpcProtocol.PipeName);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var wait = server.WaitForConnectionAsync(timeout.Token);
        await client.ConnectAsync(timeout.Token);
        await wait;
        var elapsed = Stopwatch.StartNew();
        Assert.Equal(4, await InvokeHelper("--next"));
        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(5), elapsed.Elapsed.ToString());
    }

    [Fact]
    public async Task BrokenConnectionReturnsCommunicationError()
    {
        using var server = CommandPipeServer.CreateSecuredPipe(IpcProtocol.PipeName);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var helper = InvokeHelper("--next");
        await server.WaitForConnectionAsync(timeout.Token);
        Assert.Equal(8, await server.ReadAsync(new byte[9], timeout.Token));
        server.Disconnect();
        Assert.Equal(6, await helper);
    }

    [Theory]
    [InlineData("NEXT")]
    [InlineData("JLC1NOPE")]
    [InlineData("JLC2NEXT")]
    [InlineData("JLC1next")]
    [InlineData("JLC1NEXTextra")]
    [InlineData("JLC1PREVIOUS")]
    public async Task InvalidMessagesAreRejectedWithoutChangingGroup(string message)
    {
        var name = "JumpListLauncher.test." + Guid.NewGuid().ToString("N");
        var groups = new GroupController();
        await using var server = new CommandPipeServer((command, _) =>
        {
            groups.ChangeGroup(command);
            return Task.CompletedTask;
        }, _ => { }, name);
        if (Encoding.ASCII.GetByteCount(message) > IpcProtocol.MessageSize)
            await Assert.ThrowsAnyAsync<IOException>(() => Exchange(name, Encoding.ASCII.GetBytes(message)));
        else
            Assert.Equal("JLC1NOPE", Encoding.ASCII.GetString(await Exchange(name, Encoding.ASCII.GetBytes(message))));
        Assert.Equal(0, groups.CurrentGroup);
        Assert.Equal("JLC1OKAY", Encoding.ASCII.GetString(await Exchange(name, "JLC1NEXT"u8.ToArray())));
        Assert.Equal(1, groups.CurrentGroup);
    }

    [Fact]
    public async Task OversizedBinaryMessageIsRejected()
    {
        var name = "JumpListLauncher.test." + Guid.NewGuid().ToString("N");
        var calls = 0;
        await using var server = new CommandPipeServer((_, _) =>
        {
            calls++;
            return Task.CompletedTask;
        }, _ => { }, name);
        var message = new byte[4096];
        "JLC1NEXT"u8.CopyTo(message);
        await Assert.ThrowsAnyAsync<IOException>(() => Exchange(name, message));
        Assert.Equal(0, calls);
        Assert.Equal("JLC1OKAY", Encoding.ASCII.GetString(await Exchange(name, "JLC1NEXT"u8.ToArray())));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task SilentClientTimesOutAndServerAcceptsNextClient()
    {
        var name = "JumpListLauncher.test." + Guid.NewGuid().ToString("N");
        var logs = new ConcurrentQueue<string>();
        var calls = 0;
        await using var server = new CommandPipeServer((_, _) =>
        {
            calls++;
            return Task.CompletedTask;
        }, logs.Enqueue, name, TimeSpan.FromMilliseconds(200));
        using (var client = Client(name))
        {
            await client.ConnectAsync(2000);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            Assert.Equal(0, await client.ReadAsync(new byte[8], timeout.Token));
        }
        Assert.Contains("IPC request timed out", logs);
        Assert.Equal("JLC1OKAY", Encoding.ASCII.GetString(await Exchange(name, "JLC1PREV"u8.ToArray())));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task StopCancelsPendingConnectionAndJoinsLoop()
    {
        var logs = new ConcurrentQueue<string>();
        var server = new CommandPipeServer((_, _) => Task.CompletedTask, logs.Enqueue,
            "JumpListLauncher.test." + Guid.NewGuid().ToString("N"));
        await server.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(server.Completion.IsCompletedSuccessfully);
        Assert.Contains("IPC stopped", logs);
    }

    [Fact]
    public async Task DisconnectedClientDoesNotStopServer()
    {
        var name = "JumpListLauncher.test." + Guid.NewGuid().ToString("N");
        var calls = 0;
        await using var server = new CommandPipeServer((_, _) =>
        {
            calls++;
            return Task.CompletedTask;
        }, _ => { }, name);
        for (var i = 0; i < 20; i++)
        {
            using (var client = Client(name)) { await client.ConnectAsync(2000); }
            Assert.Equal("JLC1OKAY", Encoding.ASCII.GetString(await Exchange(name, "JLC1NEXT"u8.ToArray())));
        }
        Assert.Equal(20, calls);
        Assert.False(server.Completion.IsCompleted);
    }

    [Fact]
    public async Task HandlerDeadlinePreventsLateGroupChangeAndAllowsRecovery()
    {
        var name = "JumpListLauncher.test." + Guid.NewGuid().ToString("N");
        var groups = new GroupController();
        var calls = 0;
        var logs = new ConcurrentQueue<string>();
        await using var server = new CommandPipeServer(async (command, cancellation) =>
        {
            if (++calls == 1) await Task.Delay(Timeout.Infinite, cancellation);
            groups.ChangeGroup(command);
        }, logs.Enqueue, name, TimeSpan.FromMilliseconds(200));
        await Assert.ThrowsAnyAsync<IOException>(() => Exchange(name, "JLC1NEXT"u8.ToArray()));
        Assert.Equal(0, groups.CurrentGroup);
        Assert.Contains("IPC request timed out", logs);
        Assert.Equal("JLC1OKAY", Encoding.ASCII.GetString(await Exchange(name, "JLC1NEXT"u8.ToArray())));
        await Task.Delay(300);
        Assert.Equal(1, groups.CurrentGroup);
    }

    [Fact]
    public async Task StopCancelsPendingReadAndJoinsLoop()
    {
        var name = "JumpListLauncher.test." + Guid.NewGuid().ToString("N");
        var server = new CommandPipeServer((_, _) => Task.CompletedTask, _ => { }, name);
        using var client = Client(name);
        await client.ConnectAsync(2000);
        await server.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(server.Completion.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task StopCancelsHandlerWithoutDeferredGroupChange()
    {
        var name = "JumpListLauncher.test." + Guid.NewGuid().ToString("N");
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var server = new CommandPipeServer(async (_, cancellation) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, cancellation);
            calls++;
        }, _ => { }, name);
        using var client = Client(name);
        await client.ConnectAsync(2000);
        await client.WriteAsync("JLC1NEXT"u8.ToArray());
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await server.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, calls);
        Assert.True(server.Completion.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task HandlerFailureReturnsFailureAndNextRequestStillWorks()
    {
        var name = "JumpListLauncher.test." + Guid.NewGuid().ToString("N");
        var logs = new ConcurrentQueue<string>();
        var calls = 0;
        await using var server = new CommandPipeServer((_, _) =>
        {
            if (++calls == 1) throw new InvalidOperationException("test failure");
            return Task.CompletedTask;
        }, logs.Enqueue, name);
        Assert.Equal("JLC1FAIL", Encoding.ASCII.GetString(await Exchange(name, "JLC1NEXT"u8.ToArray())));
        Assert.Contains(logs, message => message.Contains("test failure"));
        Assert.Equal("JLC1OKAY", Encoding.ASCII.GetString(await Exchange(name, "JLC1NEXT"u8.ToArray())));
    }

    [Fact]
    public async Task AclIsProtectedAndAllowsOnlyCurrentLogonWithNetworkDenied()
    {
        var name = "JumpListLauncher.test." + Guid.NewGuid().ToString("N");
        await using var server = new CommandPipeServer((_, _) => Task.CompletedTask, _ => { }, name);
        using var client = Client(name);
        await client.ConnectAsync(2000);
        var acl = client.GetAccessControl();
        Assert.True(acl.AreAccessRulesProtected);
        using var identity = WindowsIdentity.GetCurrent();
        Assert.Equal(identity.User, acl.GetOwner(typeof(SecurityIdentifier)));
        var rules = acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).OfType<PipeAccessRule>().ToArray();
        Assert.Equal(2, rules.Length);
        var allowed = Assert.Single(rules, rule => rule.AccessControlType == AccessControlType.Allow);
        Assert.Equal(CommandPipeServer.LogonSid(), allowed.IdentityReference);
        var denied = Assert.Single(rules, rule => rule.AccessControlType == AccessControlType.Deny);
        Assert.Equal(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), denied.IdentityReference);
    }

    [Fact]
    public async Task SecondServerCannotTakeOverPipe()
    {
        var name = "JumpListLauncher.test." + Guid.NewGuid().ToString("N");
        await using var server = new CommandPipeServer((_, _) => Task.CompletedTask, _ => { }, name);
        var exception = Assert.Throws<InvalidOperationException>(() =>
            new CommandPipeServer((_, _) => Task.CompletedTask, _ => { }, name));
        Assert.Equal(231, exception.InnerException!.HResult & 0xffff);
        Assert.Equal("JLC1OKAY", Encoding.ASCII.GetString(await Exchange(name, "JLC1NEXT"u8.ToArray())));
    }

    [Fact]
    public void DeployedHelperMatchesConfigurationAndIsX64WindowsSubsystem()
    {
        var source = Path.Combine(Root, "artifacts", "native", "x64", Configuration, "JumpCommand.exe");
        Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(Helper));
        var launcherCopy = Path.Combine(Root, "src", "Launcher", "bin", Configuration, "net10.0-windows", "JumpCommand.exe");
        Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(launcherCopy));
        using var reader = new BinaryReader(File.OpenRead(Helper));
        reader.BaseStream.Position = 0x3c;
        var pe = reader.ReadInt32();
        reader.BaseStream.Position = pe;
        Assert.Equal(0x00004550u, reader.ReadUInt32());
        Assert.Equal(0x8664, reader.ReadUInt16()); // IMAGE_FILE_MACHINE_AMD64
        reader.BaseStream.Position = pe + 24 + 68;
        Assert.Equal(2, reader.ReadUInt16()); // IMAGE_SUBSYSTEM_WINDOWS_GUI
    }
}
