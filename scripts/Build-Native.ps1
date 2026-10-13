param(
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Debug',
    [switch]$IncludeTests
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (!(Test-Path -LiteralPath $vswhere)) { throw 'Visual Studio Installer / vswhere.exe is required.' }
    $msbuild = & $vswhere -latest -version '[18.0,19.0)' -products '*' -find 'MSBuild\**\Bin\MSBuild.exe'
    if ($LASTEXITCODE -ne 0 -or !$msbuild) { throw 'Visual Studio 2026 with C++ desktop development tools is required.' }
    $projects = @('src\JumpCommand\JumpCommand.vcxproj')
    if ($IncludeTests) { $projects += 'tests\JumpCommand.Tests\JumpCommand.Tests.vcxproj' }
    foreach ($project in $projects) {
        & (@($msbuild)[0]) $project /m /nologo "/p:Configuration=$Configuration" /p:Platform=x64 /verbosity:minimal
        if ($LASTEXITCODE -ne 0) { throw "Native build failed: $project" }
    }
}
finally { Pop-Location }
