using System.Runtime.InteropServices;

namespace Launcher.AvaloniaApp;

internal static class WindowsFilePicker
{
    internal static Task<string?> PickAsync(IntPtr owner)
    {
        var completion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { completion.SetResult(Pick(owner)); }
            catch (Exception ex) { completion.SetException(ex); }
        })
        {
            IsBackground = true
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private static string? Pick(IntPtr owner)
    {
        const uint forceFileSystem = 0x40;
        const uint noDereferenceLinks = 0x00100000;
        const uint dontAddToRecent = 0x02000000;
        const uint fileSystemPath = 0x80058000; // SIGDN_FILESYSPATH
        const int cancelled = unchecked((int)0x800704C7);

        var clsid = new Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7"); // CLSID_FileOpenDialog
        object instance = Activator.CreateInstance(Type.GetTypeFromCLSID(clsid, throwOnError: true)!)!;
        ItemRegistration.IShellItem? item = null;
        try
        {
            var dialog = (IFileDialog)instance;
            dialog.GetOptions(out uint options);
            dialog.SetOptions(options | forceFileSystem | noDereferenceLinks | dontAddToRecent);
            dialog.SetTitle("ファイルを選択");
            int hr = dialog.Show(owner);
            if (hr == cancelled) return null;
            Marshal.ThrowExceptionForHR(hr);
            dialog.GetResult(out item);
            return ItemRegistration.ReadShellItemName(item, fileSystemPath)
                ?? throw new InvalidOperationException("ファイルシステム上のパスを持つ対象を選択してください。");
        }
        finally
        {
            if (item is not null) Marshal.ReleaseComObject(item);
            Marshal.ReleaseComObject(instance);
        }
    }

    [ComImport, Guid("42F85136-DB7E-439C-85F1-E4075D135FC8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileDialog
    {
        // Declaration order matches IModalWindow followed by the IFileDialog vtable.
        [PreserveSig] int Show(IntPtr owner);
        void SetFileTypes(uint count, IntPtr filters);
        void SetFileTypeIndex(uint index);
        void GetFileTypeIndex(out uint index);
        void Advise(IntPtr events, out uint cookie);
        void Unadvise(uint cookie);
        void SetOptions(uint options);
        void GetOptions(out uint options);
        void SetDefaultFolder(IntPtr item);
        void SetFolder(IntPtr item);
        void GetFolder(out IntPtr item);
        void GetCurrentSelection(out IntPtr item);
        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetFileName(out IntPtr name);
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
        void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
        void GetResult([MarshalAs(UnmanagedType.Interface)] out ItemRegistration.IShellItem item);
    }
}
