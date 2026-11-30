namespace Launcher.AvaloniaApp;

// Handles --next / --previous when no resident Launcher exists. The caller already owns the
// per-session instance mutex, so this process is the single Owner for the whole operation.
// It reuses the existing Settings, ShellUpdates and ShellSession; no GUI is created.
internal static class ColdCommand
{
    internal readonly record struct Outcome(int ExitCode, bool ActivateRequested);

    internal static async Task<Outcome> RunAsync(string verb, SettingsStore store, string pipeName,
        Func<ShellSession>? sessionFactory = null, Action<string>? report = null)
    {
        report ??= RunItemService.ReportColdError;
        var pending = new Queue<IpcCommand>();
        pending.Enqueue(new IpcCommand(verb, null));
        int exitCode = 0;
        bool activate = false;

        // While this Owner works, later commands are accepted through the same AppIpc used by the
        // resident window and processed in arrival order. Nothing is accepted after the final drain.
        AppIpc? ipc = new(pipeName, action => action(), command => { lock (pending) pending.Enqueue(command); });
        try
        {
            while (true)
            {
                IpcCommand command;
                bool any;
                lock (pending) any = pending.TryDequeue(out command);
                if (!any)
                {
                    if (ipc is null) break;
                    var closing = ipc;
                    ipc = null;
                    await closing.DisposeAsync(); // every accepted command is queued before this returns
                    continue;
                }

                try
                {
                    switch (command.Verb)
                    {
                        case "next" or "previous":
                            if (!await MoveAsync(command.Verb == "next" ? 1 : -1, store, sessionFactory, report)) exitCode = 1;
                            break;
                        case "run-item" when command.ItemId is Guid id:
                            if (RunItemService.TryRun(id, store) is { } error) { report(error); exitCode = 1; }
                            break;
                        case "activate":
                            activate = true;
                            break;
                    }
                }
                catch (Exception ex)
                {
                    report($"コールド起動の {command.Verb} が失敗しました: {ex.Message}");
                    exitCode = 1;
                }
            }
        }
        finally { if (ipc is not null) await ipc.DisposeAsync(); }
        return new Outcome(exitCode, activate);
    }

    // The caller owns the existing per-session single-instance mutex until
    // the listener is closed and every accepted request has completed.
    internal static async Task<DirectShellOutcome> RunDirectAsync(string arguments, Guid requestId,
        string pipeName, DirectCommandDispatcher dispatcher, Action requestActivate)
    {
        var initial = dispatcher.Accept(requestId, arguments);
        if (initial is null) return DirectShellOutcome.Rejected;
        try
        {
            await using var ipc = new AppIpc(pipeName, action => action(), _ => requestActivate(),
                dispatcher.AcceptEnvelope);
            return await initial.ConfigureAwait(false);
        }
        finally
        {
            await dispatcher.StopAccepting().ConfigureAwait(false);
        }
    }

    private static async Task<bool> MoveAsync(int direction, SettingsStore store,
        Func<ShellSession>? sessionFactory, Action<string> report)
    {
        Settings settings;
        try { settings = store.Load(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException)
        {
            report("設定を読み込めません: " + ex.Message);
            return false;
        }

        var ordered = settings.Groups.OrderBy(g => g.Order).ToArray();
        var current = ordered.FirstOrDefault(g => g.Id == settings.SelectedGroupId) ?? ordered.FirstOrDefault();
        Group? target = current;
        bool changed;
        if (settings.DisplayMode == LauncherDisplayMode.MultipleCategories)
        {
            var previous = settings.SelectedCategorySetId;
            var next = settings.GetAdjacentCategorySetId(direction);
            settings.SelectedCategorySetId = next;
            changed = previous != next;
        }
        else
        {
            if (ordered.Length == 0) return true;
            int index = Array.IndexOf(ordered, current);
            target = ordered[(index + direction + ordered.Length) % ordered.Length];
            changed = target.Id != settings.SelectedGroupId;
        }
        if (!changed) return true; // nothing to move: no settings change and no Shell republish
        settings.SelectedGroupId = target?.Id;

        try { store.Save(settings); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            report("設定を保存できません。Shell 更新は行いません: " + ex.Message);
            return false;
        }

        // Saving only records the selection; success means ShellUpdates saw Success and Applied.
        string status = "";
        var shell = new ShellUpdates(settings, store, text => status = text, sessionFactory);
        if (await shell.UpdateAsync(target)) return true;
        report("選択を保存しましたが Shell に反映できませんでした: " + status);
        return false;
    }
}
