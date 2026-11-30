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
            appId, executable, scopeOverride, candidate =>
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
        Require(dispatcher.Accept(Guid.NewGuid(), arguments) is null, "shutdown rejects new request");
        CheckDirectPipe(service, arguments).GetAwaiter().GetResult();
        CheckFaultsAndRemovals(root, scope, executable, appId, task, categoryItem);
        CheckDeleteConflict(root, scope, executable, appId);
        CheckEditing(root, scope, executable, appId);
        Console.WriteLine("PASS: DirectShell projection, history, journal, navigation, deletion, simulated logs and dispatch");
    }

    private static async Task CheckDirectPipe(DirectShellService service, string arguments)
    {
        string pipe = Launcher.AvaloniaApp.Program.IpcName + ".ui01-" + Guid.NewGuid().ToString("N");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var request = Guid.NewGuid();
        var early = AppIpc.SendDirectAsync(pipe, request, arguments, timeout.Token);
        int launches = 0;
        int activations = 0;
        var dispatcher = new DirectCommandDispatcher(service, _ => Interlocked.Increment(ref launches),
            () => Interlocked.Increment(ref activations));
        await using var ipc = new AppIpc(pipe, action => action(), _ => Interlocked.Increment(ref activations),
            dispatcher.AcceptEnvelope);

        Require(await early == DirectIpcReceipt.Accepted, "request waits for unique fixture pipe");
        Require(await AppIpc.SendDirectAsync(pipe, request, arguments, timeout.Token) == DirectIpcReceipt.Accepted,
            "same request can observe an acceptance again");
        Require(!await AppIpc.SendAsync(pipe, "next", timeout.Token), "legacy navigation rejected on wire");
        Require(await AppIpc.SendAsync(pipe, "activate", timeout.Token), "legacy activation retained");
        Require(await AppIpc.SendDirectAsync(pipe, Guid.NewGuid(), "--activate", timeout.Token) ==
            DirectIpcReceipt.Accepted, "new activation accepted");
        await dispatcher.StopAccepting();
        Require(launches == 1 && activations == 2, "duplicate launch suppressed and accepted actions drained");
        Require(await AppIpc.SendDirectAsync(pipe, Guid.NewGuid(), arguments, timeout.Token) ==
            DirectIpcReceipt.Rejected, "stopping dispatcher rejects new wire requests");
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
            new(store, statePath, appId, executable, scope, publisher, action => action());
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

        var changed = list with { Tasks = new([task with { Name = "Updated" }]) };
        var edit = store.Save(saved.Settings with { JumpLists = [changed] }, saved.Revision);
        int syncs = 0;
        reopened = NewService(plan => { syncs++; return Normal(plan); });
        Require(reopened.AfterSave(saved, edit) == DirectShellOutcome.Normal &&
            reopened.AfterSave(saved, edit) == DirectShellOutcome.Skipped && syncs == 1,
            "auto sync requires a saved projection change and deduplicates the revision");
        Require(reopened.ReadStatus().LastSuccess?.Revision == edit.Snapshot?.Revision, "actual revision recorded");
    }

    private static void CheckDeleteConflict(string root, string scope, string executable, string appId)
    {
        var first = OwnedJumpList.Create("First");
        var second = OwnedJumpList.Create("Second");
        var store = new DirectJumpListStore(Path.Combine(root, "delete-settings.json"));
        var original = store.Save(new([first, second]), null).Snapshot!;
        var service = new DirectShellService(store, Path.Combine(root, "delete-state.json"),
            appId, executable, scope, plan =>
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

    private static void Require(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
    }
}
