# Read-only diagnostic. Never writes settings, starts containers or emits secret values.
param(
    [Parameter(Mandatory)] [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9_.-]{0,127}$')] [string] $ContainerId,
    [Parameter(Mandatory)] [string] $SettingsFile,
    [string] $HrmSettingsFile = ''
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/HrmIntegration.ps1"
$expected = Read-HrmIntegrationSettings $SettingsFile $HrmSettingsFile
try {
    $raw = & docker inspect --type container $ContainerId 2>$null
    if ($LASTEXITCODE -ne 0) { throw 'inspect failed' }
    $items = @((($raw -join "`n") | ConvertFrom-Json))
    if ($items.Count -ne 1 -or -not $items[0].Config) { throw 'invalid inspect result' }
    $container = $items[0]
} catch { throw 'Could not inspect the meeting API container. No settings or containers were changed.' }
$values = @{}
foreach ($entry in $container.Config.Env) {
    $separator = $entry.IndexOf('=')
    if ($separator -gt 0) { $values[$entry.Substring(0,$separator)] = $entry.Substring($separator+1) }
}
$g = $expected.HrmIntegration
$checks = [ordered] @{}
$checks.Enabled = $values['HrmIntegration__Enabled'] -ieq 'true'
$checks.ServiceSecretAdequate = ([string] $values['HrmIntegration__ServiceSecret']).Length -ge 48
$checks.ServiceSecretMatches = $values['HrmIntegration__ServiceSecret'] -ceq $g.ServiceSecret
$checks.SessionSecretAdequate = ([string] $values['HrmIntegration__SessionSecret']).Length -ge 48
$checks.SessionSecretMatches = $values['HrmIntegration__SessionSecret'] -ceq $g.SessionSecret
$checks.SeparateSecrets = $checks.ServiceSecretAdequate -and $checks.SessionSecretAdequate -and
    $values['HrmIntegration__ServiceSecret'] -cne $values['HrmIntegration__SessionSecret']
foreach ($name in @('PortalOrigin','CandidatePortalOrigin','MeetingOrigin')) {
    $checks[$name + 'Matches'] = $values['HrmIntegration__' + $name] -ceq $g.$name
}
# Environment inspection is evidence of Compose delivery, not of mounted configuration or
# the running application's effective readiness. Always run Test-HrmIntegration afterwards.
[pscustomobject] @{
    Running = $container.State.Running -eq $true
    EnvironmentChecks = [pscustomobject] $checks
    AllEnvironmentChecksPassed = @($checks.Values | Where-Object { $_ -ne $true }).Count -eq 0
    EffectiveReadinessVerified = $false
    NextCheck = 'Run Test-HrmIntegration.ps1 with the same protected settings. Preserve original keys and InstanceId.'
}
