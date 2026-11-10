using ShellInterop.Core.JumpLists;
using System.Text.Json;
namespace Launcher.AvaloniaApp;
// Call only after the VM gate has approved the identity and target.
internal sealed class ShellSession
{
    private static readonly SemaphoreSlim OperationLock = new(1, 1);
    private readonly string directoryPath;
    private readonly Action gate;
    private readonly Action readOnlyGate;
    private readonly Func<IJumpListPublisher> factory;
    internal ShellSession() : this(VmGate.DataDirectory,
        VmGate.Check,
        () => new JumpListPublisher(new() { AppIdFilter = id => id == ShellUpdates.AppId }), VmGate.CheckReadOnly) { }
    internal ShellSession(string directoryPath, Action gate, Func<IJumpListPublisher> factory, Action? readOnlyGate = null)
    { this.directoryPath = directoryPath; this.gate = gate; this.factory = factory; this.readOnlyGate = readOnlyGate ?? gate; }
    private string Journal => Path.Combine(directoryPath, "shell-operation.json");
    private string Owner => Path.Combine(directoryPath, "owner.txt");
    internal void CheckConditions()
    {
        readOnlyGate();
        CheckOwnerAndJournal();
    }
    private void CheckOwnerAndJournal()
    {
        if (File.Exists(Journal)) throw new InvalidOperationException("Unresolved Shell operation; inspect journal before any retry");
        if (!File.Exists(Owner)) throw new InvalidOperationException("Owner record missing; Shell operation refused");
        if (File.ReadAllText(Owner) != ShellUpdates.AppId + "|" + Environment.ProcessPath) throw new InvalidOperationException("Owner mismatch");
    }
    internal Task<JumpListApplyResult> ExecuteAsync(JumpListDefinition definition) => ExecuteCoreAsync(definition, false);
    internal Task<JumpListApplyResult> DeleteAsync() => ExecuteCoreAsync(null, true);
    private async Task<JumpListApplyResult> ExecuteCoreAsync(JumpListDefinition? definition, bool delete)
    {
        if (!OperationLock.Wait(0)) throw new InvalidOperationException("別の Shell 操作が実行中です。");
        try { return await ExecuteLockedAsync(definition, delete); }
        finally { OperationLock.Release(); }
    }
    private async Task<JumpListApplyResult> ExecuteLockedAsync(JumpListDefinition? definition, bool delete)
    {
        gate();
        if (!delete && (definition is null || definition.AppUserModelId != ShellUpdates.AppId)) throw new InvalidOperationException("AUMID mismatch");
        CheckOwnerAndJournal();
        using (var file = new FileStream(Journal, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
        { JsonSerializer.Serialize(file, new { Operation = delete ? "delete" : "apply", AppId = ShellUpdates.AppId, Executable = Environment.ProcessPath, StartedUtc = DateTimeOffset.UtcNow }); file.Flush(true); }
        IJumpListPublisher? publisher = null; JumpListApplyResult? result = null;
        var failures = new List<Exception>();
        try
        {
            publisher = factory();
            result = delete ? await publisher.DeleteListAsync(ShellUpdates.AppId) : await publisher.ApplyAsync(definition!);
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

    internal static bool IsPending(JumpListApplyResult result) =>
        result.Status == JumpListApplyStatus.RemovedDestinationsPending &&
        result.ShellState == JumpListShellState.Unchanged;
}
