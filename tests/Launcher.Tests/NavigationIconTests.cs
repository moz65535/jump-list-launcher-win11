namespace Launcher.Tests;

public sealed class NavigationIconTests
{
    [Fact]
    public void ReceiverTypeIsOnlyIncludedInDevAssembly()
    {
        Assert.Equal(AppIdentity.IsDev, typeof(AppIdentity).Assembly.GetType("Launcher.DevNavigationReceiver") is not null);
        Assert.Equal(AppIdentity.IsDev, typeof(AppIdentity).Assembly.GetType("Launcher.DevNavWarmup") is not null);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void NavigationIconsKeepExecutionOrderAndUseMatchingChannelResources(int group)
    {
        var helper = IpcIntegrationTests.Helper;
        var expectedIcons = Path.Combine(Path.GetDirectoryName(helper)!, $"JumpListLauncher.NavIcons.{AppIdentity.Channel}.dll");
        Assert.True(File.Exists(expectedIcons));
        var tasks = new SampleJumpTasks(helper).Create(group);
        Assert.Equal(4, tasks.Count);
        Assert.Equal(new[] { "前のグループ", "次のグループ" }, tasks.Skip(2).Select(t => t.Title));
        Assert.Equal(AppIdentity.IsDev ? new[] { "p", "n" } : new[] { "--prev", "--next" }, tasks.Skip(2).Select(t => t.Arguments));
        Assert.Equal(new[] { 0, 1 }, tasks.Skip(2).Select(t => t.IconResourceIndex));
        Assert.All(tasks.Skip(2), task =>
        {
            Assert.Equal(AppIdentity.IsDev ? Path.Combine(Path.GetDirectoryName(helper)!, "JumpNavAsm.exe") : Path.GetFullPath(helper), task.ApplicationPath);
            Assert.Equal(Path.GetDirectoryName(helper), task.WorkingDirectory);
            Assert.Equal(expectedIcons, task.IconResourcePath);
            Assert.True(Path.IsPathFullyQualified(task.IconResourcePath));
        });
        Assert.All(tasks.Take(2), task =>
        {
            Assert.Equal(task.ApplicationPath, task.IconResourcePath);
            Assert.Equal(0, task.IconResourceIndex);
        });
    }

    [Fact]
    public void MissingNavigationDllKeepsHelperExecutionAndItsOriginalIconFallback()
    {
        var folder = Path.Combine(IpcIntegrationTests.Root, "artifacts", "navigation-icon-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var helper = Path.Combine(folder, "JumpCommand.exe");
        File.Copy(IpcIntegrationTests.Helper, helper);
        if (AppIdentity.IsDev) File.Copy(Path.Combine(AppContext.BaseDirectory, "JumpNavAsm.exe"), Path.Combine(folder, "JumpNavAsm.exe"));
        var logs = new List<string>();
        var tasks = new SampleJumpTasks(helper, logs.Add).Create(0).Skip(2).ToArray();
        Assert.Equal(AppIdentity.IsDev ? new[] { "p", "n" } : new[] { "--prev", "--next" }, tasks.Select(t => t.Arguments));
        Assert.All(tasks, task =>
        {
            Assert.Equal(AppIdentity.IsDev ? Path.Combine(folder, "JumpNavAsm.exe") : helper, task.ApplicationPath);
            Assert.Equal(helper, task.IconResourcePath);
            Assert.Equal(0, task.IconResourceIndex);
        });
        Assert.Contains($"JumpListLauncher.NavIcons.{AppIdentity.Channel}.dll", Assert.Single(logs));
    }

    [Fact]
    public void NormalAutoItemFallbackStillUsesHelperIconZero()
    {
        var settings = M2Settings.Create();
        var item = new LauncherItem
        {
            Id = Guid.NewGuid(), GroupId = settings.ActiveGroupId, Order = 0,
            Name = "Folder", TargetType = TargetType.Folder, Target = Path.GetTempPath(),
            Icon = new() { Mode = IconMode.Auto }
        };
        settings = settings with { Items = new[] { item } };
        var tasks = new M2JumpTasksAdapter(new SampleJumpTasks(IpcIntegrationTests.Helper)).Create(settings, settings.ActiveGroupId);
        Assert.Equal(3, tasks.Count);
        Assert.Equal(IpcIntegrationTests.Helper, tasks[0].ApplicationPath);
        Assert.Equal(IpcIntegrationTests.Helper, tasks[0].IconResourcePath);
        Assert.Equal(0, tasks[0].IconResourceIndex);
        Assert.Equal("--run-item " + item.Id.ToString(AppIdentity.IsDev ? "N" : "D"), tasks[0].Arguments);
        Assert.Equal(AppIdentity.IsDev ? new[] { "p", "n" } : new[] { "--prev", "--next" }, tasks.Skip(1).Select(t => t.Arguments));
    }
}
