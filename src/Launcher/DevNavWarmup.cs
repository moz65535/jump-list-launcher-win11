using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace Launcher;

// Dev only. All I/O, logging and process creation run away from the WPF thread.
internal sealed class DevNavWarmup
{
    internal const string DisableVariable = "JLL_DEV_NAV_WARMUP";
    private readonly object sync = new();
    private Task? completion;

    internal Task StartOnce(string directory, Action<string> log, string? enabledValue = null,
        TimeSpan? timeout = null, Func<ProcessStartInfo, Process?>? start = null)
    {
        lock (sync)
            return completion ??= Task.Run(() => ObserveAsync(directory, log,
                enabledValue ?? Environment.GetEnvironmentVariable(DisableVariable),
                timeout ?? TimeSpan.FromSeconds(20), start ?? Process.Start));
    }

    private sealed record Started(Process? Process, double StartMilliseconds, Exception? Error);
    private static string Ms(double value) => value.ToString("F3", CultureInfo.InvariantCulture);

    private static async Task ObserveAsync(string directory, Action<string> log, string? enabled,
        TimeSpan timeout, Func<ProcessStartInfo, Process?> start)
    {
        var clock = Stopwatch.StartNew();
        var launcher = Environment.ProcessId;
        void Write(string value) { try { log(value); } catch { /* App/logger may already be closing. */ } }
        string target = "JumpNavAsm.exe";
        try
        {
            target = Path.Combine(Path.GetFullPath(directory), target);
            var identity = $"launcher_pid={launcher} target=\"{target}\"";
            if (enabled == "0") { Write($"NAV_WARMUP_SKIPPED {identity} enabled=false reason=environment"); return; }
            Write($"NAV_WARMUP_START {identity} enabled=true requested_at={DateTimeOffset.Now:O} timeout_ms={Ms(timeout.TotalMilliseconds)}");
            if (!File.Exists(target)) { Write($"NAV_WARMUP_FAILED {identity} reason=helper_missing elapsed_ms={Ms(clock.Elapsed.TotalMilliseconds)}"); return; }
            var info = new ProcessStartInfo(target)
            {
                UseShellExecute = false, Arguments = "", CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(target)!
            };
            // Process.Start itself cannot be cancelled. Time it on a separate worker
            // so the observer can time out even while native creation is still blocked.
            var creation = Task.Run(() =>
            {
                var started = Stopwatch.GetTimestamp();
                try { return new Started(start(info), Stopwatch.GetElapsedTime(started).TotalMilliseconds, null); }
                catch (Exception error) { return new Started(null, Stopwatch.GetElapsedTime(started).TotalMilliseconds, error); }
            });
            Started result;
            try { result = await creation.WaitAsync(timeout).ConfigureAwait(false); }
            catch (TimeoutException)
            {
                Write($"NAV_WARMUP_TIMEOUT {identity} stage=process_start start_ms=unknown elapsed_ms={Ms(clock.Elapsed.TotalMilliseconds)}");
                _ = ReleaseLateCreationAsync(creation, identity, clock, Write);
                return;
            }
            using var process = result.Process;
            if (result.Error is not null || process is null)
            {
                Write($"NAV_WARMUP_FAILED {identity} stage=process_start start_ms={Ms(result.StartMilliseconds)} reason={result.Error?.GetType().Name ?? "no_process"} elapsed_ms={Ms(clock.Elapsed.TotalMilliseconds)}");
                return;
            }
            var pid = process.Id;
            Write($"NAV_WARMUP_PROCESS_STARTED {identity} helper_pid={pid} start_ms={Ms(result.StartMilliseconds)} elapsed_ms={Ms(clock.Elapsed.TotalMilliseconds)}");
            var remaining = timeout - clock.Elapsed;
            using var deadline = new CancellationTokenSource(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero);
            try { await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                Write($"NAV_WARMUP_TIMEOUT {identity} helper_pid={pid} stage=wait_exit start_ms={Ms(result.StartMilliseconds)} elapsed_ms={Ms(clock.Elapsed.TotalMilliseconds)}");
                return; // Release the handle. Never kill the helper or wait during shutdown.
            }
            Write($"NAV_WARMUP_EXIT {identity} helper_pid={pid} start_ms={Ms(result.StartMilliseconds)} elapsed_ms={Ms(clock.Elapsed.TotalMilliseconds)} exit_code={process.ExitCode}");
            if (process.ExitCode != 0) Write($"NAV_WARMUP_FAILED {identity} reason=nonzero_exit exit_code={process.ExitCode}");
        }
        catch (Exception error)
        { Write($"NAV_WARMUP_FAILED launcher_pid={launcher} target=\"{target}\" reason={error.GetType().Name} elapsed_ms={Ms(clock.Elapsed.TotalMilliseconds)}"); }
    }

    private static async Task ReleaseLateCreationAsync(Task<Started> creation, string identity,
        Stopwatch clock, Action<string> write)
    {
        try
        {
            var result = await creation.ConfigureAwait(false);
            using var process = result.Process;
            if (result.Error is not null || process is null)
            { write($"NAV_WARMUP_FAILED {identity} late=true start_ms={Ms(result.StartMilliseconds)} reason={result.Error?.GetType().Name ?? "no_process"}"); return; }
            write($"NAV_WARMUP_PROCESS_STARTED {identity} late=true helper_pid={process.Id} start_ms={Ms(result.StartMilliseconds)} elapsed_ms={Ms(clock.Elapsed.TotalMilliseconds)}");
            if (process.HasExited)
                write($"NAV_WARMUP_EXIT {identity} late=true helper_pid={process.Id} exit_code={process.ExitCode} elapsed_ms={Ms(clock.Elapsed.TotalMilliseconds)}");
            // If still running, close our handle without another wait or termination.
        }
        catch { /* A late handle/logging failure must not escape the background task. */ }
    }
}
