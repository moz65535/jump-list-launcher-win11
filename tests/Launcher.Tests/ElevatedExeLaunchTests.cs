using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace Launcher.Tests;

[Collection("IPC")]
public sealed class ElevatedExeLaunchTests
{
    internal static LauncherSettings Settings()
    {
        var basis = M2Settings.Create();
        return basis with { Items = [basis.Items[0] with
        {
            TargetType = TargetType.Executable, Target = IpcIntegrationTests.Helper,
            Arguments = "\"two words\" 日本語 \"& | >\"", WorkingDirectory = IpcIntegrationTests.Root,
            RunAsAdministrator = true
        }] };
    }
    internal static IpcRequest Request() => new(Guid.NewGuid(), "RunItem", M2Settings.ItemIds[0]);
    private static ItemLaunchService NeverStart() => new(_ => throw new Xunit.Sdk.XunitException("Rejected settings reached OS start."));

    private sealed class OwnedProcess : Process
    {
        internal bool Released;
        protected override void Dispose(bool disposing) { Released = true; base.Dispose(disposing); }
    }

    [Theory]
    [InlineData(false, LaunchWindowState.Normal)] [InlineData(false, LaunchWindowState.Minimized)]
    [InlineData(false, LaunchWindowState.Maximized)] [InlineData(true, LaunchWindowState.Normal)]
    [InlineData(true, LaunchWindowState.Minimized)] [InlineData(true, LaunchWindowState.Maximized)]
    public void NormalAndElevatedExePreserveConfiguredFieldsAndReleaseHandle(bool administrator, LaunchWindowState window)
    {
        var settings = Settings();
        var item = settings.Items[0] with { RunAsAdministrator = administrator, WindowState = window };
        var process = new OwnedProcess();
        var calls = 0;
        var service = new ItemLaunchService(info =>
        {
            calls++;
            Assert.Equal(item.Target, info.FileName);
            Assert.Equal(administrator, info.UseShellExecute);
            Assert.Equal(administrator ? "runas" : "", info.Verb);
            Assert.Equal(item.Arguments, info.Arguments);
            Assert.Empty(info.ArgumentList);
            Assert.Equal(item.WorkingDirectory, info.WorkingDirectory);
            Assert.Equal(window switch
            {
                LaunchWindowState.Minimized => ProcessWindowStyle.Minimized,
                LaunchWindowState.Maximized => ProcessWindowStyle.Maximized,
                _ => ProcessWindowStyle.Normal
            }, info.WindowStyle);
            Assert.False(info.ErrorDialog);
            Assert.False(info.RedirectStandardInput);
            Assert.False(info.RedirectStandardOutput);
            Assert.False(info.RedirectStandardError);
            Assert.Equal("", info.UserName);
            Assert.False(process.Released);
            return process;
        });
        var request = Request();
        Assert.Equal(IpcReply.Accepted(request.RequestId), service.Launch(settings with { Items = [item] }, request));
        Assert.Equal(1, calls);
        Assert.True(process.Released);
    }

    [Theory]
    [InlineData(null)] [InlineData("")]
    public void EmptyWorkingDirectoryDefaultsToExeDirectory(string? directory)
    {
        var settings = Settings();
        var item = settings.Items[0] with { WorkingDirectory = directory };
        var service = new ItemLaunchService(info => { Assert.Equal(Path.GetDirectoryName(item.Target), info.WorkingDirectory); return null; });
        Assert.Equal("accepted", service.Launch(settings with { Items = [item] }, Request()).Status);
    }

    [Theory]
    [InlineData(false, "failed")] [InlineData(true, "accepted")]
    public void NoReturnedProcessUsesTheCorrectCreateProcessOrShellContract(bool administrator, string status)
    {
        var settings = Settings();
        var request = Request();
        var reply = new ItemLaunchService(_ => null).Launch(settings with { Items = [settings.Items[0] with { RunAsAdministrator = administrator }] }, request);
        Assert.Equal(status, reply.Status);
        Assert.Equal(request.RequestId, reply.RequestId);
        if (administrator) Assert.Null(reply.Error);
        else Assert.Equal("LaunchFailed", reply.Error!.Code);
    }

    [Theory]
    [InlineData(1223, "UacCancelled")] [InlineData(5, "AccessDenied")]
    [InlineData(2, "TargetNotFound")] [InlineData(3, "TargetNotFound")]
    [InlineData(193, "LaunchFailed")] [InlineData(740, "LaunchFailed")] [InlineData(1155, "LaunchFailed")]
    public void ShellErrorsAreClassifiedWithoutOrdinaryPrivilegeFallback(int error, string code)
    {
        var calls = 0;
        var service = new ItemLaunchService(info =>
        {
            calls++;
            Assert.True(info.UseShellExecute);
            Assert.Equal("runas", info.Verb);
            throw new Win32Exception(error);
        });
        var request = Request();
        var reply = service.Launch(Settings(), request);
        Assert.Equal("failed", reply.Status);
        Assert.Equal(code, reply.Error!.Code);
        Assert.Equal(request.RequestId, reply.RequestId);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("invalid", "LaunchFailed")] [InlineData("argument", "LaunchFailed")]
    [InlineData("io", "LaunchFailed")] [InlineData("access", "AccessDenied")]
    public void ManagedErrorsAreNotAccepted(string kind, string code)
    {
        var calls = 0;
        var service = new ItemLaunchService(_ =>
        {
            calls++;
            throw kind switch
            {
                "invalid" => new InvalidOperationException(), "argument" => new ArgumentException(),
                "io" => new IOException(), _ => (Exception)new UnauthorizedAccessException()
            };
        });
        var reply = service.Launch(Settings(), Request());
        Assert.Equal("failed", reply.Status);
        Assert.Equal(code, reply.Error!.Code);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void InvalidExeAndLaunchSettingsNeverReachShell()
    {
        var settings = Settings();
        var item = settings.Items[0];
        foreach (var invalid in new[]
        {
            item with { Target = null! }, item with { Target = "" }, item with { Target = "relative.exe" },
            item with { Target = "shell:AppsFolder" }, item with { Target = "https://example.com" },
            item with { Target = item.Target + "\0" }, item with { Target = Path.ChangeExtension(item.Target, ".lnk") },
            item with { Arguments = null! }, item with { Arguments = "before\0after" },
            item with { Arguments = new string('x', 32767) }, item with { WorkingDirectory = "." },
            item with { WorkingDirectory = "directory\0" }, item with { WorkingDirectory = Path.Combine(IpcIntegrationTests.Root, "absent-" + Guid.NewGuid()) },
            item with { WindowState = (LaunchWindowState)99 }, item with { ShortcutMode = ShortcutMode.Import },
            item with { ShortcutMode = (ShortcutMode)99 }, item with { SourceShortcutPath = "source.lnk" }
        })
        {
            var reply = NeverStart().Launch(settings with { Items = [invalid] }, Request());
            Assert.Equal("rejected", reply.Status);
            Assert.Equal("LaunchRejected", reply.Error!.Code);
        }
        var missing = item with { Target = Path.Combine(IpcIntegrationTests.Root, "absent-" + Guid.NewGuid() + ".exe") };
        var missingReply = NeverStart().Launch(settings with { Items = [missing] }, Request());
        Assert.Equal("rejected", missingReply.Status);
        Assert.Equal("TargetNotFound", missingReply.Error!.Code);
    }

    [Theory]
    [InlineData(TargetType.Shortcut)] [InlineData(TargetType.Uri)] [InlineData(TargetType.InternetShortcut)]
    [InlineData(TargetType.Folder)] [InlineData(TargetType.KnownFolder)] [InlineData(TargetType.ShellItem)]
    public void NonExeAndImportedShortcutAdministratorRequestsRemainRejected(TargetType type)
    {
        var settings = Settings();
        var item = settings.Items[0] with { TargetType = type,
            ShortcutMode = type == TargetType.Shortcut ? ShortcutMode.Import : ShortcutMode.Reference };
        var reply = NeverStart().Launch(settings with { Items = [item] }, Request());
        Assert.Equal("rejected", reply.Status);
        Assert.Equal("LaunchRejected", reply.Error!.Code);
    }

    [Fact]
    public void IdentityAndEnabledChecksStillPrecedeElevation()
    {
        var settings = Settings();
        Assert.Equal("InvalidItemId", NeverStart().Launch(settings, Request() with { ItemId = null }).Error!.Code);
        Assert.Equal("ItemNotFound", NeverStart().Launch(settings, Request() with { ItemId = Guid.NewGuid() }).Error!.Code);
        Assert.Equal("ItemDisabled", NeverStart().Launch(settings with { Items = [settings.Items[0] with { Enabled = false }] }, Request()).Error!.Code);
        Assert.Equal("LaunchRejected", NeverStart().Launch(settings with { Groups = settings.Groups.Select(g => g with { Enabled = false }).ToArray() }, Request()).Error!.Code);
    }

    [Fact]
    public void PreCancelledRequestNeverStartsElevationAndFlagStaysInSettingsOnly()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => NeverStart().Launch(Settings(), Request(), cancellation.Token));
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(IpcV2ProtocolTests.Request("RunItem",
            payload: new { itemId = M2Settings.ItemIds[0], runAsAdministrator = true })));
        Assert.Throws<IpcV2Exception>(() => IpcV2Protocol.Request(json.RootElement));
        var settings = Settings();
        var restored = JsonSerializer.Deserialize<LauncherSettings>(JsonSerializer.Serialize(settings, JsonSettingsStore.JsonOptions), JsonSettingsStore.JsonOptions)!;
        SettingsValidation.EnsureValid(restored);
        Assert.True(restored.Items[0].RunAsAdministrator);
        Assert.Equal(1, restored.SchemaVersion);
    }
}
