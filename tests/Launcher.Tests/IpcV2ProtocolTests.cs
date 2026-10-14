using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Launcher.Tests;

public class IpcV2ProtocolTests
{
    internal static object Hello(Guid? id = null) => new { type = "hello", requestId = id ?? Guid.NewGuid(), supportedVersions = new[] { new { major = 2, minor = 0 } }, client = "JumpCommand" };
    internal static object Request(string command = "NextGroup", Guid? id = null, object? payload = null) =>
        new { type = "request", requestId = id ?? Guid.NewGuid(), command, protocol = new { major = 2, minor = 0 }, payload = payload ?? new { } };
    private static byte[] Raw(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var header = IpcV2Protocol.Frame(new { }).Take(10).ToArray();
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(6), (uint)bytes.Length);
        return header.Concat(bytes).ToArray();
    }
    private sealed class SplitStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(1, buffer.Length)], cancellationToken);
    }
    [Fact]
    public async Task SplitReadsRoundTripHelloAndBigEndianLength()
    {
        var id = Guid.NewGuid();
        var frame = IpcV2Protocol.Frame(Hello(id));
        Assert.Equal(frame.Length - 10, (int)BinaryPrimitives.ReadUInt32BigEndian(frame.AsSpan(6, 4)));
        using var stream = new SplitStream(frame);
        using var document = await IpcV2Protocol.ReadAsync(stream, new(), default);
        Assert.Equal(id, IpcV2Protocol.Hello(document.RootElement).RequestId);
    }
    [Theory]
    [InlineData(0)] [InlineData(4)] [InlineData(5)]
    public async Task BadHeaderIsRejected(int index)
    {
        var frame = IpcV2Protocol.Frame(Hello());
        frame[index] = 99;
        using var stream = new MemoryStream(frame);
        Assert.Equal("InvalidFrame", (await Assert.ThrowsAsync<IpcV2Exception>(() => IpcV2Protocol.ReadAsync(stream, new(), default))).Code);
    }
    [Theory]
    [InlineData(0)] [InlineData(9)] [InlineData(12)]
    public async Task TruncatedFrameIsRejected(int count)
    {
        using var stream = new MemoryStream(IpcV2Protocol.Frame(Hello()).Take(count).ToArray());
        Assert.Equal("InvalidFrame", (await Assert.ThrowsAsync<IpcV2Exception>(() => IpcV2Protocol.ReadAsync(stream, new(), default))).Code);
    }
    [Fact]
    public async Task OversizeIsRejectedBeforeReadingPayload()
    {
        var header = IpcV2Protocol.Frame(Hello()).Take(10).ToArray();
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(6), 65537);
        using var stream = new MemoryStream(header);
        Assert.Equal("PayloadTooLarge", (await Assert.ThrowsAsync<IpcV2Exception>(() => IpcV2Protocol.ReadAsync(stream, new(), default))).Code);
        Assert.Equal(10, stream.Position);
    }
    [Theory]
    [InlineData("{bad")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{\"a\":1,\"a\":2}")]
    [InlineData("{\"a\":{\"b\":1,\"b\":2}}")]
    [InlineData("{\"a\":\"\\ud800\"}")]
    public void BadJsonTypesAndDuplicateKeysAreRejected(string json) =>
        Assert.Equal("InvalidJson", Assert.Throws<IpcV2Exception>(() => IpcV2Protocol.Parse(Encoding.UTF8.GetBytes(json))).Code);
    [Fact]
    public void InvalidUtf8AndDepthAreRejected()
    {
        Assert.Throws<IpcV2Exception>(() => IpcV2Protocol.Parse([0xff]));
        Assert.Throws<IpcV2Exception>(() => IpcV2Protocol.Parse(Encoding.UTF8.GetBytes(new string('[', 20) + "0" + new string(']', 20))));
    }
    [Fact]
    public async Task MaximumPayloadIsAccepted()
    {
        var json = "{\"x\":\"" + new string('a', 65528) + "\"}";
        Assert.Equal(65536, Encoding.UTF8.GetByteCount(json));
        using var stream = new MemoryStream(Raw(json));
        using var result = await IpcV2Protocol.ReadAsync(stream, new(), default);
        Assert.Equal(65528, result.RootElement.GetProperty("x").GetString()!.Length);
    }
    [Theory]
    [InlineData("NextGroup")]
    [InlineData("PreviousGroup")]
    [InlineData("SelectGroup")]
    public void RequestsHaveStableIdsAndEmptyPayload(string command)
    {
        var id = Guid.NewGuid();
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(Request(command, id)));
        Assert.Equal(new IpcRequest(id, command, null), IpcV2Protocol.Request(doc.RootElement));
    }
    [Theory]
    [InlineData("badGuid", "InvalidItemId")]
    [InlineData("path", "ProtocolViolation")]
    [InlineData("arguments", "ProtocolViolation")]
    [InlineData("version", "UnsupportedVersion")]
    [InlineData("requestId", "InvalidRequestId")]
    [InlineData("secondHello", "ProtocolViolation")]
    [InlineData("protocolType", "ProtocolViolation")]
    [InlineData("unknownCommand", "UnsupportedCommand")]
    public void StrictRequestValidation(string kind, string code)
    {
        var node = JsonNode.Parse(JsonSerializer.Serialize(Request("RunItem", payload: new { itemId = Guid.NewGuid() })))!;
        switch (kind)
        {
            case "badGuid": node["payload"]!["itemId"] = "bad"; break;
            case "path": node["payload"]!["path"] = "C:\\bad.exe"; break;
            case "arguments": node["payload"]!["arguments"] = "--bad"; break;
            case "version": node["protocol"]!["minor"] = 1; break;
            case "requestId": node["requestId"] = Guid.Empty; break;
            case "secondHello": node["type"] = "hello"; break;
            case "protocolType": node["protocol"] = "2.0"; break;
            case "unknownCommand": node["command"] = "untrusted\ncommand"; break;
        }
        using var doc = JsonDocument.Parse(node.ToJsonString());
        Assert.Equal(code, Assert.Throws<IpcV2Exception>(() => IpcV2Protocol.Request(doc.RootElement)).Code);
    }
    [Fact]
    public void HelloOnlySelectsAnExplicitCommonVersionAndAllowsMetadata()
    {
        var node = JsonNode.Parse(JsonSerializer.Serialize(Hello()))!;
        node["metadata"] = "future";
        node["supportedVersions"] = JsonNode.Parse("[{\"major\":2,\"minor\":5},{\"major\":2,\"minor\":0}]");
        using var doc = JsonDocument.Parse(node.ToJsonString());
        Assert.Equal(new IpcVersion(2, 0), IpcV2Protocol.Hello(doc.RootElement).SelectedVersion);
    }
    [Theory]
    [InlineData("[{\"major\":1,\"minor\":0}]")]
    [InlineData("[{\"major\":2,\"minor\":1}]")]
    [InlineData("[]")]
    public void HelloRejectsNoCommonVersion(string versions)
    {
        var node = JsonNode.Parse(JsonSerializer.Serialize(Hello()))!;
        node["supportedVersions"] = JsonNode.Parse(versions);
        using var doc = JsonDocument.Parse(node.ToJsonString());
        Assert.Equal("UnsupportedVersion", Assert.Throws<IpcV2Exception>(() => IpcV2Protocol.Hello(doc.RootElement)).Code);
    }
    [Fact]
    public void BusinessBeforeHelloIsRejected()
    {
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(Request()));
        Assert.Equal("ProtocolViolation", Assert.Throws<IpcV2Exception>(() => IpcV2Protocol.Hello(doc.RootElement)).Code);
    }
    [Fact]
    public async Task DeduplicationReturnsCachedResponseAndRejectsDifferentContent()
    {
        var calls = 0;
        var dispatcher = new IpcV2Dispatcher((request, _) => { calls++; return Task.FromResult(IpcReply.Accepted(request.RequestId)); });
        var request = new IpcRequest(Guid.NewGuid(), "NextGroup", null);
        var reply = await dispatcher.DispatchAsync(request, default);
        Assert.Equal(reply, await dispatcher.DispatchAsync(request, default));
        Assert.Equal("InvalidRequestId", (await dispatcher.DispatchAsync(request with { Command = "PreviousGroup" }, default)).Error!.Code);
        Assert.Equal(1, calls);
    }
    [Fact]
    public async Task ProcessingDuplicateAndFullCacheAreBusyWithoutEvictingLiveIds()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dispatcher = new IpcV2Dispatcher(async (request, _) => { started.SetResult(); await finish.Task; return IpcReply.Accepted(request.RequestId); }, capacity: 1);
        var request = new IpcRequest(Guid.NewGuid(), "NextGroup", null);
        var first = dispatcher.DispatchAsync(request, default);
        await started.Task;
        Assert.Equal("Busy", (await dispatcher.DispatchAsync(request, default)).Error!.Code);
        Assert.Equal("Busy", (await dispatcher.DispatchAsync(request with { RequestId = Guid.NewGuid() }, default)).Error!.Code);
        finish.SetResult();
        Assert.Equal(await first, await dispatcher.DispatchAsync(request, default));
    }
    [Fact]
    public async Task DeadlineUncertaintyKeepsStillRunningRequestReserved()
    {
        var calls = 0;
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dispatcher = new IpcV2Dispatcher(async (request, _) => { calls++; await finish.Task; return IpcReply.Accepted(request.RequestId); });
        var request = new IpcRequest(Guid.NewGuid(), "NextGroup", null);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        Assert.Equal("Timeout", (await dispatcher.DispatchAsync(request, deadline.Token)).Error!.Code);
        Assert.Equal("Busy", (await dispatcher.DispatchAsync(request, default)).Error!.Code);
        finish.SetResult();
        IpcReply? final = null;
        for (var i = 0; i < 100; i++)
        {
            final = await dispatcher.DispatchAsync(request, default);
            if (final.Status == "accepted") break;
            await Task.Delay(10);
        }
        Assert.Equal("accepted", final!.Status);
        Assert.Equal(1, calls);
    }
    [Fact]
    public void RunItemSeparatesMissingDisabledAndUnsupportedTargets()
    {
        var settings = M2Settings.Create();
        var groups = new GroupController(settings with { Items = settings.Items.Select((i, n) => i with { Enabled = n != 0, TargetType = TargetType.InternetShortcut }).ToArray() });
        var launches = new ItemLaunchService(_ => throw new InvalidOperationException("Unsupported targets must not start."));
        Assert.Equal("ItemNotFound", IpcV2Dispatcher.RunItem(groups, new(Guid.NewGuid(), "RunItem", Guid.NewGuid()), launches).Error!.Code);
        Assert.Equal("ItemDisabled", IpcV2Dispatcher.RunItem(groups, new(Guid.NewGuid(), "RunItem", settings.Items[0].Id), launches).Error!.Code);
        Assert.Equal("UnsupportedCommand", IpcV2Dispatcher.RunItem(groups, new(Guid.NewGuid(), "RunItem", settings.Items[1].Id), launches).Error!.Code);
    }
    [Fact]
    public void NamesAndIdentityIncludeActualSidAndSession()
    {
        Assert.Equal("JumpListLauncher.S-1-5-21-1.12.v2", IpcV2Protocol.Name("S-1-5-21-1", 12));
        Assert.False(IpcClientIdentity.Matches("other", 12, "same", 12));
        Assert.False(IpcClientIdentity.Matches("same", 13, "same", 12));
        Assert.True(IpcClientIdentity.Matches("same", 12, "same", 12));
        Assert.NotEqual(IpcProtocol.PipeName, IpcV2Protocol.PipeName);
    }
}
