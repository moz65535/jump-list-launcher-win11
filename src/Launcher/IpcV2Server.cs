using System.ComponentModel;
using System.IO;
using System.IO.Pipes;

namespace Launcher;

public sealed class IpcV2Server : IAsyncDisposable
{
    private readonly NamedPipeServerStream pipe;
    private readonly IpcV2Dispatcher dispatcher;
    private readonly Action<string> log;
    private readonly IpcTimeouts timeouts;
    private readonly CancellationTokenSource stop = new();
    private readonly string expectedSid = IpcV2Protocol.CurrentSid;
    private readonly int expectedSession = IpcV2Protocol.CurrentSession;
    public Task Completion { get; }
    private volatile bool ready;
    public bool Ready { get => ready; set => ready = value; }
    public IpcV2Server(IpcV2Dispatcher dispatcher, Action<string> log, string? name = null, IpcTimeouts? timeouts = null)
    {
        this.dispatcher = dispatcher;
        this.log = log;
        this.timeouts = timeouts ?? new();
        pipe = CommandPipeServer.CreateSecuredPipe(name ?? IpcV2Protocol.PipeName, PipeTransmissionMode.Byte);
        Completion = RunAsync();
    }
    private async Task RunAsync()
    {
        log("IPC v2 started");
        try
        {
            while (!stop.IsCancellationRequested)
            {
                await pipe.WaitForConnectionAsync(stop.Token).ConfigureAwait(false);
                Guid? requestId = null;
                try
                {
                    using var helloDeadline = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                    helloDeadline.CancelAfter(timeouts.Hello);
                    using var helloFrame = await IpcV2Protocol.ReadAsync(pipe, timeouts, helloDeadline.Token).ConfigureAwait(false);
                    try { IpcClientIdentity.Verify(pipe, expectedSid, expectedSession); }
                    catch (Exception error) when (error is UnauthorizedAccessException or Win32Exception)
                    { throw new IpcV2Exception("AccessDenied", "Client token verification failed."); }
                    var hello = IpcV2Protocol.Hello(helloFrame.RootElement);
                    requestId = hello.RequestId;
                    await IpcV2Protocol.WriteAsync(pipe, new { type = "helloResponse", requestId, selectedVersion = hello.SelectedVersion, server = "Launcher", ready = Ready }, helloDeadline.Token).ConfigureAwait(false);
                    using var requestFrame = await IpcV2Protocol.ReadAsync(pipe, timeouts, stop.Token, allowCleanEnd: true).ConfigureAwait(false);
                    try { IpcClientIdentity.Verify(pipe, expectedSid, expectedSession); }
                    catch (Exception error) when (error is UnauthorizedAccessException or Win32Exception)
                    { throw new IpcV2Exception("AccessDenied", "Request token verification failed."); }
                    var request = IpcV2Protocol.Request(requestFrame.RootElement);
                    requestId = request.RequestId;
                    using var responseDeadline = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                    responseDeadline.CancelAfter(timeouts.Response);
                    var reply = Ready ? await dispatcher.DispatchAsync(request, responseDeadline.Token).ConfigureAwait(false)
                        : IpcReply.Reject(requestId, "NotReady", "Launcher initialization is incomplete; no operation started.");
                    log($"IPC v2 request={requestId} command={request.Command} status={reply.Status} code={reply.Error?.Code ?? "None"}");
                    await IpcV2Protocol.WriteAsync(pipe, reply, responseDeadline.Token).ConfigureAwait(false);
                    // No second request is read or dispatched on this connection.
                    using var closing = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                    closing.CancelAfter(timeouts.Response);
                    try
                    {
                        if (await pipe.ReadAsync(new byte[1], closing.Token).ConfigureAwait(false) != 0)
                            log($"IPC v2 request={requestId} code=ProtocolViolation: extra business frame ignored");
                    }
                    catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }
                }
                catch (IpcV2ConnectionClosed) { log("IPC v2 Hello-only connection closed"); }
                catch (IpcV2Exception error)
                {
                    log($"IPC v2 request={error.RequestId ?? requestId} code={error.Code}: {error.Message}");
                    await TryReply(IpcReply.Reject(error.RequestId ?? requestId, error.Code, error.Message)).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested)
                {
                    log($"IPC v2 request={requestId} code=Timeout");
                    await TryReply(IpcReply.Reject(requestId, "Timeout", "Connection deadline expired.")).ConfigureAwait(false);
                }
                catch (IOException error) { log($"IPC v2 request={requestId} connection closed: {error.Message}"); }
                finally { pipe.Disconnect(); }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { log("IPC v2 stopped"); }
    }
    private async Task TryReply(IpcReply reply)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        timeout.CancelAfter(timeouts.Response);
        try { await IpcV2Protocol.WriteAsync(pipe, reply, timeout.Token).ConfigureAwait(false); }
        catch (Exception error) when (error is IOException or OperationCanceledException) { }
    }
    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        try { await Completion.ConfigureAwait(false); }
        finally { pipe.Dispose(); stop.Dispose(); }
    }
}
