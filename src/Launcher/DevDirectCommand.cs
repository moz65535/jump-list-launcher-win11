using System.Globalization;

namespace Launcher;

internal enum DevStartupKind { Invalid, Normal, Background, ChannelInfo, ClearJumpList, Command }
internal enum DevDirectVerb { Next, Previous, RunItem }
internal sealed record DevStartupInput(DevStartupKind Kind, DevDirectCommand? Command = null);
internal sealed record DevDirectCommand
{
    private DevDirectCommand(DevDirectVerb verb, Guid item) { Verb = verb; ItemId = item; }
    internal DevDirectVerb Verb { get; }
    internal Guid ItemId { get; }
    internal static DevStartupInput Parse(IReadOnlyList<string> args)
    {
        if (args.Count == 0) return new(DevStartupKind.Normal);
        if (args.Count > 2 || args.Any(a => a is null || a.Length > 64) || args.Sum(a => a.Length) > 128)
            return new(DevStartupKind.Invalid);
        if (args[0].Length > 32 || args.Any(a => a.Length == 0 || a.Any(c => char.IsControl(c) || char.IsWhiteSpace(c))))
            return new(DevStartupKind.Invalid);
        if (args.Count == 1)
            return args[0] switch
            {
                "--background" => new(DevStartupKind.Background),
                "--channel-info" => new(DevStartupKind.ChannelInfo),
                "--clear-dev-jumplist" => new(DevStartupKind.ClearJumpList),
                "--next" => new(DevStartupKind.Command, new(DevDirectVerb.Next, default)),
                "--previous" => new(DevStartupKind.Command, new(DevDirectVerb.Previous, default)),
                _ => new(DevStartupKind.Invalid)
            };
        if (args[0] != "--run-item" || args[1].Length != 32 || !args[1].All(char.IsAsciiHexDigit) ||
            !Guid.TryParseExact(args[1], "N", out var id) || id == Guid.Empty) return new(DevStartupKind.Invalid);
        return new(DevStartupKind.Command, new(DevDirectVerb.RunItem, id));
    }
    internal (uint Message, UIntPtr WParam, IntPtr LParam) Wire()
    {
        if (Verb == DevDirectVerb.Next) return (DevNavigationReceiver.NavigationMessage, new UIntPtr(110), IntPtr.Zero);
        if (Verb == DevDirectVerb.Previous) return (DevNavigationReceiver.NavigationMessage, new UIntPtr(112), IntPtr.Zero);
        var text = ItemId.ToString("N");
        var high = ulong.Parse(text[..16], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var low = ulong.Parse(text[16..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return (DevNavigationReceiver.RunItemMessage, new UIntPtr(high), new IntPtr(unchecked((long)low)));
    }
}

internal static class DevDirectClient
{
    internal static async Task<int> ExecuteAsync(DevDirectCommand command, string expectedImage, string className,
        Func<ExistingInstanceObservation>? observe = null,
        Func<DevDirectCommand, string, string, Task<int>>? send = null)
    {
        try
        {
            var state = (observe ?? (() => SingleInstance.ObserveExisting()))();
            if (state != ExistingInstanceObservation.Opened) return (int)state;
            return await (send ?? ((c, image, name) => DevMessageTarget.SendCommandAsync(c, image, name)))(command, expectedImage, className);
        }
        catch { return 74; } // Never enter normal owner/Activate startup on failure.
    }
}
