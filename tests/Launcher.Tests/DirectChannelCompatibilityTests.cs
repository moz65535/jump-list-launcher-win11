namespace Launcher.Tests;

public sealed class DirectChannelCompatibilityTests
{
    [Fact]
    public void DirectTypesAreNotCompiledIntoStable()
    {
        foreach(var name in new[]{"Launcher.DevDirectCommand","Launcher.DevDirectClient","Launcher.DevTaskTargets","Launcher.DevTransportSettingConverter"})
            Assert.Equal(AppIdentity.IsDev,typeof(App).Assembly.GetType(name) is not null);
        Assert.Equal(AppIdentity.IsDev, typeof(AppSettings).GetProperty("DevJumpListTransport") is not null);
    }
}
