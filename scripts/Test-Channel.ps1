param(
    [ValidateSet('Stable', 'Dev')][string]$LauncherChannel = 'Dev',
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [switch]$NoBuild
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    if (!$NoBuild) { & (Join-Path $PSScriptRoot 'Build.ps1') -LauncherChannel $LauncherChannel -Configuration $Configuration }
    # Only related unit tests: no real Shell mutation, item launch, or frozen P2b-A runner.
    & (Join-Path $root "artifacts\native\$LauncherChannel\x64\$Configuration\JumpCommand.Tests.exe")
    if ($LASTEXITCODE -ne 0) { throw 'Native channel tests failed.' }
    $filter = 'FullyQualifiedName~ItemEditorTests|FullyQualifiedName~ChannelTests|FullyQualifiedName~GroupEditorTests|FullyQualifiedName~SettingsOverviewTests|FullyQualifiedName~SettingsTests|FullyQualifiedName~GroupManagementTests|FullyQualifiedName~IpcV2ProtocolTests|(FullyQualifiedName~JumpListPersistenceTests&FullyQualifiedName!~SaveExceptionStillReturnsExistingIpcSuccessResponse)'
    & dotnet test tests/Launcher.Tests/Launcher.Tests.csproj -c $Configuration --no-build "/p:LauncherChannel=$LauncherChannel" --filter $filter
    if ($LASTEXITCODE -ne 0) { throw 'Managed channel tests failed.' }
} finally { Pop-Location }
