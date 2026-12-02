using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Diagnostics;
#if LAUNCHER_GENERAL_SHELL_TEST
using System.Globalization;
using System.Reflection;
#endif
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
#if LAUNCHER_GENERAL_SHELL_TEST
using ShellInterop.Core;
#endif

namespace Launcher.AvaloniaApp;

#if LAUNCHER_GENERAL_SHELL_TEST || LAUNCHER_DEPLOYMENT_TOOL
internal sealed record GeneralFileIdentity(string Path, ulong Volume, ulong FileIdLow, ulong FileIdHigh, string? ContentHash)
{
    internal bool Matches(GeneralFileIdentity other) =>
        string.Equals(Path, other.Path, StringComparison.OrdinalIgnoreCase) &&
        Volume == other.Volume && FileIdLow == other.FileIdLow && FileIdHigh == other.FileIdHigh &&
        ContentHash == other.ContentHash;
}

internal sealed record GeneralShellSetup(string AppId, string UserSid, GeneralFileIdentity Executable,
    GeneralFileIdentity Shortcut, GeneralFileIdentity SettingsDirectory)
{
    internal bool Matches(GeneralShellSetup other) => AppId == other.AppId && UserSid == other.UserSid &&
        Executable.Matches(other.Executable) && Shortcut.Matches(other.Shortcut) && SettingsDirectory.Matches(other.SettingsDirectory);

#else
internal static class GeneralShellSetup
{
#endif

#if LAUNCHER_GENERAL_SHELL_TEST
    // RETIRED_PENDING_REMOVAL: DEC-003. See docs/DESIGN-DECISIONS.md. Do not extend or reactivate this component.
    internal static GeneralShellSetup Inspect()
    {
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        var settingsDirectory = Path.GetDirectoryName(SettingsStore.DefaultPath)!;
        var executable = Environment.ProcessPath ?? "";
        using var identity = WindowsIdentity.GetCurrent();
        if (!Program.IdentityOk || !MatchesAppId(ProcessAppIdentity.TryGet()) || !IsLocalAbsolute(executable) ||
            string.IsNullOrWhiteSpace(identity.User?.Value))
            throw new ShellRefusedException(ShellRefusal.AppIdentityMismatch);
        if (string.IsNullOrEmpty(programs) || !IsLocalAbsolute(programs))
            throw new ShellRefusedException(ShellRefusal.ShortcutMismatch);

        var shortcut = Path.Combine(programs, ShellProfile.ShortcutName);
        GeneralFileIdentity image;
        try { image = ReadIdentity(executable, directory: false); }
        catch (Exception ex) when (IsReadFailure(ex)) { throw new ShellRefusedException(ShellRefusal.AppIdentityMismatch); }
        if (Program.LaunchImage is not { } launchImage || !launchImage.Matches(image))
            throw new ShellRefusedException(ShellRefusal.AppIdentityMismatch);

        GeneralFileIdentity link;
        try
        {
            link = ReadIdentity(shortcut, directory: false);
            using var stream = File.OpenRead(shortcut);
            var properties = global::LauncherShortcut.Read(shortcut);
            CheckShortcut(image, properties,
                path => ReadIdentity(path, directory: false),
                path => ReadIdentity(path, directory: true));
            if (!link.Matches(ReadIdentity(shortcut, directory: false)))
                throw new ShellRefusedException(ShellRefusal.ShortcutMismatch);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        { throw new ShellRefusedException(ShellRefusal.ShortcutMissing); }
        catch (Exception ex) when (IsReadFailure(ex) || ex is COMException)
        { throw new ShellRefusedException(ShellRefusal.ShortcutMismatch); }

        try
        {
            return new(ShellProfile.AppId, identity.User.Value, image, link,
                ReadIdentity(settingsDirectory, directory: true));
        }
        catch (Exception ex) when (IsReadFailure(ex)) { throw new ShellRefusedException(ShellRefusal.InvalidConfiguration); }
    }

#endif

    internal static bool MatchesAppId(string? observed) => string.Equals(observed, ShellProfile.AppId, StringComparison.Ordinal);

#if LAUNCHER_GENERAL_SHELL_TEST
    private static readonly string? TestGuestSid = ReadTestGuestMetadata("GeneralShellTestGuestSid");
    private static readonly string? TestGuestSessionId = ReadTestGuestMetadata("GeneralShellTestGuestSessionId");

    private static string? ReadTestGuestMetadata(string key)
    {
        var matches = typeof(GeneralShellSetup).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Where(attribute => attribute.Key == key).Take(2).ToArray();
        return matches.Length == 1 ? matches[0].Value : null;
    }

    internal static bool MatchesTestGuest(string? sid, int sessionId) =>
        MatchesTestGuest(sid, sessionId, TestGuestSid, TestGuestSessionId);

    internal static bool MatchesTestGuest(string? sid, int sessionId, string? allowedSid, string? allowedSessionId) =>
        !string.IsNullOrEmpty(allowedSid) && string.Equals(sid, allowedSid, StringComparison.Ordinal) &&
        int.TryParse(allowedSessionId, NumberStyles.None, CultureInfo.InvariantCulture, out int expected) &&
        expected > 0 && sessionId == expected && allowedSessionId == expected.ToString(CultureInfo.InvariantCulture);

    internal static bool IsTestGuest()
    {
        if (!Environment.UserInteractive) return false;
        using var identity = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!IsLocalAbsolute(localAppData)) return false;
        var expectedImage = Path.Combine(localAppData,
            "Programs", ShellProfile.SettingsDirectory, "app", "Launcher.Avalonia.exe");
        return MatchesTestGuest(identity.User?.Value, process.SessionId) && identity.Groups is { } groups &&
            !groups.Contains(administrators) && !new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator) &&
            string.Equals(Environment.ProcessPath, expectedImage, StringComparison.OrdinalIgnoreCase);
    }
#endif

#if !LAUNCHER_GENERAL_SHELL_TEST
#if LAUNCHER_DEPLOYMENT_TOOL
    internal static string InstalledImage(string localAppData) =>
        Path.Combine(localAppData, "Programs", ShellProfile.SettingsDirectory, "app", "Launcher.Avalonia.exe");

    internal static bool PermitsGeneral(string? sid, bool interactive, int session, bool? elevated,
        string? image, string localAppData) =>
        !string.IsNullOrWhiteSpace(sid) && interactive && session > 0 && elevated == false &&
        IsLocalAbsolute(localAppData) && string.Equals(image, InstalledImage(localAppData), StringComparison.OrdinalIgnoreCase);

#else
    internal static bool IsGeneralUser() => IsInteractiveUser();
#endif

    internal static bool IsInteractiveUser()
    {
        // Reject a thread impersonation token. Use the process token and its elevation state.
        using var impersonation = WindowsIdentity.GetCurrent(ifImpersonating: true);
        if (impersonation is not null) return false;
        using var identity = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        const int tokenElevation = 20;
        bool? elevated = GetTokenInformation(identity.AccessToken, tokenElevation, out int value, sizeof(int), out int size)
            && size == sizeof(int) ? value != 0 : null;
#if LAUNCHER_DEPLOYMENT_TOOL
        return PermitsGeneral(identity.User?.Value, Environment.UserInteractive, process.SessionId, elevated,
            InstalledImage(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
#else
        return !string.IsNullOrWhiteSpace(identity.User?.Value) &&
            Environment.UserInteractive && process.SessionId > 0 && elevated == false;
#endif
    }

    [DllImport("advapi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int infoClass,
        out int value, int size, out int returned);
#endif

#if LAUNCHER_GENERAL_SHELL_TEST || LAUNCHER_DEPLOYMENT_TOOL
    internal static void CheckShortcut(GeneralFileIdentity executable,
        (string AppId, string Target, string Arguments, string WorkingDirectory) properties,
        Func<string, GeneralFileIdentity> readFile, Func<string, GeneralFileIdentity> readDirectory)
    {
        if (!MatchesAppId(properties.AppId) || properties.Arguments != "" ||
            !IsLocalAbsolute(properties.Target) || !IsLocalAbsolute(properties.WorkingDirectory))
            throw new ShellRefusedException(ShellRefusal.ShortcutMismatch);

        try
        {
            if (!executable.Matches(readFile(properties.Target)) ||
                !readDirectory(Path.GetDirectoryName(executable.Path)!).Matches(readDirectory(properties.WorkingDirectory)))
                throw new ShellRefusedException(ShellRefusal.ShortcutMismatch);
        }
        catch (Exception ex) when (IsReadFailure(ex)) { throw new ShellRefusedException(ShellRefusal.ShortcutMismatch); }
    }
#endif

    internal static bool IsReadFailure(Exception ex) =>
        ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException or JsonException or Win32Exception;

#if LAUNCHER_GENERAL_SHELL_TEST || LAUNCHER_DEPLOYMENT_TOOL
    private static bool IsLocalAbsolute(string? path) =>
        path is { Length: >= 3 } && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\' &&
        !path.AsSpan(2).Contains(':') && !path.Contains('%') &&
        string.Equals(Path.GetFullPath(path), path, StringComparison.OrdinalIgnoreCase);

    internal static GeneralFileIdentity ReadIdentity(string path, bool directory)
    {
        if (!IsLocalAbsolute(path) || new DriveInfo(Path.GetPathRoot(path)!).DriveType != DriveType.Fixed)
            throw new InvalidDataException("Expected a normalized path on a local fixed drive.");
        for (string? component = path; component is not null; component = Path.GetDirectoryName(component))
        {
            if ((File.GetAttributes(component) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Reparse points are unsupported for Shell setup.");
        }

        using var handle = OpenIdentity(path, directory, FileShare.Read);
        return Identify(handle, path, directory, hash: !directory);
    }

    internal static SafeFileHandle OpenIdentity(string path, bool directory, FileShare share, bool metadataOnly = false)
    {
        if (!IsLocalAbsolute(path) || new DriveInfo(Path.GetPathRoot(path)!).DriveType != DriveType.Fixed)
            throw new InvalidDataException("Expected a normalized path on a local fixed drive.");
        const uint genericRead = 0x80000000, readAttributes = 0x80, backupSemantics = 0x02000000,
            openReparsePoint = 0x00200000, openExisting = 3;
        // A directory lease requests read access, so it participates in share checks.
        // MAX_PATH includes the terminating null. Extend only the native argument.
        const int maxPath = 260;
        string nativePath = path.Length >= maxPath ? @"\\?\" + path : path;
        var handle = CreateFile(nativePath, metadataOnly ? readAttributes : genericRead, (uint)share, IntPtr.Zero,
            openExisting, (directory ? backupSemantics : 0) | openReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw error switch
            {
                2 => new FileNotFoundException("Setup file is missing.", path),
                3 => new DirectoryNotFoundException(path),
                _ => new Win32Exception(error)
            };
        }
        return handle;
    }

    internal static GeneralFileIdentity Identify(SafeFileHandle handle, string path, bool directory, bool hash)
    {
        const int fileAttributeTagInfo = 9, fileIdInfo = 18;
        if (!GetFileInformationByHandleEx(handle, fileAttributeTagInfo, out FileAttributeTagInfo attributes,
                (uint)Marshal.SizeOf<FileAttributeTagInfo>()) ||
            (attributes.Attributes & FileAttributes.ReparsePoint) != 0 ||
            ((attributes.Attributes & FileAttributes.Directory) != 0) != directory)
            throw new IOException("Could not verify setup path attributes.");
        if (!GetFileInformationByHandleEx(handle, fileIdInfo, out FileIdInfo id, (uint)Marshal.SizeOf<FileIdInfo>()) ||
            (id.Low == 0 && id.High == 0))
            throw new IOException("Could not identify setup path.");

        var finalPath = new StringBuilder(32768);
        uint length = GetFinalPathNameByHandle(handle, finalPath, (uint)finalPath.Capacity, 0);
        if (length == 0 || length >= finalPath.Capacity ||
            !string.Equals(finalPath.ToString(), @"\\?\" + path, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Could not confirm the normalized setup path.");

        string? content = null;
        if (hash)
        {
            // Read by offset without transferring ownership or changing the handle position.
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long offset = 0;
            Span<byte> buffer = stackalloc byte[8192];
            int count;
            while ((count = RandomAccess.Read(handle, buffer, offset)) > 0)
            {
                sha.AppendData(buffer[..count]);
                offset += count;
            }
            content = Convert.ToHexString(sha.GetHashAndReset());
        }
        return new(path, id.Volume, id.Low, id.High, content);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct FileIdInfo { internal readonly ulong Volume, Low, High; }
    [StructLayout(LayoutKind.Sequential)]
    private readonly struct FileAttributeTagInfo { internal readonly FileAttributes Attributes; internal readonly uint ReparseTag; }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, uint size, uint flags);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int informationClass, out FileIdInfo info, uint size);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int informationClass, out FileAttributeTagInfo info, uint size);
#endif
}
