#Requires -Version 7.0
[CmdletBinding()]
param([switch]$DryRun,[string]$CandidatePath,[switch]$Rollback,[string]$ReportPath)
$ErrorActionPreference='Stop'
Import-Module (Join-Path $PSScriptRoot 'deploy\DevDeploy.psm1') -Force
$context=New-DevDeploymentContext
$result=Invoke-DevDeployment -Context $context -CandidatePath $CandidatePath -DryRun:$DryRun -Rollback:$Rollback -ReportPath $ReportPath
exit $result.ExitCode
