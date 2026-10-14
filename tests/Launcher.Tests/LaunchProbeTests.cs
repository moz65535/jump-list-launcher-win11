using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using LaunchProbe;
using Microsoft.Win32.SafeHandles;
using Xunit.Abstractions;

namespace Launcher.Tests;

[Collection("IPC")]
public sealed class LaunchProbeTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(0u, false)] [InlineData(0u, true)] [InlineData(1u, false)] [InlineData(1u, true)]
    public void ElevationAndAdministratorEnablementRemainIndependent(uint elevated, bool administrator)
    {
        SafeAccessTokenHandle? owned = null;
        var result = TokenObserver.Read(open: () => owned = TokenObserver.OpenSelfToken(),
            elevation: token => { Assert.False(token.IsClosed); return elevated; },
            administrator: token => { Assert.Same(owned, token); return administrator; });
        Assert.True(result.TokenElevationSucceeded);
        Assert.Equal(elevated != 0, result.IsElevated);
        Assert.True(result.AdministratorEnabledSucceeded);
        Assert.Equal(administrator, result.IsAdministratorEnabled);
        Assert.Null(result.TokenElevationError);
        Assert.Null(result.AdministratorEnabledError);
        Assert.True(owned!.IsClosed);
    }

    [Theory]
    [InlineData("open", false)] [InlineData("open", true)]
    [InlineData("elevation", false)] [InlineData("elevation", true)]
    [InlineData("groups", false)] [InlineData("groups", true)]
    public void Win32AndManagedFailuresKeepNullResultsAndReleaseTheOwnedToken(string stage, bool managed)
    {
        Exception Failure() => managed ? new InvalidOperationException("controlled failure") : new Win32Exception(5);
        SafeAccessTokenHandle? owned = null;
        var result = TokenObserver.Read(open: () =>
        {
            if (stage == "open") throw Failure();
            return owned = TokenObserver.OpenSelfToken();
        }, elevation: _ => stage == "elevation" ? throw Failure() : 0u,
            administrator: _ => stage == "groups" ? throw Failure() : false);
        var elevationFailed = stage is "open" or "elevation";
        var adminFailed = stage is "open" or "groups";
        Assert.Equal(!elevationFailed, result.TokenElevationSucceeded);
        Assert.Equal(!adminFailed, result.AdministratorEnabledSucceeded);
        Assert.Equal(elevationFailed ? null : (bool?)false, result.IsElevated);
        Assert.Equal(adminFailed ? null : (bool?)false, result.IsAdministratorEnabled);
        var detail = stage == "groups" ? result.AdministratorEnabledError! : result.TokenElevationError!;
        Assert.Equal(managed ? "managed" : "win32", detail.kind);
        Assert.Equal(stage switch
        {
            "open" => "OpenProcessToken", "elevation" => "GetTokenInformation(TokenElevation)",
            _ => "GetTokenInformation(TokenGroups)"
        }, detail.operation);
        if (managed)
        {
            Assert.Null(detail.win32Error);
            Assert.Equal(typeof(InvalidOperationException).FullName, detail.exceptionType);
            Assert.NotNull(detail.hResult);
        }
        else { Assert.Equal(5, detail.win32Error); Assert.Null(detail.exceptionType); }
        if (owned is not null) Assert.True(owned.IsClosed);
        var json = JsonSerializer.SerializeToElement(result, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        Assert.Equal(elevationFailed ? JsonValueKind.Null : JsonValueKind.False, json.GetProperty("isElevated").ValueKind);
        Assert.Equal(adminFailed ? JsonValueKind.Null : JsonValueKind.False, json.GetProperty("isAdministratorEnabled").ValueKind);
    }

    [Fact]
    public void InvalidOpenHandleIsReleasedAndNeverReportedAsNonElevated()
    {
        var invalid = new SafeAccessTokenHandle(IntPtr.Zero);
        var result = TokenObserver.Read(open: () => invalid,
            elevation: _ => throw new Xunit.Sdk.XunitException("Invalid handle reached token query."));
        Assert.True(invalid.IsClosed);
        Assert.False(result.TokenElevationSucceeded);
        Assert.False(result.AdministratorEnabledSucceeded);
        Assert.Null(result.IsElevated);
        Assert.Null(result.IsAdministratorEnabled);
        Assert.Equal(6, result.TokenElevationError!.win32Error);
    }

    [Fact]
    public void RealSelfTokenMatchesIndependentWindowsQueriesAndIsClosed()
    {
        SafeAccessTokenHandle? owned = null;
        var result = TokenObserver.Read(open: () => owned = TokenObserver.OpenSelfToken());
        using var identity = WindowsIdentity.GetCurrent();
        Assert.True(GetTokenInformation(identity.AccessToken, 20, out var elevated, sizeof(uint), out var size),
            "Independent TokenElevation query failed: " + Marshal.GetLastPInvokeError());
        Assert.Equal(sizeof(uint), size);
        Assert.True(result.TokenElevationSucceeded);
        Assert.True(result.AdministratorEnabledSucceeded);
        Assert.Equal(elevated != 0, result.IsElevated);
        Assert.Equal(new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator), result.IsAdministratorEnabled);
        Assert.True(owned!.IsClosed);
    }

    [Fact]
    public async Task RealProbeKeepsLegacyJsonPidFilenameExitAndAtomicPublicationContract()
    {
        var directory = Path.Combine(IpcIntegrationTests.Root, "artifacts", "test-data", "smoke-p1-" + Guid.NewGuid().ToString("N"));
        var cwd = Path.Combine(directory, "cwd 日本語 and spaces");
        Directory.CreateDirectory(cwd);
        var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "LaunchProbe", "LaunchProbe.exe"))
        {
            UseShellExecute = false, WorkingDirectory = cwd,
            ArgumentList = { directory, "two words", "日本語", "", "& | >" }
        };
        using var process = Process.Start(info)!;
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Equal(17, process.ExitCode);
        var path = Assert.Single(Directory.GetFiles(directory, "launch-*.json"));
        Assert.Equal($"launch-{process.Id}.json", Path.GetFileName(path));
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var json = JsonDocument.Parse(stream);
        var root = json.RootElement;
        Assert.Equal(process.Id, root.GetProperty("processId").GetInt32());
        Assert.Equal(new[] { "two words", "日本語", "", "& | >" }, root.GetProperty("arguments").EnumerateArray().Select(v => v.GetString()));
        Assert.Equal(cwd, root.GetProperty("directory").GetString());
        Assert.Equal(JsonValueKind.Number, root.GetProperty("flags").ValueKind);
        Assert.Equal(JsonValueKind.Number, root.GetProperty("showWindow").ValueKind);
        Assert.True(root.GetProperty("tokenElevationSucceeded").GetBoolean());
        Assert.True(root.GetProperty("administratorEnabledSucceeded").GetBoolean());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("tokenElevationError").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("administratorEnabledError").ValueKind);
        using var identity = WindowsIdentity.GetCurrent();
        Assert.True(GetTokenInformation(identity.AccessToken, 20, out var elevated, sizeof(uint), out _));
        Assert.Equal(elevated != 0, root.GetProperty("isElevated").GetBoolean());
        Assert.Equal(new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator), root.GetProperty("isAdministratorEnabled").GetBoolean());
        output.WriteLine(JsonSerializer.Serialize(new
        {
            processId = process.Id, tokenElevationSucceeded = true,
            isElevated = root.GetProperty("isElevated").GetBoolean(),
            administratorEnabledSucceeded = true,
            isAdministratorEnabled = root.GetProperty("isAdministratorEnabled").GetBoolean()
        }));
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int kind, out uint value, int size, out int length);
}
