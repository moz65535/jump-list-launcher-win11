#Requires -Version 7.0
# Only synthetic process metadata and this test process's read-only ancestry.
param([Parameter(Mandatory=$true)][string]$ResultsPath)
$ErrorActionPreference='Stop'
Set-StrictMode -Version 2.0
. (Join-Path $PSScriptRoot '..\..\scripts\deploy\DevDeploySafety.ps1')
$cases=[Collections.Generic.List[object]]::new()
function Row([uint32]$id,[uint32]$parent,[string]$name){
    $path=if($name -ieq 'explorer.exe'){Join-Path $env:WINDIR 'explorer.exe'}else{'C:\fixture\'+$name}
    [pscustomobject]@{ProcessId=$id;ParentProcessId=$parent;Name=$name;ExecutablePath=$path;CreationDate=[DateTimeOffset]::Parse('2026-01-01T00:00:00Z').AddSeconds(1000-$id);SessionId=1}
}
function Check($name,$rows,$allowed,$reason=''){
    $result=Get-DevDeploymentAncestry $rows 1
    if($result.Allowed -ne $allowed -or ($reason -and $result.Reason -notmatch $reason)){throw ('FAIL '+$name+': '+($result|ConvertTo-Json -Compress -Depth 6))}
    $cases.Add([pscustomobject]@{Name=$name;Status='PASS';Evidence=$result})
    return $result
}
$null=Check 'Windows PowerShell via Terminal and Explorer' @((Row 1 2 'powershell.exe'),(Row 2 3 'WindowsTerminal.exe'),(Row 3 0 'explorer.exe')) $true
$profile=Check 'PowerShell 7 via Terminal with profile' @((Row 1 2 'pwsh.exe'),(Row 2 3 'WindowsTerminal.exe'),(Row 3 0 'explorer.exe')) $true
if($profile.TerminalParentProcessId -ne 3 -or $profile.Chain.Count -ne 3){throw 'Terminal parent not traced'}
$null=Check 'Nested shell via Terminal' @((Row 1 2 'powershell.exe'),(Row 2 3 'pwsh.exe'),(Row 3 4 'WindowsTerminal.exe'),(Row 4 0 'explorer.exe')) $true
$null=Check 'Console host via Explorer' @((Row 1 2 'pwsh.exe'),(Row 2 3 'conhost.exe'),(Row 3 0 'explorer.exe')) $true
$null=Check 'Direct Explorer' @((Row 1 2 'pwsh.exe'),(Row 2 0 'explorer.exe')) $true
$null=Check 'Terminal with intermediary parent' @((Row 1 2 'pwsh.exe'),(Row 2 3 'WindowsTerminal.exe'),(Row 3 4 'cmd.exe'),(Row 4 0 'explorer.exe')) $true
$null=Check 'Codex parent above Terminal denied' @((Row 1 2 'pwsh.exe'),(Row 2 3 'WindowsTerminal.exe'),(Row 3 4 'codex.exe'),(Row 4 0 'explorer.exe')) $false 'Codex'
$packaged=Row 3 4 'ChatGPT.exe';$packaged.ExecutablePath='C:\Program Files\WindowsApps\OpenAI.Codex_test\app\ChatGPT.exe'
$null=Check 'Packaged Codex ancestor denied' @((Row 1 2 'pwsh.exe'),(Row 2 3 'WindowsTerminal.exe'),$packaged,(Row 4 0 'explorer.exe')) $false 'Codex'
$null=Check 'Exited Terminal parent denied with PID' @((Row 1 2 'pwsh.exe'),(Row 2 999 'WindowsTerminal.exe')) $false 'unavailable \(PID 999\)'
$reused=Row 3 0 'explorer.exe';$reused.CreationDate=[DateTimeOffset]::Parse('2027-01-01T00:00:00Z')
$null=Check 'Reused parent PID denied' @((Row 1 2 'pwsh.exe'),(Row 2 3 'WindowsTerminal.exe'),$reused) $false 'reused'
$other=Row 3 0 'explorer.exe';$other.SessionId=2
$null=Check 'Other session denied' @((Row 1 2 'pwsh.exe'),(Row 2 3 'WindowsTerminal.exe'),$other) $false 'session'
$fake=Row 3 0 'explorer.exe';$fake.ExecutablePath='C:\fixture\explorer.exe'
$null=Check 'Fake Explorer executable denied' @((Row 1 2 'pwsh.exe'),(Row 2 3 'WindowsTerminal.exe'),$fake) $false 'executable path'
$null=Check 'Parent loop denied' @((Row 1 2 'pwsh.exe'),(Row 2 1 'WindowsTerminal.exe')) $false 'cycle'
$null=Check 'Chain ended without Explorer' @((Row 1 0 'pwsh.exe')) $false 'not found'
$missing=Row 2 3 'WindowsTerminal.exe';$missing.CreationDate=$null
$null=Check 'Missing identity denied' @((Row 1 2 'pwsh.exe'),$missing,(Row 3 0 'explorer.exe')) $false 'incomplete'
$long=@(1..17|ForEach-Object {Row $_ ($_+1) 'pwsh.exe'})
$null=Check 'Bounded traversal' $long $false 'bounded'

# The native package gate still rejects packaged callers before process discovery.
function Stop-Safety([string]$message){throw $message}
Add-Type -TypeDefinition @'
using System;using System.Text;
public static class AncestryPackageFixture {
 public static IntPtr GetCurrentProcess(){return new IntPtr(-1);}
 public static int GetPackageFullName(IntPtr h,ref uint n,StringBuilder text){return 0;}
}
'@
$script:GuardType=[AncestryPackageFixture]
try{Assert-NormalWindows;throw 'Packaged caller was accepted'}catch{if($_.Exception.Message -notlike 'Packaged or unknown*'){throw}}
$cases.Add([pscustomobject]@{Name='Native package gate retained';Status='PASS'})
$null=New-Item -ItemType Directory -Force $ResultsPath
[pscustomobject]@{Status='PASS';PowerShell=$PSVersionTable.PSVersion.ToString();Cases=$cases.ToArray();Passed=$cases.Count;ProductionEntryPoint='NOT RUN';UserProcessesStarted='NONE';Profiles='Not inspected or disabled by guard'}|ConvertTo-Json -Depth 10|Set-Content (Join-Path $ResultsPath 'test-results.json')
Write-Output ('PASS: '+$cases.Count+' ancestry checks on PowerShell '+$PSVersionTable.PSVersion)
