using System.IO;
using System.IO.Pipes;
using System.Diagnostics;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Launcher;

public sealed class CommandPipeServer : IAsyncDisposable
{
    private readonly NamedPipeServerStream pipe;
    private readonly Func<GroupCommand, CancellationToken, Task> handler;
    private readonly Action<string> log;
    private readonly TimeSpan requestTimeout;
    private readonly CancellationTokenSource stop = new();
    private readonly Task completion;
    public Task Completion => completion;

    public CommandPipeServer(Func<GroupCommand, CancellationToken, Task> handler, Action<string> log,
        string? pipeName = null, TimeSpan? requestTimeout = null)
    {
        this.handler = handler;
        this.log = log;
        this.requestTimeout = requestTimeout ?? TimeSpan.FromMilliseconds(1500);
        if (this.requestTimeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(requestTimeout));
        pipe = CreateSecuredPipe(pipeName ?? IpcProtocol.PipeName);
        completion = RunAsync();
    }

    internal static SecurityIdentifier LogonSid()
    {
        using var identity = WindowsIdentity.GetCurrent();
        // WindowsIdentity.Groups excludes the logon SID. Query TokenLogonSid directly.
        GetTokenInformation(identity.AccessToken, 28, IntPtr.Zero, 0, out var size);
        if (size <= 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (!GetTokenInformation(identity.AccessToken, 28, buffer, size, out _))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            var groups = Marshal.PtrToStructure<TokenGroupsOne>(buffer);
            if (groups.Count != 1 || (groups.Group.Attributes & 0xc0000000) != 0xc0000000)
                throw new InvalidOperationException("The current logon SID is unavailable.");
            return new SecurityIdentifier(groups.Group.Sid);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SidAndAttributes { public IntPtr Sid; public uint Attributes; }
    [StructLayout(LayoutKind.Sequential)]
    private struct TokenGroupsOne { public uint Count; public SidAndAttributes Group; }
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int informationClass,
        IntPtr buffer, int bufferLength, out int returnLength);

    internal static NamedPipeServerStream CreateSecuredPipe(string name, PipeTransmissionMode mode = PipeTransmissionMode.Message)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(true, false);
        security.SetOwner(identity.User!);
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(LogonSid(), PipeAccessRights.FullControl, AccessControlType.Allow));
        try
        {
            return NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1,
                mode, PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance,
                64, 64, security, HandleInheritability.None);
        }
        catch (IOException exception) when ((exception.HResult & 0xffff) == 231)
        {
            throw new InvalidOperationException("A Launcher receiver already owns this pipe.", exception);
        }
    }

    private async Task RunAsync()
    {
        log("IPC started");
        try
        {
            while (!stop.IsCancellationRequested)
            {
                await pipe.WaitForConnectionAsync(stop.Token).ConfigureAwait(false);
                using var request = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                request.CancelAfter(requestTimeout);
                try
                {
                    // One message per connection, max 8 bytes. A ninth byte detects oversize input.
                    var buffer = new byte[IpcProtocol.MessageSize + 1];
                    var count = await pipe.ReadAsync(buffer, request.Token).ConfigureAwait(false);
                    var received = Stopwatch.GetTimestamp();
                    if (count > IpcProtocol.MessageSize || !pipe.IsMessageComplete)
                    {
                        log($"IPC rejected oversized message: size>8");
                        // Do not drain arbitrarily large input. Close without a reply.
                        continue;
                    }
                    var command = count == IpcProtocol.MessageSize && pipe.IsMessageComplete
                        ? IpcProtocol.Parse(buffer.AsSpan(0, count)) : null;
                    byte[] response;
                    if (command is null)
                    {
                        log($"IPC rejected: size={count}, complete={pipe.IsMessageComplete}");
                        response = "JLC1NOPE"u8.ToArray();
                    }
                    else
                    {
                        log($"IPC received: {command.Value}");
                        try
                        {
                            await handler(command.Value, request.Token).ConfigureAwait(false);
                            response = "JLC1OKAY"u8.ToArray();
                        }
                        catch (OperationCanceledException) when (request.IsCancellationRequested) { throw; }
                        catch (Exception exception)
                        {
                            log($"IPC handler failed: {exception}");
                            response = "JLC1FAIL"u8.ToArray();
                        }
                    }
                    await pipe.WriteAsync(response, request.Token).ConfigureAwait(false);
                    log($"IPC response={System.Text.Encoding.ASCII.GetString(response)}, receive_to_response_ms={Stopwatch.GetElapsedTime(received).TotalMilliseconds:F3}");
                    // DisconnectNamedPipe discards unread data. Keep the instance alive until
                    // the client consumes the reply and closes, bounded by the same deadline.
                    var trailing = await pipe.ReadAsync(new byte[1], request.Token).ConfigureAwait(false);
                    if (trailing != 0) log("IPC ignored trailing data");
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
                catch (OperationCanceledException) when (request.IsCancellationRequested)
                {
                    log("IPC request timed out");
                }
                catch (IOException exception) { log($"IPC connection failed: {exception.Message}"); }
                finally
                {
                    // EOF may set IsConnected=false, but the instance still needs Disconnect.
                    pipe.Disconnect();
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { log("IPC stopped"); }
    }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        try { await completion.ConfigureAwait(false); }
        finally { pipe.Dispose(); stop.Dispose(); }
    }
}
