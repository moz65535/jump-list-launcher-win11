using Launcher.AvaloniaApp;

internal static class AutoSyncChecks
{
    internal static async Task Run()
    {
        var a = new Group { Id = Guid.NewGuid(), Name = "A" };
        var b = new Group { Id = Guid.NewGuid(), Name = "B" };
        var c = new Group { Id = Guid.NewGuid(), Name = "C" };
        var calls = new List<string>();
        var pending = new Queue<TaskCompletionSource<bool>>();
        AutoShellSync? sync = null;
        Task<bool> Apply(Group? g)
        {
            calls.Add(g?.Name ?? "null");
            var t = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            pending.Enqueue(t); return t.Task;
        }
        async Task Finish(bool result)
        {
            pending.Dequeue().SetResult(result);
            for (int i = 0; i < 200 && sync!.Busy; i++) await Task.Delay(5);
        }
        sync = new AutoShellSync(Apply, () => { });
        sync.Start(false, a);
        sync.SelectionChanged(b);
        if (calls.Count != 0 || sync.State != AutoShellSync.SyncState.Off) throw new Exception("normal/off started");
        var manual = sync.ManualUpdateAsync(a);
        if (calls.Count != 1 || sync.State != AutoShellSync.SyncState.Off) throw new Exception("manual enabled sync");
        await Finish(true); await manual;
        sync.Start(true, a); sync.Start(true, a);
        if (calls.Count != 2 || sync.State != AutoShellSync.SyncState.Starting) throw new Exception("start duplicated");
        sync.SelectionChanged(b); sync.SelectionChanged(c); sync.SelectionChanged(b);
        pending.Dequeue().SetResult(true);
        for (int i = 0; i < 200 && calls.Count < 3; i++) await Task.Delay(5);
        if (calls.Count != 3 || calls[2] != "B" || pending.Count != 1) throw new Exception("latest selection not serialized");
        await Finish(true);
        if (sync.State != AutoShellSync.SyncState.On) throw new Exception("not on after successful start");
        sync.SelectionChanged(a); // previous
        if (calls.Count != 4) throw new Exception("previous not applied");
        await Finish(true);
        sync.SelectionChanged(b); // next
        if (calls.Count != 5) throw new Exception("next not applied");
        await Finish(false);
        sync.SelectionChanged(c);
        if (sync.State != AutoShellSync.SyncState.Blocked || calls.Count != 5) throw new Exception("failure retried");
        sync.Start(true, a);
        sync.SelectionChanged(b);
        var stop = sync.StopAndWaitAsync();
        await Finish(true); await stop;
        sync.SelectionChanged(c);
        if (sync.State != AutoShellSync.SyncState.Off || calls.Count != 6) throw new Exception("stop/delete restarted queued apply");
        var fresh = new AutoShellSync(Apply, () => { });
        if (fresh.State != AutoShellSync.SyncState.Off) throw new Exception("restart not off");
    }
}
