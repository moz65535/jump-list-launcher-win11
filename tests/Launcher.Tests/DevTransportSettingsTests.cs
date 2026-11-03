using System.Text.Json.Nodes;
using System.Windows.Shell;

namespace Launcher.Tests;

public sealed class DevTransportSettingsTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "JLL-TransportSettings", Guid.NewGuid().ToString("N"));
    private JsonSettingsStore Store => new(directory, _ => { });

    [Theory]
    [InlineData(null, null, DevLinkMode.Masm)]
    [InlineData(null, "LauncherDirect", DevLinkMode.Direct)]
    [InlineData(null, "Masm", DevLinkMode.Masm)]
    [InlineData("Masm", "LauncherDirect", DevLinkMode.Masm)]
    [InlineData("LauncherDirect", "Masm", DevLinkMode.Direct)]
    [InlineData(null, "future-mode", DevLinkMode.Masm)]
    [InlineData("invalid", "LauncherDirect", DevLinkMode.Direct)]
    [InlineData("invalid", "Masm", DevLinkMode.Masm)]
    [InlineData("", "LauncherDirect", DevLinkMode.Direct)]
    [InlineData("launcherdirect", null, DevLinkMode.Masm)]
    public void EffectiveModeIsConservativeAndDoesNotModifySavedValue(string? processOverride, string? saved, DevLinkMode expected)
        => Assert.Equal(expected, DevTaskTargets.ResolveMode(processOverride, saved));

    [Theory]
    [InlineData("\"future-mode\"")]
    [InlineData("123")]
    [InlineData("{\"future\":true}")]
    [InlineData("true")]
    public void UnsupportedSettingDoesNotPreventLoadingOtherData(string value)
    {
        var original = M2Settings.Create();
        Assert.True(Store.Save(original).Success);
        var node = JsonNode.Parse(File.ReadAllText(Store.FilePath))!;
        node["appSettings"]!["devJumpListTransport"] = JsonNode.Parse(value);
        File.WriteAllText(Store.FilePath, node.ToJsonString());
        var loaded = Store.Load();
        Assert.True(loaded.Success);
        Assert.Equal(original.Items.ToArray(), loaded.Settings!.Items.ToArray());
        Assert.Equal(DevLinkMode.Masm, DevTaskTargets.ResolveMode(null, loaded.Settings.AppSettings.DevJumpListTransport));
    }

    [Fact]
    public void OldSettingsDefaultToMasmAndDirectRoundTripsThenReturnsToMasm()
    {
        var original = M2Settings.Create();
        Assert.True(Store.Save(original).Success);
        Assert.DoesNotContain("devJumpListTransport", File.ReadAllText(Store.FilePath));
        var live = new GroupController(Store.Load().Settings!);
        var editor = new GroupEditor(live);
        var applies = new List<IReadOnlyList<JumpTask>>();
        var service = Service(live, Store, tasks => applies.Add(tasks));
        editor.SetDevTransport(DevLinkMode.Direct);
        Assert.True(editor.HasChanges);
        Assert.Null(live.Settings.AppSettings.DevJumpListTransport);
        Assert.Empty(applies);
        editor.Cancel();
        Assert.False(editor.HasChanges);
        editor.SetDevTransport(DevLinkMode.Direct);
        Assert.True(editor.Save(service).Saved);
        Assert.False(editor.HasChanges);
        Assert.Equal("LauncherDirect", Store.Load().Settings!.AppSettings.DevJumpListTransport);
        Assert.Equal("--previous", applies.Single()[^2].Arguments);
        Assert.Equal("--next", applies.Single()[^1].Arguments);
        Assert.Equal(Path.Combine(directory, "Dev.exe"), applies.Single()[^1].ApplicationPath);
        Assert.Equal(original.Items.ToArray(), Store.Load().Settings!.Items.ToArray());
        var restarted = new GroupController(Store.Load().Settings!);
        var restartEditor = new GroupEditor(restarted);
        restartEditor.SetDevTransport(DevLinkMode.Masm);
        Assert.True(restartEditor.Save(Service(restarted, Store, tasks => applies.Add(tasks))).Saved);
        Assert.Equal("Masm", Store.Load().Settings!.AppSettings.DevJumpListTransport);
        Assert.Equal("n", applies.Last()[^1].Arguments);
        Assert.EndsWith("JumpNavAsm.exe", applies.Last()[^1].ApplicationPath);
        // A stale Direct task still parses independently of the saved MASM choice.
        Assert.Equal(DevStartupKind.Command, DevDirectCommand.Parse(["--next"]).Kind);
    }

    [Fact]
    public void OverrideAffectsRegisteredTasksButNeverRewritesSavedChoice()
    {
        var live = new GroupController();
        var editor = new GroupEditor(live);
        IReadOnlyList<JumpTask>? applied = null;
        editor.SetDevTransport(DevLinkMode.Direct);
        Assert.True(editor.Save(Service(live, Store, tasks => applied = tasks, "Masm")).Saved);
        Assert.Equal("LauncherDirect", Store.Load().Settings!.AppSettings.DevJumpListTransport);
        Assert.Equal("n", applied![^1].Arguments);
    }

    [Theory]
    [InlineData(DevLinkMode.Direct, "--next", "--previous")]
    [InlineData(DevLinkMode.Masm, "n", "p")]
    public void CustomItemAndNavigationUseTheSameEffectiveTransport(DevLinkMode mode, string next, string previous)
    {
        var original = M2Settings.Create();
        var item = original.Items[0] with { Id = Guid.NewGuid(), Target = @"C:\custom.exe" };
        var live = new GroupController(original with { Items = new[] { item }, AppSettings = original.AppSettings with
            { DevJumpListTransport = DevTaskTargets.SettingValue(mode) } });
        IReadOnlyList<JumpTask>? applied = null;
        Service(live, Store, tasks => applied = tasks).Initialize();
        Assert.Equal("--run-item " + item.Id.ToString("N"), applied![0].Arguments);
        Assert.Equal(next, applied[^1].Arguments);
        Assert.Equal(previous, applied[^2].Arguments);
        Assert.EndsWith(mode == DevLinkMode.Direct ? "Dev.exe" : "JumpRunAsm.exe", applied[0].ApplicationPath);
    }

    [Fact]
    public void FailedSavePreservesTransportDraftAndNeverApplies()
    {
        var live = new GroupController();
        var editor = new GroupEditor(live);
        editor.SetDevTransport(DevLinkMode.Direct);
        var applies = 0;
        var result = editor.Save(Service(live, new FailingStore(), _ => applies++));
        Assert.False(result.Saved);
        Assert.True(editor.HasChanges);
        Assert.Null(live.Settings.AppSettings.DevJumpListTransport);
        Assert.Equal(0, applies);
    }

    private JumpListService Service(GroupController live, ISettingsStore store,
        Action<IReadOnlyList<JumpTask>> apply, string? processOverride = null)
    {
        Directory.CreateDirectory(directory);
        foreach (var name in new[] { "JumpRunAsm.exe", "JumpNavAsm.exe", "Dev.exe" })
            File.WriteAllBytes(Path.Combine(directory, name), new byte[] { 0 }); // Task metadata only; never executed.
        return new(live, settings => new M2JumpTasksAdapter(new SampleJumpTasks(Path.Combine(directory, "JumpRunAsm.exe"), _ => { },
            DevTaskTargets.Create(DevTaskTargets.ResolveMode(processOverride, settings.AppSettings.DevJumpListTransport),
                Path.Combine(directory, "Dev.exe")))), store, apply, _ => { });
    }

    private sealed class FailingStore : ISettingsStore
    {
        public SettingsLoadResult Load() => new(SettingsLoadStatus.Missing, null, []);
        public SettingsSaveResult Save(LauncherSettings settings) => new(false, [new("$", "TestFailure", "private fake")]);
    }

    public void Dispose() { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
}
