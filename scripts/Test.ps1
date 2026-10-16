param(
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Debug',
    [switch]$NoBuild
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'ManagedTestResult.ps1')
# Self-contained: the existing P0 isolated consumer copies only this script and its TRX helper.
function Initialize-TestCapture {
    if ('TestRunCaptureV1' -as [type]) { return }
    Add-Type -TypeDefinition @'
using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
public sealed class TestRunCaptureResultV1 {
    public int? ExitCode;
    public string StartError;
    public string LogError;
}
public static class TestRunCaptureV1 {
    public static void ReplaceRecord(string sourcePath, string destinationPath) {
        File.Replace(sourcePath, destinationPath, null);
    }
    static string Quote(string value) {
        var text = new StringBuilder("\"");
        int slashes = 0;
        foreach (char c in value) {
            if (c == '\\') { slashes++; continue; }
            text.Append('\\', c == '"' ? slashes * 2 + 1 : slashes);
            text.Append(c);
            slashes = 0;
        }
        text.Append('\\', slashes * 2);
        return text.Append('"').ToString();
    }
    static string Pump(Stream source, Stream destination) {
        string error = null;
        var buffer = new byte[8192];
        try {
            int count;
            while ((count = source.Read(buffer, 0, buffer.Length)) != 0) {
                if (error != null) continue; // Keep draining after a disk error to avoid blocking the child.
                try { destination.Write(buffer, 0, count); destination.Flush(); }
                catch (Exception e) { error = e.GetType().Name + ": " + e.Message; }
            }
        }
        catch (Exception e) { error = (error == null ? "" : error + "; ") + e.Message; }
        finally {
            source.Dispose();
            try { destination.Dispose(); }
            catch (Exception e) { error = (error == null ? "" : error + "; ") + e.Message; }
        }
        return error;
    }
    public static TestRunCaptureResultV1 Run(string executable, string[] args, string directory, string stdout, string stderr) {
        var result = new TestRunCaptureResultV1();
        // Files were reserved with CreateNew before any test process started.
        using (var output = new FileStream(stdout, FileMode.Open, FileAccess.Write, FileShare.Read))
        using (var error = new FileStream(stderr, FileMode.Open, FileAccess.Write, FileShare.Read))
        using (var process = new Process()) {
            var arguments = new StringBuilder();
            foreach (string arg in args) { if (arguments.Length != 0) arguments.Append(' '); arguments.Append(Quote(arg)); }
            process.StartInfo = new ProcessStartInfo(executable, arguments.ToString()) {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = directory,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            try { if (!process.Start()) throw new InvalidOperationException("Process did not start."); }
            catch (Exception e) { result.StartError = e.Message; return result; }
            var outputTask = Task.Run(() => Pump(process.StandardOutput.BaseStream, output));
            var errorTask = Task.Run(() => Pump(process.StandardError.BaseStream, error));
            process.WaitForExit();
            result.ExitCode = process.ExitCode;
            Task.WaitAll(outputTask, errorTask);
            if (outputTask.Result != null || errorTask.Result != null)
                result.LogError = "stdout: " + outputTask.Result + "; stderr: " + errorTask.Result;
        }
        return result;
    }
}
'@
}
function Write-TestRunRecord {
    $temporary = Join-Path $runDirectory ('run.' + [guid]::NewGuid().ToString('N') + '.tmp')
    [IO.File]::WriteAllText($temporary, ($run | ConvertTo-Json -Depth 4), [Text.UTF8Encoding]::new($false))
    if ([IO.File]::Exists($recordPath)) {
        if (!$captureReady) { throw 'Capture helper is not initialized; existing run record retained.' }
        [TestRunCaptureV1]::ReplaceRecord($temporary, $recordPath)
    }
    else { [IO.File]::Move($temporary, $recordPath) }
}

$run = $null
$runDirectory = $null
$captureReady = $false
$phase = 'Setup'
$reason = 'LogSetupFailure'
Push-Location $root
try {
    $runId = [guid]::NewGuid().ToString('N')
    $parent = Join-Path $root "artifacts/test-runs/$Configuration"
    New-Item -ItemType Directory -Path $parent -Force | Out-Null
    $runDirectory = Join-Path $parent $runId
    # No -Force: never reuse an existing RunId directory.
    New-Item -ItemType Directory -Path $runDirectory | Out-Null
    $recordPath = Join-Path $runDirectory 'run.json'
    $run = [ordered]@{
        schemaVersion = 1; runId = $runId; configuration = $Configuration
        startedAtUtc = [DateTime]::UtcNow.ToString('o'); finishedAtUtc = $null
        overallStatus = 'Running'; nativeStatus = 'NotStarted'; nativeExitCode = $null
        managedStatus = 'NotStarted'; managedExitCode = $null
        nativeStdoutPath = Join-Path $runDirectory 'native.stdout.log'
        nativeStderrPath = Join-Path $runDirectory 'native.stderr.log'
        managedStdoutPath = Join-Path $runDirectory 'managed.stdout.log'
        managedStderrPath = Join-Path $runDirectory 'managed.stderr.log'
        trxPath = $null; managedExecuted = $null; managedPassed = $null; managedFailed = $null
        failureReason = $null; failureStage = $null
    }
    Write-TestRunRecord
    foreach ($path in @($run.nativeStdoutPath, $run.nativeStderrPath, $run.managedStdoutPath, $run.managedStderrPath)) {
        $stream = [IO.File]::Open($path, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::Read)
        $stream.Dispose()
    }
    $reason = 'InitializationFailure'
    Initialize-TestCapture
    $captureReady = $true
    if (!$NoBuild) {
        $phase = 'Build'; $reason = 'BuildFailure'
        & (Join-Path $PSScriptRoot 'Build.ps1') -Configuration $Configuration
    }
    $phase = 'Native'; $reason = 'LogWriteFailure'
    $run.nativeStatus = 'Running'
    Write-TestRunRecord
    $captured = [TestRunCaptureV1]::Run((Join-Path $root "artifacts/native/x64/$Configuration/JumpCommand.Tests.exe"), [string[]]@(), $root, $run.nativeStdoutPath, $run.nativeStderrPath)
    $run.nativeExitCode = $captured.ExitCode
    if ($captured.StartError) { $reason = 'InvocationFailure'; throw $captured.StartError }
    if ($captured.LogError) { throw $captured.LogError }
    if ($captured.ExitCode -ne 0) { $reason = 'NativeRunnerFailed'; throw "Native tests failed: exit=$($captured.ExitCode)." }
    $run.nativeStatus = 'Passed'
    Write-TestRunRecord
    Write-Host 'Native PASS exit=0'
    Select-String -LiteralPath $run.nativeStdoutPath -Pattern '^JumpCommand.Tests:' -Encoding UTF8 | ForEach-Object { Write-Host $_.Line }

    $phase = 'Managed'; $reason = 'LogWriteFailure'
    $unit = 'Launcher.Tests'
    $resultDirectory = Join-Path $root "artifacts/test-diag-p0/$Configuration/$([guid]::NewGuid().ToString('N'))"
    $run.trxPath = Join-Path $resultDirectory 'managed.trx'
    New-Item -ItemType Directory -Path $resultDirectory | Out-Null
    $run.managedStatus = 'Running'
    Write-TestRunRecord
    $reason = 'InvocationFailure'
    $dotnetCommand = Get-Command -Name dotnet -CommandType Application -ErrorAction Stop | Select-Object -First 1
    if ($null -eq $dotnetCommand -or [string]::IsNullOrWhiteSpace($dotnetCommand.Source) -or
        ![IO.Path]::IsPathRooted($dotnetCommand.Source) -or ![IO.File]::Exists($dotnetCommand.Source)) {
        throw 'dotnet executable could not be resolved to an existing full path.'
    }
    $dotnet = [string]$dotnetCommand.Source
    $reason = 'LogWriteFailure'
    $captured = [TestRunCaptureV1]::Run($dotnet, [string[]]@('test', 'tests/Launcher.Tests/Launcher.Tests.csproj', '-c', $Configuration, '--no-build', '--no-restore', '--nologo', '--results-directory', $resultDirectory, '--logger', 'trx;LogFileName=managed.trx'), $root, $run.managedStdoutPath, $run.managedStderrPath)
    $run.managedExitCode = $captured.ExitCode
    if ($captured.StartError) { $reason = 'InvocationFailure'; throw $captured.StartError }
    if ($captured.LogError) { throw $captured.LogError }
    $verdict = Get-ManagedTestVerdict -ResultPath $run.trxPath -RunnerExitCode $captured.ExitCode
    $run.managedExecuted = $verdict.Executed; $run.managedPassed = $verdict.Passed; $run.managedFailed = $verdict.Failed
    $executed = if ($null -eq $verdict.Executed) { 'unknown' } else { $verdict.Executed }
    Write-Host "Managed $($verdict.Reason) unit=$unit configuration=$Configuration executed=$executed passed=$($verdict.Passed) failed=$($verdict.Failed) runnerExitCode=$($captured.ExitCode) result=$($run.trxPath)"
    if (!$verdict.Pass) { $reason = $verdict.Reason; throw "Managed tests failed: $($verdict.Reason). $($verdict.Detail)" }
    $run.managedStatus = 'Passed'; $run.overallStatus = 'Passed'
    $run.finishedAtUtc = [DateTime]::UtcNow.ToString('o')
    $reason = 'LogWriteFailure'
    Write-TestRunRecord
    Write-Host "Managed PASS; RunId=$runId configuration=$Configuration record=$recordPath"
}
catch {
    $original = $_
    if ($null -ne $run) {
        $run.overallStatus = 'Failed'; $run.finishedAtUtc = [DateTime]::UtcNow.ToString('o')
        $run.failureReason = $reason + ': ' + $original.Exception.Message; $run.failureStage = $phase
        if ($phase -eq 'Native') { $run.nativeStatus = 'Failed' }
        if ($phase -eq 'Managed') { $run.managedStatus = 'Failed' }
        if ($run.managedStatus -eq 'NotStarted') { $run.managedStatus = 'Skipped' }
        try { Write-TestRunRecord }
        catch { Write-Host "Run record update also failed: $($_.Exception.Message)" }
        $nativeCode = if ($null -eq $run.nativeExitCode) { 'unknown' } else { $run.nativeExitCode }
        $managedCode = if ($null -eq $run.managedExitCode) { 'unknown' } else { $run.managedExitCode }
        Write-Host "Test FAIL RunId=$runId configuration=$Configuration stage=$phase reason=$($run.failureReason) nativeExitCode=$nativeCode managedExitCode=$managedCode directory=$runDirectory"
        Write-Host "Native stdout=$($run.nativeStdoutPath) stderr=$($run.nativeStderrPath)"
        Write-Host "Managed stdout=$($run.managedStdoutPath) stderr=$($run.managedStderrPath) TRX=$($run.trxPath)"
    }
    else { Write-Host "Test FAIL stage=$phase reason=$reason directory=$runDirectory; tests not started." }
    throw $original
}
finally { Pop-Location }
