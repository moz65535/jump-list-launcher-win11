namespace Launcher.AvaloniaApp;

// A cold owner and its warm receiver can share this dispatcher. Request IDs are
// retained for the owner's lifetime, so a response timeout cannot trigger a replay.
internal sealed class DirectCommandDispatcher(DirectShellService service, Action<Item> start, Action activate,
    Action<string>? reportLaunchError = null)
{
    private readonly object sync = new();
    private readonly Dictionary<Guid, (string Command, Task<DirectShellOutcome> Result)> requests = [];
    private Task navigation = Task.CompletedTask;
    private bool stopping;

    internal static bool TryReadEnvelope(string text, out Guid requestId, out string arguments)
    {
        const string prefix = "direct-v1 ";
        requestId = default;
        arguments = "";
        if (!text.StartsWith(prefix, StringComparison.Ordinal) || text.Length <= prefix.Length + 33 ||
            text[prefix.Length + 32] != ' ' ||
            !Guid.TryParseExact(text.AsSpan(prefix.Length, 32), "N", out requestId) || requestId == Guid.Empty)
            return false;
        arguments = text[(prefix.Length + 33)..];
        return true;
    }

    internal bool AcceptEnvelope(string text) => TryReadEnvelope(text, out var id, out var command) &&
        Accept(id, command) is not null;

    internal Task<DirectShellOutcome>? Accept(Guid requestId, string arguments)
    {
        if (requestId == Guid.Empty || !service.Accepts(arguments)) return null;
        lock (sync)
        {
            if (stopping) return null;
            if (requests.TryGetValue(requestId, out var previous))
                return previous.Command == arguments ? previous.Result : null;

            bool navigate = arguments.StartsWith(DirectShellProjection.Previous + " ", StringComparison.Ordinal) ||
                arguments.StartsWith(DirectShellProjection.Next + " ", StringComparison.Ordinal);
            var preceding = navigate ? navigation : Task.CompletedTask;
            var execution = Task.Run(async () =>
            {
                await preceding.ConfigureAwait(false);
                try
                {
                    if (arguments == "--activate")
                    {
                        activate();
                        return DirectShellOutcome.Skipped;
                    }
                    return service.Dispatch(arguments, start, requestId, reportLaunchError);
                }
                catch (Exception)
                {
                    return DirectShellOutcome.Unknown;
                }
            });
            if (navigate) navigation = execution;
            requests.Add(requestId, (arguments, execution));
            return execution;
        }
    }

    internal Task Drain()
    {
        lock (sync) return Task.WhenAll(requests.Values.Select(entry => entry.Result));
    }

    internal Task StopAccepting()
    {
        lock (sync)
        {
            stopping = true;
            return Task.WhenAll(requests.Values.Select(entry => entry.Result));
        }
    }
}
