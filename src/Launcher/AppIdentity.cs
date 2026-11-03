using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Launcher;

public static class AppIdentity
{
    private static string BuildValue(string key) => typeof(AppIdentity).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == key).Value!;
    public static string Channel { get; } = BuildValue("LauncherChannel");
    public static bool IsDev => Channel == "Dev";
    public static string Id { get; } = BuildValue("LauncherAppId");
    public static string DisplayName { get; } = BuildValue("LauncherDisplayName");
    public static string Prefix { get; } = BuildValue("LauncherPrefix");
    public static string ExecutableName => Prefix + ".exe";
    public static string DataOverrideVariable { get; } = BuildValue("LauncherDataOverride");
    public const string SandboxVariable = "JUMPLIST_LAUNCHER_TEST_SCOPE";
    public static string? TestScope
    {
        get
        {
            var value = Environment.GetEnvironmentVariable(SandboxVariable);
            if (string.IsNullOrEmpty(value)) return null;
            if (value.Length != 32 || value.Any(c => !char.IsAsciiHexDigit(c)))
                throw new InvalidOperationException("Test scope must be a 32-digit GUID in N format.");
            return value.ToLowerInvariant();
        }
    }
    public static string EndpointPrefix => Prefix + (TestScope is { } s ? ".test-" + s : "");
    public static string DefaultDataDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Prefix);
    public static string DataDirectory
    {
        get
        {
            if (TestScope is { } scope)
                return Path.Combine(Path.GetTempPath(), "JumpListLauncher-Channels", scope, Channel);
            var value = Environment.GetEnvironmentVariable(DataOverrideVariable);
            if (!string.IsNullOrEmpty(value) && !Path.IsPathFullyQualified(value))
                throw new InvalidOperationException("Data override must be absolute.");
            var path = string.IsNullOrEmpty(value) ? DefaultDataDirectory : Path.GetFullPath(IsDev ? Path.Combine(value, "Dev") : value);
            var other = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                IsDev ? "JumpListLauncher" : "JumpListLauncher.Dev");
            // Reject aliases through junctions as well as direct paths into the other channel's data.
            for (var directory = new DirectoryInfo(path); directory is not null; directory = directory.Parent)
            {
                if (string.Equals(directory.FullName, other, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Cross-channel data overrides are forbidden.");
                if (directory.Exists && (directory.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("Reparse points are not supported in data overrides.");
            }
            return path;
        }
    }
    public static string DevRegistrationFile => Path.Combine(DataDirectory, "dev-shell-enabled.txt");
    public static string ShortcutName => DisplayName + ".lnk";
    public static bool ShellEnabled => TestScope is null && (!IsDev ||
        (File.Exists(DevRegistrationFile) && string.Equals(File.ReadAllText(DevRegistrationFile).Trim(),
            Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)));
    public static string V1Name(string sid, int session) => $"{EndpointPrefix}.v1.{sid}.session-{session}";
    public static string V2Name(string sid, int session) => $"{EndpointPrefix}.{sid}.{session}.v2";
    public static string InstanceName(string sid, int session) => $"Local\\{EndpointPrefix}.{sid}.{session}.instance";
    public static string GateName(string sid, int session) => $"Local\\{EndpointPrefix}.{sid}.{session}.startup";
    public static void SetCurrentProcess(Action<string> log)
    {
        var result = SetCurrentProcessExplicitAppUserModelID(Id);
        log($"Channel={Channel} AppUserModelID={Id} HRESULT=0x{result:X8}");
        Marshal.ThrowExceptionForHR(result);
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);
}
