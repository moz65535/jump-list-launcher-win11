using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using ShellInterop.Core.JumpLists;

namespace Launcher.AvaloniaApp;

internal enum DirectShellOutcome
{
    Skipped, Deleted, Launched, Rejected, Busy, RemovalPending, PreparationFailed, Unchanged, Unknown, Normal, Alternative, StateSaveFailed, RemovalUnverified
}

internal sealed record DirectShellReceipt(DirectShellOutcome Outcome, DirectPublishedBlock[]? Effective = null,
    IReadOnlyList<RemovedDestination>? Removed = null, string? ShellPhase = null, uint? BeginListSlots = null);
internal sealed record DirectPublication(Guid Operation, Guid ListId, string Revision, DateTimeOffset Time,
    DirectShellOutcome Outcome, DirectPublishedBlock[] Effective, string[] ExcludedIds, uint? BeginListSlots, DirectSnapshotData? Snapshot = null, bool? ReplayExact = null);
internal sealed record DirectSnapshotData(int Schema, DirectPublishedBlock[] PrivacyFallback, string Integrity);
internal sealed record DirectSnapshotReference(string AppId, string Scope, Guid Operation, Guid ListId, string Revision);
internal sealed record DirectReplayResult(DirectShellOutcome Outcome, bool? Exact);
internal sealed record DirectShellCandidate(Guid Operation, Guid ListId, string Revision,
    Dictionary<string, DirectLaunch> Launches, DirectPublishedBlock[] Requested, DirectPublishedBlock[] Alternative);
internal sealed record DirectShellDocument(int Version, string Scope, string AppId,
    [property: JsonRequired] Dictionary<string, DirectLaunch> Launches,
    [property: JsonRequired] HashSet<string> Excluded,
    DirectPublication? Success = null, DirectShellOutcome Last = DirectShellOutcome.Skipped,
    DirectShellCandidate? Journal = null, string? AutoRevision = null,
    Dictionary<string, DirectLaunch>? Uncertain = null,
    SlotMeasurementSession? Measurement = null, SlotMeasurementResult? MeasurementResult = null,
    string? MeasurementRecovery = null);

internal delegate DirectShellReceipt DirectShellPublisher(DirectShellPlan plan,
    Action<DirectShellPlan> recordCandidate, CancellationToken cancellation);

internal sealed partial class DirectShellService(
    DirectJumpListStore store, string stateFile, string appId, string executable, string scope,
    DirectShellPublisher publish, Func<Func<DirectShellOutcome>, DirectShellOutcome> gate,
    Action<string>? log = null, bool simulated = true)
{
    private readonly CancellationTokenSource stopping = new();

    internal void StopPublishing() => stopping.Cancel();

    private static readonly JsonSerializerOptions Json = new()
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    internal DirectShellOutcome Apply(Guid listId, bool recover = false) =>
        Execute((state, saved) => ApplyLocked(state, saved, listId, recover, false), $"list={listId:N}");

    // The reference identifies a confirmed record without exposing its mutable JSON arrays.
    internal DirectSnapshotReference? ReadReplaySnapshot()
    {
        try
        {
            var state = Read();
            if (state.Journal is not null || state.Measurement is not null || !HasSnapshot(state.Success)) return null;
            var success = state.Success!;
            _ = BuildReplay(state, success);
            return new(appId, scope, success.Operation, success.ListId, success.Revision);
        }
        catch (Exception ex) when (IsStorageFailure(ex)) { return null; }
    }

    internal DirectReplayResult Replay(DirectSnapshotReference reference)
    {
        bool? exact = null;
        var outcome = Execute(state =>
        {
            if (state.Journal is not null) return DirectShellOutcome.Unknown;
            if (reference.AppId != appId || reference.Scope != scope || !HasSnapshot(state.Success) ||
                state.Success is not { } source || source.Operation != reference.Operation ||
                source.ListId != reference.ListId || source.Revision != reference.Revision)
                return DirectShellOutcome.Rejected;

            var result = ApplyLocked(state, null, source.ListId, recover: false, auto: false, replay: source);
            if (result is DirectShellOutcome.Normal or DirectShellOutcome.Alternative)
                exact = Read().Success?.ReplayExact;
            return result;
        }, "snapshot replay");
        return new(outcome, exact);
    }

    private bool HasSnapshot(DirectPublication? publication) =>
        publication?.Snapshot is { Schema: 1 } snapshot &&
        snapshot.Integrity == SnapshotIntegrity(publication, snapshot.PrivacyFallback);

    private string SnapshotIntegrity(DirectPublication publication, DirectPublishedBlock[] fallback) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { appId, scope, Publication = publication with { Snapshot = null }, Fallback = fallback }, Json)));

    private DirectShellPlan BuildReplay(DirectShellDocument state, DirectPublication source)
    {
        var fallback = source.Snapshot!.PrivacyFallback;
        if (source.Operation == Guid.Empty || source.ListId == Guid.Empty || string.IsNullOrWhiteSpace(source.Revision) ||
            source.Outcome is not (DirectShellOutcome.Normal or DirectShellOutcome.Alternative) ||
            source.Effective is not [{ Category: null }, ..] || fallback is not [{ Category: null }] ||
            source.Outcome == DirectShellOutcome.Alternative && source.Effective.Length != 1)
            throw new InvalidDataException("Invalid publication snapshot.");

        var launches = new Dictionary<string, DirectLaunch>(StringComparer.Ordinal);
        var removalIds = new Dictionary<string, string>(StringComparer.Ordinal);
        var matches = new Dictionary<string, JumpDestinationMatch>(StringComparer.Ordinal);
        var excluded = state.Excluded.Concat(source.ExcludedIds).ToHashSet(StringComparer.Ordinal);
        foreach (var block in source.Effective.Concat(fallback))
        {
            foreach (var entry in block.Entries.OfType<DirectPublishedEntry>())
            {
                if (!string.Equals(entry.ApplicationPath, executable, StringComparison.OrdinalIgnoreCase) ||
                    string.IsNullOrWhiteSpace(entry.IconPath) || string.IsNullOrWhiteSpace(entry.Title) ||
                    string.IsNullOrWhiteSpace(entry.Arguments))
                    throw new InvalidDataException("Invalid saved shell link.");

                if (TryReadLink(entry.Arguments, out Guid id))
                {
                    if (!state.Launches.TryGetValue(entry.Arguments, out var launch) || launch is null ||
                        !entry.Arguments.EndsWith(launch.Token(), StringComparison.Ordinal))
                        throw new InvalidDataException("Missing saved launch information.");
                    launches[entry.Arguments] = launch;
                    if (entry.Key is { } key)
                    {
                        if (key != DirectShellProjection.MatchKey(entry.Arguments))
                            throw new InvalidDataException("Invalid saved removal key.");
                        removalIds[key] = id.ToString("N");
                        matches[key] = new(key, entry.Arguments, entry.ApplicationPath);
                    }
                }
                else if (entry.Key is not null || !Accepts(entry.Arguments))
                    throw new InvalidDataException("Invalid saved command.");
            }
        }

        // Retain earlier destination identities so a Windows removal can be matched across edits.
        foreach (var arguments in state.Launches.Keys.Concat(state.Uncertain?.Keys.AsEnumerable() ?? []))
        {
            if (!TryReadLink(arguments, out Guid id)) continue;
            string key = DirectShellProjection.MatchKey(arguments);
            removalIds.TryAdd(key, id.ToString("N"));
            matches.TryAdd(key, new(key, arguments, executable));
        }

        var categories = source.Effective.Skip(1).Select(block => new JumpCategoryDefinition
        {
            Name = block.Category ?? throw new InvalidDataException("Missing category name."),
            Destinations = block.Entries.Select(entry =>
            {
                if (entry?.Key is not { } key || !removalIds.ContainsKey(key))
                    throw new InvalidDataException("Missing destination identity.");
                return new JumpDestinationDefinition { Key = key, Link = entry.ToTask() };
            }).Where(dest => !excluded.Contains(removalIds[dest.Key])).ToArray()
        }).Where(category => category.Destinations.Count > 0).ToArray();
        var active = categories.SelectMany(category => category.Destinations).Select(dest => dest.Key).ToHashSet();
        if (state.Measurement is { } measuring)
            foreach (var match in MeasurementMatches(measuring))
                matches.Add(match.Key, match);
        var tracking = new JumpRemovedDestinationTracking
        {
            ExcludedDestinationKeys = removalIds.Where(pair => excluded.Contains(pair.Value)).Select(pair => pair.Key)
                .Concat(state.Measurement?.ExcludedMeasurementKeys ?? []).ToArray(),
            MatchOnly = matches.Values.Where(match => !active.Contains(match.Key)).ToArray()
        };
        static JumpListEntry Entry(DirectPublishedEntry? entry) => entry is null ? JumpListEntry.Separator() :
            entry.Key is { } key ? JumpListEntry.ForKeyedTask(key, entry.ToTask()) : JumpListEntry.ForTask(entry.ToTask());

        if (source.Effective[0].Entries.OfType<DirectPublishedEntry>().Any(entry =>
            entry.Key is null && TryReadLink(entry.Arguments, out Guid id) && excluded.Contains(id.ToString("N"))))
            throw new InvalidDataException("An excluded historical destination is now an unkeyed task.");

        var normal = JumpListDefinition.FromEntriesWithCategories(appId,
            source.Effective[0].Entries.Select(Entry), categories, tracking);
        var alternative = JumpListDefinition.FromEntries(appId, fallback[0].Entries.Select(Entry));
        if (source.Outcome == DirectShellOutcome.Alternative)
            normal = normal.WithTaskEntryExclusion(true);
        else if (categories.Length > 0)
            normal = normal.WithPrivacyFallbackEntries(alternative.Entries);

        if (JumpListValidator.Validate(normal).Count != 0)
            throw new InvalidDataException("Invalid saved jump list.");
        return new(source.ListId, source.Revision, normal, alternative, launches, removalIds, new Dictionary<string,
            (string Target, string? ShellName, ItemIcon? CustomIcon, string? AppsFolderAumid)>(), Replay: true);
    }

    internal DirectShellOutcome Navigate(bool next) => Execute((state, saved) =>
    {
        if (state.Journal is not null) return DirectShellOutcome.Unknown;
        var lists = saved.Settings.JumpLists;
        if (lists.Length == 1 || state.Success is null) return DirectShellOutcome.Skipped;
        int current = lists.IndexOf(lists.FirstOrDefault(list => list.Id == state.Success.ListId)!);
        if (current < 0) return DirectShellOutcome.Rejected;
        int target = (current + (next ? 1 : lists.Length - 1)) % lists.Length;
        return ApplyLocked(state, saved, lists[target].Id, false, false);
    });

    internal DirectShellOutcome AfterSave(DirectSettingsSnapshot previous, DirectSettingsResult result) =>
        Execute((state, saved) =>
        {
            if (state.Journal is not null) return DirectShellOutcome.Unknown;
            if (result.Status != DirectSettingsStatus.Saved || result.Snapshot?.Revision != saved.Revision ||
                !saved.Settings.AutoShellSync ||
                state.Success is null || state.AutoRevision == saved.Revision)
                return DirectShellOutcome.Skipped;

            Guid id = state.Success.ListId;
            var before = previous.Settings.JumpLists.FirstOrDefault(list => list.Id == id);
            var after = saved.Settings.JumpLists.FirstOrDefault(list => list.Id == id);
            if (before is null || after is null || SameProjection(previous, saved, id, state.Excluded))
                return DirectShellOutcome.Skipped;
            return ApplyLocked(state, saved, id, false, true);
        });

    private bool SameProjection(DirectSettingsSnapshot previous, DirectSettingsSnapshot current, Guid id,
        IReadOnlySet<string> excluded)
    {
        var before = DirectShellProjection.Describe(
            DirectShellProjection.Build(previous with { Revision = current.Revision }, id, appId, executable, scope, excluded).Normal);
        var after = DirectShellProjection.Describe(
            DirectShellProjection.Build(current, id, appId, executable, scope, excluded).Normal);
        return before.SequenceEqual(after, EqualityComparer<DirectPublishedBlock>.Create((left, right) =>
            left?.Category == right?.Category && left!.Entries.SequenceEqual(right!.Entries)));
    }

    internal DirectShellOutcome Delete(Guid listId, string expectedRevision, bool? expectedActive = null) => Execute(state =>
    {
        if (state.Journal is not null) return DirectShellOutcome.Unknown;
        if (state.Measurement is not null && state.Success?.ListId == listId) return DirectShellOutcome.Busy;
        var loaded = store.Load();
        if (loaded.Status != DirectSettingsStatus.Loaded) return DirectShellOutcome.Rejected;
        var saved = loaded.Snapshot!;
        var lists = saved.Settings.JumpLists;
        if (lists.Length <= 1 || saved.Revision != expectedRevision)
            return DirectShellOutcome.Rejected;
        int current = lists.IndexOf(lists.FirstOrDefault(list => list.Id == listId)!);
        if (current < 0) return DirectShellOutcome.Rejected;
        bool active = state.Success?.ListId == listId;
        if (expectedActive is { } confirmedActive && active != confirmedActive)
            return DirectShellOutcome.Rejected;
        if (active)
        {
            var switched = ApplyLocked(state, saved, lists[(current + 1) % lists.Length].Id, false, false);
            if (switched is not (DirectShellOutcome.Normal or DirectShellOutcome.Alternative)) return switched;
        }
        return store.Save(saved.Settings.RemoveAfterShellEligibilityConfirmed(listId), expectedRevision).Status
            == DirectSettingsStatus.Saved ? DirectShellOutcome.Deleted : DirectShellOutcome.StateSaveFailed;
    }, "list deletion", allowMeasurement: true);

    internal (DirectPublication? LastSuccess, bool RecoveryRequired, DirectShellOutcome LastOutcome) ReadStatus()
    {
        var state = Read();
        return (state.Success, state.Journal is not null, state.Last);
    }

    internal Item? Resolve(string arguments)
    {
        if (!TryReadLink(arguments, out Guid id)) return null;
        try
        {
            var state = Read();
            if (!state.Launches.TryGetValue(arguments, out var launch) || launch is null ||
                !arguments.EndsWith(launch.Token(), StringComparison.Ordinal)) return null;

            // Older launch records omitted the name. Recover it only from the exact published link.
            if (launch.Name is null)
            {
                var entry = state.Success?.Effective.SelectMany(block => block.Entries)
                    .FirstOrDefault(entry => entry?.Arguments == arguments);
                if (entry is null) return null;
                launch = launch with { Name = entry.Title };
            }
            return launch.ToItem(id);
        }
        catch (Exception ex) when (IsStorageFailure(ex)) { return null; }
    }

    internal bool Accepts(string arguments) => arguments == "--activate" ||
        arguments == $"{DirectShellProjection.Previous} {scope}" ||
        arguments == $"{DirectShellProjection.Next} {scope}" || TryReadLink(arguments, out _) ||
        TryReadMeasurement(arguments, out _, out _);

    internal DirectShellOutcome Dispatch(string arguments, Action<Item> start, Guid requestId = default,
        Action<string>? reportLaunchError = null)
    {
        if (TryReadMeasurement(arguments, out var session, out var number))
            return HandleMeasurement(session, number, requestId);
        if (arguments == $"{DirectShellProjection.Previous} {scope}") return Navigate(false);
        if (arguments == $"{DirectShellProjection.Next} {scope}") return Navigate(true);
        if (Resolve(arguments) is not { } item)
        {
            DirectLaunchFeedback.Report(reportLaunchError, DirectLaunchFeedback.Unresolved);
            return DirectShellOutcome.Rejected;
        }
        return DirectLaunchFeedback.TryStart(item, start, reportLaunchError)
            ? DirectShellOutcome.Launched : DirectShellOutcome.Unknown;
    }

    private bool TryReadLink(string arguments, out Guid id)
    {
        id = default;
        string[] parts = arguments.Split(' ');
        return parts is [DirectShellProjection.RunVerb, var linkScope, var key, var token] &&
            linkScope == scope && Guid.TryParseExact(key, "N", out id) && id != Guid.Empty &&
            token.Length == 64 && token.All(Uri.IsHexDigit);
    }

    private DirectShellOutcome Execute(Func<DirectShellDocument, DirectSettingsSnapshot, DirectShellOutcome> action,
        string context = "") => Execute(state =>
        {
            var saved = store.Load();
            return saved.Status == DirectSettingsStatus.Loaded
                ? action(state, saved.Snapshot!) : DirectShellOutcome.Rejected;
        }, context);

    private DirectShellOutcome Execute(Func<DirectShellDocument, DirectShellOutcome> action, string context,
        bool allowMeasurement = false)
    {
        Log($"requested {context}");
        try
        {
            var outcome = gate(() =>
            {
                var state = Read();
                return !allowMeasurement && state.Measurement is not null ? DirectShellOutcome.Busy : action(state);
            });
            Log($"request completed result={outcome}");
            return outcome;
        }
        catch (ShellRefusedException)
        {
            Log("gate refused");
            return DirectShellOutcome.Busy;
        }
        catch (Exception ex) when (IsStorageFailure(ex))
        {
            Log("state unavailable");
            return DirectShellOutcome.PreparationFailed;
        }
    }

    private DirectShellOutcome ApplyLocked(DirectShellDocument state, DirectSettingsSnapshot? saved,
        Guid listId, bool recover, bool auto, Guid? operationId = null, DirectPublication? replay = null,
        SlotMeasurementSession? measurement = null)
    {
        if (state.Journal is not null && !recover) return DirectShellOutcome.Unknown;
        if (stopping.IsCancellationRequested)
            return operationId is null ? DirectShellOutcome.Unchanged : DirectShellOutcome.RemovalPending;
        var operation = operationId ?? measurement?.Id ?? Guid.NewGuid();
        string context = $"operation={operation:N} list={listId:N} revision={replay?.Revision ?? saved!.Revision}";
        DirectShellPlan plan;
        try
        {
            var history = state.Launches.Keys.Concat(state.Journal?.Launches.Keys.AsEnumerable() ?? [])
                .Concat(state.Uncertain?.Keys.AsEnumerable() ?? [])
                .Distinct(StringComparer.Ordinal);
            plan = replay is null
                ? DirectShellProjection.Build(saved!, listId, appId, executable, scope, state.Excluded, history)
                : BuildReplay(state, replay);
            var errors = JumpListValidator.Validate(plan.Normal);
            if (errors.Count > 0)
            {
                Log($"validation rejected {context} code={errors[0].Code}");
                return DirectShellOutcome.Rejected;
            }
        }
        catch (InvalidDataException)
        {
            Log($"validation rejected {context}");
            return DirectShellOutcome.Rejected;
        }

        var retained = new Dictionary<string, DirectLaunch>(plan.Launches, StringComparer.Ordinal);
        if (state.Journal is { } pending)
            foreach (var link in pending.Launches) retained.TryAdd(link.Key, link.Value);

        var prepared = state with
        {
            Journal = new(operation, listId, plan.Revision, retained,
                DirectShellProjection.Describe(plan.Normal), DirectShellProjection.Describe(plan.Alternative)),
            AutoRevision = auto ? plan.Revision : state.AutoRevision,
            Last = DirectShellOutcome.Unknown
        };
        try { Write(prepared); }
        catch (Exception ex) when (IsStorageFailure(ex))
        {
            Log($"journal save failed {context}");
            return DirectShellOutcome.PreparationFailed;
        }

        Log($"{(simulated ? "simulated" : "real")} publisher invoked {context}");
        DirectShellReceipt receipt;
        bool candidateSaveFailed = false;
        try
        {
            receipt = publish(plan, candidate =>
            {
                var recorded = prepared with
                {
                    Journal = prepared.Journal! with
                    {
                        Requested = DirectShellProjection.Describe(candidate.Normal),
                        Alternative = DirectShellProjection.Describe(candidate.Alternative)
                    }
                };
                try { Write(recorded); }
                catch (Exception ex) when (IsStorageFailure(ex))
                {
                    candidateSaveFailed = true;
                    throw;
                }
                prepared = recorded;
                plan = candidate;
            }, stopping.Token);
        }
        catch (Exception)
        {
            Log($"publisher result unknown {context}");
            return DirectShellOutcome.Unknown;
        }

        var outcome = receipt.Outcome;
        if (outcome is DirectShellOutcome.Normal or DirectShellOutcome.Alternative)
        {
            bool replayTasks = plan.Normal.ApplyTaskEntryExclusion;
            var expected = outcome == DirectShellOutcome.Normal || replayTasks
                ? prepared.Journal!.Requested : prepared.Journal!.Alternative;
            if (candidateSaveFailed || receipt.Effective is not { } effective || !DirectShellProjection.MatchesEffective(expected, effective,
                    plan.Normal.RemovedDestinationTracking!,
                    allowExcludedTasks: plan.Replay && outcome == DirectShellOutcome.Alternative))
                return DirectShellOutcome.Unknown;

            var preserved = new Dictionary<string, DirectLaunch>(state.Launches, StringComparer.Ordinal);
            foreach (var argument in effective.SelectMany(block => block.Entries).Select(entry => entry?.Arguments))
                if (argument is not null && plan.Launches.TryGetValue(argument, out var link)) preserved[argument] = link;
            // Preserve possible aliases for matching, without treating an
            // unresolved publication as authorization to launch its links.
            var uncertain = state.Uncertain ?? new(StringComparer.Ordinal);
            if (state.Journal is { } prior)
                foreach (var link in prior.Launches)
                    if (!preserved.ContainsKey(link.Key)) uncertain.TryAdd(link.Key, link.Value);
            var success = new DirectPublication(operation, listId, plan.Revision, DateTimeOffset.UtcNow,
                outcome, effective, [.. prepared.Excluded], receipt.BeginListSlots,
                ReplayExact: replay is null ? null : outcome == replay.Outcome &&
                    DirectShellProjection.SameBlocks(replay.Effective, effective));
            // Only retain an unused fallback for category replay. Its launch descriptors are
            // already associated with the normal effective Tasks and destinations.
            var fallback = outcome == DirectShellOutcome.Alternative
                ? effective : prepared.Journal!.Alternative;
            success = success with { Snapshot = new(1, fallback, SnapshotIntegrity(success, fallback)) };
            prepared = prepared with
            {
                Success = success,
                Launches = preserved,
                Uncertain = uncertain,
                Journal = null
            };
            if (measurement is not null)
                prepared = CompleteMeasurement(prepared, measurement, replay!, success);
        }
        else if (outcome == DirectShellOutcome.RemovalPending)
        {
            var removals = receipt.Removed?.Where(item => item.Kind == RemovedDestinationKind.Matched && !item.AlreadyExcluded).ToArray();
            var measurementKeys = measurement is null ? [] : MeasurementMatches(measurement).Select(match => match.Key).ToHashSet();
            if (removals is not { Length: > 0 } ||
                receipt.Removed!.Any(item => item.Kind is RemovedDestinationKind.Unreadable or RemovedDestinationKind.Ambiguous) ||
                removals.Any(item => item.Confidence != MatchConfidence.Exact ||
                    item.Key is null || !plan.RemovalIds.ContainsKey(item.Key) && !measurementKeys.Contains(item.Key)))
            {
                outcome = DirectShellOutcome.RemovalUnverified;
                prepared = prepared with { Journal = state.Journal };
            }
            else
            {
                var excluded = new HashSet<string>(state.Excluded, StringComparer.Ordinal);
                excluded.UnionWith(removals.Where(item => plan.RemovalIds.ContainsKey(item.Key!))
                    .Select(item => plan.RemovalIds[item.Key!]));
                var measurementExcluded = (state.Measurement?.ExcludedMeasurementKeys ?? []).ToHashSet(StringComparer.Ordinal);
                int priorCount = measurementExcluded.Count;
                measurementExcluded.UnionWith(removals.Select(item => item.Key!).Where(measurementKeys.Contains));
                if (excluded.Count == state.Excluded.Count && measurementExcluded.Count == priorCount)
                    outcome = DirectShellOutcome.RemovalUnverified;
                prepared = prepared with { Journal = state.Journal, Excluded = excluded };
                if (measurementExcluded.Count != priorCount && prepared.Measurement is { } restart)
                {
                    measurement = measurement! with { Confirmed = false, ExcludedMeasurementKeys = [.. measurementExcluded] };
                    prepared = prepared with { Measurement = restart with
                    {
                        Confirmed = false, ExcludedMeasurementKeys = [.. measurementExcluded]
                    } };
                }
            }
        }
        else if (outcome is DirectShellOutcome.Unchanged or DirectShellOutcome.Skipped)
        {
            if (candidateSaveFailed) outcome = DirectShellOutcome.StateSaveFailed;
            prepared = prepared with { Journal = state.Journal };
        }
        else
        {
            outcome = DirectShellOutcome.Unknown;
        }

        Log($"{(simulated ? "simulated" : "real")} publisher result={outcome} {context} phase={receipt.ShellPhase} slots={receipt.BeginListSlots}");
        try { Write(prepared with { Last = outcome }); }
        catch (Exception ex) when (IsStorageFailure(ex))
        {
            Log($"result persistence failed {context}");
            return DirectShellOutcome.StateSaveFailed;
        }
        if (outcome == DirectShellOutcome.RemovalPending && operationId is null && !stopping.IsCancellationRequested)
        {
            if (replay is not null)
                return ApplyLocked(prepared, null, listId, recover, auto, operation, replay, measurement);
            var current = store.Load();
            if (current.Status == DirectSettingsStatus.Loaded && current.Snapshot!.Revision == saved!.Revision)
                return ApplyLocked(prepared, saved, listId, recover, auto, operation);
        }
        return outcome;
    }

    private DirectShellDocument Read()
    {
        try
        {
            if ((File.GetAttributes(stateFile) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Unexpected state file link.");
            using var input = new FileStream(stateFile, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var state = JsonSerializer.Deserialize<DirectShellDocument>(input, Json);
            if (state is not { Version: 1 } || state.Scope != scope || state.AppId != appId ||
                state.Launches is null || state.Excluded is null || !Enum.IsDefined(state.Last) ||
                state.Launches.Keys.Any(key => !TryReadLink(key, out _)) ||
                state.Uncertain?.Keys.Any(key => !TryReadLink(key, out _)) == true ||
                state.Journal is { } pending && (pending.Operation == Guid.Empty || pending.Launches is null ||
                    pending.Launches.Keys.Any(key => !TryReadLink(key, out _))) ||
                state.Measurement is { } measurement && !ValidMeasurement(measurement))
                throw new InvalidDataException("発行状態ファイルが不正です。");
            return state;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new(1, scope, appId, new(StringComparer.Ordinal), new(StringComparer.Ordinal));
        }
    }

    private void Write(DirectShellDocument state)
    {
        var directory = Path.GetDirectoryName(stateFile)!;
        Directory.CreateDirectory(directory);
        string temp = Path.Combine(directory, $".direct-shell-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(output, state, Json);
                output.Flush(flushToDisk: true);
            }
            File.Move(temp, stateFile, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static bool IsStorageFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException;

    private void Log(string message)
    {
        try { log?.Invoke(message); }
        catch (Exception ex) when (IsStorageFailure(ex)) { }
    }
}
