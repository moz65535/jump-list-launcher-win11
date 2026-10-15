param([Parameter(Mandatory = $true)][string]$WorkDirectory)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if (Test-Path -LiteralPath $WorkDirectory) { throw 'Use a new isolated WorkDirectory.' }
New-Item -ItemType Directory -Path $WorkDirectory | Out-Null
$checks = [Collections.Generic.List[string]]::new()
function Assert-Check([string]$Name, [bool]$Condition) {
    if (!$Condition) { throw "Check failed: $Name" }
    $checks.Add($Name)
}
function Invoke-Captured([string]$Name, [string]$Executable, [string[]]$Arguments) {
    $info = [Diagnostics.ProcessStartInfo]::new($Executable)
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.WorkingDirectory = $WorkDirectory
    foreach ($arg in $Arguments) { $info.ArgumentList.Add($arg) }
    $process = [Diagnostics.Process]::new()
    $process.StartInfo = $info
    try {
        [void]$process.Start()
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if (!$process.WaitForExit(120000)) { throw "Unexpected timeout: $Name" }
        $text = $stdout.GetAwaiter().GetResult()
        $errorText = $stderr.GetAwaiter().GetResult()
        [IO.File]::WriteAllText((Join-Path $WorkDirectory "$Name.stdout.log"), $text)
        [IO.File]::WriteAllText((Join-Path $WorkDirectory "$Name.stderr.log"), $errorText)
        return [pscustomobject]@{ ExitCode=$process.ExitCode; Text=$text; ErrorText=$errorText }
    }
    finally { $process.Dispose() }
}
function Get-OpenCases([string]$Text) {
    $open = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($line in ($Text -split '\r?\n')) {
        if ($line -match '^\[START\] (\S+)') { [void]$open.Add($Matches[1]) }
        elseif ($line -match '^\[(PASS|FAIL)\] (\S+)') { [void]$open.Remove($Matches[2]) }
    }
    return @($open)
}
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$msbuildPaths = @(& $vswhere -latest -version '[18.0,19.0)' -products '*' -find 'MSBuild\**\Bin\MSBuild.exe')
if ($LASTEXITCODE -ne 0 -or !$msbuildPaths.Count) { throw 'VS 2026 MSBuild is required.' }
$msbuild = $msbuildPaths[0]
# Build the test-only harness using the existing Native project's compiler settings.
[xml]$project = Get-Content -LiteralPath "$repo\tests\JumpCommand.Tests\JumpCommand.Tests.vcxproj" -Raw
$ns = [Xml.XmlNamespaceManager]::new($project.NameTable)
$ns.AddNamespace('m', $project.DocumentElement.NamespaceURI)
$project.SelectSingleNode('//m:ProjectGuid', $ns).InnerText = '{' + [guid]::NewGuid().ToString() + '}'
$project.SelectSingleNode('//m:OutDir', $ns).InnerText = $WorkDirectory + '\harness\$(Configuration)\'
$project.SelectSingleNode('//m:IntDir', $ns).InnerText = $WorkDirectory + '\obj\$(Configuration)\'
$project.SelectSingleNode('//m:ClCompile[@Include]', $ns).SetAttribute('Include', "$repo\tests\JumpCommand.Tests\RunnerHarness.cpp")
$projectPath = Join-Path $WorkDirectory 'RunnerHarness.vcxproj'
$project.Save($projectPath)
$nativeIds = @{}
$harnessResults = @()
foreach ($configuration in @('Debug', 'Release')) {
    $build = Invoke-Captured "harness-build-$configuration" $msbuild @($projectPath, '/m', '/nologo', '/verbosity:normal', "/p:Configuration=$configuration", '/p:Platform=x64')
    Assert-Check "$configuration-harness-build" ($build.ExitCode -eq 0)
    Assert-Check "$configuration-harness-no-diagnostics" (($build.Text + $build.ErrorText) -notmatch '(?im):\s*(warning|error|警告|エラー)\s+[A-Z]+[0-9]+')
    $harness = Join-Path $WorkDirectory "harness/$configuration/RunnerHarness.exe"
    $modeLogs = @{}
    foreach ($mode in @('start-visible', 'fail', 'exception', 'unknown-exception', 'duplicate', 'write-failure', 'order-a', 'order-b', 'empty')) {
        $log = Join-Path $WorkDirectory "harness-$configuration-$mode.log"
        $result = Invoke-Captured "harness-$configuration-$mode" $harness @($mode, $log)
        $text = [IO.File]::ReadAllText($log)
        $expectedCode = if ($mode -in @('start-visible', 'order-a', 'order-b')) { 0 } else { 1 }
        Assert-Check "$configuration-$mode-exit" ($result.ExitCode -eq $expectedCode)
        if ($mode -eq 'write-failure') {
            Assert-Check "$configuration-output-failure-prevents-body" ($result.ErrorText -match 'diagnostic output failed' -and $result.ErrorText -notmatch '\[BODY\]' -and $text.Length -eq 0)
        }
        $modeLogs[$mode] = $text
        $harnessResults += [pscustomobject]@{ Configuration=$configuration; Mode=$mode; ExitCode=$result.ExitCode; ExpectedExitCode=$expectedCode; Log=$log }
    }
    $empty = $modeLogs['empty']
    Assert-Check "$configuration-empty-registration-error" ($empty -match '(?m)^\[ERROR\] Native test runner: no test cases registered\r?$')
    Assert-Check "$configuration-empty-no-START" ([regex]::Matches($empty, '(?m)^\[START\]').Count -eq 0)
    Assert-Check "$configuration-empty-no-PASS" ([regex]::Matches($empty, '(?m)^\[PASS\]').Count -eq 0)
    Assert-Check "$configuration-empty-no-success-summary" ($empty -notmatch 'JumpCommand.Tests:.*0 failures')
    $visible = $modeLogs['start-visible']
    Assert-Check "$configuration-START-before-body-before-PASS" ($visible.IndexOf('[START] Harness.Visible') -lt $visible.IndexOf('[BODY] Harness.Visible') -and $visible.IndexOf('[BODY] Harness.Visible') -lt $visible.IndexOf('[PASS] Harness.Visible'))
    Assert-Check "$configuration-FAIL-identifies-assertion" ($modeLogs['fail'] -match '\[START\] Harness.FalseAssertion' -and $modeLogs['fail'] -match '\[FAIL\] Harness.FalseAssertion assertion=false expected=true: mock condition must be true source=RunnerHarness.cpp:[0-9]+')
    Assert-Check "$configuration-std-exception-and-continuation" ($modeLogs['exception'] -match '\[FAIL\] Harness.Throws exception type=.*runtime_error.*message=mock exception' -and $modeLogs['exception'] -match '\[PASS\] Harness.AfterException' -and $modeLogs['exception'] -match '2 cases, 1 failures')
    Assert-Check "$configuration-unknown-exception" ($modeLogs['unknown-exception'] -match '\[FAIL\] Harness.Throws exception type=unknown' -and $modeLogs['unknown-exception'] -match '2 cases, 1 failures')
    Assert-Check "$configuration-duplicate-prevents-all-bodies" ($modeLogs['duplicate'] -match 'duplicate ID=Harness.Duplicate first=RunnerHarness.cpp:[0-9]+ conflicting=RunnerHarness.cpp:[0-9]+' -and $modeLogs['duplicate'] -notmatch '\[START\]|\[BODY\]|\[PASS\]' -and $modeLogs['duplicate'] -match '0 cases, 1 failures')
    $orderA = @([regex]::Matches($modeLogs['order-a'], '(?m)^\[START\] (\S+)') | ForEach-Object { $_.Groups[1].Value })
    $orderB = @([regex]::Matches($modeLogs['order-b'], '(?m)^\[START\] (\S+)') | ForEach-Object { $_.Groups[1].Value })
    Assert-Check "$configuration-IDs-independent-of-order" (($orderA -join ',') -ne ($orderB -join ',') -and (($orderA | Sort-Object) -join ',') -ceq (($orderB | Sort-Object) -join ','))

    $native = Invoke-Captured "native-$configuration" "$repo\artifacts\native\x64\$configuration\JumpCommand.Tests.exe" @()
    $starts = @([regex]::Matches($native.Text, '(?m)^\[START\] (\S+)') | ForEach-Object { $_.Groups[1].Value })
    $passes = @([regex]::Matches($native.Text, '(?m)^\[PASS\] (\S+)') | ForEach-Object { $_.Groups[1].Value })
    $nativeIds[$configuration] = $starts
    Assert-Check "$configuration-native-exit" ($native.ExitCode -eq 0)
    Assert-Check "$configuration-native-38-unique" ($starts.Count -eq 38 -and @($starts | Select-Object -Unique).Count -eq 38)
    Assert-Check "$configuration-native-38-paired" ($passes.Count -eq 38 -and ($starts -join ',') -ceq ($passes -join ','))
    $locations = @([regex]::Matches($native.Text, '(?m)^\[START\].*source=(\S+)') | ForEach-Object { $_.Groups[1].Value })
    Assert-Check "$configuration-each-case-has-own-source-location" ($locations.Count -eq 38 -and @($locations | Select-Object -Unique).Count -eq 38 -and @($locations | Where-Object { $_ -notmatch '^main.cpp:[0-9]+$' }).Count -eq 0)
    Assert-Check "$configuration-native-summary" ($native.Text -match 'JumpCommand.Tests: 38 cases, 0 failures' -and $native.Text -notmatch '\[FAIL\]|\[ERROR\]')
    Assert-Check "$configuration-native-no-unfinished" (@(Get-OpenCases $native.Text).Count -eq 0)
    $lines = @($native.Text -split '\r?\n' | Where-Object { $_ -match '^\[(START|PASS)\]' })
    $pairs = $true
    for ($i = 0; $i -lt $lines.Count; $i += 2) {
        if ($lines[$i] -notmatch '^\[START\]' -or $lines[$i + 1] -notmatch '^\[PASS\]') { $pairs = $false }
    }
    Assert-Check "$configuration-native-sequential-pairs" $pairs
    # Truncate a real saved transcript in memory; do not crash or hang a process.
    $lastStart = $native.Text.LastIndexOf('[START]')
    $lastStartEnd = $native.Text.IndexOf("`n", $lastStart)
    $partial = $native.Text.Substring(0, $lastStartEnd + 1)
    $open = @(Get-OpenCases $partial)
    Assert-Check "$configuration-partial-log-identifies-last-start" ($open.Count -eq 1 -and $open[0] -ceq 'CommandLine.RunItem')
}
Assert-Check 'Debug-Release-IDs-and-order-match' (($nativeIds.Debug -join ',') -ceq ($nativeIds.Release -join ','))
Assert-Check 'same-argc-inputs-distinguished' (@($nativeIds.Debug | Where-Object { $_ -like 'CommandLine.*' }).Count -eq 12)
Assert-Check 'header-variants-distinguished' (@($nativeIds.Debug | Where-Object { $_ -like 'IpcV2.Invalid*Rejected' }).Count -eq 3)
Assert-Check 'bad-json-variants-distinguished' (@($nativeIds.Debug | Where-Object { $_ -like 'Json.*Rejected' }).Count -eq 10)
$summary = [pscustomobject]@{ChecksPassed=$checks.Count;Checks=$checks.ToArray();HarnessRuns=$harnessResults;NativeCasesPerConfiguration=38;NativeIds=$nativeIds;RealCrashHangInjection=$false}
$summary | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $WorkDirectory 'summary.json') -Encoding utf8
Write-Host "PASS: $($checks.Count) checks; $($harnessResults.Count) harness runs; Debug/Release Native 38 cases each."
