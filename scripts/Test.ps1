param(
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Debug',
    [switch]$NoBuild
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'ManagedTestResult.ps1')
if (!$NoBuild) { & (Join-Path $PSScriptRoot 'Build.ps1') -Configuration $Configuration }
Push-Location $root
try {
    & ".\artifacts\native\x64\$Configuration\JumpCommand.Tests.exe"
    if ($LASTEXITCODE -ne 0) { throw 'Native tests failed.' }
    $unit = 'Launcher.Tests'
    $resultDirectory = Join-Path $root "artifacts/test-diag-p0/$Configuration/$([guid]::NewGuid().ToString('N'))"
    $resultPath = Join-Path $resultDirectory 'managed.trx'
    $runnerExitCode = $null
    try {
        New-Item -ItemType Directory -Path $resultDirectory -ErrorAction Stop | Out-Null
        & dotnet test tests/Launcher.Tests/Launcher.Tests.csproj -c $Configuration --no-build --no-restore --nologo --results-directory $resultDirectory --logger 'trx;LogFileName=managed.trx'
        $runnerExitCode = $LASTEXITCODE
    }
    catch {
        Write-Host "Managed FAIL unit=$unit configuration=$Configuration reason=InvocationFailure runnerExitCode=unknown executed=unknown result=$resultPath"
        throw
    }
    $verdict = Get-ManagedTestVerdict -ResultPath $resultPath -RunnerExitCode $runnerExitCode
    $executed = if ($null -eq $verdict.Executed) { 'unknown' } else { $verdict.Executed }
    Write-Host "Managed $($verdict.Reason) unit=$unit configuration=$Configuration executed=$executed passed=$($verdict.Passed) failed=$($verdict.Failed) runnerExitCode=$runnerExitCode result=$resultPath"
    if (!$verdict.Pass) {
        Write-Host "Managed FAIL reason=$($verdict.Reason) $($verdict.Detail)"
        throw "Managed tests failed: $($verdict.Reason). $($verdict.Detail)"
    }
    Write-Host 'Managed PASS'
}
finally { Pop-Location }
