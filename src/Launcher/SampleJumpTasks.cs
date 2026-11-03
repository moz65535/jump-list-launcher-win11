using System.IO;
using System.Windows.Shell;

namespace Launcher;

public sealed class SampleJumpTasks
{
    private readonly string helper;
    private readonly string navigationHelper;
    private readonly string commandTarget;
    private readonly string nextArgument;
    private readonly string previousArgument;
    public string CommandHelperPath => helper;
    public string CommandTargetPath => commandTarget;
    private readonly string[] applications;
    private readonly string? navigationIcons;

    public SampleJumpTasks(string helperPath, Action<string>? log = null)
    {
        helper = RequireExecutable(helperPath);
        commandTarget = helper;
        nextArgument = AppIdentity.IsDev ? "n" : "--next";
        previousArgument = AppIdentity.IsDev ? "p" : "--prev";
        navigationHelper = AppIdentity.IsDev
            ? Path.GetFullPath(Path.Combine(Path.GetDirectoryName(helper)!, "JumpNavAsm.exe")) : helper;
        if (AppIdentity.IsDev && !File.Exists(navigationHelper))
            (log ?? (message => System.Diagnostics.Trace.TraceWarning(message)))
                ($"Navigation helper missing: {navigationHelper}; navigation is unavailable until restored.");
        var iconPath = Path.Combine(Path.GetDirectoryName(helper)!, $"JumpListLauncher.NavIcons.{AppIdentity.Channel}.dll");
        if (File.Exists(iconPath)) navigationIcons = iconPath;
        else (log ?? (message => System.Diagnostics.Trace.TraceWarning(message)))
            ($"Navigation icon resource missing: {iconPath}; using existing helper icon 0.");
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

#if JLL_DEV_NAV_ASM
    public SampleJumpTasks(string helperPath, Action<string>? log, DevTaskTargets targets) : this(helperPath, log)
    {
        if (targets.Mode == DevLinkMode.Direct)
        {
            commandTarget = targets.LauncherImage!;
            navigationHelper = targets.LauncherImage!;
            nextArgument = "--next";
            previousArgument = "--previous";
        }
    }
#endif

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
            Task("前のグループ", navigationHelper, previousArgument, "前のアプリグループへ切り替えます", navigationIcons ?? helper, 0),
            Task("次のグループ", navigationHelper, nextArgument, "次のアプリグループへ切り替えます", navigationIcons ?? helper, navigationIcons is null ? 0 : 1)
        ];
    }

    private static JumpTask Task(string title, string executable, string arguments, string description,
        string? iconResourcePath = null, int iconResourceIndex = 0) => new()
    {
        Title = title, Description = description, ApplicationPath = executable,
        Arguments = arguments, WorkingDirectory = Path.GetDirectoryName(executable)!,
        IconResourcePath = iconResourcePath ?? executable, IconResourceIndex = iconResourceIndex
        // No custom category: use the basic Tasks section without recent/frequent destinations.
    };
}
