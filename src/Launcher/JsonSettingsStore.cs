using System.Collections.Concurrent;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Launcher;

public enum SettingsLoadStatus { Missing, Loaded, InvalidJson, MissingRequired, UnsupportedVersion, InvalidData, TooLarge, IoError, MigrationError }
public sealed record SettingsLoadResult(SettingsLoadStatus Status, LauncherSettings? Settings,
    IReadOnlyList<SettingsError> Errors, LauncherSettings? RecoveryCandidate = null)
{
    public bool Success => Status == SettingsLoadStatus.Loaded;
}
public sealed record SettingsSaveResult(bool Success, IReadOnlyList<SettingsError> Errors);

public interface ISettingsStore
{
    SettingsLoadResult Load();
    SettingsSaveResult Save(LauncherSettings settings);
}

public sealed class JsonSettingsStore : ISettingsStore
{
    // Stores for the same path share the lock, including migration and reads.
    private static readonly ConcurrentDictionary<string, object> Locks = new(StringComparer.OrdinalIgnoreCase);
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };
    private readonly object sync;
    private readonly Action<string> log;
    public string FilePath { get; }
    public string BackupPath => FilePath + ".bak";

    public JsonSettingsStore(string directory, Action<string> log)
    {
        FilePath = Path.GetFullPath(Path.Combine(directory, "settings.json"));
        sync = Locks.GetOrAdd(FilePath, _ => new());
        this.log = log;
    }

    public SettingsLoadResult Load()
    {
        lock (sync) return LoadCore();
    }

    private SettingsLoadResult LoadCore()
    {
        var result = Read(FilePath);
        if (!result.Success)
        {
            var backup = Read(BackupPath);
            if (backup.Status != SettingsLoadStatus.Missing && result.Status == SettingsLoadStatus.Missing)
                result = Failure(SettingsLoadStatus.InvalidData, "$", "Primary settings are missing but a backup exists; explicit recovery is required.");
            if (backup.Success) result = result with { RecoveryCandidate = backup.Settings };
            if (result.Status != SettingsLoadStatus.Missing)
                log($"Settings load failed: {result.Status}; {Describe(result.Errors)}; backup_candidate={result.RecoveryCandidate is not null}");
        }
        return result;
    }

    private static string Describe(IReadOnlyList<SettingsError> errors) =>
        string.Join("; ", errors.Select(e => $"{e.Path}: {e.Message}"));

    private static SettingsLoadResult Failure(SettingsLoadStatus status, string path, string message) =>
        new(status, null, [new(path, status.ToString(), message)]);

    private static SettingsLoadResult Read(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > SettingsValidation.MaximumBytes)
                return Failure(SettingsLoadStatus.TooLarge, "$", "Settings exceed the 4 MiB limit.");
            var bytes = new byte[checked((int)stream.Length)];
            stream.ReadExactly(bytes);
            return Decode(bytes);
        }
        catch (FileNotFoundException) { return new(SettingsLoadStatus.Missing, null, []); }
        catch (DirectoryNotFoundException) { return new(SettingsLoadStatus.Missing, null, []); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        { return Failure(SettingsLoadStatus.IoError, "$", exception.Message); }
    }

    internal static SettingsLoadResult Decode(byte[] bytes)
    {
        JsonDocument document;
        try { document = JsonDocument.Parse(bytes); }
        catch (JsonException exception) { return Failure(SettingsLoadStatus.InvalidJson, exception.Path ?? "$", exception.Message); }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return Failure(SettingsLoadStatus.InvalidData, "$", "Settings must be an object.");
            if (!root.TryGetProperty("schemaVersion", out var version))
                return Failure(SettingsLoadStatus.MissingRequired, "$.schemaVersion", "Required field is missing.");
            if (version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var number)) return Failure(SettingsLoadStatus.InvalidData, "$.schemaVersion", "Version must be an integer.");
            if (number != LauncherSettings.CurrentSchemaVersion)
                return Failure(SettingsLoadStatus.UnsupportedVersion, "$.schemaVersion", $"Unsupported schema version {number}.");
            var duplicate = FindDuplicate(root, "$");
            if (duplicate is not null) return Failure(SettingsLoadStatus.InvalidData, duplicate, "Duplicate JSON property.");
            try
            {
                var settings = JsonSerializer.Deserialize<LauncherSettings>(bytes, JsonOptions)!;
                var errors = SettingsValidation.Validate(settings);
                return errors.Count == 0 ? new(SettingsLoadStatus.Loaded, settings, []) : new(SettingsLoadStatus.InvalidData, null, errors);
            }
            catch (JsonException exception)
            {
                var status = exception.Message.Contains("missing required properties", StringComparison.OrdinalIgnoreCase)
                    ? SettingsLoadStatus.MissingRequired : SettingsLoadStatus.InvalidData;
                return Failure(status, exception.Path ?? "$", exception.Message);
            }
        }
    }

    private static string? FindDuplicate(JsonElement element, string path)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                var child = path + "." + property.Name;
                if (!names.Add(property.Name)) return child;
                var duplicate = FindDuplicate(property.Value, child);
                if (duplicate is not null) return duplicate;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var item in element.EnumerateArray())
            {
                var duplicate = FindDuplicate(item, $"{path}[{index++}]");
                if (duplicate is not null) return duplicate;
            }
        }
        return null;
    }

    public SettingsSaveResult Save(LauncherSettings settings)
    {
        lock (sync)
        {
            var errors = SettingsValidation.Validate(settings);
            if (errors.Count != 0) return SaveFailure(errors);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(settings, JsonOptions);
            if (bytes.Length > SettingsValidation.MaximumBytes)
                return SaveFailure([new("$", "TooLarge", "Settings exceed the 4 MiB limit.")]);
            // Validate the serialized snapshot before any filesystem mutation.
            var snapshot = Decode(bytes);
            if (!snapshot.Success) return SaveFailure(snapshot.Errors);
            var existing = LoadCore();
            if (existing.Status != SettingsLoadStatus.Missing && !existing.Success)
                return SaveFailure(existing.Errors);
            var temporary = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes);
                    stream.Flush(flushToDisk: true);
                }
                if (existing.Success) File.Replace(temporary, FilePath, BackupPath, ignoreMetadataErrors: true);
                else File.Move(temporary, FilePath); // No overwrite, same volume.
                log("Settings saved: schemaVersion=1");
                return new(true, []);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            { return SaveFailure([new("$", "IoError", exception.Message)]); }
            finally
            {
                try { File.Delete(temporary); }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                { log($"Settings temporary cleanup failed: {exception.Message}"); }
            }
        }
    }

    private SettingsSaveResult SaveFailure(IReadOnlyList<SettingsError> errors)
    {
        log($"Settings save failed: {Describe(errors)}");
        return new(false, errors);
    }

    public SettingsLoadResult LoadOrMigrate()
    {
        lock (sync)
        {
            var result = LoadCore();
            if (result.Status != SettingsLoadStatus.Missing) return result;
            var legacy = Path.Combine(Path.GetDirectoryName(FilePath)!, "state.json");
            try
            {
                var group = 0;
                try
                {
                    using var stream = new FileStream(legacy, FileMode.Open, FileAccess.Read, FileShare.Read);
                    if (stream.Length > 4096) throw new InvalidDataException("Legacy state is too large.");
                    using var document = JsonDocument.Parse(stream);
                    var root = document.RootElement;
                    if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("group", out var value) ||
                        value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out group) || group is < 0 or > 1 ||
                        root.EnumerateObject().Count() != 1)
                        throw new InvalidDataException("Legacy state requires one group field with value 0 or 1.");
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
                var settings = M2Settings.Create(group);
                var saved = Save(settings);
                if (!saved.Success) return new(SettingsLoadStatus.MigrationError, null, saved.Errors);
                log($"Settings migration completed: legacy_group={group}; legacy file retained");
                return new(SettingsLoadStatus.Loaded, settings, []);
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
            {
                log($"Settings migration failed: {exception.Message}");
                return Failure(SettingsLoadStatus.MigrationError, "$.legacy", exception.Message);
            }
        }
    }
}
