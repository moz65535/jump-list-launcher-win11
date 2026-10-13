param(
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Debug',
    [switch]$NoBuild
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (!$NoBuild) { & (Join-Path $PSScriptRoot 'Build.ps1') -Configuration $Configuration }
Push-Location $root
try {
    & ".\artifacts\native\x64\$Configuration\JumpCommand.Tests.exe"
    if ($LASTEXITCODE -ne 0) { throw 'Native tests failed.' }
    & dotnet test tests/Launcher.Tests/Launcher.Tests.csproj -c $Configuration --no-build --no-restore --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Managed tests failed.' }
}
finally { Pop-Location }
