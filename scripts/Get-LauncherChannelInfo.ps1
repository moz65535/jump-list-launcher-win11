param([Parameter(Mandatory)][string]$ExecutablePath)
$ErrorActionPreference = 'Stop'
$start = New-Object Diagnostics.ProcessStartInfo
$start.FileName = (Resolve-Path -LiteralPath $ExecutablePath).Path
$start.Arguments = '--channel-info'
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
$start.RedirectStandardOutput = $true
$p = [Diagnostics.Process]::Start($start)
$read = $p.StandardOutput.ReadToEndAsync()
if (!$p.WaitForExit(10000)) { throw 'Channel query timed out.' }
if ($p.ExitCode -ne 0) { throw 'Channel query failed.' }
$read.Result | ConvertFrom-Json
