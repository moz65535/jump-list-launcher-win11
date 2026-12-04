using Launcher.AvaloniaApp;
using ShellInterop.Core.JumpLists;

internal static partial class DirectShellChecks
{
    private static void CheckReviewFirstPublication(string root, string executable)
    {
        const string appId = "Moz.JumpListLauncher.Avalonia.Preview";
        string scope = ShellProfile.DirectScope("JumpListLauncher.Avalonia.APP-30-SLOTS01-RESUME02", "fixture");
        var path = Path.Combine(root, "review-first-publication");
        var store = new DirectJumpListStore(Path.Combine(path, DirectJumpListStore.FileName));
        var registry = new JumpListSlotChecks.FakeRegistry { SystemValue = SlotValue.Dword(20) };
        var journal = new JumpListSlotJournalStore(Path.Combine(path, "slot-registry.json"), "fixture");
        var slots = new JumpListSlotSettings(registry, journal);
        var logs = new List<string>();
        int publications = 0;
        bool uncertainPublication = false;
        var service = new DirectShellService(store, Path.Combine(path, "state.json"), appId, executable, scope,
            (plan, record, _) =>
            {
                publications++;
                record(plan);
                return uncertainPublication ? new(DirectShellOutcome.Unknown) :
                    new(DirectShellOutcome.Normal, DirectShellProjection.Describe(plan.Normal), BeginListSlots: 10);
            }, action => action(), logs.Add);
        var slotChange = slots.Prepare(SlotAction.Set, 15)!;
        Require(slots.Execute(slotChange, true).Outcome == JumpListSlotSettings.Outcome.Confirmed,
            "review slot setting applied");
        var initial = store.Load().Snapshot!;
        DirectShellOutcome Start() => slots.WithSettledJournal(values =>
            service.StartMeasurement(new(values, "Fake OS", 1, 1920, 1080)));
        Require(initial.Revision is null && service.ReadReplaySnapshot() is null &&
            service.Apply(initial.Settings.JumpLists[0].Id) == DirectShellOutcome.Rejected &&
            Start() == DirectShellOutcome.Rejected && publications == 0,
            "old GUI callback rejects the uninitialized store even after the slot setting is applied");

        var saved = initial;
        DirectShellOutcome Prepare() => slots.PrepareReviewPublication(service, saved, () =>
        {
            saved = store.Save(initial.Settings, initial.Revision).Snapshot!;
            return Task.FromResult<DirectSettingsSnapshot?>(saved);
        }).GetAwaiter().GetResult();
        Require(Prepare() == DirectShellOutcome.Normal && publications == 1 &&
            service.ReadReplaySnapshot()?.Revision == saved.Revision, "shared GUI preparation commits first snapshot: " +
            string.Join(" | ", logs));
        Require(Start() == DirectShellOutcome.Normal && Prepare() == DirectShellOutcome.Busy &&
            publications == 2, "active review measurement blocks normal publication");

        var session = service.ReadMeasurement().Session!;
        var dispatcher = new DirectCommandDispatcher(service, _ => throw new InvalidOperationException("item launch"), () => { });
        DirectShellOutcome Click(string number) => dispatcher.Accept(Guid.NewGuid(),
            service.MeasurementArguments(session.Id, number))!.GetAwaiter().GetResult();
        Require(Click("3") == DirectShellOutcome.Skipped && service.ArmMeasurement(session.Id) == DirectShellOutcome.Skipped &&
            Click("12") == DirectShellOutcome.Skipped &&
            service.FinishMeasurement(session.Id, session.Conditions) == DirectShellOutcome.Normal &&
            service.ReadMeasurement() is (null, { Count: 10, Exact: true }, _) &&
            service.ReadReplaySnapshot()?.Revision == saved.Revision, "3 through 12 counted and initial configuration restored");

        var confirmed = journal.Load()!;
        using (journal.Acquire())
            journal.Save(confirmed with { LastOperation = confirmed.LastOperation with { Status = SlotOperationStatus.Pending } });
        Require(Prepare() == DirectShellOutcome.Rejected && Start() == DirectShellOutcome.Rejected &&
            publications == 3 && journal.Load()?.LastOperation.Status == SlotOperationStatus.Pending,
            "unresolved slot journal blocks both GUI operations without publication");
        using (journal.Acquire()) journal.Save(confirmed);
        var realBoundary = new DirectShellService(store, Path.Combine(path, "real-boundary.json"),
            appId, executable, scope, (_, _, _) => throw new InvalidOperationException("real publisher reached"),
            action => action(), simulated: false);
        Require(slots.PrepareReviewPublication(realBoundary, saved, () => throw new InvalidOperationException("save repeated"))
            .GetAwaiter().GetResult() == DirectShellOutcome.Rejected, "review operation cannot invoke a real publisher");

        var resaved = store.Save(saved.Settings with { AutoShellSync = !saved.Settings.AutoShellSync }, saved.Revision).Snapshot!;
        Require(Prepare() == DirectShellOutcome.Rejected && publications == 3, "stale editor revision is refused");
        saved = resaved;
        uncertainPublication = true;
        Require(Prepare() == DirectShellOutcome.Unknown && Prepare() == DirectShellOutcome.Unknown &&
            Start() == DirectShellOutcome.Rejected && publications == 4 && service.ReadStatus().RecoveryRequired,
            "unresolved publication journal stays intact");
        Console.WriteLine("PASS: review first-publication GUI action, confirmed snapshot, 3..12 count and recovery, journal and publisher guards");
    }

    private static void CheckMeasurement(string root, string scope, string executable, string appId)
    {
        CheckReviewFirstPublication(root, executable);
        var path = Path.Combine(root, "measurement");
        var statePath = Path.Combine(path, "state.json");
        var store = new DirectJumpListStore(Path.Combine(path, DirectJumpListStore.FileName));
        var category = OwnedCategory.Create("Normal category") with { Items = [OwnedLink.Create("Normal", executable)] };
        var list = OwnedJumpList.Create("Measurement fixture") with { Categories = [category] };
        var other = OwnedJumpList.Create("Other list");
        var saved = store.Save(new([list, other]), null).Snapshot!;
        var conditions = new SlotMeasurementConditions(new(SlotValue.Missing, SlotValue.Dword(20)), "Fake OS", 1, 1920, 1080);

        bool gateBusy = false;
        int calls = 0;
        DirectShellOutcome? measurementOutcome = null;
        DirectShellOutcome? normalOutcome = null;
        Func<DirectShellPlan, DirectShellReceipt?>? overrideReplay = null;
        DirectShellService Service() => new(store, statePath, appId, executable, scope,
            (plan, record, _) =>
            {
                ++calls;
                record(plan);
                bool measuring = plan.Normal.Tasks[0]?.Arguments?.StartsWith(DirectShellService.MeasurementVerb + " ") == true;
                if (measuring)
                {
                    Require(plan.Normal.AppUserModelId == appId &&
                        plan.Normal.Categories is [{ Destinations.Count: 100 }] &&
                        plan.Normal.Tasks.Count == 1 && plan.Alternative.Tasks.Count == 1 &&
                        plan.Normal.PrivacyFallbackEntries?.Count == 1 &&
                        plan.Normal.Categories[0]!.Destinations.Select(d => d.Key).Distinct().Count() == 100 &&
                        JumpListValidator.Validate(plan.Normal).Count == 0, "fixed 100 measurement-only plan");
                }
                if (plan.Replay && overrideReplay?.Invoke(plan) is { } special) return special;
                var outcome = (measuring ? measurementOutcome : normalOutcome) ??
                    (plan.Normal.ApplyTaskEntryExclusion ? DirectShellOutcome.Alternative : DirectShellOutcome.Normal);
                var definition = outcome == DirectShellOutcome.Alternative && !plan.Normal.ApplyTaskEntryExclusion
                    ? plan.Alternative : plan.Normal;
                return new(outcome, DirectShellProjection.Describe(definition), BeginListSlots: 12);
            }, action => gateBusy ? DirectShellOutcome.Busy : action());

        var service = Service();
        Require(service.StartMeasurement(conditions) == DirectShellOutcome.Rejected && calls == 0, "no implicit normal publication");
        Require(service.Apply(list.Id) == DirectShellOutcome.Normal, "fixture confirmed");
        var snapshot = service.ReadStatus().LastSuccess;
        gateBusy = true;
        Require(service.StartMeasurement(conditions) == DirectShellOutcome.Busy, "existing gate blocks start");
        gateBusy = false;
        Require(service.StartMeasurement(conditions) == DirectShellOutcome.Normal &&
            service.ReadStatus().LastSuccess?.Operation == snapshot?.Operation, "measurement leaves success intact");
        var session = service.ReadMeasurement().Session!;
        Require(service.StartMeasurement(conditions) == DirectShellOutcome.Rejected &&
            service.Apply(list.Id, recover: true) == DirectShellOutcome.Busy &&
            service.Navigate(true) == DirectShellOutcome.Busy &&
            service.Delete(list.Id, saved.Revision!, true) == DirectShellOutcome.Busy, "ordinary publication blocked");

        int launches = 0;
        var dispatcher = new DirectCommandDispatcher(service, _ => ++launches, () => { });
        Guid firstRequest = Guid.NewGuid();
        string Select(int n) => service.MeasurementArguments(session.Id, n.ToString(System.Globalization.CultureInfo.InvariantCulture));
        DirectShellOutcome Dispatch(int number) =>
            dispatcher.Accept(Guid.NewGuid(), Select(number))!.GetAwaiter().GetResult();

        Require(dispatcher.Accept(Guid.NewGuid(), Select(101)) is null &&
            dispatcher.Accept(Guid.NewGuid(), service.MeasurementArguments(Guid.NewGuid(), "1"))!.Result == DirectShellOutcome.Rejected,
            "out of range and stale selections rejected");
        Require(dispatcher.AcceptEnvelope($"direct-v1 {firstRequest:N} {Select(4)}") &&
            dispatcher.Accept(firstRequest, Select(4))!.Result == DirectShellOutcome.Skipped &&
            Dispatch(4) == DirectShellOutcome.Rejected &&
            service.ArmMeasurement(session.Id) == DirectShellOutcome.Skipped &&
            dispatcher.Accept(firstRequest, Select(4))!.Result == DirectShellOutcome.Skipped &&
            service.ReadMeasurement().Session?.Last is null && Dispatch(4) == DirectShellOutcome.Skipped &&
            service.FinishMeasurement(session.Id, conditions) == DirectShellOutcome.Normal &&
            service.ReadMeasurement().Result is { Count: 1, BeginListSlots: 12, Exact: true } && launches == 0,
            "warm envelope, durable first phase, duplicate guard and genuine one-entry result");

        Require(service.StartMeasurement(conditions) == DirectShellOutcome.Normal, "lower bound start");
        session = service.ReadMeasurement().Session!;
        Require(Dispatch(1) == DirectShellOutcome.Skipped && service.ArmMeasurement(session.Id) == DirectShellOutcome.Skipped &&
            Dispatch(100) == DirectShellOutcome.Skipped &&
            service.FinishMeasurement(session.Id, conditions) == DirectShellOutcome.Normal &&
            service.ReadMeasurement().Result is { Count: 100, LowerBound: true }, "full sample is a lower bound");
        var lastResult = service.ReadMeasurement().Result;

        Require(service.StartMeasurement(conditions) == DirectShellOutcome.Normal, "reverse fixture start");
        session = service.ReadMeasurement().Session!;
        Require(Dispatch(10) == DirectShellOutcome.Skipped && service.ArmMeasurement(session.Id) == DirectShellOutcome.Skipped &&
            Dispatch(9) == DirectShellOutcome.Normal && service.ReadMeasurement().Session is null &&
            service.ReadMeasurement().Result == lastResult, "reverse selection restores and keeps last measurement");

        Require(service.StartMeasurement(conditions) == DirectShellOutcome.Normal, "condition fixture start");
        session = service.ReadMeasurement().Session!;
        Require(Dispatch(1) == DirectShellOutcome.Skipped && service.ArmMeasurement(session.Id) == DirectShellOutcome.Skipped &&
            Dispatch(8) == DirectShellOutcome.Skipped &&
            service.FinishMeasurement(session.Id, conditions with { Scale = 2 }) == DirectShellOutcome.Normal &&
            service.ReadMeasurement().Result == lastResult, "changed conditions prevent result");

        int before = calls;
        measurementOutcome = DirectShellOutcome.Unchanged;
        Require(service.StartMeasurement(conditions) == DirectShellOutcome.Unchanged && calls == before + 1 &&
            service.ReadMeasurement().Session is null, "known uncommitted measurement does not replay");
        measurementOutcome = DirectShellOutcome.Alternative;
        Require(service.StartMeasurement(conditions) == DirectShellOutcome.Normal &&
            service.ReadMeasurement().Session is null && service.ReadMeasurement().Result == lastResult,
            "Tasks fallback restored and measurement rejected");
        measurementOutcome = DirectShellOutcome.Unknown;
        Require(service.StartMeasurement(conditions) == DirectShellOutcome.Unknown && service.ReadMeasurement().Session is not null,
            "unknown measurement stays durable");

        service = Service();
        session = service.ReadMeasurement().Session!;
        var cold = new DirectCommandDispatcher(service, _ => ++launches, () => { });
        Require(ColdCommand.RunDirectAsync(Select(1), Guid.NewGuid(), cold)!.Result == DirectShellOutcome.Rejected &&
            service.Navigate(true) == DirectShellOutcome.Busy && launches == 0, "cold selection after crash needs explicit recovery");
        normalOutcome = DirectShellOutcome.Unknown;
        Require(service.FinishMeasurement(session.Id, null) == DirectShellOutcome.Unknown &&
            service.ReadStatus().RecoveryRequired && service.ReadMeasurement().Session is not null,
            "unknown recovery preserves both journals");
        normalOutcome = DirectShellOutcome.Unchanged;
        Require(service.FinishMeasurement(session.Id, null) == DirectShellOutcome.Unchanged &&
            service.ReadStatus().RecoveryRequired && service.ReadMeasurement().Session is not null,
            "failed replay preserves recovery state");
        normalOutcome = null;
        Require(service.FinishMeasurement(session.Id, null) == DirectShellOutcome.Normal &&
            !service.ReadStatus().RecoveryRequired && service.ReadMeasurement().Session is null &&
            service.ReadMeasurement().Result == lastResult && store.Load().Snapshot!.Revision == saved.Revision,
            "explicit restart recovery preserves measurement and saved settings");

        normalOutcome = DirectShellOutcome.Alternative;
        Require(service.Apply(list.Id) == DirectShellOutcome.Alternative, "fixture Tasks fallback");
        normalOutcome = null;
        measurementOutcome = null;
        Require(service.StartMeasurement(conditions) == DirectShellOutcome.Normal, "measurement from fallback");
        session = service.ReadMeasurement().Session!;
        Require(service.FinishMeasurement(session.Id, null) == DirectShellOutcome.Alternative &&
            service.ReadStatus().LastSuccess?.ReplayExact == true && service.ReadMeasurement().Result == lastResult,
            "replay preserves complete fallback");

        Require(service.Apply(list.Id) == DirectShellOutcome.Normal &&
            service.StartMeasurement(conditions) == DirectShellOutcome.Normal, "removal fixture start");
        session = service.ReadMeasurement().Session!;
        int attempts = 0;
        string? measurementKey = null;
        string? normalKey = null;
        overrideReplay = plan =>
        {
            var tracking = plan.Normal.RemovedDestinationTracking!;
            if (++attempts == 1)
            {
                var measured = tracking.MatchOnly.First(match => match.Key.StartsWith("measure-", StringComparison.Ordinal));
                var normal = plan.Normal.Categories[0]!.Destinations[0];
                measurementKey = measured.Key;
                normalKey = normal.Key;
                return new(DirectShellOutcome.RemovalPending, Removed:
                [
                    new(measured.Key, RemovedDestinationKind.Matched, MatchConfidence.Exact, false, executable, measured.Arguments),
                    new(normal.Key, RemovedDestinationKind.Matched, MatchConfidence.Exact, false, executable, normal.Link.Arguments)
                ]);
            }
            Require(plan.Normal.Categories.Count == 0 && tracking.ExcludedDestinationKeys.Contains(measurementKey!) &&
                tracking.ExcludedDestinationKeys.Contains(normalKey!) &&
                service.ReadMeasurement().Session?.ExcludedMeasurementKeys is [var key] && key == measurementKey,
                "mixed removals are persisted in separate namespaces before retry");
            return null;
        };
        Require(service.FinishMeasurement(session.Id, null) == DirectShellOutcome.Normal && attempts == 2 &&
            service.ReadStatus().LastSuccess is { ReplayExact: false, ExcludedIds: [var excluded] } &&
            excluded == category.Items[0].Id.ToString("N") &&
            service.ReadMeasurement().Result == lastResult, "non-exact replay retains only normal exclusion in normal history");

        Require(service.StartMeasurement(conditions) == DirectShellOutcome.Normal, "persistence failure fixture start");
        session = service.ReadMeasurement().Session!;
        FileStream? denyReplace = null;
        overrideReplay = _ =>
        {
            denyReplace = File.Open(statePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            return null;
        };
        try
        {
            Require(service.FinishMeasurement(session.Id, null) == DirectShellOutcome.StateSaveFailed &&
                service.ReadStatus().RecoveryRequired && service.ReadMeasurement().Session?.Id == session.Id &&
                service.ReadMeasurement().Result == lastResult, "result replacement failure preserves pending recovery");
        }
        finally { denyReplace?.Dispose(); }
        overrideReplay = null;
        Require(service.FinishMeasurement(session.Id, null) == DirectShellOutcome.Normal &&
            service.ReadMeasurement().Session is null, "explicit replay after result replacement failure");

        Console.WriteLine("PASS: slot measurement state, counting, IPC dispatch, and explicit replay recovery");
    }
}
