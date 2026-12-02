using System.Diagnostics;
using System.Reflection;
using System.Security.Principal;
using Launcher.AvaloniaApp;
using ShellInterop.Core.JumpLists;
using System.Text.Json;

// RETIRED_PENDING_REMOVAL: DEC-003. See docs/DESIGN-DECISIONS.md. Do not extend or reactivate this component.
internal static class GeneralShellTestChecks
{
    internal static async Task ProbeOperationLock(string stateDirectory)
    {
        using var identity = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        string settingsPath = Path.Combine(stateDirectory, "settings.json");
        var session = new ShellSession(settingsPath,
            () => throw new Exception("contended lock reached setup inspection"), () => { },
            () => throw new Exception("contended lock reached publisher"));
        await Refused(() => session.ExecuteAsync(new(ShellProfile.AppId, []), true), ShellRefusal.ExistingOperationPending);
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            Sid = identity.User?.Value, process.SessionId, process.Id,
            Interactive = Environment.UserInteractive,
            LocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Result = ShellRefusal.ExistingOperationPending.ToString(),
            Journal = File.Exists(Path.Combine(stateDirectory, "shell", "shell-operation.json"))
        }));
    }

    internal static async Task Run(string settingsPath, GeneralShellSetup setup, string settings,
        GeneralShellOwner owner, GeneralLockBinding binding)
    {
        string directory = Path.Combine(Path.GetDirectoryName(settingsPath)!, "shell");
        string ownerPath = Path.Combine(directory, "owner.json");
        string lockPath = Path.Combine(directory, "operation.lock");
        var history = new GeneralShellHistory(directory);
        string originalOwner = JsonSerializer.Serialize(owner);
        var definition = new JumpListDefinition(ShellProfile.AppId, []);
        int factories = 0;
        var current = setup;
        var publisher = new FakePublisher();
        var session = new ShellSession(settingsPath, () => current, () => { }, () =>
        {
            Require(File.Exists(history.Journal), "publisher created before journal");
            factories++;
            return publisher;
        });
        File.WriteAllText(ownerPath, originalOwner);
#if LAUNCHER_GENERAL_SHELL_TEST
        session.CheckTestStartup();
        using (var active = new GeneralFileLease())
        {
            Require(active.AcquireOperation(settingsPath).Matches(binding), "incorrect lock identity");
            session.CheckTestStartup();
            var service = session.CreateDirectService("fixture");
            Require(service.Navigate(true) == DirectShellOutcome.Busy && factories == 0,
                "startup inspection bypassed the publication lock");
        }
        File.WriteAllText(ownerPath, JsonSerializer.Serialize(owner with { Version = 2, Lock = binding }));
        session.CheckTestStartup();
        File.WriteAllText(ownerPath, JsonSerializer.Serialize(owner with
        {
            Version = 2,
            Lock = binding with { File = binding.File with { FileIdLow = binding.File.FileIdLow ^ 1 } }
        }));
        await Refused(() => Task.Run(session.CheckTestStartup), ShellRefusal.SetupMismatch);
        File.WriteAllText(ownerPath, originalOwner);
        await CheckTestGuestBoundary(settingsPath, history.Journal, ownerPath, originalOwner, settings, definition);
        await CheckDirectTestPublication(settingsPath, setup);
#else
        var appData = Path.GetDirectoryName(Path.GetDirectoryName(settingsPath))!;
        string image = GeneralShellSetup.InstalledImage(appData);
        Require(GeneralShellSetup.PermitsGeneral("fixture-sid", true, 1, false, image, appData) &&
            GeneralShellSetup.PermitsGeneral("fixture-sid", true, 2, false, image, appData),
            "regular General unexpectedly uses a fixed session");
        foreach (var (interactive, sessionId, elevated, executable) in new (bool, int, bool?, string)[]
        {
            (false, 1, false, image), (true, 0, false, image), (true, 1, true, image),
            (true, 1, null, image), (true, 1, false, setup.Executable.Path)
        })
        {
            var denied = new ShellSession(settingsPath, () => throw new Exception("invalid environment reached setup"),
                () =>
                {
                    if (!GeneralShellSetup.PermitsGeneral("fixture-sid", interactive, sessionId, elevated, executable, appData))
                        throw new ShellRefusedException(ShellRefusal.OperationNotPermitted);
                }, () => throw new Exception("invalid environment reached publisher"));
            await Refused(() => denied.ExecuteAsync(definition, true), ShellRefusal.OperationNotPermitted);
        }
        // Use the same path and same bytes but a different file object.
        string backup = lockPath + ".original";
        File.Move(lockPath, backup);
        File.WriteAllBytes(lockPath, []);
        await Refused(() => session.ExecuteAsync(definition, true), ShellRefusal.SetupMismatch);
        File.Delete(lockPath);
        File.Move(backup, lockPath);

        // Hold the shared file from one logical session and contend from another.
        // This exercises the native file share check without the in-process semaphore.
        using (var firstSession = new GeneralFileLease())
        {
            Require(firstSession.AcquireOperation(settingsPath).Matches(binding), "incorrect lock binding");
            using var otherSession = new GeneralFileLease();
            await Refused(() => Task.FromResult(otherSession.AcquireOperation(settingsPath)), ShellRefusal.ExistingOperationPending);
            try { Directory.Move(directory, directory + ".moved"); throw new Exception("lock parent was renamed"); }
            catch (IOException) { }
        }

        var stale = new SettingsStore(settingsPath);
        var editor = new SettingsStore(settingsPath);
        var staleSettings = stale.Load();
        var edit = editor.Load();
        edit.SelectedGroupId = Guid.NewGuid();
        editor.Save(edit);
        await Refused(() => session.ExecuteAsync(definition, true, stale.Revision), ShellRefusal.InvalidConfiguration);
        try { stale.Save(staleSettings); throw new Exception("stale settings overwrote a newer save"); }
        catch (IOException) { }
        File.WriteAllText(settingsPath, settings);
#endif
        current = setup with { UserSid = "other-sid" };
        await Refused(() => session.ExecuteAsync(definition, true), ShellRefusal.SetupMismatch);
        current = setup with { AppId = "Foreign.App" };
        await Refused(() => session.ExecuteAsync(definition, true), ShellRefusal.AppIdentityMismatch);
        current = setup with { Shortcut = setup.Executable };
        await Refused(() => session.ExecuteAsync(definition, true), ShellRefusal.SetupMismatch);
        current = setup;
        var wrongLink = new ShellSession(settingsPath, () => throw new ShellRefusedException(ShellRefusal.ShortcutMismatch),
            () => { }, () => throw new Exception("invalid shortcut reached publisher"));
        await Refused(() => wrongLink.ExecuteAsync(definition, true), ShellRefusal.ShortcutMismatch);
        await Refused(() => session.ExecuteAsync(new("Foreign.App", []), true), ShellRefusal.AppIdentityMismatch);
        await Refused(() => session.ExecuteAsync(definition, false), ShellRefusal.InvalidConfiguration);
#if !LAUNCHER_GENERAL_SHELL_TEST || LAUNCHER_GENERAL_SHELL_TEST_DELETE
        await Refused(() => session.DeleteAsync(false), ShellRefusal.DeleteNotConfirmed);
        await Refused(() => session.DeleteAsync(true), ShellRefusal.SuccessfulUpdateRequired);
#else
        await Refused(() => session.DeleteAsync(true), ShellRefusal.OperationNotPermitted);
#endif
        using (File.Open(lockPath, FileMode.Open, FileAccess.Read, FileShare.None))
            await Refused(() => session.ExecuteAsync(definition, true), ShellRefusal.ExistingOperationPending);
        Require(factories == 0 && !File.Exists(history.Journal) &&
            File.ReadAllText(ownerPath) == originalOwner && File.ReadAllText(settingsPath) == settings,
            "refused operation changed state");

        const string unresolved = "existing unresolved journal";
        File.WriteAllText(history.Journal, unresolved);
        await Refused(() => session.ExecuteAsync(definition, true), ShellRefusal.ExistingOperationPending);
        await Refused(() => Task.Run(() => session.CheckConditions()), ShellRefusal.ExistingOperationPending);
        Require(factories == 0 && File.ReadAllText(history.Journal) == unresolved &&
            File.ReadAllText(settingsPath) == settings, "pending journal or settings changed");
        File.Delete(history.Journal);

        session.CheckConditions();
        var applying = session.ExecuteAsync(definition, true);
        Require(publisher.ApplyStarted && factories == 1 && !applying.IsCompleted, "first update did not reach Apply");
        await Refused(() => session.ExecuteAsync(definition, true), ShellRefusal.ExistingOperationPending);
        publisher.CompleteApply();
        await publisher.ShutdownStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Require(history.RequireOwner(setup, binding).SuccessfulUpdate is null && File.Exists(history.Journal),
            "history recorded before Shutdown");
        publisher.CompleteShutdown();
        Require((await applying).Succeeded && publisher.Disposed && history.RequireOwner(setup, binding).SuccessfulUpdate is not null &&
            !File.Exists(history.Journal), "successful update did not resolve journal and record history");
#if !LAUNCHER_GENERAL_SHELL_TEST || LAUNCHER_GENERAL_SHELL_TEST_DELETE
        string updatedOwner = File.ReadAllText(ownerPath);
        current = setup with { UserSid = "other-sid" };
        await Refused(() => session.DeleteAsync(true), ShellRefusal.SetupMismatch);
        current = setup with { AppId = "Foreign.App" };
        await Refused(() => session.DeleteAsync(true), ShellRefusal.AppIdentityMismatch);
        current = setup with { Shortcut = setup.Executable };
        await Refused(() => session.DeleteAsync(true), ShellRefusal.SetupMismatch);
        await Refused(() => wrongLink.DeleteAsync(true), ShellRefusal.ShortcutMismatch);
        current = setup;
        await Refused(() => session.DeleteAsync(false), ShellRefusal.DeleteNotConfirmed);
        using (File.Open(lockPath, FileMode.Open, FileAccess.Read, FileShare.None))
            await Refused(() => session.DeleteAsync(true), ShellRefusal.ExistingOperationPending);
        Require(factories == 1 && !File.Exists(history.Journal) && File.ReadAllText(ownerPath) == updatedOwner,
            "refused deletion reached publisher or changed state");

        var reopened = new ShellSession(settingsPath, () => current, () => { }, () =>
        {
            Require(File.Exists(history.Journal), "delete publisher created before journal");
            factories++;
            return publisher;
        });
        var confirmation = reopened.PrepareDelete();
#if !LAUNCHER_GENERAL_SHELL_TEST
        var old = confirmation with { SuccessfulUpdate = Guid.NewGuid() };
        await Refused(() => reopened.DeleteAsync(true, old), ShellRefusal.DeleteNotConfirmed);
        Require(factories == 1 && !File.Exists(history.Journal), "stale confirmation reached publisher");
#endif
        var failedDelete = new JumpListApplyResult { Status = JumpListApplyStatus.DeleteFailed, ShellState = JumpListShellState.Unknown };
        publisher = new();
        publisher.CompleteApply(failedDelete);
        publisher.CompleteShutdown();
        Require(await reopened.DeleteAsync(true, confirmation) == failedDelete && publisher.DeleteStarted &&
            File.Exists(history.Journal) && File.ReadAllText(ownerPath) == updatedOwner,
            "uncertain deletion lost the journal or modified the history");
        await Refused(() => reopened.DeleteAsync(true, confirmation), ShellRefusal.ExistingOperationPending);
        Require(factories == 2, "unresolved deletion allowed a publisher");
        File.Delete(history.Journal); // Reset the fake fixture only.

        publisher = new();
        var deleting = reopened.DeleteAsync(true, confirmation);
        Require(publisher.DeleteStarted && !deleting.IsCompleted && factories == 3, "delete did not reach publisher");
        await Refused(() => reopened.DeleteAsync(true, confirmation), ShellRefusal.ExistingOperationPending);
        try
        {
            using var competingLock = File.OpenRead(lockPath);
            throw new Exception("delete failed to hold the operation lock");
        }
        catch (IOException ex) when ((uint)ex.HResult == 0x80070020) { }
        publisher.CompleteApply();
        await publisher.ShutdownStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Require(File.Exists(history.Journal) && File.ReadAllText(ownerPath) == updatedOwner,
            "history cleared before delete Shutdown");
        publisher.CompleteShutdown();
        Require((await deleting).Succeeded && publisher.Disposed && !File.Exists(history.Journal) &&
            history.RequireOwner(setup, binding).SuccessfulUpdate is null && File.ReadAllText(settingsPath) == settings,
            "successful deletion did not clear history and journal");
        await Refused(() => reopened.DeleteAsync(true, confirmation), ShellRefusal.SuccessfulUpdateRequired);
        Require(factories == 3 && !File.Exists(history.Journal), "second deletion passed without new history");
        Console.WriteLine("PASS: dedicated deletion checks, persisted history, lock, shutdown, and journal/history outcomes");
#else
        await Refused(() => session.DeleteAsync(true), ShellRefusal.OperationNotPermitted);
        Require(factories == 1 && !File.Exists(history.Journal), "delete reached publisher");
#endif

        foreach (var (result, shutdownFails) in new[]
        {
            (new JumpListApplyResult { Status = JumpListApplyStatus.CommitFailed, ShellState = JumpListShellState.Unknown }, false),
            (new JumpListApplyResult { Status = JumpListApplyStatus.UnknownState, ShellState = JumpListShellState.Unknown }, false),
            (FakePublisher.Applied, true)
        })
        {
            File.WriteAllText(ownerPath, originalOwner);
            publisher = new();
            publisher.CompleteApply(result);
            publisher.CompleteShutdown(shutdownFails);
            if (shutdownFails)
                await Refused(() => session.ExecuteAsync(definition, true), ShellRefusal.StateUnknown);
            else
                Require(await session.ExecuteAsync(definition, true) == result, "failure result changed");
            Require(publisher.Disposed && history.RequireOwner(setup, binding).SuccessfulUpdate is null &&
                File.Exists(history.Journal) && File.ReadAllText(settingsPath) == settings,
                "failed operation recorded history or lost journal");
            File.Delete(history.Journal);
        }
        var pending = new JumpListApplyResult { Status = JumpListApplyStatus.RemovedDestinationsPending, ShellState = JumpListShellState.Unchanged };
        publisher = new();
        publisher.CompleteApply(pending);
        publisher.CompleteShutdown();
        Require(await session.ExecuteAsync(definition, true) == pending && !File.Exists(history.Journal) &&
            File.ReadAllText(ownerPath) == originalOwner, "known unchanged did not clear only the journal");

#if !LAUNCHER_GENERAL_SHELL_TEST
        var replanning = new SettingsStore(settingsPath);
        var revised = replanning.Load();
        revised.RemovedDestinationTrackingEnabled = true;
        replanning.Save(revised);
        publisher = new();
        publisher.CompleteApply(pending);
        publisher.CompleteShutdown();
        Require(await session.ExecuteAsync(definition, true, replanning.Revision) == pending &&
            !File.Exists(history.Journal), "replanned operation was not allowed after saving");
        File.WriteAllText(settingsPath, settings);
#endif

        publisher = new();
        var interrupted = session.ExecuteAsync(definition, true);
        Require(publisher.ApplyStarted, "verification failure test did not reach Apply");
        try { File.WriteAllText(setup.Shortcut.Path, "changed"); throw new Exception("held shortcut allowed writes"); }
        catch (IOException) { }
        current = setup with { UserSid = "changed-during-apply" };
        publisher.CompleteApply(pending);
        publisher.CompleteShutdown();
        await Refused(() => interrupted, ShellRefusal.StateUnknown);
        Require(File.Exists(history.Journal) && File.ReadAllText(ownerPath) == originalOwner,
            "final mismatch removed journal or changed history");
#if !LAUNCHER_GENERAL_SHELL_TEST
        try { replanning.Save(revised); throw new Exception("settings save ignored an unresolved journal"); }
        catch (IOException ex) when (ex.Message.Contains("未完了")) { }
#endif
        File.Delete(history.Journal);
        Console.WriteLine("PASS: General transaction, sharing, final validation and known-unchanged journal outcome (Fake publisher)");
    }

#if LAUNCHER_GENERAL_SHELL_TEST
    private static async Task CheckDirectTestPublication(string settingsPath, GeneralShellSetup setup)
    {
        var directory = Path.GetDirectoryName(settingsPath)!;
        var store = new DirectJumpListStore(Path.Combine(directory, DirectJumpListStore.FileName));
        var first = OwnedJumpList.Create("First");
        var second = OwnedJumpList.Create("Second");
        Require(store.Save(new([first, second]), null).Status == DirectSettingsStatus.Saved, "direct setup save");
        var statePath = Path.Combine(directory, "shell", "direct-publication.json");
        var scope = Guid.NewGuid().ToString("N");
        bool allowed = true;
        int publishes = 0;
        var session = new ShellSession(settingsPath, () => setup,
            () =>
            {
                if (!allowed) throw new ShellRefusedException(ShellRefusal.OperationNotPermitted);
            }, () => new FakePublisher(plan =>
            {
                Require(File.Exists(statePath), "direct publisher invoked before journal");
                publishes++;
                return publishes == 3
                    ? new() { Status = JumpListApplyStatus.CommitFailed, ShellState = JumpListShellState.Unknown }
                    : FakePublisher.Applied with
                    {
                        EffectiveDisplayMode = JumpListDisplayMode.TasksOnly,
                        CommittedTasks = plan.Entries.Select(entry => entry!).ToArray(),
                        BeginListSlots = 20
                    };
            }));
        session.CheckTestStartup();
        var service = session.CreateDirectService(scope);
        Require(service.Apply(first.Id) == DirectShellOutcome.Normal && publishes == 1 &&
            service.ReadStatus().LastSuccess?.ListId == first.Id, "allowed test did not use the Direct publisher");
        var dispatcher = new DirectCommandDispatcher(service,
            _ => throw new Exception("unexpected item launch"), () => throw new Exception("unexpected activation"));
        string next = $"{DirectShellProjection.Next} {scope}";
        var baseline = File.ReadAllBytes(statePath);
        allowed = false;
        Require(await dispatcher.Accept(Guid.NewGuid(), next)! == DirectShellOutcome.Busy &&
            publishes == 1 && File.ReadAllBytes(statePath).SequenceEqual(baseline),
            "cold dispatch bypassed revoked operation gate");
        allowed = true;
        var request = Guid.NewGuid();
        Require(dispatcher.AcceptEnvelope($"direct-v1 {request:N} {next}") &&
            await dispatcher.Accept(request, next)! == DirectShellOutcome.Normal &&
            service.ReadStatus().LastSuccess?.ListId == second.Id && publishes == 2,
            "warm envelope did not use the Direct publisher");
        Require(await dispatcher.Accept(Guid.NewGuid(), next)! == DirectShellOutcome.Unknown &&
            service.ReadStatus().RecoveryRequired &&
            await dispatcher.Accept(Guid.NewGuid(), next)! == DirectShellOutcome.Unknown && publishes == 3,
            "unknown Direct outcome did not preserve the journal or stop replay");
        Console.WriteLine("PASS: GeneralShellTest startup, Direct publisher and warm/cold dispatcher (Fake publisher)");
    }

    private static async Task CheckTestGuestBoundary(string settingsPath, string journal, string ownerPath,
        string owner, string settings, JumpListDefinition definition)
    {
        var metadata = typeof(GeneralShellSetup).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>();
        string sid = metadata.Single(attribute => attribute.Key == "GeneralShellTestGuestSid").Value!;
        string session = metadata.Single(attribute => attribute.Key == "GeneralShellTestGuestSessionId").Value!;
        if (string.IsNullOrEmpty(sid) && string.IsNullOrEmpty(session))
            Require(!GeneralShellSetup.MatchesTestGuest("fixture-sid", 1), "unbound build accepted a guest");
        const string fixtureSid = "fixture-sid";
        const string fixtureSession = "2";
        const int allowedSession = 2, otherSession = 3;
        Require(GeneralShellSetup.MatchesTestGuest(fixtureSid, allowedSession, fixtureSid, fixtureSession),
            "matching SID and SessionId refused");
        Require(!GeneralShellSetup.MatchesTestGuest(fixtureSid, 0, fixtureSid, fixtureSession), "session 0 accepted");
        foreach (var invalid in new[] { null, "", "0", "-1", "abc", "2147483648" })
            Require(!GeneralShellSetup.MatchesTestGuest(fixtureSid, allowedSession, fixtureSid, invalid), "invalid SessionId metadata accepted");
        Require(ShellProfile.ParseCommand(["--session-id", allowedSession.ToString()]) is null &&
            ShellProfile.ParseCommand(["--shell-vm"]) is null, "startup argument accepted a Shell gate override");

        const string pending = "pre-existing journal";
        foreach (var (observedSid, observedSession) in new[] { (fixtureSid, otherSession), (fixtureSid + "-1", allowedSession) })
        {
            var denied = new ShellSession(settingsPath, () => throw new Exception("guest mismatch reached setup"),
                () =>
                {
                    if (!GeneralShellSetup.MatchesTestGuest(observedSid, observedSession, fixtureSid, fixtureSession))
                        throw new ShellRefusedException(ShellRefusal.OperationNotPermitted);
                },
                () => throw new Exception("guest mismatch reached publisher"));
            await Refused(() => Task.Run(denied.CheckTestStartup), ShellRefusal.OperationNotPermitted);
            await Refused(() => denied.ExecuteAsync(definition, true), ShellRefusal.OperationNotPermitted);
            string state = Path.Combine(Path.GetDirectoryName(journal)!, "direct-publication.json");
            Require(denied.CreateDirectService("fixture").Apply(Guid.NewGuid()) == DirectShellOutcome.Busy &&
                !File.Exists(journal) && !File.Exists(state), "guest mismatch created a journal");

            File.WriteAllText(journal, pending);
            await Refused(() => denied.ExecuteAsync(definition, true), ShellRefusal.OperationNotPermitted);
            Require(File.ReadAllText(journal) == pending && File.ReadAllText(settingsPath) == settings &&
                File.ReadAllText(ownerPath) == owner, "guest mismatch changed existing data");
            File.Delete(journal);
        }
        Console.WriteLine("PASS: startup and direct publication refuse mismatched SID or SessionId before publisher or journal creation");
    }

#endif

    private static void Require(bool condition, string scenario)
    {
        if (!condition) throw new Exception(scenario);
    }

    private static async Task Refused(Func<Task> action, ShellRefusal expected)
    {
        try { await action(); }
        catch (ShellRefusedException ex) when (ex.Reason == expected) { return; }
        throw new Exception("Expected refusal: " + expected);
    }

    private sealed class FakePublisher(Func<JumpListDefinition, JumpListApplyResult>? completePlanned = null) : IJumpListPublisher
    {
        internal static JumpListApplyResult Applied => new() { Status = JumpListApplyStatus.Success, ShellState = JumpListShellState.Applied };
        private readonly TaskCompletionSource<JumpListApplyResult> apply = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<JumpListShutdownResult> shutdown = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource ShutdownStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool ApplyStarted { get; private set; }
        internal bool Disposed { get; private set; }
        public JumpListPublisherState State => shutdown.Task.IsCompletedSuccessfully && shutdown.Task.Result.Completed
            ? JumpListPublisherState.Stopped : JumpListPublisherState.Running;
        public Task<JumpListApplyResult> ApplyPlannedAsync(JumpListDefinition candidates, JumpListPlanner planner,
            CancellationToken cancellationToken = default)
        {
            var plan = planner(new()
            {
                BeginListSlots = 20,
                Phase = JumpListPlanPhase.Initial,
                ExcludedDestinationKeys = candidates.RemovedDestinationTracking?.ExcludedDestinationKeys.ToArray() ?? []
            })!;
            if (completePlanned is not null)
            {
                CompleteApply(completePlanned(plan));
                CompleteShutdown();
            }
            return ApplyAsync(plan, cancellationToken);
        }

        public Task<JumpListApplyResult> ApplyAsync(JumpListDefinition definition, CancellationToken cancellationToken = default)
        {
            ApplyStarted = true;
            return apply.Task;
        }
#if !LAUNCHER_GENERAL_SHELL_TEST || LAUNCHER_GENERAL_SHELL_TEST_DELETE
        internal bool DeleteStarted { get; private set; }
        public Task<JumpListApplyResult> DeleteListAsync(string? id, CancellationToken cancellationToken = default)
        {
            Require(id == ShellProfile.AppId && !ApplyStarted, "wrong deletion target or unexpected Apply");
            DeleteStarted = true;
            return apply.Task;
        }
#else
        public Task<JumpListApplyResult> DeleteListAsync(string? id, CancellationToken cancellationToken = default) =>
            throw new Exception("Delete must not reach the publisher.");
#endif
        public Task<JumpListShutdownResult> ShutdownAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default)
        {
            ShutdownStarted.SetResult();
            return shutdown.Task;
        }
        internal void CompleteApply(JumpListApplyResult? result = null) => apply.SetResult(result ?? Applied);
        internal void CompleteShutdown(bool fails = false) => shutdown.SetResult(new(!fails, fails, false, 0, TimeSpan.Zero));
        public void Dispose() => Disposed = true;
    }
}
