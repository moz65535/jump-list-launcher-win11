using Launcher.AvaloniaApp;
using ShellInterop.Core.JumpLists;
using System.Text.Json;
using LauncherProgram = Launcher.AvaloniaApp.Program;

if (args is ["--admin-item-checks"])
{
    AdminItemChecks.Run();
    return;
}

#if LAUNCHER_GENERAL_SHELL_TEST
if (args is ["--probe-operation-lock", var stateDirectory])
{
    await GeneralShellTestChecks.ProbeOperationLock(stateDirectory);
    return;
}
#endif

var root = Directory.CreateTempSubdirectory("jll-general-check-");
try
{
    string settingsPath = Path.Combine(root.FullName, "settings.json");
    var store = new SettingsStore(settingsPath);
    const string input = """{"LauncherShellMode":"DevelopmentVm","ShellMode":true,"AUMID":"Fixture.Other"}""";
    File.WriteAllText(settingsPath, input);
    var settings = store.Load();
    Require(!ShellProfile.RequestsVmShell(["--shell-vm"]) &&
        ShellProfile.ParseCommand(["--shell-vm"]) is null &&
        ShellProfile.ParseCommand(["--aumid", "Fixture.Other"]) is null && !LauncherProgram.ShellMode &&
        GeneralShellSetup.MatchesAppId("Moz.JumpListLauncher.Avalonia.General") &&
        Path.GetFileName(Path.GetDirectoryName(SettingsStore.DefaultPath)) == "JumpListLauncher.Avalonia.General",
        "fixed build profile");
    foreach (var other in new[] { "", "Fixture.Other", "Moz.JumpListLauncher.Avalonia.App02", "JumpListLauncher.Win11", "JumpListLauncher.Win11.Dev" })
        Require(!GeneralShellSetup.MatchesAppId(other), "foreign or empty AUMID");

    string executable = Path.Combine(root.FullName, "launcher.exe");
    string link = Path.Combine(root.FullName, ShellProfile.ShortcutName);
    string otherExe = Path.Combine(root.FullName, "other.exe");
    File.WriteAllText(executable, "fake executable");
    File.WriteAllText(otherExe, "fake executable");
    File.WriteAllText(link, "fake shortcut metadata supplied separately");
    GeneralFileIdentity ReadFile(string path) => GeneralShellSetup.ReadIdentity(path, directory: false);
    GeneralFileIdentity ReadDirectory(string path) => GeneralShellSetup.ReadIdentity(path, directory: true);
    var image = ReadFile(executable);
    var setup = new GeneralShellSetup(ShellProfile.AppId, "fixture-sid", image, ReadFile(link), ReadDirectory(root.FullName));
    var validLink = (ShellProfile.AppId, executable, "", root.FullName);
    GeneralShellSetup.CheckShortcut(image, validLink, ReadFile, ReadDirectory);
    ExpectRefused(() => GeneralShellSetup.CheckShortcut(image, validLink,
        _ => image with { Volume = image.Volume ^ 1 }, ReadDirectory), ShellRefusal.ShortcutMismatch);
    foreach (var wrong in new[]
    {
        ("Fixture.Other", executable, "", root.FullName), (ShellProfile.AppId, otherExe, "", root.FullName),
        (ShellProfile.AppId, executable, "--next", root.FullName), (ShellProfile.AppId, executable, "", @"C:\"),
        (ShellProfile.AppId, "relative.exe", "", root.FullName), (ShellProfile.AppId, @"C:\%TEMP%\fake.exe", "", root.FullName),
        (ShellProfile.AppId, Path.Combine(root.FullName, "missing.exe"), "", root.FullName)
    })
        ExpectRefused(() => GeneralShellSetup.CheckShortcut(image, wrong, ReadFile, ReadDirectory), ShellRefusal.ShortcutMismatch);
    ExpectRefused(() => GeneralShellSetup.CheckShortcut(image, validLink, _ => throw new UnauthorizedAccessException(), ReadDirectory),
        ShellRefusal.ShortcutMismatch);

    string shellDir = Path.Combine(root.FullName, "shell");
    var history = new GeneralShellHistory(shellDir);
    var current = setup;
    ShellSession CreateSession(Func<GeneralShellSetup> inspect) =>
        new(settingsPath, inspect, () => { }, () => throw new Exception("Unexpected publisher"));
#if LAUNCHER_GENERAL_SHELL_TEST && !LAUNCHER_GENERAL_SHELL_TEST_DELETE
    const ShellRefusal noDelete = ShellRefusal.OperationNotPermitted;
#else
    const ShellRefusal noDelete = ShellRefusal.SuccessfulUpdateRequired;
#endif
    var session = CreateSession(() => current);
    var definition = new JumpListDefinition(ShellProfile.AppId, []);
    Directory.CreateDirectory(shellDir);
    string lockPath = Path.Combine(shellDir, "operation.lock");
    await ExpectRefusedAsync(() => session.ExecuteAsync(definition, true), ShellRefusal.StateUnknown);
    File.WriteAllBytes(lockPath, []);
    await ExpectRefusedAsync(() => session.ExecuteAsync(definition, true), ShellRefusal.SetupMismatch);
    var missingLink = CreateSession(() => throw new ShellRefusedException(ShellRefusal.ShortcutMissing));
    await ExpectRefusedAsync(() => missingLink.ExecuteAsync(definition, true), ShellRefusal.ShortcutMissing);
    GeneralLockBinding binding;
    using (var lease = new GeneralFileLease()) binding = lease.AcquireOperation(settingsPath);
    string ownerPath = Path.Combine(shellDir, "owner.json");
#if LAUNCHER_GENERAL_SHELL_TEST
    var owner = new GeneralShellOwner(1, setup, null);
#else
    var owner = new GeneralShellOwner(2, setup, null, binding);
#endif
    void WriteOwner(GeneralShellOwner value) => File.WriteAllText(ownerPath, JsonSerializer.Serialize(value));
    WriteOwner(owner);
    await ExpectRefusedAsync(() => session.DeleteAsync(true), noDelete);
    Require(!File.Exists(history.Journal), "blocked operation created journal");
    var operation = new GeneralShellOperation(Guid.NewGuid(), "apply", setup);
    var applied = new JumpListApplyResult { Status = JumpListApplyStatus.Success, ShellState = JumpListShellState.Applied };
    var stopped = new JumpListShutdownResult(true, false, false, 0, TimeSpan.Zero);
    void Record(GeneralShellOperation op, JumpListApplyResult result, JumpListShutdownResult shutdown, JumpListPublisherState state) =>
        history.RecordCompletion(op, current, result, shutdown, state, binding);
    void WriteJournal(GeneralShellOperation op) => File.WriteAllText(history.Journal, JsonSerializer.Serialize(op));
    WriteJournal(operation);
    var journalBefore = File.ReadAllText(history.Journal);
    foreach (var result in new[]
    {
        applied with { Status = JumpListApplyStatus.CommitFailed },
        applied with { ShellState = JumpListShellState.Unknown },
        new JumpListApplyResult { Status = JumpListApplyStatus.UnknownState }
    })
        ExpectRefused(() => Record(operation, result, stopped, JumpListPublisherState.Stopped), ShellRefusal.StateUnknown);
    ExpectRefused(() => Record(operation, applied, stopped with { TimedOut = true }, JumpListPublisherState.Stopped), ShellRefusal.StateUnknown);
    ExpectRefused(() => Record(operation, applied, stopped with { Completed = false }, JumpListPublisherState.Stopped), ShellRefusal.StateUnknown);
    ExpectRefused(() => Record(operation, applied, stopped, JumpListPublisherState.Running), ShellRefusal.StateUnknown);
    ExpectRefused(() => Record(operation with { Id = Guid.NewGuid() }, applied, stopped, JumpListPublisherState.Stopped), ShellRefusal.StateUnknown);
    Require(history.RequireOwner(setup, binding).SuccessfulUpdate is null, "invalid outcome recorded");
    await ExpectRefusedAsync(() => session.ExecuteAsync(definition, true), ShellRefusal.ExistingOperationPending);
    ExpectRefused(() => session.CheckConditions(), ShellRefusal.ExistingOperationPending);

    using (File.OpenRead(ownerPath))
    {
        try
        {
            Record(operation, applied, stopped, JumpListPublisherState.Stopped);
            throw new Exception("replacement succeeded with owner held without delete sharing");
        }
        catch (IOException) { }
    }
    Require(history.RequireOwner(setup, binding).SuccessfulUpdate is null && File.ReadAllText(history.Journal) == journalBefore,
        "failed history save changed owner or journal");
    Record(operation, applied, stopped, JumpListPublisherState.Stopped);
    Require(history.RequireOwner(setup, binding).SuccessfulUpdate == operation.Id, "success not recorded");
    ExpectRefused(() => session.CheckConditions(), ShellRefusal.ExistingOperationPending);
    Require(File.ReadAllText(history.Journal) == journalBefore, "pending journal changed");
    File.Delete(history.Journal); // The Fake coordinator resolves only its completed journal.
#if !LAUNCHER_GENERAL_SHELL_TEST || LAUNCHER_GENERAL_SHELL_TEST_DELETE
    session.CheckConditions(delete: true);
    foreach (var other in new[]
    {
        setup with { Executable = ReadFile(otherExe) },
        setup with { Executable = image with { ContentHash = "different revision" } },
        setup with { Shortcut = ReadFile(otherExe) },
        setup with { SettingsDirectory = ReadDirectory(shellDir) },
        setup with { UserSid = "other-sid" }
    })
    {
        current = other;
        ExpectRefused(() => session.CheckConditions(delete: true), ShellRefusal.SetupMismatch);
    }
    current = setup;
    WriteOwner(owner with { Setup = setup with { AppId = "Moz.JumpListLauncher.Avalonia.App02" }, SuccessfulUpdate = operation.Id });
    ExpectRefused(() => session.CheckConditions(delete: true), ShellRefusal.SetupMismatch);
    File.WriteAllText(ownerPath, "{");
    ExpectRefused(() => session.CheckConditions(delete: true), ShellRefusal.SetupMismatch);
    WriteOwner(owner with { SuccessfulUpdate = operation.Id });
    File.WriteAllText(settingsPath, "{");
    ExpectRefused(() => session.CheckConditions(delete: true), ShellRefusal.InvalidConfiguration);
    File.WriteAllText(settingsPath, input);

#endif

    var deletion = new GeneralShellOperation(Guid.NewGuid(), "delete", setup);
    WriteJournal(deletion);
    Record(deletion, applied, stopped, JumpListPublisherState.Stopped);
    File.Delete(history.Journal);
    await ExpectRefusedAsync(() => session.DeleteAsync(true), noDelete);
    var updates = new ShellUpdates(settings, store, _ => { }, () => session);
    var sync = new AutoShellSync(updates.UpdateAsync, () => { });
    Require(sync.State == AutoShellSync.SyncState.Off, "sync is not off at startup");
    await GeneralShellTestChecks.Run(settingsPath, setup, input, owner, binding);
}
finally
{
    var path = Path.GetFullPath(root.FullName);
    if (Path.GetDirectoryName(path) != Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) ||
        !Path.GetFileName(path).StartsWith("jll-general-check-", StringComparison.Ordinal))
        throw new InvalidOperationException("Test cleanup target is outside the expected temporary directory.");
    root.Delete(recursive: true);
}

static void Require(bool condition, string scenario)
{
    if (!condition) throw new Exception(scenario);
}

static void ExpectRefused(Action execute, ShellRefusal reason) =>
    ExpectRefusedAsync(() => { execute(); return Task.CompletedTask; }, reason).GetAwaiter().GetResult();

static async Task ExpectRefusedAsync(Func<Task> execute, ShellRefusal reason)
{
    try { await execute(); }
    catch (ShellRefusedException ex) when (ex.Reason == reason) { return; }
    throw new Exception("Expected refusal: " + reason);
}

namespace Launcher.AvaloniaApp
{
    internal static class Program
    {
        internal static bool ShellMode => false;
        internal static bool IdentityOk => false;
        internal static GeneralFileIdentity? LaunchImage => null;
    }
}
