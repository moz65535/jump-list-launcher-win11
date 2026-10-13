using System.Runtime.InteropServices;
using System.Text.Json;

namespace LaunchProbe;

internal static class Program
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size;
        public IntPtr Reserved, Desktop, Title;
        public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public short ShowWindow, ReservedSize;
        public IntPtr ReservedBytes, Input, Output, Error;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern void GetStartupInfoW(out StartupInfo info);
    private static int Main(string[] args)
    {
        if (args.Length < 1) return 2;
        GetStartupInfoW(out var info);
        // One atomic publication per launch; all files are in the test's isolated directory.
        var output = Path.Combine(args[0], $"launch-{Environment.ProcessId}.json");
        var temporary = output + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(new
        {
            arguments = args.Skip(1).ToArray(), directory = Environment.CurrentDirectory,
            flags = info.Flags, showWindow = info.ShowWindow
        }));
        File.Move(temporary, output);
        return 17; // OS acceptance must not depend on the later exit code.
    }
}
