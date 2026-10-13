using System.IO;
using System.Windows.Shell;

namespace Launcher;

public sealed class SampleJumpTasks
{
    private readonly string helper;
    private readonly string[] applications;

    public SampleJumpTasks(string helperPath)
    {
        helper = RequireExecutable(helperPath);
        var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        applications =
        [
            RequireExecutable(Path.Combine(system, "notepad.exe")),
            RequireExecutable(Path.Combine(windows, "explorer.exe")),
            RequireExecutable(Path.Combine(system, "WindowsPowerShell", "v1.0", "powershell.exe")),
            RequireExecutable(Path.Combine(system, "cmd.exe"))
        ];
    }

    private static string RequireExecutable(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path))
            throw new FileNotFoundException("A sample executable is unavailable.", path);
        return Path.GetFullPath(path);
    }

    public IReadOnlyList<JumpTask> Create(int group)
    {
        if (group is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(group));
        return
        [
            Task(group == 0 ? "メモ帳" : "PowerShell", applications[group * 2], "", "アプリを直接起動します"),
            Task(group == 0 ? "エクスプローラー" : "コマンドプロンプト", applications[group * 2 + 1], "", "アプリを直接起動します"),
            Task("前のグループ", helper, "--prev", "前のアプリグループへ切り替えます"),
            Task("次のグループ", helper, "--next", "次のアプリグループへ切り替えます")
        ];
    }

    private static JumpTask Task(string title, string executable, string arguments, string description) => new()
    {
        Title = title, Description = description, ApplicationPath = executable,
        Arguments = arguments, WorkingDirectory = Path.GetDirectoryName(executable)!,
        IconResourcePath = executable, IconResourceIndex = 0
        // No custom category: use the basic Tasks section without recent/frequent destinations.
    };
}
