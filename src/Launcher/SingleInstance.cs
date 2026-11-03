using System.Security.AccessControl;
using System.Security.Principal;

namespace Launcher;

#if JLL_DEV_NAV_ASM
internal enum ExistingInstanceObservation { Opened = 0, EndpointUnavailable = 69, Unverifiable = 72, Error = 74 }
#endif

public sealed class SingleInstance : IDisposable
{
    private readonly Mutex mutex;
    public bool OwnsInstance { get; }
#if JLL_DEV_NAV_ASM
    internal static ExistingInstanceObservation ObserveExisting(string? name = null, Func<string, Mutex>? open = null)
    {
        try
        {
            using var observed = (open ?? (n => MutexAcl.OpenExisting(n, MutexRights.Synchronize)))(
                name ?? AppIdentity.InstanceName(AppSessionIdentity.Sid, AppSessionIdentity.Session));
            return ExistingInstanceObservation.Opened; // Object exists, not proof of ownership/readiness.
        }
        catch (WaitHandleCannotBeOpenedException) { return ExistingInstanceObservation.EndpointUnavailable; }
        catch (UnauthorizedAccessException) { return ExistingInstanceObservation.Unverifiable; }
        catch { return ExistingInstanceObservation.Error; }
    }
#endif
    public SingleInstance(string? name = null)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var security = new MutexSecurity();
        security.SetAccessRuleProtection(true, false);
        security.SetOwner(identity.User!);
#if JLL_DEV_NAV_ASM
        security.AddAccessRule(new MutexAccessRule(AppSessionIdentity.LogonSid(), MutexRights.FullControl, AccessControlType.Allow));
#else
        security.AddAccessRule(new MutexAccessRule(CommandPipeServer.LogonSid(), MutexRights.FullControl, AccessControlType.Allow));
#endif
#if JLL_DEV_NAV_ASM
        mutex = MutexAcl.Create(false, name ?? AppIdentity.InstanceName(AppSessionIdentity.Sid, AppSessionIdentity.Session), out _, security);
#else
        mutex = MutexAcl.Create(false, name ?? IpcV2Protocol.InstanceName(IpcV2Protocol.CurrentSid, IpcV2Protocol.CurrentSession), out _, security);
#endif
        try { OwnsInstance = mutex.WaitOne(0); }
        catch (AbandonedMutexException) { OwnsInstance = true; }
    }
    public void Dispose()
    {
        if (OwnsInstance) mutex.ReleaseMutex(); // Acquire/release on the WPF startup/UI thread.
        mutex.Dispose();
    }
}
