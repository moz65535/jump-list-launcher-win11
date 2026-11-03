using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.IO;
using Microsoft.Win32.SafeHandles;

namespace Launcher;

// Discovery validates the destination, not the sender. Never relax UIPI filters.
internal static class DevMessageTarget
{
    internal sealed record Target(uint Pid, int Session, string Sid, string Image);
    internal interface IApi
    {
        IntPtr FindNext(string className, IntPtr after);
        Target? Inspect(IntPtr hwnd);
        bool Recheck(IntPtr hwnd, uint pid);
        bool Post(IntPtr hwnd, uint message, UIntPtr wParam, IntPtr lParam);
    }
    private sealed class NativeApi : IApi
    {
        public IntPtr FindNext(string className, IntPtr after) => FindWindowExW(new IntPtr(-3), after, className, null);
        public Target? Inspect(IntPtr hwnd)
        {
            try
            {
                if (GetWindowThreadProcessId(hwnd, out var pid) == 0 || pid == 0) return null;
                using var process = Process.GetProcessById(checked((int)pid));
                var image = new StringBuilder(32768); var length = image.Capacity;
                if (!QueryFullProcessImageNameW(process.Handle, 0, image, ref length) ||
                    !OpenProcessToken(process.Handle, 8, out var token)) return null;
                using (token)
                using (var identity = new WindowsIdentity(token.DangerousGetHandle()))
                {
                    if (process.HasExited || identity.User is null || !Recheck(hwnd, pid)) return null;
                    return new(pid, process.SessionId, identity.User.Value, image.ToString());
                }
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
            { return null; }
        }
        public bool Recheck(IntPtr hwnd, uint pid)
        {
            if (!IsWindow(hwnd) || GetWindowThreadProcessId(hwnd, out var again) == 0 || again != pid) return false;
            try { using var process = Process.GetProcessById(checked((int)pid)); return !process.HasExited; }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
        }
        public bool Post(IntPtr hwnd, uint message, UIntPtr wParam, IntPtr lParam) => PostMessageW(hwnd, message, wParam, lParam);
    }
    private static readonly IApi native = new NativeApi();
    private static bool Matches(Target target, string image, int session, string sid) =>
        target.Session == session && string.Equals(target.Sid, sid, StringComparison.Ordinal) &&
        Path.IsPathFullyQualified(target.Image) && string.Equals(target.Image, image, StringComparison.OrdinalIgnoreCase);

    internal static async Task<int> SendCommandAsync(DevDirectCommand command, string expectedImage, string className,
        IApi? api = null, int? session = null, string? sid = null, TimeSpan? limit = null)
    {
        try
        {
            if (!Path.IsPathFullyQualified(expectedImage) || expectedImage.StartsWith("\\\\", StringComparison.Ordinal) ||
                !string.Equals(Path.GetExtension(expectedImage), ".exe", StringComparison.OrdinalIgnoreCase)) return 72;
            // Internal seam accepts only the Dev class or a private scoped variant.
            if (className != DevNavigationReceiver.ProductionClass &&
                !(className.StartsWith(DevNavigationReceiver.ProductionClass + ".test-", StringComparison.Ordinal) &&
                  Guid.TryParseExact(className[(DevNavigationReceiver.ProductionClass.Length + 6)..], "N", out _))) return 72;
            api ??= native;
            session ??= AppSessionIdentity.Session; sid ??= AppSessionIdentity.Sid;
            var deadline = limit ?? TimeSpan.FromMilliseconds(2500);
            if (deadline <= TimeSpan.Zero || deadline > TimeSpan.FromMilliseconds(2500)) return 74;
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed < deadline)
            {
                var after = IntPtr.Zero; var chosen = IntPtr.Zero; Target? chosenTarget = null;
                var seen = new HashSet<IntPtr>(); var mismatch = false; var unverifiable = false;
                while (true)
                {
                    if (clock.Elapsed >= deadline) return 70;
                    var hwnd = api.FindNext(className, after);
                    if (hwnd == IntPtr.Zero) break;
                    if (!seen.Add(hwnd) || seen.Count > 32) return 72;
                    after = hwnd;
                    var target = api.Inspect(hwnd);
                    if (target is null) { unverifiable = true; continue; }
                    if (!Matches(target, expectedImage, session.Value, sid)) { mismatch = true; continue; }
                    if (chosen != IntPtr.Zero) return 72;
                    chosen = hwnd; chosenTarget = target;
                }
                if (unverifiable) return 72;
                if (chosen != IntPtr.Zero)
                {
                    // Validate identity/lifetime again after enumerating all candidates.
                    var current = api.Inspect(chosen);
                    if (current is null || current.Pid != chosenTarget!.Pid ||
                        !Matches(current, expectedImage, session.Value, sid) || !api.Recheck(chosen, current.Pid)) return 72;
                    if (clock.Elapsed >= deadline) return 70;
                    var wire = command.Wire();
                    return api.Post(chosen, wire.Message, wire.WParam, wire.LParam) ? 0 : 71;
                }
                if (mismatch) return 72;
                var remaining = deadline - clock.Elapsed;
                if (remaining > TimeSpan.Zero) await Task.Delay(remaining < TimeSpan.FromMilliseconds(25) ? remaining : TimeSpan.FromMilliseconds(25));
            }
            return 70;
        }
        catch { return 74; }
    }

    internal static bool TryActivate(string className, string expectedImage)
    {
        try
        {
            var hwnd = FindWindowExW(new IntPtr(-3), IntPtr.Zero, className, null);
            if (hwnd == IntPtr.Zero || GetWindowThreadProcessId(hwnd, out var pid) == 0) return false;
            using var process = Process.GetProcessById(checked((int)pid));
            using var ownProcess = Process.GetCurrentProcess();
            if (process.SessionId != ownProcess.SessionId) return false;
            var image = new StringBuilder(32768); var length = image.Capacity;
            if (!QueryFullProcessImageNameW(process.Handle, 0, image, ref length) ||
                !string.Equals(image.ToString(), expectedImage, StringComparison.OrdinalIgnoreCase)) return false;
            if (!OpenProcessToken(process.Handle, 8, out var token)) return false;
            using (token)
            using (var target = new WindowsIdentity(token.DangerousGetHandle()))
            using (var own = WindowsIdentity.GetCurrent())
                if (target.User != own.User) return false;
            if (process.HasExited || !IsWindow(hwnd) || GetWindowThreadProcessId(hwnd, out var again) == 0 || again != pid)
                return false;
            return PostMessageW(hwnd, DevNavigationReceiver.ActivateMessage, UIntPtr.Zero, IntPtr.Zero);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        { return false; }
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string name, string? title);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder name, ref int length);
    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out SafeAccessTokenHandle token);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool PostMessageW(IntPtr hwnd, uint message, UIntPtr wParam, IntPtr lParam);
}
