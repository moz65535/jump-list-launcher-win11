using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Launcher.Tests;

[Collection("IPC")]
public sealed class DevNavigationReceiverTests
{
    private sealed class Ui : IDisposable
    {
        private readonly Thread thread;
        private readonly TaskCompletionSource<Dispatcher> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Dispatcher Dispatcher => ready.Task.GetAwaiter().GetResult();
        public Ui()
        {
            thread = new Thread(() => { ready.SetResult(System.Windows.Threading.Dispatcher.CurrentDispatcher); System.Windows.Threading.Dispatcher.Run(); });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
        }
        public void Dispose()
        {
            Dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
            Assert.True(thread.Join(TimeSpan.FromSeconds(10)));
        }
    }

    private static async Task<string> BuildScopedHelper(Guid scope)
    {
        var root = IpcIntegrationTests.Root;
        var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = root,
            RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-File", Path.Combine(root, "scripts", "Build-DevNavAsm.ps1"),
                     "-Configuration", "Release", "-TestScope", scope.ToString("N") }) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(90));
        var buildLog = await output + Environment.NewLine + await errors;
        var logDirectory = Path.Combine(root, "artifacts", "navigation-tests", scope.ToString("N"));
        Directory.CreateDirectory(logDirectory);
        File.WriteAllText(Path.Combine(logDirectory, "build.log"), buildLog);
        Assert.True(process.ExitCode == 0, buildLog);
        return Path.Combine(root, "artifacts", "navigation-tests", scope.ToString("N"), "bin", "JumpNavAsm.exe");
    }

    private static async Task Invoke(string helper, string? argument)
    {
        var info = new ProcessStartInfo(helper) { UseShellExecute = false };
        if (argument is not null) info.ArgumentList.Add(argument);
        using var process = Process.Start(info)!;
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(0, process.ExitCode);
    }

    private static async Task Eventually(Func<bool> condition)
    {
        var timer = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(timer.Elapsed < TimeSpan.FromSeconds(15), "Scoped receiver did not reach expected state");
            await Task.Delay(10);
        }
    }

    private static IntPtr FindOwned(Guid scope)
    {
        var hwnd = FindWindowExW(new IntPtr(-3), IntPtr.Zero, DevNavigationReceiver.ClassName(scope), null);
        Assert.NotEqual(IntPtr.Zero, hwnd);
        GetWindowThreadProcessId(hwnd, out var owner);
        Assert.Equal((uint)Environment.ProcessId, owner);
        return hwnd;
    }

    [Fact]
    public async Task ScopedMessageWindowValidatesDispatchesDisposesAndRecreates()
    {
        var scope = Guid.NewGuid();
        var helper = await BuildScopedHelper(scope);
        await Invoke(helper, "n"); // No scoped HWND; never searches the product class.
        using var ui = new Ui();
        var calls = new ConcurrentQueue<(GroupCommand Command, int Thread)>();
        var logs = new ConcurrentQueue<string>();
        DevNavigationReceiver Create() => DevNavigationReceiver.TryCreate(ui.Dispatcher, (command, _) =>
        {
            Assert.True(ui.Dispatcher.CheckAccess());
            calls.Enqueue((command, Environment.CurrentManagedThreadId));
            return Task.CompletedTask;
        }, logs.Enqueue, scope)!;
        var receiver = ui.Dispatcher.Invoke(Create);
        Assert.NotNull(receiver);
        try
        {
            var hwnd = FindOwned(scope);
            await Invoke(helper, "n"); await Eventually(() => calls.Count == 1);
            await Invoke(helper, "p"); await Eventually(() => calls.Count == 2);
            GC.Collect(); GC.WaitForPendingFinalizers();
            await Invoke(helper, "n"); await Eventually(() => calls.Count == 3);
            Assert.Equal(new[] { GroupCommand.Next, GroupCommand.Previous, GroupCommand.Next }, calls.Select(c => c.Command));
            Assert.Single(calls.Select(c => c.Thread).Distinct());
            Assert.Null(ui.Dispatcher.Invoke(() => DevNavigationReceiver.TryCreate(ui.Dispatcher, (_, _) => Task.CompletedTask, logs.Enqueue, scope)));
            foreach (var value in new ulong[] { 0, 78, 80, 118, 0x10000006e })
                Assert.True(PostMessageW(hwnd, DevNavigationReceiver.NavigationMessage, new UIntPtr(value), IntPtr.Zero));
            Assert.True(PostMessageW(hwnd, DevNavigationReceiver.NavigationMessage, new UIntPtr(110), new IntPtr(1)));
            await Task.Delay(150);
            Assert.Equal(3, calls.Count);
            ui.Dispatcher.Invoke(() => { Assert.True(PostMessageW(hwnd, DevNavigationReceiver.NavigationMessage, new UIntPtr(110), IntPtr.Zero)); receiver.Dispose(); });
            Assert.Equal(IntPtr.Zero, FindWindowExW(new IntPtr(-3), IntPtr.Zero, DevNavigationReceiver.ClassName(scope), null));
            await Invoke(helper, "p");
            await Task.Delay(100);
            Assert.Equal(3, calls.Count);
            receiver = ui.Dispatcher.Invoke(Create);
            Assert.NotNull(receiver); FindOwned(scope);
            await Invoke(helper, "p"); await Eventually(() => calls.Count == 4);
        }
        finally { ui.Dispatcher.Invoke(receiver.Dispose); }
    }

    [Fact]
    public async Task ReceiverUsesExistingGroupTransactionWithoutRealShellOrSettings()
    {
        using var ui = new Ui();
        var groups = new GroupController();
        var directory = Path.Combine(IpcIntegrationTests.Root, "artifacts", "navigation-tests", Guid.NewGuid().ToString("N"));
        var store = new GroupStateStore(directory, _ => { });
        var applies = 0;
        var service = new JumpListService(groups, new SampleJumpTasks(IpcIntegrationTests.Helper), store,
            _ => { Assert.True(ui.Dispatcher.CheckAccess()); applies++; }, _ => { });
        var scope = Guid.NewGuid();
        var receiver = ui.Dispatcher.Invoke(() => DevNavigationReceiver.TryCreate(ui.Dispatcher, (command, token) =>
        {
            service.ChangeGroup(command, token); return Task.CompletedTask;
        }, _ => { }, scope));
        Assert.NotNull(receiver);
        try
        {
            var hwnd = FindOwned(scope);
            Assert.True(PostMessageW(hwnd, DevNavigationReceiver.NavigationMessage, new UIntPtr(110), IntPtr.Zero));
            await Eventually(() => ui.Dispatcher.Invoke(() => groups.CurrentGroup == 1));
            Assert.True(PostMessageW(hwnd, DevNavigationReceiver.NavigationMessage, new UIntPtr(112), IntPtr.Zero));
            await Eventually(() => ui.Dispatcher.Invoke(() => groups.CurrentGroup == 0));
            Assert.Equal(2, applies); Assert.Equal(0, store.Load());
        }
        finally { ui.Dispatcher.Invoke(receiver!.Dispose); }
    }

    [Fact]
    public async Task IsolatedShellLinksWithAndWithoutSpacesDeliverExactOneCharacterArguments()
    {
        using var ui = new Ui();
        var scope = Guid.NewGuid(); var helper = await BuildScopedHelper(scope);
        var calls = new ConcurrentQueue<GroupCommand>();
        var receiver = ui.Dispatcher.Invoke(() => DevNavigationReceiver.TryCreate(ui.Dispatcher, (command, _) =>
        { calls.Enqueue(command); return Task.CompletedTask; }, _ => { }, scope));
        Assert.NotNull(receiver);
        try
        {
            FindOwned(scope);
            foreach (var name in new[] { "no-space", "with space" })
            {
                var directory = Path.Combine(Path.GetDirectoryName(helper)!, name);
                Directory.CreateDirectory(directory);
                var target = Path.Combine(directory, "JumpNavAsm.exe"); File.Copy(helper, target);
                foreach (var argument in new[] { "n", "p" })
                {
                    var link = Path.Combine(directory, argument + ".lnk");
                    ui.Dispatcher.Invoke(() =>
                    {
                        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
                        dynamic shortcut = shell.CreateShortcut(link);
                        try { shortcut.TargetPath = target; shortcut.Arguments = argument; shortcut.WorkingDirectory = directory; shortcut.Save(); }
                        finally { Marshal.ReleaseComObject(shortcut); Marshal.ReleaseComObject(shell); }
                    });
                    var count = calls.Count;
                    using var process = Process.Start(new ProcessStartInfo(link) { UseShellExecute = true });
                    if (process is not null) await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
                    await Eventually(() => calls.Count == count + 1);
                }
            }
            Assert.Equal(new[] { GroupCommand.Next, GroupCommand.Previous, GroupCommand.Next, GroupCommand.Previous }, calls);
        }
        finally { ui.Dispatcher.Invoke(receiver!.Dispose); }
    }

    [Fact]
    public async Task NoArgumentAndInvalidCommandsDoNotSendNavigation()
    {
        using var ui = new Ui(); var scope = Guid.NewGuid(); var helper = await BuildScopedHelper(scope);
        var calls = new ConcurrentQueue<GroupCommand>();
        var receiver = ui.Dispatcher.Invoke(() => DevNavigationReceiver.TryCreate(ui.Dispatcher,
            (command, _) => { calls.Enqueue(command); return Task.CompletedTask; }, _ => { }, scope))!;
        try
        {
            foreach (var argument in new string?[] { null, "", "--help", "n extra", "np", "n ", "--next", "P" })
                await Invoke(helper, argument);
            var named = Path.Combine(Path.GetDirectoryName(helper)!, "path with spaces ending n.exe");
            File.Copy(helper, named); await Invoke(named, null);
            await Task.Delay(100); Assert.Empty(calls);
            await Invoke(helper, "n"); await Eventually(() => calls.Count == 1);
            await Invoke(helper, "p"); await Eventually(() => calls.Count == 2);
        }
        finally { ui.Dispatcher.Invoke(receiver.Dispose); }
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string className, string? title);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PostMessageW(IntPtr hwnd, uint message, UIntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint process);
}
