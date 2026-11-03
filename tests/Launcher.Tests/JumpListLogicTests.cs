using System.Windows.Shell;

namespace Launcher.Tests;

public class JumpListLogicTests
{
    private static string DirectoryPath() =>
        Path.Combine(IpcIntegrationTests.Root, "artifacts", "test-data", Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData(0, "メモ帳", "notepad.exe", "エクスプローラー", "explorer.exe")]
    [InlineData(1, "PowerShell", "powershell.exe", "コマンドプロンプト", "cmd.exe")]
    public void CreatesDirectAppTasksAndSeparateHelperTasks(int group, string firstTitle, string firstExe, string secondTitle, string secondExe)
    {
        var tasks = new SampleJumpTasks(IpcIntegrationTests.Helper).Create(group);
        Assert.Equal(4, tasks.Count);
        Assert.Equal(firstTitle, tasks[0].Title);
        Assert.Equal(firstExe, Path.GetFileName(tasks[0].ApplicationPath), ignoreCase: true);
        Assert.Equal(secondTitle, tasks[1].Title);
        Assert.Equal(secondExe, Path.GetFileName(tasks[1].ApplicationPath), ignoreCase: true);
        foreach (var task in tasks.Take(2))
        {
            Assert.NotEqual(IpcIntegrationTests.Helper, task.ApplicationPath);
            Assert.True(Path.IsPathFullyQualified(task.ApplicationPath));
            Assert.True(File.Exists(task.ApplicationPath));
            Assert.Equal("", task.Arguments);
            Assert.False(string.IsNullOrWhiteSpace(task.Description));
            Assert.Null(task.CustomCategory);
        }
        Assert.Equal("前のグループ", tasks[2].Title);
        Assert.Equal(AppIdentity.IsDev ? "p" : "--prev", tasks[2].Arguments);
        Assert.Equal("次のグループ", tasks[3].Title);
        Assert.Equal(AppIdentity.IsDev ? "n" : "--next", tasks[3].Arguments);
        foreach (var task in tasks.Skip(2))
        {
            Assert.Equal(AppIdentity.IsDev ? Path.Combine(AppContext.BaseDirectory, "JumpNavAsm.exe") : IpcIntegrationTests.Helper, task.ApplicationPath);
            Assert.Equal(Path.GetDirectoryName(IpcIntegrationTests.Helper), task.WorkingDirectory);
        }
    }

    [Theory]
    [InlineData(0, GroupCommand.Next, 1)]
    [InlineData(1, GroupCommand.Next, 0)]
    [InlineData(0, GroupCommand.Previous, 1)]
    [InlineData(1, GroupCommand.Previous, 0)]
    public void CommitsAndSavesOnlyAfterSuccessfulApply(int initial, GroupCommand command, int expected)
    {
        var groups = new GroupController(initial);
        var state = new GroupStateStore(DirectoryPath(), _ => { });
        var tasks = new SampleJumpTasks(IpcIntegrationTests.Helper);
        var applied = false;
        var service = new JumpListService(groups, tasks, state, items =>
        {
            Assert.Equal(initial, groups.CurrentGroup);
            Assert.Equal(tasks.Create(expected)[0].ApplicationPath, items[0].ApplicationPath);
            applied = true;
        }, _ => { });
        Assert.Equal(expected, service.ChangeGroup(command));
        Assert.True(applied);
        Assert.True(service.ShellStateKnown);
        Assert.Equal(expected, groups.CurrentGroup);
        Assert.Equal(expected, state.Load());
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    public void InvalidGroupsCannotBuildOrChangeState(int invalid)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SampleJumpTasks(IpcIntegrationTests.Helper).Create(invalid));
        var groups = new GroupController();
        Assert.Throws<ArgumentOutOfRangeException>(() => groups.SetGroup(invalid));
        Assert.Equal(0, groups.CurrentGroup);
    }

    [Fact]
    public void UpdateFailureRetainsStateAndRestoresPreviousShellTasks()
    {
        var directory = DirectoryPath();
        var logs = new List<string>();
        var store = new GroupStateStore(directory, logs.Add);
        store.Save(0);
        var groups = new GroupController();
        var applications = new List<string>();
        var service = new JumpListService(groups, new SampleJumpTasks(IpcIntegrationTests.Helper), store, tasks =>
        {
            applications.Add(Path.GetFileName(tasks[0].ApplicationPath));
            if (applications.Count == 1) throw new InvalidOperationException("Apply rejected");
        }, logs.Add);
        Assert.Throws<InvalidOperationException>(() => service.ChangeGroup(GroupCommand.Next));
        Assert.Equal(new[] { "powershell.exe", "notepad.exe" }, applications);
        Assert.Equal(0, groups.CurrentGroup);
        Assert.Equal(0, store.Load());
        Assert.True(service.ShellStateKnown);
        Assert.Contains(logs, line => line.Contains("previous group restored"));
    }

    [Fact]
    public void FailedRestoreExplicitlyMarksUnknownShellState()
    {
        var groups = new GroupController();
        var logs = new List<string>();
        var service = new JumpListService(groups, new SampleJumpTasks(IpcIntegrationTests.Helper),
            new GroupStateStore(DirectoryPath(), logs.Add), _ => throw new InvalidOperationException("Shell unavailable"), logs.Add);
        Assert.Throws<InvalidOperationException>(() => service.ChangeGroup(GroupCommand.Next));
        Assert.Equal(0, groups.CurrentGroup);
        Assert.False(service.ShellStateKnown);
        Assert.Contains(logs, line => line.Contains("Shell state UNKNOWN"));
    }

    [Fact]
    public void CancellationDuringApplyPreventsCommitAndRestoresOldGroup()
    {
        var groups = new GroupController();
        using var cancellation = new CancellationTokenSource();
        var calls = 0;
        var service = new JumpListService(groups, new SampleJumpTasks(IpcIntegrationTests.Helper),
            new GroupStateStore(DirectoryPath(), _ => { }), _ =>
            {
                if (++calls == 1) cancellation.Cancel();
            }, _ => { });
        Assert.Throws<OperationCanceledException>(() => service.ChangeGroup(GroupCommand.Next, cancellation.Token));
        Assert.Equal(2, calls);
        Assert.Equal(0, groups.CurrentGroup);
    }

    [Fact]
    public void SaveFailureDoesNotUndoAcceptedRuntimeAndShellUpdate()
    {
        var directory = DirectoryPath();
        Directory.CreateDirectory(directory);
        var blocked = Path.Combine(directory, "blocked");
        File.WriteAllText(blocked, "This is a file, not a directory.");
        var logs = new List<string>();
        var groups = new GroupController();
        var service = new JumpListService(groups, new SampleJumpTasks(IpcIntegrationTests.Helper),
            new GroupStateStore(blocked, logs.Add), _ => { }, logs.Add);
        Assert.Equal(1, service.ChangeGroup(GroupCommand.Next));
        Assert.Equal(1, groups.CurrentGroup);
        Assert.True(service.ShellStateKnown);
        Assert.Contains(logs, line => line.Contains("State save failed"));
    }

    [Fact]
    public void InitializeUsesRestoredGroup()
    {
        var groups = new GroupController(1);
        var calls = 0;
        var service = new JumpListService(groups, new SampleJumpTasks(IpcIntegrationTests.Helper),
            new GroupStateStore(DirectoryPath(), _ => { }), tasks =>
            {
                calls++;
                Assert.Equal("PowerShell", tasks[0].Title);
            }, _ => { });
        service.Initialize();
        Assert.Equal(1, calls);
        Assert.Equal(1, groups.CurrentGroup);
        Assert.True(service.ShellStateKnown);
    }

    [Fact]
    public void InvalidCommandDoesNotPermanentlyLockUpdates()
    {
        var service = new JumpListService(new GroupController(), new SampleJumpTasks(IpcIntegrationTests.Helper),
            new GroupStateStore(DirectoryPath(), _ => { }), _ => { }, _ => { });
        Assert.Throws<ArgumentOutOfRangeException>(() => service.ChangeGroup((GroupCommand)999));
        Assert.Equal(1, service.ChangeGroup(GroupCommand.Next));
    }

    [Fact]
    public void ReentrantUpdateCannotOvertakeTheCurrentUpdate()
    {
        JumpListService? service = null;
        var groups = new GroupController();
        service = new JumpListService(groups, new SampleJumpTasks(IpcIntegrationTests.Helper),
            new GroupStateStore(DirectoryPath(), _ => { }), _ =>
            {
                Assert.Throws<InvalidOperationException>(() => service!.ChangeGroup(GroupCommand.Previous));
            }, _ => { });
        Assert.Equal(1, service.ChangeGroup(GroupCommand.Next));
        Assert.Equal(1, groups.CurrentGroup);
    }

    [Theory]
    [InlineData("{\"group\":0}", 0)]
    [InlineData("{\"group\":1}", 1)]
    [InlineData("{\"group\":-1}", 0)]
    [InlineData("{\"group\":2}", 0)]
    [InlineData("{\"group\":\"1\"}", 0)]
    [InlineData("{\"group\":true}", 0)]
    [InlineData("{}", 0)]
    [InlineData("not json", 0)]
    [InlineData("null", 0)]
    public void LoadsValidStateOrFallsBackSafely(string json, int expected)
    {
        var directory = DirectoryPath();
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "state.json"), json);
        Assert.Equal(expected, new GroupStateStore(directory, _ => { }).Load());
    }

    [Fact]
    public void MissingStateIsGroupZero()
    {
        Assert.Equal(0, new GroupStateStore(DirectoryPath(), _ => { }).Load());
    }

    [Fact]
    public void SaveAndReloadSurvivesRestartAndLeavesNoTemporaryFile()
    {
        var directory = DirectoryPath();
        Assert.True(new GroupStateStore(directory, _ => { }).Save(1));
        Assert.Equal(1, new GroupStateStore(directory, _ => { }).Load());
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
    }

    [Fact]
    public void OversizedStateIsRejected()
    {
        var directory = DirectoryPath();
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "state.json"), new string(' ', 5000) + "{\"group\":1}");
        Assert.Equal(0, new GroupStateStore(directory, _ => { }).Load());
    }
}
