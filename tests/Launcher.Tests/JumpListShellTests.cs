using System.Diagnostics;
using Xunit.Abstractions;

namespace Launcher.Tests;

// Stable: real Explorer registration. Dev: verify that the default policy suppresses registration.
// Requires an interactive Windows session; never count the Dev branch as real Shell verification.
[Collection("IPC")]
public class JumpListShellTests(ITestOutputHelper output)
{
    [Fact]
    public async Task ApplyFailureIsReturnedAsFailAndDoesNotAdvanceOrSaveGroup()
    {
        var data = IpcIntegrationTests.ChannelData(Path.Combine(IpcIntegrationTests.Root, "artifacts", "test-data", Guid.NewGuid().ToString("N")));
        var groups = new GroupController();
        var store = new GroupStateStore(data, _ => { });
        store.Save(0);
        var calls = 0;
        var service = new JumpListService(groups, new SampleJumpTasks(IpcIntegrationTests.Helper), store, _ =>
        {
            if (++calls == 1) throw new InvalidOperationException("Simulated Apply rejection");
        }, _ => { });
        await using var server = new CommandPipeServer((command, token) =>
        {
            service.ChangeGroup(command, token);
            return Task.CompletedTask;
        }, _ => { });
        Assert.Equal(6, await IpcIntegrationTests.InvokeHelper("--next", data));
        Assert.Equal(0, groups.CurrentGroup);
        Assert.Equal(0, store.Load());
        Assert.Equal(0, await IpcIntegrationTests.InvokeHelper("--next", data));
        Assert.Equal(1, groups.CurrentGroup);
        Assert.Equal(1, store.Load());
    }

    private static string ReadLog(string file)
    {
        if (!File.Exists(file)) return "";
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var started = Stopwatch.StartNew();
        while (!condition())
        {
            if (started.Elapsed > TimeSpan.FromSeconds(15)) throw new TimeoutException("Shell registration startup timed out.");
            await Task.Delay(50);
        }
    }

    [Fact]
    public async Task RealShellAppliesSwitchesPersistsAndRestoresAfterRestart()
    {
        var data = IpcIntegrationTests.ChannelData(Path.Combine(IpcIntegrationTests.Root, "artifacts", "m2-shell", IpcIntegrationTests.Configuration, Guid.NewGuid().ToString("N")));
        var executable = Path.Combine(IpcIntegrationTests.Root, "artifacts", "bin", AppIdentity.Channel, "Launcher", IpcIntegrationTests.Configuration, "net10.0-windows", AppIdentity.ExecutableName);
        output.WriteLine("Real Shell test data: " + data);
        async Task Run(int initial, bool first)
        {
            var start = new ProcessStartInfo(executable) { UseShellExecute = false };
            start.Environment[AppDataPaths.OverrideVariable] = IpcIntegrationTests.DataOverride(data);
            using var process = Process.Start(start)!;
            var log = Path.Combine(data, "logs", $"ipc-{process.Id}.log");
            try
            {
                await WaitUntil(() =>
                {
                    process.Refresh();
                    Assert.False(process.HasExited);
                    return process.MainWindowHandle != IntPtr.Zero && ReadLog(log).Contains($"JumpList initialized: group {initial}");
                });
                var initialLog = ReadLog(log);
                Assert.Contains($"AppUserModelID={AppIdentity.Id} HRESULT=0x00000000", initialLog);
                Assert.Contains(AppIdentity.IsDev ? "Shell registration disabled" : "accepted=4, rejected=0", initialLog);
                Assert.DoesNotContain("failed", initialLog, StringComparison.OrdinalIgnoreCase);
                if (first)
                {
                    Assert.Equal(0, await IpcIntegrationTests.InvokeHelper("--next", data));
                    Assert.Contains("JumpList committed: group 1", ReadLog(log));
                    Assert.Equal(M2Settings.SecondGroupId, new JsonSettingsStore(data, _ => { }).Load().Settings!.ActiveGroupId);
                }
                else
                {
                    Assert.False(File.Exists(Path.Combine(data, "state.json")));
                    Assert.Equal(0, await IpcIntegrationTests.InvokeHelper("--prev", data));
                    Assert.Contains("PREVIOUS -> group 0", ReadLog(log));
                    for (var i = 0; i < 12; i++)
                        Assert.Equal(0, await IpcIntegrationTests.InvokeHelper(i % 2 == 0 ? "--next" : "--prev", data));
                    Assert.Equal(M2Settings.FirstGroupId, new JsonSettingsStore(data, _ => { }).Load().Settings!.ActiveGroupId);
                }
                Assert.DoesNotContain("JumpItem rejected", ReadLog(log));
                Assert.DoesNotContain("UNKNOWN", ReadLog(log));
                Assert.Contains("IPC response=JLC1OKAY", ReadLog(log));
                Assert.True(process.CloseMainWindow());
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Equal(0, process.ExitCode);
                Assert.Contains("IPC stopped", ReadLog(log));
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.CloseMainWindow();
                    try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
                    catch (TimeoutException) { process.Kill(); await process.WaitForExitAsync(); }
                }
            }
        }
        await Run(0, true);
        await Run(1, false);
    }
}
