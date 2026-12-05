using Launcher.AvaloniaApp;
using ShellInterop.Core.JumpLists;

internal static partial class DirectShellChecks
{
    internal static void Run()
    {
        var root = Directory.CreateTempSubdirectory("jll-shell01-").FullName;
        try { Run(root); }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static void Run(string root)
    {
        const string sid = "S-1-5-21-1-2-3-1001";
        string scope = ShellProfile.DirectScope("fixture", sid);
        Require(Guid.TryParseExact(scope, "N", out _) &&
            ShellProfile.DirectScope("fixture", sid) == scope &&
            ShellProfile.DirectScope("review", sid) != scope &&
            ShellProfile.DirectScope("fixture", "S-1-5-21-1-2-3-1002") != scope,
            "scope stable per profile and SID");
        string appId = "Fixtures.Direct";
        string executable = Path.Combine(root, "launcher.exe");
        File.WriteAllBytes(executable, []);
        CheckSnapshots(root, scope, executable, appId);
        CheckMeasurement(root, scope, executable, appId);
        string statePath = Path.Combine(root, "direct-shell.json");
        var store = new DirectJumpListStore(Path.Combine(root, DirectJumpListStore.FileName));
        var task = OwnedLink.Create("Task", executable) with { Arguments = "one" };
        var categoryItem = OwnedLink.Create("Category item", executable) with { Arguments = "two" };
        var category = OwnedCategory.Create("Category") with { Items = [categoryItem] };
        var first = OwnedJumpList.Create("One") with
        {
            Tasks = new([OwnedSeparator.Create(), task, OwnedSeparator.Create(), OwnedSeparator.Create()]),
            Categories = [OwnedCategory.Create("Empty"), category]
        };
        var second = OwnedJumpList.Create("Two");
        var saved = store.Save(new([first, second]), null).Snapshot!;
        var plan = DirectShellProjection.Build(saved, first.Id, appId, executable, scope, new HashSet<string>());
        var errors = JumpListValidator.Validate(plan.Normal);
        Require(errors.Count == 0, "mixed definition valid: " + string.Join(", ", errors.Select(error => error.Code)));
        Require(plan.Normal.Categories.Count == 1 && plan.Normal.Entries.Count == 5 &&
            plan.Normal.Entries[1]!.IsSeparator && plan.Normal.Tasks.Last()!.Arguments == "--activate",
            "empty category omitted; Task separators normalized; fixed links last");
        Require(plan.Alternative.Tasks.Select(entry => entry!.Title)
            .SequenceEqual(["Task", "Category item", "前のJumpList", "次のJumpList", "JumpList Launcherを開く"]),
            "alternative task/category/fixed order");
        var arguments = plan.Normal.Tasks[0]!.Arguments!;
        Require(arguments != plan.Normal.Categories[0]!.Destinations[0].Link.Arguments, "independent link identities");

        var logs = new List<string>();
        int calls = 0;
        DirectShellOutcome next = DirectShellOutcome.Normal;
        DirectShellService Service(string file, string scopeOverride) => new(store, file,
            appId, executable, scopeOverride, (candidate, _, _) =>
            {
                calls++;
                var definition = next == DirectShellOutcome.Alternative ? candidate.Alternative : candidate.Normal;
                return new(next, DirectShellProjection.Describe(definition));
            }, action => action(), logs.Add);
        var service = Service(statePath, scope);
        Require(service.Apply(first.Id) == DirectShellOutcome.Normal && service.Resolve(arguments)?.Arguments == "one",
            "normal publication and launch attributes");
        Require(service.Resolve("--run-item " + task.Id.ToString("N")) is null &&
            Service(statePath, Guid.NewGuid().ToString("N")).Resolve(arguments) is null,
            "legacy and foreign profile rejected");

        var updated = first with { Tasks = new([task with { Arguments = "changed" }]) };
        var edited = store.Save(saved.Settings with { JumpLists = [updated, second] }, saved.Revision);
        Require(edited.Status == DirectSettingsStatus.Saved && service.Resolve(arguments)?.Arguments == "one",
            "stored editing does not mutate published link");
        next = DirectShellOutcome.Unchanged;
        var oldSuccess = service.ReadStatus().LastSuccess;
        Require(service.Navigate(true) == DirectShellOutcome.Unchanged && !service.ReadStatus().RecoveryRequired &&
            service.ReadStatus().LastSuccess?.Operation == oldSuccess?.Operation, "confirmed failure preserves old publication");
        next = DirectShellOutcome.Unknown;
        Require(service.Navigate(true) == DirectShellOutcome.Unknown, "unknown publication");
        int before = calls;
        Require(Service(statePath, scope).Navigate(true) == DirectShellOutcome.Unknown && calls == before,
            "journal survives restart and suppresses navigation");
        next = DirectShellOutcome.Alternative;
        Require(service.Apply(first.Id, recover: true) == DirectShellOutcome.Alternative &&
            service.Resolve(arguments)?.Arguments == "one", "explicit recovery and historical launch");
        next = DirectShellOutcome.Normal;
        Require(service.Delete(first.Id, edited.Snapshot!.Revision!, expectedActive: false) == DirectShellOutcome.Rejected &&
            store.Load().Snapshot!.Settings.JumpLists.Length == 2, "changed active status rejects unconfirmed switch");
        Require(service.Delete(first.Id, edited.Snapshot.Revision!, expectedActive: true) == DirectShellOutcome.Deleted &&
            store.Load().Snapshot!.Settings.JumpLists.Single().Id == second.Id, "active deletion switches first");
        before = calls;
        Require(service.Navigate(false) == DirectShellOutcome.Skipped && calls == before, "one list does not publish");

        var unwritable = Path.Combine(root, "blocked");
        File.WriteAllText(unwritable, "not a directory");
        var blocked = Service(Path.Combine(unwritable, "state.json"), scope);
        Require(blocked.Apply(second.Id) == DirectShellOutcome.PreparationFailed && calls == before,
            "storage failure does not publish");
        Require(logs.Any(entry => entry.Contains("simulated publisher invoked")) &&
            logs.All(entry => !entry.Contains("Shell Apply started")), "simulated activity labeled");

        int launches = 0;
        var dispatcher = new DirectCommandDispatcher(service, _ => Interlocked.Increment(ref launches), () => { });
        var request = Guid.NewGuid();
        Require(dispatcher.AcceptEnvelope($"direct-v1 {request:N} {arguments}"), "wire envelope accepted");
        var accepted = dispatcher.Accept(request, arguments);
        Require(accepted is not null && ReferenceEquals(accepted, dispatcher.Accept(request, arguments)) &&
            accepted.GetAwaiter().GetResult() == DirectShellOutcome.Launched && launches == 1,
            "cold/warm handler returns same completion for duplicate request");
        dispatcher.StopAccepting().GetAwaiter().GetResult();
        Require(dispatcher.Accept(Guid.NewGuid(), arguments) is null &&
            dispatcher.Accept(request, arguments) is null, "shutdown rejects new and duplicate requests");
        CheckDirectPipe(service, arguments).GetAwaiter().GetResult();
        CheckLaunchFeedback(root, service, task, arguments, scope, appId, executable, store);
        CheckFaultsAndRemovals(root, scope, executable, appId, task, categoryItem);
        CheckPlannedPublication(root, scope, executable, appId);
        CheckDeleteConflict(root, scope, executable, appId);
        CheckPendingDelete(root, scope, executable, appId);
        CheckEditing(root, scope, executable, appId);
        Console.WriteLine("PASS: DirectShell projection, history, journal, navigation, deletion, simulated logs and dispatch");
    }

    private static void CheckLaunchFeedback(string root, DirectShellService service, OwnedLink task, string arguments,
        string scope, string appId, string executable, DirectJumpListStore store)
    {
        var messages = new List<string>();
        var draft = task with { Name = "Draft name", Arguments = "draft arguments" };
        var item = DirectLaunch.From(draft).ToItem(draft.Id);
        int launches = 0;
        void Start(Item value) => ItemLauncher.Start(value, info =>
        {
            Require(info.FileName == task.Target && info.Arguments == value.Arguments, "target and arguments reach fake start");
            launches++;
        });
        Require(item.Name == draft.Name && item.Target == task.Target && item.Arguments == draft.Arguments &&
            DirectLaunchFeedback.TryStart(item, Start, messages.Add) && launches == 1, "editor draft reaches fake start");
        item.Name = "";
        Require(!DirectLaunchFeedback.TryStart(item, Start, messages.Add) && launches == 1 &&
            messages.Single().Contains("起動データ"), "editor invalid launch data rejected and reported");

        messages.Clear();
        var warm = new DirectCommandDispatcher(service, value =>
        {
            Require(value.Name == task.Name && value.Arguments == "one", "warm uses published item");
            throw new System.ComponentModel.Win32Exception(5, "internal detail");
        }, () => { }, messages.Add);
        var id = Guid.NewGuid();
        Require(warm.AcceptEnvelope($"direct-v1 {id:N} {arguments}") &&
            warm.Accept(id, arguments)!.Result == DirectShellOutcome.Unknown &&
            messages.Single().Contains(task.Name) && messages[0].Contains("アクセス") &&
            !messages[0].Contains("internal detail"), "warm receipt is independent from launch failure");
        Require(warm.Accept(id, arguments)!.Result == DirectShellOutcome.Unknown && messages.Count == 1,
            "retrying the receipt cannot duplicate the notification");
        var foreign = arguments.Replace(scope, Guid.NewGuid().ToString("N"), StringComparison.Ordinal);
        Require(warm.Accept(Guid.NewGuid(), foreign) is null && messages.Count == 1, "foreign scope is refused at admission");

        messages.Clear();
        var cold = new DirectCommandDispatcher(service, Start, () => { }, messages.Add);
        Require(ColdCommand.RunDirectAsync(arguments, Guid.NewGuid(), cold)!.Result == DirectShellOutcome.Launched &&
            launches == 2 && messages.Count == 0, "cold success reaches fake start without feedback");
        var missing = arguments[..^64] + new string('0', 64);
        Require(ColdCommand.RunDirectAsync(missing, Guid.NewGuid(), cold)!.Result == DirectShellOutcome.Rejected &&
            launches == 2 && messages.Single() == DirectLaunchFeedback.Unresolved, "cold missing publication is reported");
        cold.StopAccepting().GetAwaiter().GetResult();
        Require(ColdCommand.RunDirectAsync(arguments, Guid.NewGuid(), cold) is null, "cold dispatcher stops accepting");

        var legacy = DirectLaunch.From(task) with { Name = null };
        string oldArgs = arguments[..^64] + legacy.Token();
        string oldState = Path.Combine(root, "legacy-launch.json");
        var published = new DirectPublication(Guid.NewGuid(), Guid.NewGuid(), "previous", DateTimeOffset.UtcNow,
            DirectShellOutcome.Normal, [new(null, [null, new(task.Name, oldArgs, null, 0)])], [], null);
        File.WriteAllText(oldState, System.Text.Json.JsonSerializer.Serialize(new DirectShellDocument(
            1, scope, appId, new() { [oldArgs] = legacy }, [], published)));
        var legacyService = new DirectShellService(store, oldState, appId, executable, scope,
            (_, _, _) => throw new InvalidOperationException("launch must not publish"), action => action());
        Require(legacyService.Resolve(oldArgs) is { } resolved && resolved.Name == task.Name &&
            resolved.Target == task.Target, "old arguments recover title from exact confirmed entry");
        Console.WriteLine("PASS: editor launch validation, warm feedback and deduplication, cold dispatch, legacy title and scope");
    }

    private static async Task CheckDirectPipe(DirectShellService service, string arguments)
    {
        string pipe = Launcher.AvaloniaApp.Program.IpcName + ".ui01-" + Guid.NewGuid().ToString("N");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var request = Guid.NewGuid();
        var early = AppIpc.SendDirectAsync(pipe, request, arguments, timeout.Token);
        int launches = 0;
        int activations = 0;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dispatcher = new DirectCommandDispatcher(service, _ =>
        {
            entered.TrySetResult();
            release.Task.WaitAsync(timeout.Token).GetAwaiter().GetResult();
            Interlocked.Increment(ref launches);
        }, () => Interlocked.Increment(ref activations));
        await using var ipc = new AppIpc(pipe, action => action(), _ => Interlocked.Increment(ref activations),
            dispatcher.AcceptEnvelope);

        Require(await early == DirectIpcReceipt.Accepted, "request waits for unique fixture pipe");
        Require(await AppIpc.SendDirectAsync(pipe, request, arguments, timeout.Token) == DirectIpcReceipt.Accepted,
            "same request can observe an acceptance again");
        Require(!await AppIpc.SendAsync(pipe, "next", timeout.Token), "legacy navigation rejected on wire");
        Require(await AppIpc.SendAsync(pipe, "activate", timeout.Token), "legacy activation retained");
        Require(await AppIpc.SendDirectAsync(pipe, Guid.NewGuid(), "--activate", timeout.Token) ==
            DirectIpcReceipt.Accepted, "new activation accepted");
        await entered.Task.WaitAsync(timeout.Token);
        var pending = dispatcher.StopAccepting();
        try
        {
            Require(!pending.IsCompleted, "shutdown waits for accepted work");
            Require(await AppIpc.SendDirectAsync(pipe, Guid.NewGuid(), arguments, timeout.Token) ==
                DirectIpcReceipt.Rejected, "complete wire request rejected after admission closes");
        }
        finally { release.TrySetResult(); }
        await pending.WaitAsync(timeout.Token);
        Require(launches == 1 && activations == 2, "duplicate launch suppressed and accepted actions drained");

        using var client = new System.IO.Pipes.NamedPipeClientStream(".", pipe, System.IO.Pipes.PipeDirection.InOut,
            System.IO.Pipes.PipeOptions.Asynchronous | System.IO.Pipes.PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(timeout.Token);
        await client.WriteAsync(new byte[] { (byte)'a' }, timeout.Token);
        ipc.StopListening();
        ipc.StopListening();
        await ipc.DisposeAsync().AsTask().WaitAsync(timeout.Token);
        Require(activations == 2, "incomplete request did not activate during pipe shutdown");
    }

    private static void CheckFaultsAndRemovals(string root, string scope, string executable,
        string appId, OwnedLink task, OwnedLink categoryItem)
    {
        var list = OwnedJumpList.Create("Fault fixture") with
        {
            Tasks = new([task]),
            Categories = [OwnedCategory.Create("Removed") with { Items = [categoryItem] }]
        };
        var store = new DirectJumpListStore(Path.Combine(root, "fault-settings.json"));
        var saved = store.Save(new([list], AutoShellSync: true), null).Snapshot!;
        string statePath = Path.Combine(root, "fault-state.json");
        FileStream? locked = null;
        int calls = 0;
        DirectShellService NewService(Func<DirectShellPlan, DirectShellReceipt> publisher) =>
            new(store, statePath, appId, executable, scope, (plan, _, _) => publisher(plan), action => action());
        DirectShellReceipt Normal(DirectShellPlan plan) => new(DirectShellOutcome.Normal,
            DirectShellProjection.Describe(plan.Normal));
        var service = NewService(plan =>
        {
            calls++;
            if (calls == 1)
            {
                var key = plan.Normal.Categories[0]!.Destinations[0].Key;
                return new(DirectShellOutcome.RemovalPending, Removed:
                    [new(key, RemovedDestinationKind.Matched, MatchConfidence.Exact, false, null, null)]);
            }
            Require(plan.Normal.Categories.Count == 0 && plan.Normal.Tasks[0]!.Title == task.Name,
                "only the matched identity is excluded");
            if (calls == 3)
                locked = new FileStream(statePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            return Normal(plan);
        });
        Require(service.Apply(list.Id) == DirectShellOutcome.Normal && calls == 2, "removal persisted before retry");
        var previous = service.ReadStatus().LastSuccess;
        try
        {
            Require(service.Apply(list.Id) == DirectShellOutcome.StateSaveFailed,
                "successful simulated commit with a locked state record");
        }
        finally { locked?.Dispose(); }

        var reopened = NewService(Normal);
        Require(reopened.ReadStatus().RecoveryRequired &&
            reopened.ReadStatus().LastSuccess?.Operation == previous?.Operation, "old success retained with unknown state");
        Require(reopened.Apply(list.Id, recover: true) == DirectShellOutcome.Normal, "recover after state write failure");

        var legacy = System.Text.Json.JsonSerializer.Deserialize<DirectShellDocument>(File.ReadAllText(statePath))!;
        File.WriteAllText(statePath, System.Text.Json.JsonSerializer.Serialize(legacy with
        {
            Success = legacy.Success! with { Snapshot = null }
        }));
        Require(reopened.ReadReplaySnapshot() is null, "legacy publication has no snapshot");

        var changed = list with { Tasks = new([task with { Name = "Updated" }]) };
        var edit = store.Save(saved.Settings with { JumpLists = [changed] }, saved.Revision);
        int syncs = 0;
        reopened = NewService(plan => { syncs++; return Normal(plan); });
        Require(reopened.AfterSave(saved, edit) == DirectShellOutcome.Normal &&
            reopened.AfterSave(saved, edit) == DirectShellOutcome.Skipped && syncs == 1,
            "auto sync requires a saved projection change and deduplicates the revision");
        var firstAuto = reopened.ReadReplaySnapshot();
        Require(firstAuto?.Revision == edit.Snapshot?.Revision, "first snapshot is acquired by auto sync");
        var secondEdit = store.Save(saved.Settings, edit.Snapshot!.Revision);
        Require(reopened.AfterSave(edit.Snapshot, secondEdit) == DirectShellOutcome.Normal &&
            reopened.ReadReplaySnapshot()?.Operation != firstAuto?.Operation && syncs == 2,
            "subsequent auto sync updates the latest snapshot");
        var unchangedProjection = store.Save(saved.Settings with { JumpLists = [list with { Name = "Renamed list" }] },
            secondEdit.Snapshot!.Revision);
        var secondAuto = reopened.ReadReplaySnapshot();
        Require(reopened.AfterSave(secondEdit.Snapshot, unchangedProjection) == DirectShellOutcome.Skipped &&
            reopened.ReadReplaySnapshot() == secondAuto && syncs == 2,
            "unrelated save leaves confirmed snapshot intact");
    }

    private static void CheckSnapshots(string root, string scope, string executable, string appId)
    {
        var item = OwnedLink.Create("Saved destination", executable) with { Arguments = "saved args" };
        var list = OwnedJumpList.Create("Snapshot") with
        {
            Categories = [OwnedCategory.Create("Category") with { Items = [item] }]
        };
        var store = new DirectJumpListStore(Path.Combine(root, "snapshot-settings.json"));
        string path = Path.Combine(root, "snapshot-state.json");
        var saved = store.Save(new([list], AutoShellSync: true), null).Snapshot!;
        int applies = 0, replayAttempts = 0;
        bool fallback = false, remove = false, fail = false;
        var service = new DirectShellService(store, path, appId, executable, scope, (plan, record, token) =>
        {
            using var fake = new PlannedPublisher((definition, planner) =>
            {
                applies++;
                var tracking = definition.RemovedDestinationTracking!;
                if (plan.Replay && definition.ApplyTaskEntryExclusion)
                {
                    replayAttempts++;
                    Require(definition.ApplyTaskEntryExclusion && definition.Categories.Count == 0,
                        "saved alternative replay uses opt-in on ordinary entries");
                    var match = tracking.MatchOnly.Single(m => m.Key == plan.RemovalIds.Single().Key);
                    if (remove && replayAttempts == 1)
                        return new()
                        {
                            Status = JumpListApplyStatus.RemovedDestinationsPending,
                            ShellState = JumpListShellState.Unchanged,
                            RemovedDestinations = [new(match.Key, RemovedDestinationKind.Matched,
                                MatchConfidence.Exact, false, match.ApplicationPath, match.Arguments)]
                        };
                    Require(!remove || tracking.ExcludedDestinationKeys.Contains(match.Key) &&
                        File.ReadAllText(path).Contains(item.Id.ToString("N"), StringComparison.Ordinal),
                        "removal is persisted before replay retry");
                }
                else Require(!definition.ApplyTaskEntryExclusion, "ordinary publication preserves library default");
                var accepted = planner(new()
                {
                    BeginListSlots = 2,
                    Phase = JumpListPlanPhase.Initial,
                    ExcludedDestinationKeys = tracking.ExcludedDestinationKeys
                })!;
                if (fail)
                    return new() { Status = JumpListApplyStatus.CommitFailed, ShellState = JumpListShellState.Unknown };
                var entries = fallback && !plan.Replay ? accepted.PrivacyFallbackEntries! : accepted.Entries;
                // Fake the package's commits: this fixture has a single destination followed by a separator.
                if (plan.Replay && remove) entries = entries.Skip(2).ToArray();
                return new()
                {
                    Status = JumpListApplyStatus.Success, ShellState = JumpListShellState.Applied,
                    EffectiveDisplayMode = definition.ApplyTaskEntryExclusion ? JumpListDisplayMode.TasksOnly :
                        fallback ? JumpListDisplayMode.TasksFallback : JumpListDisplayMode.CategoryAndTasks,
                    CommittedTasks = entries.Select(entry => entry!).ToArray()
                };
            });
            return ShellSession.ApplyDirect(fake, plan, record, token);
        }, action => action());
        Require(service.ReadReplaySnapshot() is null && applies == 0, "missing snapshot does not publish");
        var named = list with { Categories = [list.Categories[0] with { Name = "Edited category" }] };
        var edit = store.Save(saved.Settings with { JumpLists = [named] }, saved.Revision);
        Require(service.AfterSave(saved, edit) == DirectShellOutcome.Skipped && applies == 0,
            "no active list means no auto publication");
        Require(service.Apply(list.Id) == DirectShellOutcome.Normal, "normal snapshot created");
        var normal = service.ReadReplaySnapshot()!;
        var normalEntry = service.ReadStatus().LastSuccess!.Effective[1].Entries[0]!;
        Require(normalEntry.ApplicationPath == executable && normalEntry.Key is not null &&
            service.Resolve(normalEntry.Arguments)?.Arguments == "saved args", "category identity and launch preserved");
        Require(service.Replay(normal) == new DirectReplayResult(DirectShellOutcome.Normal, true),
            "normal replay preserves the committed category and tasks");

        fallback = true;
        var reverted = store.Save(saved.Settings, edit.Snapshot!.Revision);
        Require(service.AfterSave(edit.Snapshot, reverted) == DirectShellOutcome.Alternative,
            "auto publication replaces the confirmed snapshot");
        var alternative = service.ReadReplaySnapshot()!;
        var entries = service.ReadStatus().LastSuccess!.Effective[0].Entries;
        Require(alternative.Operation != normal.Operation && entries[0]?.Key == normalEntry.Key &&
            entries[1] is null && entries[0]?.ApplicationPath == executable,
            "committed fallback has its original key, order and link");
        Require(service.Replay(normal).Outcome == DirectShellOutcome.Rejected, "stale reference refused");
        Require(service.Replay(alternative with { Scope = Guid.NewGuid().ToString("N") }).Outcome ==
            DirectShellOutcome.Rejected, "scope mismatch refused");

        var off = store.Save(reverted.Snapshot!.Settings with { AutoShellSync = false, JumpLists = [named] },
            reverted.Snapshot.Revision);
        Require(service.AfterSave(reverted.Snapshot, off) == DirectShellOutcome.Skipped &&
            service.ReadReplaySnapshot() == alternative && applies == 3, "save with sync off leaves snapshot alone");
        var exact = service.Replay(alternative);
        Require(exact == new DirectReplayResult(DirectShellOutcome.Alternative, true),
            "edited settings do not affect replay");
        remove = true;
        replayAttempts = 0;
        var adjusted = service.Replay(service.ReadReplaySnapshot()!);
        Require(adjusted == new DirectReplayResult(DirectShellOutcome.Alternative, false) &&
            replayAttempts == 2 && service.ReadStatus().LastSuccess!.Effective[0].Entries.All(entry => entry?.Key is null),
            "removal retry publishes only surviving entries and reports changed result");

        var valid = File.ReadAllText(path);
        var reference = service.ReadReplaySnapshot()!;
        var document = System.Text.Json.JsonSerializer.Deserialize<DirectShellDocument>(valid)!;
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(document with
        {
            Success = document.Success! with { Snapshot = null }
        }));
        Require(service.ReadStatus().LastSuccess is not null && service.ReadReplaySnapshot() is null &&
            service.Replay(reference).Outcome == DirectShellOutcome.Rejected, "old history is display-only");
        File.WriteAllText(path, valid.Replace(document.Success!.Snapshot!.Integrity, "broken"));
        Require(service.ReadReplaySnapshot() is null && service.Replay(reference).Outcome == DirectShellOutcome.Rejected,
            "corrupt snapshot is rejected");
        File.WriteAllText(path, valid);
        remove = false;
        fail = true;
        Require(service.Replay(reference).Outcome == DirectShellOutcome.Unknown &&
            service.ReadStatus().RecoveryRequired && service.ReadStatus().LastSuccess?.Operation == reference.Operation,
            "uncertain shell outcome keeps journal and prior snapshot");
    }

    private static void CheckPlannedPublication(string root, string scope, string executable, string appId)
    {
        var firstItem = OwnedLink.Create("First destination", executable) with { Arguments = "first" };
        var secondItem = OwnedLink.Create("Second destination", executable) with { Arguments = "second" };
        var sibling = OwnedLink.Create("Sibling destination", executable) with { Arguments = "sibling" };
        var list = OwnedJumpList.Create("Mixed") with
        {
            Categories =
            [
                OwnedCategory.Create("First") with { Items = [firstItem] },
                OwnedCategory.Create("Second") with { Items = [secondItem, sibling] }
            ]
        };
        var replacement = OwnedJumpList.Create("Replacement");

        foreach (var scenario in new[]
        {
            "normal", "first-denial", "later-denial", "pending-normal", "pending-fallback", "second-pending",
            "save-failure", "journal-failure", "revision-conflict", "cancelled", "abort-failed", "commit-failed",
            "unknown", "unmatched", "no-progress", "null-committed", "empty-committed", "wrong-committed"
        })
        {
            var store = new DirectJumpListStore(Path.Combine(root, $"{scenario}-settings.json"));
            var saved = store.Save(new([list, replacement]), null).Snapshot!;
            var first = DirectShellProjection.Build(saved, list.Id, appId, executable, scope, new HashSet<string>());
            var categoryKeys = first.Normal.Categories.SelectMany(category => category!.Destinations)
                .Select(item => item.Key).ToArray();
            string file = Path.Combine(root, $"{scenario}-state.json");
            int applies = 0, planners = 0, commits = 0, gates = 0;
            Guid? operation = null;
            FileStream? locked = null;
            DirectShellService? service = null;
            DirectShellDocument State() => System.Text.Json.JsonSerializer.Deserialize<DirectShellDocument>(
                File.ReadAllText(file))!;
            JumpListApplyResult Pending(string key) => new()
            {
                Status = JumpListApplyStatus.RemovedDestinationsPending,
                ShellState = JumpListShellState.Unchanged,
                RemovedDestinations =
                [
                    new(key, RemovedDestinationKind.Matched, MatchConfidence.Exact, false, null, null),
                    new(null, RemovedDestinationKind.ForeignItem, default, false, null, null)
                ]
            };
            service = new(store, file, appId, executable, scope, (plan, record, cancellation) =>
            {
                using var fake = new PlannedPublisher((definition, planner) =>
                {
                    applies++;
                    var state = State();
                    var journal = state.Journal!;
                    operation ??= journal.Operation;
                    Require(journal.Operation == operation && journal.Revision == saved.Revision && gates == 1,
                        $"{scenario}: same operation, saved revision, and gate");
                    Require(definition.PrivacyFallbackEntries is not null &&
                        definition.Categories.All(category => category!.TasksFallback is null), $"{scenario}: full fallback only");
                    if (applies == 2)
                        Require(state.Excluded.Contains(firstItem.Id.ToString("N")) &&
                            definition.RemovedDestinationTracking!.ExcludedDestinationKeys.Contains(categoryKeys[0]) &&
                            definition.Categories.Count == 1 &&
                            definition.PrivacyFallbackEntries!.All(entry => entry?.Key != categoryKeys[0]),
                            $"{scenario}: removal and new candidate persisted before Apply");
                    JumpListDefinition? Plan(JumpListPlanPhase phase, uint slots)
                    {
                        planners++;
                        return planner(new()
                        {
                            Phase = phase, BeginListSlots = slots,
                            ExcludedDestinationKeys = definition.RemovedDestinationTracking!.ExcludedDestinationKeys.ToArray()
                        });
                    }
                    if (scenario == "pending-normal" && applies == 1)
                        return Pending(categoryKeys[0]); // Before the initial planner.
                    var accepted = Plan(JumpListPlanPhase.Initial, 1)!;
                    Require(accepted.Entries.Count == 3 && accepted.Entries.All(entry => entry?.IsSeparator == false),
                        $"{scenario}: no leading separator or category spillover");
                    if (scenario == "journal-failure")
                    {
                        locked = new(file, FileMode.Open, FileAccess.Read, FileShare.Read);
                        try
                        {
                            _ = Plan(JumpListPlanPhase.PrivacyFallbackRetry, 2);
                            throw new InvalidOperationException("planner did not stop on journal failure");
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            locked.Dispose();
                            locked = null;
                            return new()
                            {
                                Status = JumpListApplyStatus.PlanFailed, ShellState = JumpListShellState.Unchanged,
                                Error = new(JumpListFailurePhase.PlanGeneration, null, "fixture")
                            };
                        }
                    }
                    if (applies == 1)
                    {
                        if (scenario == "save-failure")
                            locked = new(file, FileMode.Open, FileAccess.Read, FileShare.Read);
                        if (scenario == "revision-conflict")
                            Require(store.Save(saved.Settings.RenameJumpList(list.Id, "New revision"), saved.Revision).Status ==
                                DirectSettingsStatus.Saved, "competing edit persisted");
                        if (scenario == "cancelled")
                            service!.StopPublishing();
                        if (scenario is "pending-normal" or "pending-fallback" or "second-pending" or "save-failure" or
                            "revision-conflict" or "cancelled" or "no-progress")
                            return Pending(categoryKeys[0]);
                        if (scenario == "unmatched") return Pending("unrecognised-key");
                        if (scenario is "abort-failed" or "commit-failed" or "unknown")
                            return new()
                            {
                                Status = scenario == "abort-failed" ? JumpListApplyStatus.AbortFailed :
                                    scenario == "commit-failed" ? JumpListApplyStatus.CommitFailed : JumpListApplyStatus.UnknownState,
                                ShellState = JumpListShellState.Unknown
                            };
                    }
                    if (scenario == "second-pending") return Pending(categoryKeys[1]);
                    if (scenario == "no-progress") return Pending(categoryKeys[0]);
                    bool fallback = scenario is "first-denial" or "later-denial" or "pending-fallback";
                    if (scenario == "later-denial")
                        accepted = Plan(JumpListPlanPhase.PrivacyFallbackRetry, 2)!;
                    var tasks = (fallback ? accepted.PrivacyFallbackEntries! : accepted.Entries)
                        .Select(entry => entry!).ToArray();
                    commits++;
                    return new()
                    {
                        Status = JumpListApplyStatus.Success, ShellState = JumpListShellState.Applied,
                        EffectiveDisplayMode = fallback ? JumpListDisplayMode.TasksFallback : JumpListDisplayMode.CategoryAndTasks,
                        BeginListSlots = scenario == "later-denial" ? 2u : 1u,
                        CommittedTasks = scenario switch
                        {
                            "null-committed" => null,
                            "empty-committed" => [],
                            "wrong-committed" => tasks.Reverse().ToArray(),
                            _ => tasks
                        }
                    };
                });
                return ShellSession.ApplyDirect(fake, plan, record, cancellation);
            }, action => { gates++; return action(); });

            DirectShellOutcome outcome;
            try { outcome = service.Apply(list.Id); }
            finally { locked?.Dispose(); }
            var expected = scenario switch
            {
                "normal" or "pending-normal" => DirectShellOutcome.Normal,
                "first-denial" or "later-denial" or "pending-fallback" => DirectShellOutcome.Alternative,
                "second-pending" or "revision-conflict" or "cancelled" => DirectShellOutcome.RemovalPending,
                "unmatched" or "no-progress" => DirectShellOutcome.RemovalUnverified,
                "save-failure" or "journal-failure" => DirectShellOutcome.StateSaveFailed,
                _ => DirectShellOutcome.Unknown
            };
            var final = State();
            Require(outcome == expected && gates == 1, $"{scenario}: outcome {outcome}, expected {expected}");
            Require(applies == (scenario == "no-progress" || scenario.StartsWith("pending-") || scenario == "second-pending" ? 2 : 1),
                $"{scenario}: Apply count {applies}");
            int expectedPlanners = scenario switch
            {
                "later-denial" or "journal-failure" => applies + 1,
                "pending-normal" => applies - 1,
                _ => applies
            };
            Require(planners == expectedPlanners, $"{scenario}: planner count {planners}");
            Require(commits == (expected is DirectShellOutcome.Normal or DirectShellOutcome.Alternative ||
                scenario.EndsWith("-committed") ? 1 : 0), $"{scenario}: simulated Commit count {commits}");
            Require((final.Journal is not null) == (expected == DirectShellOutcome.Unknown || scenario == "save-failure"),
                $"{scenario}: journal completion/recovery");
            if (scenario == "second-pending")
                Require(final.Excluded.SetEquals([firstItem.Id.ToString("N"), secondItem.Id.ToString("N")]),
                    "second Pending saved without third Apply");
            if (expected is DirectShellOutcome.Normal or DirectShellOutcome.Alternative)
            {
                var success = final.Success!;
                Require(success.Operation == operation && success.Revision == saved.Revision &&
                    success.BeginListSlots == (scenario == "later-denial" ? 2u : 1u) &&
                    success.Effective[0].Entries.Last()!.Arguments == "--activate" &&
                    success.Effective.SelectMany(block => block.Entries).Any(entry => entry?.Title == sibling.Name),
                    $"{scenario}: effective record and distinct same-executable sibling");
                if (scenario == "pending-fallback")
                    Require(success.Effective.Length == 1 &&
                        success.Effective[0].Entries.Select(entry => entry?.Title)
                            .SequenceEqual([secondItem.Name, sibling.Name, null, "前のJumpList", "次のJumpList", "JumpList Launcherを開く"]),
                        "effective fallback ordering and normalized separators");
            }
            else
                Require(final.Success is null, $"{scenario}: no success recorded");
            Console.WriteLine($"PASS: {scenario}: Apply={applies}, planner={planners}, operation={gates}, " +
                $"simulated Commit={commits}, exclusions={final.Excluded.Count}, journal={final.Journal is not null}, outcome={outcome}");
        }
    }

    private sealed class PlannedPublisher(Func<JumpListDefinition, JumpListPlanner, JumpListApplyResult> apply) : IJumpListPublisher
    {
        public JumpListPublisherState State => JumpListPublisherState.Running;
        public Task<JumpListApplyResult> ApplyPlannedAsync(JumpListDefinition definition, JumpListPlanner planner,
            CancellationToken cancellationToken = default) => Task.FromResult(apply(definition, planner));
        public Task<JumpListApplyResult> ApplyAsync(JumpListDefinition definition, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<JumpListApplyResult> DeleteListAsync(string? appUserModelId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<JumpListShutdownResult> ShutdownAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public void Dispose() { }
    }

    private static void CheckDeleteConflict(string root, string scope, string executable, string appId)
    {
        var first = OwnedJumpList.Create("First");
        var second = OwnedJumpList.Create("Second");
        var store = new DirectJumpListStore(Path.Combine(root, "delete-settings.json"));
        var original = store.Save(new([first, second]), null).Snapshot!;
        var service = new DirectShellService(store, Path.Combine(root, "delete-state.json"),
            appId, executable, scope, (plan, _, _) =>
            {
                if (plan.ListId == second.Id)
                    Require(store.Save(original.Settings.RenameJumpList(first.Id, "Changed during Apply"),
                        original.Revision).Status == DirectSettingsStatus.Saved, "concurrent writer saved");
                return new(DirectShellOutcome.Normal, DirectShellProjection.Describe(plan.Normal));
            }, action => action());
        Require(service.Apply(first.Id) == DirectShellOutcome.Normal, "establish active list");
        Require(service.Delete(first.Id, original.Revision!) == DirectShellOutcome.StateSaveFailed &&
            service.ReadStatus().LastSuccess?.ListId == second.Id &&
            service.ReadStatus().LastSuccess?.Revision == original.Revision &&
            store.Load().Snapshot!.Settings.JumpLists.Length == 2, "delete conflict preserves both lists and recorded revision");
    }

    private static void CheckPendingDelete(string root, string scope, string executable, string appId)
    {
        var active = OwnedJumpList.Create("Published");
        var firstRemoval = OwnedLink.Create("First", executable);
        var secondRemoval = OwnedLink.Create("Second", executable);
        var next = OwnedJumpList.Create("Replacement") with
        {
            Categories = [OwnedCategory.Create("Items") with { Items = [firstRemoval, secondRemoval] }]
        };
        var store = new DirectJumpListStore(Path.Combine(root, "pending-delete-settings.json"));
        var saved = store.Save(new([active, next]), null).Snapshot!;
        int switchApplies = 0;
        DirectShellService CreateService(string file) => new(store, Path.Combine(root, file),
            appId, executable, scope, (plan, _, _) =>
            {
                if (plan.ListId == active.Id)
                    return new(DirectShellOutcome.Normal, DirectShellProjection.Describe(plan.Normal));
                switchApplies++;
                var item = plan.Normal.Categories[0]!.Destinations[0];
                return new(DirectShellOutcome.RemovalPending,
                    Removed: [new(item.Key, RemovedDestinationKind.Matched, MatchConfidence.Exact, false, null, null)]);
            }, action => action());
        var service = CreateService("pending-delete-state.json");
        Require(service.Apply(active.Id) == DirectShellOutcome.Normal, "establish active list before pending switch");
        var success = service.ReadStatus().LastSuccess!;
        Require(service.Delete(active.Id, saved.Revision!, expectedActive: true) == DirectShellOutcome.RemovalPending &&
            switchApplies == 2 && service.ReadStatus().LastSuccess?.Operation == success.Operation &&
            !service.ReadStatus().RecoveryRequired && store.Load().Snapshot!.Settings.JumpLists.Length == 2,
            "second Pending preserves prior success and active list without requiring recovery");
        Console.WriteLine("PASS: active deletion held after two Pending results; prior success retained");

        service = CreateService("pending-ipc-state.json");
        Require(service.Apply(active.Id) == DirectShellOutcome.Normal, "establish active list before IPC fixture");
        var dispatcher = new DirectCommandDispatcher(service, _ => { }, () => { });
        var request = Guid.NewGuid();
        string arguments = $"{DirectShellProjection.Next} {scope}";
        switchApplies = 0;
        var accepted = dispatcher.Accept(request, arguments);
        Require(accepted is not null && ReferenceEquals(accepted, dispatcher.Accept(request, arguments)) &&
            accepted.GetAwaiter().GetResult() == DirectShellOutcome.RemovalPending &&
            ReferenceEquals(accepted, dispatcher.Accept(request, arguments)) && switchApplies == 2,
            "IPC replay shares one logical operation with at most two calls");
        dispatcher.StopAccepting().GetAwaiter().GetResult();
        Console.WriteLine("PASS: repeated IPC request shared one logical operation and two Apply calls");
    }

    private static void Require(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
    }
}
