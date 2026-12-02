using ShellInterop.Core.JumpLists;
#if LAUNCHER_GENERAL && !LAUNCHER_GENERAL_SHELL_TEST
using ShellInterop.Core;
#endif
using System.Text.Json;
#if LAUNCHER_GENERAL_SHELL_TEST
using DeleteConfirmation = Launcher.AvaloniaApp.GeneralShellOwner;
#elif LAUNCHER_GENERAL
using DeleteConfirmation = Launcher.AvaloniaApp.GeneralDeleteConfirmation;
#endif
namespace Launcher.AvaloniaApp;
internal sealed class ShellSession
{
    private static readonly SemaphoreSlim OperationLock = new(1, 1);
#if LAUNCHER_DEVELOPMENT_VM
    private readonly string directoryPath;
    private readonly Action gate;
    private readonly Action readOnlyGate;
    private readonly Func<IJumpListPublisher> factory;
    internal ShellSession() : this(VmGate.DataDirectory,
        VmGate.Check,
        () => new JumpListPublisher(new() { AppIdFilter = id => id == ShellProfile.AppId }), VmGate.CheckReadOnly) { }
    internal ShellSession(string directoryPath, Action gate, Func<IJumpListPublisher> factory, Action? readOnlyGate = null)
    { this.directoryPath = directoryPath; this.gate = gate; this.factory = factory; this.readOnlyGate = readOnlyGate ?? gate; }
    private string Owner => Path.Combine(directoryPath, "owner.txt");
#elif LAUNCHER_GENERAL_SHELL_TEST
    private readonly GeneralShellHistory history;
    private readonly SettingsStore settings;
    private readonly string settingsPath;
    private readonly Func<GeneralShellSetup> inspectSetup;
    private readonly Action requireUser;
    private readonly Func<IJumpListPublisher> factory;
    internal ShellSession() : this(SettingsStore.DefaultPath, GeneralShellSetup.Inspect,
        () =>
        {
            if (!GeneralShellSetup.IsTestGuest())
                throw new ShellRefusedException(ShellRefusal.OperationNotPermitted);
        },
        () => new JumpListPublisher(new()
        {
            AppIdFilter = GeneralShellSetup.MatchesAppId,
#if LAUNCHER_GENERAL_SHELL_TEST_DELETE
            LogSink = new TestShellLog(),
#endif
        })) { }

    internal ShellSession(string settingsPath, Func<GeneralShellSetup> inspectSetup, Action requireUser,
        Func<IJumpListPublisher> factory)
    {
        history = new(GeneralFileLease.StateDirectory(settingsPath));
        settings = new(settingsPath);
        this.settingsPath = settingsPath;
        this.inspectSetup = inspectSetup;
        this.requireUser = requireUser;
        this.factory = factory;
    }
    private string Journal => history.Journal;
#elif LAUNCHER_GENERAL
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
#if LAUNCHER_DEVELOPMENT_VM
    private string Journal => Path.Combine(directoryPath, "shell-operation.json");
#endif

    internal void CheckConditions(bool delete = false)
    {
        if (!OperationLock.Wait(0)) throw new ShellRefusedException(ShellRefusal.ExistingOperationPending);
        try { RequireConditions(preview: true, null, delete, confirmed: false, settingsValid: true); }
        finally { OperationLock.Release(); }
    }

    private void RequireConditions(bool preview, JumpListDefinition? definition, bool delete, bool confirmed, bool settingsValid)
    {
#if LAUNCHER_DEVELOPMENT_VM
        if (JournalExists()) throw new ShellRefusedException(ShellRefusal.ExistingOperationPending);
        try { (preview ? readOnlyGate : gate)(); }
        catch (ShellRefusedException) { throw; }
        catch (Exception) { throw new ShellRefusedException(ShellRefusal.DevelopmentVmNotAuthorized); }

        if (delete && !preview && !confirmed) throw new ShellRefusedException(ShellRefusal.DeleteNotConfirmed);
        if (!delete && !preview)
        {
            if (!settingsValid) throw new ShellRefusedException(ShellRefusal.InvalidConfiguration);
            if (definition?.AppUserModelId != ShellProfile.AppId)
                throw new ShellRefusedException(ShellRefusal.AppIdentityMismatch);
            if (JumpListValidator.Validate(definition).Count != 0)
                throw new ShellRefusedException(ShellRefusal.InvalidConfiguration);
            if (!LinksMatchExecutable(definition!, Environment.ProcessPath))
                throw new ShellRefusedException(ShellRefusal.AppIdentityMismatch);
        }

        string owner;
        try { owner = File.ReadAllText(Owner); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { throw new ShellRefusedException(ShellRefusal.StateUnknown); }
        if (!Path.IsPathFullyQualified(Environment.ProcessPath ?? "") || owner != ShellProfile.AppId + "|" + Environment.ProcessPath)
            throw new ShellRefusedException(ShellRefusal.AppIdentityMismatch);
#elif LAUNCHER_GENERAL_SHELL_TEST
        _ = InspectGeneral(delete);
#elif LAUNCHER_GENERAL
        state.WithUserMutex(() => InspectGeneral(delete));
#else
        throw new ShellRefusedException(ShellRefusal.OperationNotPermitted);
#endif
    }

#if LAUNCHER_GENERAL_SHELL_TEST
    internal void CheckTestStartup()
    {
        requireUser();
        using var lease = new GeneralFileLease();
        GeneralFileLease.RequireNoDeployment(settingsPath);
        var binding = lease.InspectOperation(settingsPath);
        var setup = HoldGeneralTargets(lease);
        _ = CheckGeneralConditions(setup, binding, delete: false);
        VerifyGeneral(lease);
        if (!binding.Matches(lease.InspectOperation(settingsPath)))
            throw new ShellRefusedException(ShellRefusal.SetupMismatch);
    }

    internal DirectShellService CreateDirectService(string scope, Action<string>? log = null)
    {
        var directory = Path.GetDirectoryName(settingsPath)!;
        return new(new(Path.Combine(directory, DirectJumpListStore.FileName)),
            Path.Combine(directory, "shell", "direct-publication.json"), ShellProfile.AppId,
            Environment.ProcessPath ?? "", scope, (plan, record, cancellation) =>
            {
                // The service holds the verified operation lease for the full transaction.
                var verify = requireDirectContext ?? throw new ShellRefusedException(ShellRefusal.OperationNotPermitted);
                verify();
                var receipt = PublishDirect(plan, candidate =>
                {
                    verify();
                    record(candidate);
                }, cancellation, Path.Combine(directory, "DirectIconCache"), verify, log);
                verify();
                return receipt;
            }, WithTestDirectOperation, log, simulated: false);
    }

    private Action? requireDirectContext;

    private DirectShellOutcome WithTestDirectOperation(Func<DirectShellOutcome> action)
    {
        if (!OperationLock.Wait(0)) throw new ShellRefusedException(ShellRefusal.ExistingOperationPending);
        try
        {
            requireUser();
            using var lease = new GeneralFileLease();
            var binding = lease.AcquireOperation(settingsPath);
            GeneralFileLease.RequireNoDeployment(settingsPath);
            var setup = HoldGeneralTargets(lease);
            var owner = CheckGeneralConditions(setup, binding, delete: false);
            void VerifyTargets()
            {
                requireUser();
                GeneralFileLease.RequireNoDeployment(settingsPath);
                VerifyGeneral(lease);
                if (!setup.Matches(InspectSetup()) || owner != history.RequireOwner(setup, binding))
                    throw new ShellRefusedException(ShellRefusal.StateUnknown);
            }

            VerifyTargets();
            requireDirectContext = VerifyTargets;
            return action();
        }
        finally
        {
            requireDirectContext = null;
            OperationLock.Release();
        }
    }

    private (GeneralShellSetup Setup, GeneralShellOwner Owner) InspectGeneral(bool delete)
    {
        CheckDeleteMode(delete);
        requireUser();
        using var lease = new GeneralFileLease();
        var binding = lease.AcquireOperation(settingsPath);
        var setup = HoldGeneralTargets(lease);
        var owner = CheckGeneralConditions(setup, binding, delete);
        VerifyGeneral(lease);
#if LAUNCHER_GENERAL_SHELL_TEST_DELETE
        if (delete) TestShellLog.Record("DeleteEligible", new { AppId = ShellProfile.AppId });
#endif
        return (setup, owner);
    }

    internal GeneralShellOwner PrepareDelete()
    {
        if (!OperationLock.Wait(0)) throw new ShellRefusedException(ShellRefusal.ExistingOperationPending);
        try { return InspectGeneral(delete: true).Owner; }
        finally { OperationLock.Release(); }
    }

    private static void CheckDeleteMode(bool delete)
    {
#if LAUNCHER_GENERAL_SHELL_TEST && !LAUNCHER_GENERAL_SHELL_TEST_DELETE
        if (delete) throw new ShellRefusedException(ShellRefusal.OperationNotPermitted);
#endif
    }

    private GeneralShellSetup HoldGeneralTargets(GeneralFileLease lease)
    {
        if (JournalExists()) throw new ShellRefusedException(ShellRefusal.ExistingOperationPending);
        var setup = InspectSetup();
        try
        {
            if (!setup.Executable.Matches(lease.Hold(setup.Executable.Path)) ||
                !setup.Shortcut.Matches(lease.Hold(setup.Shortcut.Path)) ||
                !setup.SettingsDirectory.Matches(lease.Hold(Path.GetDirectoryName(settingsPath)!, directory: true)))
                throw new ShellRefusedException(ShellRefusal.SetupMismatch);
            lease.Hold(settingsPath);
            try { lease.Hold(history.Owner); }
            catch (Exception ex) when (GeneralShellSetup.IsReadFailure(ex))
            { throw new ShellRefusedException(ShellRefusal.SetupMismatch); }
        }
        catch (Exception ex) when (GeneralShellSetup.IsReadFailure(ex))
        { throw new ShellRefusedException(ShellRefusal.InvalidConfiguration); }
        return setup;
    }

    private static void VerifyGeneral(GeneralFileLease lease)
    {
        try { lease.Verify(); }
        catch (Exception ex) when (GeneralShellSetup.IsReadFailure(ex))
        { throw new ShellRefusedException(ShellRefusal.StateUnknown); }
    }

    private GeneralShellSetup InspectSetup()
    {
        GeneralShellSetup setup;
        try { setup = inspectSetup(); }
        catch (Exception ex) when (GeneralShellSetup.IsReadFailure(ex) || ex is System.Runtime.InteropServices.ExternalException)
        { throw new ShellRefusedException(ShellRefusal.StateUnknown); }
        if (!GeneralShellSetup.MatchesAppId(setup.AppId))
            throw new ShellRefusedException(ShellRefusal.AppIdentityMismatch);
        return setup;
    }

    private GeneralShellOwner CheckGeneralConditions(GeneralShellSetup setup, GeneralLockBinding binding, bool delete,
        JumpListDefinition? definition = null, bool settingsValid = true, string? revision = null)
    {
        if (JournalExists()) throw new ShellRefusedException(ShellRefusal.ExistingOperationPending);
        try
        {
            var saved = settings.LoadExisting();
            var ids = saved.Groups.SelectMany(group => group.Items.Select(item => item.Id)).ToArray();
            if ((!settingsValid && !delete) || ids.Distinct().Count() != ids.Length)
                throw new ShellRefusedException(ShellRefusal.InvalidConfiguration);
            if (revision is not null) settings.RequireRevision(revision);
        }
        catch (Exception ex) when (GeneralShellSetup.IsReadFailure(ex))
        { throw new ShellRefusedException(ShellRefusal.InvalidConfiguration); }

        if (definition is not null)
        {
            if (JumpListValidator.Validate(definition).Count != 0)
                throw new ShellRefusedException(ShellRefusal.InvalidConfiguration);
            if (!LinksMatchExecutable(definition, setup.Executable.Path))
                throw new ShellRefusedException(ShellRefusal.AppIdentityMismatch);
        }
        var owner = history.RequireOwner(setup, binding);
        if (delete && owner.SuccessfulUpdate is null)
            throw new ShellRefusedException(ShellRefusal.SuccessfulUpdateRequired);
        return owner;
    }

    private async Task<JumpListApplyResult> ExecuteGeneralOperationAsync(JumpListDefinition? definition,
        bool delete, bool confirmed, bool settingsValid, string? revision, DeleteConfirmation? confirmation, JumpListPlanner? planner)
    {
        CheckDeleteMode(delete);
        requireUser();
        if (delete && !confirmed) throw new ShellRefusedException(ShellRefusal.DeleteNotConfirmed);
        if (!delete && !GeneralShellSetup.MatchesAppId(definition?.AppUserModelId))
            throw new ShellRefusedException(ShellRefusal.AppIdentityMismatch);
        using var lease = new GeneralFileLease();
        var binding = lease.AcquireOperation(settingsPath);
        var setup = HoldGeneralTargets(lease);
        var owner = CheckGeneralConditions(setup, binding, delete, definition, settingsValid, revision);
        void VerifyTargets()
        {
            requireUser();
            VerifyGeneral(lease);
            if (!setup.Matches(InspectSetup()) || owner != history.RequireOwner(setup, binding))
                throw new ShellRefusedException(ShellRefusal.StateUnknown);
        }

        VerifyTargets();
        var operation = new GeneralShellOperation(Guid.NewGuid(), delete ? "delete" : "apply", setup);
#if LAUNCHER_GENERAL_SHELL_TEST_DELETE
        TestShellLog.Record("OperationStart", new { operation.Id, operation.Operation, setup.AppId, Confirmed = confirmed });
#endif
        using (var file = new FileStream(Journal, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
        {
            JsonSerializer.Serialize(file, operation);
            file.Flush(flushToDisk: true);
        }

        lease.Hold(Journal);
        history.RequireJournal(operation);
        VerifyTargets();

        var (result, shutdown) = await PublishGeneralAsync(definition, delete, VerifyTargets, operation.Id, planner);

        VerifyTargets();
        history.RequireJournal(operation);
        bool applied = result.Succeeded && result.ShellState == JumpListShellState.Applied;
        bool unchanged = !delete && IsPending(result);
        if (applied)
        {
            // Replacement needs delete sharing. Release only the owner, under the
            // operation lock, and compare its contents again before replacing it.
            var ownerFile = lease.Release(history.Owner);
            history.RecordCompletion(operation, setup, result, shutdown, JumpListPublisherState.Stopped, binding, owner, ownerFile);
#if LAUNCHER_GENERAL_SHELL_TEST_DELETE
            TestShellLog.Record("HistoryRecorded", new { operation.Id, SuccessfulUpdate = delete ? (Guid?)null : operation.Id });
#endif
        }
        if (applied || unchanged)
        {
            var journalFile = lease.Release(Journal);
            if (journalFile is null || !journalFile.Matches(GeneralShellSetup.ReadIdentity(Journal, directory: false)))
                throw new ShellRefusedException(ShellRefusal.StateUnknown);
            history.RequireJournal(operation);
            File.Delete(Journal);
#if LAUNCHER_GENERAL_SHELL_TEST_DELETE
            TestShellLog.Record("JournalRemoved", operation.Id);
#endif
        }
        // Keep the journal for investigation after any unsuccessful or unresolved attempt.
        return result;
    }

#elif LAUNCHER_GENERAL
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

#if LAUNCHER_DEVELOPMENT_VM
    internal DirectShellService CreateDirectService(DirectJumpListStore store, string scope, Action<string>? log = null) =>
        new(store, Path.Combine(directoryPath, "direct-publication.json"), ShellProfile.AppId,
            Environment.ProcessPath ?? "", scope,
            (plan, record, cancellation) => PublishDirect(plan, record, cancellation, Path.Combine(directoryPath, "DirectIconCache"), CheckDirectVm, log),
            action => WithDirectVmOperation(action), log, simulated: false);

    private DirectShellOutcome WithDirectVmOperation(Func<DirectShellOutcome> action)
    {
        if (!OperationLock.Wait(0)) throw new ShellRefusedException(ShellRefusal.ExistingOperationPending);
        try
        {
            VmGate.Armed = true;
            CheckDirectVm();
            return action();
        }
        finally
        {
            VmGate.Armed = false;
            OperationLock.Release();
        }
    }

    private void CheckDirectVm()
    {
        try
        {
            gate();
            if (!Path.IsPathFullyQualified(Environment.ProcessPath ?? "") ||
                File.ReadAllText(Owner) != ShellProfile.AppId + "|" + Environment.ProcessPath)
                throw new ShellRefusedException(ShellRefusal.AppIdentityMismatch);
        }
        catch (ShellRefusedException) { throw; }
        catch (Exception) { throw new ShellRefusedException(ShellRefusal.DevelopmentVmNotAuthorized); }
    }
#endif

#if LAUNCHER_DEVELOPMENT_VM || LAUNCHER_GENERAL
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
#if LAUNCHER_GENERAL_SHELL_TEST_DELETE
        TestShellLog.Record("JournalFlushed", operationId);
#endif
        // Until a publisher is acquired there is no worker to stop.
        bool stopped = true;
        bool submitted = false;
        try
        {
            using var publisher = factory();
            stopped = false;
#if LAUNCHER_GENERAL_SHELL_TEST_DELETE
            TestShellLog.Record("PublisherCreated", operationId);
#endif
            JumpListApplyResult result;
            JumpListShutdownResult shutdown;
            try
            {
                verifyTargets();
                submitted = true;
                result = delete ? await publisher.DeleteListAsync(ShellProfile.AppId) : await ApplyDefinitionAsync(publisher, definition!, planner);
#if LAUNCHER_GENERAL_SHELL_TEST_DELETE
                TestShellLog.Record("PublisherResult", result);
#endif
            }
            finally
            {
                shutdown = await publisher.ShutdownAsync(TimeSpan.FromSeconds(5));
#if LAUNCHER_GENERAL_SHELL_TEST_DELETE
                TestShellLog.Record("ShutdownResult", new { Result = shutdown, publisher.State });
#endif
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

#if LAUNCHER_GENERAL_SHELL_TEST_DELETE
    private sealed class TestShellLog : IJumpListLogSink
    {
        public void Write(JumpListLogEntry entry) => Record("ShellInterop", entry);

        internal static void Record(string stage, object data)
        {
            try { Console.WriteLine(JsonSerializer.Serialize(new { ProcessId = Environment.ProcessId, Stage = stage, Data = data })); }
            catch (IOException) { }
        }
    }
#endif
#endif

#if LAUNCHER_DEVELOPMENT_VM || LAUNCHER_GENERAL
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

#if LAUNCHER_DEVELOPMENT_VM || LAUNCHER_GENERAL_SHELL_TEST
    private bool JournalExists()
    {
        try { File.GetAttributes(Journal); return true; }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { throw new ShellRefusedException(ShellRefusal.StateUnknown); }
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
#if LAUNCHER_DEVELOPMENT_VM
            return await ExecuteApprovedAsync(definition, delete, planner);
#else
            throw new ShellRefusedException(ShellRefusal.OperationNotPermitted);
#endif
#endif
        }
        finally { OperationLock.Release(); }
    }

#if LAUNCHER_DEVELOPMENT_VM
    private async Task<JumpListApplyResult> ExecuteApprovedAsync(JumpListDefinition? definition, bool delete, JumpListPlanner? planner)
    {
        using (var file = new FileStream(Journal, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
        { JsonSerializer.Serialize(file, new { Operation = delete ? "delete" : "apply", AppId = ShellProfile.AppId, Executable = Environment.ProcessPath, StartedUtc = DateTimeOffset.UtcNow }); file.Flush(true); }
        IJumpListPublisher? publisher = null; JumpListApplyResult? result = null;
        var failures = new List<Exception>();
        try
        {
            publisher = factory();
            result = delete ? await publisher.DeleteListAsync(ShellProfile.AppId) : await ApplyDefinitionAsync(publisher, definition!, planner);
            File.WriteAllText(Path.Combine(directoryPath, "last-result.json"), JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { failures.Add(ex); }
        finally
        {
            if (publisher is not null)
            {
                try
                {
                    var stopped = await publisher.ShutdownAsync(TimeSpan.FromSeconds(5));
                    File.WriteAllText(Path.Combine(directoryPath, "shutdown.json"), JsonSerializer.Serialize(stopped));
                    if (!stopped.Completed || stopped.TimedOut) throw new InvalidOperationException("Publisher shutdown incomplete");
                }
                catch (Exception ex) { failures.Add(ex); }
                try { publisher.Dispose(); } catch (Exception ex) { failures.Add(ex); }
                try { if (publisher.State != JumpListPublisherState.Stopped) failures.Add(new InvalidOperationException("Publisher worker still running")); }
                catch (Exception ex) { failures.Add(ex); }
            }
        }
        if (failures.Count != 0)
        {
            try { File.WriteAllText(Path.Combine(directoryPath, "operation-errors.json"), JsonSerializer.Serialize(failures.Select(e => e.ToString()).ToArray())); }
            catch (Exception error) { failures.Add(error); }
            throw new AggregateException("Shell operation or cleanup failed; journal retained", failures);
        }
        // A successful AbortList gives Pending a known outcome, so the next Apply can pass the gate.
        // Keep the journal for any uncertain outcome or incomplete publisher shutdown.
        if ((result!.Succeeded && result.ShellState == JumpListShellState.Applied) ||
            (!delete && IsPending(result)))
            File.Delete(Journal);
        return result;
    }
#endif

    private static Task<JumpListApplyResult> ApplyDefinitionAsync(IJumpListPublisher publisher,
        JumpListDefinition candidates, JumpListPlanner? planner) => planner is null
        ? publisher.ApplyAsync(candidates)
        : publisher.ApplyPlannedAsync(candidates, planner);

    internal static bool IsPending(JumpListApplyResult result) =>
        result.Status == JumpListApplyStatus.RemovedDestinationsPending &&
        result.ShellState == JumpListShellState.Unchanged;
}
