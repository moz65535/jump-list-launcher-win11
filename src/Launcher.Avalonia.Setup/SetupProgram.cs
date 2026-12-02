using System.Runtime.InteropServices;
using System.Security.Principal;

namespace Launcher.AvaloniaApp;

// RETIRED_PENDING_REMOVAL: DEC-001. See docs/DESIGN-DECISIONS.md. Do not extend or reactivate this component.
internal static class SetupProgram
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is not (["install" or "update", _] or ["restore"]))
        {
            Console.Error.WriteLine("Usage: Launcher.Avalonia.Setup.exe install|update <distribution.zip> | restore");
            return 2;
        }
        try
        {
            using var user = WindowsIdentity.GetCurrent();
            uint packageNameLength = 0;
            const int noPackage = 15700;
            if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess ||
                GetCurrentPackageFullName(ref packageNameLength, IntPtr.Zero) != noPackage ||
                !GeneralShellSetup.IsInteractiveUser() ||
                user.Groups?.Contains(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null)) != true)
                throw new InvalidOperationException("Use an unpackaged, non-elevated terminal in your Windows sign-in session.");

            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            if (string.IsNullOrEmpty(local) || string.IsNullOrEmpty(programs))
                throw new InvalidOperationException("The current user's known folders could not be resolved.");
            var paths = new DeploymentPaths(local, programs);
            var deployment = new GeneralDeployment(paths, user.User!, global::LauncherShortcut.Create, global::LauncherShortcut.Read);
            if (args[0] == "restore") deployment.Restore();
            else deployment.InstallOrUpdate(args[1], update: args[0] == "update");
            Console.WriteLine(args[0] == "restore" ? "Previous app restored. Jump List success history cleared." :
                "Setup verified. Jump List success history is empty.");
            return 0;
        }
        catch (UpdateRestoredException ex) { Console.Error.WriteLine(ex.Message); return 3; }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Setup stopped: " + ex.Message);
            return 1;
        }
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern int GetCurrentPackageFullName(ref uint length, IntPtr name);
}
