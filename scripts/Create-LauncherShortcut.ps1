param(
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [ValidateSet('Stable', 'Dev')][string]$LauncherChannel = 'Dev',
    [string]$ExecutablePath,
    [string]$OutputPath
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (!$ExecutablePath) {
    $stem = if ($LauncherChannel -ceq 'Stable') { 'JumpListLauncher' } else { 'JumpListLauncher.Dev' }
    $ExecutablePath = Join-Path $root "artifacts\bin\$LauncherChannel\Launcher\$Configuration\net10.0-windows\$stem.exe"
}
$ExecutablePath = (Resolve-Path -LiteralPath $ExecutablePath).Path
$info = & (Join-Path $PSScriptRoot 'Get-LauncherChannelInfo.ps1') $ExecutablePath
if ($info.Channel -cne $LauncherChannel) { throw 'Executable channel mismatch.' }
if (!$OutputPath) { $OutputPath = Join-Path $root "artifacts\shortcuts\$LauncherChannel\$Configuration\$($info.ShortcutName)" }
$OutputPath = [IO.Path]::GetFullPath($OutputPath)
if ($LauncherChannel -ceq 'Dev') {
    $artifactRoot = [IO.Path]::GetFullPath((Join-Path $root 'artifacts\shortcuts\Dev')) + '\'
    if (!$OutputPath.StartsWith($artifactRoot, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Use Set-DevShell.ps1 for Dev registration outside the artifact directory.'
    }
}
if (Test-Path -LiteralPath $OutputPath) { throw 'Existing shortcut will not be overwritten.' }
if (!('LauncherShortcut' -as [type])) { Add-Type -Path (Join-Path $PSScriptRoot 'LauncherShortcut.cs') }
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $OutputPath) | Out-Null
[LauncherShortcut]::Create($ExecutablePath, $OutputPath, $info.Id)
Write-Output "Created and verified: $OutputPath"
Write-Output ("AppUserModelID: " + $info.Id)
# No pinning, unpinning, Explorer data edits, or changes to existing shortcuts.
