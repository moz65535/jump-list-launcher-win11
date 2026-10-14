using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;

namespace Launcher.Tests;

[Collection("IPC")]
public sealed class FolderLaunchTests : IDisposable
{
    private readonly string directory = Path.Combine(IpcIntegrationTests.Root, "artifacts", "test-data",
        "launch-c2c1-" + Guid.NewGuid().ToString("N"));

    private LauncherSettings Settings(string name = "folder")
    {
        var target = Path.Combine(directory, name);
        Directory.CreateDirectory(target);
        var basis = M2Settings.Create();
        var settings = basis with { Items = [basis.Items[0] with
            { TargetType = TargetType.Folder, Target = target, Arguments = "", WorkingDirectory = null }] };
        SettingsValidation.EnsureValid(settings);
        return settings;
    }

    private static IpcRequest Request() => new(Guid.NewGuid(), "RunItem", M2Settings.ItemIds[0]);
    private static ItemLaunchService NeverStart() => new(_ => throw new Xunit.Sdk.XunitException("Rejected folder reached Shell start."));

    private static void AssertShellRequest(ProcessStartInfo info, string target)
    {
        Assert.Equal(target, info.FileName);
        Assert.True(info.UseShellExecute);
        Assert.Equal("", info.Arguments);
        Assert.Empty(info.ArgumentList);
        Assert.Equal("", info.WorkingDirectory);
        Assert.Equal("", info.Verb);
        Assert.Equal(ProcessWindowStyle.Normal, info.WindowStyle);
        Assert.False(info.ErrorDialog);
    }

    [Theory]
    [InlineData("folder", false)] [InlineData("日本語 and spaces", false)]
    [InlineData("folder.url", true)]
    public void ExistingLocalFolderIsPassedUnchangedAndShellAcceptanceDoesNotRequireProcess(string name, bool returnProcess)
    {
        var settings = Settings(name);
        var request = Request();
        var calls = 0;
        var service = new ItemLaunchService(readShortcut: _ => throw new Xunit.Sdk.XunitException("Folder reached shortcut reader."),
            start: info =>
            {
                calls++;
                AssertShellRequest(info, settings.Items[0].Target);
                return returnProcess ? new Process() : null;
            });
        Assert.Equal(IpcReply.Accepted(request.RequestId), service.Launch(settings, request));
        Assert.Equal(1, calls);
        Assert.Equal(TargetType.Folder, settings.Items[0].TargetType);
    }

    [Theory]
    [InlineData(@"\\server\share")]
    [InlineData(@"\\server\share\日本語 and spaces")]
    [InlineData(@"\\server\share\folder\")]
    public void UncPathUsesSameFolderValidationAndShellRequestWithoutNetworkAccess(string target)
    {
        var settings = Settings();
        settings = settings with { Items = [settings.Items[0] with { Target = target }] };
        var checks = 0;
        var starts = 0;
        var service = new ItemLaunchService(directoryExists: path =>
        {
            checks++;
            Assert.Equal(target, path);
            return true;
        }, start: info => { starts++; AssertShellRequest(info, target); return null; });
        Assert.Equal("accepted", service.Launch(settings, Request()).Status);
        Assert.Equal(1, checks);
        Assert.Equal(1, starts);
    }

    [Fact]
    public void MissingOrInaccessibleUncFolderIsRejectedBeforeShell()
    {
        var settings = Settings();
        var target = @"\\server\share\missing";
        var service = new ItemLaunchService(directoryExists: path => { Assert.Equal(target, path); return false; },
            start: _ => throw new Xunit.Sdk.XunitException("Unavailable UNC reached Shell."));
        var reply = service.Launch(settings with { Items = [settings.Items[0] with { Target = target }] }, Request());
        Assert.Equal("rejected", reply.Status);
        Assert.Equal("TargetNotFound", reply.Error!.Code);
    }

    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData(" ")]
    [InlineData("relative")] [InlineData(@".\folder")] [InlineData(@"C:folder")]
    [InlineData(@"\root-relative")] [InlineData("shell:Desktop")]
    [InlineData("https://example.com")]
    [InlineData("nul")] [InlineData("newline")] [InlineData("tab")] [InlineData("delete")]
    public void InvalidFolderPathIsRejectedBeforeExistenceCheck(string? target)
    {
        var settings = Settings();
        target = target switch
        {
            "nul" => settings.Items[0].Target + "\0",
            "newline" => settings.Items[0].Target + "\n",
            "tab" => settings.Items[0].Target + "\t",
            "delete" => settings.Items[0].Target + "\u007f",
            _ => target
        };
        var service = new ItemLaunchService(directoryExists: _ => throw new Xunit.Sdk.XunitException("Invalid path reached filesystem check."),
            start: _ => throw new Xunit.Sdk.XunitException("Invalid path reached Shell."));
        AssertRejected(service, settings, settings.Items[0] with { Target = target! });
    }

    [Theory]
    [InlineData("missing")] [InlineData("file.txt")] [InlineData("file.exe")]
    public void MissingFolderOrFileNeverReachesShell(string name)
    {
        var settings = Settings();
        var target = Path.Combine(directory, name);
        if (name != "missing") File.WriteAllText(target, "file, not directory");
        var reply = NeverStart().Launch(settings with { Items = [settings.Items[0] with { Target = target }] }, Request());
        Assert.Equal("rejected", reply.Status);
        Assert.Equal("TargetNotFound", reply.Error!.Code);
    }

    [Fact]
    public void ConflictingSettingsAreRejectedBeforeExistenceCheck()
    {
        var settings = Settings();
        var item = settings.Items[0];
        var service = new ItemLaunchService(directoryExists: _ => throw new Xunit.Sdk.XunitException("Invalid settings reached filesystem check."),
            start: _ => throw new Xunit.Sdk.XunitException("Invalid settings reached Shell."));
        foreach (var invalid in new[]
        {
            item with { Arguments = "argument" }, item with { Arguments = null! }, item with { Arguments = "\0" },
            item with { WorkingDirectory = directory }, item with { WorkingDirectory = "." },
            item with { WindowState = LaunchWindowState.Minimized }, item with { WindowState = LaunchWindowState.Maximized },
            item with { WindowState = (LaunchWindowState)99 }, item with { RunAsAdministrator = true },
            item with { ShortcutMode = ShortcutMode.Import }, item with { ShortcutMode = (ShortcutMode)99 },
            item with { SourceShortcutPath = item.Target }
        }) AssertRejected(service, settings, invalid);
    }

    private static void AssertRejected(ItemLaunchService service, LauncherSettings settings, LauncherItem item)
    {
        var reply = service.Launch(settings with { Items = [item] }, Request());
        Assert.Equal("rejected", reply.Status);
        Assert.Equal("LaunchRejected", reply.Error!.Code);
    }

    [Fact]
    public void EmptyOptionalSettingsAreAccepted()
    {
        var settings = Settings();
        var item = settings.Items[0] with { WorkingDirectory = "", SourceShortcutPath = "" };
        var service = new ItemLaunchService(info => { AssertShellRequest(info, item.Target); return null; });
        Assert.Equal("accepted", service.Launch(settings with { Items = [item] }, Request()).Status);
    }

    [Fact]
    public void IdentityAndEnabledChecksPrecedeFilesystemAndShell()
    {
        var settings = Settings();
        var service = new ItemLaunchService(directoryExists: _ => throw new Xunit.Sdk.XunitException("Invalid item reached filesystem check."), start: null);
        Assert.Equal("InvalidItemId", service.Launch(settings, Request() with { ItemId = null }).Error!.Code);
        Assert.Equal("InvalidItemId", service.Launch(settings, Request() with { ItemId = Guid.Empty }).Error!.Code);
        Assert.Equal("ItemNotFound", service.Launch(settings, Request() with { ItemId = Guid.NewGuid() }).Error!.Code);
        Assert.Equal("ItemDisabled", service.Launch(settings with { Items = [settings.Items[0] with { Enabled = false }] }, Request()).Error!.Code);
        Assert.Equal("LaunchRejected", service.Launch(settings with { Groups = settings.Groups.Select(g => g with { Enabled = false }).ToArray() }, Request()).Error!.Code);
        Assert.Equal("UnsupportedCommand", service.Launch(settings, Request() with { Command = "SelectGroup" }).Error!.Code);
    }

    [Theory]
    [InlineData(2, "TargetNotFound")] [InlineData(3, "TargetNotFound")]
    [InlineData(5, "AccessDenied")] [InlineData(1155, "LaunchFailed")]
    [InlineData(740, "LaunchFailed")] [InlineData(1223, "UacCancelled")]
    public void OsShellFailuresUseC2bIpcContract(int error, string code)
    {
        var request = Request();
        var reply = new ItemLaunchService(_ => throw new Win32Exception(error)).Launch(Settings(), request);
        Assert.Equal(request.RequestId, reply.RequestId);
        Assert.Equal("failed", reply.Status);
        Assert.Equal(code, reply.Error!.Code);
    }

    [Theory]
    [InlineData("invalid", "LaunchFailed")] [InlineData("argument", "LaunchFailed")]
    [InlineData("io", "LaunchFailed")] [InlineData("access", "AccessDenied")]
    public void ManagedShellFailuresAreNotAccepted(string kind, string code)
    {
        var service = new ItemLaunchService(_ => throw (kind switch
        {
            "invalid" => new InvalidOperationException(), "argument" => new ArgumentException(),
            "io" => new IOException(), _ => (Exception)new UnauthorizedAccessException()
        }));
        var reply = service.Launch(Settings(), Request());
        Assert.Equal("failed", reply.Status);
        Assert.Equal(code, reply.Error!.Code);
    }

    [Fact]
    public void CancellationAfterFolderCheckPreventsShellStart()
    {
        var settings = Settings();
        using var cancellation = new CancellationTokenSource();
        var service = new ItemLaunchService(directoryExists: _ => { cancellation.Cancel(); return true; },
            start: _ => throw new Xunit.Sdk.XunitException("Cancelled folder reached Shell."));
        Assert.Throws<OperationCanceledException>(() => service.Launch(settings, Request(), cancellation.Token));
        Assert.Throws<OperationCanceledException>(() => NeverStart().Launch(settings, Request(), cancellation.Token));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task PipeGuidOnlyDuplicateCachesAcceptanceOrFailureWithoutOpeningExplorer(bool fail)
    {
        var settings = Settings("日本語 and spaces");
        var store = new JsonSettingsStore(directory, _ => { });
        Assert.True(store.Save(settings).Success);
        var groups = new GroupController(store.Load().Settings!);
        var calls = 0;
        var service = new ItemLaunchService(info =>
        {
            calls++;
            AssertShellRequest(info, settings.Items[0].Target);
            if (fail) throw new Win32Exception(5);
            return null;
        });
        var name = "JumpListLauncher.c2c1-test." + Guid.NewGuid();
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
            await IpcV2Protocol.WriteAsync(client, IpcV2ProtocolTests.Request("RunItem", requestId, new { itemId = settings.Items[0].Id }), deadline.Token);
            using var reply = await IpcV2Protocol.ReadAsync(client, new(), deadline.Token);
            Assert.Equal(fail ? "failed" : "accepted", reply.RootElement.GetProperty("status").GetString());
            if (fail) Assert.Equal("AccessDenied", reply.RootElement.GetProperty("error").GetProperty("code").GetString());
        }
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task InFlightDuplicateCannotOpenFolderAgain()
    {
        var groups = new GroupController(Settings());
        using var started = new ManualResetEventSlim();
        using var finish = new ManualResetEventSlim();
        var calls = 0;
        var service = new ItemLaunchService(_ =>
        {
            Interlocked.Increment(ref calls);
            started.Set();
            if (!finish.Wait(TimeSpan.FromSeconds(8))) throw new TimeoutException("Folder test release timed out.");
            return null;
        });
        var dispatcher = new IpcV2Dispatcher((request, token) => Task.Run(() => IpcV2Dispatcher.RunItem(groups, request, service, token)));
        var request = Request();
        var first = dispatcher.DispatchAsync(request, default);
        try
        {
            Assert.True(started.Wait(TimeSpan.FromSeconds(5)));
            Assert.Equal("Busy", (await dispatcher.DispatchAsync(request, default)).Error!.Code);
            Assert.Equal(1, calls);
        }
        finally { finish.Set(); }
        Assert.Equal(IpcReply.Accepted(request.RequestId), await first);
        Assert.Equal(await first, await dispatcher.DispatchAsync(request, default));
        Assert.Equal("InvalidRequestId", (await dispatcher.DispatchAsync(request with { ItemId = Guid.NewGuid() }, default)).Error!.Code);
        Assert.Equal(1, calls);
    }

    public void Dispose()
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
}
