using System.Diagnostics;
using System.Globalization;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Windows.Threading;

namespace Launcher.Tests;

[Collection("IPC")]
public sealed class DevDirectPhaseATests
{
    private static DevDirectCommand Command(params string[] args) => DevDirectCommand.Parse(args).Command!;
    [Theory]
    [InlineData("--background", DevStartupKind.Background)]
    [InlineData("--channel-info", DevStartupKind.ChannelInfo)]
    [InlineData("--clear-dev-jumplist", DevStartupKind.ClearJumpList)]
    [InlineData("--next", DevStartupKind.Command)]
    [InlineData("--previous", DevStartupKind.Command)]
    public void ExistingAndNewSingleTokens(string token, object kind) => Assert.Equal((DevStartupKind)kind, DevDirectCommand.Parse([token]).Kind);

    [Fact]
    public void EmptyIsNormal() => Assert.Equal(DevStartupKind.Normal, DevDirectCommand.Parse([]).Kind);
    public static IEnumerable<object[]> InvalidInputs()
    {
        foreach (var args in new string[][] {
            [""], ["--NEXT"], ["--prev"], ["n"], ["p"], ["--help"], ["--next", "--background"],
            ["--channel-info", "x"], ["--run-item"], ["--next", "x", "y"], ["--run-item", ""],
            ["--run-item", new('0',32)], ["--run-item", "00112233-4455-6677-8899-aabbccddeeff"],
            ["--run-item", "{00112233-4455-6677-8899-aabbccddeeff}"], ["--run-item", new('f',33)],
            ["--run-item", new('f',31)], ["--run-item", new('Ｆ',32)], ["--run-item", new('g',32)],
            ["--run-item", "00112233445566778899aabbccddeeff "], ["--next\n"], ["--next\0"],
            [" --next"], ["\"--next\""], ["--run-item", "\"00112233445566778899aabbccddeeff\""],
            ["C:\\arbitrary.exe"], ["https://example.invalid"], [new('x',65)], [new('x',33)],
            [new('x',64),new('y',64),"z"], ["--run-item=00112233445566778899aabbccddeeff"] }) yield return [args];
    }
    [Theory, MemberData(nameof(InvalidInputs))]
    public void RejectsInvalidWithoutProducingCommand(string[] args)
    {
        var parsed = DevDirectCommand.Parse(args);
        Assert.Equal(DevStartupKind.Invalid, parsed.Kind); Assert.Null(parsed.Command);
    }
    [Theory]
    [InlineData("00112233445566778899aabbccddeeff")]
    [InlineData("80000000000000000000000000000000")]
    [InlineData("00000000000000008000000000000000")]
    [InlineData("FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFF")]
    public void GuidWireRoundTripsUnsignedBits(string text)
    {
        var command = Command("--run-item", text); var wire = command.Wire();
        Assert.Equal(DevNavigationReceiver.RunItemMessage, wire.Message);
        Assert.Equal(Guid.ParseExact(text,"N"), DevNavigationReceiver.DecodeGuid(wire.WParam, wire.LParam));
        Assert.Equal(ulong.Parse(text[..16],NumberStyles.HexNumber), wire.WParam.ToUInt64());
        Assert.Equal(ulong.Parse(text[16..],NumberStyles.HexNumber), unchecked((ulong)wire.LParam.ToInt64()));
    }
    [Fact]
    public void GuidWireIsNotMixedEndianByteArray()
    {
        var id = Guid.Parse("00112233-4455-6677-8899-aabbccddeeff"); var wire = Command("--run-item",id.ToString("N")).Wire();
        Assert.Equal(0x0011223344556677UL,wire.WParam.ToUInt64());
        Assert.NotEqual(BitConverter.ToUInt64(id.ToByteArray()),wire.WParam.ToUInt64());
    }
    [Theory]
    [InlineData("--next",110UL)] [InlineData("--previous",112UL)]
    public void NavigationKeepsWire(string verb, ulong value)
    {
        var wire=Command(verb).Wire();Assert.Equal(0x8050U,wire.Message);Assert.Equal(value,wire.WParam.ToUInt64());Assert.Equal(IntPtr.Zero,wire.LParam);
    }

    [Fact]
    public async Task ObserveDoesNotCreateAcquireOrRetainMutex()
    {
        var name=AppIdentity.InstanceName(AppSessionIdentity.Sid,AppSessionIdentity.Session)+".test-"+Guid.NewGuid().ToString("N");
        Assert.Equal(ExistingInstanceObservation.EndpointUnavailable,SingleInstance.ObserveExisting(name));
        Assert.Throws<WaitHandleCannotBeOpenedException>(()=>MutexAcl.OpenExisting(name,MutexRights.Synchronize));
        using(var mutex=new Mutex(false,name))
        {
            Mutex? opened=null;
            Assert.Equal(ExistingInstanceObservation.Opened,SingleInstance.ObserveExisting(name,n=>opened=MutexAcl.OpenExisting(n,MutexRights.Synchronize)));
            Assert.True(opened!.SafeWaitHandle.IsClosed);
            Assert.True(await Task.Run(()=>{var held=mutex.WaitOne(0);if(held)mutex.ReleaseMutex();return held;}));
        }
        Assert.Equal(ExistingInstanceObservation.EndpointUnavailable,SingleInstance.ObserveExisting(name));
    }
    [Fact]
    public async Task ObservationCannotStealConcurrentNormalOwnership()
    {
        var name=AppIdentity.InstanceName(AppSessionIdentity.Sid,AppSessionIdentity.Session)+".test-"+Guid.NewGuid().ToString("N");
        using var ready=new ManualResetEventSlim();using var release=new ManualResetEventSlim();
        var owner=Task.Run(()=>{using var instance=new SingleInstance(name);Assert.True(instance.OwnsInstance);ready.Set();Assert.True(release.Wait(5000));});
        try
        {
            Assert.True(ready.Wait(5000));for(var i=0;i<50;i++)Assert.Equal(ExistingInstanceObservation.Opened,SingleInstance.ObserveExisting(name));
            using var contender=new SingleInstance(name);Assert.False(contender.OwnsInstance);
        }
        finally {release.Set();await owner;}
        Assert.Equal(ExistingInstanceObservation.EndpointUnavailable,SingleInstance.ObserveExisting(name));
    }
    [Fact]
    public void ObservationClassifiesDeniedCollisionAndResourceFailure()
    {
        Assert.Equal(ExistingInstanceObservation.Unverifiable,SingleInstance.ObserveExisting("private",_=>throw new UnauthorizedAccessException()));
        Assert.Equal(ExistingInstanceObservation.Error,SingleInstance.ObserveExisting("private",_=>throw new IOException()));
        var name="Local\\JllPhaseA."+Guid.NewGuid().ToString("N");using var collision=new EventWaitHandle(false,EventResetMode.ManualReset,name);
        Assert.Equal(ExistingInstanceObservation.EndpointUnavailable,SingleInstance.ObserveExisting(name));
    }
    [Fact]
    public void PrivateMutexAclDenialIsNotReportedAsOwnerAbsence()
    {
        using var identity=WindowsIdentity.GetCurrent();var sid=identity.User!;
        var name="Local\\JllPhaseA.Acl."+Guid.NewGuid().ToString("N");
        var allowed=new MutexSecurity();allowed.SetAccessRuleProtection(true,false);
        allowed.AddAccessRule(new MutexAccessRule(sid,MutexRights.FullControl,AccessControlType.Allow));
        using var mutex=MutexAcl.Create(false,name,out _,allowed);
        var denied=new MutexSecurity();denied.SetAccessRuleProtection(true,false);
        denied.AddAccessRule(new MutexAccessRule(sid,MutexRights.FullControl,AccessControlType.Allow));
        denied.AddAccessRule(new MutexAccessRule(sid,MutexRights.Synchronize,AccessControlType.Deny));
        try{mutex.SetAccessControl(denied);Assert.Equal(ExistingInstanceObservation.Unverifiable,SingleInstance.ObserveExisting(name));}
        finally{mutex.SetAccessControl(allowed);}
        Assert.Equal(ExistingInstanceObservation.Opened,SingleInstance.ObserveExisting(name));
    }

    private sealed class Api : DevMessageTarget.IApi
    {
        internal readonly List<IntPtr> Windows=[];
        internal readonly Dictionary<IntPtr,DevMessageTarget.Target?> Targets=[];
        internal int Posts,Finds,Inspections; internal bool RecheckResult=true,PostResult=true;
        internal Action? OnFind;internal Func<IntPtr,DevMessageTarget.Target?>? OnInspect;
        internal (uint Message,UIntPtr W,IntPtr L) Wire;
        public IntPtr FindNext(string name,IntPtr after){Finds++;OnFind?.Invoke();var index=after==IntPtr.Zero?-1:Windows.IndexOf(after);return index+1<Windows.Count?Windows[index+1]:IntPtr.Zero;}
        public DevMessageTarget.Target? Inspect(IntPtr hwnd){Inspections++;return OnInspect is null?Targets[hwnd]:OnInspect(hwnd);}
        public bool Recheck(IntPtr hwnd,uint pid)=>RecheckResult;
        public bool Post(IntPtr hwnd,uint m,UIntPtr w,IntPtr l){Posts++;Wire=(m,w,l);return PostResult;}
        internal void Add(int handle,string image="C:\\private\\Dev.exe",int session=7,string sid="S-private")
        {var h=new IntPtr(handle);Windows.Add(h);Targets[h]=new((uint)handle,session,sid,image);}
    }
    private static Task<int> Send(Api api,string image="C:\\private\\Dev.exe",DevDirectCommand? command=null,TimeSpan? limit=null) =>
        DevMessageTarget.SendCommandAsync(command??Command("--next"),image,DevNavigationReceiver.ClassName(Guid.NewGuid()),api,7,"S-private",limit);

    [Fact]
    public async Task FakeFirstIsSkippedAndOnlyUniqueVerifiedTargetIsPosted()
    {
        var api=new Api();api.Add(1,"C:\\other\\Dev.exe");api.Add(2);
        Assert.Equal(0,await Send(api));Assert.Equal(1,api.Posts);Assert.Equal(110UL,api.Wire.W.ToUInt64());
    }
    [Theory]
    [InlineData("C:\\Stable\\JumpListLauncher.exe",7,"S-private")]
    [InlineData("C:\\other\\Dev.exe",7,"S-private")]
    [InlineData("C:\\private\\Dev.exe",8,"S-private")]
    [InlineData("C:\\private\\Dev.exe",7,"S-other")]
    public async Task WrongIdentityNeverPosts(string image,int session,string sid)
    {
        var api=new Api();api.Add(1,image,session,sid);Assert.Equal(72,await Send(api));Assert.Equal(0,api.Posts);
    }
    [Fact]
    public async Task MultipleCandidatesOrUnverifiableOrLimitReject()
    {
        var api=new Api();api.Add(1);api.Add(2);Assert.Equal(72,await Send(api));Assert.Equal(0,api.Posts);
        api=new();api.Add(1);api.Targets[new(1)]=null;Assert.Equal(72,await Send(api));Assert.Equal(0,api.Posts);
        api.Add(2);Assert.Equal(72,await Send(api));Assert.Equal(0,api.Posts); // Unknown candidate cannot prove uniqueness.
        api=new();for(var i=1;i<=33;i++)api.Add(i,"C:\\wrong.exe");Assert.Equal(72,await Send(api));Assert.Equal(0,api.Posts);
    }
    [Fact]
    public async Task UnreadyDiscoveryIsFiniteAndCanBecomeReady()
    {
        var api=new Api();var clock=Stopwatch.StartNew();
        Assert.Equal(70,await Send(api,limit:TimeSpan.FromMilliseconds(60)));Assert.Equal(0,api.Posts);Assert.InRange(clock.ElapsedMilliseconds,40,2000);
        api=new();api.OnFind=()=>{if(api.Finds==2)api.Add(1);};Assert.Equal(0,await Send(api));Assert.Equal(1,api.Posts);
    }
    [Fact]
    public async Task DisappearancePostFailureAndExceptionNeverRetryOrFallback()
    {
        var api=new Api{RecheckResult=false};api.Add(1);Assert.Equal(72,await Send(api));Assert.Equal(0,api.Posts);
        api=new(){PostResult=false};api.Add(1);Assert.Equal(71,await Send(api));Assert.Equal(1,api.Posts);
        api=new();api.OnFind=()=>throw new IOException();Assert.Equal(74,await Send(api));Assert.Equal(0,api.Posts);
    }
    [Fact]
    public async Task ReceiverIdentityChangingAfterScanIsRejected()
    {
        var api=new Api();api.Add(1);api.OnInspect=h=>api.Inspections==1?api.Targets[h]:new(99,7,"S-private","C:\\private\\Dev.exe");
        Assert.Equal(72,await Send(api));Assert.Equal(0,api.Posts);
    }
    [Theory]
    [InlineData("relative.exe")][InlineData("\\\\server\\share\\Dev.exe")][InlineData("C:\\private\\Dev.dll")]
    public async Task InvalidExpectedImagesRejectBeforeDiscovery(string image)
    {var api=new Api();Assert.Equal(72,await Send(api,image));Assert.Equal(0,api.Finds);}
    [Fact]
    public async Task StableClassCannotBeUsed()
    {var api=new Api();Assert.Equal(72,await DevMessageTarget.SendCommandAsync(Command("--next"),"C:\\private\\Dev.exe","Stable",api,7,"S-private"));Assert.Equal(0,api.Finds);}

    [Theory]
    [InlineData(ExistingInstanceObservation.EndpointUnavailable,69)]
    [InlineData(ExistingInstanceObservation.Unverifiable,72)]
    [InlineData(ExistingInstanceObservation.Error,74)]
    public async Task ClientStopsBeforeSendWhenEndpointUnusable(object state,int expected)
    {
        var calls=0;Assert.Equal(expected,await DevDirectClient.ExecuteAsync(Command("--next"),"unused","unused",()=>(ExistingInstanceObservation)state,(_,_,_)=>{calls++;return Task.FromResult(0);}));Assert.Equal(0,calls);
    }
    [Fact]
    public async Task ClientSendsExactlyOnceWithoutModeOrOwnerFallback()
    {
        var calls=0;Assert.Equal(0,await DevDirectClient.ExecuteAsync(Command("--next"),"image","class",()=>ExistingInstanceObservation.Opened,(_,_,_)=>{calls++;return Task.FromResult(0);}));Assert.Equal(1,calls);
        Assert.Equal(74,await DevDirectClient.ExecuteAsync(Command("--next"),"image","class",()=>throw new IOException()));
    }

    [Theory]
    [InlineData(null,DevLinkMode.Masm)][InlineData("Masm",DevLinkMode.Masm)][InlineData("LauncherDirect",DevLinkMode.Direct)]
    public void ModeUsesExactDesignedValues(string? value,DevLinkMode expected)=>Assert.Equal(expected,DevTaskTargets.ParseMode(value));
    [Theory]
    [InlineData("")][InlineData("Direct")][InlineData("masm")][InlineData("LauncherDirect ")]
    public void InvalidModeDoesNotFallBack(string value)=>Assert.Throws<ArgumentException>(()=>DevTaskTargets.ParseMode(value));
    [Fact]
    public void DirectTargetsPreserveSamplesIconsTitlesAndOrdering()
    {
        var helper=Path.Combine(AppContext.BaseDirectory,"JumpRunAsm.exe");
        var image=Path.Combine(AppContext.BaseDirectory,"JumpListLauncher.Dev.exe");
        var old=new SampleJumpTasks(helper);var direct=new SampleJumpTasks(helper,null,DevTaskTargets.Create(DevLinkMode.Direct,image));
        for(var g=0;g<2;g++)
        {
            var a=old.Create(g);var b=direct.Create(g);
            for(var i=0;i<4;i++)
            {
                Assert.Equal(a[i].Title,b[i].Title);Assert.Equal(a[i].Description,b[i].Description);
                Assert.Equal(a[i].IconResourcePath,b[i].IconResourcePath);Assert.Equal(a[i].IconResourceIndex,b[i].IconResourceIndex);
                if(i<2){Assert.Equal(a[i].ApplicationPath,b[i].ApplicationPath);Assert.Equal(a[i].Arguments,b[i].Arguments);Assert.Equal(a[i].WorkingDirectory,b[i].WorkingDirectory);}
                else{Assert.Equal(image,b[i].ApplicationPath);Assert.Equal(i==2?"--previous":"--next",b[i].Arguments);Assert.Equal(Path.GetDirectoryName(image),b[i].WorkingDirectory);}
            }
        }
        var settings=M2Settings.Create();var custom=settings.Items[0] with{Id=Guid.NewGuid()};
        var basis=settings with{Items=[custom]};
        var aItem=new M2JumpTasksAdapter(old).Create(basis,basis.ActiveGroupId)[0];
        var bItem=new M2JumpTasksAdapter(direct).Create(basis,basis.ActiveGroupId)[0];
        Assert.Equal(helper,aItem.ApplicationPath);Assert.Equal(image,bItem.ApplicationPath);
        Assert.Equal("--run-item "+custom.Id.ToString("N"),bItem.Arguments);Assert.Equal(Path.GetDirectoryName(image),bItem.WorkingDirectory);
        Assert.Equal(aItem.IconResourcePath,bItem.IconResourcePath);Assert.Equal(aItem.IconResourceIndex,bItem.IconResourceIndex);
        Assert.Equal(aItem.Title,bItem.Title);Assert.Equal(aItem.Description,bItem.Description);
        Assert.All(new M2JumpTasksAdapter(direct).Create(settings,settings.ActiveGroupId).Take(2),t=>Assert.NotEqual(image,t.ApplicationPath));
    }
    [Fact]
    public void OwnerImageValidationIsLocalAbsoluteExeOnly()
    {
        foreach(var image in new[]{"relative.exe","C:\\private\\x.dll","\\\\server\\x.exe"})Assert.Throws<ArgumentException>(()=>DevTaskTargets.Create(DevLinkMode.Direct,image));
    }

    [Fact]
    public async Task NativePrivateReceiverGetsOneHarmlessNotificationAndActivateStillWorks()
    {
        var ready=new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>{ready.SetResult(Dispatcher.CurrentDispatcher);Dispatcher.Run();}){IsBackground=true};thread.SetApartmentState(ApartmentState.STA);thread.Start();
        var dispatcher=await ready.Task;DevNavigationReceiver? receiver=null;var count=0;var activates=0;var scope=Guid.NewGuid();
        try
        {
            receiver=dispatcher.Invoke(()=>DevNavigationReceiver.TryCreate(dispatcher,(_,_)=>{Interlocked.Increment(ref count);return Task.CompletedTask;},_=>{},scope,activate:()=>Interlocked.Increment(ref activates)));
            Assert.NotNull(receiver);
            Assert.Equal(0,await DevMessageTarget.SendCommandAsync(Command("--next"),Environment.ProcessPath!,DevNavigationReceiver.ClassName(scope)));
            var clock=Stopwatch.StartNew();while(count!=1&&clock.ElapsedMilliseconds<3000)await Task.Delay(10);Assert.Equal(1,count);
            Assert.True(DevMessageTarget.TryActivate(DevNavigationReceiver.ClassName(scope),Environment.ProcessPath!));
            clock.Restart();while(activates!=1&&clock.ElapsedMilliseconds<3000)await Task.Delay(10);Assert.Equal(1,activates);Assert.Equal(1,count);
        }
        finally {if(receiver is not null)dispatcher.Invoke(receiver.Dispose);dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);Assert.True(thread.Join(5000));}
    }
}
