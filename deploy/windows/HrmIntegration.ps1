# Shared by the existing Windows launcher and its read-only connection check.
function Assert-HrmOrigin([string] $Value, [string] $Name) {
    $uri = $null
    if (-not [Uri]::TryCreate($Value, [UriKind]::Absolute, [ref] $uri) -or
        $uri.Scheme -cne 'https' -or $uri.UserInfo -or $uri.Query -or $uri.Fragment -or
        $uri.GetLeftPart([UriPartial]::Authority) -cne $Value) {
        throw "Invalid $Name. Use an exact HTTPS origin without a path or trailing slash."
    }
}

function Read-HrmIntegrationSettings([string] $Path, [string] $HrmSettingsFile = '') {
    if (-not [IO.Path]::IsPathRooted($Path) -or -not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw 'The protected HRM integration settings file is missing. No containers were changed.'
    }
    try { $settings = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json }
    catch { throw 'The protected HRM integration settings file is not valid JSON.' }
    $g = $settings.HrmIntegration
    if ($g.Enabled -isnot [bool] -or -not $g.Enabled -or
        $g.ServiceSecret -isnot [string] -or $g.ServiceSecret.Length -lt 48 -or
        $g.SessionSecret -isnot [string] -or $g.SessionSecret.Length -lt 48 -or
        $g.ServiceSecret -ceq $g.SessionSecret -or
        $g.ServiceSecret -match '[\x00-\x1f\x7f]' -or $g.SessionSecret -match '[\x00-\x1f\x7f]') {
        throw 'HRM integration must be enabled with separate existing service and session secrets of at least 48 characters.'
    }
    foreach ($name in @('PortalOrigin', 'CandidatePortalOrigin', 'MeetingOrigin')) { Assert-HrmOrigin $g.$name $name }
    Assert-HrmOrigin $settings.ApiOrigin 'ApiOrigin'
    if ($HrmSettingsFile) {
        try { $hrm = (Get-Content -LiteralPath $HrmSettingsFile -Raw | ConvertFrom-Json).GosMeet }
        catch { throw 'The HRM application settings could not be read for comparison.' }
        if ($hrm.Enabled -ne $true -or $hrm.RecruitmentEnabled -ne $true -or
            $hrm.ServiceSecret -cne $g.ServiceSecret -or $hrm.ApiOrigin -cne $settings.ApiOrigin -or
            $hrm.PortalOrigin -cne $g.PortalOrigin -or $hrm.CandidatePortalOrigin -cne $g.CandidatePortalOrigin -or
            $hrm.MeetingOrigin -cne $g.MeetingOrigin) {
            throw 'The protected meeting configuration does not match the existing HRM interview connection. No keys were changed.'
        }
    }
    return $settings
}

function Get-HrmComposeEnvironment($Settings) {
    $g = $Settings.HrmIntegration
    return @{
        GOS_HRM_ENABLED = 'true'
        GOS_HRM_SERVICE_SECRET = $g.ServiceSecret
        GOS_HRM_SESSION_SECRET = $g.SessionSecret
        GOS_HRM_PORTAL_ORIGIN = $g.PortalOrigin
        GOS_HRM_CANDIDATE_ORIGIN = $g.CandidatePortalOrigin
        GOS_HRM_MEETING_ORIGIN = $g.MeetingOrigin
        GOS_HRM_ADDITIONAL_ORIGINS = ',' + $g.PortalOrigin + ',' + $g.CandidatePortalOrigin
    }
}

function Get-HrmHttpStatus([string] $Uri, [hashtable] $Headers = @{}, [string] $Body = '') {
    $arguments = @{ Uri = $Uri; Headers = $Headers; UseBasicParsing = $true; MaximumRedirection = 0; TimeoutSec = 10 }
    if ($Body) { $arguments.Method = 'Post'; $arguments.Body = $Body; $arguments.ContentType = 'application/json' }
    try {
        $response = Invoke-WebRequest @arguments
        return @{ Status = [int] $response.StatusCode; Content = $response.Content }
    } catch {
        # HTTP errors are expected by the invalid-date probe. Never print raw responses or headers.
        if ($_.Exception.Response -and $_.Exception.Response.StatusCode) {
            return @{ Status = [int] $_.Exception.Response.StatusCode; Content = '' }
        }
        throw 'The meeting API could not be reached. Check DNS, TLS and the reverse proxy.'
    }
}

function Test-HrmIntegrationConnection($Settings, [int] $Attempts = 1) {
    $lastFailure = 'GOS Meet HRM readiness was not confirmed.'
    for ($attempt = 1; $attempt -le $Attempts; $attempt++) {
        try {
            $bootstrap = Get-HrmHttpStatus ($Settings.ApiOrigin + '/v1/hrm/meetings/bootstrap')
            if ($bootstrap.Status -ne 200) { throw 'GOS Meet HRM bootstrap is unavailable.' }
            try { $state = $bootstrap.Content | ConvertFrom-Json }
            catch { throw 'GOS Meet HRM bootstrap returned an invalid response.' }
            if ($state.enabled -ne $true -or $state.parentOrigin -cne $Settings.HrmIntegration.PortalOrigin -or
                $state.meetingOrigin -cne $Settings.HrmIntegration.MeetingOrigin) {
                throw 'GOS Meet is healthy but its HRM bridge is disabled or its origins do not match.'
            }
            # The actual controller rejects these dates before any conference lookup/write.
            # A valid model is intentional: automatic model validation must not mask a 401.
            $body = @{
                organization = 'hrm-deployment-diagnostic'; externalId = 'hrm-deployment-diagnostic'
                organizer = 'diagnostic'; title = 'Invalid past date diagnostic'
                startsAt = '2000-01-01T00:00:00Z'; endsAt = '2000-01-01T01:00:00Z'
                participants = @('diagnostic')
            } | ConvertTo-Json -Compress
            $unauthenticated = Get-HrmHttpStatus ($Settings.ApiOrigin + '/v1/hrm/meetings') @{} $body
            if ($unauthenticated.Status -ne 401) { throw 'GOS Meet did not enforce HRM service authentication.' }
            $probe = Get-HrmHttpStatus ($Settings.ApiOrigin + '/v1/hrm/meetings') @{ 'X-GOS-HRM-Service' = $Settings.HrmIntegration.ServiceSecret } $body
            if ($probe.Status -ne 400) { throw "GOS Meet did not accept the configured HRM service identity (HTTP $($probe.Status))." }
            Write-Host 'GOS Meet HRM bridge and service authentication verified; no meeting was created.'
            return
        } catch { $lastFailure = $_.Exception.Message }
        if ($attempt -lt $Attempts) { Start-Sleep -Seconds 5 }
    }
    throw $lastFailure
}
