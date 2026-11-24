using Launcher.AvaloniaApp;
using ShellInterop.Core.JumpLists;

var root = Path.Combine(Path.GetTempPath(), "jll-10c-check-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    var exe = Environment.ProcessPath!;
    var path = Path.Combine(root, "state"); Directory.CreateDirectory(path);
    var owner = Path.Combine(path, "owner.txt"); File.WriteAllText(owner, ShellProfile.AppId + "|" + exe);
    var journal = Path.Combine(path, "shell-operation.json");
    int readonlyChecks = 0, executionChecks = 0, publishers = 0;
    bool rejectReadonly = false, rejectExecution = false;
    var fake = new FakePublisher();
    ShellSession MakeSession() => new(path,
        () => { executionChecks++; if (!VmGate.Armed || rejectExecution) throw new InvalidOperationException("gate rejected"); },
        () => { publishers++; return fake; },
        () => { readonlyChecks++; if (VmGate.Armed || rejectReadonly) throw new InvalidOperationException("read-only gate rejected"); });
    string status = "";
    var store = new SettingsStore(Path.Combine(root, "settings.json"));
    var settings = new Settings();
    var shell = new ShellUpdates(settings, store, s => status = s, MakeSession);
    Launcher.AvaloniaApp.Program.ShellMode = false;
    if (shell.CheckConditions() || await shell.UpdateAsync(null) || await shell.DeleteAsync(true) || publishers != 0 || readonlyChecks != 0) throw new Exception("normal mode");
    Launcher.AvaloniaApp.Program.ShellMode = true;
    var filesBefore = Directory.GetFiles(path).Select(Path.GetFileName).Order().ToArray();
    var ownerBefore = File.ReadAllBytes(owner);
    if (!shell.CheckConditions() || shell.GateState != ShellUpdates.GateResult.Pass || publishers != 0 || VmGate.Armed || File.Exists(journal) ||
        !Directory.GetFiles(path).Select(Path.GetFileName).Order().SequenceEqual(filesBefore) || !File.ReadAllBytes(owner).SequenceEqual(ownerBefore)) throw new Exception("read-only check changed state");
    if (await shell.DeleteAsync(false) || readonlyChecks != 1 || executionChecks != 0 || publishers != 0 || File.Exists(journal)) throw new Exception("cancel performed operation");
    rejectExecution = true;
    if (await shell.DeleteAsync(true) || readonlyChecks != 2 || executionChecks != 1 || publishers != 0 || File.Exists(journal) || shell.GateState != ShellUpdates.GateResult.Blocked) throw new Exception("delete did not recheck");
    rejectExecution = false;
    var updateShell = new ShellUpdates(settings, store, s => status = s, MakeSession);
    rejectReadonly = true;
    if (updateShell.CheckConditions() || updateShell.GateState != ShellUpdates.GateResult.Blocked || await updateShell.UpdateAsync(null) || await updateShell.DeleteAsync(true) || publishers != 0) throw new Exception("blocked check");
    rejectReadonly = false;
    if (!updateShell.CheckConditions()) throw new Exception("check before update");
    rejectReadonly = true;
    int executionBefore = executionChecks;
    var deniedSync = new AutoShellSync(updateShell.UpdateAsync, () => { });
    deniedSync.Start(true, null);
    if (deniedSync.State != AutoShellSync.SyncState.Blocked || executionChecks != executionBefore || publishers != 0 ||
        !status.Contains("承認条件") || File.Exists(journal)) throw new Exception("auto-sync accepted a stale gate pass");
    rejectReadonly = false;
    rejectExecution = true;
    if (await updateShell.UpdateAsync(null) || publishers != 0 || File.Exists(journal)) throw new Exception("update did not recheck");
    rejectExecution = false;
    var actualUpdate = new ShellUpdates(settings, store, s => status = s, MakeSession);
    int checksBefore = readonlyChecks;
    if (!await actualUpdate.UpdateAsync(new Group { Name = "group" }) || readonlyChecks != checksBefore + 1 ||
        fake.ApplyCount != 1 || fake.DeleteCount != 0 || publishers != 1 || VmGate.Armed) throw new Exception("explicit update");
    if (!await actualUpdate.DeleteAsync(true) || readonlyChecks != checksBefore + 2 || fake.DeleteCount != 1 ||
        fake.DeletedId != ShellProfile.AppId || VmGate.Armed || File.Exists(journal)) throw new Exception("explicit delete");
    var locked = new FakePublisher { WaitApply = true }; var concurrent = new ShellUpdates(settings, store, s => status = s, () => new ShellSession(path, () => { if (!VmGate.Armed) throw new InvalidOperationException(); }, () => locked, () => {}));
    if (!concurrent.CheckConditions()) throw new Exception("concurrent setup");
    var active = concurrent.UpdateAsync(null); await locked.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
    if (await concurrent.DeleteAsync(true) || locked.DeleteCount != 0) throw new Exception("overlap");
    locked.Release.TrySetResult(); if (!await active || VmGate.Armed) throw new Exception("update completion");
    var session = MakeSession();
    int beforeRefusal = publishers;
    VmGate.Armed = true;
    try
    {
        var valid = new JumpListDefinition(ShellProfile.AppId, []);
        var missingConfiguration = new ShellSession(path, () => VmGate.ReadConfiguration(null), () => { publishers++; return fake; });
        await ExpectSessionRefusal(() => missingConfiguration.ExecuteAsync(valid, true), ShellRefusal.InvalidConfiguration);
        await ExpectSessionRefusal(() => session.ExecuteAsync(new JumpListDefinition("Fixture.Other", []), true), ShellRefusal.AppIdentityMismatch);
        await ExpectSessionRefusal(() => session.ExecuteAsync(valid, false), ShellRefusal.InvalidConfiguration);
        await ExpectSessionRefusal(() => session.DeleteAsync(false), ShellRefusal.DeleteNotConfirmed);
        if (publishers != beforeRefusal || File.Exists(journal)) throw new Exception("refusal created publisher or journal");
    }
    finally { VmGate.Armed = false; }
    var badPublisher = new FakePublisher { Unknown = true };
    var badShell = new ShellUpdates(settings, store, s => status = s, () => new ShellSession(path, () => { }, () => badPublisher, () => { }));
    var badSync = new AutoShellSync(badShell.UpdateAsync, () => { });
    badSync.Start(true, null);
    if (badSync.State != AutoShellSync.SyncState.Blocked || badPublisher.ApplyCount != 1 || !File.Exists(journal)) throw new Exception("unknown did not stop with journal");
    badSync.SelectionChanged(new Group { Name = "must not retry" });
    if (badPublisher.ApplyCount != 1) throw new Exception("unknown retried");
    // The test owns this isolated directory; clear only its deliberate failure fixture.
    File.Delete(journal);
    var timeoutPublisher = new FakePublisher { TimeoutShutdown = true };
    var timeoutShell = new ShellUpdates(settings, store, s => status = s, () => new ShellSession(path, () => { }, () => timeoutPublisher, () => { }));
    if (!timeoutShell.CheckConditions()) throw new Exception("timeout setup");
    var timeoutSync = new AutoShellSync(timeoutShell.UpdateAsync, () => { });
    timeoutSync.Start(true, null);
    if (timeoutSync.State != AutoShellSync.SyncState.Blocked || timeoutPublisher.ApplyCount != 1 || !File.Exists(journal)) throw new Exception("timeout did not stop with journal");
    timeoutSync.SelectionChanged(new Group { Name = "must not retry" });
    if (timeoutPublisher.ApplyCount != 1) throw new Exception("timeout retried");
    File.Delete(journal);
    CheckVmGate();
    File.WriteAllText(owner, "wrong owner"); var wrong = new ShellUpdates(settings, store, s => status = s, MakeSession);
    if (wrong.CheckConditions() || File.Exists(journal)) throw new Exception("owner mismatch");
    File.Delete(owner); var missing = new ShellUpdates(settings, store, s => status = s, MakeSession);
    if (missing.CheckConditions() || File.Exists(owner) || File.Exists(journal)) throw new Exception("missing owner");
    CheckSettingsReplace(root);
    await AutoSyncChecks.Run();
    await ItemOrderChecks.Run(root);
    await SeparatorChecks.Run(root);
    await CategoryChecks.Run(root);
    TargetChecks.Run(root);
    Console.WriteLine("PASS: gate, shell session, auto-sync, order, separators and custom categories");
}
finally
{
    // Only the isolated test directory, created by this process, is removed.
    string tempRoot = Path.GetFullPath(Path.GetTempPath());
    string resolved = Path.GetFullPath(root);
    if (!resolved.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(resolved).StartsWith("jll-10c-check-", StringComparison.Ordinal))
        throw new InvalidOperationException("Test cleanup target is outside the expected temporary directory.");
    Directory.Delete(resolved, true);
}

static void CheckSettingsReplace(string root)
{
    string path = Path.Combine(root, "replace-settings.json");
    var store = new SettingsStore(path);
    var first = new Group("First");
    var second = new Group("Second");
    var settings = new Settings { Groups = [first, second], SelectedGroupId = first.Id };
    store.Save(settings);

    settings.SelectedGroupId = second.Id;
    using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            store.Save(settings);
            throw new Exception("save succeeded while another handle denied delete sharing");
        }
        catch (IOException ex) when (ex.HResult == unchecked((int)0x80070020))
        {
            if (timer.ElapsedMilliseconds < 100) throw new Exception("save did not retry the sharing error");
        }
    }
    if (store.LoadExisting().SelectedGroupId != first.Id ||
        Directory.EnumerateFiles(root, ".settings-*.tmp").Any())
        throw new Exception("failed save did not preserve settings or clean up its temporary file");

    for (int i = 0; i < 30; i++)
    {
        settings.SelectedGroupId = i % 2 == 0 ? first.Id : second.Id;
        store.Save(settings);
    }
    if (store.LoadExisting().SelectedGroupId != second.Id)
        throw new Exception("rapid selection changes did not save the final selection");
}

static async Task ExpectSessionRefusal(Func<Task> execute, ShellRefusal reason)
{
    try { await execute(); }
    catch (ShellRefusedException ex) when (ex.Reason == reason) { return; }
    throw new Exception("Expected refusal: " + reason);
}

static void CheckVmGate()
{
    const string vmId = "11111111-2222-4333-8444-555555555555";
    const string userName = "FixtureVmUser";
    string validJson = System.Text.Json.JsonSerializer.Serialize(new { VmId = vmId, UserName = userName });
    var configuration = Parse(validJson);
    var environment = new VmEnvironment(true, false, true, ShellProfile.AppId, true, true, "FixtureVM", userName, "S-1-5-21-1", 2,
        @"C:\Test\Launcher.Avalonia.exe", @"C:\Test\" + VmGate.ShortcutName, @"C:\Test\Data", false);
    var approval = new VmApproval(vmId, true, true, true, environment.Machine, environment.UserSid, environment.Session,
        ShellProfile.AppId, environment.Executable, environment.Shortcut, environment.DataDirectory);

    int shortcutChecks = 0;
    void CheckShortcut(string shortcut, string executable, string appId)
    {
        if (shortcut != environment.Shortcut || executable != environment.Executable || appId != ShellProfile.AppId)
            throw new Exception("VM gate verified the wrong shortcut");
        shortcutChecks++;
    }

    VmGate.Validate(configuration, approval, environment, CheckShortcut, requireArmed: false);
    var armed = environment with { Armed = true, UserName = userName.ToUpperInvariant() };
    VmGate.Validate(configuration, approval, armed, CheckShortcut);

    ExpectRefusal(() => VmGate.Validate(configuration, approval, environment, CheckShortcut), "unarmed operation");
    ExpectRefusal(() => VmGate.Validate(configuration, approval with { VmId = Guid.NewGuid().ToString("D") }, armed, CheckShortcut), "VM ID mismatch");
    ExpectRefusal(() => VmGate.Validate(configuration, approval, armed with { UserName = "OtherVmUser" }, CheckShortcut), "user mismatch");
    if (shortcutChecks != 2) throw new Exception("VM gate checked a shortcut for a refused operation");

    foreach (string? json in new string?[]
    {
        null, "", "{", "null", "{}",
        $$"""{"VmId":"{{vmId}}"}""", $$"""{"UserName":"{{userName}}"}""",
        $$"""{"VmId":"{{vmId}}","UserName":null}""",
        $$"""{"VmId":"not-a-guid","UserName":"{{userName}}"}""",
        $$"""{"VmId":"{{Guid.Empty:D}}","UserName":"{{userName}}"}""",
        $$"""{"VmId":"{{vmId}}","UserName":"  "}""",
        $$"""{"VmId":"{{vmId}}","UserName":"host\\user"}""",
        $$"""{"VmId":"{{vmId}}","UserName":"{{userName}}","UserName":"{{userName}}"}""",
        $$"""{"VmId":"{{vmId}}","UserName":"{{userName}}","Unexpected":true}"""
    })
        ExpectRefusal(() => Parse(json), "missing or invalid build configuration");

    static VmGate.Configuration Parse(string? json)
    {
        using var stream = json is null ? null : new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
        return VmGate.ReadConfiguration(stream);
    }

    static void ExpectRefusal(Action check, string scenario)
    {
        try { check(); }
        catch (InvalidOperationException) { return; }
        throw new Exception($"VM gate accepted {scenario}");
    }
}

sealed class FakePublisher : IJumpListPublisher
{
    public int ApplyCount, DeleteCount; public JumpListDefinition? LastDefinition; public string? DeletedId; public bool WaitApply, Disposed, Unknown, TimeoutShutdown;
    public TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously), Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Func<JumpListDefinition, JumpListApplyResult>? ApplyResult { get; init; }
    public JumpListPublisherState State => Disposed ? JumpListPublisherState.Stopped : JumpListPublisherState.Running;
    public Task<JumpListApplyResult> ApplyPlannedAsync(JumpListDefinition candidates, JumpListPlanner planner,
        CancellationToken cancellationToken = default) =>
        ApplyAsync(planner(new()
        {
            BeginListSlots = 20,
            Phase = JumpListPlanPhase.Initial,
            ExcludedDestinationKeys = candidates.RemovedDestinationTracking?.ExcludedDestinationKeys.ToArray() ?? []
        })!, cancellationToken);

    public async Task<JumpListApplyResult> ApplyAsync(JumpListDefinition d, CancellationToken c = default) { LastDefinition = d; ApplyCount++; Started.TrySetResult(); if (WaitApply) await Release.Task; return ApplyResult?.Invoke(d) ?? (Unknown ? new() { Status = JumpListApplyStatus.UnknownState, ShellState = JumpListShellState.Unknown } : new() { Status = JumpListApplyStatus.Success, ShellState = JumpListShellState.Applied }); }
    public Task<JumpListApplyResult> DeleteListAsync(string? id, CancellationToken c = default) { DeleteCount++; DeletedId = id; return Task.FromResult(new JumpListApplyResult { Status = JumpListApplyStatus.Success, ShellState = JumpListShellState.Applied }); }
    public Task<JumpListShutdownResult> ShutdownAsync(TimeSpan? t = null, CancellationToken c = default) => Task.FromResult(new JumpListShutdownResult(!TimeoutShutdown, TimeoutShutdown, false, 0, TimeSpan.Zero));
    public void Dispose() => Disposed = true;
}
namespace Launcher.AvaloniaApp { internal static class Program { internal static bool ShellMode; internal static bool IdentityOk => false; } }
