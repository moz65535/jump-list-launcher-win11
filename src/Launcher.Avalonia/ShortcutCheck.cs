using System.Runtime.InteropServices;
namespace Launcher.AvaloniaApp;
internal static class ShortcutCheck
{
    internal static void Verify(string shortcut, string executable, string appId)
    {
        // The shared deployment helper checks the actual property store ID and target.
        global::LauncherShortcut.Verify(shortcut, executable, appId);
        object? shell = null, link = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!);
            link = ((dynamic)shell!).CreateShortcut(shortcut);
            if (((string)((dynamic)link).Arguments).Length != 0)
                throw new InvalidDataException("Shortcut arguments must be empty.");
        }
        finally
        {
            if (link is not null) Marshal.FinalReleaseComObject(link);
            if (shell is not null) Marshal.FinalReleaseComObject(shell);
        }
    }
}
