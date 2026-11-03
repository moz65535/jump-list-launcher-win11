param(
    [Parameter(Mandatory)][ValidateSet('Register', 'Unregister')][string]$Action,
    [Parameter(Mandatory)][string]$ExecutablePath,
    [string]$ShortcutDirectory
)
$ErrorActionPreference = 'Stop'
$ExecutablePath = (Resolve-Path -LiteralPath $ExecutablePath).Path
$info = & (Join-Path $PSScriptRoot 'Get-LauncherChannelInfo.ps1') $ExecutablePath
if ($info.Channel -cne 'Dev') { throw 'Only a compiled Dev executable is allowed.' }
$mutex = $null
try {
    try { $mutex = [Threading.Mutex]::OpenExisting($info.Mutex) }
    catch [Threading.WaitHandleCannotBeOpenedException] { }
    if ($mutex) {
        $acquired = $false
        try { $acquired = $mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $acquired = $true }
        if (!$acquired) { throw 'Close Dev before changing its Shell registration.' }
        $mutex.ReleaseMutex()
    }
} finally { if ($mutex) { $mutex.Dispose() } }
if ($info.TestScope) {
    $sandboxRoot = [IO.Path]::GetFullPath($info.DataDirectory) + '\'
    if (!$ShortcutDirectory -or !([IO.Path]::GetFullPath($ShortcutDirectory) + '\').StartsWith($sandboxRoot, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Test scope requires a shortcut directory inside the isolated Dev data directory.'
    }
} else {
    $programs = [Environment]::GetFolderPath('Programs')
    if ($ShortcutDirectory -and [IO.Path]::GetFullPath($ShortcutDirectory) -ine $programs) {
        throw 'Normal registration uses the current-user Programs directory.'
    }
    $ShortcutDirectory = $programs
}
$shortcut = Join-Path $ShortcutDirectory $info.ShortcutName
$marker = $info.DevRegistrationFile
if (!('LauncherShortcut' -as [type])) { Add-Type -Path (Join-Path $PSScriptRoot 'LauncherShortcut.cs') }
# Refuse links and markers owned by a different executable.
if (Test-Path -LiteralPath $shortcut) { [LauncherShortcut]::Verify($shortcut, $ExecutablePath, $info.Id) }
if ((Test-Path -LiteralPath $marker) -and (Get-Content -LiteralPath $marker -Raw).Trim() -ine $ExecutablePath) {
    throw 'Dev registration belongs to another executable. Unregister that copy first.'
}
if ($Action -eq 'Register') {
    New-Item -ItemType Directory -Force -Path $ShortcutDirectory | Out-Null
    if (!(Test-Path -LiteralPath $shortcut)) { [LauncherShortcut]::Create($ExecutablePath, $shortcut, $info.Id) }
    New-Item -ItemType Directory -Force -Path $info.DataDirectory | Out-Null
    [IO.File]::WriteAllText($marker, $ExecutablePath)
} else {
    if (!$info.TestScope) {
        $p = Start-Process -FilePath $ExecutablePath -ArgumentList '--clear-dev-jumplist' -PassThru -WindowStyle Hidden
        if (!$p.WaitForExit(10000)) { throw 'Dev JumpList cleanup timed out.' }
        if ($p.ExitCode -ne 0) { throw 'Dev JumpList cleanup failed; registration retained.' }
    }
    if (Test-Path -LiteralPath $marker) { Remove-Item -LiteralPath $marker }
    if (Test-Path -LiteralPath $shortcut) { Remove-Item -LiteralPath $shortcut }
}
Write-Output "$Action Dev only: $shortcut"
