#Requires -Version 7.0
# Only private JLLT fixtures and owned dummy processes. Never invokes Deploy-Dev.ps1.
[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$ReferencePublish,[Parameter(Mandatory=$true)][string]$ResultsPath,[switch]$WindowMessages,[switch]$CandidateChecksOnly,[switch]$UsabilityOnly,[string]$PrepareOutputRoot)
Set-StrictMode -Version 2.0
$ErrorActionPreference='Stop'
$ConfirmPreference='Low' # Every production write must remain non-interactive under this preference too.
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
Import-Module (Join-Path $repo 'scripts\deploy\DevDeploy.psm1') -Force
$module=Get-Module DevDeploy
$root=Join-Path ([Environment]::GetFolderPath('UserProfile')) ('JLLT\ocd-'+[guid]::NewGuid().ToString('N').Substring(0,8))
$null=[IO.Directory]::CreateDirectory($root);$null=[IO.Directory]::CreateDirectory($ResultsPath)
$rows=[Collections.Generic.List[object]]::new()
$required=@('JumpListLauncher.Dev.exe','JumpListLauncher.Dev.dll','JumpListLauncher.Dev.deps.json','JumpListLauncher.Dev.runtimeconfig.json','JumpCommand.exe','JumpNavAsm.exe','JumpListLauncher.NavIcons.Dev.dll','msvcp140.dll','vcruntime140.dll','vcruntime140_1.dll')
if($WindowMessages){$required=@('JumpListLauncher.Dev.exe','JumpListLauncher.Dev.dll','JumpListLauncher.Dev.deps.json','JumpListLauncher.Dev.runtimeconfig.json','JumpRunAsm.exe','JumpNavAsm.exe','JumpListLauncher.NavIcons.Dev.dll')}
# PS5.1's built-in Get-FileHash uses member-name ForEach-Object, which fails under
# ConfirmPreference=Low in this host. The deployment core already hashes streams directly.
function Fixture-FileHash([string]$Path,[string]$Algorithm='SHA256'){
    if($Algorithm -ne 'SHA256'){throw 'Fixture SHA256 only'}
    $stream=[IO.File]::OpenRead($Path);$sha=[Security.Cryptography.SHA256]::Create()
    try {[pscustomobject]@{Hash=([BitConverter]::ToString($sha.ComputeHash($stream))).Replace('-','')}}finally{$sha.Dispose();$stream.Dispose()}
}
function Write-Json([string]$Path,$Value){[IO.File]::WriteAllText($Path,(ConvertTo-Json -InputObject $Value -Depth 25),[Text.UTF8Encoding]::new($false))}
function Fixture {
    $path=Join-Path ([IO.Path]::GetDirectoryName($root)) ('ocd-'+[guid]::NewGuid().ToString('N').Substring(0,8))
    $null=[IO.Directory]::CreateDirectory($path)
    Write-Json (Join-Path $path 'isolated-test-root.json') ([pscustomobject]@{Purpose='JLL_DEPLOY_ISOLATION_V1'})
    $ctx=New-IsolatedDeploymentContext $path
    foreach($p in @($ctx.Publish,$ctx.Stable,$ctx.Data,$ctx.StableData,[IO.Path]::GetDirectoryName($ctx.Shortcut),(Join-Path $ctx.Candidates 'ready\publish\licenses'))){$null=[IO.Directory]::CreateDirectory($p)}
    $package=Join-Path $ctx.Candidates 'ready';$payload=Join-Path $package 'publish'
    foreach($name in $required){[IO.File]::Copy((Join-Path $ReferencePublish $name),(Join-Path $payload $name),$false)}
    [IO.File]::WriteAllText((Join-Path $payload 'licenses\fixture.txt'),'isolation fixture only')
    [IO.File]::WriteAllText((Join-Path $payload 'version.txt'),'v2')
    foreach($file in Get-ChildItem -LiteralPath $payload -Recurse -File){$dest=Join-Path $ctx.Publish $file.FullName.Substring($payload.Length+1);$null=[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dest));[IO.File]::Copy($file.FullName,$dest,$false)}
    [IO.File]::WriteAllText((Join-Path $ctx.Publish 'version.txt'),'v1')
    foreach($p in @((Join-Path $ctx.Stable 'sentinel.txt'),(Join-Path $ctx.StableData 'settings.json'),(Join-Path $ctx.Data 'settings.json'),$ctx.Shortcut)){[IO.File]::WriteAllText($p,'private fixture sentinel')}
    Write-Json (Join-Path $package 'validation-evidence.json') ([pscustomobject]@{Scope='Fixture';Channel='Dev';Build='PASS';Tests='PASS';CapturedAt=[DateTimeOffset]::Now.ToString('o');SourceRevision='isolated-fixture'})
    $files=@(Get-ChildItem $payload -File -Recurse|ForEach-Object {[pscustomobject]@{Path=$_.FullName.Substring($payload.Length+1).Replace('\','/');Size=$_.Length;SHA256=(Fixture-FileHash $_.FullName -Algorithm SHA256).Hash}})
    Write-Json (Join-Path $package 'deployment-candidate.json') ([pscustomobject]@{Schema='JumpListLauncher.Dev.Candidate/1';Channel='Dev';AppUserModelID='JumpListLauncher.Win11.Dev';Validation=[pscustomobject]@{Status='PASS';Build='PASS';Tests='PASS';EvidenceSHA256=(Fixture-FileHash (Join-Path $package 'validation-evidence.json') -Algorithm SHA256).Hash};Directories=@('licenses');Files=$files})
    if($WindowMessages){
        $proof=Get-Content (Join-Path $package 'validation-evidence.json') -Raw|ConvertFrom-Json
        $proof|Add-Member CommunicationMode 'DevWindowMessages/1'
        Write-Json (Join-Path $package 'validation-evidence.json') $proof
        $manifest=Get-Content (Join-Path $package 'deployment-candidate.json') -Raw|ConvertFrom-Json
        $manifest|Add-Member CommunicationMode 'DevWindowMessages/1'
        $manifest.Validation.EvidenceSHA256=(Fixture-FileHash (Join-Path $package 'validation-evidence.json')).Hash
        Write-Json (Join-Path $package 'deployment-candidate.json') $manifest
    }
    return [pscustomobject]@{Context=$ctx;Package=$package;Payload=$payload}
}
function Assert([bool]$Condition,[string]$Message){if(!$Condition){throw $Message}}
function Old-Intact($Fixture){Assert (([IO.File]::ReadAllText((Join-Path $Fixture.Context.Publish 'version.txt'))) -ceq 'v1') 'Old publish changed';Assert (([IO.File]::ReadAllText((Join-Path $Fixture.Context.Stable 'sentinel.txt'))) -ceq 'private fixture sentinel') 'Stable changed'}
function Case([string]$Name,[scriptblock]$Body){$clock=[Diagnostics.Stopwatch]::StartNew();try{& $Body;$rows.Add([pscustomobject]@{Name=$Name;Status='PASS';Milliseconds=$clock.Elapsed.TotalMilliseconds})}catch{$rows.Add([pscustomobject]@{Name=$Name;Status='FAIL';Milliseconds=$clock.Elapsed.TotalMilliseconds;Error=$_.Exception.Message;Stack=$_.ScriptStackTrace});Write-Host ('TEST FAILURE: '+$Name+' '+$_.Exception.Message)}}

# Dummy process has finite lifetime, accepts stdin for normal exit, and owns only fixture resources.
$dummy=Join-Path $root 'fixture-process.exe'
$dummySource=Join-Path $root 'fixture-process.cs'
[IO.File]::WriteAllText($dummySource,@'
using System; using System.IO; using System.Threading; using System.Threading.Tasks;
class FixtureProcess {
 static int Main(string[] a) {
  IDisposable resource=null;
  try {
   if(a[0]=="file")resource=new FileStream(a[1],FileMode.Open,FileAccess.Read,FileShare.Read);
   if(a[0]=="mutex"){var m=new Mutex(false,a[1]); if(!m.WaitOne(0))return 3;resource=m;}
   File.WriteAllText(a[2],"ready");Task.Run(()=>Console.ReadLine()).Wait(30000);return 0;
  } finally {if(resource!=null)resource.Dispose();}
 }
}
'@)
# Framework csc emits the same bounded dummy EXE on PS5.1 and PS7.
$csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc @('/nologo','/target:exe',('/out:'+$dummy),$dummySource)
if($LASTEXITCODE -ne 0){throw 'Fixture compilation failed'}
function Start-Dummy([string]$Mode,[string]$Value){
    $ready=Join-Path $root ([guid]::NewGuid().ToString('N')+'.ready')
    $start=[Diagnostics.ProcessStartInfo]::new();$start.FileName=$dummy;$start.Arguments=$Mode+' "'+$Value+'" "'+$ready+'"';$start.UseShellExecute=$false;$start.CreateNoWindow=$true;$start.RedirectStandardInput=$true
    $p=[Diagnostics.Process]::Start($start);$clock=[Diagnostics.Stopwatch]::StartNew()
    while(!(Test-Path $ready) -and !$p.HasExited -and $clock.ElapsedMilliseconds -lt 5000){Start-Sleep -Milliseconds 30}
    if(!(Test-Path $ready)){throw 'Owned dummy readiness failed'};return $p
}
function Stop-Dummy($Process){if(!$Process.HasExited){$Process.StandardInput.WriteLine();$Process.StandardInput.Flush();if(!$Process.WaitForExit(5000)){throw 'Owned dummy did not exit normally (self timeout 30s); no force termination'}};$Process.Dispose()}

if(!$CandidateChecksOnly -and !$UsabilityOnly){
Case 'DryRun is read-only except reports' {
    $f=Fixture;$r=Invoke-DevDeployment -Context $f.Context -DryRun
    Assert ($r.ExitCode -eq 0 -and $r.Status -eq 'DRY_RUN_PASS') $r.Reason;Old-Intact $f
    Assert (!(Test-Path $f.Context.BackupRoot)) 'DryRun created backup/state';Assert (@(Get-ChildItem (Split-Path $f.Context.Publish) -Directory).Count -eq 1) 'DryRun made stage'
}
Case 'Successful one-command deployment and repeat/no-op' {
    $f=Fixture;$r=Invoke-DevDeployment -Context $f.Context;Assert ($r.ExitCode -eq 0 -and $r.Status -eq 'PASS') $r.Reason
    Assert (([IO.File]::ReadAllText((Join-Path $f.Context.Publish 'version.txt'))) -ceq 'v2') 'Candidate not active'
    $report=Get-Content (Join-Path $r.ReportPath 'deployment-report.json') -Raw|ConvertFrom-Json
    Assert (!$report.DevStarted -and $report.InteractionCount -eq 0) 'Startup/interaction occurred'
    Assert ($report.Environment.PowerShell -eq $PSVersionTable.PSVersion.ToString() -and $report.Environment.Origin -eq 'ISOLATED') 'Environment evidence missing'
    Assert (($report.Before.Protected|ConvertTo-Json -Compress -Depth 8) -ceq ($report.After.Protected|ConvertTo-Json -Compress -Depth 8)) 'Protected evidence differs'
    Assert (($report.Before.Stable|ConvertTo-Json -Compress -Depth 15) -ceq ($report.After.Stable|ConvertTo-Json -Compress -Depth 15)) 'Stable evidence differs'
    Assert ($report.PhysicalPaths.ProtectedBefore.Count -eq 5 -and $report.PhysicalPaths.ProtectedAfter.Count -eq 5) 'Physical evidence missing'
    Assert (@($report.PhysicalPaths.ProtectedBefore|Where-Object {$_.Verified -and $_.PhysicalPath}).Count -eq 2) 'Existing protected file paths not verified'
    Assert ($report.TransactionRecord.Old.Exists -and $report.TransactionRecord.New.Exists) 'Transaction evidence missing'
    Assert (($report.Steps.Event -join ',') -match 'PREFLIGHT_OK,DEV_STOPPED,BACKUP_VERIFIED,STAGE_VERIFIED,OLD_RENAMED,NEW_ACTIVATED,NEW_VERIFIED,STABLE_UNCHANGED,COMPLETED') 'Missing journal order'
    $r2=Invoke-DevDeployment -Context $f.Context;Assert ($r2.Status -eq 'PASS_ALREADY_DEPLOYED' -and $r2.ExitCode -eq 0) $r2.Reason
}
Case 'Protected path alias stops before switch and persists failure report' {
    $f=Fixture;$held=Join-Path $f.Context.Root 'held-dev-data'
    [IO.Directory]::Move($f.Context.Data,$held)
    $null=New-Item -ItemType Junction -Path $f.Context.Data -Target $f.Context.StableData -Confirm:$false
    $r=Invoke-DevDeployment -Context $f.Context
    Assert ($r.ExitCode -ne 0 -and $r.Status -eq 'BLOCKED') 'Protected alias not blocked';Old-Intact $f
    $report=Get-Content (Join-Path $r.ReportPath 'deployment-report.json') -Raw|ConvertFrom-Json
    Assert ($report.PhysicalPaths.SafetyFault -and $report.Reason -match 'Reparse') 'Failure evidence missing'
    Assert (!(Test-Path $f.Context.BackupRoot)) 'Backup/switch started despite invalid physical input'
}
Case 'Explicit rollback restores previous and never starts Dev' {
    $f=Fixture;$r=Invoke-DevDeployment -Context $f.Context;Assert ($r.ExitCode -eq 0) $r.Reason
    $r=Invoke-DevDeployment -Context $f.Context -Rollback;Assert ($r.Status -eq 'ROLLED_BACK' -and $r.ExitCode -eq 20) $r.Reason;Old-Intact $f
}
Case 'No candidate' {$f=Fixture;[IO.File]::Move((Join-Path $f.Package 'deployment-candidate.json'),(Join-Path $f.Package 'held.json'));$r=Invoke-DevDeployment -Context $f.Context;Assert ($r.ExitCode -eq 11) 'Not blocked';Old-Intact $f}
Case 'Ambiguous candidates are not selected by mtime' {$f=Fixture;$other=Join-Path $f.Context.Candidates 'second';$null=[IO.Directory]::CreateDirectory($other);[IO.File]::Copy((Join-Path $f.Package 'deployment-candidate.json'),(Join-Path $other 'deployment-candidate.json'));$r=Invoke-DevDeployment -Context $f.Context;Assert ($r.ExitCode -eq 11) 'Not ambiguous';Old-Intact $f}
Case 'Explicit candidate resolves ambiguity' {$f=Fixture;$other=Join-Path $f.Context.Candidates 'second';$null=[IO.Directory]::CreateDirectory($other);[IO.File]::WriteAllText((Join-Path $other 'deployment-candidate.json'),'{}');$r=Invoke-DevDeployment -Context $f.Context -CandidatePath $f.Package;Assert ($r.ExitCode -eq 0) $r.Reason}
Case 'Manifest identity mismatch' {$f=Fixture;$m=Get-Content (Join-Path $f.Package 'deployment-candidate.json') -Raw|ConvertFrom-Json;$m.Channel='Stable';Write-Json (Join-Path $f.Package 'deployment-candidate.json') $m;$r=Invoke-DevDeployment -Context $f.Context;Assert ($r.ExitCode -ne 0) 'Not blocked';Old-Intact $f}
Case 'Missing file' {$f=Fixture;[IO.File]::Move((Join-Path $f.Payload 'JumpNavAsm.exe'),(Join-Path $f.Context.Root 'held.exe'));$r=Invoke-DevDeployment -Context $f.Context;Assert ($r.ExitCode -ne 0) 'Not blocked';Old-Intact $f}
Case 'SHA256 mismatch' {$f=Fixture;[IO.File]::WriteAllText((Join-Path $f.Payload 'version.txt'),'corrupt');$r=Invoke-DevDeployment -Context $f.Context;Assert ($r.ExitCode -ne 0) 'Not blocked';Old-Intact $f}
Case 'Validation evidence mismatch' {$f=Fixture;[IO.File]::AppendAllText((Join-Path $f.Package 'validation-evidence.json'),' ');$r=Invoke-DevDeployment -Context $f.Context;Assert ($r.ExitCode -ne 0) 'Not blocked';Old-Intact $f}
Case 'Stable file mixed into manifest' {$f=Fixture;$m=Get-Content (Join-Path $f.Package 'deployment-candidate.json') -Raw|ConvertFrom-Json;$m.Files[0].Path='JumpListLauncher.exe';Write-Json (Join-Path $f.Package 'deployment-candidate.json') $m;$r=Invoke-DevDeployment -Context $f.Context;Assert ($r.ExitCode -ne 0) 'Not blocked';Old-Intact $f}
Case 'Traversal in manifest' {$f=Fixture;$m=Get-Content (Join-Path $f.Package 'deployment-candidate.json') -Raw|ConvertFrom-Json;$m.Files[0].Path='../escape';Write-Json (Join-Path $f.Package 'deployment-candidate.json') $m;$r=Invoke-DevDeployment -Context $f.Context;Assert ($r.ExitCode -ne 0) 'Not blocked';Old-Intact $f}
Case 'Wrong destination including Stable is rejected' {$f=Fixture;$f.Context.Publish=$f.Context.Stable;$r=Invoke-DevDeployment -Context $f.Context;Assert ($r.ExitCode -ne 0) 'Not blocked';Assert (([IO.File]::ReadAllText((Join-Path $f.Context.Stable 'sentinel.txt'))) -eq 'private fixture sentinel') 'Stable changed'}
Case 'Unknown existing Dev identity' {$f=Fixture;[IO.File]::Move((Join-Path $f.Context.Publish 'JumpListLauncher.Dev.exe'),(Join-Path $f.Context.Root 'old.exe'));$r=Invoke-DevDeployment -Context $f.Context;Assert ($r.ExitCode -ne 0) 'Not blocked';Old-Intact $f}
Case 'Running Dev dummy is not terminated or prompted' {$f=Fixture;$p=Start-Dummy wait unused;try{$probe={if(!$p.HasExited){[pscustomobject]@{ProcessId=$p.Id}}}.GetNewClosure();$f.Context.ProcessProbe=$probe;$r=Invoke-DevDeployment -Context $f.Context;Assert ($r.ExitCode -eq 31 -and !$p.HasExited) 'Process not preserved';Old-Intact $f}finally{Stop-Dummy $p}}
Case 'File lock owned by dummy prevents rename' {$f=Fixture;$p=Start-Dummy file (Join-Path $f.Context.Publish $required[0]);try{$r=Invoke-DevDeployment -Context $f.Context;Assert ($r.ExitCode -ne 0 -and !$p.HasExited) 'Not safely stopped';Old-Intact $f;Assert (!(Test-Path $f.Context.BackupRoot)) 'Backup began before executable lease check'}finally{Stop-Dummy $p}}
Case 'Concurrent deployment owns kernel mutex' {$f=Fixture;$sha=[Security.Cryptography.SHA256]::Create();try{$key=([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($f.Context.Publish.ToLowerInvariant())))).Replace('-','')}finally{$sha.Dispose()};$p=Start-Dummy mutex ('Global\JumpListLauncher.Dev.Deploy.'+$key);try{$r=Invoke-DevDeployment -Context $f.Context;Assert ($r.ExitCode -eq 32) 'Concurrent invocation not refused';Old-Intact $f}finally{Stop-Dummy $p}}
foreach($faultName in @('Backup','Stage','RenameOld')){
    Case ($faultName+' failure preserves old publish') {$f=Fixture;$f.Context.Fault=$faultName;$r=Invoke-DevDeployment -Context $f.Context;Assert ($r.ExitCode -ne 0) 'Expected fault';Old-Intact $f}
}
foreach($faultName in @('RenameNew','VerifyNew')){
    Case ($faultName+' failure automatically rolls back') {$f=Fixture;$f.Context.Fault=$faultName;$r=Invoke-DevDeployment -Context $f.Context;Assert ($r.ExitCode -eq 20 -and $r.Status -eq 'ROLLED_BACK') $r.Reason;Old-Intact $f}
}
Case 'Failed recovery stays incomplete; rerun blocks; explicit recovery succeeds' {
    $f=Fixture;$f.Context.Fault='VerifyNew,Restore';$r=Invoke-DevDeployment -Context $f.Context
    Assert ($r.ExitCode -eq 40) 'Recovery failure not distinct'
    $f.Context.Fault='';$r=Invoke-DevDeployment -Context $f.Context;Assert ($r.ExitCode -eq 40) 'Incomplete journal was ignored'
    $r=Invoke-DevDeployment -Context $f.Context -Rollback;Assert ($r.ExitCode -eq 20) $r.Reason;Old-Intact $f
}
Case 'Missing publish after failed rename/restore supports explicit recovery' {
    $f=Fixture;$f.Context.Fault='RenameNew,Restore';$r=Invoke-DevDeployment -Context $f.Context
    Assert ($r.ExitCode -eq 40 -and !(Test-Path $f.Context.Publish)) 'Missing-publish fixture not established'
    $f.Context.Fault='';$r=Invoke-DevDeployment -Context $f.Context -Rollback
    Assert ($r.ExitCode -eq 20 -and $r.Status -eq 'ROLLED_BACK') $r.Reason;Old-Intact $f
}
Case 'Rollback refuses damaged previous' {$f=Fixture;$r=Invoke-DevDeployment -Context $f.Context;Assert ($r.ExitCode -eq 0) $r.Reason;$final=Get-Content (Join-Path $r.ReportPath 'final-verification.json') -Raw|ConvertFrom-Json;[IO.File]::WriteAllText((Join-Path $final.Previous 'version.txt'),'tamper');$r=Invoke-DevDeployment -Context $f.Context -Rollback;Assert ($r.ExitCode -ne 0) 'Damaged previous used';Assert (([IO.File]::ReadAllText((Join-Path $f.Context.Publish 'version.txt'))) -eq 'v2') 'Current candidate lost'}
Case 'Candidate file count is not fixed to 419' {$f=Fixture;$r=Invoke-DevDeployment -Context $f.Context -DryRun;Assert ($r.ExitCode -eq 0) $r.Reason;$v=Get-Content (Join-Path $r.ReportPath 'candidate-verification.json') -Raw|ConvertFrom-Json;Assert ($v.Files -eq ($required.Count+2)) 'Fixture count assumption failed'}
Case 'Wrong managed channel bytes rejected even with updated hashes' {
    $f=Fixture;[IO.File]::WriteAllText((Join-Path $f.Payload 'JumpListLauncher.Dev.dll'),'not a Dev assembly')
    $path=Join-Path $f.Package 'deployment-candidate.json';$m=Get-Content $path -Raw|ConvertFrom-Json;$entry=$m.Files|Where-Object Path -eq JumpListLauncher.Dev.dll;$entry.Size=(Get-Item (Join-Path $f.Payload $entry.Path)).Length;$entry.SHA256=(Fixture-FileHash (Join-Path $f.Payload $entry.Path) -Algorithm SHA256).Hash;Write-Json $path $m
    $r=Invoke-DevDeployment -Context $f.Context;Assert ($r.ExitCode -ne 0) 'Channel metadata was ignored';Old-Intact $f
}
Case 'Report cannot modify candidate directory' {$f=Fixture;$r=Invoke-DevDeployment -Context $f.Context -ReportPath $f.Package;Assert ($r.ExitCode -ne 0) 'Unsafe report destination accepted';Old-Intact $f}
Case 'Long report paths stop before backup or rename' {$f=Fixture;$r=Invoke-DevDeployment -Context $f.Context -ReportPath (Join-Path $f.Context.Root ('r'*190));Assert ($r.ExitCode -ne 0) 'Long path not blocked';Old-Intact $f;Assert (!(Test-Path $f.Context.BackupRoot)) 'Backup began before path validation'}
Case 'Dev junction alias to Stable is refused' {
    $f=Fixture;[IO.Directory]::Move($f.Context.Publish,($f.Context.Publish+'.held'))
    $null=New-Item -ItemType Junction -Path $f.Context.Publish -Target $f.Context.Stable -Confirm:$false
    $r=Invoke-DevDeployment -Context $f.Context;Assert ($r.ExitCode -ne 0) 'Reparse alias accepted'
    Assert (([IO.File]::ReadAllText((Join-Path $f.Context.Stable 'sentinel.txt'))) -eq 'private fixture sentinel') 'Stable changed'
}
Case 'Malformed journal blocks deployment without touching publish' {
    $f=Fixture;$r=Invoke-DevDeployment -Context $f.Context;Assert ($r.ExitCode -eq 0) $r.Reason
    $report=Get-Content (Join-Path $r.ReportPath 'deployment-report.json') -Raw|ConvertFrom-Json
    [IO.File]::AppendAllText((Join-Path $report.Transaction 'journal.jsonl'),"`n{}");$r=Invoke-DevDeployment -Context $f.Context
    Assert ($r.ExitCode -ne 0) 'Invalid journal ignored';Assert (([IO.File]::ReadAllText((Join-Path $f.Context.Publish 'version.txt'))) -eq 'v2') 'Current publish changed'
}
Case 'Automatic rollback preserves earlier successful history' {
    $f=Fixture;$r=Invoke-DevDeployment -Context $f.Context;Assert ($r.ExitCode -eq 0) $r.Reason
    [IO.File]::WriteAllText((Join-Path $f.Payload 'version.txt'),'v3')
    $path=Join-Path $f.Package 'deployment-candidate.json';$m=Get-Content $path -Raw|ConvertFrom-Json;($m.Files|Where-Object Path -eq version.txt).SHA256=(Fixture-FileHash (Join-Path $f.Payload 'version.txt') -Algorithm SHA256).Hash;Write-Json $path $m
    $f.Context.Fault='VerifyNew';$r=Invoke-DevDeployment -Context $f.Context;Assert ($r.ExitCode -eq 20) $r.Reason
    $f.Context.Fault='';$r=Invoke-DevDeployment -Context $f.Context -Rollback;Assert ($r.ExitCode -eq 20) $r.Reason;Old-Intact $f
}
Case 'Abandoned mutex with clean filesystem is audited then usable' {
    $f=Fixture;$sha=[Security.Cryptography.SHA256]::Create();try{$key=([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($f.Context.Publish.ToLowerInvariant())))).Replace('-','')}finally{$sha.Dispose()}
    $name='Global\JumpListLauncher.Dev.Deploy.'+$key;$p=Start-Dummy mutex $name;$keep=[Threading.Mutex]::OpenExisting($name)
    try {Stop-Dummy $p;$r=Invoke-DevDeployment -Context $f.Context;Assert ($r.ExitCode -eq 0) $r.Reason;$report=Get-Content (Join-Path $r.ReportPath 'deployment-report.json') -Raw|ConvertFrom-Json;Assert $report.AbandonedMutex 'Abandonment not recorded'}finally{$keep.Dispose()}
}
Case 'Rollback history ambiguity stops without choosing newest timestamp' {
    $f=Fixture;$r=Invoke-DevDeployment -Context $f.Context;Assert ($r.ExitCode -eq 0) $r.Reason
    $report=Get-Content (Join-Path $r.ReportPath 'deployment-report.json') -Raw|ConvertFrom-Json;$original=Get-Content (Join-Path $report.Transaction 'record.json') -Raw|ConvertFrom-Json
    $oldId=$original.Id;$newId=[guid]::NewGuid().ToString('N');$forkDir=Join-Path (Split-Path $report.Transaction) $newId
    & $module {param($path)$null=New-SafeDirectory $path;Set-PrivateAcl $path} $forkDir
    $recordText=[IO.File]::ReadAllText((Join-Path $report.Transaction 'record.json')).Replace($oldId,$newId)
    [IO.File]::WriteAllText((Join-Path $forkDir 'record.json'),$recordText)
    [IO.File]::WriteAllText((Join-Path $forkDir 'journal.jsonl'),([IO.File]::ReadAllText((Join-Path $report.Transaction 'journal.jsonl')).Replace($oldId,$newId)))
    Write-Json (Join-Path $forkDir 'completion.json') ([pscustomobject]@{Id=$newId;Status='PASS'})
    $r=Invoke-DevDeployment -Context $f.Context -Rollback;Assert ($r.ExitCode -ne 0 -and $r.Reason -match 'multiple active branches') 'Ambiguous history not blocked'
    Assert (([IO.File]::ReadAllText((Join-Path $f.Context.Publish 'version.txt'))) -eq 'v2') 'Current publish changed'
}
}

if(!$CandidateChecksOnly){
Case 'Update DryRun does not deploy' {
    $f=Fixture;$r=Invoke-DevUpdate -Context $f.Context -DryRun
    Assert ($r.Status -eq 'DRY_RUN_PASS' -and $r.ExitCode -eq 0 -and !$r.DeployReportPath) 'Unexpected update result'
    Old-Intact $f;Assert (!(Test-Path $f.Context.BackupRoot)) 'DryRun created backup'
}
Case 'Update Deploy uses DryRun and returns both reports; explicit rollback works' {
    $f=Fixture;$r=Invoke-DevUpdate -Context $f.Context -CandidatePath $f.Package -Deploy
    Assert ($r.Status -eq 'PASS' -and $r.ExitCode -eq 0 -and $r.DryRunReportPath -and $r.DeployReportPath -and $r.DryRunReportPath -ne $r.DeployReportPath) 'Missing sequential reports'
    $dry=Get-Content (Join-Path $r.DryRunReportPath 'deployment-report.json') -Raw|ConvertFrom-Json
    $real=Get-Content (Join-Path $r.DeployReportPath 'deployment-report.json') -Raw|ConvertFrom-Json
    Assert ($dry.Candidate.ManifestSHA256 -ceq $real.Candidate.ManifestSHA256 -and !$real.DevStarted) 'Candidate changed or Dev started'
    $back=Invoke-DevDeployment -Context $f.Context -Rollback
    Assert ($back.ExitCode -eq 20) $back.Reason;Old-Intact $f
}
Case 'Update refuses failed DryRun without deploying' {
    $f=Fixture;[IO.File]::AppendAllText((Join-Path $f.Payload 'version.txt'),'tamper')
    $r=Invoke-DevUpdate -Context $f.Context -Deploy
    Assert ($r.ExitCode -ne 0 -and !$r.DeployReportPath) 'Deployment ran after failed preflight'
    Assert (!(Test-Path $f.Context.BackupRoot)) 'Backup created';Old-Intact $f
}
Case 'Update refuses ambiguous candidates without deploying' {
    $f=Fixture;$other=Join-Path $f.Context.Candidates 'second';$null=[IO.Directory]::CreateDirectory($other)
    [IO.File]::WriteAllText((Join-Path $other 'deployment-candidate.json'),'{}')
    $r=Invoke-DevUpdate -Context $f.Context -Deploy
    Assert ($r.ExitCode -eq 11 -and !$r.DeployReportPath) 'Ambiguous candidate selected'
    Assert (!(Test-Path $f.Context.BackupRoot)) 'Backup created';Old-Intact $f
}
Case 'Update rejects conflicting operation flags' {
    $f=Fixture;$blocked=$false
    try {$null=Invoke-DevUpdate -Context $f.Context -DryRun -Deploy}catch{$blocked=$true}
    Assert $blocked 'Conflicting operation flags accepted';Old-Intact $f
}
if(!$PrepareOutputRoot){$PrepareOutputRoot=Join-Path $root 'preparation'}
foreach($phase in @('publish','test')){
 Case ('Candidate preparation stops on '+$phase+' failure') {
    $before=@(Get-ChildItem -LiteralPath $PrepareOutputRoot -Directory -Filter 'prep-*' -ErrorAction SilentlyContinue|Select-Object -ExpandProperty FullName)
    $global:JllCandidateFailurePhase=$phase
    $global:JllCandidateRealDotnet=(Get-Command dotnet -CommandType Application).Source
    function global:dotnet {
        if($args[0] -eq $global:JllCandidateFailurePhase){$global:LASTEXITCODE=1;Write-Output 'Injected native exit code 1';return}
        & $global:JllCandidateRealDotnet @args
    }
    $failed=$false
    try {$null=& (Join-Path $repo 'scripts\Prepare-DevCandidate.ps1') -Revision HEAD -OutputRoot $PrepareOutputRoot}catch{$failed=$true}
    finally {Remove-Item Function:\dotnet -Confirm:$false}
    Assert $failed 'Expected preparation failure'
    $added=@(Get-ChildItem -LiteralPath $PrepareOutputRoot -Directory -Filter 'prep-*'|Where-Object {$_.FullName -notin $before})
    Assert ($added.Count -eq 1) 'Expected one private run'
    Assert (!(Test-Path (Join-Path $added[0].FullName 'candidate\deployment-candidate.json'))) 'Failed build/test exposed a valid manifest'
    $report=Get-Content (Join-Path $added[0].FullName 'preparation-report.json') -Raw|ConvertFrom-Json
    Assert ($report.Status -eq 'FAIL' -and !$report.CandidatePath) 'Failed preparation reported a valid candidate'
    $expected=if($phase -eq 'test'){'tests'}else{'publish'}
    Assert ($report.Steps[-1].Name -eq $expected -and $report.Steps[-1].Status -eq 'FAIL') 'Failure was not observed at the injected step'
 }
}
}

if($WindowMessages -and !$UsabilityOnly){
    foreach($kind in @('unknown-mode','missing-run-helper','legacy-helper-present','proof-mode-mismatch','undeclared-mode')){
        Case ('Window-message candidate rejects '+$kind) {
            $f=Fixture;$path=Join-Path $f.Package 'deployment-candidate.json';$m=Get-Content $path -Raw|ConvertFrom-Json
            switch($kind){
                'unknown-mode' {$m.CommunicationMode='Unknown/1'}
                'missing-run-helper' {$m.Files=@($m.Files|Where-Object Path -ne 'JumpRunAsm.exe')}
                'legacy-helper-present' {$m.Files+=@([pscustomobject]@{Path='JumpCommand.exe';Size=0;SHA256=('0'*64)})}
                'proof-mode-mismatch' {
                    $proofPath=Join-Path $f.Package 'validation-evidence.json';$proof=Get-Content $proofPath -Raw|ConvertFrom-Json
                    $proof.CommunicationMode='Other/1';Write-Json $proofPath $proof
                    $m.Validation.EvidenceSHA256=(Fixture-FileHash $proofPath).Hash
                }
                'undeclared-mode' {$m.PSObject.Properties.Remove('CommunicationMode')}
            }
            Write-Json $path $m
            $r=Invoke-DevDeployment -Context $f.Context -DryRun
            Assert ($r.ExitCode -ne 0) 'Invalid communication contract was accepted';Old-Intact $f
        }
    }
}
Write-Json (Join-Path $ResultsPath 'test-results.json') ([pscustomobject]@{PowerShell=$PSVersionTable.PSVersion.ToString();FixtureProcess=$dummy;FixtureParent=[IO.Path]::GetDirectoryName($root);Cases=$rows.ToArray();Passed=@($rows|Where-Object Status -eq PASS).Count;Failed=@($rows|Where-Object Status -eq FAIL).Count;ProductionInvoked=$false;ForceTerminationUsed=$false})
$rows|Format-Table Name,Status -AutoSize
if(@($rows|Where-Object Status -eq FAIL).Count){exit 1}
