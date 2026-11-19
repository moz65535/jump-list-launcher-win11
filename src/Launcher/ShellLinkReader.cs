using System.IO;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace Launcher;

internal sealed record ShellLinkTarget(string Target, string Arguments, string? WorkingDirectory,
    LaunchWindowState WindowState, uint Flags = 0);

internal static class ShellLinkReader
{
    internal const uint RunAsUser = 0x00002000;
    // MSI, compatibility activation and link-to-link resolution are outside C2a.
    internal const uint SpecialLaunchFlags = 0x00001000 | 0x00020000 | 0x00800000;

    internal static ShellLinkTarget Read(string path) => Read(path, requireSupportedSavedShowCommand: false);

    internal static ShellLinkTarget Read(string path, bool requireSupportedSavedShowCommand)
    {
        // Check saved flags before COM can normalize the link. Keep a read-only lease
        // through Load so another writer cannot replace the file between these checks.
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Span<byte> header = stackalloc byte[76];
        file.ReadExactly(header);
        if (BinaryPrimitives.ReadUInt32LittleEndian(header) != 76 ||
            new Guid(header.Slice(4, 16)) != new Guid("00021401-0000-0000-C000-000000000046"))
            throw new InvalidDataException("Invalid Shell Link header.");
        var savedFlags = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(20, 4));
        if ((savedFlags & (RunAsUser | SpecialLaunchFlags)) != 0)
            return new("", "", null, LaunchWindowState.Normal, savedFlags);
        // COM can normalize unsupported saved values to SW_SHOWNORMAL.
        const int showCommandOffset = 0x3C;
        if (requireSupportedSavedShowCommand)
            _ = ReadWindowState(BinaryPrimitives.ReadInt32LittleEndian(header[showCommandOffset..]));
        object link = new ShellLinkInterop.ShellLink();
        try
        {
            ((IPersistFile)link).Load(path, 0); // STGM_READ; never Save or Resolve.
            ((ShellLinkInterop.IShellLinkDataList)link).GetFlags(out var flags);
            // Reject before GetPath: advertised links must not trigger installer resolution.
            if ((flags & (RunAsUser | SpecialLaunchFlags)) != 0)
                return new("", "", null, LaunchWindowState.Normal, flags);
            var shell = (ShellLinkInterop.IShellLinkW)link;
            var target = new StringBuilder(32768);
            var arguments = new StringBuilder(32768);
            var directory = new StringBuilder(32768);
            shell.GetPath(target, target.Capacity, IntPtr.Zero, 4); // SLGP_RAWPATH
            shell.GetArguments(arguments, arguments.Capacity);
            shell.GetWorkingDirectory(directory, directory.Capacity);
            shell.GetShowCmd(out var show);
            if (target.Length >= target.Capacity - 1 || arguments.Length >= arguments.Capacity - 1 || directory.Length >= directory.Capacity - 1)
                throw new InvalidDataException("Shortcut text may be truncated.");
            var window = ReadWindowState(show);
            return new(Environment.ExpandEnvironmentVariables(target.ToString()), arguments.ToString(),
                Environment.ExpandEnvironmentVariables(directory.ToString()), window, flags);
        }
        finally { Marshal.FinalReleaseComObject(link); }
    }

    private static LaunchWindowState ReadWindowState(int show) => show switch
    {
        1 => LaunchWindowState.Normal,
        3 => LaunchWindowState.Maximized,
        7 => LaunchWindowState.Minimized,
        _ => throw new InvalidDataException("Unsupported shortcut show command.")
    };
}

internal static class ShellLinkInterop
{
    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    internal class ShellLink { }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int size, IntPtr findData, uint flags);
        void GetIDList(out IntPtr list);
        void SetIDList(IntPtr list);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder description, int size);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string description);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder directory, int size);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string directory);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder arguments, int size);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int command);
        void SetShowCmd(int command);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int size, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(IntPtr window, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }

    [ComImport, Guid("45E2B4AE-B1C3-11D0-B92F-00A0C90312E1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellLinkDataList
    {
        void AddDataBlock(IntPtr block);
        void CopyDataBlock(uint signature, out IntPtr block);
        void RemoveDataBlock(uint signature);
        void GetFlags(out uint flags);
        void SetFlags(uint flags);
    }
}
