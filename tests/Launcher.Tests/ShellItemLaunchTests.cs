using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text.Json;
using Xunit.Abstractions;

namespace Launcher.Tests;

[Collection("IPC")]
public sealed class ShellItemLaunchTests(ITestOutputHelper output)
{
    private static LauncherSettings Settings(string? target = "shell:MyComputerFolder")
    {
        var basis = M2Settings.Create();
        return basis with { Items = [basis.Items[0] with
        {
            TargetType = TargetType.ShellItem, Target = target!, Arguments = "", WorkingDirectory = null
        }] };
    }
    private static IpcRequest Request() => new(Guid.NewGuid(), "RunItem", M2Settings.ItemIds[0]);
    private static ItemLaunchService NeverOpen() => new(openShellItem: (_, _) => throw new Xunit.Sdk.XunitException("Rejected input reached Shell parsing."));
    private ItemLaunchService RealResolver(Action<KnownFolderShell.ExecuteInfo>? execute = null) =>
        new(openShellItem: (name, token) => KnownFolderShell.OpenShellItem(name, token,
            execute ?? (_ => throw new Xunit.Sdk.XunitException("Rejected object reached Shell execution."))), log: output.WriteLine);

    [Theory]
    [InlineData("shell:Downloads")] [InlineData("SHELL:RecycleBinFolder")]
    [InlineData("shell:3D Objects")] [InlineData("shell:_CustomFolder")]
    [InlineData("shell:Common Start Menu")] [InlineData("shell:Profile\\Documents")]
    [InlineData("shell:AppsFolder\\Sample_123!App")]
    [InlineData("::{645FF040-5081-101B-9F08-00AA002F954E}")]
    [InlineData("::{4234D49B-0245-4DF3-B780-3893943456E1}\\Sample_123!App")]
    public void ExplicitParsingNameIsPassedUnchangedAfterRegisteredItemLookup(string target)
    {
        var calls = 0;
        var service = new ItemLaunchService(openShellItem: (name, token) =>
        {
            calls++;
            Assert.Equal(target, name);
            Assert.False(token.IsCancellationRequested);
        });
        var request = Request();
        Assert.Equal(IpcReply.Accepted(request.RequestId), service.Launch(Settings(target), request));
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData(" ")] [InlineData("shell:")]
    [InlineData("shell: Downloads")] [InlineData("shell:Downloads ")] [InlineData(" shell:Downloads")]
    [InlineData("shell:Downloads\0")] [InlineData("shell:Downloads\n")]
    [InlineData("shell:Downloads\t")] [InlineData("shell:Downloads\u007f")]
    [InlineData(@"C:\Windows")] [InlineData(@"\\server\share")] [InlineData(@".\folder")]
    [InlineData("Downloads")] [InlineData("https://example.com")]
    [InlineData("file:///C:/Windows")] [InlineData("ms-settings:display")]
    [InlineData("::{invalid}")] [InlineData("::645FF040-5081-101B-9F08-00AA002F954E")]
    [InlineData("::{00000000-0000-0000-0000-000000000000}")]
    [InlineData("::{645FF040-5081-101B-9F08-00AA002F954E}suffix")]
    [InlineData("shell:Downloads\\")] [InlineData("shell:Downloads\\..\\file.exe")]
    [InlineData("shell:Downloads\\.\\file.exe")] [InlineData("shell:Downloads\\\\file.exe")]
    [InlineData("shell:Downloads\\https://example.com")]
    [InlineData("shell:Downloads\\C:\\file.exe")] [InlineData("shell:Downloads/file.exe")]
    [InlineData("shell:Downloads\\file.exe:stream")]
    [InlineData("shell:Downloads\\\"quoted\"")] [InlineData("shell:Downloads\\*.exe")]
    [InlineData("shell:Downloads\\child.")] [InlineData("shell:Downloads\\ child")]
    public void NonNamespaceMalformedOrTraversalInputIsRejectedBeforeParsing(string? target)
    {
        var reply = NeverOpen().Launch(Settings(target), Request());
        Assert.Equal("rejected", reply.Status);
        Assert.Equal("LaunchRejected", reply.Error!.Code);
    }

    [Fact]
    public void OversizedNameIsRejectedBeforeParsing()
        => Assert.Equal("LaunchRejected", NeverOpen().Launch(Settings("shell:" + new string('a', SettingsValidation.MaximumTextLength)), Request()).Error!.Code);

    [Fact]
    public void InvalidLaunchSettingsNeverParse()
    {
        var settings = Settings();
        var item = settings.Items[0];
        foreach (var invalid in new[]
        {
            item with { Arguments = "argument" }, item with { Arguments = null! }, item with { Arguments = "\0" },
            item with { WorkingDirectory = "C:\\" }, item with { SourceShortcutPath = "source.lnk" },
            item with { RunAsAdministrator = true }, item with { WindowState = LaunchWindowState.Minimized },
            item with { WindowState = LaunchWindowState.Maximized }, item with { WindowState = (LaunchWindowState)99 },
            item with { ShortcutMode = ShortcutMode.Import }, item with { ShortcutMode = (ShortcutMode)99 }
        })
        {
            var reply = NeverOpen().Launch(settings with { Items = [invalid] }, Request());
            Assert.Equal("rejected", reply.Status);
            Assert.Equal("LaunchRejected", reply.Error!.Code);
        }
    }

    [Fact]
    public void IdentityAndEnabledChecksPrecedeParsing()
    {
        var settings = Settings();
        var service = NeverOpen();
        Assert.Equal("InvalidItemId", service.Launch(settings, Request() with { ItemId = null }).Error!.Code);
        Assert.Equal("ItemNotFound", service.Launch(settings, Request() with { ItemId = Guid.NewGuid() }).Error!.Code);
        Assert.Equal("ItemDisabled", service.Launch(settings with { Items = [settings.Items[0] with { Enabled = false }] }, Request()).Error!.Code);
        Assert.Equal("LaunchRejected", service.Launch(settings with { Groups = settings.Groups.Select(g => g with { Enabled = false }).ToArray() }, Request()).Error!.Code);
    }

    [Fact]
    public void SchemaV1RoundTripAndEmptyOptionalSettingsRemainCompatible()
    {
        var settings = Settings();
        settings = settings with { Items = [settings.Items[0] with { WorkingDirectory = "", SourceShortcutPath = "" }] };
        var json = JsonSerializer.Serialize(settings, JsonSettingsStore.JsonOptions);
        var restored = JsonSerializer.Deserialize<LauncherSettings>(json, JsonSettingsStore.JsonOptions)!;
        SettingsValidation.EnsureValid(restored);
        Assert.Equal(1, restored.SchemaVersion);
        Assert.Equal(TargetType.ShellItem, restored.Items[0].TargetType);
        Assert.Equal(settings.Items[0].Target, restored.Items[0].Target);
        Assert.Equal("accepted", new ItemLaunchService(openShellItem: (_, _) => { }).Launch(restored, Request()).Status);
    }

    [Theory]
    [InlineData("shell:Downloads")] [InlineData("shell:Profile")]
    [InlineData("shell:Profile\\Documents")]
    [InlineData("shell:RecycleBinFolder")] [InlineData("shell:MyComputerFolder")]
    [InlineData("shell:AppsFolder")]
    [InlineData("::{645FF040-5081-101B-9F08-00AA002F954E}")]
    [InlineData("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}")]
    public void RealOsParsingAndFolderAttributesReachOnlyPidlExecutionBoundary(string target)
    {
        var calls = 0;
        var service = RealResolver(info =>
        {
            calls++;
            Assert.Equal(ApartmentState.STA, Thread.CurrentThread.GetApartmentState());
            Assert.Equal(Marshal.SizeOf<KnownFolderShell.ExecuteInfo>(), info.Size);
            Assert.Equal(0x504u, info.Mask);
            Assert.Equal("open", info.Verb);
            Assert.Equal(1, info.Show);
            Assert.NotEqual(IntPtr.Zero, info.IdList);
            Assert.Null(info.File);
            Assert.Null(info.Parameters);
            Assert.Null(info.Directory);
            Assert.Equal(IntPtr.Zero, info.Process);
        });
        Assert.Equal("accepted", service.Launch(Settings(target), Request()).Status);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("shell:DefinitelyMissing_M3C2c2b")]
    [InlineData("::{A3A0C963-5C95-47AC-A4EB-4EC4FAD023AE}")]
    [InlineData("shell:Profile\\DefinitelyMissing_M3C2c2b")]
    public void UnknownNameOrMissingObjectIsRejectedByOs(string target)
    {
        var reply = RealResolver().Launch(Settings(target), Request());
        Assert.Equal("rejected", reply.Status);
        Assert.Contains(reply.Error!.Code, new[] { "TargetNotFound", "LaunchRejected" });
    }

    [Fact]
    public void RealExecutableChildCannotBeOpenedThroughShellItem()
    {
        var child = Path.GetRelativePath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), IpcIntegrationTests.Helper);
        Assert.False(child.StartsWith(".."));
        var reply = RealResolver().Launch(Settings("shell:Profile\\" + child), Request());
        Assert.Equal("rejected", reply.Status);
        Assert.Contains(reply.Error!.Code, new[] { "TargetNotFound", "LaunchRejected" });
        // Some Shell protocol parsers refuse file children during resolution. Also
        // supply the real file PIDL directly at the resolver seam to prove the gate.
        Assert.Equal("LaunchRejected", RealFileResolver(IpcIntegrationTests.Helper).Launch(Settings(), Request()).Error!.Code);
    }

    [Fact]
    public void RealAppsFolderApplicationItemsAreRejectedWithoutExecution()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            object? shell = null;
            object? folder = null;
            object? items = null;
            object? item = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", throwOnError: true)!)!;
                folder = ((dynamic)shell).NameSpace("shell:AppsFolder");
                items = ((dynamic)folder).Items();
                Assert.True(((dynamic)items).Count > 0, "No installed application is available for this environment check.");
                item = ((dynamic)items).Item(0);
                string child = ((dynamic)item).Path;
                foreach (var root in new[] { "shell:AppsFolder", "::{4234D49B-0245-4DF3-B780-3893943456E1}" })
                {
                    var name = root + "\\" + child;
                    Assert.True(ShellParsingName.IsValid(name));
                    var reply = RealResolver().Launch(Settings(name), Request());
                    Assert.Equal("rejected", reply.Status);
                    Assert.Equal("LaunchRejected", reply.Error!.Code);
                }
            }
            catch (Exception error) { failure = error; }
            finally
            {
                foreach (var value in new[] { item, items, folder, shell })
                    if (value is not null) Marshal.FinalReleaseComObject(value);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)));
        Assert.Null(failure);
    }

    [Fact]
    public void RealFolderShortcutCannotBeOpenedThroughShellItem()
    {
        var directory = Path.Combine(IpcIntegrationTests.Root, "artifacts", "test-data", "shell-link-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "folder.lnk");
        object link = new ShellLinkInterop.ShellLink();
        try
        {
            ((ShellLinkInterop.IShellLinkW)link).SetPath(directory);
            ((IPersistFile)link).Save(path, true);
            var child = Path.GetRelativePath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path);
            Assert.False(child.StartsWith(".."));
            var reply = RealResolver().Launch(Settings("shell:Profile\\" + child), Request());
            Assert.Equal("rejected", reply.Status);
            Assert.Contains(reply.Error!.Code, new[] { "TargetNotFound", "LaunchRejected" });
            Assert.Equal("LaunchRejected", RealFileResolver(path).Launch(Settings(), Request()).Error!.Code);
        }
        finally { Marshal.FinalReleaseComObject(link); File.Delete(path); Directory.Delete(directory); }
    }

    [Theory]
    [InlineData(0u)] [InlineData(0x40000000u)] [InlineData(0x20010000u)] [InlineData(0x20400000u)]
    public void NonFolderLinkOrAmbiguousStreamContainerAttributesAreRejected(uint attributes)
        => Assert.Equal("LaunchRejected", Assert.Throws<KnownFolderResolutionException>(() => KnownFolderShell.EnsureFolder(attributes, true)).Code);

    [Fact]
    public void KnownFolderAttributePolicyIsUnchanged()
        => KnownFolderShell.EnsureFolder(0x20400000u);

    [Theory]
    [InlineData(-2147024809, "TargetNotFound")] [InlineData(-2147024894, "TargetNotFound")]
    [InlineData(-2147024891, "AccessDenied")] [InlineData(-2147467259, "LaunchRejected")]
    public void ResolveAndAttributeFailuresRejectBeforeShell(int hr, string code)
    {
        foreach (var attributeFailure in new[] { false, true })
        {
            var service = new ItemLaunchService(openShellItem: (name, token) => KnownFolderShell.OpenShellItem(name, token,
                _ => throw new Xunit.Sdk.XunitException("Failed API reached Shell execute."),
                resolve: (out IntPtr pidl) =>
                {
                    pidl = Marshal.AllocCoTaskMem(2);
                    Marshal.WriteInt16(pidl, 0);
                    return attributeFailure ? 0 : hr;
                }, validate: _ => KnownFolderShell.CheckResolution(hr)));
            var reply = service.Launch(Settings(), Request());
            Assert.Equal("rejected", reply.Status);
            Assert.Equal(code, reply.Error!.Code);
        }
    }

    [Fact]
    public void NullResolvedPidlAndCancellationAfterValidationNeverExecute()
    {
        var noPidl = new ItemLaunchService(openShellItem: (name, token) => KnownFolderShell.OpenShellItem(name, token,
            _ => throw new Xunit.Sdk.XunitException("Null PIDL executed."), resolve: (out IntPtr pidl) => { pidl = IntPtr.Zero; return 0; }));
        Assert.Equal("TargetNotFound", noPidl.Launch(Settings(), Request()).Error!.Code);
        using var cancellation = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() => KnownFolderShell.OpenShellItem("shell:Profile", cancellation.Token,
            _ => throw new Xunit.Sdk.XunitException("Cancelled PIDL executed."),
            validate: pidl => { KnownFolderShell.ValidateFolder(pidl, true); cancellation.Cancel(); }));
    }

    [Theory]
    [InlineData(2, "TargetNotFound")] [InlineData(3, "TargetNotFound")] [InlineData(5, "AccessDenied")]
    [InlineData(740, "LaunchRejected")] [InlineData(1223, "UacCancelled")] [InlineData(1155, "LaunchFailed")]
    public void ShellExecutionFailureUsesExistingIpcContract(int error, string code)
    {
        var request = Request();
        var reply = RealResolver(_ => throw new Win32Exception(error)).Launch(Settings(), request);
        Assert.Equal("failed", reply.Status);
        Assert.Equal(code, reply.Error!.Code);
        Assert.Equal(request.RequestId, reply.RequestId);
    }

    [Theory]
    [InlineData("com", "LaunchFailed")] [InlineData("io", "LaunchFailed")] [InlineData("access", "AccessDenied")]
    public void ManagedErrorsPropagateToExistingFailedContract(string kind, string code)
    {
        var service = new ItemLaunchService(openShellItem: (_, _) => throw (kind switch
        {
            "com" => new COMException(), "io" => new IOException(), _ => (Exception)new UnauthorizedAccessException()
        }));
        var reply = service.Launch(Settings(), Request());
        Assert.Equal("failed", reply.Status);
        Assert.Equal(code, reply.Error!.Code);
    }

    private ItemLaunchService RealFileResolver(string path) => new(openShellItem: (name, token) =>
        KnownFolderShell.OpenShellItem(name, token,
            _ => throw new Xunit.Sdk.XunitException("Actual file or link PIDL reached execution."),
            resolve: (out IntPtr pidl) => SHParseDisplayName(path, IntPtr.Zero, out pidl, 0, out _)), log: output.WriteLine);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHParseDisplayName(string name, IntPtr context, out IntPtr pidl, uint mask, out uint attributes);
}
