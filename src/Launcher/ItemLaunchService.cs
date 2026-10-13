using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace Launcher;

public sealed class ItemLaunchService(Func<ProcessStartInfo, Process?>? start = null, Action<string>? log = null)
{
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
        if (item.TargetType != TargetType.Executable) return Reject("UnsupportedCommand", "Only executable targets are supported.");
        if (item.RunAsAdministrator) return Reject("LaunchRejected", "Administrator launch is not supported.");
        if (item.ShortcutMode != ShortcutMode.Reference || !string.IsNullOrEmpty(item.SourceShortcutPath))
            return Reject("LaunchRejected", "Shortcut resolution is not supported.");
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
