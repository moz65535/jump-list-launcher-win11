using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Threading;

namespace Launcher.Tests;

[Collection("IPC")]
public sealed class DevNavWarmupTests
{
    private static readonly Lazy<string> stub = new(BuildStub);
    private static string BuildStub()
    {
        var root = Path.Combine(IpcIntegrationTests.Root, "artifacts", "warmup-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var source = Path.Combine(root, "WarmupStub.cs");
        File.WriteAllText(source, "using System;using System.Threading;class WarmupStub{static int Main(){int d; if(int.TryParse(Environment.GetEnvironmentVariable(\"JLL_WARMUP_STUB_DELAY\"),out d))Thread.Sleep(Math.Min(15000,Math.Max(0,d)));return Environment.GetEnvironmentVariable(\"JLL_WARMUP_STUB_FAIL\")==\"1\"?7:0;}}");
        var csc = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Microsoft.NET", "Framework64", "v4.0.30319", "csc.exe");
        var info = new ProcessStartInfo(csc) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
        var exe = Path.Combine(root, "JumpNavAsm.exe");
        foreach (var a in new[] { "/nologo", "/target:winexe", "/out:" + exe, source }) info.ArgumentList.Add(a);
        using var build = Process.Start(info)!;
        var text = build.StandardOutput.ReadToEnd() + build.StandardError.ReadToEnd();
        Assert.True(build.WaitForExit(30000)); Assert.True(build.ExitCode == 0, text); return root;
    }
    private static async Task Until(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition()) { Assert.True(clock.ElapsedMilliseconds < 10000); await Task.Delay(10); }
    }
    [Fact]
    public async Task RunsOnceOffCallerThreadWithExactProcessOptionsAndTiming()
    {
        var directory = stub.Value;
        var log = new ConcurrentQueue<string>(); var count = 0;
        var warmup = new DevNavWarmup();
        Process? Start(ProcessStartInfo info)
        {
            Interlocked.Increment(ref count);
            Assert.Equal(Path.Combine(directory, "JumpNavAsm.exe"), info.FileName);
            Assert.True(Path.IsPathFullyQualified(info.FileName)); Assert.Equal("", info.Arguments); Assert.Empty(info.ArgumentList);
            Assert.False(info.UseShellExecute); Assert.True(info.CreateNoWindow);
            Assert.False(info.RedirectStandardInput || info.RedirectStandardOutput || info.RedirectStandardError);
            info.Environment["JLL_WARMUP_STUB_DELAY"] = "80"; return Process.Start(info);
        }
        var first = warmup.StartOnce(directory, log.Enqueue, "1", start: Start);
        var second = warmup.StartOnce(directory, log.Enqueue, "1", start: Start);
        Assert.Same(first, second); await first.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(1, count); Assert.Single(log, x => x.StartsWith("NAV_WARMUP_START "));
        Assert.Contains(log, x => x.Contains("NAV_WARMUP_PROCESS_STARTED") && x.Contains("start_ms=") && x.Contains("helper_pid="));
        Assert.Contains(log, x => x.Contains("NAV_WARMUP_EXIT") && x.Contains("exit_code=0") && x.Contains("elapsed_ms="));
    }
    [Fact]
    public async Task DisabledWarmupIsSkippedWithoutStartingAProcess()
    {
        var log = new ConcurrentQueue<string>();
        await new DevNavWarmup().StartOnce(stub.Value, log.Enqueue, "0", start: _ => throw new Exception("Must not start"));
        Assert.Single(log); Assert.StartsWith("NAV_WARMUP_SKIPPED", log.Single());
    }
    [Fact]
    public async Task MissingAndFailedStartsAreNonfatalAndNeverRetried()
    {
        var log = new ConcurrentQueue<string>();
        await new DevNavWarmup().StartOnce(Path.Combine(stub.Value, "missing"), log.Enqueue, "1");
        Assert.Contains(log, x => x.Contains("helper_missing"));
        var calls = 0; var warmup = new DevNavWarmup();
        Task Run() => warmup.StartOnce(stub.Value, log.Enqueue, "1", start: _ => { calls++; throw new Win32Exception(2); });
        await Run(); await Run(); Assert.Equal(1, calls);
        Assert.Contains(log, x => x.Contains("NAV_WARMUP_FAILED") && x.Contains("start_ms=") && x.Contains("Win32Exception"));
        // Even a disposed/broken diagnostic sink must not fault startup.
        await new DevNavWarmup().StartOnce(stub.Value, _ => throw new ObjectDisposedException("log"), "0");
    }
    [Fact]
    public async Task NonzeroExitAndExitTimeoutAreRecordedWithoutKillingTheOwnedStub()
    {
        var log = new ConcurrentQueue<string>();
        await new DevNavWarmup().StartOnce(stub.Value, log.Enqueue, "1", start: info =>
        { info.Environment["JLL_WARMUP_STUB_FAIL"] = "1"; return Process.Start(info); });
        Assert.Contains(log, x => x.Contains("NAV_WARMUP_EXIT") && x.Contains("exit_code=7"));
        Assert.Contains(log, x => x.Contains("reason=nonzero_exit"));
        var pid = 0;
        await new DevNavWarmup().StartOnce(stub.Value, log.Enqueue, "1", TimeSpan.FromMilliseconds(100), info =>
        { info.Environment["JLL_WARMUP_STUB_DELAY"] = "900"; var p = Process.Start(info)!; pid = p.Id; return p; });
        Assert.Contains(log, x => x.Contains("NAV_WARMUP_TIMEOUT"));
        await Until(() => pid != 0);
        try { using var process = Process.GetProcessById(pid); await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (ArgumentException) { /* Already exited normally. */ }
    }
    [Fact]
    public async Task ElevenSecondProcessCreationDoesNotBlockDispatcherAndTimesOutIndependently()
    {
        var directory = stub.Value; var log = new ConcurrentQueue<string>();
        var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ui = new Thread(() => { ready.SetResult(Dispatcher.CurrentDispatcher); Dispatcher.Run(); }) { IsBackground = true };
        ui.SetApartmentState(ApartmentState.STA); ui.Start(); var dispatcher = await ready.Task;
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        var warmup = new DevNavWarmup(); Task work = Task.CompletedTask; var pid = 0;
        try
        {
            _ = dispatcher.Invoke(() => work = warmup.StartOnce(directory, log.Enqueue, "1", TimeSpan.FromMilliseconds(100), info =>
            {
                Assert.False(dispatcher.CheckAccess()); entered.Set();
                if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Owned fixture gate expired");
                var p = Process.Start(info)!; pid = p.Id; return p;
            }));
            Assert.True(entered.Wait(5000)); await work.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Contains(log, x => x.Contains("NAV_WARMUP_TIMEOUT") && x.Contains("stage=process_start"));
            var delay = Stopwatch.StartNew();
            while (delay.Elapsed < TimeSpan.FromSeconds(11))
            {
                await dispatcher.InvokeAsync(() => { }).Task.WaitAsync(TimeSpan.FromSeconds(1));
                await Task.Delay(100);
            }
        }
        finally
        {
            release.Set();
            await Until(() => log.Any(x => x.Contains("NAV_WARMUP_PROCESS_STARTED") && x.Contains("late=true")));
            dispatcher.BeginInvokeShutdown(DispatcherPriority.Send); Assert.True(ui.Join(5000));
        }
        await Until(() => pid != 0);
        try { using var process = Process.GetProcessById(pid); await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (ArgumentException) { }
    }
    [Fact]
    public async Task MissingNavigationHelperDoesNotPreventTaskConstructionOrWarmupCompletion()
    {
        var directory = Path.Combine(stub.Value, "missing-navigation"); Directory.CreateDirectory(directory);
        var run = Path.Combine(directory, "JumpRunAsm.exe"); File.Copy(Path.Combine(stub.Value, "JumpNavAsm.exe"), run);
        var log = new ConcurrentQueue<string>();
        var tasks = new SampleJumpTasks(run, log.Enqueue).Create(0); Assert.Equal(4, tasks.Count);
        await new DevNavWarmup().StartOnce(directory, log.Enqueue, "1");
        Assert.Contains(log, x => x.Contains("Navigation helper missing")); Assert.Contains(log, x => x.Contains("helper_missing"));
    }
}
