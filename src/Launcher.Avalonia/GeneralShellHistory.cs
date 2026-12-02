#if LAUNCHER_GENERAL_SHELL_TEST || LAUNCHER_DEPLOYMENT_TOOL
using System.Text.Json;
using System.Text.Json.Serialization;
#if !LAUNCHER_DEPLOYMENT_TOOL
using ShellInterop.Core.JumpLists;
#endif

namespace Launcher.AvaloniaApp;

internal sealed record GeneralShellOwner(int Version, GeneralShellSetup Setup, Guid? SuccessfulUpdate, GeneralLockBinding? Lock = null);
internal sealed record GeneralShellOperation(Guid Id, string Operation, GeneralShellSetup Setup);

internal sealed class GeneralShellHistory(string directory)
{
    internal string Owner => Path.Combine(directory, "owner.json");
    internal string Journal => Path.Combine(directory, "shell-operation.json");
    private static readonly JsonSerializerOptions Json = new()
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    internal GeneralShellOwner RequireOwner(GeneralShellSetup setup, GeneralLockBinding? binding = null)
    {
        try
        {
            GeneralShellSetup.ReadIdentity(directory, directory: true);
            if ((File.GetAttributes(Owner) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new InvalidDataException();
            using var stream = File.OpenRead(Owner);
            var owner = JsonSerializer.Deserialize<GeneralShellOwner>(stream, Json);
            if (owner is { Setup: { Executable: not null, Shortcut: not null, SettingsDirectory: not null } } &&
                setup.Matches(owner.Setup) && owner.SuccessfulUpdate != Guid.Empty)
            {
#if LAUNCHER_GENERAL_SHELL_TEST
                // Legacy owners can omit the binding. A persisted binding must match.
                if (owner.Version == 1 && owner.Lock is null) return owner;
#endif
                if (owner.Version is not (2
#if LAUNCHER_GENERAL_SHELL_TEST
                    or 1
#endif
                    ) || binding is null || owner.Lock is not { Directory: not null, File: not null } ||
                    !binding.Matches(owner.Lock))
                    throw new ShellRefusedException(ShellRefusal.SetupMismatch);
                return owner;
            }
        }
        catch (Exception ex) when (GeneralShellSetup.IsReadFailure(ex)) { }
        throw new ShellRefusedException(ShellRefusal.SetupMismatch);
    }

#if !LAUNCHER_DEPLOYMENT_TOOL
    internal void RequireJournal(GeneralShellOperation operation)
    {
        if ((File.GetAttributes(Journal) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new ShellRefusedException(ShellRefusal.StateUnknown);
        using var journal = File.OpenRead(Journal);
        var pending = JsonSerializer.Deserialize<GeneralShellOperation>(journal, Json);
        if (pending != operation) throw new ShellRefusedException(ShellRefusal.StateUnknown);
    }

    // Called under the operation lock, after the final setup check and publisher cleanup.
    // The caller removes its own journal last. Any failure leaves it as a deletion interlock.
    internal void RecordCompletion(GeneralShellOperation operation, GeneralShellSetup currentSetup,
        JumpListApplyResult result, JumpListShutdownResult shutdown, JumpListPublisherState state,
        GeneralLockBinding? binding = null, GeneralShellOwner? expectedOwner = null, GeneralFileIdentity? expectedOwnerFile = null)
    {
        if (operation.Id == Guid.Empty || operation.Operation is not ("apply" or "delete") ||
            !currentSetup.Matches(operation.Setup) || !GeneralShellSetup.MatchesAppId(currentSetup.AppId) ||
            !result.Succeeded || result.ShellState != JumpListShellState.Applied ||
            !shutdown.Completed || shutdown.TimedOut || shutdown.DiscardedPendingRequests != 0 ||
            state != JumpListPublisherState.Stopped)
            throw new ShellRefusedException(ShellRefusal.StateUnknown);

        RequireJournal(operation);
        var owner = RequireOwner(currentSetup, binding);
        if (expectedOwner is not null && owner != expectedOwner)
            throw new ShellRefusedException(ShellRefusal.StateUnknown);
        if (operation.Operation == "delete" && owner.SuccessfulUpdate is null)
            throw new ShellRefusedException(ShellRefusal.SuccessfulUpdateRequired);
        var updated = owner with { SuccessfulUpdate = operation.Operation == "apply" ? operation.Id : null };
        string temp = Path.Combine(directory, ".owner-" + Guid.NewGuid().ToString("N") + ".tmp");
        bool created = false;
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                JsonSerializer.Serialize(stream, updated, Json);
                stream.Flush(flushToDisk: true);
            }
            if (expectedOwnerFile is not null &&
                !expectedOwnerFile.Matches(GeneralShellSetup.ReadIdentity(Owner, directory: false)))
                throw new ShellRefusedException(ShellRefusal.StateUnknown);
            File.Replace(temp, Owner, null);
        }
        finally { if (created) File.Delete(temp); }
    }
#endif
}
#endif
