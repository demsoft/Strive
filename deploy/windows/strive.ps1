<#
 Everyday commands for the production stack (Docker Desktop).

   .\strive.ps1 up        build and start (or update after a git pull)
   .\strive.ps1 down      stop
   .\strive.ps1 ps        status
   .\strive.ps1 logs [service]
   .\strive.ps1 restart [service]
#>
param(
   [Parameter(Position = 0)] [ValidateSet('up', 'down', 'ps', 'logs', 'restart', 'start')] [string] $Command = 'ps',
   [Parameter(Position = 1, ValueFromRemainingArguments)] [string[]] $Rest,
   [switch] $RequireHrmIntegration
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot)
$src = Join-Path $repo 'src'
$envFile = Join-Path $src '.env.production'
if (-not (Test-Path $envFile)) { throw "$envFile is missing. Run New-ProductionEnv.ps1 first." }

$vars = @{}; Get-Content $envFile | ForEach-Object { if ($_ -match '^([A-Z0-9_]+)=(.*)$') { $vars[$Matches[1]] = $Matches[2] } }
. "$PSScriptRoot/HrmIntegration.ps1"
$mutating = $Command -in @('up', 'start', 'restart')
$hrm = $null
if ($mutating) {
   $required = $RequireHrmIntegration -or $vars.HRM_INTEGRATION_REQUIRED -eq 'true'
   if ($vars.HRM_INTEGRATION_SETTINGS) {
      $file = $vars.HRM_INTEGRATION_SETTINGS.Trim().Trim('"').Trim("'")
      $hrm = Read-HrmIntegrationSettings $file $vars.HRM_APPLICATION_SETTINGS
      if ([IO.Path]::GetFullPath($file).StartsWith([IO.Path]::GetFullPath($repo) + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
         throw 'Keep protected HRM settings outside the source checkout and Docker build context.'
      }
      if ($hrm.HrmIntegration.MeetingOrigin -cne ('https://' + $vars.FRONTEND_DNS_OR_IP) -or
          $hrm.ApiOrigin -cne ('https://api.' + $vars.SITE_HOST)) {
         throw 'The HRM settings do not match this Windows meeting/API installation.'
      }
   } elseif ($required) {
      throw 'HRM_INTEGRATION_SETTINGS is required. Refusing to deploy an unavailable HRM bridge.'
   }
}

Set-Location $src
if (Get-Command git -ErrorAction SilentlyContinue) {
   $env:GITCOMMIT = (git rev-parse --short HEAD)
   $env:GITREF = (git log -1 --pretty=format:'%D')
   $env:GITTIMESTAMP = (git log -1 --pretty=format:'%ai')
}

$compose = @('compose', '--env-file', '.env.production',
   '-f', 'docker-compose.yml', '-f', 'docker-compose.override.yml', '-f', 'docker-compose.production.yml')
if ($vars.RECORDING_ENABLED -eq 'true') { $compose = @('compose', '--profile', 'recording') + $compose[1..($compose.Length - 1)] }

$environment = @{ GOS_HRM_ENABLED = 'false'; GOS_HRM_SERVICE_SECRET = ''; GOS_HRM_SESSION_SECRET = ''
   GOS_HRM_PORTAL_ORIGIN = ''; GOS_HRM_CANDIDATE_ORIGIN = ''; GOS_HRM_MEETING_ORIGIN = ''; GOS_HRM_ADDITIONAL_ORIGINS = '' }
if ($hrm) { $environment = Get-HrmComposeEnvironment $hrm }
$previous = @{}
try {
   foreach ($key in $environment.Keys) {
      $previous[$key] = [Environment]::GetEnvironmentVariable($key, 'Process')
      [Environment]::SetEnvironmentVariable($key, $environment[$key], 'Process')
   }
   switch ($Command) {
      'up'      { & docker @compose up -d --build --remove-orphans @Rest }
      'start'   { & docker @compose up -d @Rest }   # without building, used at boot
      'down'    { & docker @compose down @Rest }
      'ps'      { & docker @compose ps @Rest }
      'logs'    { & docker @compose logs --tail 200 -f @Rest }
      'restart' { & docker @compose restart @Rest }
   }
   if ($LASTEXITCODE -ne 0) { throw 'Docker Compose failed. Deployment is not confirmed.' }
   if ($hrm) { Test-HrmIntegrationConnection $hrm -Attempts 12 }
} finally {
   foreach ($key in $previous.Keys) {
      if ($null -eq $previous[$key]) { Remove-Item -LiteralPath "Env:$key" -ErrorAction SilentlyContinue }
      else { [Environment]::SetEnvironmentVariable($key, $previous[$key], 'Process') }
   }
}
