#Requires -Version 5.1
[CmdletBinding()]
param(
    [string]$Revision='HEAD',
    [string]$OutputRoot=(Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'Codex\JLLC')
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version 2.0
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
Import-Module (Join-Path $PSScriptRoot 'deploy\DevDeploy.psm1') -Force
$module=Get-Module DevDeploy
$OutputRoot=[IO.Path]::GetFullPath($OutputRoot)
$context=New-DevDeploymentContext
foreach($protected in @($repo,$context.Data,$context.StableData,$context.BackupRoot,[IO.Path]::GetDirectoryName($context.Shortcut))){
    if($OutputRoot -ieq $protected -or $OutputRoot.StartsWith($protected+'\',[StringComparison]::OrdinalIgnoreCase) -or $protected.StartsWith($OutputRoot+'\',[StringComparison]::OrdinalIgnoreCase)){
        throw 'OutputRoot overlaps repository, operational data, deployment backup or shortcuts'
    }
}
$revisionOutput=@(& git -C $repo rev-parse --verify --end-of-options ($Revision+'^{commit}'))
if($LASTEXITCODE -ne 0 -or $revisionOutput.Count -ne 1 -or $revisionOutput[0] -notmatch '^[a-f0-9]{40}$'){throw 'Commit revision could not be resolved'}
$sourceRevision=[string]$revisionOutput[0]
# Reuse the deployment physical-path/owner guards before creating build outputs.
& $module {
    param($path)
    $script:ExpectedSid=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $script:FileObservations=@{};$script:Pins=@{};$script:AclObservations=@{};$script:SafetyFault=$false
    try {
        Initialize-NativeSafety
        Assert-Directory (Nearest-Directory $path) $true
        $null=[IO.Directory]::CreateDirectory($path)
        Assert-Directory $path $true
    } finally {Close-Safety}
} $OutputRoot
$run=Join-Path $OutputRoot ('prep-'+$sourceRevision.Substring(0,8)+'-'+[guid]::NewGuid().ToString('N').Substring(0,8))
if($run.Length -gt 100){throw 'Choose a shorter OutputRoot (build workspace root must be <=100 characters)'}
$null=[IO.Directory]::CreateDirectory($run)
$source=Join-Path $run 'src';$logs=Join-Path $run 'logs';$candidate=Join-Path $run 'candidate'
$null=[IO.Directory]::CreateDirectory($logs)
$archive=Join-Path $run 'source.zip'
& git -C $repo archive --format=zip ('--output='+$archive) $sourceRevision
if($LASTEXITCODE -ne 0){throw 'Source archive failed'}
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::ExtractToDirectory($archive,$source)
$environment=@{
    DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false';DOTNET_GENERATE_ASPNET_CERTIFICATE='false';DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1'
    DOTNET_CLI_TELEMETRY_OPTOUT='1';DOTNET_NOLOGO='true';MSBUILDDISABLENODEREUSE='1';DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE='true'
    DOTNET_CLI_HOME=(Join-Path $run 'cli');TEMP=(Join-Path $run 'temp');TMP=(Join-Path $run 'temp')
    NUGET_PACKAGES=(Join-Path $OutputRoot 'packages');NUGET_HTTP_CACHE_PATH=(Join-Path $OutputRoot 'http-cache')
    NUGET_PLUGINS_CACHE_PATH=(Join-Path $run 'plugins');NUGET_SCRATCH=(Join-Path $run 'temp\nuget')
    JUMPLIST_LAUNCHER_TEST_SCOPE=$null;JUMPLIST_LAUNCHER_DEV_DATA_DIRECTORY=$null;JLL_DEV_JUMPLIST_TRANSPORT=$null
}
$saved=@{};$steps=[Collections.Generic.List[object]]::new()
function Digest([string]$Path){
    $stream=[IO.File]::OpenRead($Path);$sha=[Security.Cryptography.SHA256]::Create()
    try {return ([BitConverter]::ToString($sha.ComputeHash($stream))).Replace('-','').ToLowerInvariant()}
    finally {$sha.Dispose();$stream.Dispose()}
}
function Step([string]$Name,[string]$Command,[scriptblock]$Body){
    $log=Join-Path $logs ($Name+'.log');$clock=[Diagnostics.Stopwatch]::StartNew()
    $global:LASTEXITCODE=0
    try {
        & $Body *>&1 | Out-File -LiteralPath $log -Encoding utf8 -Confirm:$false
        if($LASTEXITCODE -ne 0){throw ($Name+' failed with exit code '+$LASTEXITCODE)}
        $steps.Add([pscustomobject]@{Name=$Name;Status='PASS';Command=$Command;Log=$log;Milliseconds=$clock.Elapsed.TotalMilliseconds})
    } catch {
        [IO.File]::AppendAllText($log,($_ | Out-String),[Text.UTF8Encoding]::new($false))
        $steps.Add([pscustomobject]@{Name=$Name;Status='FAIL';Command=$Command;Log=$log;Reason=$_.Exception.Message})
        throw
    }
}
try {
    # All writes below target this new isolated run; inherited Low confirmation
    # must not prompt inside the committed build scripts' New-Item/Copy-Item calls.
    $ConfirmPreference='None'
    $null=[IO.Directory]::CreateDirectory($environment.TEMP)
    foreach($name in $environment.Keys){$saved[$name]=[Environment]::GetEnvironmentVariable($name,'Process');[Environment]::SetEnvironmentVariable($name,$environment[$name],'Process')}
    Push-Location $source
    try {
        Step 'publish' '.\scripts\Publish-Channel.ps1 -LauncherChannel Dev' {& (Join-Path $source 'scripts\Publish-Channel.ps1') -LauncherChannel Dev}
        Step 'test-build' 'dotnet build tests/Launcher.Tests/Launcher.Tests.csproj -c Release /p:LauncherChannel=Dev /p:SkipNativeBuild=true /p:UseSharedCompilation=false /nodeReuse:false' {
            & dotnet build tests/Launcher.Tests/Launcher.Tests.csproj -c Release --nologo /p:LauncherChannel=Dev /p:SkipNativeBuild=true /p:UseSharedCompilation=false /nodeReuse:false
        }
        $filter='FullyQualifiedName~Launcher.Tests.DevTransportSettingsTests|FullyQualifiedName~Launcher.Tests.DirectChannelCompatibilityTests'
        Step 'tests' ('dotnet test --no-build --no-restore; filter: '+$filter) {
            & dotnet test tests/Launcher.Tests/Launcher.Tests.csproj -c Release --no-build --no-restore --nologo /p:LauncherChannel=Dev /p:SkipNativeBuild=true --filter $filter --logger 'trx;LogFileName=dev.trx' --results-directory $logs
        }
    } finally {Pop-Location}
    [xml]$trx=[IO.File]::ReadAllText((Join-Path $logs 'dev.trx'))
    $counts=$trx.TestRun.ResultSummary.Counters
    if([int]$counts.executed -lt 1 -or [int]$counts.failed -ne 0 -or [int]$counts.executed -ne [int]$counts.passed -or $trx.TestRun.ResultSummary.outcome -ne 'Completed'){
        throw 'Focused tests did not complete with every executed test passing'
    }
    $publish=Join-Path $source 'artifacts\Dev\Release\publish'
    $null=[IO.Directory]::CreateDirectory($candidate)
    Copy-Item -LiteralPath $publish -Destination (Join-Path $candidate 'publish') -Recurse -Confirm:$false
    $payload=Join-Path $candidate 'publish'
    $files=@(Get-ChildItem -LiteralPath $payload -Recurse -File | Sort-Object FullName | ForEach-Object {
        [pscustomobject]@{Path=$_.FullName.Substring($payload.Length+1).Replace('\','/');Size=$_.Length;SHA256=(Digest $_.FullName)}
    })
    $directories=@(Get-ChildItem -LiteralPath $payload -Recurse -Directory | ForEach-Object {$_.FullName.Substring($payload.Length+1).Replace('\','/')} | Sort-Object)
    $proof=[pscustomobject]@{Scope='Product';Channel='Dev';CommunicationMode='DevWindowMessages/1';Build='PASS';Tests='PASS';SourceRevision=$sourceRevision;CapturedAt=[DateTimeOffset]::Now.ToString('o');BuildReport=(Join-Path $run 'preparation-report.json');Steps=$steps.ToArray();SourceArchiveSHA256=(Digest $archive);EvidenceFiles=@(Get-ChildItem -LiteralPath $logs -File|ForEach-Object {[pscustomobject]@{Path=$_.FullName;SHA256=(Digest $_.FullName)}});TestFilter=$filter;Passed=[int]$counts.passed;TestScope='Focused Unit/Mock only; no operational UI/Shell/IPC smoke';PowerShell=$PSVersionTable.PSVersion.ToString()}
    $proofPath=Join-Path $candidate 'validation-evidence.json'
    [IO.File]::WriteAllText($proofPath,(ConvertTo-Json -InputObject $proof -Depth 15),[Text.UTF8Encoding]::new($false))
    $manifest=[pscustomobject]@{Schema='JumpListLauncher.Dev.Candidate/1';Channel='Dev';AppUserModelID='JumpListLauncher.Win11.Dev';CommunicationMode='DevWindowMessages/1';SourceRevision=$sourceRevision;Validation=[pscustomobject]@{Status='PASS';Build='PASS';Tests='PASS';EvidenceSHA256=(Digest $proofPath)};Files=$files;Directories=$directories}
    $manifestPath=Join-Path $candidate 'deployment-candidate.json'
    [IO.File]::WriteAllText($manifestPath,(ConvertTo-Json -InputObject $manifest -Depth 15),[Text.UTF8Encoding]::new($false))
    try {$verified=Test-DevCandidate -CandidatePath $candidate}
    catch {
        # Preserve failed evidence without leaving a discoverable valid manifest.
        [IO.File]::Move($manifestPath,(Join-Path $candidate 'deployment-candidate.failed.json'))
        throw
    }
    $hashes=@($files|Where-Object {$_.Path -in @('JumpListLauncher.Dev.exe','JumpListLauncher.Dev.dll')})
    $result=[pscustomobject]@{Status='PASS';SourceRevision=$sourceRevision;CandidatePath=$candidate;Files=$verified.Files;Hashes=$hashes;Build='PASS';Tests='PASS';Passed=[int]$counts.passed;CandidateValidation=$verified;Steps=$steps.ToArray();Logs=$logs}
    [IO.File]::WriteAllText((Join-Path $run 'preparation-report.json'),(ConvertTo-Json -InputObject $result -Depth 15),[Text.UTF8Encoding]::new($false))
    Write-Host ('SourceRevision: '+$sourceRevision)
    Write-Host ('CandidatePath: '+$candidate)
    Write-Host ('Files: '+$verified.Files+'; Build: PASS; Tests: PASS ('+$counts.passed+'); Candidate: PASS')
    foreach($entry in $hashes){Write-Host ($entry.Path+' SHA256: '+$entry.SHA256)}
    Write-Host ('Report: '+(Join-Path $run 'preparation-report.json'))
    return $candidate
} catch {
    $pendingManifest=Join-Path $candidate 'deployment-candidate.json'
    if(Test-Path -LiteralPath $pendingManifest){[IO.File]::Move($pendingManifest,(Join-Path $candidate 'deployment-candidate.failed.json'))}
    $failure=[pscustomobject]@{Status='FAIL';SourceRevision=$sourceRevision;CandidatePath=$null;Reason=$_.Exception.Message;Steps=$steps.ToArray();Logs=$logs}
    [IO.File]::WriteAllText((Join-Path $run 'preparation-report.json'),(ConvertTo-Json -InputObject $failure -Depth 15),[Text.UTF8Encoding]::new($false))
    throw
} finally {
    foreach($name in $saved.Keys){[Environment]::SetEnvironmentVariable($name,$saved[$name],'Process')}
}
