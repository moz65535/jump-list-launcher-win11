using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Launcher.Tests;

[Collection("IPC")]
public sealed class DevRunItemReceiverTests
{
    private sealed class Ui : IDisposable
    {
        private readonly Thread thread;
        private readonly TaskCompletionSource<Dispatcher> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Dispatcher Dispatcher => ready.Task.GetAwaiter().GetResult();
        public Ui()
        {
            thread = new Thread(() => { ready.SetResult(Dispatcher.CurrentDispatcher); System.Windows.Threading.Dispatcher.Run(); }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA); thread.Start();
        }
        public void Dispose() { Dispatcher.BeginInvokeShutdown(DispatcherPriority.Send); Assert.True(thread.Join(10000)); }
    }
    private static async Task Until(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition()) { Assert.True(clock.ElapsedMilliseconds < 5000); await Task.Delay(10); }
    }
    private static void Post(IntPtr hwnd, Guid id)
    {
        var s = id.ToString("N");
        Assert.True(PostMessageW(hwnd, DevNavigationReceiver.RunItemMessage,
            new UIntPtr(ulong.Parse(s[..16], NumberStyles.HexNumber)),
            new IntPtr(unchecked((long)ulong.Parse(s[16..], NumberStyles.HexNumber)))));
    }
    [Theory]
    [InlineData("00000000000000000000000000000000")]
    [InlineData("80000000000000000000000000000000")]
    [InlineData("00000000000000008000000000000000")]
    [InlineData("FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFF")]
    [InlineData("000000001234abcd0000123456789abc")]
    public void WireFormatPreservesUnsignedBits(string value)
    {
        var high = ulong.Parse(value[..16], NumberStyles.HexNumber);
        var low = ulong.Parse(value[16..], NumberStyles.HexNumber);
        Assert.Equal(Guid.ParseExact(value, "N"), DevNavigationReceiver.DecodeGuid(new UIntPtr(high), new IntPtr(unchecked((long)low))));
    }
    [Fact]
    public async Task ReceiverRoutesCurrentSavedSnapshotAndRejectsDeletedDisabledAndEmptyIds()
    {
        using var ui = new Ui(); var scope = Guid.NewGuid();
        var basis = M2Settings.Create();
        var groups = new GroupController(basis);
        var starts = new ConcurrentQueue<string>();
        var replies = new ConcurrentQueue<IpcReply>();
        var service = new ItemLaunchService(info => { starts.Enqueue(info.FileName); return null; });
        var dispatch = new RunItemDispatch(ui.Dispatcher, groups, service);
        var receiver = ui.Dispatcher.Invoke(() => DevNavigationReceiver.TryCreate(ui.Dispatcher, (_, _) => Task.CompletedTask,
            _ => { }, scope, async (id, token) => replies.Enqueue(await dispatch.DispatchAsync(new(Guid.NewGuid(), "RunItem", id), token))))!;
        var hwnd = FindWindowExW(new(-3), IntPtr.Zero, DevNavigationReceiver.ClassName(scope), null);
        try
        {
            Post(hwnd, basis.Items[0].Id); await Until(() => replies.Count == 1);
            Assert.Single(starts); Assert.Equal(basis.Items[0].Target, starts.Single());
            Post(hwnd, Guid.Empty); Post(hwnd, Guid.NewGuid()); await Until(() => replies.Count == 3);
            Assert.Contains(replies, r => r.Error?.Code == "InvalidItemId");
            Assert.Contains(replies, r => r.Error?.Code == "ItemNotFound");
            // A new controller snapshot is used by the same dispatch after a saved change.
            ui.Dispatcher.Invoke(() => groups.ReplaceSavedSettings(basis with { Items = basis.Items.Select(i => i with { Enabled = false }).ToArray() }));
            Post(hwnd, basis.Items[0].Id); await Until(() => replies.Count == 4);
            Assert.Equal("ItemDisabled", replies.Last().Error?.Code); Assert.Single(starts);
            ui.Dispatcher.Invoke(() => groups.ReplaceSavedSettings(basis with { ActiveGroupId = basis.Groups[1].Id, Groups = basis.Groups.Select((g, n) => g with { Enabled = n != 0 }).ToArray() }));
            Post(hwnd, basis.Items[0].Id); await Until(() => replies.Count == 5);
            Assert.Equal("LaunchRejected", replies.Last().Error?.Code); Assert.Single(starts);
            ui.Dispatcher.Invoke(() => groups.ReplaceSavedSettings(basis with { Items = [] }));
            Post(hwnd, basis.Items[0].Id); await Until(() => replies.Count == 6);
            Assert.Equal("ItemNotFound", replies.Last().Error?.Code); Assert.Single(starts);
        }
        finally { ui.Dispatcher.Invoke(receiver.Dispose); await dispatch.StopAsync(); }
    }
    [Fact]
    public async Task ActivationValidatesImageAndWindowPayloadAndDropsQueuedWorkOnDispose()
    {
        using var ui = new Ui(); var scope = Guid.NewGuid(); var count = 0;
        DevNavigationReceiver Make() => DevNavigationReceiver.TryCreate(ui.Dispatcher, (_, _) => Task.CompletedTask, _ => { }, scope,
            activate: () => { Assert.True(ui.Dispatcher.CheckAccess()); Interlocked.Increment(ref count); })!;
        var receiver = ui.Dispatcher.Invoke(Make);
        try
        {
            var name = DevNavigationReceiver.ClassName(scope);
            Assert.False(DevMessageTarget.TryActivate(name, Path.Combine(Path.GetTempPath(), "wrong-image.exe")));
            Assert.True(DevMessageTarget.TryActivate(name, Environment.ProcessPath!)); await Until(() => count == 1);
            var hwnd = FindWindowExW(new(-3), IntPtr.Zero, name, null);
            Assert.True(PostMessageW(hwnd, DevNavigationReceiver.ActivateMessage, new UIntPtr(1), IntPtr.Zero));
            await Task.Delay(100); Assert.Equal(1, count);
            ui.Dispatcher.Invoke(() => { Assert.True(PostMessageW(hwnd, DevNavigationReceiver.ActivateMessage, UIntPtr.Zero, IntPtr.Zero)); receiver.Dispose(); });
            await Task.Delay(100); Assert.Equal(1, count);
            Assert.False(DevMessageTarget.TryActivate(name, Environment.ProcessPath!));
        }
        finally { ui.Dispatcher.Invoke(receiver.Dispose); }
    }
    [Fact]
    public async Task SingleInstanceKeepsSameIdentityAndExcludesAnotherThread()
    {
        using var ui = new Ui(); var name = AppIdentity.InstanceName(AppSessionIdentity.Sid, AppSessionIdentity.Session) + ".test-" + Guid.NewGuid().ToString("N");
        var owner = ui.Dispatcher.Invoke(() => new SingleInstance(name));
        try { Assert.True(owner.OwnsInstance); Assert.False(await Task.Run(() => { using var other = new SingleInstance(name); return other.OwnsInstance; })); }
        finally { ui.Dispatcher.Invoke(owner.Dispose); }
        using var next = new SingleInstance(name); Assert.True(next.OwnsInstance);
    }
    [Fact]
    public async Task ActivationWaitIsFiniteAndAllowsReceiverInitialization()
    {
        var attempts = 0;
        await InstanceActivation.NotifyDevAsync(() => ++attempts == 3, TimeSpan.FromSeconds(1));
        Assert.Equal(3, attempts);
        var clock = Stopwatch.StartNew();
        await InstanceActivation.NotifyDevAsync(() => false, TimeSpan.FromMilliseconds(75));
        Assert.InRange(clock.ElapsedMilliseconds, 70, 1000);
    }
    [Fact]
    public void RunItemLinksUseNewHelperGuidNAndPreserveNavigation()
    {
        var basis = M2Settings.Create(); var item = basis.Items[0] with { Id = Guid.NewGuid() };
        var helper = Path.Combine(AppContext.BaseDirectory, "JumpRunAsm.exe");
        var tasks = new M2JumpTasksAdapter(new SampleJumpTasks(helper)).Create(basis with { Items = [item] }, basis.ActiveGroupId);
        Assert.Equal(helper, tasks[0].ApplicationPath);
        Assert.Equal("--run-item " + item.Id.ToString("N"), tasks[0].Arguments);
        Assert.All(tasks.Skip(1), t => Assert.Equal(Path.Combine(AppContext.BaseDirectory, "JumpNavAsm.exe"), t.ApplicationPath));
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string name, string? title);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool PostMessageW(IntPtr hwnd, uint msg, UIntPtr w, IntPtr l);
}
