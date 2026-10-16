param(
    [Parameter(Mandatory = $true)][string]$WorkDirectory,
    [ValidateSet('All','NativeFailure','PumpOnly')][string]$Scope = 'All'
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if (Test-Path -LiteralPath $WorkDirectory) { throw 'Use a new repository-external WorkDirectory.' }
New-Item -ItemType Directory -Path $WorkDirectory | Out-Null
$checks = New-Object Collections.Generic.List[string]
$runs = New-Object Collections.Generic.List[object]
function Assert-Check([string]$Name, [bool]$Condition) {
    if (!$Condition) { throw "Check failed: $Name" }
    $checks.Add($Name)
}
function Invoke-PumpCheck {
    $tokens=$null; $errors=$null
    $ast=[Management.Automation.Language.Parser]::ParseFile("$repo/scripts/Test.ps1", [ref]$tokens, [ref]$errors)
    Assert-Check 'script-syntax' ($errors.Count -eq 0)
    $definitions=@($ast.FindAll({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Initialize-TestCapture'},$false))
    Assert-Check 'capture-initializer-found' ($definitions.Count -eq 1)
    Invoke-Expression $definitions[0].Extent.Text
    Initialize-TestCapture
    Assert-Check 'actual-capture-type-initialized' ($null -ne ('TestRunCaptureV1' -as [type]))
    Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Reflection;
public sealed class P2aPumpProbeResultR4 {
    public bool PumpInvoked;
    public string Method;
    public string ErrorText;
    public int ReadBytes;
    public int WriteAttempts;
}
public static class P2aPumpProbeR4 {
    sealed class Input : MemoryStream {
        public int ReadBytes;
        public Input() : base(new byte[100000]) { }
        public override int Read(byte[] data, int offset, int count) {
            int read = base.Read(data, offset, count);
            ReadBytes += read;
            return read;
        }
    }
    sealed class Output : MemoryStream {
        public int WriteAttempts;
        public override void Write(byte[] data, int offset, int count) {
            WriteAttempts++;
            throw new IOException("simulated mid-stream disk failure");
        }
    }
    public static P2aPumpProbeResultR4 Run() {
        Type capture = null;
        foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies()) {
            Type candidate = assembly.GetType("TestRunCaptureV1", false);
            if (candidate == null) continue;
            if (capture != null && capture != candidate) throw new InvalidOperationException("Ambiguous capture type.");
            capture = candidate;
        }
        if (capture == null) throw new InvalidOperationException("Actual capture type missing.");
        MethodInfo method = capture.GetMethod("Pump", BindingFlags.NonPublic | BindingFlags.Static,
            null, new Type[] { typeof(Stream), typeof(Stream) }, null);
        if (method == null || method.DeclaringType != capture || method.ReturnType != typeof(string))
            throw new InvalidOperationException("Actual Pump(Stream, Stream) returning string missing.");
        using (var input = new Input())
        using (var output = new Output()) {
            // The real Pump and all reflection arguments stay entirely inside C#.
            object[] arguments = new object[] { input, output };
            string error = (string)method.Invoke(null, arguments);
            return new P2aPumpProbeResultR4 {
                PumpInvoked = true, Method = method.DeclaringType.FullName + "." + method.Name,
                ErrorText = error, ReadBytes = input.ReadBytes, WriteAttempts = output.WriteAttempts
            };
        }
    }
}
'@
    try { $probe = [P2aPumpProbeR4]::Run() }
    catch {
        $detail=$_.Exception.ToString()
        [IO.File]::WriteAllText((Join-Path $WorkDirectory 'pump-exception.log'), $detail)
        throw
    }
    Assert-Check 'actual-private-Pump-selected' ($probe.Method -ceq 'TestRunCaptureV1.Pump')
    Assert-Check 'Pump-invoked-and-write-attempted' ($probe.PumpInvoked -and $probe.WriteAttempts -gt 0)
    Assert-Check 'Pump-returned-write-failure' ($probe.ErrorText -match 'IOException' -and $probe.ErrorText -match 'simulated mid-stream disk failure')
    Assert-Check 'mid-stream-write-error-detected-and-drained' ($probe.ErrorText -match 'simulated mid-stream disk failure' -and $probe.ReadBytes -eq 100000)
    return $probe
}
if ($Scope -eq 'PumpOnly') {
    $probe = Invoke-PumpCheck
    [pscustomobject]@{Scope=$Scope;ShellVersion=$PSVersionTable.PSVersion.ToString();ChecksPassed=$checks.Count;Checks=$checks.ToArray();Pump=$probe;ProcessCases=0;RealProductProcesses=$false} | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $WorkDirectory 'summary.json') -Encoding UTF8
    Write-Host "PASS: PumpOnly $($checks.Count) checks; $($probe.ReadBytes) bytes drained; no process started."
    return
}
$source = @'
using System;
using System.IO;
using System.Linq;
using System.Text;
class FakeTestProcess {
    static int Main(string[] args) {
        Console.OutputEncoding = new UTF8Encoding(false);
        string root = Environment.GetEnvironmentVariable("P2_ROOT");
        string role = Path.GetFileNameWithoutExtension(System.Reflection.Assembly.GetExecutingAssembly().Location) == "dotnet" ? "managed" : "native";
        string mode = Environment.GetEnvironmentVariable("P2_MODE");
        string evidence = Environment.GetEnvironmentVariable("P2_EVIDENCE");
        string[] previous = (Environment.GetEnvironmentVariable("P2_PRIOR_RECORDS") ?? "").Split('|');
        string[] added = Directory.GetFiles(Path.Combine(root, "artifacts", "test-runs"), "run.json", SearchOption.AllDirectories)
            .Where(path => !previous.Contains(path, StringComparer.OrdinalIgnoreCase)).ToArray();
        if (added.Length != 1) throw new InvalidOperationException("Expected exactly one new run record.");
        string record = added[0];
        File.Copy(record, Path.Combine(evidence, role + "-started.json"), false);
        File.WriteAllLines(Path.Combine(evidence, role + "-args.txt"), args);
        File.WriteAllText(Path.Combine(evidence, role + "-cwd.txt"), Environment.CurrentDirectory);
        File.WriteAllText(Path.Combine(evidence, role + "-executable.txt"), System.Reflection.Assembly.GetExecutingAssembly().Location);
        Console.WriteLine(role + " 日本語テスト");
        if (mode != "empty-stderr") Console.Error.WriteLine(role + " エラー情報");
        if (role == "native") {
            Console.WriteLine("[START] Mock.Case");
            Console.WriteLine(mode == "native-fail" ? "[FAIL] Mock.Case" : "[PASS] Mock.Case");
            Console.WriteLine("JumpCommand.Tests: 1 cases, " + (mode == "native-fail" ? "1" : "0") + " failures");
        }
        if (mode == "large") {
            for (int i=0; i<32; i++) { Console.WriteLine(new string('O',8192)); Console.Error.WriteLine(new string('E',8192)); }
        }
        if (role == "native") return mode == "native-fail" ? 7 : 0;
        string directory = null;
        for (int i=0; i<args.Length-1; i++) if (args[i] == "--results-directory") directory=args[i+1];
        if (directory == null || !args.Contains("--no-build") || !args.Contains("--no-restore") || !args.Contains("trx;LogFileName=managed.trx")) return 97;
        string fixture = Environment.GetEnvironmentVariable("P2_FIXTURE");
        if (!String.IsNullOrEmpty(fixture)) File.Copy(fixture, Path.Combine(directory,"managed.trx"),false);
        return mode == "managed-fail" ? 9 : 0;
    }
}
'@
$sourcePath = Join-Path $WorkDirectory 'FakeTestProcess.cs'
[IO.File]::WriteAllText($sourcePath, $source, [Text.UTF8Encoding]::new($false))
$fakeExe = Join-Path $WorkDirectory 'FakeTestProcess.exe'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
& $compiler @('/nologo', '/target:exe', '/codepage:65001', "/out:$fakeExe", $sourcePath)
if ($LASTEXITCODE) { throw 'Mock compilation failed.' }
function New-Fixture([int]$Passed) {
    $entries = for ($i=0; $i -lt $Passed; $i++) { "<UnitTestResult testName='case$i' outcome='Passed'/>" }
    return "<TestRun xmlns='http://microsoft.com/schemas/VisualStudio/TeamTest/2010'><Results>$($entries -join '')</Results><ResultSummary outcome='Completed'><Counters total='$Passed' executed='$Passed' passed='$Passed' failed='0' error='0' timeout='0' aborted='0' inconclusive='0' passedButRunAborted='0' notRunnable='0' notExecuted='0' disconnected='0' inProgress='0' pending='0'/></ResultSummary></TestRun>"
}
$good = Join-Path $WorkDirectory 'good.trx'
$zero = Join-Path $WorkDirectory 'zero.trx'
$broken = Join-Path $WorkDirectory 'broken.trx'
[IO.File]::WriteAllText($good, (New-Fixture 3))
[IO.File]::WriteAllText($zero, (New-Fixture 0))
[IO.File]::WriteAllText($broken, '<TestRun>')
function New-Mirror([string]$Name) {
    $mirror = Join-Path $WorkDirectory $Name
    New-Item -ItemType Directory -Path "$mirror/scripts", "$mirror/fake-bin" | Out-Null
    Copy-Item -LiteralPath "$repo/scripts/Test.ps1", "$repo/scripts/ManagedTestResult.ps1" -Destination "$mirror/scripts"
    [IO.File]::WriteAllText("$mirror/scripts/Build.ps1", "throw 'No real build allowed.'")
    # Make the caller's diagnostic pipe encoding explicit on both PowerShell versions.
    [IO.File]::WriteAllText("$mirror/scripts/Invoke-Test.ps1", @'
param([string]$Configuration, [switch]$NoBuild)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
& (Join-Path $PSScriptRoot 'Test.ps1') -Configuration $Configuration -NoBuild:$NoBuild
'@)
    Copy-Item -LiteralPath $fakeExe -Destination "$mirror/fake-bin/dotnet.exe"
    foreach ($config in @('Debug','Release')) {
        New-Item -ItemType Directory -Path "$mirror/artifacts/native/x64/$config" -Force | Out-Null
        Copy-Item -LiteralPath $fakeExe -Destination "$mirror/artifacts/native/x64/$config/JumpCommand.Tests.exe"
    }
    return $mirror
}
function Invoke-Case([string]$Name, [string]$Mirror, [string]$Mode = 'normal', [string]$Fixture = $good, [string]$Configuration = 'Debug', [bool]$Build = $false, [bool]$Pass = $true) {
    $evidence = Join-Path $WorkDirectory $Name
    New-Item -ItemType Directory -Path $evidence | Out-Null
    $info = New-Object Diagnostics.ProcessStartInfo
    $info.FileName = (Get-Process -Id $PID).Path
    $info.Arguments = '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + "$Mirror/scripts/Invoke-Test.ps1" + '" -Configuration ' + $Configuration
    if (!$Build) { $info.Arguments += ' -NoBuild' }
    $info.UseShellExecute = $false; $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true; $info.RedirectStandardError = $true
    $info.StandardOutputEncoding = [Text.Encoding]::UTF8
    $info.StandardErrorEncoding = [Text.Encoding]::UTF8
    $info.EnvironmentVariables['PATH'] = "$Mirror/fake-bin;" + $env:PATH
    $info.EnvironmentVariables['P2_ROOT'] = $Mirror
    $info.EnvironmentVariables['P2_MODE'] = $Mode
    $info.EnvironmentVariables['P2_EVIDENCE'] = $evidence
    $info.EnvironmentVariables['P2_FIXTURE'] = $Fixture
    $recordRoot = Join-Path $Mirror 'artifacts/test-runs'
    $previous = @(if ([IO.Directory]::Exists($recordRoot)) { [IO.Directory]::GetFiles($recordRoot, 'run.json', [IO.SearchOption]::AllDirectories) })
    $info.EnvironmentVariables['P2_PRIOR_RECORDS'] = $previous -join '|'
    $process = [Diagnostics.Process]::Start($info)
    try {
        $outTask = $process.StandardOutput.ReadToEndAsync(); $errTask = $process.StandardError.ReadToEndAsync()
        if (!$process.WaitForExit(60000)) { throw "Unexpected mock timeout: $Name" }
        $text = $outTask.GetAwaiter().GetResult(); $errors = $errTask.GetAwaiter().GetResult()
        [IO.File]::WriteAllText("$evidence/caller.stdout.log", $text)
        [IO.File]::WriteAllText("$evidence/caller.stderr.log", $errors)
        [IO.File]::WriteAllText("$evidence/caller.exit.txt", [string]$process.ExitCode)
        Assert-Check "$Name-process-exit" (($process.ExitCode -eq 0) -eq $Pass)
        $runs.Add([pscustomobject]@{Name=$Name;ExitCode=$process.ExitCode;ExpectedPass=$Pass})
    } finally { $process.Dispose() }
    $records = @(if ([IO.Directory]::Exists($recordRoot)) { [IO.Directory]::GetFiles($recordRoot, 'run.json', [IO.SearchOption]::AllDirectories) | Where-Object { $previous -notcontains $_ } })
    $expectedRecords = if ($Name -eq 'folder-create-failure') { 0 } else { 1 }
    Assert-Check "$Name-new-record-count" ($records.Count -eq $expectedRecords)
    $record = if ($records.Count -eq 1) { $records[0] } else { $null }
    $json = if ($record) { Get-Content -LiteralPath $record -Raw -Encoding UTF8 | ConvertFrom-Json } else { $null }
    return [pscustomobject]@{Record=$record;Json=$json;Evidence=$evidence;Text=$text;Errors=$errors}
}

$mirror = New-Mirror '履歴 repo with spaces'
$failed = Invoke-Case 'native-failure' $mirror 'native-fail' $good 'Debug' $false $false
Assert-Check 'native-real-exit-seven' ($failed.Json.nativeExitCode -eq 7)
Assert-Check 'native-failure-skips-managed' ($failed.Json.nativeStatus -eq 'Failed' -and $failed.Json.managedStatus -eq 'Skipped' -and $null -eq $failed.Json.managedExitCode -and !(Test-Path -LiteralPath "$($failed.Evidence)/managed-started.json"))
Assert-Check 'failure-paths-and-reason-visible' ($failed.Text.Contains($failed.Json.runId) -and $failed.Text.Contains('NativeRunnerFailed') -and $failed.Text.Contains($failed.Json.nativeStdoutPath) -and $failed.Text.Contains($failed.Json.managedStderrPath))
Assert-Check 'native-failure-started-and-record-valid' ((Test-Path -LiteralPath "$($failed.Evidence)/native-started.json") -and $failed.Json.overallStatus -eq 'Failed' -and $failed.Json.failureReason.StartsWith('NativeRunnerFailed:') -and $null -ne $failed.Json.finishedAtUtc)
$failedStdout = [IO.File]::ReadAllText($failed.Json.nativeStdoutPath, [Text.Encoding]::UTF8)
$failedStderr = [IO.File]::ReadAllText($failed.Json.nativeStderrPath, [Text.Encoding]::UTF8)
Assert-Check 'native-failure-streams-separated' ($failedStdout.Contains('[FAIL] Mock.Case') -and !$failedStdout.Contains('エラー情報') -and $failedStderr.Contains('エラー情報') -and !$failedStderr.Contains('[FAIL]'))
if ($Scope -eq 'NativeFailure') {
    [pscustomobject]@{Scope=$Scope;ChecksPassed=$checks.Count;Checks=$checks.ToArray();ProcessCases=$runs.Count;NativeExitCode=$failed.Json.nativeExitCode;CallerExitCode=$runs[0].ExitCode;Record=$failed.Record} | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $WorkDirectory 'summary.json') -Encoding UTF8
    Write-Host "PASS: NativeFailure $($checks.Count) checks; native exit=7; caller nonzero."
    return
}
$failureHashes = @(Get-ChildItem -LiteralPath (Split-Path -Parent $failed.Record) -File | ForEach-Object { [pscustomobject]@{Path=$_.FullName;Size=$_.Length;Hash=(Get-FileHash -LiteralPath $_.FullName).Hash} })
$normal = Invoke-Case 'normal-after-failure' $mirror
Assert-Check 'normal-record-states-counts' ($normal.Json.overallStatus -eq 'Passed' -and $normal.Json.nativeStatus -eq 'Passed' -and $normal.Json.managedStatus -eq 'Passed' -and $normal.Json.nativeExitCode -eq 0 -and $normal.Json.managedExitCode -eq 0 -and $normal.Json.managedExecuted -eq 3 -and $normal.Json.managedPassed -eq 3 -and $normal.Json.managedFailed -eq 0)
Assert-Check 'managed-PATH-first-mock-executable' ([IO.File]::ReadAllText("$($normal.Evidence)/managed-executable.txt") -eq [IO.Path]::GetFullPath((Join-Path $mirror 'fake-bin/dotnet.exe')))
Assert-Check 'failure-then-success-run-id-unique' ($failed.Json.runId -cne $normal.Json.runId)
foreach ($file in $failureHashes) { Assert-Check "first-failure-preserved-$([IO.Path]::GetFileName($file.Path))" ((Get-FileHash -LiteralPath $file.Path).Hash -eq $file.Hash -and (Get-Item -LiteralPath $file.Path).Length -eq $file.Size) }
foreach ($role in @('native','managed')) {
    $stdout = [IO.File]::ReadAllText($normal.Json.($role+'StdoutPath'), [Text.Encoding]::UTF8)
    $stderr = [IO.File]::ReadAllText($normal.Json.($role+'StderrPath'), [Text.Encoding]::UTF8)
    Assert-Check "$role-separated-UTF8-Japanese" ($stdout.Contains("$role 日本語テスト") -and !$stdout.Contains('エラー情報') -and $stderr.Contains("$role エラー情報") -and !$stderr.Contains('日本語テスト'))
    $observed = Get-Content -LiteralPath "$($normal.Evidence)/$role-started.json" -Raw -Encoding UTF8 | ConvertFrom-Json
    Assert-Check "$role-start-record-before-body" ($observed.overallStatus -eq 'Running' -and $observed.($role+'Status') -eq 'Running' -and $null -eq $observed.($role+'ExitCode') -and $null -eq $observed.finishedAtUtc)
    Assert-Check "$role-working-directory-preserved" ([IO.File]::ReadAllText("$($normal.Evidence)/$role-cwd.txt") -eq $mirror)
}
$nativeText = [IO.File]::ReadAllText($normal.Json.nativeStdoutPath)
Assert-Check 'START-before-PASS-preserved' ($nativeText.IndexOf('[START] Mock.Case') -ge 0 -and $nativeText.IndexOf('[START] Mock.Case') -lt $nativeText.IndexOf('[PASS] Mock.Case'))
$rawRecord = [IO.File]::ReadAllText($normal.Record)
Assert-Check 'UTC-ISO-string-fields' ($rawRecord -match '"startedAtUtc"\s*:\s*"[0-9T:.\-]+Z"' -and $rawRecord -match '"finishedAtUtc"\s*:\s*"[0-9T:.\-]+Z"')
Assert-Check 'TRX-P0-path-and-current-file' ($normal.Json.trxPath.Contains('test-diag-p0\Debug\') -and (Test-Path -LiteralPath $normal.Json.trxPath))
$managedObserved = Get-Content -LiteralPath "$($normal.Evidence)/managed-started.json" -Raw -Encoding UTF8 | ConvertFrom-Json
Assert-Check 'Native-before-Managed' ($managedObserved.nativeStatus -eq 'Passed' -and $managedObserved.nativeExitCode -eq 0)
$release = Invoke-Case 'release-normal' $mirror 'normal' $good 'Release'
Assert-Check 'configurations-separated' ($release.Json.configuration -eq 'Release' -and $release.Record.Contains('test-runs\Release\') -and $release.Json.runId -cne $normal.Json.runId -and $release.Json.trxPath -cne $normal.Json.trxPath)
foreach ($case in @(
    @{Name='managed-nonzero';Mode='managed-fail';Fixture=$good;Reason='RunnerFailed';Code=9},
    @{Name='missing-trx';Mode='normal';Fixture='';Reason='TrxMissing';Code=0},
    @{Name='broken-trx';Mode='normal';Fixture=$broken;Reason='ResultInvalid';Code=0},
    @{Name='zero-trx';Mode='normal';Fixture=$zero;Reason='ZeroExecuted';Code=0}
)) {
    $r = Invoke-Case $case.Name $mirror $case.Mode $case.Fixture 'Debug' $false $false
    Assert-Check "$($case.Name)-classification-and-code" ($r.Json.overallStatus -eq 'Failed' -and $r.Json.managedStatus -eq 'Failed' -and $r.Json.managedExitCode -eq $case.Code -and $r.Json.failureReason.StartsWith($case.Reason+':'))
    Assert-Check "$($case.Name)-finished-and-logs" ($null -ne $r.Json.finishedAtUtc -and (Test-Path -LiteralPath $r.Json.managedStdoutPath) -and (Test-Path -LiteralPath $r.Json.managedStderrPath))
}
$empty = Invoke-Case 'empty-stderr' $mirror 'empty-stderr'
Assert-Check 'empty-stderr-executed-vs-unexecuted' ((Get-Item -LiteralPath $empty.Json.nativeStderrPath).Length -eq 0 -and (Get-Item -LiteralPath $empty.Json.managedStderrPath).Length -eq 0 -and $empty.Json.managedStatus -eq 'Passed' -and (Get-Item -LiteralPath $failed.Json.managedStderrPath).Length -eq 0 -and $failed.Json.managedStatus -eq 'Skipped')
$large = Invoke-Case 'large-both-streams' $mirror 'large'
Assert-Check 'large-concurrent-streams-not-truncated' ((Get-Item -LiteralPath $large.Json.nativeStdoutPath).Length -gt 262144 -and (Get-Item -LiteralPath $large.Json.nativeStderrPath).Length -gt 262144 -and (Get-Item -LiteralPath $large.Json.managedStdoutPath).Length -gt 262144 -and (Get-Item -LiteralPath $large.Json.managedStderrPath).Length -gt 262144)

foreach ($role in @('stdout','stderr','record')) {
    $faultMirror = New-Mirror "fault-$role"
    $hook = @'
$entry = Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot '../artifacts/test-runs') -Filter run.json -Recurse | Select-Object -First 1
$record = Get-Content -LiteralPath $entry.FullName -Raw -Encoding UTF8 | ConvertFrom-Json
'@
    if ($role -eq 'record') { $hook += "`n" + '$global:P2RecordLock = [IO.File]::Open($entry.FullName, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::None)' }
    else {
        $property = if ($role -eq 'stdout') { 'nativeStdoutPath' } else { 'nativeStderrPath' }
        $hook += "`n" + '$path = $record.' + $property + "`n" + 'Remove-Item -LiteralPath $path; New-Item -ItemType Directory -Path $path | Out-Null'
    }
    [IO.File]::WriteAllText("$faultMirror/scripts/Build.ps1", $hook)
    $r = Invoke-Case "fault-$role-result" $faultMirror 'normal' $good 'Debug' $true $false
    Assert-Check "$role-save-failure-no-process" (!(Test-Path -LiteralPath "$($r.Evidence)/native-started.json") -and $r.Text -match 'LogWriteFailure' -and $r.Text -notmatch 'Managed PASS')
    if ($role -eq 'record') { Assert-Check 'record-secondary-error-reported' ($r.Text -match 'Run record update also failed' -and $r.Json.overallStatus -eq 'Running') }
    else { Assert-Check "$role-save-failure-null-exit" ($null -eq $r.Json.nativeExitCode -and $r.Json.nativeStatus -eq 'Failed' -and $r.Json.managedStatus -eq 'Skipped') }
}
$missingMirror = New-Mirror 'missing-executable'
Remove-Item -LiteralPath "$missingMirror/artifacts/native/x64/Debug/JumpCommand.Tests.exe"
$r = Invoke-Case 'native-start-failure' $missingMirror 'normal' $good 'Debug' $false $false
Assert-Check 'native-start-failure-unknown-exit' ($null -eq $r.Json.nativeExitCode -and $r.Json.failureReason.StartsWith('InvocationFailure:') -and $r.Json.managedStatus -eq 'Skipped')
$badManaged = New-Mirror 'bad-managed-executable'
[IO.File]::WriteAllText("$badManaged/fake-bin/dotnet.exe", 'Invalid executable format')
$r = Invoke-Case 'managed-start-failure' $badManaged 'normal' $good 'Debug' $false $false
Assert-Check 'managed-start-failure-unknown-exit' ($r.Json.nativeExitCode -eq 0 -and $null -eq $r.Json.managedExitCode -and $r.Json.failureReason.StartsWith('InvocationFailure:') -and $r.Json.managedStatus -eq 'Failed')
$folderMirror = New-Mirror 'blocked-log-folder'
[IO.File]::WriteAllText("$folderMirror/artifacts/test-runs", 'block directory creation')
$r = Invoke-Case 'folder-create-failure' $folderMirror 'normal' $good 'Debug' $false $false
Assert-Check 'folder-failure-prevents-tests' (!(Test-Path -LiteralPath "$($r.Evidence)/native-started.json") -and $r.Text -match 'LogSetupFailure' -and $r.Text -match 'tests not started')

$pumpResult = Invoke-PumpCheck
$recordIds = @(Get-ChildItem -LiteralPath "$mirror/artifacts/test-runs" -Filter run.json -Recurse | ForEach-Object { (Get-Content -LiteralPath $_.FullName -Raw -Encoding UTF8 | ConvertFrom-Json).runId })
Assert-Check 'all-history-run-ids-unique' ($recordIds.Count -eq @($recordIds | Select-Object -Unique).Count -and $recordIds.Count -eq 9)
$summary = [pscustomobject]@{ShellVersion=$PSVersionTable.PSVersion.ToString();ChecksPassed=$checks.Count;Checks=$checks.ToArray();ProcessCases=$runs.Count;Runs=$runs.ToArray();Pump=$pumpResult;RealProductProcesses=$false}
$summary | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $WorkDirectory 'summary.json') -Encoding UTF8
Write-Host "PASS: $($checks.Count) checks; $($runs.Count) mock Test.ps1 processes; PowerShell $($summary.ShellVersion)."
