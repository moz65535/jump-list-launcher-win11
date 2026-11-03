# Physical-path, owner/ACL and exclusive-copy guards extracted from the verified 2026-10-26 Dev deployment.
function Initialize-NativeSafety {
    # Reflection.Emit avoids Add-Type/compiler scratch writes before path validation (PS5.1 too).
    if ('DevOneCommandNativeV1' -as [type]) { $script:GuardType='DevOneCommandNativeV1' -as [type]; return }
    $an=[Reflection.AssemblyName]::new('DevOneCommandMemoryV1')
    if ([AppDomain].GetMethod('DefineDynamicAssembly',[type[]]@([Reflection.AssemblyName],[Reflection.Emit.AssemblyBuilderAccess]))) {
        $a=[AppDomain]::CurrentDomain.DefineDynamicAssembly($an,[Reflection.Emit.AssemblyBuilderAccess]::Run)
    } else { $a=[Reflection.Emit.AssemblyBuilder]::DefineDynamicAssembly($an,[Reflection.Emit.AssemblyBuilderAccess]::Run) }
    $m=$a.DefineDynamicModule('MemoryOnly');$t=$m.DefineType('DevOneCommandNativeV1','Public, Abstract, Sealed')
    $specs=@(
        @('CreateFileW',[IntPtr],[type[]]@([string],[uint32],[uint32],[IntPtr],[uint32],[uint32],[IntPtr])),
        @('GetFinalPathNameByHandleW',[uint32],[type[]]@([IntPtr],[Text.StringBuilder],[uint32],[uint32])),
        @('CreateDirectoryW',[bool],[type[]]@([string],[IntPtr])),
        @('CloseHandle',[bool],[type[]]@([IntPtr])),
        @('GetCurrentProcess',[IntPtr],[type[]]@()),
        @('GetPackageFullName',[int],[type[]]@([IntPtr],[uint32].MakeByRefType(),[Text.StringBuilder]))
    )
    foreach($s in $specs) {
        $f=$t.DefinePInvokeMethod($s[0],'kernel32.dll','Public, Static, PinvokeImpl',[Reflection.CallingConventions]::Standard,$s[1],$s[2],[Runtime.InteropServices.CallingConvention]::Winapi,[Runtime.InteropServices.CharSet]::Unicode)
        $f.SetImplementationFlags([Reflection.MethodImplAttributes]::PreserveSig)
    }
    $script:GuardType=$t.CreateType()
}

function Native([string]$Name,[object[]]$Arguments) { return $script:GuardType.GetMethod($Name).Invoke($null,$Arguments) }

function Same([string]$A,[string]$B) { return [string]::Equals($A,$B,[StringComparison]::OrdinalIgnoreCase) }

function Full([string]$Path) { return [IO.Path]::GetFullPath($Path).TrimEnd('\') }

function Close-Safety { foreach($h in $script:Pins.Values) { $h.Dispose() };$script:Pins=@{} }

function File-Attributes([string]$Path) {return [IO.File]::GetAttributes($Path)}

function Assert-Directory([string]$Path,[bool]$Writable=$false,[bool]$Pin=$false) {
    try {
        $path=Full $Path
        if (![IO.Directory]::Exists($path)) { Stop-Safety ('Directory unavailable: '+$path) }
        $chain=@();$d=[IO.DirectoryInfo]::new($path)
        while($null -ne $d) { $chain=@($d.FullName)+$chain;$d=$d.Parent }
        foreach($part in $chain) {
            $attr=File-Attributes $part
            if (($attr -band [IO.FileAttributes]::ReparsePoint) -ne 0) { Stop-Safety ('Reparse point refused: '+$part) }
            $h=Native 'CreateFileW' @($part,[uint32]1,[uint32]3,[IntPtr]::Zero,[uint32]3,[uint32]0x02000000,[IntPtr]::Zero)
            if ($h -eq [IntPtr](-1)) { Stop-Safety ('Directory handle unavailable: '+$part) }
            $safe=[Microsoft.Win32.SafeHandles.SafeFileHandle]::new($h,$true)
            try {
                $buf=[Text.StringBuilder]::new(32768);$n=Native 'GetFinalPathNameByHandleW' @($h,$buf,[uint32]$buf.Capacity,[uint32]0)
                if ($n -eq 0 -or $n -ge $buf.Capacity) { Stop-Safety 'Final path query failed.' }
                $actual=$buf.ToString();if($actual.StartsWith('\\?\')) {$actual=$actual.Substring(4)}
                if (!(Same (Full $part) (Full $actual))) { Stop-Safety ('Redirected directory: '+$part) }
                $acl=Get-Acl -LiteralPath $part
                $owner=$acl.GetOwner([Security.Principal.SecurityIdentifier]).Value
                if ($owner -notin @($script:ExpectedSid,'S-1-5-18','S-1-5-32-544','S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464')) { Stop-Safety ('Untrusted directory owner: '+$part) }
                $script:AclObservations[$part]=[pscustomobject]@{PhysicalPath=$buf.ToString();Verified=$true;Owner=$owner;SDDL=$acl.Sddl}
                if ($Pin -and !$script:Pins.ContainsKey($part)) { $script:Pins[$part]=$safe;$safe=$null }
            } finally { if($null -ne $safe) {$safe.Dispose()} }
        }
        if($Writable) {
            $id=[Security.Principal.WindowsIdentity]::GetCurrent();$sids=@($id.User.Value)+@($id.Groups|ForEach-Object {$_.Value})
            $allow=0L;$deny=0L
            foreach($rule in $acl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier])) {
                if($rule.IdentityReference.Value -in $sids -and ($rule.PropagationFlags -band [Security.AccessControl.PropagationFlags]::InheritOnly) -eq 0) {
                    if($rule.AccessControlType -eq 'Allow') {$allow=$allow -bor [long]$rule.FileSystemRights} else {$deny=$deny -bor [long]$rule.FileSystemRights}
                }
            }
            $needed=[long][Security.AccessControl.FileSystemRights]::Write -bor [long][Security.AccessControl.FileSystemRights]::ReadAndExecute
            if(($allow -band $needed) -ne $needed -or ($deny -band $needed) -ne 0) { Stop-Safety ('Write/read/execute permission not established: '+$path) }
        }
    } catch { $script:SafetyFault=$true;throw }
}

function Assert-File([string]$Path) {
    Assert-Directory ([IO.Path]::GetDirectoryName((Full $Path)))
    if (![IO.File]::Exists($Path) -or ([IO.File]::GetAttributes($Path) -band [IO.FileAttributes]::ReparsePoint)) { Stop-Safety ('Unexpected file: '+$Path) }
}

# A process-table snapshot retains Terminal's parent edge even if that parent exits
# during traversal. Missing/reused parents cannot establish independent origin.
function Get-DevDeploymentAncestry([object[]]$Processes,[uint32]$StartProcessId) {
    $chain=[Collections.Generic.List[object]]::new();$map=@{};$seen=@{};$terminalParent=$null
    $finish={param($allowed,$reason)
        [pscustomobject]@{Allowed=[bool]$allowed;Reason=$reason;Chain=$chain.ToArray();ChainText=(($chain|ForEach-Object {$_.Name+'(PID '+$_.ProcessId+')'}) -join ' -> ');TerminalParentProcessId=$terminalParent}
    }
    foreach($row in $Processes){
        if($map.ContainsKey([uint32]$row.ProcessId)){return (& $finish $false 'Duplicate process identity in snapshot')}
        $map[[uint32]$row.ProcessId]=$row
    }
    $current=$StartProcessId;$child=$null
    for($i=0;$i -lt 16 -and $current -ne 0;$i++){
        if($seen.ContainsKey($current)){return (& $finish $false ('Parent cycle at PID '+$current))}
        $seen[$current]=$true
        if(!$map.ContainsKey($current)){return (& $finish $false ('Parent process unavailable (PID '+$current+'); Explorer origin cannot be confirmed'))}
        $p=$map[$current]
        if($null -eq $p.CreationDate -or $null -eq $p.SessionId){return (& $finish $false ('Process identity incomplete (PID '+$current+')'))}
        if($null -ne $child){
            if([DateTimeOffset]$p.CreationDate -gt [DateTimeOffset]$child.CreationDate){return (& $finish $false ('Parent PID reused ('+$current+'); creation time is newer than child'))}
            if($p.SessionId -ne $child.SessionId){return (& $finish $false ('Parent session differs (PID '+$current+')'))}
        }
        $chain.Add([pscustomobject]@{ProcessId=[uint32]$p.ProcessId;ParentProcessId=[uint32]$p.ParentProcessId;Name=$p.Name;ExecutablePath=$p.ExecutablePath;CreationDate=$p.CreationDate;SessionId=$p.SessionId})
        if($p.Name -ieq 'WindowsTerminal.exe' -and $null -eq $terminalParent){$terminalParent=[uint32]$p.ParentProcessId}
        if($p.Name -match '^(Codex|OpenAI)' -or $p.ExecutablePath -match '\\WindowsApps\\OpenAI\.') {return (& $finish $false 'Codex ancestry refused')}
        if($p.Name -ieq 'explorer.exe'){
            if(![string]::Equals($p.ExecutablePath,(Join-Path $env:WINDIR 'explorer.exe'),[StringComparison]::OrdinalIgnoreCase)){return (& $finish $false 'Explorer executable path is not the Windows shell')}
            return (& $finish $true 'Independent Explorer ancestry confirmed')
        }
        $child=$p;$current=[uint32]$p.ParentProcessId
    }
    return (& $finish $false 'Explorer origin not found within the bounded parent chain')
}

function Assert-NormalWindows {
    $h=Native 'GetCurrentProcess' @();$args=[object[]]@($h,[uint32]0,$null)
    $code=$script:GuardType.GetMethod('GetPackageFullName').Invoke($null,$args)
    if($code -ne 15700) { Stop-Safety 'Packaged or unknown process context.' }
    $rows=@(Get-CimInstance Win32_Process -ErrorAction Stop|Select-Object ProcessId,ParentProcessId,Name,ExecutablePath,CreationDate,SessionId)
    $origin=Get-DevDeploymentAncestry $rows ([uint32]$PID)
    Write-Host ('Origin chain: '+$origin.ChainText)
    if(!$origin.Allowed){Stop-Safety ($origin.Reason+'; chain: '+$origin.ChainText)}
}
function New-SafeDirectory([string]$Path) {
    $path=Full $Path;Assert-PathLengths @($path);Assert-Directory ([IO.Path]::GetDirectoryName($path)) $true $true
    if(Test-Path -LiteralPath $path) { Stop-Safety ('Destination already exists: '+$path) }
    if(!(Native 'CreateDirectoryW' @($path,[IntPtr]::Zero))) { throw ('Exclusive directory creation failed: '+$path) }
    Assert-Directory $path $true
    return $path
}

function Ensure-SafeDirectory([string]$Path) {
    if(Test-Path -LiteralPath $Path) {Assert-Directory $Path $true $true;return $Path}
    return New-SafeDirectory $Path
}

function Copy-SafeFile([string]$Source,[string]$Dest) {
    Assert-PathLengths @($Source,$Dest)
    Assert-File $Source;Assert-Directory ([IO.Path]::GetDirectoryName((Full $Dest))) $true $true
    [IO.File]::Copy($Source,$Dest,$false);Assert-File $Dest
}

function Set-SafeAcl([string]$Path,$Acl) {Assert-Directory $Path $true;Set-Acl -LiteralPath $Path -AclObject $Acl -Confirm:$false;Assert-Directory $Path}

function Set-PrivateAcl([string]$Path) {
    Assert-Directory $Path $true
    $acl=[Security.AccessControl.DirectorySecurity]::new();$sid=[Security.Principal.SecurityIdentifier]::new($script:ExpectedSid)
    $acl.SetOwner($sid);$acl.SetAccessRuleProtection($true,$false)
    foreach($id in @($script:ExpectedSid,'S-1-5-18')) {
        $rule=[Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new($id),'FullControl','ContainerInherit,ObjectInherit','None','Allow');$acl.AddAccessRule($rule)
    }
    Set-SafeAcl $Path $acl;Assert-PrivateAcl $Path
}

function Assert-PrivateAcl([string]$Path) {
    Assert-Directory $Path;$a=Get-Acl -LiteralPath $Path;$rules=@($a.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier]))
    if(!$a.AreAccessRulesProtected -or $rules.Count -ne 2 -or $a.GetOwner([Security.Principal.SecurityIdentifier]).Value -ne $script:ExpectedSid) { throw 'Private backup ACL changed.' }
    foreach($rule in $rules) {if($rule.IdentityReference.Value -notin @($script:ExpectedSid,'S-1-5-18') -or $rule.AccessControlType -ne 'Allow' -or $rule.FileSystemRights -ne 'FullControl') {throw 'Unexpected backup ACL rule.'}}
}

function Inventory([string]$Root) {
    Assert-Directory $Root;$files=[ordered]@{};$dirs=@();$queue=[Collections.Generic.Queue[string]]::new();$queue.Enqueue((Full $Root))
    while($queue.Count) {
        $folder=$queue.Dequeue();Assert-Directory $folder
        foreach($e in @(Get-ChildItem -LiteralPath $folder -Force)) {
            if($e.Attributes -band [IO.FileAttributes]::ReparsePoint) {Stop-Safety ('Reparse entry refused: '+$e.FullName)}
            $rel=$e.FullName.Substring((Full $Root).Length+1).Replace('\','/')
            if($e.PSIsContainer) {$dirs+=$rel;$queue.Enqueue($e.FullName)}
            elseif($e -is [IO.FileInfo]) {$files[$rel]=[pscustomobject]@{size=$e.Length;sha256=(Hash $e.FullName)}}
            else {Stop-Safety 'Unexpected filesystem entry type.'}
        }
    }
    return [pscustomobject]@{Files=[pscustomobject]$files;Directories=@($dirs|Sort-Object)}
}

function Copy-Tree([string]$Source,[string]$Dest,$Manifest,[string[]]$Directories) {
    foreach($d in @($Directories|Sort-Object {($_ -split '/').Count}, {$_})) {$null=New-SafeDirectory (Join-Path $Dest $d)}
    foreach($e in $Manifest.PSObject.Properties) {Copy-SafeFile (Join-Path $Source $e.Name) (Join-Path $Dest $e.Name)}
    Assert-Inventory $Dest $Manifest $Directories
}

function Move-SafeDirectory([string]$Source,[string]$Dest) {
    Assert-PathLengths @($Source,$Dest)
    if(!(Same ([IO.Path]::GetDirectoryName((Full $Source))) $script:DevParent) -or !(Same ([IO.Path]::GetDirectoryName((Full $Dest))) $script:DevParent)) {Stop-Safety 'Move escaped fixed Dev parent.'}
    Assert-Directory $script:DevParent $true $true;Assert-Directory $Source
    if(Test-Path -LiteralPath $Dest) {throw 'Move destination appeared; stop.'}
    # Release only the source subtree for rename; the fixed Dev parent stays pinned.
    foreach($key in @($script:Pins.Keys|Where-Object {(Same $_ (Full $Source)) -or $_.StartsWith((Full $Source)+'\',[StringComparison]::OrdinalIgnoreCase)})) {$script:Pins[$key].Dispose();$script:Pins.Remove($key)}
    Assert-Directory $Source
    if(Test-Path -LiteralPath $Dest) {throw 'Move destination appeared after recheck; stop.'}
    [IO.Directory]::Move($Source,$Dest);Assert-Directory $Dest
}
