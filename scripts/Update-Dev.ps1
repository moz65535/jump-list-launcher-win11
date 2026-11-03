#Requires -Version 5.1
[CmdletBinding()]
param([string]$CandidatePath,[switch]$DryRun,[switch]$Deploy,[string]$ReportPath)
$ErrorActionPreference='Stop'
Import-Module (Join-Path $PSScriptRoot 'deploy\DevDeploy.psm1') -Force
$result=Invoke-DevUpdate -Context (New-DevDeploymentContext) -CandidatePath $CandidatePath -DryRun:$DryRun -Deploy:$Deploy -ReportPath $ReportPath
Write-Host ('DryRun report: '+$result.DryRunReportPath)
if($result.DeployReportPath){Write-Host ('Deploy report: '+$result.DeployReportPath)}
exit $result.ExitCode
