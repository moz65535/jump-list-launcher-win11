using System.Windows.Threading;

namespace Launcher;

// App-level routing only; the IPC dispatcher still owns request IDs and reply caching.
internal sealed class RunItemDispatch(Dispatcher ui, GroupController groups, ItemLaunchService launches)
{
    private readonly object sync = new();
    private readonly HashSet<Task> pending = [];
    private bool stopping;

    internal Task<IpcReply> DispatchAsync(IpcRequest request, CancellationToken cancellation)
    {
        lock (sync)
        {
            if (stopping)
                return Task.FromResult(IpcReply.Reject(request.RequestId, "NotReady", "Launcher is stopping; no operation started."));
            var settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            pending.Add(settled.Task);
            return DispatchTrackedAsync(request, cancellation, settled);
        }
    }

    private async Task<IpcReply> DispatchTrackedAsync(IpcRequest request, CancellationToken cancellation,
        TaskCompletionSource settled)
    {
        try
        {
            return await ui.InvokeAsync(() =>
            {
                cancellation.ThrowIfCancellationRequested();
                var settings = groups.Settings;
                if (!settings.Items.Any(i => i.Id == request.ItemId &&
                    (i.TargetType is TargetType.KnownFolder or TargetType.ShellItem ||
                     i.RunAsAdministrator && (i.TargetType == TargetType.Executable ||
                         i.TargetType == TargetType.Shortcut && i.ShortcutMode == ShortcutMode.Reference))))
                    return Task.FromResult(launches.Launch(settings, request, cancellation));
                // Copy collection ownership on the UI thread. Immutable records inside
                // the snapshot have no WPF state; the worker never reads GroupController.
                var snapshot = settings with
                {
                    Items = Array.AsReadOnly(settings.Items.ToArray()),
                    Groups = Array.AsReadOnly(settings.Groups.ToArray())
                };
                // Awaited by the caller/IPC cache even after its response deadline expires.
                return Task.Run(() => launches.Launch(snapshot, request, cancellation), cancellation);
            }, DispatcherPriority.Normal, cancellation).Task.Unwrap().ConfigureAwait(false);
        }
        finally
        {
            // This marker tracks lifetime only. Exceptions still propagate to the IPC
            // dispatcher, which classifies/logs them; shutdown waits for native cleanup.
            lock (sync)
            {
                pending.Remove(settled.Task);
                settled.SetResult();
            }
        }
    }

    internal Task StopAsync()
    {
        lock (sync)
        {
            stopping = true;
            return Task.WhenAll(pending.ToArray());
        }
    }
}
