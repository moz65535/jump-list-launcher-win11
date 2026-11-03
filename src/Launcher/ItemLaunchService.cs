using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Launcher;

public sealed class ItemLaunchService(Func<ProcessStartInfo, Process?>? start = null, Action<string>? log = null)
{
    private readonly Func<string, ShellLinkTarget> readShortcut = ShellLinkReader.Read;
    private readonly Func<string, bool> directoryExists = Directory.Exists;
    private readonly Action<Guid, CancellationToken> openKnownFolder = (id, token) => KnownFolderShell.Open(id, token);
    private readonly Action<string, CancellationToken> openShellItem = (name, token) => KnownFolderShell.OpenShellItem(name, token);
    internal ItemLaunchService(Action<string, CancellationToken> openShellItem, Action<string>? log = null) : this((Func<ProcessStartInfo, Process?>?)null, log)
        => this.openShellItem = openShellItem;
    internal ItemLaunchService(Action<Guid, CancellationToken> openKnownFolder, Action<string>? log = null) : this((Func<ProcessStartInfo, Process?>?)null, log)
        => this.openKnownFolder = openKnownFolder;
    internal ItemLaunchService(Func<string, ShellLinkTarget> readShortcut,
        Func<ProcessStartInfo, Process?>? start, Action<string>? log = null) : this(start, log)
        => this.readShortcut = readShortcut;
    internal ItemLaunchService(Func<string, bool> directoryExists,
        Func<ProcessStartInfo, Process?>? start, Action<string>? log = null) : this(start, log)
        => this.directoryExists = directoryExists;

    public IpcReply Launch(LauncherSettings settings, IpcRequest request, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        IpcReply Reject(string code, string message) => IpcReply.Reject(request.RequestId, code, message);
        if (request.Command != "RunItem") return Reject("UnsupportedCommand", "Expected RunItem.");
        if (request.ItemId is null || request.ItemId == Guid.Empty) return Reject("InvalidItemId", "A nonempty item GUID is required.");
        var item = settings.Items.SingleOrDefault(i => i.Id == request.ItemId);
        if (item is null) return Reject("ItemNotFound", "The requested item does not exist.");
        if (!item.Enabled) return Reject("ItemDisabled", "The requested item is disabled.");
        if (!settings.Groups.Any(g => g.Id == item.GroupId && g.Enabled))
            return Reject("LaunchRejected", "The item's group is disabled.");
        if (item.TargetType is not (TargetType.Executable or TargetType.Shortcut or TargetType.Uri or TargetType.InternetShortcut or TargetType.Folder or TargetType.KnownFolder or TargetType.ShellItem))
            return Reject("UnsupportedCommand", "This target type is not supported.");
        if (item.RunAsAdministrator && item.TargetType is not (TargetType.Executable or TargetType.Shortcut))
            return Reject("LaunchRejected", "Administrator launch requires an executable or a reference shortcut to an executable.");
        if (item.ShortcutMode != ShortcutMode.Reference)
            return Reject("LaunchRejected", "Shortcut import is not supported.");
        if (item.TargetType is TargetType.KnownFolder or TargetType.ShellItem)
            return LaunchPidlItem(item, request, cancellation);
        if (item.TargetType is TargetType.Uri or TargetType.InternetShortcut or TargetType.Folder)
            return LaunchShellItem(item, request, cancellation);
        if (item.TargetType == TargetType.Shortcut)
        {
            if (string.IsNullOrWhiteSpace(item.Target) || item.Target.Contains('\0') || !Path.IsPathFullyQualified(item.Target) ||
                !string.Equals(Path.GetExtension(item.Target), ".lnk", StringComparison.OrdinalIgnoreCase))
                return Reject("LaunchRejected", "An absolute .lnk path is required.");
            if (!string.IsNullOrEmpty(item.SourceShortcutPath) && !string.Equals(item.SourceShortcutPath, item.Target, StringComparison.OrdinalIgnoreCase))
                return Reject("LaunchRejected", "Conflicting shortcut source paths are not supported.");
            // Schema v1 has no presence markers for overrides: never infer an override from defaults.
            if (item.Arguments != "" || !string.IsNullOrEmpty(item.WorkingDirectory) || item.WindowState != LaunchWindowState.Normal)
                return Reject("LaunchRejected", "Shortcut setting overrides are not supported by schema v1.");
            if (!File.Exists(item.Target)) return Reject("TargetNotFound", "The shortcut does not exist.");
            try
            {
                cancellation.ThrowIfCancellationRequested();
                var link = readShortcut(item.Target);
                if ((link.Flags & ShellLinkReader.RunAsUser) != 0)
                    return Reject("LaunchRejected", "An embedded shortcut administrator flag is not supported.");
                if ((link.Flags & ShellLinkReader.SpecialLaunchFlags) != 0)
                    return Reject("LaunchRejected", "Special shortcut activation is not supported.");
                item = item with { Target = link.Target, Arguments = link.Arguments,
                    WorkingDirectory = link.WorkingDirectory, WindowState = link.WindowState };
            }
            catch (Exception error) when (error is COMException or IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
            {
                log?.Invoke($"RunItem request={request.RequestId} item={item.Id} shortcut failed: {error}");
                return Reject(error is UnauthorizedAccessException ? "AccessDenied" : "LaunchRejected", "The shortcut could not be read safely.");
            }
        }
        else if (!string.IsNullOrEmpty(item.SourceShortcutPath))
            return Reject("LaunchRejected", "Executable items cannot reference a source shortcut.");
        if (!Enum.IsDefined(item.WindowState)) return Reject("LaunchRejected", "Unsupported window state.");
        if (string.IsNullOrWhiteSpace(item.Target) || item.Target.Contains('\0') || !Path.IsPathFullyQualified(item.Target) ||
            !string.Equals(Path.GetExtension(item.Target), ".exe", StringComparison.OrdinalIgnoreCase))
            return Reject("LaunchRejected", "An absolute executable path is required.");
        if (!File.Exists(item.Target)) return Reject("TargetNotFound", "The executable does not exist.");
        if (item.Arguments is null || item.Arguments.Contains('\0') || item.Target.Length + item.Arguments.Length + 4 > 32767)
            return Reject("LaunchRejected", "Invalid or oversized command line.");
        var directory = string.IsNullOrEmpty(item.WorkingDirectory) ? Path.GetDirectoryName(item.Target)! : item.WorkingDirectory;
        if (directory.Contains('\0') || !Path.IsPathFullyQualified(directory) || !Directory.Exists(directory))
            return Reject("LaunchRejected", "An existing absolute working directory is required.");
        var info = new ProcessStartInfo(item.Target)
        {
            UseShellExecute = false,
            Arguments = item.Arguments,
            WorkingDirectory = directory,
            WindowStyle = item.WindowState switch
            {
                LaunchWindowState.Minimized => ProcessWindowStyle.Minimized,
                LaunchWindowState.Maximized => ProcessWindowStyle.Maximized,
                _ => ProcessWindowStyle.Normal
            }
        };
        if (item.RunAsAdministrator)
        {
            info.UseShellExecute = true;
            info.Verb = "runas";
        }
        try
        {
            cancellation.ThrowIfCancellationRequested();
            // Normal EXEs use CreateProcess; explicit elevation delegates to Windows.
            // Never construct an interpreter command or fall back after a Shell failure.
            using var process = (start ?? Process.Start)(info);
            if (process is null && !item.RunAsAdministrator)
                return Reject("LaunchFailed", "The OS did not return a process.") with { Status = "failed" };
            // Shell acceptance can succeed without returning a process handle.
            // OS acceptance is independent of later initialization, lifetime or exit code.
            return IpcReply.Accepted(request.RequestId);
        }
        catch (Win32Exception error)
        {
            log?.Invoke($"RunItem request={request.RequestId} item={item.Id} win32={error.NativeErrorCode}");
            if (error.NativeErrorCode == 740 && !item.RunAsAdministrator)
                return Reject("LaunchRejected", "The executable requires explicit administrator launch.");
            var code = error.NativeErrorCode is 2 or 3 ? "TargetNotFound" : error.NativeErrorCode == 5 ? "AccessDenied"
                : item.RunAsAdministrator && error.NativeErrorCode == 1223 ? "UacCancelled" : "LaunchFailed";
            return Reject(code, "The OS rejected the process start.") with { Status = "failed" };
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"RunItem request={request.RequestId} item={item.Id} failed: {error}");
            return Reject(error is UnauthorizedAccessException ? "AccessDenied" : "LaunchFailed", "Process start failed.") with { Status = "failed" };
        }
    }

    private IpcReply LaunchPidlItem(LauncherItem item, IpcRequest request, CancellationToken cancellation)
    {
        IpcReply Reject(string code, string message) => IpcReply.Reject(request.RequestId, code, message);
        if (item.Arguments != "" || !string.IsNullOrEmpty(item.WorkingDirectory) ||
            item.WindowState != LaunchWindowState.Normal || !string.IsNullOrEmpty(item.SourceShortcutPath))
            return Reject("LaunchRejected", "PIDL targets require no arguments, working directory or source shortcut, and Normal window state.");
        Guid id = default;
        if (item.TargetType == TargetType.KnownFolder && (item.Target is null || item.Target.Any(char.IsWhiteSpace) || item.Target.Any(char.IsControl) ||
            !(Guid.TryParseExact(item.Target, "D", out id) || Guid.TryParseExact(item.Target, "B", out id)) || id == Guid.Empty))
            return Reject("LaunchRejected", "A nonempty KnownFolder GUID in D or B format is required.");
        if (item.TargetType == TargetType.ShellItem && !ShellParsingName.IsValid(item.Target))
            return Reject("LaunchRejected", "An explicit Shell parsing name is required.");
        try
        {
            cancellation.ThrowIfCancellationRequested();
            if (item.TargetType == TargetType.KnownFolder) openKnownFolder(id, cancellation);
            else openShellItem(item.Target, cancellation);
            // Shell acceptance does not confirm Explorer display completion.
            return IpcReply.Accepted(request.RequestId);
        }
        catch (KnownFolderResolutionException error)
        {
            log?.Invoke($"RunItem request={request.RequestId} item={item.Id} {item.TargetType} resolution: {error}");
            return Reject(error.Code, "The Shell folder could not be resolved safely.");
        }
        catch (Win32Exception error)
        {
            log?.Invoke($"RunItem request={request.RequestId} item={item.Id} {item.TargetType} shell win32={error.NativeErrorCode}");
            var code = error.NativeErrorCode switch
            {
                2 or 3 => "TargetNotFound", 5 => "AccessDenied", 740 => "LaunchRejected",
                1223 => "UacCancelled", _ => "LaunchFailed"
            };
            return Reject(code, "The OS rejected the folder Shell launch.") with { Status = "failed" };
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"RunItem request={request.RequestId} item={item.Id} {item.TargetType} failed: {error}");
            return Reject(error is UnauthorizedAccessException ? "AccessDenied" : "LaunchFailed", "Shell folder launch failed.") with { Status = "failed" };
        }
    }

    private IpcReply LaunchShellItem(LauncherItem item, IpcRequest request, CancellationToken cancellation)
    {
        IpcReply Reject(string code, string message) => IpcReply.Reject(request.RequestId, code, message);
        // Schema v1 cannot express whether default settings are explicit overrides.
        if (item.Arguments != "" || !string.IsNullOrEmpty(item.WorkingDirectory) ||
            item.WindowState != LaunchWindowState.Normal || !string.IsNullOrEmpty(item.SourceShortcutPath))
            return Reject("LaunchRejected", "Shell targets require no arguments, working directory or source shortcut, and Normal window state.");
        if (item.TargetType == TargetType.Uri)
        {
            if (!IsUriSyntaxValid(item.Target))
                return Reject("LaunchRejected", "A syntactically valid absolute URI is required.");
        }
        else if (item.TargetType == TargetType.Folder)
        {
            if (string.IsNullOrWhiteSpace(item.Target) || item.Target.Any(char.IsControl) ||
                !Path.IsPathFullyQualified(item.Target))
                return Reject("LaunchRejected", "An absolute folder path is required.");
            if (!directoryExists(item.Target)) return Reject("TargetNotFound", "The folder does not exist or is inaccessible.");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(item.Target) || item.Target.Any(char.IsControl) ||
                !Path.IsPathFullyQualified(item.Target) ||
                !string.Equals(Path.GetExtension(item.Target), ".url", StringComparison.OrdinalIgnoreCase))
                return Reject("LaunchRejected", "An absolute .url file path is required.");
            if (!File.Exists(item.Target)) return Reject("TargetNotFound", "The Internet shortcut does not exist.");
        }
        var info = new ProcessStartInfo(item.Target) { UseShellExecute = true };
        try
        {
            cancellation.ThrowIfCancellationRequested();
            // Pass the original URI/path unchanged. Windows selects the association and handles UAC.
            using var process = (start ?? Process.Start)(info);
            // Shell can reuse an existing process and return null. Acceptance is not app completion.
            return IpcReply.Accepted(request.RequestId);
        }
        catch (Win32Exception error)
        {
            log?.Invoke($"RunItem request={request.RequestId} item={item.Id} shell win32={error.NativeErrorCode}");
            var code = error.NativeErrorCode switch
            {
                2 or 3 => "TargetNotFound", 5 => "AccessDenied", 1223 => "UacCancelled", _ => "LaunchFailed"
            };
            return Reject(code, "The OS rejected the Shell launch.") with { Status = "failed" };
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"RunItem request={request.RequestId} item={item.Id} shell failed: {error}");
            return Reject(error is UnauthorizedAccessException ? "AccessDenied" : "LaunchFailed", "Shell launch failed.") with { Status = "failed" };
        }
    }

    internal static bool IsUriSyntaxValid(string target)
    {
        if (string.IsNullOrEmpty(target) || target.Length > SettingsValidation.MaximumTextLength ||
            target.Any(c => char.IsControl(c) || char.IsWhiteSpace(c))) return false;
        var colon = target.IndexOf(':');
        // Validate scheme syntax generically; no scheme-specific behavior or allowlist.
        return colon > 0 && Uri.CheckSchemeName(target[..colon]) &&
            Uri.IsWellFormedUriString(target, UriKind.Absolute);
    }
}
