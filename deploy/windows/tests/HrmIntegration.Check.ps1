$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/../HrmIntegration.ps1"
$testState = @{ checks = 0; mode = 'ready'; requests = 0; dockerCalls = 0; dockerExit = 0 }
function Check([bool] $Condition, [string] $Message) {
    if (-not $Condition) { throw $Message }
    $testState.checks++
}
function Reject([scriptblock] $Action, [string] $Message) {
    $rejected = $false
    try { & $Action | Out-Null } catch { $rejected = $true }
    Check $rejected $Message
}
$temp = Join-Path ([IO.Path]::GetTempPath()) ('gosmeet-hrm-check-' + [Guid]::NewGuid().ToString('N'))
$oldLocation = Get-Location
try {
    New-Item $temp -ItemType Directory | Out-Null
    $settingsFile = Join-Path $temp 'protected.json'
    $hrmFile = Join-Path $temp 'hrm.json'
    $g = @{ Enabled = $true; ServiceSecret = 'a' * 64; SessionSecret = 'b' * 64
        PortalOrigin = 'https://hrm.example.test'; CandidatePortalOrigin = 'https://careers.example.test'; MeetingOrigin = 'https://meet.example.test' }
    $settings = @{ ApiOrigin = 'https://api.example.test'; HrmIntegration = $g }
    function SaveSettings { $settings | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $settingsFile }
    function SaveHrm {
        @{ GosMeet = @{ Enabled = $true; RecruitmentEnabled = $true; ApiOrigin = $settings.ApiOrigin
            ServiceSecret = $g.ServiceSecret; PortalOrigin = $g.PortalOrigin
            CandidatePortalOrigin = $g.CandidatePortalOrigin; MeetingOrigin = $g.MeetingOrigin } } |
            ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $hrmFile
    }
    SaveSettings; SaveHrm
    $loaded = Read-HrmIntegrationSettings $settingsFile $hrmFile
    $settingsHash = (Get-FileHash -LiteralPath $settingsFile).Hash
    Check ($loaded.HrmIntegration.ServiceSecret -ceq $g.ServiceSecret) 'Existing service identity must be preserved.'
    Reject { Read-HrmIntegrationSettings (Join-Path $temp 'missing.json') } 'Missing protected file must fail.'
    foreach ($field in @('PortalOrigin', 'CandidatePortalOrigin', 'MeetingOrigin')) {
        $before = $g[$field]
        foreach ($invalid in @('http://hrm.test', 'https://hrm.test/', 'https://hrm.test/path', 'https://user:pass@hrm.test', 'https://hrm.test/#x')) {
            $g[$field] = $invalid; SaveSettings
            Reject { Read-HrmIntegrationSettings $settingsFile } "Invalid $field must fail."
        }
        $g[$field] = $before
    }
    foreach ($invalid in @($false, 'true')) {
        $g.Enabled = $invalid; SaveSettings
        Reject { Read-HrmIntegrationSettings $settingsFile } 'Disabled or wrongly typed integration must fail.'
    }
    $g.Enabled = $true
    $g.SessionSecret = $g.ServiceSecret; SaveSettings
    Reject { Read-HrmIntegrationSettings $settingsFile } 'Shared session/service secrets must fail.'
    $g.SessionSecret = 'short'; SaveSettings
    Reject { Read-HrmIntegrationSettings $settingsFile } 'Short secrets must fail.'
    $g.SessionSecret = 'b' * 64
    $g.ServiceSecret = 'c' * 64; SaveSettings
    Reject { Read-HrmIntegrationSettings $settingsFile $hrmFile } 'Mismatched HRM credential must fail.'
    $g.ServiceSecret = 'a' * 64; SaveSettings
    $loaded = Read-HrmIntegrationSettings $settingsFile $hrmFile
    $environment = Get-HrmComposeEnvironment $loaded
    Check ($environment.GOS_HRM_ENABLED -ceq 'true') 'Enabled flag must be passed to Compose.'
    Check ($environment.GOS_HRM_SERVICE_SECRET -ceq $g.ServiceSecret) 'Service credential must pass unchanged.'
    Check ($environment.GOS_HRM_ADDITIONAL_ORIGINS -ceq ',https://hrm.example.test,https://careers.example.test') 'Exact CORS parents must be passed.'

    # Invoke-WebRequest is a controlled transport here, not a live service.
    $testState.mode = 'ready'; $testState.requests = 0
    function Invoke-WebRequest {
        param($Uri, $Headers, $UseBasicParsing, $MaximumRedirection, $TimeoutSec, $Method, $Body, $ContentType)
        $testState.requests++
        Check ($MaximumRedirection -eq 0) 'Credentials must never follow redirects.'
        if ($Uri.EndsWith('/bootstrap')) {
            return @{ StatusCode = 200; Content = (@{ enabled = ($testState.mode -ne 'disabled'); parentOrigin = $g.PortalOrigin; meetingOrigin = $g.MeetingOrigin } | ConvertTo-Json) }
        }
        $draft = $Body | ConvertFrom-Json
        Check ([DateTimeOffset] $draft.startsAt -lt [DateTimeOffset] '2001-01-01') 'Probe must never schedule a valid meeting.'
        if ($Headers['X-GOS-HRM-Service']) {
            Check ($Headers['X-GOS-HRM-Service'] -ceq $g.ServiceSecret) 'Probe must use the existing protected credential.'
            return @{ StatusCode = $(if ($testState.mode -eq 'denied') { 401 } else { 400 }); Content = '' }
        }
        return @{ StatusCode = $(if ($testState.mode -eq 'unauthenticated-allowed') { 400 } else { 401 }); Content = '' }
    }
    Test-HrmIntegrationConnection $loaded
    Check ($testState.requests -eq 3) 'Ready check needs bootstrap, unauthenticated and authenticated controls.'
    $testState.mode = 'disabled'
    Reject { Test-HrmIntegrationConnection $loaded } 'Healthy but disabled bridge must not pass.'
    $testState.mode = 'denied'
    Reject { Test-HrmIntegrationConnection $loaded } 'Credential rejection must not pass.'
    $testState.mode = 'unauthenticated-allowed'
    Reject { Test-HrmIntegrationConnection $loaded } 'Unauthenticated acceptance must not pass.'
    $testState.mode = 'ready'

    # Exercise the actual launcher against a fake Docker command. No containers start.
    $repo = Join-Path $temp 'repo'
    $windows = Join-Path $repo 'deploy/windows'
    $src = Join-Path $repo 'src'
    New-Item $windows, $src -ItemType Directory -Force | Out-Null
    Copy-Item "$PSScriptRoot/../strive.ps1", "$PSScriptRoot/../HrmIntegration.ps1" $windows
    $envFile = Join-Path $src '.env.production'
    $base = "SITE_HOST=example.test`nFRONTEND_DNS_OR_IP=meet.example.test`nHRM_INTEGRATION_REQUIRED=true`n"
    $base | Set-Content $envFile
    $testState.dockerCalls = 0
    function docker {
        $testState.dockerCalls++
        Check ($env:GOS_HRM_ENABLED -ceq 'true') 'Deploy must load the protected settings.'
        Check ($env:GOS_HRM_SERVICE_SECRET -ceq $g.ServiceSecret) 'Deploy must reuse the configured identity.'
        $global:LASTEXITCODE = $testState.dockerExit
    }
    function git { $global:LASTEXITCODE = 0; return 'synthetic-revision' }
    $launcher = Join-Path $windows 'strive.ps1'
    Reject { & $launcher up } 'Required but unconfigured integration must stop before Docker.'
    Check ($testState.dockerCalls -eq 0) 'Invalid configuration must not touch containers.'
    ($base + "HRM_INTEGRATION_SETTINGS=$settingsFile`nHRM_APPLICATION_SETTINGS=$hrmFile`n") | Set-Content $envFile
    $oldSecret = [Environment]::GetEnvironmentVariable('GOS_HRM_SERVICE_SECRET', 'Process')
    foreach ($command in @('up', 'start', 'restart')) { & $launcher $command }
    Check ($testState.dockerCalls -eq 3) 'Deploy, boot and restart must all load HRM settings.'
    Check ([Environment]::GetEnvironmentVariable('GOS_HRM_SERVICE_SECRET', 'Process') -ceq $oldSecret) 'Process secrets must be restored after deployment.'
    $testState.dockerExit = 1
    Reject { & $launcher up } 'A failed Docker command must fail the deployment.'
    Check ([Environment]::GetEnvironmentVariable('GOS_HRM_SERVICE_SECRET', 'Process') -ceq $oldSecret) 'Docker failure must also restore process secrets.'
    $testState.dockerExit = 0
    $testState.mode = 'disabled'
    # Avoid real retry sleeps while exercising the failure gate.
    function Start-Sleep { param($Seconds) }
    Reject { & $launcher up } 'Launcher must fail when the running bridge remains disabled.'
    Check ([Environment]::GetEnvironmentVariable('GOS_HRM_SERVICE_SECRET', 'Process') -ceq $oldSecret) 'Failed readiness must also restore process secrets.'
    Check ((Get-FileHash -LiteralPath $settingsFile).Hash -ceq $settingsHash) 'Deployment and checks must not rewrite protected settings.'
    Write-Host "PASS: $($testState.checks) protected configuration and deployment checks; no containers or meetings created."
} finally {
    Set-Location $oldLocation
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Recurse -Force }
}
