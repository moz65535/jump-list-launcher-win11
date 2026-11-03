using System.Diagnostics;
using System.Security.Principal;

namespace Launcher;

public enum GroupCommand { Next, Previous }

public static class IpcProtocol
{
    public const int MessageSize = 8;
    public static string PipeName
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            using var process = Process.GetCurrentProcess();
            return AppIdentity.V1Name(identity.User!.Value, process.SessionId);
        }
    }

    public static GroupCommand? Parse(ReadOnlySpan<byte> message)
    {
        if (message.SequenceEqual("JLC1NEXT"u8)) return GroupCommand.Next;
        if (message.SequenceEqual("JLC1PREV"u8)) return GroupCommand.Previous;
        return null;
    }
}
