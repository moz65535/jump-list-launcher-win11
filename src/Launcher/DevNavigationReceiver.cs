using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Launcher;

// Dev builds only. Unauthenticated GUID/navigation/activation notifications.
public sealed class DevNavigationReceiver : IDisposable
{
    public const string ProductionClass = "JumpListLauncher.Win11.Dev.AsmNavigation.v1";
    public const uint NavigationMessage = 0x8050;
    public const uint RunItemMessage = 0x8051;
    public const uint ActivateMessage = 0x8052;
    private static readonly System.Collections.Concurrent.ConcurrentBag<DevNavigationReceiver> retained = [];
    private readonly Dispatcher dispatcher;
    private readonly Func<GroupCommand, CancellationToken, Task> changeGroup;
    private readonly Action<string> log;
    private Func<Guid, CancellationToken, Task>? runItem;
    private Action? activate;
    private readonly WindowProcedure procedure;
    private readonly string className;
    private readonly IntPtr module = GetModuleHandleW(null);
    private IntPtr window;
    private ushort atom;
    private bool disposed;
    private readonly CancellationTokenSource stopping = new();

    private DevNavigationReceiver(Dispatcher dispatcher, Func<GroupCommand, CancellationToken, Task> changeGroup,
        Action<string> log, Guid? isolatedScope)
    {
        this.dispatcher = dispatcher;
        this.changeGroup = changeGroup;
        this.log = log;
        className = ClassName(isolatedScope);
        procedure = Receive;
    }

    public static string ClassName(Guid? isolatedScope) => ProductionClass +
        (isolatedScope is { } scope ? ".test-" + scope.ToString("N") : "");

    public static DevNavigationReceiver? TryCreate(Dispatcher dispatcher,
        Func<GroupCommand, CancellationToken, Task> changeGroup, Action<string> log, Guid? isolatedScope = null,
        Func<Guid, CancellationToken, Task>? runItem = null, Action? activate = null)
    {
        var receiver = new DevNavigationReceiver(dispatcher, changeGroup, log, isolatedScope);
        receiver.runItem = runItem;
        receiver.activate = activate;
        try
        {
            dispatcher.VerifyAccess();
            var registration = new WindowClass
            {
                Size = (uint)Marshal.SizeOf<WindowClass>(), Procedure = receiver.procedure,
                Instance = receiver.module, ClassName = receiver.className
            };
            receiver.atom = RegisterClassExW(ref registration);
            if (receiver.atom == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            receiver.window = CreateWindowExW(0, receiver.className, "", 0, 0, 0, 0, 0,
                new IntPtr(-3), IntPtr.Zero, receiver.module, IntPtr.Zero);
            if (receiver.window == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            return receiver;
        }
        catch (Exception error)
        {
            receiver.WriteLog($"Dev navigation receiver unavailable: {error.Message}");
            if (dispatcher.CheckAccess()) receiver.Dispose();
            return null;
        }
    }

    public static Guid DecodeGuid(UIntPtr high, IntPtr low) => Guid.ParseExact(
        high.ToUInt64().ToString("x16") + unchecked((ulong)low.ToInt64()).ToString("x16"), "N");

    private async Task DispatchRunItemAsync(Guid id)
    {
        try { await runItem!(id, stopping.Token); }
        catch (Exception error) { WriteLog($"Dev RunItem failed: {error.Message}"); }
    }

    private IntPtr Receive(IntPtr hwnd, uint message, UIntPtr wParam, IntPtr lParam)
    {
        // Exceptions must never cross the unmanaged callback boundary.
        try
        {
            if (message is RunItemMessage or ActivateMessage)
            {
                if (!disposed && !dispatcher.HasShutdownStarted)
                {
                    if (message == RunItemMessage && runItem is not null)
                    {
                        var id = DecodeGuid(wParam, lParam);
                        dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
                        {
                            if (!disposed) _ = DispatchRunItemAsync(id);
                        }));
                    }
                    else if (message == ActivateMessage && wParam == UIntPtr.Zero && lParam == IntPtr.Zero)
                        dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
                        {
                            if (!disposed) { try { activate?.Invoke(); } catch (Exception error) { WriteLog(error.Message); } }
                        }));
                }
                return IntPtr.Zero;
            }
            if (message == NavigationMessage)
            {
                var value = wParam.ToUInt64();
                if (!disposed && lParam == IntPtr.Zero && value is 110 or 112 &&
                    !dispatcher.HasShutdownStarted)
                {
                    var command = value == 110 ? GroupCommand.Next : GroupCommand.Previous;
                    dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
                    {
                        if (!disposed) _ = DispatchAsync(command);
                    }));
                }
                return IntPtr.Zero;
            }
            if (message == 0x0082) window = IntPtr.Zero; // WM_NCDESTROY
            return DefWindowProcW(hwnd, message, wParam, lParam);
        }
        catch (Exception error)
        {
            WriteLog($"Dev navigation message dropped: {error.Message}");
            return IntPtr.Zero;
        }
    }

    private async Task DispatchAsync(GroupCommand command)
    {
        try { await changeGroup(command, stopping.Token); }
        catch (Exception error) { WriteLog($"Dev navigation failed: {error.Message}"); }
    }

    private void WriteLog(string message)
    {
        try { log(message); } catch { /* Logging must not stop the app or escape WndProc. */ }
    }

    public void Dispose()
    {
        dispatcher.VerifyAccess();
        if (disposed) return;
        disposed = true; // Already queued callbacks must not perform work during shutdown.
        try { stopping.Cancel(); } catch (Exception error) { WriteLog(error.Message); }
        if (window != IntPtr.Zero && !DestroyWindow(window))
        {
            WriteLog($"Dev navigation HWND cleanup failed: {Marshal.GetLastWin32Error()}");
            retained.Add(this); // Keep the native callback alive until process exit.
            return;
        }
        window = IntPtr.Zero;
        if (atom != 0 && !UnregisterClassW(className, module))
        {
            WriteLog($"Dev navigation class cleanup failed: {Marshal.GetLastWin32Error()}");
            retained.Add(this);
        }
        atom = 0;
    }

    private delegate IntPtr WindowProcedure(IntPtr hwnd, uint message, UIntPtr wParam, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Size, Style;
        public WindowProcedure Procedure;
        public int ClassExtra, WindowExtra;
        public IntPtr Instance, Icon, Cursor, Background;
        public string? MenuName;
        public string ClassName;
        public IntPtr SmallIcon;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr GetModuleHandleW(string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WindowClass value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(uint extended, string className, string name, uint style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint message, UIntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnregisterClassW(string className, IntPtr instance);
}
