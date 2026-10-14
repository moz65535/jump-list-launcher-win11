using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Principal;
using System.Text.Json;

namespace Launcher.Tests;

[Collection("IPC")]
public sealed class ShortcutLaunchTests
{
    private readonly string directory = Path.Combine(IpcIntegrationTests.Root, "artifacts", "test-data", "launch-c2a-" + Guid.NewGuid().ToString("N"), "spaces 日本語");
    internal LauncherSettings Settings(int show = 1, uint flags = 0)
    {
        Directory.CreateDirectory(directory);
        var exeDirectory = Path.Combine(directory, "probe 日本語");
        Directory.CreateDirectory(exeDirectory);
        foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "LaunchProbe")))
            File.Copy(file, Path.Combine(exeDirectory, Path.GetFileName(file)), true);
        var shortcut = Path.Combine(directory, "起動 probe.lnk");
        CreateLink(shortcut, Path.Combine(exeDirectory, "LaunchProbe.exe"),
            $"\"{directory}\" \"two words\" 日本語 \"\" \"& | >\"", directory, show, flags);
        var basis = M2Settings.Create();
        return basis with { Items = [basis.Items[0] with { TargetType = TargetType.Shortcut, Target = shortcut, WorkingDirectory = null }] };
    }

    internal static void CreateLink(string path, string target, string arguments = "", string? workingDirectory = null, int show = 1, uint flags = 0)
    {
        object link = new ShellLinkInterop.ShellLink();
        try
        {
            var shell = (ShellLinkInterop.IShellLinkW)link;
            var data = (ShellLinkInterop.IShellLinkDataList)link;
            data.GetFlags(out var existing);
            data.SetFlags(existing | flags);
            shell.SetPath(target);
            shell.SetArguments(arguments);
            shell.SetWorkingDirectory(workingDirectory ?? "");
            shell.SetShowCmd(show);
            data.GetFlags(out existing);
            data.SetFlags(existing | flags);
            ((IPersistFile)link).Save(path, true);
        }
        finally { Marshal.FinalReleaseComObject(link); }
    }

    private static IpcRequest Request() => new(Guid.NewGuid(), "RunItem", M2Settings.ItemIds[0]);
    private static void CreateRelativeLink(string path, string relativeTarget)
    {
        // Minimal MS-SHLLINK with Unicode RelativePath; COM SetPath flattens existing links
        // and refuses saving unresolved .lnk targets, so generate this cycle fixture directly.
        var header = new byte[76];
        BitConverter.GetBytes(76).CopyTo(header, 0);
        new Guid("00021401-0000-0000-C000-000000000046").ToByteArray().CopyTo(header, 4);
        BitConverter.GetBytes(0x88u).CopyTo(header, 20); // HasRelativePath | IsUnicode
        BitConverter.GetBytes(1).CopyTo(header, 60);
        using var writer = new BinaryWriter(File.Create(path), System.Text.Encoding.Unicode);
        writer.Write(header);
        writer.Write((ushort)relativeTarget.Length);
        writer.Write(System.Text.Encoding.Unicode.GetBytes(relativeTarget));
        writer.Write(0u); // TerminalBlock
    }
    private static ItemLaunchService NeverStart() => new(start: _ => throw new Xunit.Sdk.XunitException("Rejected shortcut reached process start."));
    private async Task<JsonDocument> Result()
    {
        var timer = Stopwatch.StartNew();
        string[] files;
        while ((files = Directory.GetFiles(directory, "launch-*.json")).Length == 0)
        {
            if (timer.Elapsed > TimeSpan.FromSeconds(8)) throw new TimeoutException("LaunchProbe did not publish a result.");
            await Task.Delay(20);
        }
        // Use the same sharing contract as the EXE probe reader during atomic rename.
        using var stream = new FileStream(Assert.Single(files), FileMode.Open, FileAccess.Read,
            FileShare.Read | FileShare.Delete, 4096, FileOptions.Asynchronous);
        using var reader = new StreamReader(stream);
        return JsonDocument.Parse(await reader.ReadToEndAsync());
    }

    [Theory]
    [InlineData(1, 0)] [InlineData(7, 2)] [InlineData(3, 3)]
    public async Task RealShortcutStartsProbeWithLinkArgumentsDirectoryAndWindow(int show, int expected)
    {
        var settings = Settings(show);
        var request = Request();
        Assert.Equal(IpcReply.Accepted(request.RequestId), new ItemLaunchService().Launch(settings, request));
        using var result = await Result();
        Assert.Equal(new[] { "two words", "日本語", "", "& | >" }, result.RootElement.GetProperty("arguments").EnumerateArray().Select(v => v.GetString()).ToArray());
        Assert.Equal(directory, result.RootElement.GetProperty("directory").GetString());
        Assert.Equal(expected == 0 ? 0 : 1, result.RootElement.GetProperty("flags").GetInt32() & 1);
        if (expected != 0) Assert.Equal(expected, result.RootElement.GetProperty("showWindow").GetInt32());
        // Reading does not alter the registered item or turn it into an imported EXE.
        Assert.Equal(TargetType.Shortcut, settings.Items[0].TargetType);
        Assert.Equal("", settings.Items[0].Arguments);
    }

    [Theory]
    [InlineData("arguments")] [InlineData("directory")] [InlineData("minimized")]
    [InlineData("maximized")] [InlineData("source")] [InlineData("import")] [InlineData("unknownMode")]
    public void ConflictingItemSettingsAreRejectedBeforeReadingLink(string kind)
    {
        var settings = Settings();
        var item = settings.Items[0];
        item = kind switch
        {
            "arguments" => item with { Arguments = "override" },
            "directory" => item with { WorkingDirectory = directory },
            "minimized" => item with { WindowState = LaunchWindowState.Minimized },
            "maximized" => item with { WindowState = LaunchWindowState.Maximized },
            "source" => item with { SourceShortcutPath = Path.Combine(directory, "other.lnk") },
            "import" => item with { ShortcutMode = ShortcutMode.Import },
            _ => item with { ShortcutMode = (ShortcutMode)99 }
        };
        var service = new ItemLaunchService(readShortcut: _ => throw new Xunit.Sdk.XunitException("Conflicting item reached COM."), start: null);
        Assert.Equal("LaunchRejected", service.Launch(settings with { Items = [item] }, Request()).Error!.Code);
    }

    [Fact]
    public void MatchingSourcePathIsAcceptedWithoutOverridingLinkSettings()
    {
        var settings = Settings(3);
        ProcessStartInfo? captured = null;
        var service = new ItemLaunchService(start: info => { captured = info; return null; });
        var item = settings.Items[0] with { SourceShortcutPath = settings.Items[0].Target };
        Assert.Equal("LaunchFailed", service.Launch(settings with { Items = [item] }, Request()).Error!.Code);
        Assert.NotNull(captured);
        Assert.False(captured.UseShellExecute);
        Assert.Equal(ProcessWindowStyle.Maximized, captured.WindowStyle);
        Assert.Equal(directory, captured.WorkingDirectory);
    }

    [Theory]
    [InlineData("relative.lnk")] [InlineData("wrong.url")]
    public void InvalidShortcutPathsAreRejected(string path)
    {
        var settings = Settings();
        if (path == "wrong.url") path = Path.Combine(directory, path);
        Assert.Equal("LaunchRejected", NeverStart().Launch(settings with { Items = [settings.Items[0] with { Target = path }] }, Request()).Error!.Code);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void MissingShortcutOrExecutableReturnsTargetNotFound(bool missingExe)
    {
        var settings = Settings();
        if (missingExe) CreateLink(settings.Items[0].Target, Path.Combine(directory, "missing.exe"));
        else File.Delete(settings.Items[0].Target);
        Assert.Equal("TargetNotFound", NeverStart().Launch(settings, Request()).Error!.Code);
    }

    [Theory]
    [InlineData(0)] [InlineData(20)] [InlineData(100)]
    public void BrokenLinksAreRejectedWithoutStarting(int length)
    {
        var settings = Settings();
        File.WriteAllBytes(settings.Items[0].Target, Enumerable.Repeat((byte)0xff, length).ToArray());
        Assert.Equal("LaunchRejected", NeverStart().Launch(settings, Request()).Error!.Code);
    }

    [Theory]
    [InlineData("folder")] [InlineData("document.txt")] [InlineData("internet.url")]
    [InlineData("uri")] [InlineData("cycle.lnk")]
    public void NonExecutableTargetsAndCyclesAreRejected(string kind)
    {
        var settings = Settings();
        var target = kind == "folder" ? directory : kind == "uri" ? "steam://run/123" : Path.Combine(directory, kind);
        if (kind == "cycle.lnk")
        {
            CreateRelativeLink(target, Path.GetFileName(settings.Items[0].Target));
            CreateRelativeLink(settings.Items[0].Target, Path.GetFileName(target));
        }
        else
        {
            if (kind is not ("folder" or "uri")) File.WriteAllText(target, "test");
            CreateLink(settings.Items[0].Target, target);
        }
        Assert.Equal("LaunchRejected", NeverStart().Launch(settings, Request()).Error!.Code);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void RealAdministratorFlagIsDetectedAndRejected(bool administrator)
    {
        var settings = Settings(flags: ShellLinkReader.RunAsUser);
        Assert.NotEqual(0u, ShellLinkReader.Read(settings.Items[0].Target).Flags & ShellLinkReader.RunAsUser);
        var item = settings.Items[0] with { RunAsAdministrator = administrator };
        Assert.Equal("LaunchRejected", NeverStart().Launch(settings with { Items = [item] }, Request()).Error!.Code);
    }

    [Theory]
    [InlineData(0x00001000u)] [InlineData(0x00020000u)] [InlineData(0x00800000u)]
    public void SavedSpecialFlagsAreRejectedBeforeShellNormalization(uint flag)
    {
        var settings = Settings();
        var bytes = File.ReadAllBytes(settings.Items[0].Target);
        BitConverter.GetBytes(BitConverter.ToUInt32(bytes, 20) | flag).CopyTo(bytes, 20);
        File.WriteAllBytes(settings.Items[0].Target, bytes);
        Assert.Equal(flag, ShellLinkReader.Read(settings.Items[0].Target).Flags & flag);
        Assert.Equal("LaunchRejected", NeverStart().Launch(settings, Request()).Error!.Code);
    }

    [Theory]
    [InlineData("relativeTarget")] [InlineData("arguments")] [InlineData("window")] [InlineData("directory")]
    public void ResolvedLinkUsesExistingExecutableValidation(string kind)
    {
        var settings = Settings();
        var link = ShellLinkReader.Read(settings.Items[0].Target);
        link = kind switch
        {
            "relativeTarget" => link with { Target = "relative.exe" },
            "arguments" => link with { Arguments = new string('x', 32767) },
            "window" => link with { WindowState = (LaunchWindowState)99 },
            _ => link with { WorkingDirectory = "." }
        };
        var service = new ItemLaunchService(_ => link, start: _ => throw new Xunit.Sdk.XunitException("Invalid resolved link reached process start."));
        Assert.Equal("LaunchRejected", service.Launch(settings, Request()).Error!.Code);
    }

    [Theory]
    [InlineData(0x00001000u)] [InlineData(0x00020000u)] [InlineData(0x00800000u)]
    public void SpecialActivationFlagsAreRejected(uint flag)
    {
        var settings = Settings();
        var service = new ItemLaunchService(_ => new ShellLinkTarget("unused.exe", "", null, LaunchWindowState.Normal, flag),
            start: _ => throw new Xunit.Sdk.XunitException("Special link reached process start."));
        Assert.Equal("LaunchRejected", service.Launch(settings, Request()).Error!.Code);
    }

    [Fact]
    public void ShellNormalizesUnknownShowCommandToNormal()
    {
        var settings = Settings();
        // Shell's SetShowCmd normalizes unknown commands; corrupt only the saved header's ShowCommand.
        var bytes = File.ReadAllBytes(settings.Items[0].Target);
        BitConverter.GetBytes(99).CopyTo(bytes, 60);
        File.WriteAllBytes(settings.Items[0].Target, bytes);
        ProcessStartInfo? captured = null;
        Assert.Equal("LaunchFailed", new ItemLaunchService(start: info => { captured = info; return null; }).Launch(settings, Request()).Error!.Code);
        Assert.NotNull(captured);
        Assert.Equal(ProcessWindowStyle.Normal, captured.WindowStyle);
    }

    [Fact]
    public void MissingLinkDirectoryFallsBackToExecutableDirectory()
    {
        var settings = Settings();
        var link = ShellLinkReader.Read(settings.Items[0].Target);
        CreateLink(settings.Items[0].Target, link.Target);
        ProcessStartInfo? captured = null;
        new ItemLaunchService(start: info => { captured = info; return null; }).Launch(settings, Request());
        Assert.NotNull(captured);
        Assert.Equal(Path.GetDirectoryName(link.Target), captured.WorkingDirectory);
    }

    [Fact]
    public void InvalidWorkingDirectoryIsRejected()
    {
        var settings = Settings();
        var link = ShellLinkReader.Read(settings.Items[0].Target);
        CreateLink(settings.Items[0].Target, link.Target, workingDirectory: Path.Combine(directory, "absent"));
        Assert.Equal("LaunchRejected", NeverStart().Launch(settings, Request()).Error!.Code);
    }

    [Fact]
    public void GuidAndEnabledChecksPrecedeShortcutReading()
    {
        var settings = Settings();
        var service = new ItemLaunchService(readShortcut: _ => throw new Xunit.Sdk.XunitException("Invalid item reached COM."), start: null);
        Assert.Equal("InvalidItemId", service.Launch(settings, Request() with { ItemId = Guid.Empty }).Error!.Code);
        Assert.Equal("InvalidItemId", service.Launch(settings, Request() with { ItemId = null }).Error!.Code);
        Assert.Equal("ItemNotFound", service.Launch(settings, Request() with { ItemId = Guid.NewGuid() }).Error!.Code);
        Assert.Equal("ItemDisabled", service.Launch(settings with { Items = [settings.Items[0] with { Enabled = false }] }, Request()).Error!.Code);
        Assert.Equal("LaunchRejected", service.Launch(settings with { Groups = settings.Groups.Select(g => g with { Enabled = false }).ToArray() }, Request()).Error!.Code);
    }

    [Theory]
    [InlineData("com", "LaunchRejected")] [InlineData("io", "LaunchRejected")] [InlineData("access", "AccessDenied")]
    public void ReaderFailuresReturnErrors(string kind, string code)
    {
        var service = new ItemLaunchService(readShortcut: _ => throw (kind switch
        {
            "com" => new COMException("test"), "io" => new IOException("test"), _ => (Exception)new UnauthorizedAccessException("test")
        }), start: null);
        Assert.Equal(code, service.Launch(Settings(), Request()).Error!.Code);
    }

    [Fact]
    public void ElevationRequiredExecutableIsRejectedWithoutShellExecute()
    {
        var service = new ItemLaunchService(start: info =>
        {
            Assert.False(info.UseShellExecute);
            Assert.Equal("", info.Verb);
            throw new Win32Exception(740);
        });
        Assert.Equal("LaunchRejected", service.Launch(Settings(), Request()).Error!.Code);
    }

    [Fact]
    public void CancellationAfterReadingPreventsProcessStart()
    {
        var settings = Settings();
        using var cancellation = new CancellationTokenSource();
        var service = new ItemLaunchService(path => { var link = ShellLinkReader.Read(path); cancellation.Cancel(); return link; },
            start: _ => throw new Xunit.Sdk.XunitException("Cancelled launch reached process start."));
        Assert.Throws<OperationCanceledException>(() => service.Launch(settings, Request(), cancellation.Token));
    }

    [Fact]
    public async Task PipeDuplicateRequestStartsShortcutProbeOnlyOnce()
    {
        var settings = Settings();
        var groups = new GroupController(settings);
        var starts = 0;
        var reads = 0;
        var service = new ItemLaunchService(path => { reads++; return ShellLinkReader.Read(path); },
            start: info => { starts++; return Process.Start(info); });
        var dispatcher = new IpcV2Dispatcher((request, token) => Task.FromResult(IpcV2Dispatcher.RunItem(groups, request, service, token)));
        var name = "JumpListLauncher.c2a-test." + Guid.NewGuid();
        await using var server = new IpcV2Server(dispatcher, _ => { }, name) { Ready = true };
        var requestId = Guid.NewGuid();
        for (var i = 0; i < 2; i++)
        {
            using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await client.ConnectAsync(deadline.Token);
            await IpcV2Protocol.WriteAsync(client, IpcV2ProtocolTests.Hello(), deadline.Token);
            using var hello = await IpcV2Protocol.ReadAsync(client, new(), deadline.Token);
            await IpcV2Protocol.WriteAsync(client, IpcV2ProtocolTests.Request("RunItem", requestId, new { itemId = M2Settings.ItemIds[0] }), deadline.Token);
            using var reply = await IpcV2Protocol.ReadAsync(client, new(), deadline.Token);
            Assert.Equal("accepted", reply.RootElement.GetProperty("status").GetString());
        }
        using var result = await Result();
        Assert.Equal(1, starts);
        Assert.Equal(1, reads);
    }
}
