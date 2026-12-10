# Read-only: verifies matching protected settings, readiness and service authentication.
param(
    [Parameter(Mandatory)] [string] $SettingsFile,
    [string] $HrmSettingsFile = ''
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/HrmIntegration.ps1"
$settings = Read-HrmIntegrationSettings $SettingsFile $HrmSettingsFile
Test-HrmIntegrationConnection $settings
