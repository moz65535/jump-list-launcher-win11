using System.IO.Pipes;

namespace Launcher;

internal static class InstanceActivation
{
    public static async Task NotifyAsync()
    {
#if JLL_DEV_NAV_ASM
        await NotifyDevAsync(() => DevMessageTarget.TryActivate(DevNavigationReceiver.ClassName(
            AppIdentity.TestScope is { } scope ? Guid.ParseExact(scope, "N") : null), Environment.ProcessPath!), TimeSpan.FromMilliseconds(2500));
#else
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        using var pipe = new NamedPipeClientStream(".", IpcV2Protocol.PipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous, System.Security.Principal.TokenImpersonationLevel.Identification);
        await pipe.ConnectAsync(timeout.Token);
        await IpcV2Protocol.WriteAsync(pipe, new { type = "hello", requestId = Guid.NewGuid(), client = AppIdentity.DisplayName,
            supportedVersions = new[] { new { major = 2, minor = 0 } } }, timeout.Token);
        using var hello = await IpcV2Protocol.ReadAsync(pipe, new(), timeout.Token);
        var requestId = Guid.NewGuid();
        await IpcV2Protocol.WriteAsync(pipe, new { type = "request", requestId, command = "Activate",
            protocol = new { major = 2, minor = 0 }, payload = new { } }, timeout.Token);
        using var reply = await IpcV2Protocol.ReadAsync(pipe, new(), timeout.Token);
        if (IpcV2Protocol.Text(reply.RootElement, "status") != "accepted")
            throw new InvalidOperationException("The existing instance did not accept activation.");
#endif
    }
#if JLL_DEV_NAV_ASM
    internal static async Task NotifyDevAsync(Func<bool> post, TimeSpan limit)
    {
        // The mutex can be acquired before WPF creates its HWND. Only Activate
        // gets a bounded discovery window; no ACK or fallback process is used.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed < limit)
        {
            if (post()) return;
            await Task.Delay(25);
        }
    }
#endif
}
