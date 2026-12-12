$ErrorActionPreference = 'Stop'
$script = Join-Path (Split-Path $PSScriptRoot) 'Get-HrmRuntimeStatus.ps1'
$temp = Join-Path ([IO.Path]::GetTempPath()) ('gos-meet-runtime-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $temp | Out-Null
$settingsFile = Join-Path $temp 'protected.json'
$service = 's' * 64; $session = 't' * 64
$settings = @{ApiOrigin='https://api.meet.test'; HrmIntegration=@{
    Enabled=$true;ServiceSecret=$service;SessionSecret=$session
    PortalOrigin='https://hrm.test';CandidatePortalOrigin='https://careers.test';MeetingOrigin='https://meet.test'
}}
$settings | ConvertTo-Json | Set-Content $settingsFile
$state = @{entries=@(); fail=$false; calls=0}
function docker {
    $state.calls++
    if (($args -join ' ') -cne 'inspect --type container meeting-api') { throw 'Unexpected Docker mutation or arguments.' }
    $global:LASTEXITCODE = 0
    if ($state.fail) { $global:LASTEXITCODE = 1; return 'private malformed output: ' + $service }
    return (ConvertTo-Json -Depth 5 -InputObject @(@{State=@{Running=$true};Config=@{Env=$state.entries}}))
}
function Check($condition,$message) { if (-not $condition) {throw $message} }
try {
    $result = & $script -ContainerId meeting-api -SettingsFile $settingsFile
    Check (-not $result.AllEnvironmentChecksPassed) 'Missing runtime integration must fail.'
    Check (-not $result.EnvironmentChecks.Enabled) 'Missing enabled flag must be identified.'
    Check (-not $result.EffectiveReadinessVerified) 'Environment is not readiness.'
    $state.entries = @('UNRELATED_KEY=' + $service)
    foreach ($name in $settings.HrmIntegration.Keys) {
        $value = $settings.HrmIntegration[$name]
        if ($value -is [bool]) { $value = $value.ToString().ToLowerInvariant() }
        $state.entries += 'HrmIntegration__' + $name + '=' + $value
    }
    $result = & $script -ContainerId meeting-api -SettingsFile $settingsFile
    Check $result.AllEnvironmentChecksPassed 'Matching protected environment must pass.'
    $text = $result | ConvertTo-Json -Depth 5
    Check (-not $text.Contains($service) -and -not $text.Contains($session)) 'Secrets must not be emitted.'
    $state.entries = $state.entries -replace 'HrmIntegration__Enabled=true','HrmIntegration__Enabled=false'
    $result = & $script -ContainerId meeting-api -SettingsFile $settingsFile
    Check (-not $result.EnvironmentChecks.Enabled -and -not $result.AllEnvironmentChecksPassed) 'Disabled bridge must be identified.'
    $state.fail=$true
    try { & $script -ContainerId meeting-api -SettingsFile $settingsFile; throw 'Expected failure' }
    catch { Check ($_.Exception.Message -eq 'Could not inspect the meeting API container. No settings or containers were changed.') 'Docker failure must be redacted.' }
    Check ($state.calls -eq 4) 'Only four read-only Docker inspections are expected.'
    Write-Output 'PASS: missing, matching, disabled and failed inspections; redaction and read-only controls.'
} finally { Remove-Item -LiteralPath $temp -Force -Recurse }
