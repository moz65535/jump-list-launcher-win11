
#if (LAUNCHER_GENERAL && !LAUNCHER_GENERAL_SHELL_TEST) || LAUNCHER_DEVELOPMENT_VM
using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Launcher.AvaloniaApp;

internal sealed class WindowsJumpListSlotRegistry : IJumpListSlotRegistry
{
    internal const string KeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    internal const string ValueName = "JumpListItems_Maximum";
    private const int NotFound = 2;
    private const int MoreData = 234;
    private const int QueryValue = 0x1;
    private const int SetValue = 0x2;
    private const int Registry64 = 0x100;

    public SlotValue ReadUser() => Read(RegistryHive.CurrentUser);
    public SlotValue ReadSystem() => Read(RegistryHive.LocalMachine);

    private static SlotValue Read(RegistryHive hive)
    {
        // RegistryKey.Handle reopens predefined hives with write access. Open only the target key.
        using var root = new SafeRegistryHandle((IntPtr)(int)hive, ownsHandle: false);
        int result = RegOpenKeyEx(root, KeyPath, 0, QueryValue | Registry64, out var opened);
        using var key = opened;
        if (result == NotFound) return SlotValue.Missing;
        if (result != 0) throw new Win32Exception(result);

        var data = new byte[sizeof(uint)];
        // Read type and contents together. A size retry never returns metadata from the first call.
        for (int attempt = 0; attempt < 4; attempt++)
        {
            uint length = (uint)data.Length;
            result = RegQueryValueEx(key, ValueName, IntPtr.Zero, out uint type, data, ref length);
            if (result == NotFound) return SlotValue.Missing;
            if (result == MoreData)
            {
                if (length <= data.Length || length > 1024 * 1024)
                    throw new IOException("レジストリ値のサイズを確認できません。");
                data = new byte[length];
                continue;
            }
            if (result != 0) throw new Win32Exception(result);
            if (type == 4 && length == sizeof(uint))
                return SlotValue.Dword(BinaryPrimitives.ReadUInt32LittleEndian(data));
            // Unsupported values are never written. Keep a fingerprint for comparison without displaying their contents.
            return new(SlotValueState.Unsupported, Type: type,
                Detail: Convert.ToHexString(SHA256.HashData(data.AsSpan(0, (int)length))));
        }
        throw new IOException("レジストリ値が読み取り中に変化しました。");
    }

    public void WriteUser(SlotValue value)
    {
        using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        int result = RegOpenKeyEx(root.Handle, KeyPath, 0, SetValue | Registry64, out var opened);
        using var key = opened;
        if (result != 0) throw new Win32Exception(result);

        if (value == SlotValue.Missing)
            result = RegDeleteValue(key, ValueName);
        else if (value.CanRestore && value.Number is uint number)
        {
            var data = new byte[sizeof(uint)];
            BinaryPrimitives.WriteUInt32LittleEndian(data, number);
            result = RegSetValueEx(key, ValueName, 0, 4, data, data.Length);
        }
        else
            throw new ArgumentException("REG_DWORD または未設定が必要です。", nameof(value));
        if (result != 0) throw new Win32Exception(result);
    }

    [DllImport("advapi32.dll", EntryPoint = "RegDeleteValueW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegDeleteValue(SafeRegistryHandle key, string valueName);

    [DllImport("advapi32.dll", EntryPoint = "RegSetValueExW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegSetValueEx(SafeRegistryHandle key, string valueName, int reserved,
        uint type, byte[] data, int length);
    [DllImport("advapi32.dll", EntryPoint = "RegOpenKeyExW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegOpenKeyEx(SafeRegistryHandle key, string subKey, int options, int access,
        out SafeRegistryHandle result);

    [DllImport("advapi32.dll", EntryPoint = "RegQueryValueExW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegQueryValueEx(SafeRegistryHandle key, string valueName, IntPtr reserved,
        out uint type, [Out] byte[] data, ref uint length);
}
#elif LAUNCHER_UI_REVIEW
using System.Buffers.Binary;

namespace Launcher.AvaloniaApp;

internal sealed class ReviewJumpListSlotRegistry(string path) : IJumpListSlotRegistry
{
    // Scenario changes affect only the simulated system value or the simulated read path.
    internal int Scenario { get; set; }

    public SlotValue ReadUser()
    {
        if (Scenario == 3) return SlotValue.Failed("模擬の読み取りエラー");
        try
        {
            AtomicLauncherFile.RejectReparsePoint(Path.GetDirectoryName(path)!);
            AtomicLauncherFile.RejectReparsePoint(path);
            byte[] data = File.ReadAllBytes(path);
            if (data.Length != sizeof(uint)) throw new IOException("模擬のユーザー設定を読み取れません。");
            return SlotValue.Dword(BinaryPrimitives.ReadUInt32LittleEndian(data));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        { return SlotValue.Missing; }
    }

    public SlotValue ReadSystem() => Scenario switch
    {
        1 => SlotValue.Missing,
        2 => new(SlotValueState.Unsupported, Type: 1, Detail: "fixture"),
        4 => SlotValue.Dword(uint.MaxValue),
        _ => SlotValue.Dword(20)
    };

    public void WriteUser(SlotValue value)
    {
        AtomicLauncherFile.RejectReparsePoint(path);
        if (value == SlotValue.Missing)
        {
            File.Delete(path);
            return;
        }
        var data = new byte[sizeof(uint)];
        BinaryPrimitives.WriteUInt32LittleEndian(data, value.Number!.Value);
        AtomicLauncherFile.Commit(path, data, File.Exists(path));
    }
}
#endif
