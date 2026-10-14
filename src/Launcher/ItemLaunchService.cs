using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Launcher;

public sealed class ItemLaunchService(Func<ProcessStartInfo, Process?>? start = null, Action<string>? log = null)
{
    private readonly Func<string, ShellLinkTarget> readShortcut = ShellLinkReader.Read;
    internal ItemLaunchService(Func<string, ShellLinkTarget> readShortcut,
        Func<ProcessStartInfo, Process?>? start, Action<string>? log = null) : this(start, log)
        => this.readShortcut = readShortcut;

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
        if (item.TargetType is not (TargetType.Executable or TargetType.Shortcut))
            return Reject("UnsupportedCommand", "Only executable and reference shortcut targets are supported.");
        if (item.RunAsAdministrator) return Reject("LaunchRejected", "Administrator launch is not supported.");
        if (item.ShortcutMode != ShortcutMode.Reference)
            return Reject("LaunchRejected", "Shortcut import is not supported.");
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
                    return Reject("LaunchRejected", "Administrator shortcut launch is not supported.");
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
        try
        {
            cancellation.ThrowIfCancellationRequested();
            // Only configured EXE/arguments reach CreateProcess; no shell interpreter or runas verb.
            using var process = (start ?? Process.Start)(info);
            if (process is null) return Reject("LaunchFailed", "The OS did not return a process.") with { Status = "failed" };
            // OS acceptance is independent of later initialization, lifetime or exit code.
            return IpcReply.Accepted(request.RequestId);
        }
        catch (Win32Exception error)
        {
            log?.Invoke($"RunItem request={request.RequestId} item={item.Id} win32={error.NativeErrorCode}");
            if (error.NativeErrorCode == 740) return Reject("LaunchRejected", "The executable requires elevation, which is not supported.");
            var code = error.NativeErrorCode is 2 or 3 ? "TargetNotFound" : error.NativeErrorCode == 5 ? "AccessDenied" : "LaunchFailed";
            return Reject(code, "The OS rejected the process start.") with { Status = "failed" };
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"RunItem request={request.RequestId} item={item.Id} failed: {error}");
            return Reject(error is UnauthorizedAccessException ? "AccessDenied" : "LaunchFailed", "Process start failed.") with { Status = "failed" };
        }
    }
}
