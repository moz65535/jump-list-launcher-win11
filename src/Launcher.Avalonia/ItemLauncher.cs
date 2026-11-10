using System.Diagnostics;
namespace Launcher.AvaloniaApp;
internal static class ItemLauncher
{
    internal static string ResolveTarget(string? target)
    {
        if (string.IsNullOrWhiteSpace(target)) throw new ArgumentException("起動対象を入力してください。");
        target = target.Trim();
        // APP-01 initial data used these bare Windows executable names.
        if (target.Equals("notepad.exe", StringComparison.OrdinalIgnoreCase) || target.Equals("calc.exe", StringComparison.OrdinalIgnoreCase))
            target = Path.Combine(Environment.SystemDirectory, target);
        if (!Path.IsPathFullyQualified(target) || !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(target))
            throw new ArgumentException("存在する EXE の絶対パスを指定してください。");
        return target;
    }
    internal static void Validate(string? name, string? target, string? directory)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("表示名を入力してください。");
        ResolveTarget(target);
        if (!string.IsNullOrWhiteSpace(directory) && (!Path.IsPathFullyQualified(directory) || !Directory.Exists(directory)))
            throw new ArgumentException("作業ディレクトリは存在する絶対パスを指定してください。");
    }
    internal static void Start(Item item)
    {
        if (item.Kind != "Task") throw new InvalidOperationException("実行できないアイテムです。");
        Validate(item.Name, item.Target, item.WorkingDirectory);
        string target = ResolveTarget(item.Target);
        var info = new ProcessStartInfo { FileName = target, Arguments = item.Arguments ?? "", UseShellExecute = false,
            WorkingDirectory = string.IsNullOrWhiteSpace(item.WorkingDirectory) ? Path.GetDirectoryName(target)! : item.WorkingDirectory };
        using var process = Process.Start(info) ?? throw new InvalidOperationException("プロセスを開始できませんでした。");
    }
}
