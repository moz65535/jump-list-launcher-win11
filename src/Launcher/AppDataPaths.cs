using System.IO;

namespace Launcher;

public static class AppDataPaths
{
    // A concrete test consumer launches the real WPF process with isolated state/log files.
    internal const string OverrideVariable = "JUMPLIST_LAUNCHER_DATA_DIRECTORY";
    public static string DirectoryPath
    {
        get
        {
            var testDirectory = Environment.GetEnvironmentVariable(OverrideVariable);
            if (!string.IsNullOrEmpty(testDirectory))
            {
                if (!Path.IsPathFullyQualified(testDirectory))
                    throw new InvalidOperationException("The data directory override must be absolute.");
                return testDirectory;
            }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JumpListLauncher");
        }
    }
}
