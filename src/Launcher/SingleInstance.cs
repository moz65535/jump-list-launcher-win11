using System.Security.AccessControl;
using System.Security.Principal;

namespace Launcher;

public sealed class SingleInstance : IDisposable
{
    private readonly Mutex mutex;
    public bool OwnsInstance { get; }
    public SingleInstance(string? name = null)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var security = new MutexSecurity();
        security.SetAccessRuleProtection(true, false);
        security.SetOwner(identity.User!);
        security.AddAccessRule(new MutexAccessRule(CommandPipeServer.LogonSid(), MutexRights.FullControl, AccessControlType.Allow));
        mutex = MutexAcl.Create(false, name ?? IpcV2Protocol.InstanceName(IpcV2Protocol.CurrentSid, IpcV2Protocol.CurrentSession), out _, security);
        try { OwnsInstance = mutex.WaitOne(0); }
        catch (AbandonedMutexException) { OwnsInstance = true; }
    }
    public void Dispose()
    {
        if (OwnsInstance) mutex.ReleaseMutex(); // Acquire/release on the WPF startup/UI thread.
        mutex.Dispose();
    }
}
