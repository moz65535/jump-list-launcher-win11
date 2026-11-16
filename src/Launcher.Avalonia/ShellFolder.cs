using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Launcher.AvaloniaApp;

internal static class ShellFolder
{
    private const uint DesktopParsing = 0x80028000, FileSystemPath = 0x80058000, NormalDisplay = 0;
    // Restrict persistence and execution to the supported namespace roots. No subpaths, verbs or arguments.
    private static readonly HashSet<Guid> Roots =
    [
        new("20D04FE0-3AEA-1069-A2D8-08002B30309D"), // This PC
        new("645FF040-5081-101B-9F08-00AA002F954E"), // Recycle Bin
        new("26EE0668-A00A-44D7-9371-BEB064C98683"), // Control Panel
        new("21EC2020-3AEA-1069-A2DD-08002B30309D"), // All Control Panel Items
        new("F02C1A0D-BE21-4350-88B0-7367FC96EF3C"), // Network
        new("031E4825-7B94-4DC3-B131-E946B44C8DD5"), // Libraries
        new("F874310E-B6B7-47DC-BC84-B9E6B38F5903"), // Home
        new("679F85CB-0220-4080-B29B-5540CC05AAB6"), // Quick Access (Explorer version dependent)
        new("E88865EA-0E1C-4E20-9AA6-EDCD0212C87C"), // Gallery
    ];

    internal static bool IsSupported(string? parsingName) =>
        parsingName is { Length: 40 } && parsingName.StartsWith("::", StringComparison.Ordinal) &&
        Guid.TryParseExact(parsingName.AsSpan(2), "B", out var id) && Roots.Contains(id);

    // CIDA: one absolute parent PIDL followed by relative child PIDLs. Validate every
    // offset and ITEMIDLIST terminator before passing a pointer to the Shell.
    internal static int[] ReadOffsets(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4) throw InvalidDrop();
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(data);
        if (count == 0 || count > (data.Length - 8) / 4 || count > 16384) throw InvalidDrop();
        var offsets = new int[(int)count + 1];
        int header = 4 + offsets.Length * 4;
        for (int i = 0; i < offsets.Length; i++)
        {
            int offset = BinaryPrimitives.ReadInt32LittleEndian(data[(4 + i * 4)..]);
            if (offset < header || offset > data.Length - 2) throw InvalidDrop();
            offsets[i] = offset;
        }

        // A PIDL may only occupy its own region. Duplicate offsets can share a PIDL.
        var sorted = offsets.Distinct().Order().ToArray();
        for (int i = 0; i < sorted.Length; i++)
        {
            int cursor = sorted[i], end = i + 1 < sorted.Length ? sorted[i + 1] : data.Length;
            while (true)
            {
                if (cursor > end - 2) throw InvalidDrop();
                int size = BinaryPrimitives.ReadUInt16LittleEndian(data[cursor..]);
                if (size == 0) break;
                if (size < 2 || size > end - cursor) throw InvalidDrop();
                cursor += size;
            }
        }
        return offsets;
    }

    internal static Item[] ReadDrop(byte[] data, Func<Item[]>? readFileDrop, bool allowFileOnly)
    {
        var offsets = ReadOffsets(data);
        var items = new Item[offsets.Length - 1];
        bool requiresShellDrop = false;
        var pinned = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            nint source = pinned.AddrOfPinnedObject();
            for (int i = 1; i < offsets.Length; i++)
            {
                nint pidl = ILCombine(source + offsets[0], source + offsets[i]);
                if (pidl == 0) throw InvalidDrop();
                try
                {
                    string? parsingName = GetName(pidl, DesktopParsing);
                    if (IsSupported(parsingName))
                    {
                        string? name = GetName(pidl, NormalDisplay);
                        if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl) ||
                            !TryResolve(parsingName, out nint resolved))
                            throw new ArgumentException("特殊フォルダーを再解決できません: " + parsingName);
                        try
                        {
                            if (!ILIsEqual(pidl, resolved) &&
                                !string.Equals(parsingName, GetName(resolved, DesktopParsing), StringComparison.OrdinalIgnoreCase))
                                throw new ArgumentException("特殊フォルダーを同じ対象として復元できません: " + name);
                        }
                        finally { Marshal.FreeCoTaskMem(resolved); }
                        items[i - 1] = new Item { Name = name, ShellParsingName = parsingName };
                        requiresShellDrop = true;
                    }
                    else if (GetDroppedPath(pidl, parsingName) is { } path)
                    {
                        // Validate file paths only after choosing between CIDA and the existing CF_HDROP path.
                        items[i - 1] = new Item { Target = path };
                        // Explorer can offer network roots as links. Some roots are missing
                        // from CF_HDROP or have a different path there.
                        if (ItemLauncher.IsNetworkRoot(path))
                        {
                            items[i - 1].Name = GetName(pidl, NormalDisplay) ?? "";
                            requiresShellDrop = true;
                        }
                        else if (ItemLauncher.IsOpticalDriveRoot(path)) requiresShellDrop = true;
                    }
                    else
                    {
                        throw new ArgumentException("このShell項目には対応する永続識別子がありません: " +
                            (GetName(pidl, NormalDisplay) ?? parsingName ?? "不明"));
                    }
                }
                finally { ILFree(pidl); }
            }
        }
        finally { pinned.Free(); }

        if (!requiresShellDrop && !allowFileOnly)
            throw new ArgumentException("ファイルを登録するにはコピー可能なドロップが必要です。");
        if (!requiresShellDrop && readFileDrop is not null) return readFileDrop();
        return items.Select(item => item.ShellParsingName is null
            ? ItemRegistration.FromDroppedPath(item.Target, item.Name.Length == 0 ? null : item.Name)
            : item).ToArray();
    }

    private static string? GetDroppedPath(nint pidl, string? parsingName)
    {
        if (GetName(pidl, FileSystemPath) is { } path && Path.IsPathFullyQualified(path)) return path;
        // A computer in Explorer's Network folder has a UNC parsing name but no SIGDN_FILESYSPATH.
        return parsingName is not null && ItemLauncher.IsNetworkRoot(parsingName, includeShare: false)
            ? parsingName : null;
    }

    internal static bool TryResolve(string? parsingName, out nint pidl)
    {
        pidl = 0;
        if (!IsSupported(parsingName) || !OperatingSystem.IsWindows()) return false;
        if (SHParseDisplayName(parsingName!, 0, out pidl, 0, out _) >= 0 && pidl != 0) return true;
        Marshal.FreeCoTaskMem(pidl);
        pidl = 0;
        return false;
    }

    internal static string? GetName(nint pidl, uint format)
    {
        int result = SHGetNameFromIDList(pidl, format, out nint name);
        try { return result >= 0 ? Marshal.PtrToStringUni(name) : null; }
        finally { Marshal.FreeCoTaskMem(name); }
    }

    internal static void Open(Item item)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        using var com = new ShellIcons.ComApartment(2); // STA, also on the cold --run-item path.
        if (!com.Usable) throw new InvalidOperationException("Windows Shell を初期化できません。");
        if (string.IsNullOrWhiteSpace(item.Name) || item.Target != "" || item.Arguments != "" ||
            item.WorkingDirectory != "" || !TryResolve(item.ShellParsingName, out nint pidl))
            throw new ArgumentException("登録された特殊フォルダーを解決できません。");
        try
        {
            var info = new ShellExecuteInfo
            {
                Size = (uint)Marshal.SizeOf<ShellExecuteInfo>(),
                Mask = 0x0000000C | 0x00000100 | 0x00000400, // INVOKEIDLIST, NOASYNC, FLAG_NO_UI
                Show = 1, // SW_SHOWNORMAL
                IdList = pidl
            };
            if (!ShellExecuteExW(ref info)) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        finally { Marshal.FreeCoTaskMem(pidl); }
    }

    private static ArgumentException InvalidDrop() => new("Shell のドロップデータが不正です。");

    [StructLayout(LayoutKind.Sequential)]
    private struct ShellExecuteInfo
    {
        public uint Size, Mask;
        public nint Window, Verb, File, Parameters, Directory;
        public int Show;
        public nint Instance, IdList, Class, ClassKey;
        public uint HotKey;
        public nint IconOrMonitor, Process;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHParseDisplayName(string name, nint bindContext, out nint pidl, uint input, out uint output);
    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetNameFromIDList(nint pidl, uint format, out nint name);
    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern nint ILCombine(nint parent, nint child);
    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern bool ILIsEqual(nint first, nint second);
    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern void ILFree(nint pidl);
    [DllImport("shell32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern bool ShellExecuteExW(ref ShellExecuteInfo info);
}
