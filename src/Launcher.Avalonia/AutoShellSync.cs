using System.Text.Json;

namespace Launcher.AvaloniaApp;

// Accessed on the UI thread. A single latest snapshot replaces queued selections.
internal sealed class AutoShellSync
{
    internal enum SyncState { Off, Starting, On, Blocked }
    private readonly Func<Group?, Task<bool>> apply;
    private readonly Action changed;
    private Task? active;
    private readonly Func<Group?, (string Content, Guid? FallbackGroup)> keyFor;
    private readonly Func<bool> usesPrivacyFallback;
    private Group? latest;
    private (string Content, Guid? FallbackGroup)? latestKey, appliedKey;
    private int generation;
    internal SyncState State { get; private set; } = SyncState.Off;
    internal bool Busy => active is not null;

    internal AutoShellSync(Func<Group?, Task<bool>> apply, Action changed,
        Func<Group?, (string Content, Guid? FallbackGroup)>? keyFor = null, Func<bool>? usesPrivacyFallback = null)
    {
        this.apply = apply;
        this.changed = changed;
        this.keyFor = keyFor ?? (group => (JsonSerializer.Serialize(group), null));
        this.usesPrivacyFallback = usesPrivacyFallback ?? (() => false);
    }

    private (Group? Group, (string Content, Guid? FallbackGroup) Key) Snapshot(Group? group) =>
        (JsonSerializer.Deserialize<Group?>(JsonSerializer.Serialize(group)), keyFor(group));

    private bool IsCurrent => latestKey?.Content == appliedKey?.Content &&
        (!usesPrivacyFallback() || latestKey?.FallbackGroup == appliedKey?.FallbackGroup);

    internal void SelectionChanged(Group? group)
    {
        if (State is not (SyncState.On or SyncState.Starting)) return;
        (latest, latestKey) = Snapshot(group);
        if (active is null && State == SyncState.On && !IsCurrent) Launch(generation);
    }

    internal void Start(bool permitted, Group? group)
    {
        if (!permitted || Busy || State is SyncState.On or SyncState.Starting) return;
        generation++;
        (latest, latestKey) = Snapshot(group);
        appliedKey = null;
        State = SyncState.Starting;
        Launch(generation);
    }

    internal void Stop()
    {
        generation++;
        State = SyncState.Off;
        latest = null; latestKey = null; appliedKey = null;
        changed();
    }

    internal void GateBlocked()
    {
        generation++;
        State = SyncState.Blocked;
        latest = null; latestKey = null; appliedKey = null;
        changed();
    }

    private void Launch(int token)
    {
        // Assign a sentinel before invoking async code, including synchronous completions.
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        active = completion.Task;
        changed();
        _ = DrainAsync(token, completion);
    }

    private async Task DrainAsync(int token, TaskCompletionSource completion)
    {
        try
        {
            while (token == generation && State is SyncState.Starting or SyncState.On)
            {
                var group = latest; var key = latestKey;
                bool success;
                try { success = await apply(group); } catch { success = false; }
                if (token != generation) break;
                if (!success) { State = SyncState.Blocked; break; }
                appliedKey = key;
                State = SyncState.On;
                if (IsCurrent) break;
            }
        }
        finally
        {
            active = null;
            completion.TrySetResult();
            changed();
        }
    }

    // Manual operations share the same busy marker; selections made during a manual
    // apply are picked up only when auto-sync remains enabled.
    internal async Task<bool> ManualUpdateAsync(Group? group, Func<Task<bool>>? operation = null, bool explicitSelection = false)
    {
        if (Busy) return false;
        var (snapshot, key) = Snapshot(group);
        if (explicitSelection && State is SyncState.On or SyncState.Starting)
            (latest, latestKey) = (snapshot, key);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        active = completion.Task; changed();
        bool success = false;
        try { success = await (operation?.Invoke() ?? apply(snapshot)); }
        catch { success = false; }
        finally
        {
            active = null; completion.TrySetResult();
            if (!success && State is SyncState.On or SyncState.Starting) GateBlocked();
            else if (success && State == SyncState.On)
            {
                appliedKey = key;
                if (!IsCurrent) Launch(generation);
            }
            changed();
        }
        return success;
    }

    internal async Task WaitForIdleAsync()
    {
        while (active is { } pending) await pending;
    }

    internal async Task StopAndWaitAsync()
    {
        Stop();
        var pending = active;
        if (pending is not null) await pending;
    }
}
