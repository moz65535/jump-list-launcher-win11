using System;
using System.IO;
using System.Text;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

public static class LauncherShortcut
{
    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLink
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
    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey { public Guid Format; public uint Id; }
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public IntPtr Pointer;
    }
    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        void SetValue(ref PropertyKey key, ref PropVariant value);
        void Commit();
    }
    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant value);

    private static PropertyKey AppIdKey()
    {
        return new PropertyKey { Format = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Id = 5 };
    }
#if LAUNCHER_GENERAL || LAUNCHER_UI_REVIEW
    private static string? ReadAppId(IPropertyStore store, out int hr)
    {
        PropertyKey key = AppIdKey();
        hr = store.GetValue(ref key, out PropVariant value);
        try
        {
            return hr >= 0 && value.Type == 31 ? Marshal.PtrToStringUni(value.Pointer) : null;
        }
        finally
        {
            int clearResult = PropVariantClear(ref value);
            if (hr >= 0) hr = clearResult;
        }
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetPropertyStoreFromIDList(IntPtr pidl, uint flags, in Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);

    internal static string? TryReadAppId(IntPtr pidl)
    {
        Guid iid = typeof(IPropertyStore).GUID;
        int hr = SHGetPropertyStoreFromIDList(pidl, 0, in iid, out IPropertyStore store);
        try
        {
            string? appId = hr >= 0 && store is not null ? ReadAppId(store, out hr) : null;
            if (hr >= 0 && appId is not null) return appId;
            System.Diagnostics.Trace.TraceWarning($"Could not read Shell item AppUserModel.ID (0x{hr:X8}).");
            return null;
        }
        finally { if (store is not null) Marshal.ReleaseComObject(store); }
    }

    public static (string AppId, string Target, string Arguments, string WorkingDirectory) Read(string shortcut)
    {
        object link = new ShellLink();
        try
        {
            ((IPersistFile)link).Load(shortcut, 0);
            IShellLink shell = (IShellLink)link;
            StringBuilder target = new StringBuilder(32768), arguments = new StringBuilder(32768), directory = new StringBuilder(32768);
            shell.GetPath(target, target.Capacity, IntPtr.Zero, 4); // SLGP_RAWPATH; never Resolve or save.
            shell.GetArguments(arguments, arguments.Capacity);
            shell.GetWorkingDirectory(directory, directory.Capacity);
            if (target.Length >= target.Capacity - 1 || arguments.Length >= arguments.Capacity - 1 ||
                directory.Length >= directory.Capacity - 1)
                throw new InvalidDataException("Shortcut properties are truncated.");

            string? appId = ReadAppId((IPropertyStore)link, out int hr);
            Marshal.ThrowExceptionForHR(hr);
            if (appId is null) throw new InvalidDataException("Shortcut AppUserModelID is missing.");
            return (appId, target.ToString(), arguments.ToString(), directory.ToString());
        }
        finally { Marshal.FinalReleaseComObject(link); }
    }
#endif
#if !LAUNCHER_GENERAL || LAUNCHER_DEPLOYMENT_TOOL
    public static void Create(string executable, string shortcut, string appId)
    {
        if (!File.Exists(executable)) throw new FileNotFoundException("Build Launcher first.", executable);
        if (File.Exists(shortcut)) throw new IOException("Existing shortcut will not be overwritten.");
        object link = new ShellLink();
        try
        {
            IShellLink shell = (IShellLink)link;
            shell.SetPath(executable);
            shell.SetWorkingDirectory(Path.GetDirectoryName(executable) ?? throw new InvalidDataException("Missing executable parent."));
            shell.SetDescription("JumpList Launcher for Windows 11");
            shell.SetIconLocation(executable, 0);
            shell.SetShowCmd(1);
            PropertyKey key = AppIdKey();
            PropVariant value = new PropVariant { Type = 31, Pointer = Marshal.StringToCoTaskMemUni(appId) };
            try
            {
                IPropertyStore properties = (IPropertyStore)link;
                properties.SetValue(ref key, ref value);
                properties.Commit();
            }
            finally { Marshal.ThrowExceptionForHR(PropVariantClear(ref value)); }
            ((IPersistFile)link).Save(shortcut, true);
        }
        finally { Marshal.FinalReleaseComObject(link); }
        Verify(shortcut, executable, appId);
    }
    public static void Verify(string shortcut, string executable, string appId)
    {
        object link = new ShellLink();
        try
        {
            ((IPersistFile)link).Load(shortcut, 0);
            StringBuilder path = new StringBuilder(32768);
            ((IShellLink)link).GetPath(path, path.Capacity, IntPtr.Zero, 4); // SLGP_RAWPATH
            if (!String.Equals(path.ToString(), executable, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Shortcut target mismatch.");
            PropertyKey key = AppIdKey();
            PropVariant value;
            int hr = ((IPropertyStore)link).GetValue(ref key, out value);
            try
            {
                Marshal.ThrowExceptionForHR(hr);
                if (value.Type != 31 || Marshal.PtrToStringUni(value.Pointer) != appId)
                    throw new InvalidDataException("Shortcut AppUserModelID mismatch.");
            }
            finally { Marshal.ThrowExceptionForHR(PropVariantClear(ref value)); }
        }
        finally { Marshal.FinalReleaseComObject(link); }
    }
#endif
}
