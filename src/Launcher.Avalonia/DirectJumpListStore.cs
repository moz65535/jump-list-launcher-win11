using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Launcher.AvaloniaApp;

internal enum DirectSettingsStatus { Missing, Loaded, Saved, Invalid, UnsupportedSchema, Conflict, IoFailure }

internal sealed record DirectSettingsSnapshot(DirectJumpListSettings Settings, string? Revision);

internal sealed record DirectSettingsResult(
    DirectSettingsStatus Status, DirectSettingsSnapshot? Snapshot = null, Exception? Error = null);

internal sealed class DirectJumpListStore(string path)
{
    internal const string FileName = "direct-jumplists.json";
    private const int SchemaVersion = 1;

    internal static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        ShellProfile.SettingsDirectory, FileName);

    private readonly string path = Path.GetFullPath(path);

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private sealed record Document(int SchemaVersion, [property: JsonRequired] DirectJumpListSettings Settings);

    internal DirectSettingsResult Load()
    {
        try
        {
            var bytes = ReadCurrent();
            if (bytes is null)
                return new(DirectSettingsStatus.Missing, new(DirectJumpListSettings.Initial(), null));

            return Parse(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(DirectSettingsStatus.IoFailure, Error: ex);
        }
    }

    // Revision must come from a successful load or save. Null denotes an absent file.
    internal DirectSettingsResult Save(DirectJumpListSettings settings, string? expectedRevision)
    {
        try
        {
            settings.Validate();
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new Document(SchemaVersion, settings), Options);
            var saved = new DirectSettingsSnapshot(settings, Revision(bytes));
            string directory = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(directory);
            AtomicLauncherFile.RejectReparsePoint(directory);

            // Keep this sidecar in place so all cooperating writers lock the same file.
            string lockPath = path + ".lock";
            AtomicLauncherFile.RejectReparsePoint(lockPath);
            using var writeGate = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            var observed = ReadCurrent();
            if (observed is not null)
            {
                var current = Parse(observed);
                if (current.Status != DirectSettingsStatus.Loaded)
                    return current;
            }
            if ((observed is null ? null : Revision(observed)) != expectedRevision)
                return new(DirectSettingsStatus.Conflict);

            // Detect an editor that bypassed the writer gate while the candidate was written.
            if (!AtomicLauncherFile.Commit(path, bytes, observed is not null, () =>
            {
                var latest = ReadCurrent();
                return (latest is null ? null : Revision(latest)) == expectedRevision;
            }))
                return new(DirectSettingsStatus.Conflict);
            return new(DirectSettingsStatus.Saved, saved);
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException)
        {
            return new(DirectSettingsStatus.Invalid, Error: ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(DirectSettingsStatus.IoFailure, Error: ex);
        }
    }

    private static DirectSettingsResult Parse(byte[] bytes)
    {
        try
        {
            using var json = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                !json.RootElement.TryGetProperty(nameof(SchemaVersion), out var schema) ||
                schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out int version))
                return new(DirectSettingsStatus.Invalid, Error: new InvalidDataException("設定形式の識別子が不正です。"));
            if (version != SchemaVersion)
                return new(DirectSettingsStatus.UnsupportedSchema);

            var document = json.Deserialize<Document>(Options);
            if (document?.Settings is null)
                throw new InvalidDataException("設定がありません。");
            document.Settings.Validate();
            return new(DirectSettingsStatus.Loaded, new(document.Settings, Revision(bytes)));
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            return new(DirectSettingsStatus.Invalid, Error: ex);
        }
    }

    private byte[]? ReadCurrent()
    {
        try
        {
            AtomicLauncherFile.RejectReparsePoint(Path.GetDirectoryName(path)!);
            AtomicLauncherFile.RejectReparsePoint(path);
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private static string Revision(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
}

internal static class AtomicLauncherFile
{
    internal static bool Commit(string path, byte[] bytes, bool replace, Func<bool>? stillCurrent = null)
    {
        RejectReparsePoint(path);
        string directory = Path.GetDirectoryName(path)!;
        string candidate = Path.Combine(directory, "." + Path.GetFileName(path) + "-" + Guid.NewGuid().ToString("N") + ".tmp");
        string? temp = null;
        try
        {
            using (var stream = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                temp = candidate;
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            if (stillCurrent?.Invoke() == false) return false;
            RejectReparsePoint(path);
            if (replace) File.Replace(temp, path, destinationBackupFileName: null);
            else File.Move(temp, path);
            temp = null;
            return true;
        }
        finally
        {
            if (temp is not null)
            {
                try { File.Delete(temp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    System.Diagnostics.Trace.TraceWarning("Unable to remove settings temporary file: {0}", ex.Message);
                }
            }
        }
    }

    internal static void RejectReparsePoint(string file)
    {
        try
        {
            if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("設定ファイルまたはロックが再解析ポイントです。");
        }
        catch (FileNotFoundException) { }
    }

}
