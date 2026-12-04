using System.Globalization;
using System.Text.Json;
using ShellInterop.Core.JumpLists;

namespace Launcher.AvaloniaApp;

internal sealed record SlotMeasurementConditions(SlotRegistrySnapshot Registry, string OS, double? Scale,
    int? Width, int? Height);

internal sealed record SlotMeasurementSession(Guid Id, Guid Owner, DirectSnapshotReference Snapshot,
    DateTimeOffset Started, SlotMeasurementConditions Conditions, bool Ready = false,
    uint? BeginListSlots = null, int? First = null, Guid? FirstRequest = null, bool LastArmed = false,
    int? Last = null, bool Confirmed = false, string[]? ExcludedMeasurementKeys = null,
    string? Failure = null);

internal sealed record SlotMeasurementResult(DateTimeOffset Started, SlotMeasurementConditions Conditions,
    uint? BeginListSlots, int Requested, int First, int Last, int Count, bool LowerBound,
    bool Confirmed, bool Exact, DirectShellOutcome RecoveryOutcome, string RecoveryDetail);

internal sealed partial class DirectShellService
{
    internal const string MeasurementVerb = "--direct-measure";
    internal const int MeasurementSize = 100;
    private readonly Guid measurementOwner = Guid.NewGuid();

    internal static bool HasPersistedMeasurement(string path)
    {
        try
        {
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var state = JsonDocument.Parse(input);
            return state.RootElement.TryGetProperty(nameof(DirectShellDocument.Measurement), out var session) &&
                session.ValueKind != JsonValueKind.Null;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }

    internal (SlotMeasurementSession? Session, SlotMeasurementResult? Result, string? Recovery) ReadMeasurement()
    {
        var state = Read();
        return (state.Measurement, state.MeasurementResult, state.MeasurementRecovery);
    }

    internal bool OwnsMeasurement(SlotMeasurementSession session) => session.Owner == measurementOwner;

    private bool ValidMeasurement(SlotMeasurementSession session) =>
        session.Id != Guid.Empty && session.Owner != Guid.Empty &&
        session.Snapshot is { } snapshot && snapshot.AppId == appId && snapshot.Scope == scope &&
        snapshot.Operation != Guid.Empty && snapshot.ListId != Guid.Empty && !string.IsNullOrWhiteSpace(snapshot.Revision) &&
        session.Conditions?.Registry is { User: not null, System: not null } &&
        session.First is null or (>= 1 and <= MeasurementSize) &&
        (session.First is null ? session.FirstRequest is null : session.FirstRequest is { } request && request != Guid.Empty) &&
        (!session.LastArmed || session.First is not null) &&
        (session.Last is null || session.LastArmed && session.Last >= session.First && session.Last <= MeasurementSize) &&
        (session.ExcludedMeasurementKeys is null ||
            session.ExcludedMeasurementKeys.All(MeasurementMatches(session).Select(match => match.Key).ToHashSet().Contains));

    internal bool IsCurrentMeasurementCommand(string arguments)
    {
        try { return TryReadMeasurement(arguments, out var id, out _) && Read().Measurement?.Id == id; }
        catch (Exception ex) when (IsStorageFailure(ex)) { return false; }
    }

    internal DirectShellOutcome PrepareReviewPublication(DirectSettingsSnapshot editorSaved) => Execute(state =>
    {
        if (!simulated) return DirectShellOutcome.Rejected;
        if (state.Journal is not null) return DirectShellOutcome.Unknown;

        var current = store.Load();
        if (current.Status != DirectSettingsStatus.Loaded ||
            current.Snapshot is not { } saved || saved.Revision != editorSaved.Revision)
            return DirectShellOutcome.Rejected;

        return ApplyLocked(state, saved, saved.Settings.JumpLists[0].Id, recover: false, auto: false);
    }, "review normal publication");

    internal DirectShellOutcome StartMeasurement(SlotMeasurementConditions conditions) => Execute(state =>
    {
        if (state.Measurement is not null || state.Journal is not null || !conditions.Registry.CanCompare ||
            !HasSnapshot(state.Success) || stopping.IsCancellationRequested)
            return DirectShellOutcome.Rejected;
        var source = state.Success!;
        _ = BuildReplay(state, source);
        var session = new SlotMeasurementSession(Guid.NewGuid(), measurementOwner,
            new(appId, scope, source.Operation, source.ListId, source.Revision), DateTimeOffset.UtcNow, conditions);
        var plan = BuildMeasurement(state, session);
        if (JumpListValidator.Validate(plan.Normal).Count > 0) return DirectShellOutcome.Rejected;

        state = state with { Measurement = session, MeasurementRecovery = null };
        Write(state);
        DirectShellReceipt receipt;
        try { receipt = publish(plan, _ => { }, stopping.Token); }
        catch (Exception) { return DirectShellOutcome.Unknown; }

        if (receipt.Outcome is DirectShellOutcome.Unchanged or DirectShellOutcome.Skipped or DirectShellOutcome.RemovalPending)
        {
            state = RecordMeasurementRemovals(state, plan, receipt);
            Write(state with { Measurement = null, MeasurementRecovery = "測定用の構成は発行されませんでした。" });
            return DirectShellOutcome.Unchanged;
        }

        if (receipt.Outcome == DirectShellOutcome.Normal && receipt.Effective is { } effective &&
            DirectShellProjection.SameBlocks(DirectShellProjection.Describe(plan.Normal), effective))
        {
            Write(state with { Measurement = session with { Ready = true, BeginListSlots = receipt.BeginListSlots } });
            return DirectShellOutcome.Normal;
        }

        // Only a confirmed Tasks fallback is restored automatically here. An unknown publication
        // leaves the original snapshot and the prepared measurement durable for explicit recovery.
        if (receipt.Outcome is not (DirectShellOutcome.Normal or DirectShellOutcome.Alternative))
            return DirectShellOutcome.Unknown;
        string failure = receipt.Outcome == DirectShellOutcome.Alternative
            ? "測定カテゴリを発行できず、中止項目のみが反映されました。"
            : "測定用の発行結果が要求した構成と一致しませんでした。";
        return RestoreMeasurementLocked(state, session with { Failure = failure });
    }, "measurement start", allowMeasurement: true);

    private DirectShellDocument RecordMeasurementRemovals(DirectShellDocument state, DirectShellPlan plan, DirectShellReceipt receipt)
    {
        if (receipt.Outcome != DirectShellOutcome.RemovalPending || receipt.Removed is not { } removed ||
            removed.Any(item => item.Kind is RemovedDestinationKind.Unreadable or RemovedDestinationKind.Ambiguous))
            return state;
        var excluded = new HashSet<string>(state.Excluded, StringComparer.Ordinal);
        foreach (var item in removed)
            if (item is { Kind: RemovedDestinationKind.Matched, Confidence: MatchConfidence.Exact, Key: { } key } &&
                plan.RemovalIds.TryGetValue(key, out var normalId))
                excluded.Add(normalId);
        return state with { Excluded = excluded };
    }

    private DirectShellPlan BuildMeasurement(DirectShellDocument state, SlotMeasurementSession session)
    {
        JumpTaskDefinition Link(string title, string selection) => new()
        {
            Title = title, Arguments = $"{MeasurementVerb} {scope} {session.Id:N} {selection}",
            ApplicationPath = executable, IconResourcePath = executable
        };
        var cancel = JumpListEntry.ForTask(Link("測定を中止", "cancel"));
        var destinations = MeasurementMatches(session).Select((match, index) => new JumpDestinationDefinition
        {
            Key = match.Key,
            Link = Link($"測定 {index + 1:D3}", (index + 1).ToString(CultureInfo.InvariantCulture))
        }).ToArray();

        var identities = new Dictionary<string, string>(StringComparer.Ordinal);
        var matches = new List<JumpDestinationMatch>();
        foreach (var arguments in state.Launches.Keys.Concat(state.Uncertain?.Keys.AsEnumerable() ?? []).Distinct())
        {
            if (!TryReadLink(arguments, out var id)) continue;
            string key = DirectShellProjection.MatchKey(arguments);
            identities.Add(key, id.ToString("N"));
            matches.Add(new(key, arguments, executable));
        }
        var tracking = new JumpRemovedDestinationTracking
        {
            MatchOnly = matches,
            ExcludedDestinationKeys = identities.Where(pair => state.Excluded.Contains(pair.Value)).Select(pair => pair.Key).ToArray()
        };
        var normal = JumpListDefinition.FromEntriesWithCategories(appId, [cancel],
            [new JumpCategoryDefinition { Name = "表示件数の測定", Destinations = destinations }], tracking)
            .WithPrivacyFallbackEntries([cancel]);
        return new(session.Snapshot.ListId, session.Snapshot.Revision, normal,
            JumpListDefinition.FromEntries(appId, [cancel]), new Dictionary<string, DirectLaunch>(), identities,
            new Dictionary<string, (string, string?, ItemIcon?, string?)>());
    }

    private IEnumerable<JumpDestinationMatch> MeasurementMatches(SlotMeasurementSession session) =>
        Enumerable.Range(1, MeasurementSize).Select(number => new JumpDestinationMatch(
            $"measure-{session.Id:N}-{number:D3}",
            MeasurementArguments(session.Id, number.ToString(CultureInfo.InvariantCulture)), executable));

    internal string MeasurementArguments(Guid session, string choice) => $"{MeasurementVerb} {scope} {session:N} {choice}";

    private bool TryReadMeasurement(string arguments, out Guid id, out int number)
    {
        id = default;
        number = 0;
        return arguments.Split(' ') is [MeasurementVerb, var commandScope, var identifier, var choice] &&
            commandScope == scope && Guid.TryParseExact(identifier, "N", out id) && id != Guid.Empty &&
            (choice == "cancel" || int.TryParse(choice, NumberStyles.None, CultureInfo.InvariantCulture, out number) &&
                number is >= 1 and <= MeasurementSize);
    }

    private DirectShellOutcome HandleMeasurement(Guid id, int number, Guid request) => Execute(state =>
    {
        if (state.Measurement is not { } session || session.Id != id) return DirectShellOutcome.Rejected;
        if (number == 0) return RestoreMeasurementLocked(state, session with { Confirmed = false });
        if (!OwnsMeasurement(session) || !session.Ready || request == Guid.Empty ||
            state.Journal is not null || session.FirstRequest == request || session.Last is not null)
            return DirectShellOutcome.Rejected;
        if (session.First is null)
            Write(state with { Measurement = session with { First = number, FirstRequest = request } });
        else if (!session.LastArmed)
            return DirectShellOutcome.Rejected;
        else if (number < session.First)
            return RestoreMeasurementLocked(state, session with { Failure = "先頭より小さい番号が選ばれたため、測定は不成立です。" });
        else
            Write(state with { Measurement = session with { Last = number } });
        return DirectShellOutcome.Skipped;
    }, "measurement selection", allowMeasurement: true);

    internal DirectShellOutcome ArmMeasurement(Guid id) => Execute(state =>
    {
        if (state.Measurement is not { Ready: true, First: not null, Last: null } session ||
            session.Id != id || !OwnsMeasurement(session) || state.Journal is not null)
            return DirectShellOutcome.Rejected;
        Write(state with { Measurement = session with { LastArmed = true } });
        return DirectShellOutcome.Skipped;
    }, "arm last selection", allowMeasurement: true);

    internal DirectShellOutcome FinishMeasurement(Guid id, SlotMeasurementConditions? confirmed) => Execute(state =>
    {
        if (state.Measurement is not { } session || session.Id != id) return DirectShellOutcome.Rejected;
        bool valid = confirmed is not null && session.Conditions == confirmed && OwnsMeasurement(session) &&
            session.Last >= session.First && session.First is not null;
        string? failure = session.Failure;
        if (confirmed is not null && !valid) failure = "測定条件が一致しないため、測定は不成立です。";
        return RestoreMeasurementLocked(state, session with { Confirmed = valid, Failure = failure });
    }, "measurement restore", allowMeasurement: true);

    private DirectShellOutcome RestoreMeasurementLocked(DirectShellDocument state, SlotMeasurementSession session)
    {
        var reference = session.Snapshot;
        if (state.Journal is { } journal && journal.Operation != session.Id ||
            reference.AppId != appId || reference.Scope != scope || !HasSnapshot(state.Success) ||
            state.Success is not { } source || source.Operation != reference.Operation ||
            source.ListId != reference.ListId || source.Revision != reference.Revision)
            return DirectShellOutcome.Rejected;
        state = state with { Measurement = session with { Ready = false } };
        Write(state);
        return ApplyLocked(state, null, source.ListId, recover: true, auto: false, replay: source, measurement: session);
    }

    private static DirectShellDocument CompleteMeasurement(DirectShellDocument state, SlotMeasurementSession session,
        DirectPublication source, DirectPublication restored)
    {
        bool exact = restored.ReplayExact == true;
        string recovery = exact ? "測定前の構成に復旧しました。" :
            source.Outcome != restored.Outcome ? "表示モードが測定前と異なる構成に復旧しました。" :
            "削除済み項目の除外により、測定前と異なる項目構成に復旧しました。";
        SlotMeasurementResult? measurement = state.MeasurementResult;
        if (session.Confirmed && session.First is int first && session.Last is int last)
        {
            int count = last - first + 1;
            measurement = new(session.Started, session.Conditions, session.BeginListSlots,
                MeasurementSize, first, last, count, count == MeasurementSize, true, exact, restored.Outcome, recovery);
        }
        return state with
        {
            Measurement = null, MeasurementResult = measurement,
            MeasurementRecovery = session.Failure is { } failure ? $"{failure} {recovery}" : recovery
        };
    }
}
