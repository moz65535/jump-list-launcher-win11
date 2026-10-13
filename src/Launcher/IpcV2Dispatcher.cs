namespace Launcher;

public sealed class IpcV2Dispatcher(Func<IpcRequest, CancellationToken, Task<IpcReply>> dispatch,
    int capacity = 1024, TimeSpan? retention = null, Action<string>? log = null)
{
    private sealed record Entry(IpcRequest Request, DateTimeOffset Created, IpcReply? Reply);
    private readonly Dictionary<Guid, Entry> entries = [];
    private readonly object sync = new();
    public async Task<IpcReply> DispatchAsync(IpcRequest request, CancellationToken token)
    {
        lock (sync)
        {
            var cutoff = DateTimeOffset.UtcNow - (retention ?? TimeSpan.FromMinutes(2));
            foreach (var id in entries.Where(p => p.Value.Reply is not null && p.Value.Created < cutoff).Select(p => p.Key).ToArray()) entries.Remove(id);
            if (entries.TryGetValue(request.RequestId, out var entry))
                return entry.Request != request ? IpcReply.Reject(request.RequestId, "InvalidRequestId", "Request ID reused for different content.")
                    : entry.Reply ?? IpcReply.Reject(request.RequestId, "Busy", "This request is in progress.");
            // Do not evict live/unexpired IDs merely to admit more work.
            if (entries.Count >= capacity) return IpcReply.Reject(request.RequestId, "Busy", "Request cache is full; no operation started.");
            entries.Add(request.RequestId, new(request, DateTimeOffset.UtcNow, null));
        }
        var completion = CompleteAsync(request, token);
        try { return await completion.WaitAsync(token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            // The worker may have started a side effect. Keep its ID reserved until it ends.
            return IpcReply.Reject(request.RequestId, "Timeout", "Response deadline expired; operation outcome may be pending.") with { Status = "failed" };
        }
    }
    private async Task<IpcReply> CompleteAsync(IpcRequest request, CancellationToken token)
    {
        IpcReply reply;
        try { token.ThrowIfCancellationRequested(); reply = await dispatch(request, token).ConfigureAwait(false); }
        catch (OperationCanceledException) { reply = IpcReply.Reject(request.RequestId, "Timeout", "Request processing cancelled; do not automatically resend.") with { Status = "failed" }; }
        catch (Exception error)
        {
            var message = $"IPC v2 request={request.RequestId} command={request.Command} code=InternalError: {error}";
            if (log is not null) log(message); else System.Diagnostics.Trace.WriteLine(message);
            reply = IpcReply.Reject(request.RequestId, "InternalError", "Request processing failed.") with { Status = "failed" };
        }
        lock (sync) entries[request.RequestId] = entries[request.RequestId] with { Reply = reply, Created = DateTimeOffset.UtcNow };
        return reply;
    }

    public static IpcReply ValidateRunItem(GroupController groups, IpcRequest request)
    {
        var item = groups.Settings.Items.SingleOrDefault(i => i.Id == request.ItemId);
        return item is null ? IpcReply.Reject(request.RequestId, "ItemNotFound", "The requested item does not exist.")
            : !item.Enabled ? IpcReply.Reject(request.RequestId, "ItemDisabled", "The requested item is disabled.")
            : IpcReply.Reject(request.RequestId, "UnsupportedCommand", "Item launch service is not implemented in M3-B.");
    }
}
