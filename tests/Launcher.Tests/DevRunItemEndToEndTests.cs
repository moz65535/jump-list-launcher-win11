using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Launcher.Tests;

// Every executable, receiver, setting and launch target is an isolated fixture.
[Collection("IPC")]
public sealed class DevRunItemEndToEndTests
{
    private static async Task Until(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition()) { Assert.True(clock.Elapsed < TimeSpan.FromSeconds(60)); await Task.Delay(20); }
    }
    private static async Task Invoke(string exe, params string[] args)
    {
        var start = new ProcessStartInfo(exe) { UseShellExecute = false };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
        Assert.Equal(0, process.ExitCode);
    }
    [Fact]
    public async Task ScopedLauncherRunsOnlyRegisteredProbeActivatesSingleInstanceAndNavigatesWithoutPipes()
    {
        var root = IpcIntegrationTests.Root; var scope = Guid.NewGuid();
        var scopeText = scope.ToString("N");
        var fixture = Path.Combine(root, "artifacts", "runitem-tests", scopeText);
        Directory.CreateDirectory(fixture);
        var output = Path.Combine(root, "artifacts", "bin", "Dev", "Launcher", IpcIntegrationTests.Configuration, "net10.0-windows");
        var app = Path.Combine(output, "JumpListLauncher.Dev.exe");
        var data = Path.Combine(Path.GetTempPath(), "JumpListLauncher-Channels", scopeText, "Dev");
        Directory.CreateDirectory(data);
        var basis = M2Settings.Create();
        var id = Guid.NewGuid(); var disabled = Guid.NewGuid();
        var item = basis.Items[0] with { Id = id, Target = Path.Combine(AppContext.BaseDirectory, "LaunchProbe", "LaunchProbe.exe"),
            Arguments = "\"" + fixture + "\"", WorkingDirectory = fixture };
        Assert.True(new JsonSettingsStore(data, _ => { }).Save(basis with { Items = [item, item with { Id = disabled, Enabled = false }] }).Success);
        // Build only scoped senders. RunItem's destination image remains the actual isolated Dev app.
        foreach (var script in new[] { "Build-DevRunAsm.ps1", "Build-DevNavAsm.ps1" })
        {
            var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-File", Path.Combine(root, "scripts", script), "-Configuration", "Release", "-TestScope", scopeText }) start.ArgumentList.Add(arg);
            if (script == "Build-DevRunAsm.ps1") { start.ArgumentList.Add("-TestReceiverName"); start.ArgumentList.Add("JumpListLauncher.Dev.exe"); }
            using var build = Process.Start(start)!; var stdout = build.StandardOutput.ReadToEndAsync(); var stderr = build.StandardError.ReadToEndAsync();
            await build.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(90)); Assert.True(build.ExitCode == 0, await stdout + await stderr);
        }
        var run = Path.Combine(output, "JumpRunAsm.test-" + scopeText + ".exe");
        File.Copy(Path.Combine(fixture, "bin", "JumpRunAsm.exe"), run);
        var nav = Path.Combine(root, "artifacts", "navigation-tests", scopeText, "bin", "JumpNavAsm.exe");
        await Invoke(run, "--run-item", id.ToString("N")); Assert.Empty(Directory.GetFiles(fixture, "launch-*.json"));
        Process StartApp()
        {
            var start = new ProcessStartInfo(app) { UseShellExecute = false, ArgumentList = { "--background" } };
            start.Environment[AppIdentity.SandboxVariable] = scopeText;
            start.Environment[DevNavWarmup.DisableVariable] = "1";
            return Process.Start(start)!;
        }
        using var owner = StartApp();
        var logPath = Path.Combine(data, "logs", $"ipc-{owner.Id}.log");
        string Log()
        {
            if (!File.Exists(logPath)) return "";
            using var stream = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream); return reader.ReadToEnd();
        }
        try
        {
            await Until(() => { owner.Refresh(); Assert.False(owner.HasExited); return owner.MainWindowHandle != IntPtr.Zero && FindWindowExW(new(-3), IntPtr.Zero, DevNavigationReceiver.ClassName(scope), null) != IntPtr.Zero; });
            Assert.Contains("Shell registration disabled", Log()); Assert.True(IsIconic(owner.MainWindowHandle));
            await Until(() => Log().Contains("NAV_WARMUP_EXIT") || Log().Contains("NAV_WARMUP_TIMEOUT") || Log().Contains("NAV_WARMUP_FAILED"));
            Assert.Equal(1, Log().Split("NAV_WARMUP_START ").Length - 1);
            await Invoke(run, "--run-item", disabled.ToString("N"));
            await Invoke(run, "--run-item", Guid.Empty.ToString("N"));
            await Invoke(run, "--run-item", Guid.NewGuid().ToString("N"));
            await Until(() => Log().Contains("ItemDisabled") && Log().Contains("InvalidItemId") && Log().Contains("ItemNotFound"));
            Assert.Empty(Directory.GetFiles(fixture, "launch-*.json"));
            await Invoke(run, "--run-item", id.ToString("N"));
            await Until(() => Directory.GetFiles(fixture, "launch-*.json").Length == 1 && Log().Contains($"RunItem {id:N}: accepted"));
            using (var second = StartApp()) { await second.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15)); Assert.Equal(0, second.ExitCode); }
            await Until(() => Log().Contains("Instance activation requested") && !IsIconic(owner.MainWindowHandle));
            Assert.False(owner.HasExited);
            await Invoke(nav, "n"); await Until(() => Log().Contains("NEXT -> group 1"));
            await Invoke(nav, "p"); await Until(() => Log().Contains("PREVIOUS -> group 0"));
            Assert.DoesNotContain("IPC v2 ready", Log()); Assert.DoesNotContain("IPC started", Log());
            Assert.True(owner.CloseMainWindow()); await owner.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15)); Assert.Equal(0, owner.ExitCode);
            await Invoke(run, "--run-item", id.ToString("N")); Assert.Single(Directory.GetFiles(fixture, "launch-*.json"));
            File.WriteAllText(Path.Combine(fixture, "e2e.log"), Log());
        }
        finally
        {
            if (!owner.HasExited)
            {
                owner.CloseMainWindow();
                try { await owner.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
                catch (TimeoutException) { owner.Kill(); await owner.WaitForExitAsync(); } // Owned isolated fixture only.
            }
        }
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string name, string? title);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool IsIconic(IntPtr hwnd);
}
