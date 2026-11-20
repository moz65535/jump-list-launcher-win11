#if LAUNCHER_GENERAL && !LAUNCHER_GENERAL_SHELL_TEST && !LAUNCHER_DEPLOYMENT_TOOL
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Launcher.AvaloniaApp;

internal sealed record GeneralDeleteConfirmation(string Executable, Guid PublicationId);

internal sealed class GeneralShellState(string settingsPath)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private sealed record Publication(string UserSid, string AppId, Guid Id);
    private sealed record Operation(string UserSid, string AppId, Guid Id, string Action);

    private string SettingsDirectory => Path.GetDirectoryName(settingsPath)!;
    private string DirectoryPath => Path.Combine(SettingsDirectory, "shell");
    private string Journal => Path.Combine(DirectoryPath, "shell-operation.json");
    private string History => Path.Combine(DirectoryPath, "last-publication.json");

    private static string CurrentSid()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User?.Value ?? throw new ShellRefusedException(ShellRefusal.OperationNotPermitted);
    }

    // Settings and the Shell journal are shared across sessions. Use the same
    // mutex as legacy Setup so it cannot start between validation and journal creation.
    internal T WithUserMutex<T>(Func<T> action)
    {
        using var mutex = OpenUserMutex();
        try
        {
            if (!mutex.WaitOne(0)) throw new ShellRefusedException(ShellRefusal.ExistingOperationPending);
        }
        catch (AbandonedMutexException) { /* Revalidate persisted state under the acquired mutex. */ }
        catch (UnauthorizedAccessException) { throw new ShellRefusedException(ShellRefusal.StateUnknown); }
        try { return action(); }
        finally { mutex.ReleaseMutex(); }
    }

    private static Mutex OpenUserMutex()
    {
        try { return new Mutex(false, @"Global\" + ShellProfile.AppId + ".Setup." + CurrentSid()); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        { throw new ShellRefusedException(ShellRefusal.StateUnknown); }
    }

    internal void RequireNoPendingOperation()
    {
        RequirePlainDirectoryIfPresent(SettingsDirectory);
        RequirePlainDirectoryIfPresent(DirectoryPath);
        if (Attributes(Journal) is not null)
            throw new ShellRefusedException(ShellRefusal.ExistingOperationPending);
    }

    internal Guid RequirePublication()
    {
        try
        {
            if (Attributes(History) is { } attributes &&
                (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0)
            {
                var record = JsonSerializer.Deserialize<Publication>(File.ReadAllText(History), Json);
                if (record is not null && record.UserSid == CurrentSid() &&
                    record.AppId == ShellProfile.AppId && record.Id != Guid.Empty)
                    return record.Id;
            }
        }
        catch (Exception ex) when (GeneralShellSetup.IsReadFailure(ex)) { }
        throw new ShellRefusedException(ShellRefusal.SuccessfulUpdateRequired);
    }

    internal FileStream Begin(Guid id, bool delete)
    {
        Directory.CreateDirectory(DirectoryPath);
        var journal = new FileStream(Journal, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
        try
        {
            JsonSerializer.Serialize(journal, new Operation(CurrentSid(), ShellProfile.AppId, id, delete ? "delete" : "apply"), Json);
            journal.Flush(flushToDisk: true);
            return journal;
        }
        catch
        {
            using (journal)
                Complete(journal, id, delete, applied: false);
            throw;
        }
    }

    internal void Complete(FileStream journal, Guid id, bool delete, bool applied)
    {
        RequirePlainDirectoryIfPresent(SettingsDirectory);
        RequirePlainDirectoryIfPresent(DirectoryPath);
        if (applied)
        {
            if (delete)
                File.Delete(History);
            else
            {
                string temp = Path.Combine(DirectoryPath, ".publication-" + id.ToString("N") + ".tmp");
                bool created = false;
                try
                {
                    using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        created = true;
                        JsonSerializer.Serialize(file, new Publication(CurrentSid(), ShellProfile.AppId, id), Json);
                        file.Flush(flushToDisk: true);
                    }
                    File.Move(temp, History, overwrite: true);
                }
                finally { if (created && File.Exists(temp)) File.Delete(temp); }
            }
        }

        journal.Dispose();
        File.Delete(Journal);
    }

    private static FileAttributes? Attributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { throw new ShellRefusedException(ShellRefusal.StateUnknown); }
    }

    private static void RequirePlainDirectoryIfPresent(string path)
    {
        if (Attributes(path) is { } attributes &&
            (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
            throw new ShellRefusedException(ShellRefusal.StateUnknown);
    }
}
#endif
