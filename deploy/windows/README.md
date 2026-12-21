# Strive on a Windows server (Docker Desktop + IIS)

Production setup for one Windows Server 2022 machine that runs Docker Desktop (WSL2) and IIS (which keeps serving its other
sites). Domain in the examples: `goserp.co.uk`, public IP `173.208.144.83`.

```
browser ──https──► IIS :443 (wildcard certificate) ──► 127.0.0.1:5001-5004 ──► containers
        │                                                  meet → webspa      identity → identity-api
        │                                                  api → strive       sfu → sfu (signaling)
        └──media (UDP, TCP 40000-40003, no proxy)──────► Docker Desktop ──► sfu (mediasoup)
```

| Hostname | What | Goes to |
| --- | --- | --- |
| `meet.goserp.co.uk` | the web app | container `webspa`, 127.0.0.1:5003 |
| `api.goserp.co.uk` | conference API and SignalR | `strive`, 127.0.0.1:5002 |
| `meet.goserp.co.uk/account` | sign in, sign up, Google, accounts (people never see another domain) | `identity-api`, 127.0.0.1:5001 |
| `identity.goserp.co.uk` | hidden fallback address of the same service, not shown to anybody | `identity-api`, 127.0.0.1:5001 |
| `sfu.goserp.co.uk` | media server signaling (websocket) | `sfu`, 127.0.0.1:5004 |

The media does not go through IIS: the media server publishes **UDP and TCP 40000-40003** (one port per worker) on the public
IP. The other services (MongoDB, RabbitMQ) are not published at all.

Not in the first release: **TURN** (coturn behind Docker Desktop does not see the client addresses). People on networks that
block UDP still connect through the TCP media port.

## 1. Before you start

- [ ] DNS: `A` records for `meet`, `api`, `identity` and `sfu` (a wildcard `*.goserp.co.uk` is enough) → `173.208.144.83`.
- [ ] Firewall of the hosting provider (if there is one): inbound **UDP and TCP 40000-40003** to the server. 80/443 are open
      already (IIS).
- [ ] Docker Desktop is installed and **starts without a person logging in** (see "Boot" below).
- [ ] IIS modules (once, they do not change sites that do not use them; the install can restart IIS for a few seconds):
  - URL Rewrite: https://www.iis.net/downloads/microsoft/url-rewrite
  - Application Request Routing 3.0: https://www.iis.net/downloads/microsoft/application-request-routing
- [ ] A Brevo account: an API key (Brevo → SMTP & API → API keys) and the sender you will use (`SMTP_FROM`) validated in Brevo
      (a single sender address, or a verified domain with SPF/DKIM records).
- [ ] Google Cloud console → your OAuth client, add:
  - Authorized JavaScript origin: `https://meet.goserp.co.uk`
  - Authorized redirect URI: `https://meet.goserp.co.uk/account/signin-google` (you can keep the old `https://identity.goserp.co.uk/signin-google` next to it)
  - OAuth consent screen → *Publish app* (status "In production"), otherwise only the listed test users can sign in.

## 2. Install

In PowerShell (run as administrator where noted):

```powershell
git clone https://github.com/demsoft/Strive D:\Deployment\dev\Backend\Strive
cd D:\Deployment\dev\Backend\Strive
git checkout develop
git pull --ff-only

cd deploy\windows
.\New-ProductionEnv.ps1 -Domain goserp.co.uk -PublicIp 173.208.144.83
notepad ..\..\src\.env.production        # fill in GOOGLE_*, BREVO_API_KEY, SMTP_FROM (and RECORDING_* for recording)

.\Setup-Firewall.ps1                     # administrator
.\strive.ps1 up                          # builds the images (10-20 minutes the first time) and starts
.\Setup-Iis.ps1                          # administrator, after the modules are installed
.\Install-StartupTask.ps1                # administrator
```

`src\.env.production` holds all secrets and is ignored by git. Back it up somewhere safe (a password manager): losing it signs
everybody out.

## 3. Check it

1. https://meet.goserp.co.uk/account/.well-known/openid-configuration shows JSON with `"issuer":"https://meet.goserp.co.uk/account"`.
2. https://meet.goserp.co.uk redirects to the sign in page → create an account, or "Continue with Google".
3. Start a conference and join it from a second device on **another network** (a phone on mobile data). Camera and
   microphone must work in both directions.
4. In Chrome open `chrome://webrtc-internals` during the call → the selected candidate pair should be to
   `173.208.144.83:4000x` (udp). `tcp` means UDP is blocked somewhere on the way (provider firewall?).
5. Recording (if `RECORDING_ENABLED=true`): the record button appears for the moderator; stop it and open the recording.

## 4. Everyday

### Existing GOS HRM interview integration

The normal Windows stack previously did not pass `HrmIntegration` to the conference API. A build could therefore
be current and `/health/ready` return 200 while recruitment received a meeting-service 401. Rebuilding that stack
without its protected integration configuration does not fix this.

Keep a protected JSON file **outside the checkout**, for example `D:\GOSMeet-Private\hrm-integration.json`, with:

```json
{
  "ApiOrigin": "https://api.goserp.co.uk",
  "HrmIntegration": {
    "Enabled": true,
    "ServiceSecret": "REUSE THE EXISTING HRM GosMeet.ServiceSecret",
    "SessionSecret": "RESTORE THE EXISTING SEPARATE MEETING SESSION SECRET",
    "PortalOrigin": "https://hrm-next.goserp.co.uk",
    "CandidatePortalOrigin": "https://careers-next.goserp.co.uk",
    "MeetingOrigin": "https://meet.goserp.co.uk"
  }
}
```

The example keys are deliberately unusable. Restore the actual values from the existing protected installation or
backup. Do not generate replacement keys for a routine upgrade: changing the service key changes conference IDs;
changing the session key invalidates active meeting sessions. No HRM `InstanceId` is changed by this launcher.
Restrict the file's NTFS ACL to administrators and the identities that actually deploy/start this stack. Do not paste
the file into logs or run expanded `docker compose config` against real secrets.

Set these entries once in the existing ignored `src\.env.production` (preserve all other settings):

```dotenv
HRM_INTEGRATION_REQUIRED=true
HRM_INTEGRATION_SETTINGS=D:/GOSMeet-Private/hrm-integration.json
HRM_APPLICATION_SETTINGS=D:/GOSHRM/staging/api/appsettings.json
```

The optional `HRM_APPLICATION_SETTINGS` is an existing local HRM settings file used only to compare the service
identity and origins; it is not mounted or modified. Omit it if HRM is on another host and verify that connection
separately. Keep the original production environment file and protected JSON together in the deployment backup.

Before an authorised redeploy, record the running image IDs and back up the existing protected configuration.
Then use the same stack and volumes:

```powershell
.\strive.ps1 up -RequireHrmIntegration
```

The launcher passes only the HRM integration fields and exact parent origins to `strive`/`webspa`; it retains the
existing Mongo, RabbitMQ, identity and media configuration. It rejects missing/invalid protected settings **before**
changing containers. After up/start/restart it requires the HRM bootstrap to be enabled with the configured origins,
unauthenticated provisioning to return 401, and the existing service credential to return 400 for a deliberately
invalid year-2000 request. Neither probe can create a conference or send invitations. Generic service health alone
is insufficient. A failed check reports deployment failure; it does not silently replace keys or alter HRM flags.
`restart` cannot apply changed container environment values: use `up` after any approved configuration repair.

For a healthy server that still reports `enabled:false`, inspect the **conference API** container's
Compose-delivered HRM environment before changing anything. Supply its existing container name/ID and
original protected settings file (paths below are examples):

```powershell
.\Get-HrmRuntimeStatus.ps1 -ContainerId <conference-api-container> `
  -SettingsFile D:/GOSMeet-Private/hrm-integration.json `
  -HrmSettingsFile D:/GOSHRM/staging/api/appsettings.json
```

This read-only command reports missing/mismatched fields as booleans and never prints secrets. It does
not establish effective application readiness: mounted settings/image differences still need operator
inspection, followed by the connection test below. Do not run raw `docker inspect` or `compose config`
into shared support logs because they can print credentials. Preserve original keys/InstanceId; do not
create a new meeting identity to bypass a configuration failure. Recreate with the protected launcher
after an approved environment repair; `restart` alone retains the old environment.

To repeat the read-only connection check without restarting anything:

```powershell
.\Test-HrmIntegration.ps1 -SettingsFile D:/GOSMeet-Private/hrm-integration.json `
  -HrmSettingsFile D:/GOSHRM/staging/api/appsettings.json
```

Finally verify one authorised synthetic recruitment schedule/retry/join through HRM, including the candidate portal.
The negative readiness probe establishes connection/authentication, not Mongo write success or real audio/video.
If acceptance fails, retain logs without applicant details; restore the previous images and the **same** protected
configuration. Never delete volumes. No schema migration is needed for this deployment fix. Each future client must
use its own existing service identity and exact origins; do not copy staging credentials to clients.

Local checks (synthetic settings, no deployed services):

```powershell
powershell -NoProfile -File .\tests\HrmIntegration.Check.ps1
python -m unittest discover -s .\tests -p "test_*.py"
```

```powershell
.\strive.ps1 ps                    # status
.\strive.ps1 logs strive           # logs of a service
.\strive.ps1 restart sfu
git pull; .\strive.ps1 up          # update
```

Backup of the accounts and conferences (MongoDB):

```powershell
docker exec strive-prod-nosqldata-1 mongodump --archive --gzip > D:\Backups\strive-$(Get-Date -f yyyyMMdd).gz
```

### Family Care video consultations

Family Care uses the same connection as HRM with its own key and address, and can only reach meetings it created. HRM
has to be configured first (above); its keys and behaviour do not change. Add to `src\.env.production`:

```dotenv
GOS_FAMILY_CARE_SERVICE_SECRET=<at least 48 random characters, different from every HRM key>
GOS_FAMILY_CARE_PORTAL_ORIGIN=https://<address of Family Care, no path and no final slash>
```

Then run `.\strive.ps1 up -RequireHrmIntegration` as usual. Set the same two values in Family Care as
`Calls:ServiceSecret` and `Calls:PageOrigin`. While either value is missing here the connection stays closed.
Changing the key later makes new rooms for calls that are already booked; removing it closes them.

## A second address for the web app (another brand)

The same installation can answer on more host names, for example `gbedu.goserp.co.uk` next to `meet.goserp.co.uk`: the web
app, the sign in pages (`https://gbedu.goserp.co.uk/account`) and the links all stay on the host the person came from.

1. Make sure the host name points to the server (a wildcard DNS record `*.goserp.co.uk` already does).
2. In `src\.env.production` add the host name (no `https://`, several separated by commas):
   `EXTRA_APP_HOSTS=gbedu.goserp.co.uk,arena.goserp.co.uk`
   (a host starting with `gbedu.` is Gbedu, one starting with `arena.` is Arena, the rest is Strive)
3. Run `.\Setup-Iis.ps1` as administrator (adds the binding and the rules, the wildcard certificate covers it) and then
   `.\strive.ps1 up` (the sign in service and the API learn the new address).
4. For sign in with Google add the redirect address of each host in the Google console, for example
   `https://gbedu.goserp.co.uk/account/signin-google` and `https://arena.goserp.co.uk/account/signin-google`.

The tokens keep the issuer of the main host (`https://meet.goserp.co.uk/account`), so a person is signed in on both
addresses with the same account, but each address has its own sign in session (cookie).

## Boot

Docker Desktop normally starts when a user logs in. On a server that restarts by itself:
- Docker Desktop → Settings → General → *Start Docker Desktop when you sign in*, and let Windows sign that user in
  automatically (Sysinternals *Autologon*), **or** run Docker Engine as a service instead of Docker Desktop.
- `Install-StartupTask.ps1` then waits for the Docker engine and starts the stack; the containers also have
  `restart: unless-stopped`.
- Test it once with a reboot at a quiet moment.

## Things to know

- **Certificate renewal**: IIS holds the wildcard certificate, nothing in Docker needs it. When win-acme renews it, run
  `.\Setup-Iis.ps1` again (it binds the newest certificate) or let win-acme update the bindings of `strive-proxy`.
- **Other IIS sites are not touched.** Everything of Strive is in the one new site `strive-proxy` (bindings for the four
  hostnames only). To remove Strive from IIS delete that site.
- **Ports**: if you change `MEDIASOUP_NUM_WORKERS`, `MEDIASOUP_MAX_PORT` must be `MIN + workers - 1`; update the firewall
  rules (`Setup-Firewall.ps1`). 4 workers are plenty for the number of people one server can carry.
- **Email**: `ACCOUNTS_REQUIRE_EMAIL_CONFIRMATION=false` lets people in without confirming their address. Switch it to `true`
  once the Brevo mails arrive (send yourself a "forgot password" mail to test).
- **Recorder** (optional): needs `RECORDING_*` for Cloudflare R2 (the same values as `src\.env.recording` on the development
  machine: endpoint `https://<account id>.r2.cloudflarestorage.com`) and about 1-2 CPU cores per recording. The recorder's
  browser reaches the public hostnames and the media ports of this same server; if it cannot, `.\strive.ps1 logs recorder` shows it.

## Troubleshooting

| Symptom | Likely cause |
| --- | --- |
| After sign in the browser lands on `identity.…/authentication/callback` (404) | ARR rewrites redirect headers: run `.\Setup-Iis.ps1` again (sets `reverseRewriteHostInResponseHeaders` to False) |
| Page loads, "Authentication failed" | `meet.goserp.co.uk/account/…` does not reach the identity service (run `.\Setup-Iis.ps1` again, it adds that rule), or the Google redirect URI is missing |
| Sign in works, call shows no remote video | media ports blocked (provider or Windows firewall); check `chrome://webrtc-internals` |
| Works on Wi-Fi, not on mobile data | UDP blocked by the mobile network; TCP media port 4000x must be reachable too |
| WebSocket errors on `api.`/`sfu.` | WebSocket feature missing in IIS (`Install-WindowsFeature Web-WebSockets`) or ARR proxy not enabled |
| `502`/`503` from IIS | containers not running: `.\strive.ps1 ps` |
