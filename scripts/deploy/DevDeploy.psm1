#Requires -Version 7.0
Set-StrictMode -Version 2.0
$script:Repository=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
. (Join-Path $PSScriptRoot 'DevDeploySafety.ps1')

function New-DevDeploymentContext {
    $deploymentProfileRoot=[Environment]::GetFolderPath('UserProfile')
    [pscustomobject]@{Isolated=$false;Root=$script:Repository;Publish=(Join-Path $script:Repository 'artifacts\Dev\Release\publish');Stable=(Join-Path $script:Repository 'artifacts\Stable\Release\publish');Candidates=(Join-Path $script:Repository 'artifacts\deployment\Dev\candidates');Reports=(Join-Path $script:Repository 'artifacts\deployment\Dev\reports');BackupRoot=(Join-Path $deploymentProfileRoot 'JLLB');Data=(Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'JumpListLauncher.Dev');StableData=(Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'JumpListLauncher');Shortcut=(Join-Path ([Environment]::GetFolderPath('Programs')) 'JumpList Launcher Dev.lnk');Fault='';ProcessProbe=$null}
}
function New-IsolatedDeploymentContext([string]$Root) {
    $root=Full $Root
    if(!(Test-Path -LiteralPath (Join-Path $root 'isolated-test-root.json'))){throw 'Isolation marker required'}
    $marker=[IO.File]::ReadAllText((Join-Path $root 'isolated-test-root.json'))|ConvertFrom-Json
    if($marker.Purpose -cne 'JLL_DEPLOY_ISOLATION_V1' -or $root -notmatch '\\JLLT\\ocd-[a-f0-9]+$'){throw 'Not a dedicated isolated fixture'}
    [pscustomobject]@{Isolated=$true;Root=$root;Publish=(Join-Path $root 'operational\Dev\Release\publish');Stable=(Join-Path $root 'operational\Stable\Release\publish');Candidates=(Join-Path $root 'candidates');Reports=(Join-Path $root 'reports');BackupRoot=(Join-Path $root 'backup');Data=(Join-Path $root 'data\Dev');StableData=(Join-Path $root 'data\Stable');Shortcut=(Join-Path $root 'links\Dev.lnk');Fault='';ProcessProbe=$null}
}
function Stop-Safety([string]$Reason){$script:SafetyFault=$true;throw $Reason}
function Assert-PathLengths([string[]]$Paths){foreach($p in $Paths){if((Full $p).Length -ge 240){Stop-Safety 'Path budget exceeded (<240 required)'}}}
function Read-Json([string]$Path){Assert-File $Path;[IO.File]::ReadAllText($Path)|ConvertFrom-Json}
function Hash([string]$Path){
    Assert-File $Path
    $stream=[IO.File]::Open($Path,'Open','Read','Read')
    try {
        $buffer=[Text.StringBuilder]::new(32768)
        $n=Native 'GetFinalPathNameByHandleW' @($stream.SafeFileHandle.DangerousGetHandle(),$buffer,[uint32]$buffer.Capacity,[uint32]0)
        $actual=$buffer.ToString();if($actual.StartsWith('\\?\')){$actual=$actual.Substring(4)}
        if(!$n -or $n -ge $buffer.Capacity -or !(Same (Full $Path) (Full $actual))){Stop-Safety 'File handle physical path differs'}
        $sha=[Security.Cryptography.SHA256]::Create()
        try {
            $hash=([BitConverter]::ToString($sha.ComputeHash($stream))).Replace('-','').ToLowerInvariant()
            if(Get-Variable FileObservations -Scope Script -ErrorAction SilentlyContinue){
                $script:FileObservations[$Path]=[pscustomobject]@{LogicalPath=$Path;PhysicalPath=$buffer.ToString();Exists=$true;Size=$stream.Length;SHA256=$hash;Verified=$true}
            }
            return $hash
        }finally{$sha.Dispose()}
    } finally {$stream.Dispose()}
}
function Write-NewJson([string]$Path,$Value){
    Assert-PathLengths @($Path);Assert-Directory ([IO.Path]::GetDirectoryName($Path)) $true
    $stream=[IO.File]::Open($Path,'CreateNew','Write','Read')
    try {$bytes=[Text.UTF8Encoding]::new($false).GetBytes((ConvertTo-Json -InputObject $Value -Depth 30));$stream.Write($bytes,0,$bytes.Length);$stream.Flush($true)}finally{$stream.Dispose()}
}
function Tree([string]$Path){
    if(!(Test-Path -LiteralPath $Path)){return [pscustomobject]@{Exists=$false;Files=[pscustomobject]@{};Directories=@()}}
    $value=Inventory $Path
    [pscustomobject]@{Exists=$true;Files=$value.Files;Directories=@($value.Directories)}
}
function Assert-Inventory([string]$Root,$Manifest,[string[]]$Directories){
    $tree=Inventory $Root;$actual=@($tree.Files.PSObject.Properties);$expected=@($Manifest.PSObject.Properties)
    if($actual.Count -ne $expected.Count -or (@($tree.Directories) -join '|') -cne (@($Directories|Sort-Object) -join '|')){throw 'Tree coverage differs'}
    foreach($f in $expected){$a=$tree.Files.PSObject.Properties[$f.Name];if($null -eq $a -or $a.Name -cne $f.Name -or $a.Value.size -ne $f.Value.size -or $a.Value.sha256 -ne $f.Value.sha256){throw 'Tree bytes differ'}}
}
function Same-Tree($A,$B){return (ConvertTo-Json -InputObject $A -Depth 15 -Compress) -ceq (ConvertTo-Json -InputObject $B -Depth 15 -Compress)}
function Assert-Tree([string]$Path,$Expected){
    if(!$Expected.Exists){if(Test-Path -LiteralPath $Path){throw 'Unexpected tree appeared'};return}
    Assert-Inventory $Path $Expected.Files @($Expected.Directories)
}
function Protected-Snapshot($Context){
    $result=[ordered]@{}
    foreach($p in @('settings.json','settings.json.bak','state.json','dev-shell-enabled.txt')|ForEach-Object {Join-Path $Context.Data $_}){
        if(Test-Path -LiteralPath $p){$result[$p]=[pscustomobject]@{Exists=$true;Size=(Get-Item -LiteralPath $p).Length;SHA256=(Hash $p)}}else{Assert-Directory (Nearest-Directory ([IO.Path]::GetDirectoryName($p)));$result[$p]=[pscustomobject]@{Exists=$false;Size=0;SHA256=$null}}
    }
    $p=$Context.Shortcut
    if(Test-Path -LiteralPath $p){$result[$p]=[pscustomobject]@{Exists=$true;Size=(Get-Item -LiteralPath $p).Length;SHA256=(Hash $p)}}else{Assert-Directory (Nearest-Directory ([IO.Path]::GetDirectoryName($p)));$result[$p]=[pscustomobject]@{Exists=$false;Size=0;SHA256=$null}}
    $snapshot=[pscustomobject]$result
    $script:S.ProtectedLast=$snapshot
    $script:S.PhysicalProtectedLast=@($result.Keys|ForEach-Object {
        if($result[$_].Exists){$script:FileObservations[$_]}else{[pscustomobject]@{LogicalPath=$_;PhysicalPath=$null;Exists=$false;Verified=$false;VerifiedAncestor=$true}}
    })
    return $snapshot
}
function Stable-Snapshot($Context){
    $snapshot=[pscustomobject]@{Publish=(Tree $Context.Stable);Data=(Stable-Data $Context.StableData)}
    $script:S.StableLast=$snapshot
    return $snapshot
}
function Stable-Data([string]$Root){
    $map=[ordered]@{}
    foreach($name in @('settings.json','settings.json.bak','state.json')){$p=Join-Path $Root $name;$map[$name]=if(Test-Path -LiteralPath $p){Hash $p}else{$null}}
    [pscustomobject]$map
}
function Nearest-Directory([string]$Path){$p=Full $Path;while(!(Test-Path -LiteralPath $p -PathType Container)){$p=[IO.Path]::GetDirectoryName($p);if(!$p){throw 'No existing ancestor'}};return $p}
function Within([string]$Child,[string]$Parent){return (Same (Full $Child) (Full $Parent)) -or (Full $Child).StartsWith((Full $Parent)+'\',[StringComparison]::OrdinalIgnoreCase)}
function Assert-Context($Context,[bool]$AllowMissing=$false){
    if($Context.Isolated){
        $expected=New-IsolatedDeploymentContext $Context.Root
    } else {
        $expected=New-DevDeploymentContext
        if($Context.Fault -or $null -ne $Context.ProcessProbe){throw 'Test seams forbidden in production'}
        Assert-NormalWindows
        foreach($name in @('JUMPLIST_LAUNCHER_TEST_SCOPE','JUMPLIST_LAUNCHER_DEV_DATA_DIRECTORY')){if([Environment]::GetEnvironmentVariable($name)){throw 'Data override/test scope is unsupported for deployment'}}
    }
    foreach($name in @('Root','Publish','Stable','Candidates','BackupRoot','Data','StableData','Shortcut')){if(!(Same $Context.$name $expected.$name)){throw 'Deployment context differs from fixed Dev layout'}}
    if((Within $Context.Publish $Context.Stable) -or (Within $Context.Stable $Context.Publish)){throw 'Channel roots overlap'}
    if(!$AllowMissing -or (Test-Path -LiteralPath $Context.Publish)){Assert-Directory $Context.Publish}
    Assert-Directory ([IO.Path]::GetDirectoryName($Context.Publish)) $true $true
}
function Fault([string]$Name){if($script:S.Context.Isolated -and $Name -in ($script:S.Context.Fault -split ',')){throw ('ISOLATED_FAULT_'+$Name)}}
function Assert-Stopped {
    $ctx=$script:S.Context
    if($ctx.Isolated){$running=@();if($null -ne $ctx.ProcessProbe){$running=@(& $ctx.ProcessProbe)} }
    else {
        $running=@(Get-CimInstance Win32_Process -Filter "Name='JumpListLauncher.Dev.exe'")
        foreach($p in $running){if(!$p.ExecutablePath -or !(Same $p.ExecutablePath (Join-Path $ctx.Publish 'JumpListLauncher.Dev.exe'))){throw 'Dev process physical identity is uncertain'};$null=Hash $p.ExecutablePath}
        $script:S.Processes=@($running|Select-Object ProcessId,Name,CreationDate,ExecutablePath)
    }
    if($running.Count){$script:S.ExitCode=31;throw 'Dev is running: close it normally before invoking deployment. No close request or force termination is issued.'}
}
function Validate-Relative([string]$Path){if(!$Path -or [IO.Path]::IsPathRooted($Path) -or $Path -match '[:\x00]' -or $Path -match '(^|[/\\])(\.|\.\.)([/\\]|$)' -or $Path -match '[. ]($|[/\\])'){throw 'Unsafe relative manifest path'}}
function Assert-DevIdentity([string]$Payload){
    $hostPath=Join-Path $Payload 'JumpListLauncher.Dev.exe';$dllPath=Join-Path $Payload 'JumpListLauncher.Dev.dll'
    $null=Hash $hostPath;$null=Hash $dllPath
    $hostBytes=[IO.File]::ReadAllBytes($hostPath)
    if($hostBytes.Length -lt 256 -or [BitConverter]::ToUInt16($hostBytes,0) -ne 0x5a4d){throw 'Dev apphost is not PE'}
    $pe=[BitConverter]::ToInt32($hostBytes,60)
    if($pe -lt 64 -or $pe+26 -ge $hostBytes.Length -or [BitConverter]::ToUInt32($hostBytes,$pe) -ne 0x4550 -or [BitConverter]::ToUInt16($hostBytes,$pe+4) -ne 0x8664){throw 'Dev apphost is not x64 PE'}
    if(![Text.Encoding]::ASCII.GetString($hostBytes).Contains('JumpListLauncher.Dev.dll')){throw 'Apphost does not bind to Dev DLL'}
    # ECMA custom-attribute prolog + two short SerStrings + zero named arguments.
    # Read bytes only, without executing the assembly or resolving its .NET runtime.
    $metadata=[Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($dllPath))
    foreach($pair in @(@('LauncherChannel','Dev'),@('LauncherAppId','JumpListLauncher.Win11.Dev'))){
        $key=$pair[0];$value=$pair[1]
        $blob=([string][char]1)+[char]0+[char]$key.Length+$key+[char]$value.Length+$value+[char]0+[char]0
        if(!$metadata.Contains($blob)){throw 'Managed Dev identity metadata is absent'}
    }
}
function Get-Candidate($Context,[string]$Explicit){
    $choices=@()
    if($Explicit){if(![IO.Path]::IsPathRooted($Explicit)){throw 'CandidatePath must be absolute'};$choices=@(Full $Explicit)}
    elseif(Test-Path -LiteralPath $Context.Candidates){$choices=@(Get-ChildItem -LiteralPath $Context.Candidates -Directory -Force|Where-Object {Test-Path -LiteralPath (Join-Path $_.FullName 'deployment-candidate.json')}|Select-Object -ExpandProperty FullName)}
    if($choices.Count -ne 1){$script:S.ExitCode=11;throw 'Expected exactly one verified candidate; no selection by timestamp'}
    $root=$choices[0]
    if($root -match '(^|[\\/])Stable([\\/]|$)' -or (Within $root $Context.Publish) -or (Within $root $Context.Stable) -or (Within $Context.Publish $root)){throw 'Candidate overlaps operational/channel roots'}
    Assert-Directory $root
    $manifestPath=Join-Path $root 'deployment-candidate.json';$m=Read-Json $manifestPath
    if($m.Schema -cne 'JumpListLauncher.Dev.Candidate/1' -or $m.Channel -cne 'Dev' -or $m.AppUserModelID -cne 'JumpListLauncher.Win11.Dev' -or $m.Validation.Status -cne 'PASS' -or $m.Validation.Build -cne 'PASS' -or $m.Validation.Tests -cne 'PASS' -or !$m.Validation.EvidenceSHA256 -or $m.Validation.EvidenceSHA256 -notmatch '^[a-fA-F0-9]{64}$'){throw 'Candidate provenance/Dev identity invalid'}
    if((Hash (Join-Path $root 'validation-evidence.json')) -ne $m.Validation.EvidenceSHA256){throw 'Validation evidence hash differs'}
    $proof=Read-Json (Join-Path $root 'validation-evidence.json')
    if($proof.Channel -cne 'Dev' -or $proof.Build -cne 'PASS' -or $proof.Tests -cne 'PASS' -or !$proof.CapturedAt -or !$proof.SourceRevision -or (!$Context.Isolated -and $proof.Scope -cne 'Product')){throw 'Validation evidence incomplete or test-only'}
    $map=[ordered]@{};$entries=@($m.Files)
    if(!$entries.Count){throw 'Empty candidate'}
    foreach($f in $entries){Validate-Relative $f.Path;$path=$f.Path.Replace('\','/');if($map.Contains($path) -or $path -match '(?i)(^|/)(JumpListLauncher\.exe|JumpListLauncher\.dll|JumpListLauncher\.NavIcons\.Stable\.dll)$' -or $path -match '(?i)(^|/)Stable(/|$)' -or $f.SHA256 -notmatch '^[a-fA-F0-9]{64}$' -or [long]$f.Size -lt 0){throw 'Duplicate/Stable/invalid candidate entry'};$map[$path]=[pscustomobject]@{size=[long]$f.Size;sha256=$f.SHA256.ToLowerInvariant()}}
    $mode=$m.PSObject.Properties['CommunicationMode']
    $requiredFiles=@('JumpListLauncher.Dev.exe','JumpListLauncher.Dev.dll','JumpListLauncher.Dev.deps.json','JumpListLauncher.Dev.runtimeconfig.json','JumpNavAsm.exe','JumpListLauncher.NavIcons.Dev.dll')
    if($mode -and $mode.Value -ceq 'DevWindowMessages/1'){
        $proofMode=$proof.PSObject.Properties['CommunicationMode']
        if(!$proofMode -or $proofMode.Value -cne 'DevWindowMessages/1'){throw 'Communication mode differs from validation evidence'}
        if($map.Contains('JumpCommand.exe')){throw 'Window-message candidate must not contain legacy JumpCommand.exe'}
        $requiredFiles+='JumpRunAsm.exe'
    } elseif(!$mode){$requiredFiles+=@('JumpCommand.exe','msvcp140.dll','vcruntime140.dll','vcruntime140_1.dll')}
    else {throw 'Unknown candidate communication mode'}
    foreach($required in $requiredFiles){if(!$map.Contains($required)){throw ('Missing required Dev file: '+$required)}}
    if(!@($map.Keys|Where-Object {$_ -like 'licenses/*'}).Count){throw 'Missing distribution licenses'}
    $dirs=@($m.Directories|ForEach-Object {Validate-Relative $_;$_.Replace('\','/')}|Sort-Object -Unique)
    $payload=Join-Path $root 'publish'
    Assert-Inventory $payload ([pscustomobject]$map) $dirs
    Assert-DevIdentity $payload
    [pscustomobject]@{Root=$root;Payload=$payload;ManifestSHA256=(Hash $manifestPath);Tree=[pscustomobject]@{Exists=$true;Files=[pscustomobject]$map;Directories=$dirs};Count=$entries.Count;Validation=[pscustomobject]@{Status='PASS';Build='PASS';Tests='PASS';EvidenceSHA256=$m.Validation.EvidenceSHA256}}
}
function Enter-Step([string]$Name){$script:S.Stage=$Name;$script:S.Clock=[Diagnostics.Stopwatch]::StartNew()}
function Complete-Step([string]$Event){
    $s=$script:S;$row=[pscustomobject]@{Id=$s.Id;At=[DateTimeOffset]::Now.ToString('o');Event=$Event;Stage=$s.Stage;ElapsedMilliseconds=$s.Clock.Elapsed.TotalMilliseconds}
    $s.Events.Add($row)
    if($s.Record){Append-Journal $row}
    Write-Host ($s.Stage.PadRight(16)+'PASS')
}
function Append-Journal($Row){
    $path=Join-Path $script:S.Record.Directory 'journal.jsonl';Assert-Directory ([IO.Path]::GetDirectoryName($path)) $true
    $stream=[IO.File]::Open($path,'Append','Write','Read')
    try{$bytes=[Text.UTF8Encoding]::new($false).GetBytes((ConvertTo-Json -InputObject $Row -Compress)+[Environment]::NewLine);$stream.Write($bytes,0,$bytes.Length);$stream.Flush($true)}finally{$stream.Dispose()}
}
function Load-Records($Context){
    $root=Join-Path $Context.BackupRoot 'deploy-records';$records=@()
    if(!(Test-Path -LiteralPath $root)){return $records}
    Assert-PrivateAcl $root
    foreach($dir in @(Get-ChildItem -LiteralPath $root -Directory -Force)){
        $path=Join-Path $dir.FullName 'record.json';if(!(Test-Path -LiteralPath $path)){continue}
        $r=Read-Json $path
        if($r.Schema -cne 'JumpListLauncher.Dev.Deployment/1' -or $r.Id -notmatch '^[a-f0-9]{32}$' -or $dir.Name -cne $r.Id -or !(Same $r.Publish $Context.Publish)){throw 'Deployment record identity invalid'}
        foreach($key in @('Stage','Previous','Failed','RestoreStage','RollbackRetained')){$prefix=@{Stage='publish.stage-';Previous='publish.previous-';Failed='publish.failed-';RestoreStage='publish.restore-';RollbackRetained='publish.rollback-retained-'}[$key];if(!(Same $r.$key (Join-Path ([IO.Path]::GetDirectoryName($Context.Publish)) ($prefix+$r.Id)))){throw 'Deployment record path invalid'}}
        if(!(Same ([IO.Path]::GetDirectoryName($r.Backup)) $Context.BackupRoot) -or [IO.Path]::GetFileName($r.Backup) -notmatch ('^\d{8}-\d{6}-'+$r.Id+'$')){throw 'Backup record escaped fixed root'}
        $r|Add-Member -NotePropertyName Directory -NotePropertyValue $dir.FullName
        $completion=Join-Path $dir.FullName 'completion.json'
        $r|Add-Member -NotePropertyName Completion -NotePropertyValue $(if(Test-Path -LiteralPath $completion){Read-Json $completion}else{$null})
        if($r.Completion -and ($r.Completion.Id -cne $r.Id -or $r.Completion.Status -notin @('PASS','ROLLED_BACK','STOPPED_BEFORE_SWITCH'))){throw 'Completion identity invalid'}
        $journalPath=Join-Path $dir.FullName 'journal.jsonl';Assert-File $journalPath
        $journal=@(Get-Content -LiteralPath $journalPath|ForEach-Object {$_|ConvertFrom-Json})
        if(!$journal.Count){throw 'Deployment journal empty'}
        foreach($entry in $journal){if($entry.Id -cne $r.Id -or $entry.ElapsedMilliseconds -lt 0 -or $entry.Event -notin @('ENVIRONMENT_OK','CANDIDATE_OK','PREFLIGHT_OK','DEV_STOPPED','BACKUP_VERIFIED','STAGE_VERIFIED','OLD_RENAMED','NEW_ACTIVATED','NEW_VERIFIED','STABLE_UNCHANGED','COMPLETED','ROLLED_BACK')){throw 'Deployment journal identity/event invalid'}}
        if($r.Completion -and $r.Completion.Status -eq 'PASS' -and $journal[-1].Event -cne 'COMPLETED'){throw 'PASS record lacks durable completion event'}
        if($r.Completion -and $r.Completion.Status -eq 'ROLLED_BACK' -and $journal[-1].Event -cne 'ROLLED_BACK'){
            if(!$r.Completion.PSObject.Properties['RecoveredBy'] -or $r.Completion.RecoveredBy -notmatch '^[a-f0-9]{32}$'){throw 'Rollback record lacks recovery provenance'}
            $recovery=Read-Json (Join-Path $root ($r.Completion.RecoveredBy+'\record.json'))
            $done=Read-Json (Join-Path $root ($r.Completion.RecoveredBy+'\completion.json'))
            if($recovery.ParentId -cne $r.Id -or $done.Id -cne $r.Completion.RecoveredBy -or $done.Status -cne 'ROLLED_BACK'){throw 'Recovery chain differs'}
        }
        $records+=$r
    };return $records
}
function Active-Record($Records){
    $closed=@($Records|Where-Object {$_.Completion})
    $undone=@($closed|Where-Object {$_.Operation -eq 'Rollback' -and $_.Completion.Status -eq 'ROLLED_BACK'}|ForEach-Object {$_.ParentId})
    $eligible=@($closed|Where-Object {$_.Operation -eq 'Deploy' -and $_.Completion.Status -eq 'PASS' -and $_.Id -notin $undone})
    $superseded=@($eligible|ForEach-Object {$_.ParentId}|Where-Object {$_})
    $leaves=@($eligible|Where-Object {$_.Id -notin $superseded})
    if($leaves.Count -gt 1){throw 'Deployment history has multiple active branches'}
    if($leaves.Count){return $leaves[0]};return $null
}
function Assert-Capacity($Context,$Old,$New,$Protected){
    $oldBytes=0L;$newBytes=0L;$privateBytes=0L
    foreach($f in $Old.Files.PSObject.Properties){$oldBytes+=[long]$f.Value.size};foreach($f in $New.Files.PSObject.Properties){$newBytes+=[long]$f.Value.size};foreach($f in $Protected.PSObject.Properties){$privateBytes+=[long]$f.Value.Size}
    $needed=@{};foreach($spec in @(@($Context.Publish,$newBytes),@($Context.BackupRoot,($oldBytes+$privateBytes)))){$drive=[IO.Path]::GetPathRoot($spec[0]);if(!$needed.ContainsKey($drive)){$needed[$drive]=64MB};$needed[$drive]+=$spec[1]}
    $space=@();foreach($drive in $needed.Keys){$free=[IO.DriveInfo]::new($drive).AvailableFreeSpace;$space+=[pscustomobject]@{Volume=$drive;Required=$needed[$drive];Available=$free};if($free -lt $needed[$drive]){throw 'Insufficient disk space'}}
    return $space
}
function New-Transaction([string]$Operation,[string]$ParentId,$Old,$New,$Protected){
    $s=$script:S;$ctx=$s.Context;$id=$s.Id;$parent=[IO.Path]::GetDirectoryName($ctx.Publish)
    $backup=Join-Path $ctx.BackupRoot ((Get-Date -Format 'yyyyMMdd-HHmmss')+'-'+$id)
    $r=[pscustomobject]@{Schema='JumpListLauncher.Dev.Deployment/1';Id=$id;Operation=$Operation;ParentId=$ParentId;Publish=$ctx.Publish;Backup=$backup;Stage=(Join-Path $parent ('publish.stage-'+$id));Previous=(Join-Path $parent ('publish.previous-'+$id));Failed=(Join-Path $parent ('publish.failed-'+$id));RestoreStage=(Join-Path $parent ('publish.restore-'+$id));RollbackRetained=(Join-Path $parent ('publish.rollback-retained-'+$id));Old=$Old;New=$New;Protected=$Protected;CreatedAt=[DateTimeOffset]::Now.ToString('o')}
    $paths=@($backup);foreach($f in $Old.Files.PSObject.Properties){$paths+=Join-Path "$backup\publish" $f.Name;$paths+=Join-Path $r.Previous $f.Name;$paths+=Join-Path $r.RestoreStage $f.Name};foreach($f in $New.Files.PSObject.Properties){$paths+=Join-Path $r.Stage $f.Name;$paths+=Join-Path $r.Failed $f.Name;$paths+=Join-Path $r.RollbackRetained $f.Name};Assert-PathLengths $paths
    if(Test-Path -LiteralPath $ctx.BackupRoot){Assert-PrivateAcl $ctx.BackupRoot}else{$null=New-SafeDirectory $ctx.BackupRoot;Set-PrivateAcl $ctx.BackupRoot}
    $recordsRoot=Join-Path $ctx.BackupRoot 'deploy-records'
    if(!(Test-Path -LiteralPath $recordsRoot)){$null=New-SafeDirectory $recordsRoot;Set-PrivateAcl $recordsRoot};Assert-PrivateAcl $recordsRoot
    $dir=New-SafeDirectory (Join-Path $recordsRoot $id);Set-PrivateAcl $dir
    Write-NewJson (Join-Path $dir 'record.json') $r
    $r|Add-Member -NotePropertyName Directory -NotePropertyValue $dir;$s.Record=$r
    foreach($row in $s.Events){Append-Journal $row}
    return $r
}
function Backup-Current($Record){
    Fault 'Backup';$backup=New-SafeDirectory $Record.Backup;Set-PrivateAcl $backup
    $publish=New-SafeDirectory (Join-Path $backup 'publish');Copy-Tree $Record.Publish $publish $Record.Old.Files @($Record.Old.Directories)
    $data=New-SafeDirectory (Join-Path $backup 'private');$rows=@();$n=0
    foreach($entry in $Record.Protected.PSObject.Properties){if(!$entry.Value.Exists){continue};$n++;$dest=Join-Path $data ('file-'+$n);Copy-SafeFile $entry.Name $dest;if((Hash $dest) -ne $entry.Value.SHA256){throw 'Protected backup differs'};$rows+=[pscustomobject]@{Source=$entry.Name;Backup=$dest;SHA256=$entry.Value.SHA256;Size=$entry.Value.Size}}
    Assert-Tree $Record.Publish $Record.Old
    if(!(Same-Tree (Protected-Snapshot $script:S.Context) $Record.Protected)){throw 'Protected inputs changed during backup'}
    Assert-PrivateAcl $backup
    Write-NewJson (Join-Path $backup 'backup-verification.json') ([pscustomobject]@{Status='PASS';Id=$Record.Id;Publish=$Record.Old;PrivateFiles=$rows})
    $script:S.BackupResult=[pscustomobject]@{Status='PASS';Path=$backup;Files=@($Record.Old.Files.PSObject.Properties).Count+$rows.Count;ACL='PRIVATE'}
}
function Verify-Backup($Record){Assert-PrivateAcl $Record.Backup;Assert-Tree (Join-Path $Record.Backup 'publish') $Record.Old;$v=Read-Json (Join-Path $Record.Backup 'backup-verification.json');if($v.Status -ne 'PASS' -or $v.Id -cne $Record.Id){throw 'Backup provenance differs'};foreach($f in $v.PrivateFiles){if(!(Within $f.Backup $Record.Backup) -or (Hash $f.Backup) -ne $f.SHA256){throw 'Private backup differs'}}}
function Assert-Unlocked([string]$Root){foreach($f in @(Get-ChildItem -LiteralPath $Root -Recurse -File -Force|Where-Object {$_.Extension -in @('.exe','.dll')})){$lease=[IO.File]::Open($f.FullName,'Open','Read','None');$lease.Dispose()}}
function Complete-Record([string]$Status){if($script:S.Record){Write-NewJson (Join-Path $script:S.Record.Directory 'completion.json') ([pscustomobject]@{Id=$script:S.Record.Id;Status=$Status;At=[DateTimeOffset]::Now.ToString('o')})}}
function Restore-Old($Target){
    Assert-Stopped;Verify-Backup $Target
    $ctx=$script:S.Context;$own=$script:S.Record
    $source=Join-Path $Target.Backup 'publish'
    if(Test-Path -LiteralPath $Target.Previous){Assert-Tree $Target.Previous $Target.Old;$source=$Target.Previous}
    $current=Tree $ctx.Publish
    if(Same-Tree $current $Target.Old){Assert-Tree $ctx.Publish $Target.Old;return}
    $restore=New-SafeDirectory $own.RestoreStage;Set-SafeAcl $restore (Get-Acl -LiteralPath $script:DevParent)
    Copy-Tree $source $restore $Target.Old.Files @($Target.Old.Directories)
    Assert-Stopped;if($current.Exists){Assert-Unlocked $ctx.Publish}
    $moved=$false;$installed=$false
    try {
        if($current.Exists){Move-SafeDirectory $ctx.Publish $own.RollbackRetained;$moved=$true;Assert-Tree $own.RollbackRetained $current}
        Fault 'Restore';Move-SafeDirectory $restore $ctx.Publish;$installed=$true
        Assert-Tree $ctx.Publish $Target.Old;Assert-Stopped
    } catch {
        if($moved -and !$installed -and !$script:SafetyFault -and !(Test-Path -LiteralPath $ctx.Publish)){
            Assert-Stopped;Move-SafeDirectory $own.RollbackRetained $ctx.Publish;Assert-Tree $ctx.Publish $current
        };throw
    }
}
function Invoke-DevDeployment {
    [CmdletBinding()]
    param([Parameter(Mandatory=$true)]$Context,[string]$CandidatePath,[switch]$DryRun,[switch]$Rollback,[string]$ReportPath)
    $ErrorActionPreference='Stop'
    $script:ExpectedSid=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $script:FileObservations=@{};$script:Pins=@{};$script:AclObservations=@{};$script:SafetyFault=$false;$script:DevParent=[IO.Path]::GetDirectoryName($Context.Publish)
    $script:S=@{Context=$Context;Id=[guid]::NewGuid().ToString('N');Stage='Environment';FailureStage=$null;AbandonedMutex=$false;Clock=[Diagnostics.Stopwatch]::StartNew();Events=[Collections.Generic.List[object]]::new();Record=$null;OldRenamed=$false;Activated=$false;ExitCode=10;Status='BLOCKED';Report=$null;Error=$null;BackupResult=$null;CandidateResult=$null;Final=$null;Processes=@();RollbackResult=$null;Environment=$null;PublishBefore=$null;ProtectedBefore=$null;ProtectedLast=$null;StableBefore=$null;StableLast=$null;PhysicalProtectedBefore=@();PhysicalProtectedLast=@()}
    $s=$script:S;$mutex=$null;$owned=$false
    Write-Host 'JUMPLIST DEV DEPLOY'
    try {
      do {
        Initialize-NativeSafety;Assert-Context $Context ([bool]$Rollback);Fault 'Environment'
        if(($Rollback -and $CandidatePath) -or ($Rollback -and $DryRun)){throw 'Rollback cannot be combined with CandidatePath/DryRun'}
        $reports=if($ReportPath){if(![IO.Path]::IsPathRooted($ReportPath)){throw 'ReportPath must be absolute'};Full $ReportPath}else{$Context.Reports}
        $forbidden=@($Context.Publish,$Context.Stable,$Context.Data,$Context.StableData,$Context.Candidates,$Context.BackupRoot)
        if($CandidatePath -and [IO.Path]::IsPathRooted($CandidatePath)){$forbidden+=Full $CandidatePath}
        foreach($p in $forbidden){if((Within $reports $p) -or (Within $p $reports)){throw 'ReportPath overlaps protected data'}}
        if(!$Context.Isolated -and (Within $reports $script:Repository) -and !(Within $reports $Context.Reports)){throw 'ReportPath must not write into repository source'}
        $reportRun=Join-Path $reports ((Get-Date -Format 'yyyyMMdd-HHmmss')+'-'+$s.Id.Substring(0,8))
        Assert-PathLengths @('deployment-report.json','deployment-report.md','deployment-journal.json','candidate-verification.json','backup-verification.json','final-verification.json','rollback-result.json'|ForEach-Object {Join-Path $reportRun $_})
        Assert-Directory (Nearest-Directory $reports) $true
        $null=[IO.Directory]::CreateDirectory($reports);Assert-Directory $reports $true $true
        $s.Report=New-SafeDirectory $reportRun
        $currentProcess=[Diagnostics.Process]::GetCurrentProcess()
        try{$s.Environment=[pscustomobject]@{PowerShell=$PSVersionTable.PSVersion.ToString();OS=[Environment]::OSVersion.VersionString;PID=$PID;SessionId=$currentProcess.SessionId;UserSID=$script:ExpectedSid;Origin=$(if($Context.Isolated){'ISOLATED'}else{'NORMAL_WINDOWS'});EnvironmentGuard='PASS'}}finally{$currentProcess.Dispose()}
        Complete-Step 'ENVIRONMENT_OK'
        $hash=[Security.Cryptography.SHA256]::Create();try{$key=([BitConverter]::ToString($hash.ComputeHash([Text.Encoding]::UTF8.GetBytes((Full $Context.Publish).ToLowerInvariant())))).Replace('-','')}finally{$hash.Dispose()}
        $created=$false;$mutex=[Threading.Mutex]::new($false,('Global\JumpListLauncher.Dev.Deploy.'+$key),[ref]$created)
        try{$owned=$mutex.WaitOne(0)}catch [Threading.AbandonedMutexException]{$owned=$true;$s.AbandonedMutex=$true}
        if(!$owned){$s.ExitCode=32;throw 'Another Dev deployment owns the mutex; no waiting or termination'}
        $records=@(Load-Records $Context);$pending=@($records|Where-Object {!$_.Completion})
        if(!$Rollback -and $pending.Count){$s.ExitCode=40;throw 'Incomplete deployment record exists; inspect report or use explicit Rollback'}
        $active=Active-Record $records
        $s.ExitCode=11;Enter-Step 'Candidate'
        if(!$Rollback){$candidate=Get-Candidate $Context $CandidatePath;$s.CandidateResult=[pscustomobject]@{Status='PASS';Path=$candidate.Root;Files=$candidate.Count;ManifestSHA256=$candidate.ManifestSHA256;Validation=$candidate.Validation}}
        else {
            if($pending.Count -gt 1){throw 'Multiple incomplete records; cannot choose recovery target'}
            $target=if($pending.Count){$pending[0]}else{$active}
            if(!$target){throw 'No unique verified deployment to roll back'};Verify-Backup $target
            if(!$pending.Count){Assert-Tree $Context.Publish $target.New}
            $candidate=[pscustomobject]@{Tree=$target.Old;Count=@($target.Old.Files.PSObject.Properties).Count;Root=$target.Backup;Payload=(Join-Path $target.Backup 'publish')}
            $s.CandidateResult=[pscustomobject]@{Status='PASS';RollbackTarget=$target.Id;Files=$candidate.Count}
        }
        Complete-Step 'CANDIDATE_OK';$s.ExitCode=30
        Enter-Step 'Preflight';$old=Tree $Context.Publish
        if(!$old.Exists -and !$Rollback){throw 'Dev publish missing'}
        if($old.Exists){Assert-DevIdentity $Context.Publish}
        $protected=Protected-Snapshot $Context;$stable=Stable-Snapshot $Context
        $s.PublishBefore=$old;$s.ProtectedBefore=$protected;$s.StableBefore=$stable;$s.PhysicalProtectedBefore=$s.PhysicalProtectedLast
        Assert-Directory $script:DevParent $true $true;Assert-Directory (Nearest-Directory $Context.BackupRoot) $true
        $space=Assert-Capacity $Context $old $candidate.Tree $protected
        $changes=@();foreach($f in $candidate.Tree.Files.PSObject.Properties){$existing=$old.Files.PSObject.Properties[$f.Name];$changes+=[pscustomobject]@{Path=$f.Name;Action=$(if(!$existing){'Added'}elseif($existing.Value.sha256 -ne $f.Value.sha256){'Changed'}else{'Unchanged'})}}
        foreach($f in $old.Files.PSObject.Properties){if(!$candidate.Tree.Files.PSObject.Properties[$f.Name]){$changes+=[pscustomobject]@{Path=$f.Name;Action='Removed'}}}
        $s.Plan=[pscustomobject]@{Space=$space;Changes=$changes;DryRun=[bool]$DryRun}
        Complete-Step 'PREFLIGHT_OK';Enter-Step 'Dev stopped'
        if($DryRun){try{Assert-Stopped;$possible=$true}catch{if($s.ExitCode -ne 31){throw};$possible=$false};$s.Final=[pscustomobject]@{Status='DRY_RUN';Deployable=$possible;Process=$s.Processes};if(!$possible){throw 'DryRun: Dev must be closed before real deployment'};Complete-Step 'DEV_STOPPED';$s.ExitCode=0;$s.Status='DRY_RUN_PASS';break}
        Assert-Stopped;if($old.Exists){Assert-Unlocked $Context.Publish};Complete-Step 'DEV_STOPPED'
        if(!$Rollback -and (Same-Tree $old $candidate.Tree)){
            if($active){Verify-Backup $active};Assert-Stopped
            if(!(Same-Tree (Stable-Snapshot $Context) $stable) -or !(Same-Tree (Protected-Snapshot $Context) $protected)){throw 'Protected files changed during no-op verification'}
            $s.Final=[pscustomobject]@{Status='ALREADY_DEPLOYED';Files=$candidate.Count;StableUnchanged=$true};$s.ExitCode=0;$s.Status='PASS_ALREADY_DEPLOYED';break
        }
        $parentId=if($Rollback){$target.Id}elseif($active){$active.Id}else{$null}
        $record=New-Transaction $(if($Rollback){'Rollback'}else{'Deploy'}) $parentId $old $candidate.Tree $protected
        if($Rollback){
            Enter-Step 'Rollback';Restore-Old $target
            if(!(Same-Tree (Stable-Snapshot $Context) $stable) -or !(Same-Tree (Protected-Snapshot $Context) $protected)){throw 'Protected files changed during rollback'}
            $s.RollbackResult=[pscustomobject]@{Status='ROLLED_BACK';TargetId=$target.Id;Files=$candidate.Count;Publish=$Context.Publish;StableUnchanged=$true;DevStarted=$false};Complete-Step 'ROLLED_BACK';Complete-Record 'ROLLED_BACK'
            if($pending.Count){Write-NewJson (Join-Path $target.Directory 'completion.json') ([pscustomobject]@{Id=$target.Id;Status='ROLLED_BACK';RecoveredBy=$record.Id})}
            $s.Final=$s.RollbackResult;$s.ExitCode=20;$s.Status='ROLLED_BACK';break
        }
        Enter-Step 'Backup';Backup-Current $record;Complete-Step 'BACKUP_VERIFIED'
        Enter-Step 'Stage';Fault 'Stage';$stage=New-SafeDirectory $record.Stage;Set-SafeAcl $stage (Get-Acl -LiteralPath $script:DevParent);Copy-Tree $candidate.Payload $stage $candidate.Tree.Files @($candidate.Tree.Directories);Complete-Step 'STAGE_VERIFIED'
        Enter-Step 'Switch';Assert-Tree $Context.Publish $old;Assert-Stopped;Assert-Unlocked $Context.Publish
        if(!(Same-Tree (Protected-Snapshot $Context) $protected)){throw 'Protected inputs changed before switch'}
        Fault 'RenameOld';Move-SafeDirectory $Context.Publish $record.Previous;$s.OldRenamed=$true;Complete-Step 'OLD_RENAMED'
        Fault 'RenameNew';Move-SafeDirectory $stage $Context.Publish;$s.Activated=$true;Complete-Step 'NEW_ACTIVATED'
        Enter-Step 'Verification';Fault 'VerifyNew';Assert-Tree $Context.Publish $candidate.Tree;Assert-Tree $record.Previous $old;Verify-Backup $record;Assert-Stopped;Complete-Step 'NEW_VERIFIED'
        Enter-Step 'Stable guard';if(!(Same-Tree (Stable-Snapshot $Context) $stable) -or !(Same-Tree (Protected-Snapshot $Context) $protected)){throw 'Protected channel/data changed'};Complete-Step 'STABLE_UNCHANGED'
        $s.Final=[pscustomobject]@{Status='PASS';Files=$candidate.Count;Publish=$Context.Publish;Previous=$record.Previous;Backup=$record.Backup;StableUnchanged=$true;DevStarted=$false}
        Complete-Step 'COMPLETED';Complete-Record 'PASS';$s.Status='PASS';$s.ExitCode=0
      } while($false)
    } catch {
        $s.FailureStage=$s.Stage;$s.Error=$_.Exception.Message
        if($s.OldRenamed -and !$script:SafetyFault){
            try {
                Enter-Step 'Auto rollback';Restore-Old $s.Record
                if(!(Same-Tree (Stable-Snapshot $Context) $stable) -or !(Same-Tree (Protected-Snapshot $Context) $protected)){throw 'Protected state uncertain after restore'}
                $s.RollbackResult=[pscustomobject]@{Status='ROLLED_BACK';Reason=$s.Error;Files=@($s.Record.Old.Files.PSObject.Properties).Count;Publish=$Context.Publish;StableUnchanged=$true;DevStarted=$false};$s.Final=$s.RollbackResult;Complete-Step 'ROLLED_BACK';Complete-Record 'ROLLED_BACK';$s.Status='ROLLED_BACK';$s.ExitCode=20
            } catch {$s.Status='RECOVERY_REQUIRED';$s.ExitCode=40;$s.Error+='; restoration: '+$_.Exception.Message}
        } elseif($s.Record) {
            try {Assert-Tree $Context.Publish $s.Record.Old;Complete-Record 'STOPPED_BEFORE_SWITCH';$s.Status='STOPPED_BEFORE_SWITCH'}catch{$s.Status='RECOVERY_REQUIRED';$s.ExitCode=40}
        }
    } finally {
        try {
            if($s.Report){
                $report=[pscustomobject]@{Schema='JumpListLauncher.Dev.DeploymentReport/1';Id=$s.Id;Status=$s.Status;ExitCode=$s.ExitCode;Stage=$s.Stage;FailureStage=$s.FailureStage;Reason=$s.Error;DryRun=[bool]$DryRun;Rollback=[bool]$Rollback;DevStarted=$false;InteractionCount=0;AbandonedMutex=$s.AbandonedMutex;Environment=$s.Environment;PhysicalPaths=[pscustomobject]@{Directories=[pscustomobject]$script:AclObservations;ProtectedBefore=$s.PhysicalProtectedBefore;ProtectedAfter=$s.PhysicalProtectedLast;SafetyFault=$script:SafetyFault};Before=[pscustomobject]@{Publish=$s.PublishBefore;Protected=$s.ProtectedBefore;Stable=$s.StableBefore};After=[pscustomobject]@{Protected=$s.ProtectedLast;Stable=$s.StableLast};TransactionRecord=$s.Record;Context=$(if($Context.Isolated){'ISOLATED'}else{'NORMAL_WINDOWS'});Publish=$Context.Publish;Candidate=$s.CandidateResult;Backup=$s.BackupResult;Final=$s.Final;Plan=$(if($s.ContainsKey('Plan')){$s.Plan}else{$null});Steps=@($s.Events.ToArray());Transaction=$(if($s.Record){$s.Record.Directory}else{$null});ReportPath=$s.Report}
                Write-NewJson (Join-Path $s.Report 'deployment-report.json') $report
                Write-NewJson (Join-Path $s.Report 'deployment-journal.json') @($s.Events.ToArray())
                Write-NewJson (Join-Path $s.Report 'candidate-verification.json') $(if($s.CandidateResult){$s.CandidateResult}else{[pscustomobject]@{Status='NOT_RUN_OR_FAILED'}})
                Write-NewJson (Join-Path $s.Report 'backup-verification.json') $(if($s.BackupResult){$s.BackupResult}else{[pscustomobject]@{Status='NOT_RUN'}})
                Write-NewJson (Join-Path $s.Report 'final-verification.json') $(if($s.Final){$s.Final}else{[pscustomobject]@{Status='NOT_RUN_OR_FAILED'}})
                if($s.RollbackResult){Write-NewJson (Join-Path $s.Report 'rollback-result.json') $s.RollbackResult}
                $md="RESULT: $($s.Status)`r`nEXIT: $($s.ExitCode)`r`nDEV: NOT STARTED`r`nStage: $($s.Stage)`r`nFailed stage: $($s.FailureStage)`r`nReason: $($s.Error)`r`nPublish: $($Context.Publish)`r`nInteractions: 0`r`nReport: $($s.Report)`r`n`r`nCandidate:`r`n$(ConvertTo-Json -InputObject $s.CandidateResult -Depth 6)`r`nBackup:`r`n$(ConvertTo-Json -InputObject $s.BackupResult -Depth 6)`r`nFinal verification:`r`n$(ConvertTo-Json -InputObject $s.Final -Depth 6)`r`n`r`nStage | Event | Elapsed ms`r`n--- | --- | ---`r`n"
                foreach($event in $s.Events){$md+=$event.Stage+' | '+$event.Event+' | '+$event.ElapsedMilliseconds.ToString('F3',[Globalization.CultureInfo]::InvariantCulture)+"`r`n"}
                [IO.File]::WriteAllText((Join-Path $s.Report 'deployment-report.md'),$md,[Text.UTF8Encoding]::new($true))
            }
        } catch {$s.Status='REPORT_FAILED';$s.ExitCode=40;$s.Error+='; report persistence failed'}
        finally {if($owned){$mutex.ReleaseMutex()};if($mutex){$mutex.Dispose()};Close-Safety}
        Write-Host ('RESULT: '+$s.Status);Write-Host 'DEV: NOT STARTED'
        if($s.Error){Write-Host ('Reason: '+$s.Error)}
        Write-Host ('Report: '+$(if($s.Report){$s.Report}else{'UNAVAILABLE: environment/path guard stopped before safe report creation'}))
    }
    # Early success breaks the single-pass body; every path shares this result after finally.
    [pscustomobject]@{Status=$s.Status;ExitCode=$s.ExitCode;ReportPath=$s.Report;Reason=$s.Error}
}
function Test-DevCandidate {
    [CmdletBinding()]
    param([Parameter(Mandatory=$true)][string]$CandidatePath)
    # Candidate-only validation is also usable by the build agent. It never deploys.
    $script:ExpectedSid=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $script:FileObservations=@{};$script:Pins=@{};$script:AclObservations=@{};$script:SafetyFault=$false;$script:S=@{ExitCode=11}
    try {
        Initialize-NativeSafety
        $candidate=Get-Candidate (New-DevDeploymentContext) $CandidatePath
        [pscustomobject]@{Status='PASS';CandidatePath=$candidate.Root;Files=$candidate.Count;ManifestSHA256=$candidate.ManifestSHA256;Validation=$candidate.Validation}
    } finally {Close-Safety}
}

function Invoke-DevUpdate {
    [CmdletBinding()]
    param([Parameter(Mandatory=$true)]$Context,[string]$CandidatePath,[switch]$DryRun,[switch]$Deploy,[string]$ReportPath)
    if($DryRun -and $Deploy){throw 'Choose DryRun or Deploy, not both'}
    $check=Invoke-DevDeployment -Context $Context -CandidatePath $CandidatePath -DryRun -ReportPath $ReportPath
    $final=$null
    if($Deploy -and $check.ExitCode -eq 0 -and $check.Status -ceq 'DRY_RUN_PASS'){
        # Bind the second invocation to the exact candidate selected by DryRun.
        # The existing core performs all guards and validation again before switching.
        $report=Read-Json (Join-Path $check.ReportPath 'deployment-report.json')
        $selected=$report.Candidate.Path
        if((Hash (Join-Path $selected 'deployment-candidate.json')) -cne $report.Candidate.ManifestSHA256){throw 'Candidate changed after DryRun; deployment not started'}
        $final=Invoke-DevDeployment -Context $Context -CandidatePath $selected -ReportPath $ReportPath
    }
    $result=if($null -ne $final){$final}else{$check}
    [pscustomobject]@{Status=$result.Status;ExitCode=$result.ExitCode;ReportPath=$result.ReportPath;Reason=$result.Reason;DryRunReportPath=$check.ReportPath;DeployReportPath=$(if($null -ne $final){$final.ReportPath}else{$null})}
}
Export-ModuleMember -Function New-DevDeploymentContext,New-IsolatedDeploymentContext,Invoke-DevDeployment,Test-DevCandidate,Invoke-DevUpdate
