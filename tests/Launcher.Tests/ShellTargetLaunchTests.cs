using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;

namespace Launcher.Tests;

[Collection("IPC")]
public sealed class ShellTargetLaunchTests : IDisposable
{
    private readonly string directory = Path.Combine(IpcIntegrationTests.Root, "artifacts", "test-data",
        "launch-c2b-" + Guid.NewGuid().ToString("N"), "spaces 日本語");

    private LauncherSettings Settings(TargetType type = TargetType.Uri, string target = "https://example.com")
    {
        var basis = M2Settings.Create();
        if (type == TargetType.InternetShortcut)
        {
            Directory.CreateDirectory(directory);
            target = Path.Combine(directory, "参照.URL");
            // Deliberately not a parsed InternetShortcut: only the OS may interpret the contents.
            File.WriteAllBytes(target, [0xff, 0, 1, 2]);
        }
        var settings = basis with { Items = [basis.Items[0] with
            { TargetType = type, Target = target, Arguments = "", WorkingDirectory = null }] };
        SettingsValidation.EnsureValid(settings);
        return settings;
    }

    private static IpcRequest Request() => new(Guid.NewGuid(), "RunItem", M2Settings.ItemIds[0]);
    private static ItemLaunchService NeverStart() => new(_ => throw new Xunit.Sdk.XunitException("Rejected target reached Shell."));

    [Theory]
    [InlineData("http://example.com")]
    [InlineData("https://example.com/a%20b?q=One%2fTwo#Fragment")]
    [InlineData("mailto:user@example.com")]
    [InlineData("steam://rungameid/12345")]
    [InlineData("ms-settings:display")]
    [InlineData("future-launcher+v2.1://opaque/value")]
    [InlineData("future-launcher:opaque-value")]
    [InlineData("HTTPS://example.com/CaseSensitive")]
    public void UriIsPassedUnchangedToShellAndNullIsAccepted(string target)
    {
        var settings = Settings(target: target);
        var request = Request();
        var calls = 0;
        var service = new ItemLaunchService(info =>
        {
            calls++;
            AssertShellRequest(info, target);
            return null;
        });
        Assert.Equal(IpcReply.Accepted(request.RequestId), service.Launch(settings, request));
        Assert.Equal(1, calls);
        Assert.Equal(target, settings.Items[0].Target);
    }

    private static void AssertShellRequest(ProcessStartInfo info, string target)
    {
        Assert.True(info.UseShellExecute);
        Assert.Equal(target, info.FileName);
        Assert.Equal("", info.Arguments);
        Assert.Empty(info.ArgumentList);
        Assert.Equal("", info.WorkingDirectory);
        Assert.Equal(ProcessWindowStyle.Normal, info.WindowStyle);
        Assert.Equal("", info.Verb);
        Assert.False(info.ErrorDialog);
    }

    [Fact]
    public void UrlFileUsesAssociationWithoutReadingItsContents()
    {
        var settings = Settings(TargetType.InternetShortcut);
        var request = Request();
        var service = new ItemLaunchService(readShortcut: _ => throw new Xunit.Sdk.XunitException(".url reached link reader."),
            start: info => { AssertShellRequest(info, settings.Items[0].Target); return new Process(); });
        Assert.Equal(IpcReply.Accepted(request.RequestId), service.Launch(settings, request));
    }

    [Theory]
    [InlineData("")] [InlineData("example.com")] [InlineData("//example.com")]
    [InlineData(":value")] [InlineData("1bad:value")] [InlineData("bad_scheme:value")]
    [InlineData(" https://example.com")] [InlineData("https://example.com ")]
    [InlineData("custom:two words")] [InlineData("custom:bad%xy")]
    [InlineData("custom:before\0after")] [InlineData("custom:before\r\nafter")]
    [InlineData("custom:before\tafter")] [InlineData("custom:before\u007fafter")]
    [InlineData("custom:before\u0085after")]
    [InlineData("C:\\Windows\\notepad.exe")]
    public void InvalidUriNeverReachesShell(string target)
    {
        var settings = Settings();
        AssertRejected(settings, settings.Items[0] with { Target = target });
    }

    [Fact]
    public void OversizedUriNeverReachesShell()
    {
        var settings = Settings();
        AssertRejected(settings, settings.Items[0] with { Target = "custom:" + new string('x', SettingsValidation.MaximumTextLength) });
    }

    [Theory]
    [InlineData("relative.url", "LaunchRejected")] [InlineData("wrong.lnk", "LaunchRejected")]
    [InlineData("directory.url", "TargetNotFound")] [InlineData("nul.url\0", "LaunchRejected")]
    [InlineData("control\n.url", "LaunchRejected")]
    public void InvalidUrlPathNeverReachesShell(string path, string code)
    {
        var settings = Settings(TargetType.InternetShortcut);
        if (path != "relative.url") path = Path.Combine(directory, path);
        if (path.EndsWith("directory.url")) Directory.CreateDirectory(path);
        var reply = NeverStart().Launch(settings with { Items = [settings.Items[0] with { Target = path }] }, Request());
        Assert.Equal("rejected", reply.Status);
        Assert.Equal(code, reply.Error!.Code);
    }

    [Fact]
    public void MissingUrlFileNeverReachesShell()
    {
        var settings = Settings(TargetType.InternetShortcut);
        File.Delete(settings.Items[0].Target);
        var reply = NeverStart().Launch(settings, Request());
        Assert.Equal("rejected", reply.Status);
        Assert.Equal("TargetNotFound", reply.Error!.Code);
    }

    [Theory]
    [InlineData(TargetType.Uri)] [InlineData(TargetType.InternetShortcut)]
    public void UnsupportedSettingsAreExplicitlyRejected(TargetType type)
    {
        var settings = Settings(type);
        var item = settings.Items[0];
        foreach (var invalid in new[]
        {
            item with { Arguments = "argument" }, item with { Arguments = null! },
            item with { WorkingDirectory = directory }, item with { WorkingDirectory = "." },
            item with { WindowState = LaunchWindowState.Minimized }, item with { WindowState = LaunchWindowState.Maximized },
            item with { WindowState = (LaunchWindowState)99 }, item with { RunAsAdministrator = true },
            item with { ShortcutMode = ShortcutMode.Import }, item with { ShortcutMode = (ShortcutMode)99 },
            item with { SourceShortcutPath = item.Target }
        }) AssertRejected(settings, invalid);
    }

    private static void AssertRejected(LauncherSettings settings, LauncherItem item)
    {
        var reply = NeverStart().Launch(settings with { Items = [item] }, Request());
        Assert.Equal("rejected", reply.Status);
        Assert.Equal("LaunchRejected", reply.Error!.Code);
    }

    [Theory]
    [InlineData(TargetType.Uri)] [InlineData(TargetType.InternetShortcut)]
    public void IdentityEnabledAndCancellationChecksPrecedeShell(TargetType type)
    {
        var settings = Settings(type);
        var service = NeverStart();
        Assert.Equal("InvalidItemId", service.Launch(settings, Request() with { ItemId = null }).Error!.Code);
        Assert.Equal("InvalidItemId", service.Launch(settings, Request() with { ItemId = Guid.Empty }).Error!.Code);
        Assert.Equal("ItemNotFound", service.Launch(settings, Request() with { ItemId = Guid.NewGuid() }).Error!.Code);
        Assert.Equal("ItemDisabled", service.Launch(settings with { Items = [settings.Items[0] with { Enabled = false }] }, Request()).Error!.Code);
        Assert.Equal("LaunchRejected", service.Launch(settings with { Groups = settings.Groups.Select(g => g with { Enabled = false }).ToArray() }, Request()).Error!.Code);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => service.Launch(settings, Request(), cancellation.Token));
    }

    [Theory]
    [InlineData(2, "TargetNotFound")] [InlineData(3, "TargetNotFound")]
    [InlineData(5, "AccessDenied")] [InlineData(1155, "LaunchFailed")]
    [InlineData(740, "LaunchFailed")] [InlineData(1223, "UacCancelled")]
    public void ShellErrorsUseExistingIpcFailureCodes(int error, string code)
    {
        foreach (var type in new[] { TargetType.Uri, TargetType.InternetShortcut })
        {
            var reply = new ItemLaunchService(_ => throw new Win32Exception(error)).Launch(Settings(type), Request());
            Assert.Equal("failed", reply.Status);
            Assert.Equal(code, reply.Error!.Code);
        }
    }

    [Theory]
    [InlineData("invalid", "LaunchFailed")] [InlineData("argument", "LaunchFailed")]
    [InlineData("io", "LaunchFailed")] [InlineData("access", "AccessDenied")]
    public void ManagedShellFailuresAreNotAccepted(string kind, string code)
    {
        foreach (var type in new[] { TargetType.Uri, TargetType.InternetShortcut })
        {
            var service = new ItemLaunchService(_ => throw (kind switch
            {
                "invalid" => new InvalidOperationException(), "argument" => new ArgumentException(),
                "io" => new IOException(), _ => (Exception)new UnauthorizedAccessException()
            }));
            var reply = service.Launch(Settings(type), Request());
            Assert.Equal("failed", reply.Status);
            Assert.Equal(code, reply.Error!.Code);
        }
    }

    [Theory]
    [InlineData(TargetType.Uri, false)] [InlineData(TargetType.Uri, true)]
    [InlineData(TargetType.InternetShortcut, false)] [InlineData(TargetType.InternetShortcut, true)]
    public async Task PipeGuidOnlyDuplicateCachesShellAcceptanceOrFailure(TargetType type, bool fail)
    {
        var settings = Settings(type);
        var store = new JsonSettingsStore(directory, _ => { });
        Assert.True(store.Save(settings).Success);
        var groups = new GroupController(store.Load().Settings!);
        var calls = 0;
        var service = new ItemLaunchService(info =>
        {
            calls++;
            AssertShellRequest(info, settings.Items[0].Target);
            if (fail) throw new Win32Exception(1155);
            return null;
        });
        var name = "JumpListLauncher.c2b-test." + Guid.NewGuid();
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
            if (fail) Assert.Equal("LaunchFailed", reply.RootElement.GetProperty("error").GetProperty("code").GetString());
        }
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(TargetType.Uri)] [InlineData(TargetType.InternetShortcut)]
    public async Task InFlightDuplicateCannotStartShellAgain(TargetType type)
    {
        var groups = new GroupController(Settings(type));
        using var started = new ManualResetEventSlim();
        using var finish = new ManualResetEventSlim();
        var calls = 0;
        var service = new ItemLaunchService(_ =>
        {
            Interlocked.Increment(ref calls);
            started.Set();
            if (!finish.Wait(TimeSpan.FromSeconds(8))) throw new TimeoutException("Shell test release timed out.");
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
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("uri")] [InlineData("target")] [InlineData("commandLine")]
    public void ProtocolStillRejectsArbitraryLaunchInputs(string field)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(
            IpcV2ProtocolTests.Request("RunItem", payload: new { itemId = M2Settings.ItemIds[0] })))!;
        node["payload"]![field] = "custom:unregistered-input";
        using var document = System.Text.Json.JsonDocument.Parse(node.ToJsonString());
        Assert.Equal("ProtocolViolation", Assert.Throws<IpcV2Exception>(() => IpcV2Protocol.Request(document.RootElement)).Code);
    }

    public void Dispose()
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
}
