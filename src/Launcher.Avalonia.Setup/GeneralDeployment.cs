using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Launcher.AvaloniaApp;

internal sealed class DeploymentPaths(string local, string programs)
{
    internal string Local { get; } = local;
    internal string Programs { get; } = programs;
    internal string Root => Path.Combine(Local, "Programs", ShellProfile.SettingsDirectory);
    internal string SettingsDirectory => Path.Combine(Local, ShellProfile.SettingsDirectory);
    internal string Settings => Path.Combine(SettingsDirectory, "settings.json");
    internal string State => GeneralFileLease.StateDirectory(Settings);
    internal string Image => GeneralShellSetup.InstalledImage(Local);
    internal string App => Path.GetDirectoryName(Image)!;
    internal string Link => Path.Combine(Programs, ShellProfile.ShortcutName);
    internal string Marker => Path.Combine(State, "deployment.json");
    internal string Stage(Guid id) => Path.Combine(Root, "stage-" + id.ToString("N"));
    internal string Backup(Guid id) => Path.Combine(Root, "previous-" + id.ToString("N"));
    internal string Failed(Guid id) => Path.Combine(Root, "failed-" + id.ToString("N"));
}

internal sealed record AppTree(GeneralFileIdentity Directory, Dictionary<string, GeneralFileIdentity> Files)
{
    internal GeneralFileIdentity Image => Files["Launcher.Avalonia.exe"];

    internal bool Matches(AppTree other) =>
        Same(Directory, other.Directory) && Files.Count == other.Files.Count &&
        Files.All(file => other.Files.TryGetValue(file.Key, out var found) && Same(file.Value, found));

    private static bool Same(GeneralFileIdentity a, GeneralFileIdentity b) =>
        (a with { Path = b.Path }).Matches(b);
}

internal sealed record DeploymentState(Guid Id, GeneralShellOwner Before, GeneralFileIdentity OwnerFile,
    GeneralFileIdentity Settings, AppTree Old, AppTree New);

internal sealed class UpdateRestoredException(Exception cause)
    : IOException("Update failed; the previous app was verified and restored. Reason: " + cause.Message, cause);

internal sealed class GeneralDeployment(DeploymentPaths paths, SecurityIdentifier sid,
    Action<string, string, string> createShortcut,
    Func<string, (string AppId, string Target, string Arguments, string WorkingDirectory)> readShortcut)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        AllowDuplicateProperties = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    private GeneralShellHistory History => new(paths.State);

    internal void InstallOrUpdate(string zip, bool update, Action<string>? checkpoint = null)
    {
        using var gate = new Mutex(false, @"Global\" + ShellProfile.AppId + ".Setup." + sid.Value);
        Enter(gate);
        try
        {
            using var lease = new GeneralFileLease();
            HoldKnownFolders(lease);
            if (update) Update(zip, lease, checkpoint);
            else Install(zip, lease);
        }
        finally { gate.ReleaseMutex(); }
    }

    internal void Restore()
    {
        using var gate = new Mutex(false, @"Global\" + ShellProfile.AppId + ".Setup." + sid.Value);
        Enter(gate);
        try
        {
            using var lease = new GeneralFileLease();
            HoldKnownFolders(lease);
            lease.Hold(paths.Root, directory: true);
            var binding = lease.AcquireOperation(paths.Settings);
            RequireNoShellJournal();
            Recover(lease, binding);
        }
        finally { gate.ReleaseMutex(); }
    }

    private static void Enter(Mutex gate)
    {
        try
        {
            if (!gate.WaitOne(0)) throw new IOException("Another setup is running.");
        }
        catch (AbandonedMutexException) { /* Inspect all persisted state before any changes. */ }
    }

    private void HoldKnownFolders(GeneralFileLease lease)
    {
        lease.Hold(paths.Local, directory: true);
        lease.Hold(paths.Programs, directory: true);
        RequirePrivate(paths.Local, directory: true);
        RequirePrivate(paths.Programs, directory: true);
        string container = Path.GetDirectoryName(paths.Root)!;
        if (!Exists(container)) Directory.CreateDirectory(container);
        lease.Hold(container, directory: true);
        RequirePrivate(container, directory: true);
        lease.Verify();
    }

    private void Install(string zip, GeneralFileLease lease)
    {
        if (Exists(paths.Root) || Exists(paths.SettingsDirectory) || Exists(paths.Link))
            throw new IOException("Existing or incomplete setup. No existing installation, shortcut or settings will be adopted.");

        // Validate the whole ZIP before creating the settings directory or registering a link.
        string parent = Path.GetDirectoryName(paths.Root)!;
        if (lease.Hold(parent, directory: true).Volume != lease.Hold(paths.Programs, directory: true).Volume)
            throw new IOException("Start Menu and installation directories must be on the same volume.");
        string stage = Path.Combine(parent, ShellProfile.SettingsDirectory + ".stage-" + Guid.NewGuid().ToString("N"));
        MakePrivate(stage);
        var staged = Stage(zip, stage);

        MakePrivate(paths.Root);
        lease.Hold(paths.Root, directory: true);
        MakePrivate(paths.SettingsDirectory);
        lease.Hold(paths.SettingsDirectory, directory: true);
        MakePrivate(paths.State);
        var binding = lease.CreateOperation(paths.Settings);
        RequireNoShellJournal();
        GeneralFileLease.RequireNoDeployment(paths.Settings);
        if (Exists(History.Owner) || Exists(paths.Settings) || Exists(paths.App) || Exists(paths.Link))
            throw new IOException("Existing data found during bootstrap.");

        WriteJson(paths.Marker, new { Bootstrap = true });
        var marker = lease.Hold(paths.Marker);
        SettingsStore.CreateInitial(paths.Settings);
        var settings = HoldSettings(lease);
        Directory.Move(stage, paths.App);
        if (!staged.Matches(Snapshot(paths.App))) throw new InvalidDataException("Staged files changed.");
        // COM can write only a private temporary link. The final move never overwrites.
        string temporary = Path.Combine(paths.Root, Guid.NewGuid().ToString("N") + ".lnk");
        createShortcut(paths.Image, temporary, ShellProfile.AppId);
        using (var temporaryLease = new GeneralFileLease())
        {
            temporaryLease.Hold(temporary);
            CheckLink(lease.Hold(paths.Image), temporary);
            temporaryLease.Verify();
        }
        File.Move(temporary, paths.Link);
        var setup = ObserveSetup(lease);
        WriteOwner(lease, new(2, setup, null, binding), null);
        VerifyFinal(lease, binding, settings, staged);
        RemoveMarker(lease, marker);
    }

    private void Update(string zip, GeneralFileLease lease, Action<string>? checkpoint)
    {
        lease.Hold(paths.Root, directory: true);
        RequirePrivate(paths.Root, directory: true);
        var binding = lease.AcquireOperation(paths.Settings);
        RequireNoShellJournal();
        GeneralFileLease.RequireNoDeployment(paths.Settings);
        RequireStopped();
        var settings = HoldSettings(lease);
        var old = Snapshot(paths.App);
        var setup = ObserveSetup(lease);
        var ownerFile = lease.Hold(History.Owner);
        RequirePrivate(History.Owner, directory: false);
        var before = History.RequireOwner(setup, binding);
        var id = Guid.NewGuid();
        string stage = paths.Stage(id);
        MakePrivate(stage);
        var staged = Stage(zip, stage);
        var transaction = new DeploymentState(id, before, ownerFile, settings, old, staged);

        lease.Release(paths.Image);
        lease.Release(paths.App);
        lease.Verify();
        RequireNoShellJournal();
        RequireStopped();
        if (!old.Matches(Snapshot(paths.App)) || !staged.Matches(Snapshot(stage)))
            throw new InvalidDataException("App files changed during staging.");
        WriteJson(paths.Marker, transaction);
        try
        {
            var marker = lease.Hold(paths.Marker);
            Directory.Move(paths.App, paths.Backup(id));
            checkpoint?.Invoke("backed-up");
            Directory.Move(stage, paths.App);
            checkpoint?.Invoke("switched");
            if (!staged.Matches(Snapshot(paths.App))) throw new InvalidDataException("New app identity mismatch.");
            var current = ObserveSetup(lease);
            WriteOwner(lease, new(2, current, null, binding), ownerFile);
            checkpoint?.Invoke("owner-written");
            VerifyFinal(lease, binding, settings, staged);
            RemoveMarker(lease, marker);
        }
        catch (Exception updateError)
        {
            lease.Release(History.Owner);
            lease.Release(paths.Image);
            lease.Release(paths.App);
            try { Recover(lease, binding); }
            catch (Exception restoreError)
            {
                throw new IOException("Update and restore stopped. Keep deployment.json and all stage/previous/failed directories. " +
                    "Update: " + updateError.Message + " Restore: " + restoreError.Message, restoreError);
            }
            throw new UpdateRestoredException(updateError);
        }
    }

    private void Recover(GeneralFileLease lease, GeneralLockBinding binding)
    {
        RequireNoShellJournal();
        RequireStopped();
        RequirePrivate(paths.Root, directory: true);
        var marker = lease.Hold(paths.Marker);
        RequirePrivate(paths.Marker, directory: false);
        if (new FileInfo(paths.Marker).Length > 256 * 1024)
            throw new InvalidDataException("Deployment record exceeds size limit.");
        var state = ReadJson<DeploymentState>(paths.Marker);
        if (state.Id == Guid.Empty || state.Before.Version != 2 || state.Before.Lock is null ||
            !binding.Matches(state.Before.Lock) || !GeneralShellSetup.MatchesAppId(state.Before.Setup.AppId) ||
            state.Before.Setup.UserSid != sid.Value || !state.Settings.Matches(HoldSettings(lease)) ||
            !state.Before.Setup.SettingsDirectory.Matches(lease.Hold(paths.SettingsDirectory, directory: true)) ||
            !state.Before.Setup.Shortcut.Matches(lease.Hold(paths.Link)) ||
            !state.Before.Setup.Executable.Matches(state.Old.Image))
            throw new InvalidDataException("Deployment record does not match existing settings, link, owner or lock.");

        var ownerFile = lease.Hold(History.Owner);
        RequirePrivate(History.Owner, directory: false);
        var observed = ReadJson<GeneralShellOwner>(History.Owner);
        var newSetup = state.Before.Setup with { Executable = state.New.Image with { Path = paths.Image } };
        var replaced = new GeneralShellOwner(2, newSetup, null, binding);
        var restored = state.Before with { SuccessfulUpdate = null };
        bool originalOwner = observed == state.Before && ownerFile.Matches(state.OwnerFile);
        if (!originalOwner && observed != replaced && observed != restored)
            throw new InvalidDataException("Unexpected owner during restore.");

        string backup = paths.Backup(state.Id), failed = paths.Failed(state.Id), stage = paths.Stage(state.Id);
        var live = Exists(paths.App) ? Snapshot(paths.App) : null;
        bool backedUp = Exists(backup);
        bool pendingStage = Exists(stage);
        bool hasFailed = Exists(failed);
        if ((pendingStage && !state.New.Matches(Snapshot(stage))) ||
            (hasFailed && !state.New.Matches(Snapshot(failed))) || (pendingStage && hasFailed) ||
            (backedUp && !state.Old.Matches(Snapshot(backup))) ||
            (!backedUp && (live is null || !state.Old.Matches(live))) ||
            (backedUp && live is not null && (!state.New.Matches(live) || pendingStage || hasFailed)) ||
            (live is null && !pendingStage && !hasFailed))
            throw new InvalidDataException("Restore cannot prove the old/new app contents or layout.");

        lease.Verify();
        RequireNoShellJournal();
        if (backedUp)
        {
            if (live is not null) Directory.Move(paths.App, failed);
            Directory.Move(backup, paths.App);
        }
        var oldSetup = ObserveSetup(lease);
        if (!oldSetup.Matches(state.Before.Setup) || !state.Old.Matches(Snapshot(paths.App)))
            throw new InvalidDataException("Restored app or shortcut does not match the original.");
        if (observed != restored) WriteOwner(lease, restored, ownerFile);
        VerifyFinal(lease, binding, state.Settings, state.Old);
        RemoveMarker(lease, marker);
    }

    private GeneralFileIdentity HoldSettings(GeneralFileLease lease)
    {
        RequirePrivate(paths.SettingsDirectory, directory: true);
        RequirePrivate(paths.State, directory: true);
        var before = lease.Hold(paths.Settings);
        RequirePrivate(paths.Settings, directory: false);
        _ = new SettingsStore(paths.Settings).LoadExisting();
        return before;
    }

    private GeneralShellSetup ObserveSetup(GeneralFileLease lease)
    {
        var executable = lease.Hold(paths.Image);
        var link = lease.Hold(paths.Link);
        RequirePrivate(paths.Link, directory: false);
        CheckLink(executable, paths.Link);
        return new(ShellProfile.AppId, sid.Value, executable, link, lease.Hold(paths.SettingsDirectory, directory: true));
    }

    private void CheckLink(GeneralFileIdentity executable, string link)
    {
        var properties = readShortcut(link);
        GeneralShellSetup.CheckShortcut(executable, properties, path => GeneralShellSetup.ReadIdentity(path, false),
            path => GeneralShellSetup.ReadIdentity(path, true));
    }

    private void VerifyFinal(GeneralFileLease lease, GeneralLockBinding binding, GeneralFileIdentity settings, AppTree expected)
    {
        RequireNoShellJournal();
        var setup = ObserveSetup(lease);
        if (!settings.Matches(HoldSettings(lease)) || !expected.Matches(Snapshot(paths.App)) ||
            History.RequireOwner(setup, binding).SuccessfulUpdate is not null)
            throw new InvalidDataException("Final setup verification failed.");
        lease.Verify();
    }

    private static void RemoveMarker(GeneralFileLease lease, GeneralFileIdentity marker)
    {
        lease.Verify();
        lease.Release(marker.Path);
        if (!marker.Matches(GeneralShellSetup.ReadIdentity(marker.Path, false)))
            throw new InvalidDataException("Deployment record changed.");
        File.Delete(marker.Path);
        if (Exists(marker.Path)) throw new IOException("Deployment record remains.");
    }

    private void WriteOwner(GeneralFileLease lease, GeneralShellOwner owner, GeneralFileIdentity? previous)
    {
        string temporary = Path.Combine(paths.State, ".setup-" + Guid.NewGuid().ToString("N") + ".tmp");
        WriteJson(temporary, owner);
        lease.Verify();
        if (previous is null) File.Move(temporary, History.Owner);
        else
        {
            lease.Release(History.Owner);
            if (!previous.Matches(GeneralShellSetup.ReadIdentity(History.Owner, false)))
                throw new InvalidDataException("Owner changed during setup.");
            File.Replace(temporary, History.Owner, null);
        }
        lease.Hold(History.Owner);
    }

    private static T ReadJson<T>(string path) where T : class
    {
        using var file = File.OpenRead(path);
        return JsonSerializer.Deserialize<T>(file, Json) ?? throw new InvalidDataException("Empty setup record.");
    }

    private static void WriteJson<T>(string path, T value)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(file, value, Json);
        file.Flush(true);
    }

    private void RequireNoShellJournal()
    {
        if (Exists(History.Journal)) throw new IOException("A Shell operation is unresolved. Preserve the journal and stop.");
    }

    private void RequireStopped()
    {
        // The product retains its image and parent directory in every installed
        // invocation. A startup concurrently with setup also needs this lock.
        if (Exists(paths.Image))
        {
            using var probe = GeneralShellSetup.OpenIdentity(paths.Image, false, FileShare.None);
            GeneralShellSetup.Identify(probe, paths.Image, false, hash: false);
        }
        // Also refuse a mapped image in the narrow interval before Main and
        // images from previous builds that did not take a lifetime lease.
        foreach (var process in Process.GetProcessesByName("Launcher.Avalonia"))
        {
            using (process)
            {
                if (process.HasExited) continue;
                try
                {
                    var image = process.MainModule?.FileName;
                    if (image is null || string.Equals(image, paths.Image, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Stop the installed app in every Windows session.");
                }
                catch (System.ComponentModel.Win32Exception ex)
                { throw new IOException("Cannot verify that a Launcher process is stopped.", ex); }
            }
        }
    }

    private AppTree Stage(string zip, string directory)
    {
        using var stage = new GeneralFileLease();
        stage.Hold(directory, directory: true);
        var hashes = DistributionZip.Stage(Path.GetFullPath(zip), directory);
        var snapshot = Snapshot(directory);
        if (snapshot.Files.Count != hashes.Count || hashes.Any(p =>
            !snapshot.Files.TryGetValue(p.Key, out var file) || file.ContentHash != p.Value))
            throw new InvalidDataException("Staging changed after extraction.");
        stage.Verify();
        return snapshot;
    }

    private AppTree Snapshot(string path)
    {
        using var snapshot = new GeneralFileLease();
        var directory = snapshot.Hold(path, directory: true);
        RequirePrivate(path, directory: true);
        var files = new Dictionary<string, GeneralFileIdentity>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in Directory.EnumerateFileSystemEntries(path))
        {
            string name = Path.GetFileName(entry);
            if (!DistributionZip.AppFile(name) || files.Count >= 128)
                throw new InvalidDataException("Unexpected app file: " + name);
            files.Add(name, snapshot.Hold(entry));
            RequirePrivate(entry, directory: false);
        }
        if (DistributionZip.Required.Any(name => !files.ContainsKey(name)))
            throw new InvalidDataException("App directory is incomplete.");
        snapshot.Verify();
        return new(directory, files);
    }

    private void MakePrivate(string path)
    {
        if (Exists(path)) throw new IOException("Setup directory already exists: " + path);
        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var principal in Trusted())
            acl.AddAccessRule(new FileSystemAccessRule(principal, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(path).Create(acl);
        RequirePrivate(path, directory: true);
    }

    private SecurityIdentifier[] Trusted() =>
        [sid, new(WellKnownSidType.LocalSystemSid, null), new(WellKnownSidType.BuiltinAdministratorsSid, null)];

    private void RequirePrivate(string path, bool directory)
    {
        // Read-only access can be inherited. Reject write or ownership grants
        // outside this user and the OS/administrators, even when a deny might mask them.
        FileSystemSecurity acl = directory
            ? new DirectoryInfo(path).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner)
            : new FileInfo(path).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
        var allowed = Trusted();
        var raw = new RawSecurityDescriptor(acl.GetSecurityDescriptorBinaryForm(), 0);
        if (raw.DiscretionaryAcl is null || raw.Owner is null || !allowed.Contains(raw.Owner))
            throw new IOException("Setup path has an unexpected owner or DACL: " + path);
        const FileSystemRights writes = FileSystemRights.Write | FileSystemRights.Delete |
            FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership |
            (FileSystemRights)unchecked((int)0x50000000); // GENERIC_WRITE or GENERIC_ALL
        foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            if (rule.AccessControlType == AccessControlType.Allow && (rule.FileSystemRights & writes) != 0 &&
                !allowed.Contains((SecurityIdentifier)rule.IdentityReference))
                throw new IOException("Setup path permits writes by another principal: " + path);
    }

    internal static bool Exists(string path)
    {
        try { File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }
}
