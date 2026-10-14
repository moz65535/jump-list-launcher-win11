using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Launcher.Tests;

[Collection("IPC")]
public sealed class ElevatedShortcutLaunchTests
{
    internal static LauncherSettings Settings(int show = 1)
    {
        var settings = new ShortcutLaunchTests().Settings(show);
        return settings with { Items = [settings.Items[0] with { RunAsAdministrator = true }] };
    }
    internal static IpcRequest Request() => new(Guid.NewGuid(), "RunItem", M2Settings.ItemIds[0]);
    private sealed class OwnedProcess : Process
    {
        internal bool Released;
        protected override void Dispose(bool disposing) { Released = true; base.Dispose(disposing); }
    }

    [Theory]
    [InlineData(false, 1)] [InlineData(false, 7)] [InlineData(false, 3)]
    [InlineData(true, 1)] [InlineData(true, 7)] [InlineData(true, 3)]
    public void RealLinkUsesItsExeAndSettingsWithExplicitElevationOnly(bool administrator, int show)
    {
        var settings = Settings(show);
        var item = settings.Items[0] with { RunAsAdministrator = administrator };
        settings = settings with { Items = [item] };
        var expected = ShellLinkReader.Read(item.Target);
        var before = File.ReadAllBytes(item.Target);
        var process = new OwnedProcess();
        var calls = 0;
        var request = Request();
        var service = new ItemLaunchService(info =>
        {
            calls++;
            Assert.Equal(expected.Target, info.FileName);
            Assert.NotEqual(item.Target, info.FileName);
            Assert.Equal(administrator, info.UseShellExecute);
            Assert.Equal(administrator ? "runas" : "", info.Verb);
            Assert.Equal(expected.Arguments, info.Arguments);
            Assert.Empty(info.ArgumentList);
            Assert.Equal(expected.WorkingDirectory, info.WorkingDirectory);
            Assert.Equal(show switch { 7 => ProcessWindowStyle.Minimized, 3 => ProcessWindowStyle.Maximized, _ => ProcessWindowStyle.Normal }, info.WindowStyle);
            Assert.False(info.RedirectStandardOutput);
            Assert.False(info.ErrorDialog);
            return process;
        });
        Assert.Equal(IpcReply.Accepted(request.RequestId), service.Launch(settings, request));
        Assert.Equal(1, calls);
        Assert.True(process.Released);
        Assert.Equal(before, File.ReadAllBytes(item.Target));
        Assert.Equal(TargetType.Shortcut, item.TargetType);
        Assert.Equal("", item.Arguments);
        Assert.Null(item.WorkingDirectory);
        Assert.Equal(LaunchWindowState.Normal, item.WindowState);
    }

    [Fact]
    public void ElevatedLinkAcceptsNullProcessAndEmptyLinkCwdDefaultsToExeDirectory()
    {
        var settings = Settings();
        var link = ShellLinkReader.Read(settings.Items[0].Target);
        ShortcutLaunchTests.CreateLink(settings.Items[0].Target, link.Target, link.Arguments);
        var calls = 0;
        var reply = new ItemLaunchService(info =>
        {
            calls++;
            Assert.True(info.UseShellExecute);
            Assert.Equal("runas", info.Verb);
            Assert.Equal(Path.GetDirectoryName(link.Target), info.WorkingDirectory);
            return null;
        }).Launch(settings, Request());
        Assert.Equal("accepted", reply.Status);
        Assert.Null(reply.Error);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(1223, "UacCancelled")] [InlineData(5, "AccessDenied")]
    [InlineData(2, "TargetNotFound")] [InlineData(3, "TargetNotFound")]
    [InlineData(87, "LaunchFailed")] [InlineData(740, "LaunchFailed")]
    public void ElevatedOsErrorsAreFailedLoggedAndNeverFallBack(int error, string code)
    {
        var calls = 0;
        var messages = new List<string>();
        var reply = new ItemLaunchService(info =>
        {
            calls++;
            Assert.True(info.UseShellExecute);
            Assert.Equal("runas", info.Verb);
            throw new Win32Exception(error);
        }, messages.Add).Launch(Settings(), Request());
        Assert.Equal("failed", reply.Status);
        Assert.Equal(code, reply.Error!.Code);
        Assert.Equal(1, calls);
        Assert.Contains(messages, line => line.Contains($"win32={error}"));
    }

    [Theory]
    [InlineData("com", "LaunchRejected")] [InlineData("io", "LaunchRejected")] [InlineData("access", "AccessDenied")]
    public void ReaderErrorsRemainRejectedBeforeAnyUacStart(string kind, string code)
    {
        var service = new ItemLaunchService(readShortcut: _ => throw (kind switch
        {
            "com" => new COMException("controlled read failure"), "io" => new IOException("controlled read failure"),
            _ => (Exception)new UnauthorizedAccessException("controlled read failure")
        }), _ => throw new Xunit.Sdk.XunitException("Read failure reached OS start."));
        var reply = service.Launch(Settings(), Request());
        Assert.Equal("rejected", reply.Status);
        Assert.Equal(code, reply.Error!.Code);
    }

    [Theory]
    [InlineData("access", "AccessDenied")] [InlineData("io", "LaunchFailed")] [InlineData("invalid", "LaunchFailed")]
    public void StartExceptionsAreFailedRatherThanShortcutParseRejections(string kind, string code)
    {
        var calls = 0;
        var service = new ItemLaunchService(info =>
        {
            Assert.True(info.UseShellExecute);
            calls++;
            throw kind switch
            {
                "access" => new UnauthorizedAccessException("controlled OS failure"),
                "io" => new IOException("controlled OS failure"),
                _ => (Exception)new InvalidOperationException("controlled OS failure")
            };
        });
        var reply = service.Launch(Settings(), Request());
        Assert.Equal("failed", reply.Status);
        Assert.Equal(code, reply.Error!.Code);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("arguments")] [InlineData("directory")] [InlineData("window")]
    [InlineData("source")] [InlineData("import")] [InlineData("unknownMode")]
    public void ElevatedLinkStillRejectsExternalOverridesBeforeReading(string kind)
    {
        var settings = Settings();
        var item = settings.Items[0];
        item = kind switch
        {
            "arguments" => item with { Arguments = "override" },
            "directory" => item with { WorkingDirectory = IpcIntegrationTests.Root },
            "window" => item with { WindowState = LaunchWindowState.Maximized },
            "source" => item with { SourceShortcutPath = "other.lnk" },
            "import" => item with { ShortcutMode = ShortcutMode.Import },
            _ => item with { ShortcutMode = (ShortcutMode)99 }
        };
        var service = new ItemLaunchService(readShortcut: _ => throw new Xunit.Sdk.XunitException("Override reached COM."),
            _ => throw new Xunit.Sdk.XunitException("Override reached OS start."));
        Assert.Equal("LaunchRejected", service.Launch(settings with { Items = [item] }, Request()).Error!.Code);
    }

    [Theory]
    [InlineData("folder")] [InlineData("nested.lnk")] [InlineData("installer.msi")] [InlineData("shell")]
    [InlineData("relativeExe")] [InlineData("nulExe")] [InlineData("missingExe")]
    [InlineData("nullArguments")] [InlineData("nulArguments")] [InlineData("oversizedArguments")]
    [InlineData("relativeCwd")] [InlineData("missingCwd")] [InlineData("nulCwd")] [InlineData("window")]
    public void ResolvedElevatedLinkRetainsExecutableValidation(string kind)
    {
        var settings = Settings();
        var link = ShellLinkReader.Read(settings.Items[0].Target);
        link = kind switch
        {
            "folder" => link with { Target = IpcIntegrationTests.Root },
            "nested.lnk" or "installer.msi" => link with { Target = Path.Combine(IpcIntegrationTests.Root, kind) },
            "shell" => link with { Target = "shell:AppsFolder" },
            "relativeExe" => link with { Target = "relative.exe" },
            "nulExe" => link with { Target = "bad\0.exe" },
            "missingExe" => link with { Target = Path.Combine(Path.GetDirectoryName(link.Target)!, "missing.exe") },
            "nullArguments" => link with { Arguments = null! },
            "nulArguments" => link with { Arguments = "bad\0" },
            "oversizedArguments" => link with { Arguments = new string('x', 32768) },
            "relativeCwd" => link with { WorkingDirectory = "relative" },
            "missingCwd" => link with { WorkingDirectory = Path.Combine(IpcIntegrationTests.Root, "missing-" + Guid.NewGuid()) },
            "nulCwd" => link with { WorkingDirectory = "bad\0" },
            _ => link with { WindowState = (LaunchWindowState)99 }
        };
        var service = new ItemLaunchService(_ => link, _ => throw new Xunit.Sdk.XunitException("Unsafe resolved link reached OS start."));
        var reply = service.Launch(settings, Request());
        Assert.Equal("rejected", reply.Status);
        Assert.Equal(kind == "missingExe" ? "TargetNotFound" : "LaunchRejected", reply.Error!.Code);
    }

    [Theory]
    [InlineData(0x00001000u)] [InlineData(0x00020000u)] [InlineData(0x00800000u)]
    public void SavedMsiAndSpecialFlagsRemainRejectedWithExternalElevation(uint flag)
    {
        var settings = Settings();
        var path = settings.Items[0].Target;
        var bytes = File.ReadAllBytes(path);
        BitConverter.GetBytes(BitConverter.ToUInt32(bytes, 20) | flag).CopyTo(bytes, 20);
        File.WriteAllBytes(path, bytes);
        Assert.Equal(flag, ShellLinkReader.Read(path).Flags & flag);
        Assert.Equal("LaunchRejected", new ItemLaunchService(_ => throw new Xunit.Sdk.XunitException("Flagged link reached OS start.")).Launch(settings, Request()).Error!.Code);
    }

    [Theory]
    [InlineData("missing")] [InlineData("broken")]
    public void MissingOrBrokenElevatedLinkNeverStarts(string kind)
    {
        var settings = Settings();
        if (kind == "missing") File.Delete(settings.Items[0].Target);
        else File.WriteAllBytes(settings.Items[0].Target, new byte[76]);
        var reply = new ItemLaunchService(_ => throw new Xunit.Sdk.XunitException("Invalid link reached OS start.")).Launch(settings, Request());
        Assert.Equal("rejected", reply.Status);
        Assert.Equal(kind == "missing" ? "TargetNotFound" : "LaunchRejected", reply.Error!.Code);
    }

    [Fact]
    public void CancellationAfterLinkReadPreventsElevation()
    {
        var settings = Settings();
        using var cancellation = new CancellationTokenSource();
        var service = new ItemLaunchService(path => { var result = ShellLinkReader.Read(path); cancellation.Cancel(); return result; },
            _ => throw new Xunit.Sdk.XunitException("Cancelled link reached OS start."));
        Assert.Throws<OperationCanceledException>(() => service.Launch(settings, Request(), cancellation.Token));
    }
}
