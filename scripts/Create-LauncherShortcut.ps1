param(
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [string]$OutputPath
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (!$OutputPath) { $OutputPath = Join-Path $root "artifacts\shortcuts\Launcher.$Configuration.lnk" }
$OutputPath = [IO.Path]::GetFullPath($OutputPath)
$executable = Join-Path $root "src\Launcher\bin\$Configuration\net10.0-windows\Launcher.exe"
# Read the single authoritative ID definition, rather than duplicating its value.
$source = Get-Content -LiteralPath (Join-Path $root 'src\Launcher\AppIdentity.cs') -Raw
$match = [regex]::Match($source, 'public const string Id = "([^"]+)";')
if (!$match.Success) { throw 'The authoritative AppUserModelID was not found.' }
if (Test-Path -LiteralPath $OutputPath) { throw 'Existing shortcut will not be overwritten.' }
if (!('LauncherShortcut' -as [type])) { Add-Type -Path (Join-Path $PSScriptRoot 'LauncherShortcut.cs') }
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $OutputPath) | Out-Null
[LauncherShortcut]::Create($executable, $OutputPath, $match.Groups[1].Value)
Write-Output "Created and verified: $OutputPath"
Write-Output ("AppUserModelID: " + $match.Groups[1].Value)
# No pinning, unpinning, Explorer data edits, or changes to existing shortcuts.
