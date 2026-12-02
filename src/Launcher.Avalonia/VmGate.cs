using Microsoft.Win32;
using ShellInterop.Core;
using System.Diagnostics;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
namespace Launcher.AvaloniaApp;

// RETIRED_PENDING_REMOVAL: DEC-002. See docs/DESIGN-DECISIONS.md. Do not extend or reactivate this component.
// Operator attestation prevents accidental use, not a malicious administrator.
internal sealed record VmApproval(string VmId, bool HostVerifiedRunning, bool CollisionChecked, bool RecoveryChecked,
    string Machine, string UserSid, int Session, string AppId, string Executable, string Shortcut, string DataDirectory);
internal sealed record VmEnvironment(bool ExplicitMode, bool Armed, bool IdentitySet, string? ProcessAppId,
    bool Interactive, bool IsHyperV, string Machine, string UserName, string UserSid, int Session,
    string Executable, string Shortcut, string DataDirectory, bool JournalExists);
internal static class VmGate
{
    private const string ConfigurationResource = "Launcher.Avalonia.VmGate.local.json";
    private static readonly JsonSerializerOptions ConfigurationJson = new()
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    internal sealed record Configuration(string VmId, string UserName);

    internal const string ShortcutName = "JumpListLauncher.Avalonia.App02.Isolated.lnk";
    internal static string DataDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JumpListLauncher.Avalonia.ShellVm");
    internal static string ShortcutPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), ShortcutName);
    internal static string ApprovalPath => Path.Combine(AppContext.BaseDirectory, "avalonia-vm-approval.json");
    internal static bool Armed { get; set; }
    internal static Configuration ReadConfiguration(Stream? source)
    {
        if (source is null)
            throw new ShellRefusedException(ShellRefusal.InvalidConfiguration);

        Configuration? configuration;
        try { configuration = JsonSerializer.Deserialize<Configuration>(source, ConfigurationJson); }
        catch (JsonException) { throw new ShellRefusedException(ShellRefusal.InvalidConfiguration); }

        if (configuration?.VmId is not { Length: 36 } ||
            !Guid.TryParseExact(configuration.VmId, "D", out var id) || id == Guid.Empty ||
            configuration.UserName is not { Length: > 0 and <= 20 } userName ||
            userName != userName.Trim() || userName.EndsWith('.') ||
            userName.IndexOfAny(['"', '/', '\\', '[', ']', ':', ';', '|', '=', ',', '+', '*', '?', '<', '>', '@']) >= 0 ||
            userName.Any(char.IsControl))
            throw new ShellRefusedException(ShellRefusal.InvalidConfiguration);

        return configuration;
    }

    private static Configuration ReadBuildConfiguration()
    {
        using var source = typeof(VmGate).Assembly.GetManifestResourceStream(ConfigurationResource);
        return ReadConfiguration(source);
    }

    internal static void Validate(Configuration configuration, VmApproval? a, VmEnvironment e,
        Action<string, string, string> verifyShortcut, bool requireArmed = true)
    {
        if (!e.ExplicitMode || (requireArmed && !e.Armed) || a is null || !a.HostVerifiedRunning || !a.CollisionChecked || !a.RecoveryChecked ||
            !string.Equals(a.VmId, configuration.VmId, StringComparison.OrdinalIgnoreCase) || !e.Interactive || !e.IsHyperV ||
            !e.IdentitySet || e.ProcessAppId != ShellProfile.AppId || a.AppId != ShellProfile.AppId ||
            !string.Equals(e.UserName, configuration.UserName, StringComparison.OrdinalIgnoreCase) || e.Session <= 0 ||
            string.IsNullOrWhiteSpace(e.UserSid) || a.UserSid != e.UserSid || a.Session != e.Session ||
            string.IsNullOrWhiteSpace(e.Machine) || a.Machine != e.Machine ||
            !SamePath(a.Executable, e.Executable) || !SamePath(a.Shortcut, e.Shortcut) ||
            !SamePath(a.DataDirectory, e.DataDirectory) || e.JournalExists)
            throw new InvalidOperationException("VM Shell gate rejected: mode, approval, identity, paths or journal mismatch.");
        if (!string.Equals(Path.GetFileName(e.Executable), "Launcher.Avalonia.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("VM Shell gate rejected: executable name.");
        if (!string.Equals(Path.GetFileName(e.Shortcut), ShortcutName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("VM Shell gate rejected: shortcut name.");
        verifyShortcut(e.Shortcut, e.Executable, ShellProfile.AppId);
    }
    private static bool SamePath(string? a, string? b) => !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) &&
        Path.IsPathFullyQualified(a) && Path.IsPathFullyQualified(b) && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
    internal static void Check() => Inspect(requireArmed: true);
    internal static void CheckReadOnly() => Inspect(requireArmed: false);
    private static void Inspect(bool requireArmed)
    {
        if (!Program.ShellMode || (requireArmed && !Armed)) throw new InvalidOperationException("Shell validation mode is not enabled for this operation.");
        var configuration = ReadBuildConfiguration();
        var approval = JsonSerializer.Deserialize<VmApproval>(File.ReadAllText(ApprovalPath));
        string firmware = string.Join(" / ", Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "SystemManufacturer", ""), Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName", ""));
        var environment = new VmEnvironment(Program.ShellMode, Armed, Program.IdentityOk, ProcessAppIdentity.TryGet(),
            Environment.UserInteractive, firmware.Contains("Microsoft Corporation", StringComparison.OrdinalIgnoreCase) && firmware.Contains("Virtual Machine", StringComparison.OrdinalIgnoreCase),
            Environment.MachineName, Environment.UserName, WindowsIdentity.GetCurrent().User?.Value ?? "", Process.GetCurrentProcess().SessionId,
            Environment.ProcessPath ?? "", ShortcutPath, DataDirectory, File.Exists(Path.Combine(DataDirectory, "shell-operation.json")));
        Validate(configuration, approval, environment, (shortcut, executable, appId) =>
        {
            try { ShortcutCheck.Verify(shortcut, executable, appId); }
            catch (Exception) { throw new ShellRefusedException(ShellRefusal.ShortcutMismatch); }
        }, requireArmed);
    }
}
