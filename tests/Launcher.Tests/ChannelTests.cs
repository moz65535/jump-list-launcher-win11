namespace Launcher.Tests;

[Collection("IPC")]
public sealed class ChannelTests : IDisposable
{
    private readonly Dictionary<string, string?> environment = new[] {
        AppIdentity.SandboxVariable, "JUMPLIST_LAUNCHER_DATA_DIRECTORY", "JUMPLIST_LAUNCHER_DEV_DATA_DIRECTORY"
    }.ToDictionary(k => k, Environment.GetEnvironmentVariable);
    public ChannelTests()
    {
        foreach (var key in environment.Keys) Environment.SetEnvironmentVariable(key, null);
    }
    public void Dispose()
    {
        foreach (var (key, value) in environment) Environment.SetEnvironmentVariable(key, value);
    }

    [Fact]
    public void CompiledIdentityIsConsistentAndStableRetainsExistingNames()
    {
        Assert.Contains(AppIdentity.Channel, new[] { "Stable", "Dev" });
        var suffix = AppIdentity.IsDev ? ".Dev" : "";
        Assert.Equal("JumpListLauncher" + suffix, AppIdentity.Prefix);
        Assert.Equal("JumpListLauncher.Win11" + suffix, AppIdentity.Id);
        Assert.Equal(AppIdentity.Prefix + ".exe", AppIdentity.ExecutableName);
        Assert.Equal("JumpList Launcher" + (AppIdentity.IsDev ? " Dev" : ""), AppIdentity.DisplayName);
        Assert.Equal(AppIdentity.DisplayName + ".lnk", AppIdentity.ShortcutName);
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppIdentity.Prefix), AppIdentity.DataDirectory);
        Assert.Equal(AppIdentity.Prefix + ".v1.sid.session-3", AppIdentity.V1Name("sid", 3));
        Assert.Equal(AppIdentity.Prefix + ".sid.3.v2", AppIdentity.V2Name("sid", 3));
        Assert.Equal("Local\\" + AppIdentity.Prefix + ".sid.3.instance", AppIdentity.InstanceName("sid", 3));
        Assert.Equal("Local\\" + AppIdentity.Prefix + ".sid.3.startup", AppIdentity.GateName("sid", 3));
    }

    [Fact]
    public void OtherChannelOverrideIsIgnored()
    {
        var otherKey = AppIdentity.IsDev ? "JUMPLIST_LAUNCHER_DATA_DIRECTORY" : "JUMPLIST_LAUNCHER_DEV_DATA_DIRECTORY";
        Environment.SetEnvironmentVariable(otherKey, Path.Combine(Path.GetTempPath(), "must-not-use"));
        Assert.Equal(AppIdentity.DefaultDataDirectory, AppIdentity.DataDirectory);
    }

    [Fact]
    public void OverrideCannotPointInsideOtherChannel()
    {
        var other = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            AppIdentity.IsDev ? "JumpListLauncher" : "JumpListLauncher.Dev");
        Environment.SetEnvironmentVariable(AppIdentity.DataOverrideVariable, other);
        Assert.Throws<InvalidOperationException>(() => AppIdentity.DataDirectory);
    }

    [Fact]
    public void DevOverrideHasOwnSubdirectoryAndRelativeOverridesFail()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable(AppIdentity.DataOverrideVariable, root);
        Assert.Equal(AppIdentity.IsDev ? Path.Combine(root, "Dev") : root, AppIdentity.DataDirectory);
        Environment.SetEnvironmentVariable(AppIdentity.DataOverrideVariable, "relative-path");
        Assert.Throws<InvalidOperationException>(() => AppIdentity.DataDirectory);
    }

    [Fact]
    public void TestScopeIsolatesDataEndpointsAndAlwaysDisablesShell()
    {
        var scope = Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(AppIdentity.SandboxVariable, scope.ToUpperInvariant());
        Assert.Equal(Path.Combine(Path.GetTempPath(), "JumpListLauncher-Channels", scope, AppIdentity.Channel), AppIdentity.DataDirectory);
        Assert.Contains(".test-" + scope + ".", AppIdentity.V1Name("sid", 1));
        Assert.Contains(".test-" + scope + ".", AppIdentity.V2Name("sid", 1));
        Assert.Contains(".test-" + scope + ".", AppIdentity.InstanceName("sid", 1));
        Assert.False(AppIdentity.ShellEnabled);
    }

    [Theory]
    [InlineData("../Stable")]
    [InlineData("garbage")]
    public void InvalidTestScopeFailsClosed(string scope)
    {
        Environment.SetEnvironmentVariable(AppIdentity.SandboxVariable, scope);
        Assert.Throws<InvalidOperationException>(() => AppIdentity.DataDirectory);
        Assert.Throws<InvalidOperationException>(() => AppIdentity.V1Name("sid", 1));
    }

    [Fact]
    public void JumpTasksReferToTheMatchingAppLocalHelperWithoutShellRegistration()
    {
        var helper = IpcIntegrationTests.Helper;
        var settings = M2Settings.Create();
        var tasks = new M2JumpTasksAdapter(new SampleJumpTasks(helper)).Create(settings, settings.ActiveGroupId);
        var navigation = tasks.Where(t => t.Arguments is "--next" or "--prev" or "n" or "p").ToArray();
        Assert.Equal(2, navigation.Length);
        Assert.All(navigation, t => Assert.Equal(AppIdentity.IsDev ? Path.Combine(Path.GetDirectoryName(helper)!, "JumpNavAsm.exe") : Path.GetFullPath(helper), t.ApplicationPath));
    }
}
