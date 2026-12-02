
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Launcher.AvaloniaApp;

internal sealed class JumpListSlotJournalStore(string path, string userSid)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    internal string UserSid { get; } = userSid;

    internal FileStream Acquire()
    {
        string directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        AtomicLauncherFile.RejectReparsePoint(directory);
        string lockPath = path + ".lock";
        AtomicLauncherFile.RejectReparsePoint(lockPath);
        return new(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    internal SlotJournal? Load()
    {
        try
        {
            AtomicLauncherFile.RejectReparsePoint(Path.GetDirectoryName(path)!);
            AtomicLauncherFile.RejectReparsePoint(path);
            using var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var result = JsonSerializer.Deserialize<SlotJournal>(input, Json);
            if (result?.SchemaVersion != 1 || result.UserSid != UserSid ||
                !IsValid(result.LastOperation) ||
                (result.Undo is { } undo && (!IsValid(undo) ||
                    undo.Status != SlotOperationStatus.Confirmed || undo.Action == SlotAction.Undo)) ||
                (result.LastOperation.Status == SlotOperationStatus.Confirmed &&
                    result.Undo != (result.LastOperation.Action == SlotAction.Undo ? null : result.LastOperation)))
                throw new InvalidDataException("復元記録の形式または対象ユーザーを確認できません。");
            return result;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        { return null; }
    }

    // All saves are made while the caller holds the same per-user file lock.
    internal void Save(SlotJournal entry) => AtomicLauncherFile.Commit(path,
        JsonSerializer.SerializeToUtf8Bytes(entry, Json), File.Exists(path));

    private static bool IsValid(SlotOperation? operation) => operation is { Id: var id, Before.User.CanRestore: true,
        Before.System: not null, Planned.CanRestore: true } && id != Guid.Empty &&
        operation.StartedUtc != default && operation.Before.CanCompare &&
        operation.Before.User != operation.Planned &&
        (operation.Action != SlotAction.Set || operation.Planned.Number is uint n && JumpListSlotSettings.IsInRange(n)) &&
        (operation.Action != SlotAction.Clear || operation.Planned == SlotValue.Missing) &&
        (operation.Status != SlotOperationStatus.Confirmed || operation.Readback == operation.Planned);

    internal static bool IsStorageFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or System.Security.SecurityException;
}
