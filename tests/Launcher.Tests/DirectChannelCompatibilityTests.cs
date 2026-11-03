namespace Launcher.Tests;

public sealed class DirectChannelCompatibilityTests
{
    [Fact]
    public void DirectTypesAreNotCompiledIntoStable()
    {
        foreach(var name in new[]{"Launcher.DevDirectCommand","Launcher.DevDirectClient","Launcher.DevTaskTargets"})
            Assert.Equal(AppIdentity.IsDev,typeof(App).Assembly.GetType(name) is not null);
    }
}
