using System.IO.Pipes;
using System.Text;

namespace Launcher.AvaloniaApp;

internal readonly record struct IpcCommand(string Verb, Guid? ItemId)
{
    internal static bool TryParse(string text, out IpcCommand command)
    {
        command = default;
        if (text is "activate" or "next" or "previous") { command = new(text, null); return true; }
        const string prefix = "run-item ";
        if (text.StartsWith(prefix, StringComparison.Ordinal) && text.Length == prefix.Length + 32 &&
            Guid.TryParseExact(text[prefix.Length..], "N", out var id) && id != Guid.Empty)
        { command = new("run-item", id); return true; }
        return false;
    }
}

// Current-user-only named pipe, scoped to this Windows session; not the Dev HWND protocol.
internal enum DirectIpcReceipt { Unsubmitted, Rejected, Accepted, Unknown }

internal sealed class AppIpc : IAsyncDisposable
{
    private readonly object admission = new();
    private readonly CancellationTokenSource stopping = new();
    private bool stopped;
    private readonly Task listener;
    private readonly Action<Action> post;
    private readonly Action<IpcCommand> receive;
    private readonly Func<string, bool>? acceptDirect;
    private int disposed;
    internal string PipeName { get; }

    internal AppIpc(string pipeName, Action<Action> post, Action<IpcCommand> receive,
        Func<string, bool>? acceptDirect = null)
    {
        if (!pipeName.StartsWith(Program.IpcName + ".", StringComparison.Ordinal)) throw new ArgumentException("Invalid PoC pipe name");
        PipeName = pipeName; this.post = post; this.receive = receive;
        this.acceptDirect = acceptDirect;
        listener = ListenAsync();
    }

    private async Task ListenAsync()
    {
        while (!stopping.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(stopping.Token).ConfigureAwait(false);
                using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
                requestTimeout.CancelAfter(TimeSpan.FromSeconds(2));
                var buffer = new byte[acceptDirect is null ? 128 : 256]; var count = 0; var terminated = false;
                while (count < buffer.Length)
                {
                    var n = await pipe.ReadAsync(buffer.AsMemory(count, 1), requestTimeout.Token).ConfigureAwait(false);
                    if (n == 0) break;
                    if (buffer[count] == (byte)'\n') { terminated = true; break; }
                    if (buffer[count] < 0x20 || buffer[count] > 0x7e) { count = buffer.Length; break; }
                    count++;
                }
                bool accepted = terminated && TryAccept(Encoding.ASCII.GetString(buffer, 0, count));
                await pipe.WriteAsync(new byte[] { accepted ? (byte)1 : (byte)0 }, stopping.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested) { break; }
            catch (OperationCanceledException) { }
            catch (IOException) { }
        }
    }

    private bool TryAccept(string message)
    {
        lock (admission)
        {
            if (stopped) return false;
            if (IpcCommand.TryParse(message, out var command) &&
                (acceptDirect is null || command.Verb == "activate"))
            {
                post(() => { if (Volatile.Read(ref disposed) == 0) receive(command); });
                return true;
            }
            return acceptDirect?.Invoke(message) == true;
        }
    }

    internal void StopListening()
    {
        lock (admission)
        {
            if (stopped) return;
            stopped = true;
            stopping.Cancel();
        }
    }

    internal static async Task<bool> SendAsync(string pipeName, string message, CancellationToken cancellation)
    {
        if (!pipeName.StartsWith(Program.IpcName + ".", StringComparison.Ordinal)) return false;
        if (!IpcCommand.TryParse(message, out _)) return false;
        await using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(cancellation);
        await pipe.WriteAsync(Encoding.ASCII.GetBytes(message + "\n"), cancellation);
        var reply = new byte[1]; return await pipe.ReadAsync(reply, cancellation) == 1 && reply[0] == 1;
    }

    internal static async Task<DirectIpcReceipt> SendDirectAsync(string pipeName, Guid requestId,
        string arguments, CancellationToken cancellation)
    {
        if (!pipeName.StartsWith(Program.IpcName + ".", StringComparison.Ordinal) || requestId == Guid.Empty ||
            arguments.Length > 200 || arguments.Any(character => character < 0x20 || character > 0x7e))
            return DirectIpcReceipt.Rejected;
        await using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        bool submitted = false;
        try
        {
            // Wait for the elected owner to start listening before sending the
            // first byte. Once submission begins, a lost reply is ambiguous.
            await pipe.ConnectAsync(cancellation);
            cancellation.ThrowIfCancellationRequested();
            submitted = true;
            await pipe.WriteAsync(Encoding.ASCII.GetBytes($"direct-v1 {requestId:N} {arguments}\n"), cancellation);
            var reply = new byte[1];
            if (await pipe.ReadAsync(reply, cancellation) != 1) return DirectIpcReceipt.Unknown;
            return reply[0] switch { 0 => DirectIpcReceipt.Rejected, 1 => DirectIpcReceipt.Accepted, _ => DirectIpcReceipt.Unknown };
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            return submitted ? DirectIpcReceipt.Unknown : DirectIpcReceipt.Unsubmitted;
        }
    }

    public async ValueTask DisposeAsync()
    {
        StopListening();
        bool disposeSource = Interlocked.Exchange(ref disposed, 1) == 0;
        try { await listener.ConfigureAwait(false); }
        finally { if (disposeSource) stopping.Dispose(); }
    }
}
