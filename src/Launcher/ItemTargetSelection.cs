using System.IO;
using System.Security;

namespace Launcher;

// Shared by Explorer drops and browse results. Only metadata is read; targets are never opened.
public sealed record ItemTargetSelection(string Name, TargetType TargetType, string Target)
{
    public static bool TryCreate(IReadOnlyList<string>? paths, out ItemTargetSelection? selection, out string error)
    {
        selection = null;
        error = "EXE・.lnk・.url・フォルダーを1件指定してください。";
        if (paths is null || paths.Count == 0) return false;
        if (paths.Count != 1) { error = "複数ファイルの一括登録は未対応です。"; return false; }
        try
        {
            var path = paths[0];
            if (string.IsNullOrWhiteSpace(path) || path.Any(char.IsControl) || !Path.IsPathFullyQualified(path)
                || path.IndexOfAny(['"', '<', '>', '|', '*', '?']) >= 0 || path.StartsWith(@"\\.\", StringComparison.Ordinal)
                || path.Skip(2).Contains(':'))
            { error = "通常のファイルまたはフォルダーの絶対パスを指定してください。"; return false; }
            var target = Path.GetFullPath(path);
            var folder = (File.GetAttributes(target) & FileAttributes.Directory) != 0;
            TargetType? type = folder ? Launcher.TargetType.Folder : Path.GetExtension(target).ToLowerInvariant() switch
            {
                ".exe" => Launcher.TargetType.Executable,
                ".lnk" => Launcher.TargetType.Shortcut,
                ".url" => Launcher.TargetType.InternetShortcut,
                _ => null
            };
            if (type is null) { error = "この拡張子は未対応です。EXE・.lnk・.url・フォルダーを指定してください。"; return false; }
            var name = folder ? Path.GetFileName(Path.TrimEndingDirectorySeparator(target)) : Path.GetFileNameWithoutExtension(target);
            if (string.IsNullOrWhiteSpace(name)) name = target; // Drive/share roots have no final name component.
            selection = new(name, type.Value, target);
            error = "";
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException
            or NotSupportedException or SecurityException)
        {
            error = "対象が存在しないか、パスやアクセス権を確認できません。入力内容を保持しています。";
            return false;
        }
    }
}
