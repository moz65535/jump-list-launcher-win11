using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace Launcher;

internal sealed class KnownFolderResolutionException(string code, int hresult, string message) : Exception(message)
{
    internal string Code { get; } = code;
    public override string ToString() => $"{base.ToString()} HRESULT=0x{hresult:X8}";
}

internal static class KnownFolderShell
{
    internal const uint FolderAttribute = 0x20000000; // SFGAO_FOLDER
    private const uint LinkAttribute = 0x00010000; // Do not follow a Shell link to another object.
    private const uint StreamAttribute = 0x00400000; // Reject file/container ambiguity for parsed Shell items.
    internal delegate int ResolveIdList(out IntPtr pidl);

    // A short-lived STA keeps COM objects and PIDL ownership on the same thread, even
    // when IPC dispatch runs on a thread-pool MTA. NOASYNC completes the Shell request
    // before that thread exits; it does not wait for a window to become visible.
    internal static void Open(Guid id, CancellationToken cancellation,
        Action<ExecuteInfo>? execute = null)
        => OpenCore((out IntPtr pidl) => SHGetKnownFolderIDList(in id, 0, IntPtr.Zero, out pidl),
            false, cancellation, execute);

    internal static void OpenShellItem(string name, CancellationToken cancellation,
        Action<ExecuteInfo>? execute = null, ResolveIdList? resolve = null,
        Action<IntPtr>? validate = null)
    {
        if (!ShellParsingName.IsValid(name))
            throw new KnownFolderResolutionException("LaunchRejected", 0, "An explicit Shell parsing name is required.");
        // Shell's protocol parser accepts CLSID-relative children that the desktop
        // parser may reject without this prefix. This remains namespace parsing only.
        var parsingName = name.StartsWith("::", StringComparison.Ordinal) ? "shell:" + name : name;
        OpenCore(resolve ?? ((out IntPtr pidl) => SHParseDisplayName(parsingName, IntPtr.Zero, out pidl, 0, out _)),
            true, cancellation, execute, validate);
    }

    private static void OpenCore(ResolveIdList resolve, bool rejectStreams, CancellationToken cancellation,
        Action<ExecuteInfo>? execute, Action<IntPtr>? validate = null)
    {
        cancellation.ThrowIfCancellationRequested();
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { OpenOnSta(resolve, rejectStreams, cancellation, execute ?? Execute, validate); }
            catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
        }) { IsBackground = true, Name = "Folder Shell" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        // Do not abandon a live side effect on cancellation: the IPC request ID stays
        // reserved until this worker completes and releases all native resources.
        thread.Join();
        failure?.Throw();
    }

    private static void OpenOnSta(ResolveIdList resolve, bool rejectStreams, CancellationToken cancellation,
        Action<ExecuteInfo> execute, Action<IntPtr>? validate)
    {
        var hr = CoInitializeEx(IntPtr.Zero, 0x2 | 0x4); // STA | DISABLE_OLE1DDE
        Marshal.ThrowExceptionForHR(hr);
        IntPtr pidl = IntPtr.Zero;
        try
        {
            cancellation.ThrowIfCancellationRequested();
            hr = resolve(out pidl);
            CheckResolution(hr);
            if (pidl == IntPtr.Zero)
                throw new KnownFolderResolutionException("TargetNotFound", hr, "No PIDL returned.");
            if (validate is null) ValidateFolder(pidl, rejectStreams);
            else validate(pidl);
            cancellation.ThrowIfCancellationRequested();
            execute(new ExecuteInfo
            {
                Size = Marshal.SizeOf<ExecuteInfo>(), Mask = 0x4 | 0x100 | 0x400,
                Verb = "open", IdList = pidl, Show = 1 // IDLIST | NOASYNC | FLAG_NO_UI; SW_SHOWNORMAL
            });
        }
        finally
        {
            if (pidl != IntPtr.Zero) Marshal.FreeCoTaskMem(pidl);
            CoUninitialize();
        }
    }

    internal static void ValidateFolder(IntPtr pidl, bool rejectStreams = false)
    {
        IShellItem? item = null;
        try
        {
            var iid = typeof(IShellItem).GUID;
            CheckResolution(SHCreateItemFromIDList(pidl, in iid, out item));
            CheckResolution(item.GetAttributes(FolderAttribute | LinkAttribute | (rejectStreams ? StreamAttribute : 0), out var attributes));
            EnsureFolder(attributes, rejectStreams);
        }
        finally { if (item is not null) Marshal.FinalReleaseComObject(item); }
    }

    internal static void EnsureFolder(uint attributes, bool rejectStreams = false)
    {
        if ((attributes & FolderAttribute) == 0 || (attributes & LinkAttribute) != 0 ||
            (rejectStreams && (attributes & StreamAttribute) != 0))
            throw new KnownFolderResolutionException("LaunchRejected", 0, "The resolved object is not a direct folder.");
    }

    internal static void CheckResolution(int hr)
    {
        if (hr >= 0) return;
        var code = hr switch
        {
            unchecked((int)0x80070057) or unchecked((int)0x80070002) or unchecked((int)0x80070003) => "TargetNotFound",
            unchecked((int)0x80070005) => "AccessDenied", _ => "LaunchRejected"
        };
        throw new KnownFolderResolutionException(code, hr, "Shell resolution or attribute query failed.");
    }

    internal static void Execute(ExecuteInfo info)
    {
        // NOCLOSEPROCESS is deliberately absent: no process handle is requested.
        if (!ShellExecuteExW(ref info)) throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct ExecuteInfo
    {
        internal int Size;
        internal uint Mask;
        internal IntPtr Window;
        [MarshalAs(UnmanagedType.LPWStr)] internal string? Verb;
        [MarshalAs(UnmanagedType.LPWStr)] internal string? File;
        [MarshalAs(UnmanagedType.LPWStr)] internal string? Parameters;
        [MarshalAs(UnmanagedType.LPWStr)] internal string? Directory;
        internal int Show;
        internal IntPtr Instance;
        internal IntPtr IdList;
        [MarshalAs(UnmanagedType.LPWStr)] internal string? Class;
        internal IntPtr ClassKey;
        internal uint HotKey;
        internal IntPtr IconOrMonitor;
        internal IntPtr Process;
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr context, in Guid handler, in Guid iid, out IntPtr result);
        [PreserveSig] int GetParent(out IShellItem parent);
        [PreserveSig] int GetDisplayName(uint kind, out IntPtr name);
        [PreserveSig] int GetAttributes(uint mask, out uint attributes);
        [PreserveSig] int Compare(IShellItem other, uint hint, out int order);
    }

    [DllImport("ole32.dll")] private static extern int CoInitializeEx(IntPtr reserved, uint flags);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();
    [DllImport("shell32.dll")] private static extern int SHGetKnownFolderIDList(in Guid id, uint flags, IntPtr token, out IntPtr pidl);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHParseDisplayName(string name, IntPtr context, out IntPtr pidl, uint mask, out uint attributes);
    [DllImport("shell32.dll")] private static extern int SHCreateItemFromIDList(IntPtr pidl, in Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShellExecuteExW(ref ExecuteInfo info);
}
