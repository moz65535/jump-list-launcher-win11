using System.Diagnostics;
namespace Launcher.AvaloniaApp;
internal static class ItemLauncher
{
    internal static ProcessStartInfo CreateStartInfo(string? name, string? target, string? arguments, string? directory)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("表示名を入力してください。");
        if (string.IsNullOrWhiteSpace(target)) throw new ArgumentException("起動対象を入力してください。");
        target = target.Trim();
        if (target.Any(c => char.IsControl(c) || c == '"'))
            throw new ArgumentException("起動対象に制御文字または引用符は使用できません。");

        // APP-01 initial data used these bare Windows executable names.
        if (target.Equals("notepad.exe", StringComparison.OrdinalIgnoreCase) || target.Equals("calc.exe", StringComparison.OrdinalIgnoreCase))
            target = Path.Combine(Environment.SystemDirectory, target);

        if (!Path.IsPathFullyQualified(target))
        {
            // A drive-relative path such as C:game.exe is not a protocol target.
            if ((target.Length >= 2 && char.IsAsciiLetter(target[0]) && target[1] == ':') ||
                !Uri.TryCreate(target, UriKind.Absolute, out var uri) || !uri.IsWellFormedOriginalString())
                throw new ArgumentException("ファイル・フォルダーの絶対パス、または正しい URI を指定してください。");
            if (!uri.IsFile) return ShellOpen(target, arguments, directory);
            target = uri.LocalPath;
            if (!Path.IsPathFullyQualified(target))
                throw new ArgumentException("file URI にはファイル・フォルダーの絶対パスを指定してください。");
        }

        // A registered optical drive exists even when there is no disc to inspect.
        // A UNC computer is a Shell folder for browsing shares and has no file attributes.
        if (IsOpticalDriveRoot(target) || IsNetworkRoot(target, includeShare: false))
            return ShellOpen(target, arguments, directory);

        FileAttributes attributes;
        try { attributes = File.GetAttributes(target); }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        { throw new FileNotFoundException("起動対象が見つかりません: " + target, target, ex); }

        if (attributes.HasFlag(FileAttributes.Directory) || !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return ShellOpen(target, arguments, directory);

        if (!string.IsNullOrWhiteSpace(directory) && (!Path.IsPathFullyQualified(directory) || !Directory.Exists(directory)))
            throw new ArgumentException("作業ディレクトリは存在する絶対パスを指定してください。");
        return new ProcessStartInfo
        {
            FileName = target,
            Arguments = arguments ?? "",
            UseShellExecute = false,
            WorkingDirectory = string.IsNullOrWhiteSpace(directory) ? Path.GetDirectoryName(target)! : directory
        };
    }

    internal static bool IsDriveLetterRoot(string target) =>
        target.Length == 3 && char.IsAsciiLetter(target[0]) && target[1] == ':' && target[2] is '\\' or '/';

    internal static bool IsOpticalDriveRoot(string target) =>
        OperatingSystem.IsWindows() && IsDriveLetterRoot(target) &&
        new DriveInfo(target[..2]).DriveType == DriveType.CDRom;

    internal static bool IsNetworkRoot(string path, bool includeShare = true)
    {
        if (!path.StartsWith(@"\\", StringComparison.Ordinal)) return false;
        ReadOnlySpan<char> components = path.AsSpan(2);
        if (components.EndsWith("\\")) components = components[..^1];
        int separator = components.IndexOf('\\');
        ReadOnlySpan<char> computer = separator < 0 ? components : components[..separator];
        if (!ValidUncComponent(computer)) return false;
        return separator < 0 || (includeShare && ValidUncComponent(components[(separator + 1)..]));
    }

    private static bool ValidUncComponent(ReadOnlySpan<char> value)
    {
        if (value.IsEmpty || value.EndsWith(".") || value.EndsWith(" ") ||
            value.IndexOfAny("\\/:*?\"<>|") >= 0) return false;
        foreach (char c in value)
            if (char.IsControl(c)) return false;
        return true;
    }

    private static ProcessStartInfo ShellOpen(string target, string? arguments, string? directory)
    {
        if (!string.IsNullOrWhiteSpace(arguments) || !string.IsNullOrWhiteSpace(directory))
            throw new ArgumentException("起動引数と作業ディレクトリを指定できるのは EXE ファイルのみです。入力欄を空にしてください。");
        return new ProcessStartInfo { FileName = target, UseShellExecute = true };
    }

    internal static void Start(Item item)
    {
        if (item.Kind != "Task") throw new InvalidOperationException("実行できないアイテムです。");
        if (item.ShellParsingName is not null)
        {
            ShellFolder.Open(item);
            return;
        }
        var info = CreateStartInfo(item.Name, item.Target, item.Arguments, item.WorkingDirectory);
        // A successful Shell open can reuse an existing process and return no process handle.
        using var process = Process.Start(info);
        if (!info.UseShellExecute && process is null)
            throw new InvalidOperationException("プロセスを開始できませんでした。");
    }
}
