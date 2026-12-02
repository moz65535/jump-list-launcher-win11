using System.IO.Compression;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Launcher.AvaloniaApp;

// RETIRED_PENDING_REMOVAL: DEC-001. See docs/DESIGN-DECISIONS.md. Do not extend or reactivate this component.
if (args is not [var package]) throw new ArgumentException("Pass the isolated General candidate ZIP.");
using var user = WindowsIdentity.GetCurrent();
var sid = user.User!;
var acl = new DirectorySecurity();
acl.SetAccessRuleProtection(true, false);
foreach (var identity in new[] { sid, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
             new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null) })
    acl.AddAccessRule(new(identity, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit |
        InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
string root = Path.Combine(Path.GetTempPath(), "jll-setup-check-" + Guid.NewGuid().ToString("N"));
new DirectoryInfo(root).Create(acl);

DeploymentPaths Paths(string name, bool createContainer = true)
{
    string local = Path.Combine(root, name), programs = Path.Combine(root, name + "-shortcuts");
    Directory.CreateDirectory(local);
    Directory.CreateDirectory(programs);
    if (createContainer) Directory.CreateDirectory(Path.Combine(local, "Programs"));
    return new(local, programs);
}

GeneralDeployment Engine(DeploymentPaths p) => new(p, sid,
    (exe, path, appId) => File.WriteAllText(path, JsonSerializer.Serialize(new[] { appId, exe, "", Path.GetDirectoryName(exe) })),
    path =>
    {
        var l = JsonSerializer.Deserialize<string[]>(File.ReadAllText(path))!;
        return (l[0], l[1], l[2], l[3]);
    });

GeneralLockBinding Lock(DeploymentPaths p)
{
    using var lease = new GeneralFileLease();
    return lease.AcquireOperation(p.Settings);
}
GeneralShellHistory History(DeploymentPaths p) => new(p.State);
GeneralFileIdentity FileId(string p) => GeneralShellSetup.ReadIdentity(p, false);
GeneralShellOwner VerifiedOwner(DeploymentPaths p)
{
    var setup = new GeneralShellSetup(ShellProfile.AppId, sid.Value, FileId(p.Image), FileId(p.Link),
        GeneralShellSetup.ReadIdentity(p.SettingsDirectory, true));
    return History(p).RequireOwner(setup, Lock(p));
}
void MarkSuccessful(DeploymentPaths p) =>
    File.WriteAllText(History(p).Owner, JsonSerializer.Serialize(VerifiedOwner(p) with { SuccessfulUpdate = Guid.NewGuid() }));

try
{
    var p = Paths("main", createContainer: false);
    var engine = Engine(p);
    engine.InstallOrUpdate(package, false);
    var first = VerifiedOwner(p);
    var settings = FileId(p.Settings);
    Check(first is { Version: 2, SuccessfulUpdate: null, Lock: not null } && !File.Exists(p.Marker), "A/C bootstrap and owner readback");

    var unmanaged = Paths("unmanaged");
    Directory.CreateDirectory(unmanaged.SettingsDirectory);
    File.WriteAllText(unmanaged.Settings, "keep");
    Reject<IOException>(() => Engine(unmanaged).InstallOrUpdate(package, false));
    Check(File.ReadAllText(unmanaged.Settings) == "keep" && !Directory.Exists(unmanaged.Root), "B unmanaged state preserved");

    using (var concurrent = new GeneralFileLease())
    {
        concurrent.AcquireOperation(p.Settings);
        Reject<ShellRefusedException>(() => engine.InstallOrUpdate(package, true));
    }
    Check(first == VerifiedOwner(p), "D update rejected during lock contention");

    MarkSuccessful(p);
    engine.InstallOrUpdate(package, true);
    var updated = VerifiedOwner(p);
    Check(!updated.Setup.Executable.Matches(first.Setup.Executable) && first.Lock!.Matches(updated.Lock!) &&
        first.Setup.Shortcut.Matches(updated.Setup.Shortcut) && settings.Matches(FileId(p.Settings)) &&
        updated.SuccessfulUpdate is null, "E/F update changed image, preserved lock/link/settings and cleared history");

    MarkSuccessful(p);
    Reject<UpdateRestoredException>(() => engine.InstallOrUpdate(package, true, step =>
    {
        if (step == "owner-written") throw new IOException("simulated failure after owner commit");
    }));
    var recovered = VerifiedOwner(p);
    Check(recovered.Setup.Matches(updated.Setup) && recovered.SuccessfulUpdate is null && !File.Exists(p.Marker),
        "G rollback after owner commit preserved old image and cleared history");

    MarkSuccessful(p);
    string journal = History(p).Journal;
    Reject<IOException>(() => engine.InstallOrUpdate(package, true, step =>
    {
        if (step != "switched") return;
        File.WriteAllText(journal, "pending");
        throw new IOException("simulated failure with unresolved Shell journal");
    }));
    string marker = File.ReadAllText(p.Marker);
    Check(Directory.EnumerateDirectories(p.Root, "previous-*").Count() == 2, "H failed auto-restore kept the previous apps");
    Reject<IOException>(engine.Restore);
    Reject<IOException>(() => engine.InstallOrUpdate(package, true));
    Check(File.ReadAllText(journal) == "pending" && File.ReadAllText(p.Marker) == marker &&
        settings.Matches(FileId(p.Settings)) && first.Lock!.Matches(Lock(p)), "I refused update/restore with Shell journal");
    File.Delete(journal); // Only the synthetic fixture journal, after confirming it was retained.
    var failed = JsonSerializer.Deserialize<DeploymentState>(marker)!;
    string backupDll = Path.Combine(p.Backup(failed.Id), "Launcher.Avalonia.dll");
    byte[] originalDll = File.ReadAllBytes(backupDll);
    File.AppendAllText(backupDll, "tamper fixture");
    Reject<InvalidDataException>(engine.Restore);
    Check(File.ReadAllText(p.Marker) == marker && File.Exists(p.Image) && File.Exists(backupDll),
        "H tampered backup refused with evidence intact");
    File.WriteAllBytes(backupDll, originalDll);
    engine.Restore();
    Check(VerifiedOwner(p).Setup.Matches(updated.Setup) && VerifiedOwner(p).SuccessfulUpdate is null &&
        !File.Exists(p.Marker), "G explicit restore verified");

    foreach (string entry in new[] { "app/../../outside.dll", "app/Launcher.Avalonia.dll:ads", "app/linked.dll",
                 "APP/LAUNCHER.AVALONIA.DLL", "app/CON.dll" })
    {
        string bad = Path.Combine(root, "bad.zip");
        File.Copy(package, bad, true);
        using (var z = ZipFile.Open(bad, ZipArchiveMode.Update))
        {
            var e = z.CreateEntry(entry);
            if (entry == "app/linked.dll") e.ExternalAttributes = unchecked((int)0xa1ff0000);
            using var w = new StreamWriter(e.Open());
            w.Write("bad data");
        }
        Reject<InvalidDataException>(() => engine.InstallOrUpdate(bad, true));
    }
    Check(!File.Exists(p.Marker) && VerifiedOwner(p).Setup.Matches(updated.Setup), "J traversal, ADS, symlink, case collision, device rejected");
    Console.WriteLine("Setup isolation PASS (real file handles, Fake links; no product or Shell operations)");
}
finally { Directory.Delete(root, true); }

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
    Console.WriteLine("PASS " + message);
}

static void Reject<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T ex) when (typeof(T) != typeof(IOException) || ex is not UpdateRestoredException) { return; }
    throw new InvalidOperationException("Unexpected success; expected " + typeof(T).Name);
}
