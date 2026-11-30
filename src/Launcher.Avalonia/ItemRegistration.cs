using System.Runtime.InteropServices;

namespace Launcher.AvaloniaApp;

internal static class ItemRegistration
{
    internal static Item[] FromDroppedPaths(IEnumerable<string?> paths) => paths.Select(FromDroppedPath).ToArray();

    internal static Item FromDroppedPath(string? path) => FromDroppedPath(path, null);

    internal static Item FromDroppedPath(string? path, string? shellName)
    {
#if LAUNCHER_GENERAL || LAUNCHER_UI_REVIEW
        return FromDroppedPath(path, shellName, ReadKnownFolderDisplayName);
#else
        return FromDroppedPath(path, shellName, null);
#endif
    }

    internal static Item FromDroppedPath(string? path, string? shellName, Func<string, string?>? readKnownFolderName)
    {
        if (path is null || !Path.IsPathFullyQualified(path))
            throw new ArgumentException("ファイルまたはフォルダーのパスを取得できません。");
        string? name = GetDriveName(path) ?? shellName ?? readKnownFolderName?.Invoke(path) ??
            GetShortcutName(path) ??
            Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl)) name = path;
        // An enumerated network share can be registered before the user has access to it.
        // ItemLauncher still validates access when opening the share.
        if (!ItemLauncher.IsNetworkRoot(path))
            ItemLauncher.CreateStartInfo(name, path, null, null);
        return new Item { Name = name, Target = path };
    }

    internal static Item FromAppsFolderDrop(string? name, string? parsingName, string? appId, string? filePath,
        Func<string, bool> verifyResolvedApp)
    {
        if (!ShellFolder.IsValidAppId(appId))
            throw new ArgumentException("アプリの識別子を取得または確認できません。");
        if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl))
            throw new ArgumentException("アプリの表示名を取得できません。");
        if (filePath is not null || !ShellFolder.MatchesAppIdentity(appId, parsingName, appId))
            throw new ArgumentException("ドロップされた AppsFolder アプリの識別情報を確認できません。");
        if (!verifyResolvedApp(appId!))
            throw new ArgumentException("AppsFolder から同じアプリを確認できませんでした。");
        return new Item { Name = name, AppsFolderAumid = appId };
    }

#if LAUNCHER_GENERAL || LAUNCHER_UI_REVIEW
    private static readonly Guid DesktopFolderId = new("B4BFCC3A-DB2C-424C-B029-7FE99A87C641");
    private static readonly Guid DownloadsFolderId = new("374DE290-123F-4565-9164-39C4925E467B");

    private static string? ReadKnownFolderDisplayName(string path) =>
        ReadKnownFolderDisplayName(path, GetKnownFolderPath, ReadShellDisplayName);

    internal static string? ReadKnownFolderDisplayName(string path, Func<Guid, string?> getFolderPath,
        Func<string, string?> readShellName)
    {
        if (path.Any(char.IsControl)) return null;

        string fullPath = NormalizePath(path);
        string? folderPath = getFolderPath(DesktopFolderId);
        if (!Matches(folderPath)) folderPath = getFolderPath(DownloadsFolderId);
        if (!Matches(folderPath)) return null;

        string? name = readShellName(folderPath!);
        return string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl) ? null : name;

        bool Matches(string? knownPath) => knownPath is not null &&
            string.Equals(fullPath, NormalizePath(knownPath), StringComparison.OrdinalIgnoreCase);

        static string NormalizePath(string value) =>
            Path.GetFullPath(value).Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar)
                .TrimEnd(Path.DirectorySeparatorChar);
    }

    private static string? GetKnownFolderPath(Guid id)
    {
        if (!OperatingSystem.IsWindows()) return null;

        // Resolve the configured path without probing any redirected network location.
        const uint dontVerify = 0x4000; // KF_FLAG_DONT_VERIFY
        IntPtr path = IntPtr.Zero;
        try
        {
            return SHGetKnownFolderPath(in id, dontVerify, IntPtr.Zero, out path) >= 0
                ? Marshal.PtrToStringUni(path)
                : null;
        }
        finally { Marshal.FreeCoTaskMem(path); }
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetKnownFolderPath(in Guid id, uint flags, IntPtr token, out IntPtr path);
#endif

    private static string? GetDriveName(string path)
    {
        if (!OperatingSystem.IsWindows() || !ItemLauncher.IsDriveLetterRoot(path)) return null;
        string letter = path[..2].ToUpperInvariant();
        var drive = new DriveInfo(letter);
        DriveType type = drive.DriveType;

        // A mapped drive has a share name in the Shell. Avoid asking the remote
        // volume for a label just to assign the initial display name.
        if (type is DriveType.Fixed or DriveType.Removable or DriveType.CDRom or DriveType.Ram)
        {
            try
            {
                if (drive.IsReady)
                {
                    string label = drive.VolumeLabel;
                    if (!string.IsNullOrWhiteSpace(label) && !label.Any(char.IsControl))
                        return $"{label}({letter})";
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Media can be removed between the readiness and label checks.
            }
        }

        if (type == DriveType.Fixed) return $"ローカルディスク({letter})";

        // Use the Shell's more specific name for USB, card readers and optical drives.
        string? shellName = ReadShellDisplayName(path);
        if (!string.IsNullOrWhiteSpace(shellName) && !shellName.Any(char.IsControl))
        {
            if (type == DriveType.Removable && shellName == $"USB ドライブ ({letter})")
                return $"USBドライブ({letter})";
            return shellName;
        }

        return type switch
        {
            DriveType.Removable => $"リムーバブルドライブ({letter})",
            DriveType.CDRom => $"光学ドライブ({letter})",
            DriveType.Network => $"ネットワークドライブ({letter})",
            DriveType.Ram => $"RAMディスク({letter})",
            _ => null
        };
    }

    internal static string? GetShortcutName(string target)
    {
        string path = target;
        if (!Path.IsPathFullyQualified(path))
        {
            if (!Uri.TryCreate(target, UriKind.Absolute, out var uri) || !uri.IsFile ||
                !uri.IsWellFormedOriginalString() || !Path.IsPathFullyQualified(uri.LocalPath)) return null;
            path = uri.LocalPath;
        }

        string extension = Path.GetExtension(path);
        if ((!extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase) &&
             !extension.Equals(".url", StringComparison.OrdinalIgnoreCase)) || Directory.Exists(path)) return null;

        string? displayName = ReadShellDisplayName(path);
        if (!string.IsNullOrWhiteSpace(displayName) && !displayName.Any(char.IsControl))
            return displayName.Trim();

        string fallback = Path.GetFileNameWithoutExtension(path);
        return string.IsNullOrWhiteSpace(fallback) ? Path.GetFileName(path) : fallback;
    }

    internal static string? ReadShellDisplayName(string path)
    {
        if (!OperatingSystem.IsWindows() || path.Any(char.IsControl) || path.Contains('"')) return null;

        const uint normalDisplay = 0; // SIGDN_NORMALDISPLAY
        IShellItem? item = null;
        try
        {
            Guid iid = typeof(IShellItem).GUID;
            return SHCreateItemFromParsingName(path, IntPtr.Zero, in iid, out item) >= 0 && item is not null
                ? ReadShellItemName(item, normalDisplay)
                : null;
        }
        catch (COMException)
        {
            return null;
        }
        finally
        {
            if (item is not null) Marshal.ReleaseComObject(item);
        }
    }

    internal static string? ReadShellItemName(IShellItem item, uint format)
    {
        IntPtr name = IntPtr.Zero;
        try
        {
            return item.GetDisplayName(format, out name) >= 0 ? Marshal.PtrToStringUni(name) : null;
        }
        finally { Marshal.FreeCoTaskMem(name); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, in Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem? item);

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellItem
    {
        // Slots preceding GetDisplayName in the native IShellItem vtable.
        [PreserveSig] int BindToHandler(IntPtr bindContext, in Guid handler, in Guid iid, out IntPtr result);
        [PreserveSig] int GetParent(out IntPtr parent);
        [PreserveSig] int GetDisplayName(uint format, out IntPtr name);
    }

    internal static void Append(Group group, Item[] additions, Action save)
    {
        if (additions.Length == 0) return;
        int order = group.Items.Count == 0 ? -1 : group.Items.Max(item => item.Order);
        // Check the final position before modifying the group.
        if (order > int.MaxValue - additions.Length)
            throw new ArgumentException("並び順の上限に達したため追加できません。");
        foreach (var item in additions)
            item.Order = ++order;

        int originalCount = group.Items.Count;
        group.Items.AddRange(additions);
        try { save(); }
        catch
        {
            group.Items.RemoveRange(originalCount, additions.Length);
            throw;
        }
    }
}
