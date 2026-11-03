param(
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Debug',
    [ValidateSet('Stable', 'Dev')][string]$LauncherChannel = 'Dev'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    & (Join-Path $PSScriptRoot 'Build-Native.ps1') -Configuration $Configuration -LauncherChannel $LauncherChannel -IncludeTests
    & dotnet build Launcher.Managed.sln -c $Configuration --nologo /p:SkipNativeBuild=true "/p:LauncherChannel=$LauncherChannel"
    if ($LASTEXITCODE -ne 0) { throw 'Managed build failed.' }
}
finally { Pop-Location }
