using System.ComponentModel;
using System.Diagnostics;
using Launcher;

namespace Launcher.Tests;

public class JumpCommandIntegrationTests
{
    private static string Executable => Path.Combine(AppContext.BaseDirectory, "JumpCommand.exe");

    [Fact]
    public async Task VersionReturnsNativeExecutableVersion()
    {
        Assert.Equal("JumpCommand 0.1.0", await JumpCommandClient.GetVersionAsync(Executable));
    }

    [Fact]
    public async Task MissingExecutableReportsFailure()
    {
        await Assert.ThrowsAsync<Win32Exception>(() =>
            JumpCommandClient.GetVersionAsync(Path.Combine(AppContext.BaseDirectory, "missing-" + Guid.NewGuid() + ".exe")));
    }

    [Theory]
    [InlineData("--help", 0, "Usage:", false)]
    [InlineData("--unknown", 2, "Unknown arguments.", true)]
    public async Task NativeCommandHonorsExitCodeAndOutput(string argument, int expectedExit, string text, bool useError)
    {
        var start = new ProcessStartInfo(Executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var output = await outputTask;
        var error = await errorTask;
        Assert.Equal(expectedExit, process.ExitCode);
        Assert.Contains(text, useError ? error : output);
    }
}
