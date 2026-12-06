using ShellInterop.Core.JumpLists;
#if LAUNCHER_GENERAL
using ShellInterop.Core;
#endif
using System.Text.Json;
#if LAUNCHER_GENERAL
using DeleteConfirmation = Launcher.AvaloniaApp.GeneralDeleteConfirmation;
#endif
namespace Launcher.AvaloniaApp;
internal sealed class ShellSession
{
    private static readonly SemaphoreSlim OperationLock = new(1, 1);
#if LAUNCHER_GENERAL
    private readonly GeneralShellState state;
    private readonly SettingsStore settings;
    private readonly Func<string?> readAppId;
    private readonly Action requireUser;
    private readonly Func<IJumpListPublisher> factory;

    internal ShellSession() : this(SettingsStore.DefaultPath,
        () => Program.IdentityOk ? ProcessAppIdentity.TryGet() : null,
        () =>
        {
            if (!GeneralShellSetup.IsGeneralUser())
                throw new ShellRefusedException(ShellRefusal.OperationNotPermitted);
        },
        () => new JumpListPublisher(new() { AppIdFilter = GeneralShellSetup.MatchesAppId })) { }

    internal ShellSession(string settingsPath, Func<string?> readAppId, Action requireUser,
        Func<IJumpListPublisher> factory)
    {
        state = new(settingsPath);
        settings = new(settingsPath);
        this.readAppId = readAppId;
        this.requireUser = requireUser;
        this.factory = factory;
    }
#endif

    internal void CheckConditions(bool delete = false)
    {
        if (!OperationLock.Wait(0)) throw new ShellRefusedException(ShellRefusal.ExistingOperationPending);
        try { RequireConditions(preview: true, null, delete, confirmed: false, settingsValid: true); }
        finally { OperationLock.Release(); }
    }

    private void RequireConditions(bool preview, JumpListDefinition? definition, bool delete, bool confirmed, bool settingsValid)
    {
#if LAUNCHER_GENERAL
        state.WithUserMutex(() => InspectGeneral(delete));
#else
        throw new ShellRefusedException(ShellRefusal.OperationNotPermitted);
#endif
    }

#if LAUNCHER_GENERAL
    internal DirectShellService CreateDirectService(string scope, Action<string>? log = null)
    {
        var directory = settings.DirectoryPath;
        return new DirectShellService(new(Path.Combine(directory, DirectJumpListStore.FileName)),
            Path.Combine(directory, "shell", "direct-publication.json"), ShellProfile.AppId,
            Environment.ProcessPath ?? "", scope, (plan, record, cancellation) => PublishDirect(plan, record, cancellation, Path.Combine(directory, "DirectIconCache"), RequireGeneralContext, log),
            WithDirectOperation,
            log, simulated: false);
    }

    private DirectShellOutcome WithDirectOperation(Func<DirectShellOutcome> action)
    {
        if (!OperationLock.Wait(0)) throw new ShellRefusedException(ShellRefusal.ExistingOperationPending);
        try
        {
            return state.WithUserMutex(() =>
            {
                state.RequireNoPendingOperation();
                RequireGeneralContext();
                return action();
            });
        }
        finally { OperationLock.Release(); }
    }

    internal GeneralDeleteConfirmation PrepareDelete()
    {
        if (!OperationLock.Wait(0)) throw new ShellRefusedException(ShellRefusal.ExistingOperationPending);
        try
        {
            return state.WithUserMutex(() =>
            {
                var publication = InspectGeneral(delete: true);
                return new GeneralDeleteConfirmation(Environment.ProcessPath ?? "", publication);
            });
        }
        finally { OperationLock.Release(); }
    }

    private Guid InspectGeneral(bool delete, string? revision = null)
    {
        state.RequireNoPendingOperation();
        RequireGeneralContext();
        try
        {
            var saved = settings.LoadExisting();
            var ids = saved.Groups.SelectMany(group => group.Items.Select(item => item.Id)).ToArray();
            if (ids.Distinct().Count() != ids.Length)
                throw new ShellRefusedException(ShellRefusal.InvalidConfiguration);
            if (revision is not null) settings.RequireRevision(revision);
        }
        catch (Exception ex) when (GeneralShellSetup.IsReadFailure(ex))
        { throw new ShellRefusedException(ShellRefusal.InvalidConfiguration); }

        return delete ? state.RequirePublication() : Guid.Empty;
    }

    private void RequireGeneralContext()
    {
        requireUser();
        if (!GeneralShellSetup.MatchesAppId(readAppId()))
            throw new ShellRefusedException(ShellRefusal.AppIdentityMismatch);
    }

    private async Task<JumpListApplyResult> ExecuteGeneralOperationAsync(JumpListDefinition? definition,
        bool delete, bool confirmed, bool settingsValid, string? revision, GeneralDeleteConfirmation? confirmation, JumpListPlanner? planner)
    {
        if (delete && (!confirmed || confirmation is null))
            throw new ShellRefusedException(ShellRefusal.DeleteNotConfirmed);
        if (!delete)
        {
            if (!GeneralShellSetup.MatchesAppId(definition?.AppUserModelId))
                throw new ShellRefusedException(ShellRefusal.AppIdentityMismatch);
            if (!settingsValid || JumpListValidator.Validate(definition!).Count != 0)
                throw new ShellRefusedException(ShellRefusal.InvalidConfiguration);
        }

        var id = Guid.NewGuid();
        using var journal = state.WithUserMutex(() =>
        {
            var publication = InspectGeneral(delete, revision);
            if (delete && confirmation!.PublicationId != publication)
                throw new ShellRefusedException(ShellRefusal.DeleteNotConfirmed);
            if (!delete && !LinksMatchExecutable(definition!, Environment.ProcessPath))
                throw new ShellRefusedException(ShellRefusal.AppIdentityMismatch);
            return state.Begin(id, delete);
        });

        var (result, _) = await PublishGeneralAsync(definition, delete, RequireGeneralContext, id, planner,
            () => state.Complete(journal, id, delete, applied: false));
        if (IsConfirmedUnchanged(result, delete))
            state.Complete(journal, id, delete, applied: false);
        else
        {
            RequireGeneralContext();
            if (result.Succeeded && result.ShellState == JumpListShellState.Applied)
                state.Complete(journal, id, delete, applied: true);
        }
        return result;
    }

#endif


#if LAUNCHER_GENERAL
    private DirectShellReceipt PublishDirect(DirectShellPlan plan, Action<DirectShellPlan> recordCandidate,
        CancellationToken cancellation, string iconDirectory, Action requireContext, Action<string>? log)
    {
        if (plan.Normal.AppUserModelId != ShellProfile.AppId ||
            !LinksMatchExecutable(plan.Normal, Environment.ProcessPath))
            return new(DirectShellOutcome.Skipped);

        var decorated = plan;
        if (!plan.Replay)
        {
            var definition = ShellUpdates.WithItemIcons(plan.Normal, plan.Icons, iconDirectory);
            decorated = plan with
            {
                Normal = definition,
                Alternative = JumpListDefinition.FromEntries(definition.AppUserModelId, definition.PrivacyFallbackEntries!)
            };
        }
        requireContext();
        if (cancellation.IsCancellationRequested) return new(DirectShellOutcome.Unchanged);
        using var publisher = factory();
        try
        {
            log?.Invoke("Shell Apply started.");
            return ApplyDirect(publisher, decorated, recordCandidate, cancellation, log);
        }
        finally
        {
            var shutdown = publisher.ShutdownAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            if (!shutdown.Completed || shutdown.TimedOut || shutdown.DiscardedPendingRequests != 0 ||
                publisher.State != JumpListPublisherState.Stopped)
                throw new ShellRefusedException(ShellRefusal.StateUnknown);
        }
    }

    internal static DirectShellReceipt ApplyDirect(IJumpListPublisher publisher, DirectShellPlan candidate,
        Action<DirectShellPlan> recordCandidate, CancellationToken cancellation, Action<string>? log = null)
    {
        var excluded = candidate.Normal.RemovedDestinationTracking!.ExcludedDestinationKeys.ToHashSet(StringComparer.Ordinal);
        DirectShellPlan? adopted = null;
        var result = publisher.ApplyPlannedAsync(candidate.Normal, context =>
        {
            // A new removal stops the library before this callback. The candidate
            // already represents the persisted exclusions for this revision.
            if (cancellation.IsCancellationRequested || !excluded.SetEquals(context.ExcludedDestinationKeys) ||
                context.RemovedDestinations.Any(item => item.Kind == RemovedDestinationKind.Matched && !item.AlreadyExcluded))
                return null;
            recordCandidate(candidate);
            log?.Invoke($"Direct Shell plan recorded phase={context.Phase} slots={context.BeginListSlots}");
            adopted = candidate;
            return candidate.Normal;
        }, cancellation).GetAwaiter().GetResult();

        var phase = result.FailurePhase.ToString();
        var slots = result.BeginListSlots;
        if (result.Status == JumpListApplyStatus.Success)
        {
            if (result.ShellState != JumpListShellState.Applied || result.CommittedTasks is not { } tasks || adopted is null)
                return new(DirectShellOutcome.Unknown, ShellPhase: phase, BeginListSlots: slots);

            var definition = result.EffectiveDisplayMode switch
            {
                JumpListDisplayMode.TasksFallback when adopted.Normal.Categories.Count > 0 => adopted.Alternative,
                JumpListDisplayMode.TasksOnly when adopted.Normal.Categories.Count == 0 => adopted.Normal,
                JumpListDisplayMode.CategoryAndTasks when adopted.Normal.Categories.Count > 0 => adopted.Normal,
                _ => null
            };
            if (definition is null)
                return new(DirectShellOutcome.Unknown, ShellPhase: phase, BeginListSlots: slots);

            bool alternative = result.EffectiveDisplayMode == JumpListDisplayMode.TasksFallback ||
                adopted.Normal.ApplyTaskEntryExclusion;
            var effective = DirectShellProjection.Describe(definition, tasks);
            if (!DirectShellProjection.MatchesEffective(DirectShellProjection.Describe(definition), effective,
                adopted.Normal.RemovedDestinationTracking!,
                allowExcludedTasks: adopted.Replay && alternative))
                return new(DirectShellOutcome.Unknown, ShellPhase: phase, BeginListSlots: slots);

            var outcome = alternative ? DirectShellOutcome.Alternative : DirectShellOutcome.Normal;
            return new(outcome, effective, ShellPhase: phase, BeginListSlots: slots);
        }
        if (result.CommittedTasks is not null)
            return new(DirectShellOutcome.Unknown, ShellPhase: phase, BeginListSlots: slots);
        if (IsPending(result) && result.FailurePhase == JumpListFailurePhase.None)
            return new(DirectShellOutcome.RemovalPending, Removed: result.RemovedDestinations.ToArray(),
                ShellPhase: phase, BeginListSlots: slots);
        return new(IsConfirmedUnchanged(result, false) ? DirectShellOutcome.Unchanged : DirectShellOutcome.Unknown,
            ShellPhase: phase, BeginListSlots: slots);
    }

    // ShellInterop reports these phases before mutation or after AbortList succeeds.
    private static bool IsConfirmedUnchanged(JumpListApplyResult result, bool delete) =>
        result.ShellState == JumpListShellState.Unchanged && (result.Status, result.FailurePhase) switch
        {
            (JumpListApplyStatus.ValidationFailed, JumpListFailurePhase.None or JumpListFailurePhase.ProcessAppIdCheck) => true,
            (JumpListApplyStatus.Cancelled or JumpListApplyStatus.PublisherDisposed, JumpListFailurePhase.None) => true,
            (JumpListApplyStatus.DeleteFailed, JumpListFailurePhase.CreateList) => delete,
            (JumpListApplyStatus.BeginFailed, JumpListFailurePhase.CreateList or JumpListFailurePhase.SetAppId or JumpListFailurePhase.BeginList) => !delete,
            (JumpListApplyStatus.PlanFailed, JumpListFailurePhase.PlanGeneration) => !delete,
            (JumpListApplyStatus.TaskCreationFailed, JumpListFailurePhase.CreateTask) => !delete,
            (JumpListApplyStatus.CategoryAppendFailed, JumpListFailurePhase.AppendCategory) => !delete,
            (JumpListApplyStatus.AddTasksFailed, JumpListFailurePhase.AddUserTasks) => !delete,
            (JumpListApplyStatus.RemovedDestinationUnidentifiable, JumpListFailurePhase.ReadRemoved) => !delete,
            (JumpListApplyStatus.RemovedDestinationsPending, JumpListFailurePhase.None) => !delete,
            (JumpListApplyStatus.UnknownState, JumpListFailurePhase.Unexpected) => !delete,
            _ => false
        };
#endif

#if LAUNCHER_GENERAL
    private async Task<(JumpListApplyResult, JumpListShutdownResult)> PublishGeneralAsync(
        JumpListDefinition? definition, bool delete, Action verifyTargets, Guid operationId, JumpListPlanner? planner,
        Action? completeUnsubmitted = null)
    {
        // Until a publisher is acquired there is no worker to stop.
        bool stopped = true;
        bool submitted = false;
        try
        {
            using var publisher = factory();
            stopped = false;
            JumpListApplyResult result;
            JumpListShutdownResult shutdown;
            try
            {
                verifyTargets();
                submitted = true;
                result = delete ? await publisher.DeleteListAsync(ShellProfile.AppId) : await ApplyDefinitionAsync(publisher, definition!, planner);
            }
            finally
            {
                shutdown = await publisher.ShutdownAsync(TimeSpan.FromSeconds(5));
                stopped = shutdown.Completed && !shutdown.TimedOut && shutdown.DiscardedPendingRequests == 0 &&
                    publisher.State == JumpListPublisherState.Stopped;
            }
            if (!stopped)
                throw new ShellRefusedException(ShellRefusal.StateUnknown);
            return (result, shutdown);
        }
        catch when (completeUnsubmitted is not null && !submitted && stopped)
        {
            completeUnsubmitted();
            throw;
        }
    }

#endif

#if LAUNCHER_GENERAL
    private static bool LinksMatchExecutable(JumpListDefinition definition, string? executable)
    {
        var links = definition.Tasks
            .Concat(definition.PrivacyFallbackEntries?.Select(entry => entry?.Task).OfType<JumpTaskDefinition>() ?? [])
            .Concat(definition.Categories.SelectMany(category =>
            category!.Destinations.Select(destination => destination.Link)
                .Concat(category.TasksFallback?.Select(entry => entry?.Task).OfType<JumpTaskDefinition>() ?? [])));
        return links.All(link => string.Equals(link!.ApplicationPath, executable, StringComparison.OrdinalIgnoreCase));
    }
#endif


    internal Task<JumpListApplyResult> ExecuteAsync(JumpListDefinition definition, bool settingsValid, string? revision = null, JumpListPlanner? planner = null) =>
        ExecuteCoreAsync(definition, delete: false, confirmed: false, settingsValid, revision, planner
#if LAUNCHER_GENERAL
            , null
#endif
        );
    internal Task<JumpListApplyResult> DeleteAsync(bool confirmed
#if LAUNCHER_GENERAL
        , DeleteConfirmation? confirmation = null
#endif
    ) => ExecuteCoreAsync(null, delete: true, confirmed, settingsValid: false, revision: null, planner: null
#if LAUNCHER_GENERAL
        , confirmation
#endif
    );

    private async Task<JumpListApplyResult> ExecuteCoreAsync(JumpListDefinition? definition, bool delete,
        bool confirmed, bool settingsValid, string? revision, JumpListPlanner? planner
#if LAUNCHER_GENERAL
        , DeleteConfirmation? confirmation
#endif
    )
    {
        if (!OperationLock.Wait(0)) throw new ShellRefusedException(ShellRefusal.ExistingOperationPending);
        try
        {
#if LAUNCHER_GENERAL
            return await ExecuteGeneralOperationAsync(definition, delete, confirmed, settingsValid, revision, confirmation, planner);
#else
            RequireConditions(preview: false, definition, delete, confirmed, settingsValid);
            throw new ShellRefusedException(ShellRefusal.OperationNotPermitted);
#endif
        }
        finally { OperationLock.Release(); }
    }


    private static Task<JumpListApplyResult> ApplyDefinitionAsync(IJumpListPublisher publisher,
        JumpListDefinition candidates, JumpListPlanner? planner) => planner is null
        ? publisher.ApplyAsync(candidates)
        : publisher.ApplyPlannedAsync(candidates, planner);

    internal static bool IsPending(JumpListApplyResult result) =>
        result.Status == JumpListApplyStatus.RemovedDestinationsPending &&
        result.ShellState == JumpListShellState.Unchanged;
}
