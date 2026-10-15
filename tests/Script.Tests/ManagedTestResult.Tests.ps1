param(
    [Parameter(Mandatory = $true)][string]$WorkDirectory
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
. (Join-Path $repo 'scripts/ManagedTestResult.ps1')
if (Test-Path -LiteralPath $WorkDirectory) { throw 'WorkDirectory must be new to preserve previous evidence.' }
New-Item -ItemType Directory -Path $WorkDirectory | Out-Null
$checks = New-Object System.Collections.Generic.List[object]
function Assert-Check([string]$Name, [bool]$Condition) {
    if (!$Condition) { throw "Check failed: $Name" }
    $checks.Add([pscustomobject]@{ Name = $Name; Pass = $true })
}
function New-Trx([int]$Passed = 1, [int]$Failed = 0, [int]$Skipped = 0) {
    $total = $Passed + $Failed + $Skipped
    $executed = $Passed + $Failed
    $entries = @()
    foreach ($outcome in @('Passed', 'Failed', 'NotExecuted')) {
        $count = switch ($outcome) { 'Passed' { $Passed } 'Failed' { $Failed } 'NotExecuted' { $Skipped } }
        for ($i = 0; $i -lt $count; $i++) {
            $entries += "<UnitTestResult testName='$outcome-$i' outcome='$outcome' />"
        }
    }
    return "<TestRun xmlns='http://microsoft.com/schemas/VisualStudio/TeamTest/2010'><Results>$($entries -join '')</Results><ResultSummary outcome='Completed'><Counters total='$total' executed='$executed' passed='$Passed' failed='$Failed' error='0' timeout='0' aborted='0' inconclusive='0' passedButRunAborted='0' notRunnable='0' notExecuted='$Skipped' disconnected='0' inProgress='0' pending='0' warning='0' completed='0' /></ResultSummary></TestRun>"
}
$good = New-Trx
$cases = @(
    @{ Name = 'normal-one'; Xml = $good; Exit = 0; Pass = $true; Reason = 'Pass' },
    @{ Name = 'normal-arbitrary'; Xml = (New-Trx -Passed 7); Exit = 0; Pass = $true; Reason = 'Pass' },
    @{ Name = 'normal-mixed-skip'; Xml = (New-Trx -Passed 2 -Skipped 3); Exit = 0; Pass = $true; Reason = 'Pass' },
    @{ Name = 'zero'; Xml = (New-Trx -Passed 0); Exit = 0; Pass = $false; Reason = 'ZeroExecuted' },
    @{ Name = 'all-skipped'; Xml = (New-Trx -Passed 0 -Skipped 4); Exit = 0; Pass = $false; Reason = 'ZeroExecuted' },
    @{ Name = 'runner-nonzero-valid-trx'; Xml = $good; Exit = 9; Pass = $false; Reason = 'RunnerFailed' },
    @{ Name = 'missing'; Xml = $null; Exit = 0; Pass = $false; Reason = 'TrxMissing' },
    @{ Name = 'empty'; Xml = ''; Exit = 0; Pass = $false; Reason = 'ResultInvalid' },
    @{ Name = 'broken'; Xml = '<TestRun>'; Exit = 0; Pass = $false; Reason = 'ResultInvalid' },
    @{ Name = 'missing-counters'; Xml = ($good -replace '<Counters[^>]*/>', ''); Exit = 0; Pass = $false; Reason = 'ResultInvalid' },
    @{ Name = 'missing-executed'; Xml = ($good -replace " executed='1'", ''); Exit = 0; Pass = $false; Reason = 'ResultInvalid' },
    @{ Name = 'nonnumeric-executed'; Xml = ($good -replace "executed='1'", "executed='abc'"); Exit = 0; Pass = $false; Reason = 'ResultInvalid' },
    @{ Name = 'nonnumeric-failed'; Xml = ($good -replace "failed='0'", "failed='abc'"); Exit = 0; Pass = $false; Reason = 'ResultInvalid' },
    @{ Name = 'negative'; Xml = ($good -replace "passed='1'", "passed='-1'"); Exit = 0; Pass = $false; Reason = 'ResultInvalid' },
    @{ Name = 'overflow'; Xml = ($good -replace "executed='1'", "executed='9223372036854775808'"); Exit = 0; Pass = $false; Reason = 'ResultInvalid' },
    @{ Name = 'contradictory'; Xml = ($good -replace "executed='1'", "executed='2'"); Exit = 0; Pass = $false; Reason = 'ResultInvalid' },
    @{ Name = 'discovered-not-executed'; Xml = ($good -replace "executed='1'", "executed='0'"); Exit = 0; Pass = $false; Reason = 'ResultInvalid' },
    @{ Name = 'failed-test'; Xml = (New-Trx -Failed 1); Exit = 0; Pass = $false; Reason = 'TestsFailed' },
    @{ Name = 'aborted-summary'; Xml = ($good -replace "outcome='Completed'", "outcome='Aborted'"); Exit = 0; Pass = $false; Reason = 'ResultInvalid' },
    @{ Name = 'aborted-counter'; Xml = ($good -replace "aborted='0'", "aborted='1'"); Exit = 0; Pass = $false; Reason = 'ResultInvalid' },
    @{ Name = 'partial-results'; Xml = ($good -replace '<UnitTestResult[^>]*/>', ''); Exit = 0; Pass = $false; Reason = 'ResultInvalid' },
    @{ Name = 'wrong-namespace'; Xml = ($good -replace 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010', 'urn:wrong'); Exit = 0; Pass = $false; Reason = 'ResultInvalid' },
    @{ Name = 'duplicate-counters'; Xml = ($good -replace '(<Counters[^>]*/>)', '$1$1'); Exit = 0; Pass = $false; Reason = 'ResultInvalid' },
    @{ Name = 'dtd'; Xml = ("<!DOCTYPE TestRun [<!ENTITY sample 'test'>]>" + $good); Exit = 0; Pass = $false; Reason = 'ResultInvalid' }
)
foreach ($case in $cases) {
    $path = Join-Path $WorkDirectory "$($case.Name).trx"
    if ($null -ne $case.Xml) { [IO.File]::WriteAllText($path, $case.Xml) }
    $case.Path = $path
    $v = Get-ManagedTestVerdict -ResultPath $path -RunnerExitCode $case.Exit
    Assert-Check "verdict-$($case.Name)" ($v.Pass -eq $case.Pass -and $v.Reason -eq $case.Reason)
    if ($case.Name -eq 'missing') { Assert-Check 'missing-count-is-unknown' ($null -eq $v.Executed) }
}
$stale = Join-Path $WorkDirectory 'old.trx'
[IO.File]::WriteAllText($stale, $good)
$currentMissing = Get-ManagedTestVerdict -ResultPath (Join-Path $WorkDirectory 'current-missing.trx') -RunnerExitCode 0
Assert-Check 'old-result-does-not-substitute-current' (!$currentMissing.Pass -and $currentMissing.Reason -eq 'TrxMissing')
$unitVerdicts = @(
    (Get-ManagedTestVerdict -ResultPath $cases[0].Path -RunnerExitCode 0),
    (Get-ManagedTestVerdict -ResultPath ($cases | Where-Object Name -eq 'zero').Path -RunnerExitCode 0)
)
Assert-Check 'multiple-units-one-zero-fails' (@($unitVerdicts | Where-Object { !$_.Pass }).Count -eq 1)

# Compile a tiny fake native runner without dotnet/MSBuild or product binaries.
$mirror = Join-Path $WorkDirectory 'isolated-repo'
$scripts = Join-Path $mirror 'scripts'
$fakeBin = Join-Path $WorkDirectory 'fake-bin'
New-Item -ItemType Directory -Path $scripts, $fakeBin | Out-Null
Copy-Item -LiteralPath (Join-Path $repo 'scripts/Test.ps1') -Destination $scripts
Copy-Item -LiteralPath (Join-Path $repo 'scripts/ManagedTestResult.ps1') -Destination $scripts
[IO.File]::WriteAllText((Join-Path $scripts 'Build.ps1'), "throw 'Mock tests must use -NoBuild.'")
$source = @'
using System;
using System.IO;
class FakeRunner {
    static int Main(string[] args) {
        string role = Path.GetFileNameWithoutExtension(System.Reflection.Assembly.GetExecutingAssembly().Location);
        File.AppendAllText(Environment.GetEnvironmentVariable("P0_MARKER"), role + "\n");
        if (role == "JumpCommand.Tests") return int.Parse(Environment.GetEnvironmentVariable("P0_NATIVE_EXIT"));
        if (role != "dotnet") return 99;
        string directory = null, file = null;
        for (int i = 0; i < args.Length - 1; i++) {
            if (args[i] == "--results-directory") directory = args[i + 1];
            if (args[i] == "--logger") file = args[i + 1].Replace("trx;LogFileName=", "");
        }
        if (directory == null || file != "managed.trx") return 98;
        File.AppendAllText(Environment.GetEnvironmentVariable("P0_MARKER"), "result=" + Path.Combine(directory, file) + "\n");
        string fixture = Environment.GetEnvironmentVariable("P0_FIXTURE");
        if (!String.IsNullOrEmpty(fixture)) File.Copy(fixture, Path.Combine(directory, file), false);
        Console.WriteLine("FAKE dotnet: no real tests invoked");
        return int.Parse(Environment.GetEnvironmentVariable("P0_RUNNER_EXIT"));
    }
}
'@
$sourcePath = Join-Path $WorkDirectory 'FakeRunner.cs'
[IO.File]::WriteAllText($sourcePath, $source)
$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$fakeExe = Join-Path $fakeBin 'dotnet.exe'
& $compiler /nologo /target:exe "/out:$fakeExe" $sourcePath
if ($LASTEXITCODE -ne 0) { throw 'Fake runner compilation failed.' }
foreach ($configuration in @('Debug', 'Release')) {
    $nativeDirectory = Join-Path $mirror "artifacts/native/x64/$configuration"
    New-Item -ItemType Directory -Path $nativeDirectory -Force | Out-Null
    Copy-Item -LiteralPath $fakeExe -Destination (Join-Path $nativeDirectory 'JumpCommand.Tests.exe')
}
$shell = (Get-Process -Id $PID).Path
$processCases = @($cases | Where-Object { $_.Name -in @('normal-one', 'normal-arbitrary', 'zero', 'all-skipped',
        'runner-nonzero-valid-trx', 'missing', 'empty', 'broken', 'missing-counters', 'contradictory', 'failed-test') })
$processCases += @{ Name = 'native-failure'; Path = $cases[0].Path; Exit = 0; Pass = $false; NativeExit = 7 }
$processCases += @{ Name = 'release-normal'; Path = $cases[1].Path; Exit = 0; Pass = $true; Configuration = 'Release' }
$paths = @()
foreach ($case in $processCases) {
    $configuration = if ($case.Configuration) { $case.Configuration } else { 'Debug' }
    $marker = Join-Path $WorkDirectory "$($case.Name)-calls.txt"
    $startInfo = New-Object Diagnostics.ProcessStartInfo
    $startInfo.FileName = $shell
    $startInfo.Arguments = '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + (Join-Path $scripts 'Test.ps1') + '" -NoBuild -Configuration ' + $configuration
    $startInfo.UseShellExecute = $false
    $startInfo.CreateNoWindow = $true
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    $startInfo.EnvironmentVariables['PATH'] = $fakeBin + ';' + $env:PATH
    $startInfo.EnvironmentVariables['P0_MARKER'] = $marker
    $startInfo.EnvironmentVariables['P0_NATIVE_EXIT'] = if ($case.NativeExit) { [string]$case.NativeExit } else { '0' }
    $startInfo.EnvironmentVariables['P0_RUNNER_EXIT'] = [string]$case.Exit
    $startInfo.EnvironmentVariables['P0_FIXTURE'] = if ($case.Name -eq 'missing') { '' } else { $case.Path }
    $process = New-Object Diagnostics.Process
    $process.StartInfo = $startInfo
    try {
        [void]$process.Start()
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if (!$process.WaitForExit(30000)) { $process.Kill(); throw 'Mock process timed out.' }
        $outText = $stdout.GetAwaiter().GetResult()
        $errText = $stderr.GetAwaiter().GetResult()
        [IO.File]::WriteAllText((Join-Path $WorkDirectory "$($case.Name)-stdout.log"), $outText)
        [IO.File]::WriteAllText((Join-Path $WorkDirectory "$($case.Name)-stderr.log"), $errText)
        Assert-Check "process-$($case.Name)-exit" (($process.ExitCode -eq 0) -eq $case.Pass)
        $calls = @(Get-Content -LiteralPath $marker)
        Assert-Check "process-$($case.Name)-native-first" ($calls[0] -eq 'JumpCommand.Tests')
        if ($case.Name -eq 'native-failure') {
            Assert-Check 'native-failure-blocks-managed' ($calls.Count -eq 1)
        }
        else {
            Assert-Check "process-$($case.Name)-fake-managed" ($calls[1] -eq 'dotnet')
            $result = $calls[2].Substring('result='.Length)
            Assert-Check "process-$($case.Name)-configuration" ($result.Contains("test-diag-p0\$configuration\"))
            $paths += $result
            if ($case.Name -eq 'missing') { Assert-Check 'process-missing-unknown' ($outText -match 'executed=unknown' -and $outText -match 'TrxMissing') }
            if ($case.Name -eq 'zero') { Assert-Check 'process-zero-reason' ($outText -match 'executed=0' -and $outText -match 'ZeroExecuted') }
            if ($case.Pass) { Assert-Check "process-$($case.Name)-pass-output" ($outText -match 'Managed PASS' -and $outText -match 'runnerExitCode=0') }
        }
    }
    finally { $process.Dispose() }
}
Assert-Check 'every-process-has-unique-result-path' (@($paths | Select-Object -Unique).Count -eq $paths.Count)
$summary = [pscustomobject]@{
    ShellVersion = $PSVersionTable.PSVersion.ToString()
    VerdictCases = $cases.Count
    NormalVerdictCases = @($cases | Where-Object Pass).Count
    AbnormalVerdictCases = @($cases | Where-Object { !$_.Pass }).Count
    ProcessCases = $processCases.Count
    NormalProcessCases = @($processCases | Where-Object Pass).Count
    AbnormalProcessCases = @($processCases | Where-Object { !$_.Pass }).Count
    ChecksPassed = $checks.Count
    Checks = $checks.ToArray()
}
$summary | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $WorkDirectory 'summary.json') -Encoding UTF8
Write-Host "PASS: $($cases.Count) verdict cases, $($processCases.Count) process cases, $($checks.Count) checks. PowerShell $($summary.ShellVersion)"
