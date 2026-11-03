using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;

namespace Launcher.Tests;

[Collection("IPC")]
public class WpfLifecycleTests
{
    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(IntPtr handle, int command);
    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr handle);

    private static async Task WaitUntil(Func<bool> condition)
    {
        var elapsed = Stopwatch.StartNew();
        while (!condition())
        {
            if (elapsed.Elapsed > TimeSpan.FromSeconds(15)) throw new TimeoutException("WPF lifecycle condition timed out.");
            await Task.Delay(50);
        }
    }

    [Fact]
    public async Task RealWpfMigratesLegacySelectionAndRestartsFromNewSettingsWithoutDualWrites()
    {
        var data = IpcIntegrationTests.ChannelData(Path.Combine(IpcIntegrationTests.Root, "artifacts", "test-data", Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(data);
        var legacy = Path.Combine(data, "state.json");
        File.WriteAllText(legacy, "{\"group\":1}");
        var executable = Path.Combine(IpcIntegrationTests.Root, "artifacts", "bin", AppIdentity.Channel, "Launcher",
            IpcIntegrationTests.Configuration, "net10.0-windows", AppIdentity.ExecutableName);
        async Task Run(int expected, bool change)
        {
            var start = new ProcessStartInfo(executable) { UseShellExecute = false };
            start.Environment[AppDataPaths.OverrideVariable] = IpcIntegrationTests.DataOverride(data);
            using var process = Process.Start(start)!;
            string ReadLog()
            {
                var path = Path.Combine(data, "logs", $"ipc-{process.Id}.log");
                if (!File.Exists(path)) return "";
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd();
            }
            try
            {
                await WaitUntil(() =>
                {
                    process.Refresh();
                    Assert.False(process.HasExited);
                    return process.MainWindowHandle != IntPtr.Zero && ReadLog().Contains($"JumpList initialized: group {expected}");
                });
                Assert.Contains(AppIdentity.IsDev ? "Shell registration disabled" : "accepted=4, rejected=0", ReadLog());
                if (change) Assert.Equal(0, await IpcIntegrationTests.InvokeHelper("--next", data));
                Assert.True(process.CloseMainWindow());
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Equal(0, process.ExitCode);
            }
            finally
            {
                if (!process.HasExited) { process.Kill(); await process.WaitForExitAsync(); }
            }
        }
        await Run(1, true);
        var store = new JsonSettingsStore(data, _ => { });
        var afterSwitch = File.ReadAllBytes(store.FilePath);
        Assert.Equal(M2Settings.FirstGroupId, store.Load().Settings!.ActiveGroupId);
        Assert.Equal("{\"group\":1}", File.ReadAllText(legacy));
        await Run(0, false);
        Assert.Equal(afterSwitch, File.ReadAllBytes(store.FilePath));
        Assert.Equal("{\"group\":1}", File.ReadAllText(legacy));
    }

    [Theory]
    [InlineData("{broken", "InvalidJson")]
    [InlineData("{\"schemaVersion\":99}", "UnsupportedVersion")]
    public async Task RealWpfReportsBadSettingsAndExitsWithoutResettingThem(string json, string status)
    {
        var data = IpcIntegrationTests.ChannelData(Path.Combine(IpcIntegrationTests.Root, "artifacts", "test-data", Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(data);
        var settings = Path.Combine(data, "settings.json");
        File.WriteAllText(settings, json);
        var start = new ProcessStartInfo(Path.Combine(IpcIntegrationTests.Root, "artifacts", "bin", AppIdentity.Channel, "Launcher",
            IpcIntegrationTests.Configuration, "net10.0-windows", AppIdentity.ExecutableName)) { UseShellExecute = false };
        start.Environment[AppDataPaths.OverrideVariable] = IpcIntegrationTests.DataOverride(data);
        using var process = Process.Start(start)!;
        try
        {
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(1, process.ExitCode);
            Assert.Equal(json, File.ReadAllText(settings));
            Assert.False(File.Exists(settings + ".bak"));
            Assert.False(File.Exists(Path.Combine(data, "state.json")));
            var log = File.ReadAllText(Path.Combine(data, "logs", $"ipc-{process.Id}.log"));
            Assert.Contains($"Settings load failed: {status}", log);
            Assert.DoesNotContain("JumpList initialized", log);
        }
        finally { if (!process.HasExited) { process.Kill(); await process.WaitForExitAsync(); } }
    }

    [Fact]
    public async Task RealWpfReceivesWhileMinimizedAndClosesDuringPendingRead()
    {
        var output = Path.Combine(IpcIntegrationTests.Root, "artifacts", "bin", AppIdentity.Channel, "Launcher",
            IpcIntegrationTests.Configuration, "net10.0-windows");
        var data = IpcIntegrationTests.ChannelData(Path.Combine(IpcIntegrationTests.Root, "artifacts", "test-data", Guid.NewGuid().ToString("N")));
        var start = new ProcessStartInfo(Path.Combine(output, AppIdentity.ExecutableName))
        {
            UseShellExecute = false
        };
        start.Environment[AppDataPaths.OverrideVariable] = IpcIntegrationTests.DataOverride(data);
        using var process = Process.Start(start)!;
        var log = Path.Combine(data, "logs", $"ipc-{process.Id}.log");
        string ReadLog()
        {
            if (!File.Exists(log)) return "";
            using var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        try
        {
            await WaitUntil(() =>
            {
                process.Refresh();
                Assert.False(process.HasExited, "Launcher exited during startup.");
                return process.MainWindowHandle != IntPtr.Zero && ReadLog().Contains("IPC started");
            });
            Assert.Equal(0, await IpcIntegrationTests.InvokeHelper("--next"));
            Assert.Contains("NEXT -> group 1", ReadLog());
            Assert.Equal(0, await IpcIntegrationTests.InvokeHelper("--prev"));
            Assert.Contains("PREVIOUS -> group 0", ReadLog());

            Assert.True(ShowWindowAsync(process.MainWindowHandle, 6)); // SW_MINIMIZE
            await WaitUntil(() => IsIconic(process.MainWindowHandle));
            Assert.Equal(0, await IpcIntegrationTests.InvokeHelper("--next"));
            Assert.True(IsIconic(process.MainWindowHandle));
            Assert.Equal(2, ReadLog().Split("NEXT -> group 1").Length - 1);

            // Keep a client connected without a message while the real WPF process closes.
            using var pending = new NamedPipeClientStream(".", IpcProtocol.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pending.ConnectAsync(2000);
            Assert.True(process.CloseMainWindow());
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(0, process.ExitCode);
            Assert.Contains("IPC stopped", ReadLog());
            Assert.DoesNotContain("failed", ReadLog(), StringComparison.OrdinalIgnoreCase);
            Assert.Equal(3, await IpcIntegrationTests.InvokeHelper("--next"));
        }
        finally
        {
            if (!process.HasExited)
            {
                process.CloseMainWindow();
                try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
                catch (TimeoutException)
                {
                    process.Kill();
                    await process.WaitForExitAsync();
                }
            }
        }
    }
}
