using System.Diagnostics;

namespace Launcher;

public static class JumpCommandClient
{
    public static async Task<string> GetVersionAsync(string executablePath)
    {
        var start = new ProcessStartInfo(executablePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("--version");
        using var process = Process.Start(start)
            ?? throw new InvalidOperationException("JumpCommandを起動できませんでした。");
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var output = await outputTask;
        var error = await errorTask;
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"JumpCommand: exit {process.ExitCode}: {error.Trim()}");
        return output.Trim();
    }
}
