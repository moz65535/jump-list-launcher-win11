using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace Launcher.Tests;

[Collection("IPC")]
public sealed class ItemLaunchServiceTests
{
    private readonly string directory = Path.Combine(IpcIntegrationTests.Root, "artifacts", "test-data", "launch-c1-" + Guid.NewGuid().ToString("N"));
    private LauncherSettings Settings(LauncherItem? item = null)
    {
        Directory.CreateDirectory(directory);
        var exeDirectory = Path.Combine(directory, "probe with spaces 日本語");
        Directory.CreateDirectory(exeDirectory);
        foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "LaunchProbe")))
            File.Copy(file, Path.Combine(exeDirectory, Path.GetFileName(file)), true);
        var basis = M2Settings.Create();
        item ??= basis.Items[0] with
        {
            Target = Path.Combine(exeDirectory, "LaunchProbe.exe"),
            Arguments = $"\"{directory}\" \"two words\" 日本語 \"\" \"& | >\"",
            WorkingDirectory = directory
        };
        return basis with { Items = [item] };
    }
    private static IpcRequest Request(Guid? item = null) => new(Guid.NewGuid(), "RunItem", item ?? M2Settings.ItemIds[0]);
    private static ItemLaunchService NeverStart() => new(_ => throw new Xunit.Sdk.XunitException("Rejected item reached process start."));
    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle OpenDeleteHandle(string path, uint access, uint share,
        IntPtr security, uint disposition, uint flags, IntPtr template);

    [Fact]
    public async Task ResultReadsPublishedJsonWhileRenameDeleteHandleIsStillOpen()
    {
        Settings();
        var output = Path.Combine(directory, "launch-rename-fixture.json");
        var temporary = output + ".tmp";
        File.WriteAllText(temporary, "{\"published\":true}");
        // Model the interval after rename changes the name but before its DELETE handle closes.
        // DELETE access, READ|WRITE|DELETE sharing, OPEN_EXISTING: no content writer remains.
        using var renameHandle = OpenDeleteHandle(temporary, 0x00010000, 0x7, IntPtr.Zero, 3, 0, IntPtr.Zero);
        Assert.False(renameHandle.IsInvalid, $"CreateFile failed: {Marshal.GetLastWin32Error()}");
        File.Move(temporary, output);
        Assert.Equal(output, Assert.Single(Directory.GetFiles(directory, "launch-*.json")));
        using var result = await Result();
        Assert.True(result.RootElement.GetProperty("published").GetBoolean());
    }

    private async Task<JsonDocument> Result()
    {
        var timer = Stopwatch.StartNew();
        string[] files;
        while ((files = Directory.GetFiles(directory, "launch-*.json")).Length == 0)
        {
            if (timer.Elapsed > TimeSpan.FromSeconds(8)) throw new TimeoutException("Launch probe did not publish a result.");
            await Task.Delay(20);
        }
        // A published name can be visible before MoveFileEx closes its DELETE handle.
        // Share deletion/rename, but continue denying concurrent content writers.
        using var stream = new FileStream(Assert.Single(files), FileMode.Open, FileAccess.Read,
            FileShare.Read | FileShare.Delete, 4096, FileOptions.Asynchronous);
        using var reader = new StreamReader(stream);
        return JsonDocument.Parse(await reader.ReadToEndAsync());
    }
    [Theory]
    [InlineData(LaunchWindowState.Normal, 0)]
    [InlineData(LaunchWindowState.Minimized, 2)]
    [InlineData(LaunchWindowState.Maximized, 3)]
    public async Task RealExeReceivesArgumentsDirectoryAndWindowHint(LaunchWindowState window, int expectedShow)
    {
        var settings = Settings();
        settings = settings with { Items = [settings.Items[0] with { WindowState = window }] };
        var request = Request();
        var reply = new ItemLaunchService().Launch(settings, request);
        Assert.Equal(IpcReply.Accepted(request.RequestId), reply);
        using var result = await Result();
        Assert.Equal(new[] { "two words", "日本語", "", "& | >" }, result.RootElement.GetProperty("arguments").EnumerateArray().Select(v => v.GetString()).ToArray());
        Assert.Equal(directory, result.RootElement.GetProperty("directory").GetString());
        var flags = result.RootElement.GetProperty("flags").GetInt32();
        if (window == LaunchWindowState.Normal) Assert.Equal(0, flags & 1);
        else
        {
            Assert.Equal(1, flags & 1);
            Assert.Equal(expectedShow, result.RootElement.GetProperty("showWindow").GetInt32());
        }
    }
    [Fact]
    public async Task EmptyWorkingDirectoryUsesExecutableDirectory()
    {
        var settings = Settings();
        var item = settings.Items[0] with { WorkingDirectory = null };
        Assert.Equal("accepted", new ItemLaunchService().Launch(settings with { Items = [item] }, Request()).Status);
        using var result = await Result();
        Assert.Equal(Path.GetDirectoryName(item.Target), result.RootElement.GetProperty("directory").GetString());
    }
    [Theory]
    [InlineData((TargetType)99)] [InlineData((TargetType)(-1))]
    public void OtherTargetKindsNeverStart(TargetType type)
    {
        var settings = Settings();
        var reply = NeverStart().Launch(settings with { Items = [settings.Items[0] with { TargetType = type }] }, Request());
        Assert.Equal("UnsupportedCommand", reply.Error!.Code);
        Assert.Equal("rejected", reply.Status);
    }
    [Theory]
    [InlineData(TargetType.Uri)] [InlineData(TargetType.InternetShortcut)]
    public void ShellTargetKindsWithExecutablePathsNeverStart(TargetType type)
    {
        var settings = Settings();
        var item = settings.Items[0] with { TargetType = type, Arguments = "", WorkingDirectory = null };
        var reply = NeverStart().Launch(settings with { Items = [item] }, Request());
        Assert.Equal("LaunchRejected", reply.Error!.Code);
        Assert.Equal("rejected", reply.Status);
    }
    [Fact]
    public void MissingDisabledAndInvalidItemIdsNeverStart()
    {
        var settings = Settings();
        var service = NeverStart();
        Assert.Equal("InvalidItemId", service.Launch(settings, Request() with { ItemId = Guid.Empty }).Error!.Code);
        Assert.Equal("InvalidItemId", service.Launch(settings, Request() with { ItemId = null }).Error!.Code);
        Assert.Equal("ItemNotFound", service.Launch(settings, Request(Guid.NewGuid())).Error!.Code);
        Assert.Equal("ItemDisabled", service.Launch(settings with { Items = [settings.Items[0] with { Enabled = false }] }, Request()).Error!.Code);
        Assert.Equal("UnsupportedCommand", service.Launch(settings, Request() with { Command = "SelectGroup" }).Error!.Code);
    }
    [Theory]
    [InlineData("bad-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public void InvalidGuidIsRejectedAtProtocolBoundary(string id)
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(IpcV2ProtocolTests.Request("RunItem", payload: new { itemId = id })));
        Assert.Equal("InvalidItemId", Assert.Throws<IpcV2Exception>(() => IpcV2Protocol.Request(document.RootElement)).Code);
    }
    [Theory]
    [InlineData("argumentNull")] [InlineData("import")] [InlineData("sourceShortcut")]
    [InlineData("window")] [InlineData("relativeDirectory")] [InlineData("missingDirectory")]
    [InlineData("argumentNul")] [InlineData("oversize")] [InlineData("disabledGroup")]
    public void UnsupportedOrInvalidLaunchConditionsNeverStart(string kind)
    {
        var settings = Settings();
        var item = settings.Items[0];
        item = kind switch
        {
            "argumentNull" => item with { Arguments = null! },
            "import" => item with { ShortcutMode = ShortcutMode.Import },
            "sourceShortcut" => item with { SourceShortcutPath = "source.lnk" },
            "window" => item with { WindowState = (LaunchWindowState)99 },
            "relativeDirectory" => item with { WorkingDirectory = "." },
            "missingDirectory" => item with { WorkingDirectory = Path.Combine(directory, "absent") },
            "argumentNul" => item with { Arguments = "before\0after" },
            "oversize" => item with { Arguments = new string('x', 32767) },
            _ => item
        };
        if (kind == "disabledGroup") settings = settings with { Groups = settings.Groups.Select(g => g.Id == item.GroupId ? g with { Enabled = false } : g).ToArray() };
        var reply = NeverStart().Launch(settings with { Items = [item] }, Request());
        Assert.Equal("LaunchRejected", reply.Error!.Code);
        Assert.Equal("rejected", reply.Status);
    }
    [Theory]
    [InlineData("relative.exe")] [InlineData("probe.cmd")] [InlineData("probe.lnk")] [InlineData("probe.url")]
    public void InvalidExecutablePathsNeverStart(string path)
    {
        var settings = Settings();
        if (path != "relative.exe") path = Path.Combine(directory, path);
        Assert.Equal("LaunchRejected", NeverStart().Launch(settings with { Items = [settings.Items[0] with { Target = path }] }, Request()).Error!.Code);
    }
    [Fact]
    public void MissingExecutableNeverStart()
    {
        var settings = Settings();
        Assert.Equal("TargetNotFound", NeverStart().Launch(settings with { Items = [settings.Items[0] with { Target = Path.Combine(directory, "missing.exe") }] }, Request()).Error!.Code);
    }
    [Fact]
    public void InvalidExeIsAnOsFailureAndNeverAccepted()
    {
        var settings = Settings();
        var target = Path.Combine(directory, "invalid.exe");
        File.WriteAllText(target, "not a PE executable");
        var reply = new ItemLaunchService().Launch(settings with { Items = [settings.Items[0] with { Target = target }] }, Request());
        Assert.Equal("failed", reply.Status);
        Assert.Equal("LaunchFailed", reply.Error!.Code);
    }
    [Theory]
    [InlineData(5, "AccessDenied", "failed")]
    [InlineData(2, "TargetNotFound", "failed")]
    [InlineData(3, "TargetNotFound", "failed")]
    [InlineData(740, "LaunchRejected", "rejected")]
    [InlineData(193, "LaunchFailed", "failed")]
    [InlineData(1223, "LaunchFailed", "failed")]
    public void OsErrorsNeverReturnAccepted(int error, string code, string status)
    {
        var reply = new ItemLaunchService(_ => throw new Win32Exception(error)).Launch(Settings(), Request());
        Assert.Equal(status, reply.Status);
        Assert.Equal(code, reply.Error!.Code);
    }
    [Fact]
    public void NoProcessAndManagedFailureNeverReturnAccepted()
    {
        var settings = Settings();
        Assert.Equal("LaunchFailed", new ItemLaunchService(_ => null).Launch(settings, Request()).Error!.Code);
        Assert.Equal("failed", new ItemLaunchService(_ => throw new InvalidOperationException()).Launch(settings, Request()).Status);
    }
    [Fact]
    public void CancellationBeforeStartNeverLaunches()
    {
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => NeverStart().Launch(Settings(), Request(), cancel.Token));
    }
    [Fact]
    public async Task DispatcherCachesOsFailureWithoutRetryingLaunch()
    {
        var groups = new GroupController(Settings());
        var calls = 0;
        var launches = new ItemLaunchService(_ => { calls++; throw new Win32Exception(193); });
        var dispatcher = new IpcV2Dispatcher((request, token) => Task.FromResult(IpcV2Dispatcher.RunItem(groups, request, launches, token)));
        var request = Request();
        var first = await dispatcher.DispatchAsync(request, default);
        Assert.Equal("failed", first.Status);
        Assert.Equal(first, await dispatcher.DispatchAsync(request, default));
        Assert.Equal(1, calls);
    }
    [Fact]
    public async Task PipeRunItemStartsProbeOnceForRepeatedRequestId()
    {
        var groups = new GroupController(Settings());
        var starts = 0;
        var launches = new ItemLaunchService(info => { starts++; return Process.Start(info); });
        var dispatcher = new IpcV2Dispatcher((request, token) => Task.FromResult(IpcV2Dispatcher.RunItem(groups, request, launches, token)));
        var name = "JumpListLauncher.c1-test." + Guid.NewGuid();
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
        Assert.Single(Directory.GetFiles(directory, "launch-*.json"));
    }
    [Fact]
    public async Task NativeGuidOnlyRequestStartsRegisteredProbe()
    {
        var groups = new GroupController(Settings());
        var launches = new ItemLaunchService();
        var dispatcher = new IpcV2Dispatcher((request, token) => Task.FromResult(IpcV2Dispatcher.RunItem(groups, request, launches, token)));
        await using var server = new IpcV2Server(dispatcher, _ => { }) { Ready = true };
        var start = new ProcessStartInfo(IpcIntegrationTests.Helper)
        {
            UseShellExecute = false,
            ArgumentList = { "--run-item", M2Settings.ItemIds[0].ToString("D") }
        };
        start.Environment[AppDataPaths.OverrideVariable] = directory;
        using var helper = Process.Start(start)!;
        try
        {
            await helper.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
            Assert.Equal(0, helper.ExitCode);
            using var result = await Result();
            Assert.Single(Directory.GetFiles(directory, "launch-*.json"));
        }
        finally
        {
            if (!helper.HasExited) { helper.Kill(); await helper.WaitForExitAsync(); }
        }
    }
    [Fact]
    public async Task InFlightDuplicateDoesNotStartAnotherProcess()
    {
        var groups = new GroupController(Settings());
        using var started = new ManualResetEventSlim();
        using var finish = new ManualResetEventSlim();
        var starts = 0;
        var launches = new ItemLaunchService(info =>
        {
            Interlocked.Increment(ref starts);
            started.Set();
            if (!finish.Wait(TimeSpan.FromSeconds(8))) throw new TimeoutException("Launch test release timed out.");
            return Process.Start(info);
        });
        var dispatcher = new IpcV2Dispatcher((request, token) => Task.Run(() => IpcV2Dispatcher.RunItem(groups, request, launches, token)));
        var request = Request();
        var first = dispatcher.DispatchAsync(request, default);
        try
        {
            Assert.True(started.Wait(TimeSpan.FromSeconds(5)));
            Assert.Equal("Busy", (await dispatcher.DispatchAsync(request, default)).Error!.Code);
            Assert.Equal(1, starts);
        }
        finally { finish.Set(); }
        Assert.Equal("accepted", (await first).Status);
        Assert.Equal(await first, await dispatcher.DispatchAsync(request, default));
        using var result = await Result();
        Assert.Equal(1, starts);
    }
}
