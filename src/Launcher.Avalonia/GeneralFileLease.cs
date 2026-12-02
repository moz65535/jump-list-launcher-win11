#if LAUNCHER_GENERAL_SHELL_TEST || LAUNCHER_DEPLOYMENT_TOOL
using Microsoft.Win32.SafeHandles;
using System.ComponentModel;

namespace Launcher.AvaloniaApp;

internal sealed record GeneralLockBinding(GeneralFileIdentity Directory, GeneralFileIdentity File)
{
    internal bool Matches(GeneralLockBinding other) =>
        Directory.Matches(other.Directory) && File.Matches(other.File);
}

// Keep every ancestor (except the volume root) open without delete sharing. Open
// from the root down so a previously checked component cannot be renamed behind us.
internal sealed class GeneralFileLease : IDisposable
{
    private readonly Dictionary<string, (SafeFileHandle Handle, GeneralFileIdentity Identity, bool Directory)> files =
        new(StringComparer.OrdinalIgnoreCase);

    internal GeneralFileIdentity Hold(string path, bool directory = false, bool exclusive = false)
    {
        if (files.TryGetValue(path, out var saved)) return saved.Identity;
        var parent = Path.GetDirectoryName(path);
        if (parent is not null && Path.GetDirectoryName(parent) is not null)
            Hold(parent, directory: true);

        GeneralFileIdentity? before = null;
        if (exclusive)
        {
            // Attribute-only inspection does not contend with another exclusive reader.
            using var probe = GeneralShellSetup.OpenIdentity(path, directory, FileShare.Read, metadataOnly: true);
            before = GeneralShellSetup.Identify(probe, path, directory, hash: false);
        }

        // Allow directory writes for atomic changes to children; never share deletion.
        var handle = GeneralShellSetup.OpenIdentity(path, directory, exclusive ? FileShare.None : directory ? FileShare.ReadWrite : FileShare.Read);
        try
        {
            var identity = GeneralShellSetup.Identify(handle, path, directory, hash: !directory && !exclusive);
            if (before is not null && (!before.Matches(identity) || parent is null ||
                identity.Volume != files[parent].Identity.Volume))
                throw new InvalidDataException("operation.lock identity changed.");
            files.Add(path, (handle, identity, directory));
            return identity;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    internal void Verify()
    {
        foreach (var (path, original) in files)
        {
            // Verify both the retained handle and the current name. Attribute-only
            // opens permit this even for operation.lock, without weakening its share mode.
            using var named = GeneralShellSetup.OpenIdentity(path, original.Directory, FileShare.ReadWrite | FileShare.Delete, metadataOnly: true);
            var metadata = original.Identity with { ContentHash = null };
            if (!metadata.Matches(GeneralShellSetup.Identify(named, path, original.Directory, hash: false)) ||
                !original.Identity.Matches(GeneralShellSetup.Identify(original.Handle, path, original.Directory,
                    hash: original.Identity.ContentHash is not null)))
                throw new InvalidDataException("A held Shell path changed.");
        }
    }

    internal GeneralFileIdentity? Release(string path)
    {
        if (!files.Remove(path, out var entry)) return null;
        entry.Handle.Dispose();
        return entry.Identity;
    }

    public void Dispose()
    {
        foreach (var entry in files.Values.Reverse()) entry.Handle.Dispose();
        files.Clear();
    }

    internal static string StateDirectory(string settingsPath) => Path.Combine(Path.GetDirectoryName(settingsPath)!, "shell");

    internal static void RequireNoDeployment(string settingsPath)
    {
        try
        {
            File.GetAttributes(Path.Combine(StateDirectory(settingsPath), "deployment.json"));
            throw new ShellRefusedException(ShellRefusal.ExistingOperationPending);
        }
        catch (FileNotFoundException) { }
        catch (Exception ex) when (GeneralShellSetup.IsReadFailure(ex))
        { throw new ShellRefusedException(ShellRefusal.StateUnknown); }
    }

#if LAUNCHER_DEPLOYMENT_TOOL
    // Bootstrap only: CREATE_NEW and FileShare.None are one operation. Keep this
    // original handle until the setup and persisted owner have been verified.
    internal GeneralLockBinding CreateOperation(string settingsPath)
    {
        string directory = StateDirectory(settingsPath);
        var parent = Hold(directory, directory: true);
        string path = Path.Combine(directory, "operation.lock");
        var handle = File.OpenHandle(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
            FileOptions.WriteThrough);
        try
        {
            RandomAccess.FlushToDisk(handle);
            var file = GeneralShellSetup.Identify(handle, path, directory: false, hash: false);
            if (file.Volume != parent.Volume) throw new InvalidDataException("Unexpected lock volume.");
            files.Add(path, (handle, file, false));
            return new(parent, file);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }
#endif

#if LAUNCHER_GENERAL_SHELL_TEST
    // Attribute inspection can run while the active instance owns the operation lock.
    internal GeneralLockBinding InspectOperation(string settingsPath)
    {
        string directory = StateDirectory(settingsPath);
        var parent = Hold(directory, directory: true);
        string path = Path.Combine(directory, "operation.lock");
        using var probe = GeneralShellSetup.OpenIdentity(path, directory: false,
            FileShare.ReadWrite | FileShare.Delete, metadataOnly: true);
        var file = GeneralShellSetup.Identify(probe, path, directory: false, hash: false);
        if (file.Volume != parent.Volume)
            throw new ShellRefusedException(ShellRefusal.SetupMismatch);
        return new(parent, file);
    }
#endif

    internal GeneralLockBinding AcquireOperation(string settingsPath)
    {
        string directory = StateDirectory(settingsPath);
        try
        {
            var parent = Hold(directory, directory: true);
            var file = Hold(Path.Combine(directory, "operation.lock"), exclusive: true);
            Verify();
            return new(parent, file);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 32)
        { throw new ShellRefusedException(ShellRefusal.ExistingOperationPending); }
        catch (Exception ex) when (GeneralShellSetup.IsReadFailure(ex))
        { throw new ShellRefusedException(ShellRefusal.StateUnknown); }
    }
}
#endif

