using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;

namespace Launcher.Tests;

[Collection("IPC")]
public sealed class KnownFolderLaunchTests
{
    private const string Profile = "5E6C858F-0E22-4760-9AFE-EA3317B67173";
    private static LauncherSettings Settings(string? target = Profile)
    {
        var basis = M2Settings.Create();
        return basis with { Items = [basis.Items[0] with
        {
            TargetType = TargetType.KnownFolder, Target = target!, Arguments = "", WorkingDirectory = null
        }] };
    }
    private static IpcRequest Request() => new(Guid.NewGuid(), "RunItem", M2Settings.ItemIds[0]);
    private static ItemLaunchService NeverOpen() => new(openKnownFolder: (_, _) =>
        throw new Xunit.Sdk.XunitException("Rejected item reached KnownFolder Shell."));

    [Theory]
    [InlineData(Profile)] [InlineData("{" + Profile + "}")]
    public void RegisteredItemGuidResolvesConfiguredKnownFolderGuid(string target)
    {
        var request = Request();
        var calls = 0;
        var service = new ItemLaunchService(openKnownFolder: (id, token) =>
        {
            calls++;
            Assert.Equal(Guid.Parse(Profile), id);
            Assert.NotEqual(request.ItemId, id);
            Assert.False(token.IsCancellationRequested);
        });
        Assert.Equal(IpcReply.Accepted(request.RequestId), service.Launch(Settings(target), request));
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData(" ")] [InlineData("Desktop")]
    [InlineData("shell:Desktop")] [InlineData("::{" + Profile + "}")]
    [InlineData(@"C:\application.exe")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("5E6C858F0E2247609AFEEA3317B67173")]
    [InlineData(Profile + "\0")] [InlineData(" " + Profile)]
    public void InvalidGuidIsRejectedBeforeResolution(string? target)
    {
        var reply = NeverOpen().Launch(Settings(target), Request());
        Assert.Equal("rejected", reply.Status);
        Assert.Equal("LaunchRejected", reply.Error!.Code);
    }

    [Fact]
    public void InvalidSettingsNeverResolveOrExecute()
    {
        var settings = Settings();
        var item = settings.Items[0];
        foreach (var invalid in new[]
        {
            item with { Arguments = "argument" }, item with { Arguments = null! }, item with { Arguments = "\0" },
            item with { WorkingDirectory = "C:\\" }, item with { WorkingDirectory = "." },
            item with { SourceShortcutPath = "source.lnk" }, item with { RunAsAdministrator = true },
            item with { WindowState = LaunchWindowState.Minimized }, item with { WindowState = LaunchWindowState.Maximized },
            item with { WindowState = (LaunchWindowState)99 }, item with { ShortcutMode = ShortcutMode.Import },
            item with { ShortcutMode = (ShortcutMode)99 }
        })
        {
            var reply = NeverOpen().Launch(settings with { Items = [invalid] }, Request());
            Assert.Equal("rejected", reply.Status);
            Assert.Equal("LaunchRejected", reply.Error!.Code);
        }
    }

    [Fact]
    public void OptionalEmptySettingsAndSchemaV1RoundTripRemainCompatible()
    {
        var settings = Settings();
        settings = settings with { Items = [settings.Items[0] with { WorkingDirectory = "", SourceShortcutPath = "" }] };
        SettingsValidation.EnsureValid(settings);
        Assert.Equal(1, settings.SchemaVersion);
        var json = JsonSerializer.Serialize(settings, JsonSettingsStore.JsonOptions);
        var restored = JsonSerializer.Deserialize<LauncherSettings>(json, JsonSettingsStore.JsonOptions)!;
        SettingsValidation.EnsureValid(restored);
        Assert.Equal(TargetType.KnownFolder, restored.Items[0].TargetType);
        Assert.Equal(settings.Items[0].Target, restored.Items[0].Target);
        Assert.Equal("accepted", new ItemLaunchService(openKnownFolder: (_, _) => { }).Launch(restored, Request()).Status);
    }

    [Fact]
    public void IdentityAndEnabledChecksPrecedeResolution()
    {
        var settings = Settings();
        var service = NeverOpen();
        Assert.Equal("InvalidItemId", service.Launch(settings, Request() with { ItemId = null }).Error!.Code);
        Assert.Equal("InvalidItemId", service.Launch(settings, Request() with { ItemId = Guid.Empty }).Error!.Code);
        Assert.Equal("ItemNotFound", service.Launch(settings, Request() with { ItemId = Guid.NewGuid() }).Error!.Code);
        Assert.Equal("ItemNotFound", service.Launch(settings, Request() with { ItemId = Guid.Parse(Profile) }).Error!.Code);
        Assert.Equal("ItemDisabled", service.Launch(settings with { Items = [settings.Items[0] with { Enabled = false }] }, Request()).Error!.Code);
        Assert.Equal("LaunchRejected", service.Launch(settings with { Groups = settings.Groups.Select(g => g with { Enabled = false }).ToArray() }, Request()).Error!.Code);
    }

    [Theory]
    [InlineData(2, "TargetNotFound")] [InlineData(3, "TargetNotFound")] [InlineData(5, "AccessDenied")]
    [InlineData(740, "LaunchRejected")] [InlineData(1223, "UacCancelled")] [InlineData(1155, "LaunchFailed")]
    public void ShellFailureUsesExistingIpcContract(int error, string code)
    {
        var request = Request();
        var service = new ItemLaunchService(openKnownFolder: (_, _) => throw new Win32Exception(error));
        var reply = service.Launch(Settings(), request);
        Assert.Equal(request.RequestId, reply.RequestId);
        Assert.Equal("failed", reply.Status);
        Assert.Equal(code, reply.Error!.Code);
    }

    [Theory]
    [InlineData("TargetNotFound")] [InlineData("AccessDenied")] [InlineData("LaunchRejected")]
    public void ResolutionFailuresAreRejected(string code)
    {
        var service = new ItemLaunchService(openKnownFolder: (_, _) => throw new KnownFolderResolutionException(code, -1, "test"));
        var reply = service.Launch(Settings(), Request());
        Assert.Equal("rejected", reply.Status);
        Assert.Equal(code, reply.Error!.Code);
    }

    [Theory]
    [InlineData("com", "LaunchFailed")] [InlineData("invalid", "LaunchFailed")]
    [InlineData("argument", "LaunchFailed")] [InlineData("io", "LaunchFailed")]
    [InlineData("access", "AccessDenied")]
    public void ManagedFailuresAreNotAccepted(string kind, string code)
    {
        var service = new ItemLaunchService(openKnownFolder: (_, _) => throw (kind switch
        {
            "com" => new COMException(), "invalid" => new InvalidOperationException(),
            "argument" => new ArgumentException(), "io" => new IOException(),
            _ => (Exception)new UnauthorizedAccessException()
        }));
        var reply = service.Launch(Settings(), Request());
        Assert.Equal("failed", reply.Status);
        Assert.Equal(code, reply.Error!.Code);
    }

    [Theory]
    [InlineData(Profile)] // Filesystem: current user profile.
    [InlineData("0AC0837C-BBF8-452A-850D-79D08E667CA7")] // Virtual: Computer.
    [InlineData("D20BEEC4-5CA8-4905-AE3B-BF251EA09B53")] // Virtual: Network.
    public void RealOsResolutionAndFolderAttributesUsePidlWithoutOpeningExplorer(string id)
    {
        var calls = 0;
        var service = new ItemLaunchService(openKnownFolder: (folder, token) => KnownFolderShell.Open(folder, token, info =>
        {
            calls++;
            Assert.Equal(ApartmentState.STA, Thread.CurrentThread.GetApartmentState());
            Assert.Equal(Marshal.SizeOf<KnownFolderShell.ExecuteInfo>(), info.Size);
            Assert.Equal(IntPtr.Size == 8 ? 112 : 60, info.Size);
            Assert.Equal(0x504u, info.Mask);
            Assert.Equal("open", info.Verb);
            Assert.Equal(1, info.Show);
            Assert.NotEqual(IntPtr.Zero, info.IdList);
            Assert.Null(info.File);
            Assert.Null(info.Parameters);
            Assert.Null(info.Directory);
            Assert.Equal(IntPtr.Zero, info.Process);
        }));
        Assert.Equal("accepted", service.Launch(Settings(id), Request()).Status);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void UnregisteredGuidIsRejectedByRealOsBeforeShell()
    {
        var service = new ItemLaunchService(openKnownFolder: (id, token) => KnownFolderShell.Open(id, token,
            _ => throw new Xunit.Sdk.XunitException("Unregistered GUID reached Shell.")));
        var reply = service.Launch(Settings("A3A0C963-5C95-47AC-A4EB-4EC4FAD023AE"), Request());
        Assert.Equal("rejected", reply.Status);
        Assert.Equal("TargetNotFound", reply.Error!.Code);
    }

    [Theory]
    [InlineData(0u)] [InlineData(0x40000000u)] [InlineData(0x20010000u)]
    public void NonFolderAndShellLinkAttributesAreRejected(uint attributes)
        => Assert.Equal("LaunchRejected", Assert.Throws<KnownFolderResolutionException>(() => KnownFolderShell.EnsureFolder(attributes)).Code);

    [Fact]
    public void RealFileShellObjectFailsFolderValidation()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            IntPtr pidl = IntPtr.Zero;
            var initialized = false;
            try
            {
                Marshal.ThrowExceptionForHR(CoInitializeEx(IntPtr.Zero, 6));
                initialized = true;
                // Namespace parsing exists only in this test to provide an actual nonfolder PIDL.
                Marshal.ThrowExceptionForHR(SHParseDisplayName(typeof(KnownFolderLaunchTests).Assembly.Location,
                    IntPtr.Zero, out pidl, 0, out _));
                Assert.Equal("LaunchRejected", Assert.Throws<KnownFolderResolutionException>(() => KnownFolderShell.ValidateFolder(pidl)).Code);
            }
            catch (Exception error) { failure = error; }
            finally
            {
                if (pidl != IntPtr.Zero) Marshal.FreeCoTaskMem(pidl);
                if (initialized) CoUninitialize();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }

    [Fact]
    public void PreCancelledRequestPreventsResolutionAndExecute()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => NeverOpen().Launch(Settings(), Request(), cancellation.Token));
        Assert.Throws<OperationCanceledException>(() => KnownFolderShell.Open(Guid.Parse(Profile), cancellation.Token,
            _ => throw new Xunit.Sdk.XunitException("Cancelled launch reached Shell.")));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task PipeGuidOnlyDuplicateReturnsSameResponseWithoutOpeningExplorer(bool fail)
    {
        var settings = Settings();
        var groups = new GroupController(settings);
        var calls = 0;
        var service = new ItemLaunchService(openKnownFolder: (id, token) => KnownFolderShell.Open(id, token, _ =>
        {
            Interlocked.Increment(ref calls);
            if (fail) throw new Win32Exception(5);
        }));
        var name = "JumpListLauncher.c2c2a-test." + Guid.NewGuid();
        await using var server = new IpcV2Server(new((request, token) =>
            Task.FromResult(IpcV2Dispatcher.RunItem(groups, request, service, token))), _ => { }, name) { Ready = true };
        var requestId = Guid.NewGuid();
        for (var i = 0; i < 2; i++)
        {
            using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await client.ConnectAsync(deadline.Token);
            await IpcV2Protocol.WriteAsync(client, IpcV2ProtocolTests.Hello(), deadline.Token);
            using var hello = await IpcV2Protocol.ReadAsync(client, new(), deadline.Token);
            await IpcV2Protocol.WriteAsync(client, IpcV2ProtocolTests.Request("RunItem", requestId,
                new { itemId = settings.Items[0].Id }), deadline.Token);
            using var reply = await IpcV2Protocol.ReadAsync(client, new(), deadline.Token);
            Assert.Equal(fail ? "failed" : "accepted", reply.RootElement.GetProperty("status").GetString());
            if (fail) Assert.Equal("AccessDenied", reply.RootElement.GetProperty("error").GetProperty("code").GetString());
        }
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task DuplicateRequestCachesShellAcceptanceOrFailure(bool fail)
    {
        var calls = 0;
        var settings = Settings();
        var service = new ItemLaunchService(openKnownFolder: (id, token) => KnownFolderShell.Open(id, token, _ =>
        {
            Interlocked.Increment(ref calls);
            if (fail) throw new Win32Exception(5);
        }));
        var dispatcher = new IpcV2Dispatcher((request, token) => Task.FromResult(service.Launch(settings, request, token)));
        var request = Request();
        var first = await dispatcher.DispatchAsync(request, default);
        Assert.Equal(fail ? "failed" : "accepted", first.Status);
        Assert.Equal(first, await dispatcher.DispatchAsync(request, default));
        Assert.Equal("InvalidRequestId", (await dispatcher.DispatchAsync(request with { ItemId = Guid.NewGuid() }, default)).Error!.Code);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task InFlightDuplicateDoesNotResolveOrExecuteAgain()
    {
        using var started = new ManualResetEventSlim();
        using var finish = new ManualResetEventSlim();
        var calls = 0;
        var service = new ItemLaunchService(openKnownFolder: (_, _) =>
        {
            Interlocked.Increment(ref calls);
            started.Set();
            if (!finish.Wait(TimeSpan.FromSeconds(8))) throw new TimeoutException("Test release timed out.");
        });
        var dispatcher = new IpcV2Dispatcher((request, token) => Task.Run(() => service.Launch(Settings(), request, token)));
        var request = Request();
        var first = dispatcher.DispatchAsync(request, default);
        try
        {
            Assert.True(started.Wait(TimeSpan.FromSeconds(5)));
            Assert.Equal("Busy", (await dispatcher.DispatchAsync(request, default)).Error!.Code);
            Assert.Equal(1, calls);
        }
        finally { finish.Set(); }
        Assert.Equal("accepted", (await first).Status);
        Assert.Equal(await first, await dispatcher.DispatchAsync(request, default));
        Assert.Equal(1, calls);
    }

    [DllImport("ole32.dll")] private static extern int CoInitializeEx(IntPtr reserved, uint flags);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, IntPtr context, out IntPtr pidl, uint mask, out uint attributes);
}
