using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace Launcher;

public sealed record IpcTimeouts
{
    public TimeSpan Connect { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan Hello { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan Header { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan Payload { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan Response { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan Startup { get; init; } = TimeSpan.FromSeconds(5);
}
public sealed class IpcV2Exception(string code, string message, Guid? requestId = null) : Exception(message)
{
    public string Code { get; } = code;
    public Guid? RequestId { get; } = requestId;
}
public sealed record IpcVersion(int Major, int Minor);
public sealed record IpcError(string Code, string Message);
public sealed record IpcReply(string Type, Guid? RequestId, IpcVersion Protocol, string Status, IpcError? Error)
{
    public static IpcReply Reject(Guid? id, string code, string message) => new("response", id, new(2, 0), "rejected", new(code, message));
    public static IpcReply Accepted(Guid id) => new("response", id, new(2, 0), "accepted", null);
}
public sealed record IpcRequest(Guid RequestId, string Command, Guid? ItemId);
public sealed record IpcHello(Guid RequestId, IpcVersion SelectedVersion);
internal sealed class IpcV2ConnectionClosed : Exception;

public static class IpcV2Protocol
{
    public const int HeaderSize = 10;
    public const int MaximumPayload = 65536;
    public const int MaximumDepth = 16;
    public static string CurrentSid { get { using var identity = WindowsIdentity.GetCurrent(); return identity.User!.Value; } }
    public static int CurrentSession { get { using var process = Process.GetCurrentProcess(); return process.SessionId; } }
    public static string PipeName => Name(CurrentSid, CurrentSession);
    public static string Name(string sid, int session) => $"JumpListLauncher.{sid}.{session}.v2";
    public static string InstanceName(string sid, int session) => $"Local\\JumpListLauncher.{sid}.{session}.instance";
    public static string GateName(string sid, int session) => $"Local\\JumpListLauncher.{sid}.{session}.startup";
    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, MaxDepth = MaximumDepth };

    public static byte[] Frame(object payload)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, Options);
        if (bytes.Length is 0 or > MaximumPayload) throw new IpcV2Exception("PayloadTooLarge", "Payload size exceeds the limit.");
        var frame = new byte[HeaderSize + bytes.Length];
        "JLP2"u8.CopyTo(frame);
        frame[4] = 2;
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(6, 4), (uint)bytes.Length);
        bytes.CopyTo(frame, HeaderSize);
        return frame;
    }

    public static async Task WriteAsync(Stream stream, object payload, CancellationToken token) =>
        await stream.WriteAsync(Frame(payload), token).ConfigureAwait(false);

    private static async Task ReadExactlyAsync(Stream stream, Memory<byte> data, TimeSpan timeout, CancellationToken token, bool allowCleanEnd = false)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(timeout);
        try
        {
            var offset = 0;
            while (offset < data.Length)
            {
                var count = await stream.ReadAsync(data[offset..], deadline.Token).ConfigureAwait(false);
                if (count == 0)
                {
                    if (allowCleanEnd && offset == 0) throw new IpcV2ConnectionClosed();
                    throw new EndOfStreamException();
                }
                offset += count;
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new IpcV2Exception("Timeout", "Frame read deadline expired."); }
        catch (EndOfStreamException) { throw new IpcV2Exception("InvalidFrame", "Incomplete frame."); }
    }

    public static async Task<JsonDocument> ReadAsync(Stream stream, IpcTimeouts timeouts, CancellationToken token, bool allowCleanEnd = false)
    {
        var header = new byte[HeaderSize];
        await ReadExactlyAsync(stream, header, timeouts.Header, token, allowCleanEnd).ConfigureAwait(false);
        if (!header.AsSpan(0, 4).SequenceEqual("JLP2"u8) || header[4] != 2 || header[5] != 0)
            throw new IpcV2Exception("InvalidFrame", "Invalid magic, version or flags.");
        var length = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(6, 4));
        if (length > MaximumPayload) throw new IpcV2Exception("PayloadTooLarge", "Payload exceeds 64 KiB.");
        if (length == 0) throw new IpcV2Exception("InvalidJson", "Empty JSON payload.");
        var payload = new byte[(int)length];
        await ReadExactlyAsync(stream, payload, timeouts.Payload, token).ConfigureAwait(false);
        return Parse(payload);
    }

    public static JsonDocument Parse(byte[] payload)
    {
        if (payload.Length > MaximumPayload) throw new IpcV2Exception("PayloadTooLarge", "Payload exceeds 64 KiB.");
        JsonDocument? document = null;
        try
        {
            _ = new UTF8Encoding(false, true).GetString(payload);
            document = JsonDocument.Parse(payload, new() { MaxDepth = MaximumDepth });
            Duplicates(document.RootElement);
            if (document.RootElement.ValueKind != JsonValueKind.Object) throw new IpcV2Exception("InvalidJson", "JSON root must be an object.");
            return document;
        }
        catch (Exception exception) when (exception is JsonException or DecoderFallbackException or InvalidOperationException or IpcV2Exception)
        {
            document?.Dispose();
            if (exception is IpcV2Exception) throw;
            throw new IpcV2Exception("InvalidJson", "Invalid UTF-8, JSON or JSON depth.");
        }
    }
    private static void Duplicates(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in element.EnumerateObject())
            {
                if (!keys.Add(field.Name)) throw new IpcV2Exception("InvalidJson", "Duplicate JSON key.");
                Duplicates(field.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.String) _ = element.GetString();
        else if (element.ValueKind == JsonValueKind.Array) foreach (var item in element.EnumerateArray()) Duplicates(item);
    }
    private static JsonElement Field(JsonElement element, string key)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(key, out var value))
            throw new IpcV2Exception("ProtocolViolation", $"Missing or invalid {key}.");
        return value;
    }
    public static string Text(JsonElement element, string key)
    {
        var field = Field(element, key);
        if (field.ValueKind != JsonValueKind.String) throw new IpcV2Exception("ProtocolViolation", $"Invalid {key} type.");
        return field.GetString()!;
    }
    public static Guid Id(JsonElement element, string key, string error)
    {
        if (!element.TryGetProperty(key, out var field) || field.ValueKind != JsonValueKind.String ||
            !Guid.TryParseExact(field.GetString(), "D", out var id) || id == Guid.Empty)
            throw new IpcV2Exception(error, $"{key} must be a nonempty canonical GUID.");
        return id;
    }
    private static IpcVersion Version(JsonElement element)
    {
        Exact(element, "major", "minor");
        var major = Field(element, "major");
        var minor = Field(element, "minor");
        if (major.ValueKind != JsonValueKind.Number || minor.ValueKind != JsonValueKind.Number ||
            !major.TryGetInt32(out var m) || !minor.TryGetInt32(out var n) || m < 0 || n < 0)
            throw new IpcV2Exception("UnsupportedVersion", "Invalid version.");
        return new(m, n);
    }
    private static void Exact(JsonElement element, params string[] keys)
    {
        if (element.ValueKind != JsonValueKind.Object || element.EnumerateObject().Any(p => !keys.Contains(p.Name, StringComparer.Ordinal)))
            throw new IpcV2Exception("ProtocolViolation", "Unexpected fields.");
        foreach (var key in keys) _ = Field(element, key);
    }
    public static IpcHello Hello(JsonElement element)
    {
        if (Text(element, "type") != "hello") throw new IpcV2Exception("ProtocolViolation", "Hello must be first.");
        var id = Id(element, "requestId", "InvalidRequestId");
        try
        {
            // Hello metadata may be extended; command and payload objects remain strict.
            if (Text(element, "client").Length > 128) throw new IpcV2Exception("ProtocolViolation", "Client name too long.");
            var versions = Field(element, "supportedVersions");
            if (versions.ValueKind != JsonValueKind.Array || versions.GetArrayLength() is 0 or > 16)
                throw new IpcV2Exception("UnsupportedVersion", "Invalid supported versions.");
            var common = versions.EnumerateArray().Select(Version).Where(v => v.Major == 2 && v.Minor == 0).FirstOrDefault();
            return common is null ? throw new IpcV2Exception("UnsupportedVersion", "No common version.") : new(id, common);
        }
        catch (IpcV2Exception error) { throw new IpcV2Exception(error.Code, error.Message, id); }
    }
    public static IpcRequest Request(JsonElement element)
    {
        var id = Id(element, "requestId", "InvalidRequestId");
        try
        {
            Exact(element, "type", "requestId", "command", "protocol", "payload");
            if (Text(element, "type") != "request") throw new IpcV2Exception("ProtocolViolation", "Expected one business request.");
            if (Version(Field(element, "protocol")) != new IpcVersion(2, 0)) throw new IpcV2Exception("UnsupportedVersion", "Request version differs from negotiation.");
            var command = Text(element, "command");
            if (command is not ("NextGroup" or "PreviousGroup" or "RunItem" or "SelectGroup"))
                throw new IpcV2Exception("UnsupportedCommand", "Command is not implemented.");
            var payload = Field(element, "payload");
            if (command == "RunItem")
            {
                Exact(payload, "itemId");
                return new(id, command, Id(payload, "itemId", "InvalidItemId"));
            }
            Exact(payload);
            return new(id, command, null);
        }
        catch (IpcV2Exception error) { throw new IpcV2Exception(error.Code, error.Message, id); }
    }
}
