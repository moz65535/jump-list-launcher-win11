using System.IO;
using System.Text.Json;

namespace Launcher;

public sealed class GroupStateStore(string directory, Action<string> log)
{
    private readonly string file = Path.Combine(directory, "state.json");

    public int Load()
    {
        try
        {
            if (!File.Exists(file)) return 0;
            if (new FileInfo(file).Length > 4096) throw new InvalidDataException("State file is too large.");
            using var document = JsonDocument.Parse(File.ReadAllText(file));
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("group", out var property) ||
                !property.TryGetInt32(out var group) || group is < 0 or > 1)
                throw new InvalidDataException("Invalid saved group.");
            log($"State restored: group {group}");
            return group;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException)
        {
            log($"State load failed; using group 0: {exception.Message}");
            return 0;
        }
    }

    public bool Save(int group)
    {
        if (group is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(group));
        var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(temporary, JsonSerializer.Serialize(new { group }));
            File.Move(temporary, file, true);
            log($"State saved: group {group}");
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            log($"State save failed; runtime group retained: {exception.Message}");
            return false;
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            { log($"State temporary cleanup failed: {exception.Message}"); }
        }
    }
}
