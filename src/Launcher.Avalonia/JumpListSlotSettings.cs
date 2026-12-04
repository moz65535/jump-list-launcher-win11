
using System.Security;

namespace Launcher.AvaloniaApp;

internal enum SlotValueState { Missing, Dword, Unsupported, ReadFailed }

// DWORDs remain unsigned, including legacy values outside the product input range.
internal sealed record SlotValue(SlotValueState State, uint? Number = null, uint? Type = null, string? Detail = null)
{
    internal static SlotValue Missing { get; } = new(SlotValueState.Missing);
    internal static SlotValue Dword(uint number) => new(SlotValueState.Dword, number, 4);
    internal static SlotValue Failed(string error) => new(SlotValueState.ReadFailed, Detail: error);
    internal bool CanRestore => this == Missing || (State == SlotValueState.Dword &&
        Number.HasValue && Type == 4 && Detail is null);
}

internal sealed record SlotRegistrySnapshot(SlotValue User, SlotValue System)
{
    internal SlotValue Preferred => User == SlotValue.Missing ? System : User;
    internal bool CanCompare => User.State != SlotValueState.ReadFailed && System.State != SlotValueState.ReadFailed;
}

internal interface IJumpListSlotRegistry
{
    SlotValue ReadUser();
    SlotValue ReadSystem();
    void WriteUser(SlotValue value);
}

internal enum SlotAction { Set, Clear, Undo }
internal enum SlotOperationStatus { Pending, Confirmed, Unknown, Aborted }
internal sealed record SlotOperation(Guid Id, DateTimeOffset StartedUtc, SlotAction Action,
    SlotRegistrySnapshot Before, SlotValue Planned, SlotOperationStatus Status,
    SlotValue? Readback = null, string? Error = null);
internal sealed record SlotJournal(int SchemaVersion, string UserSid, SlotOperation LastOperation, SlotOperation? Undo);
internal sealed record SlotRegistryView(SlotRegistrySnapshot Values, SlotJournal? Journal, string? JournalError)
{
    internal bool Uncertain => Journal?.LastOperation.Status is SlotOperationStatus.Pending or SlotOperationStatus.Unknown;
    internal bool CanChange => JournalError is null && !Uncertain && Values.CanCompare && Values.User.CanRestore;
    internal bool CanUndo => CanChange && Journal?.Undo?.Readback == Values.User;
}

internal sealed class JumpListSlotSettings(IJumpListSlotRegistry registry, JumpListSlotJournalStore journal)
{
    internal const uint Minimum = 1;
    internal const uint Maximum = 100;

    internal sealed record Confirmation(SlotAction Action, SlotRegistrySnapshot Before, SlotValue Planned,
        SlotJournal? Journal);
    internal enum Outcome { Confirmed, Cancelled, Changed, SaveFailed, Busy, Unknown }
    internal sealed record Result(Outcome Outcome, string? Detail = null);

    internal static bool IsInRange(uint number) => number is >= Minimum and <= Maximum;
    internal Func<bool>? MeasurementActive { get; set; }

    internal async Task<DirectShellOutcome> PrepareReviewPublication(DirectShellService shell,
        DirectSettingsSnapshot saved, Func<Task<DirectSettingsSnapshot?>> saveInitial)
    {
        if (saved.Revision is null)
        {
            var initialized = await saveInitial();
            if (initialized is null) return DirectShellOutcome.Rejected;
            saved = initialized;
        }
        return await Task.Run(() => WithSettledJournal(_ => shell.PrepareReviewPublication(saved)));
    }

    internal DirectShellOutcome WithSettledJournal(Func<SlotRegistrySnapshot, DirectShellOutcome> action)
    {
        try
        {
            using var lease = journal.Acquire();
            var current = Read();
            return current.Uncertain || current.JournalError is not null
                ? DirectShellOutcome.Rejected : action(current.Values);
        }
        catch (Exception ex) when (JumpListSlotJournalStore.IsStorageFailure(ex))
        { return DirectShellOutcome.Busy; }
    }

    internal SlotRegistryView Read()
    {
        var values = ReadRegistry();
        try { return new(values, journal.Load(), null); }
        catch (Exception ex) when (JumpListSlotJournalStore.IsStorageFailure(ex))
        { return new(values, null, ex.Message); }
    }

    internal Confirmation? Prepare(SlotAction action, uint? input = null) => Prepare(Read(), action, input);

    private static Confirmation? Prepare(SlotRegistryView view, SlotAction action, uint? input)
    {
        if (!view.CanChange) return null;
        SlotValue? planned = action switch
        {
            SlotAction.Set when input is uint number && IsInRange(number) => SlotValue.Dword(number),
            SlotAction.Clear => SlotValue.Missing,
            SlotAction.Undo when view.CanUndo => view.Journal!.Undo!.Before.User,
            _ => null
        };
        return planned is null || planned == view.Values.User ? null : new(action, view.Values, planned, view.Journal);
    }

    internal Result Execute(Confirmation confirmation, bool approved)
    {
        if (!approved) return new(Outcome.Cancelled);

        FileStream gate;
        try { gate = journal.Acquire(); }
        catch (IOException ex) when (ex.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021))
        { return new(Outcome.Busy); }
        catch (Exception ex) when (JumpListSlotJournalStore.IsStorageFailure(ex))
        { return new(Outcome.SaveFailed, ex.Message); }

        using (gate)
        {
            try { if (MeasurementActive?.Invoke() == true) return new(Outcome.Busy); }
            catch (Exception ex) when (JumpListSlotJournalStore.IsStorageFailure(ex))
            { return new(Outcome.SaveFailed, ex.Message); }
            var current = Read();
            if (current.JournalError is { } readError) return new(Outcome.SaveFailed, readError);
            if (Prepare(current, confirmation.Action, confirmation.Planned.Number) != confirmation)
                return new(Outcome.Changed);

            var pending = new SlotOperation(Guid.NewGuid(), DateTimeOffset.UtcNow, confirmation.Action,
                confirmation.Before, confirmation.Planned, SlotOperationStatus.Pending);
            var entry = new SlotJournal(1, journal.UserSid, pending, current.Journal?.Undo);
            try { journal.Save(entry); }
            catch (Exception ex) when (JumpListSlotJournalStore.IsStorageFailure(ex))
            { return new(Outcome.SaveFailed, ex.Message); }

            // The journal save can take time. Compare both values again just before the write.
            if (ReadRegistry() != confirmation.Before)
                return Complete(entry, pending with { Status = SlotOperationStatus.Aborted }, entry.Undo, Outcome.Changed);

            string? writeError = null;
            try { registry.WriteUser(pending.Planned); }
            catch (Exception ex) when (IsRegistryFailure(ex)) { writeError = ex.Message; }

            var readback = ReadValue(registry.ReadUser);
            if (writeError is not null || readback != pending.Planned)
            {
                var unknown = pending with { Status = SlotOperationStatus.Unknown, Readback = readback,
                    Error = writeError ?? readback.Detail ?? "読戻し結果が変更予定値と一致しません。" };
                return Complete(entry, unknown, entry.Undo, Outcome.Unknown);
            }

            var confirmed = pending with { Status = SlotOperationStatus.Confirmed, Readback = readback };
            return Complete(entry, confirmed, pending.Action == SlotAction.Undo ? null : confirmed, Outcome.Confirmed);
        }
    }

    private Result Complete(SlotJournal entry, SlotOperation operation, SlotOperation? undo, Outcome outcome)
    {
        try
        {
            journal.Save(entry with { LastOperation = operation, Undo = undo });
            return new(outcome, operation.Error);
        }
        catch (Exception ex) when (JumpListSlotJournalStore.IsStorageFailure(ex))
        { return new(Outcome.Unknown, "結果の記録を保存できませんでした。 " + ex.Message); }
    }

    private SlotRegistrySnapshot ReadRegistry() => new(ReadValue(registry.ReadUser), ReadValue(registry.ReadSystem));

    private static SlotValue ReadValue(Func<SlotValue> read)
    {
        try { return read(); }
        catch (Exception ex) when (IsRegistryFailure(ex)) { return SlotValue.Failed(ex.Message); }
    }

    internal static bool IsRegistryFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or SecurityException or System.ComponentModel.Win32Exception;
}
