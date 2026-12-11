# Developer guide

This guide covers development and maintenance of yeti-time-stamping. For installation,
certificate provisioning, configuration tables and production operations, use the
[README](README.md). For file responsibilities and runtime flows, use the
[code map](code-map.md). Record notable changes in the [changelog](changelog.md).

## Prerequisites

- Windows for production signing, Windows certificate-store integration and
  service installation. Linux can run the cross-platform protocol tests but is
  not a supported production signing platform.
- A .NET 10 SDK compatible with [global.json](global.json). Preview SDKs are
  disabled; roll-forward within .NET 10 feature bands is allowed.
- Git: local builds use the current branch to derive the product version.
- PowerShell 7 (`pwsh`) for installer tests. On Windows the suite also invokes
  Windows PowerShell 5.1 (`powershell`); keep installer changes compatible with
  both.
- OpenSSL 3 for independent RFC-3161 interoperability tests. On Windows the test
  harness first checks the Git for Windows installation under
  `%ProgramFiles%\Git\usr\bin\openssl.exe`, then uses `openssl` from `PATH`.
- Optionally, SignTool from the Windows SDK for manual Authenticode timestamp
  checks described in the README.

No Azure subscription, Entra registration or cloud credentials are required.

## Build and test

Run commands in PowerShell from the repository root:

```powershell
Set-Location C:\Repos\yeti-time-stamping
dotnet restore yeti-time-stamping.sln
dotnet build yeti-time-stamping.sln --configuration Release --no-restore
dotnet test yeti-time-stamping.sln --configuration Release --no-build --no-restore
```

For a normal build-and-test iteration after restore:

```powershell
dotnet test yeti-time-stamping.sln --configuration Release --no-restore
```

Nullable reference types and implicit usings are enabled in each project.
[Directory.Build.props](Directory.Build.props) treats warnings as errors and
enables NuGet auditing for direct and transitive dependencies. Do not suppress
compiler or security warnings just to make a build pass.

If a user-local SDK installation is not on `PATH`, the existing local installation
can be invoked explicitly, for example:

```powershell
$dotnet = "$env:LOCALAPPDATA\yeti-time-stamping\dotnet\dotnet.exe"
& $dotnet test yeti-time-stamping.sln --configuration Release
```

This path is an example of a local installation, not an SDK installed by the
repository.

## Run locally

### Server

Edit the server's [appsettings.json](src/Yeti.TimeStamping.Server/appsettings.json)
before starting it. The TSA thumbprint is empty and the store is `LocalMachine\My`:
use your own test certificate and an appropriate operator-controlled policy OID.

```powershell
dotnet run --project src\Yeti.TimeStamping.Server --configuration Release --no-build --launch-profile https
```

The template listener accepts all available IPv4/IPv6 addresses on port 7102.
Restrict `WebServer.ListenAddress` to `127.0.0.1` for local-only development.
HTTPS requires a suitable
certificate with an accessible private key in `LocalMachine\My`. The .NET
development certificate is not selected automatically.

For an explicit local HTTP test, edit these values in the existing `WebServer`
object, leaving the other configuration sections intact:

```json
{
  "Protocol": "http",
  "Port": 5167,
  "ListenAddress": "127.0.0.1",
  "CertificateThumbprint": ""
}
```

Then start the server with the `http` launch profile and use
`http://localhost:5167/`. Profile names and `applicationUrl` values do not override
the JSON listener settings. Never expose this HTTP test listener publicly.

The public page and protocol rejection responses can be inspected without a
working TSA signing setup; successful issuance requires the signing certificate,
policy and a valid host-clock attestation. `/health/live` proves process liveness,
not signing readiness. There are no `/Admin`, `/login` or `/denied` routes.

### Clock monitor

1. Select trusted NTP/NTS sources in the monitor's
   [appsettings.json](src/Yeti.TimeStamping.ClockMonitor/appsettings.json).
2. Create a dedicated local attestation directory and restrict its permissions.
   The monitor does not create it automatically. For development, use a separate
   path such as `C:\ProgramData\yeti-time-stamping-Development`; do not share a production
   attestation file.
3. Set `ClockMonitor.AttestationPath` and `Timestamping.ClockAttestationPath` to
   the same absolute file path. Grant the monitor write access and the server
   read access.
4. Align the limits as explained in the
   [clock-monitor configuration](README.md#clock-monitor-konfigurieren). For
   multiple parallel sources, the server's maximum attestation age must cover at
   least `IntervalSeconds + 2 * TimeoutSeconds`; a single source needs
   `IntervalSeconds + TimeoutSeconds`. The default pause is 60 seconds
   (configurable from 5 to 1800); the default server maximum age is 90 seconds.
   Existing installed values are preserved on updates.
5. Run the monitor in a second terminal:

```powershell
dotnet run --project src\Yeti.TimeStamping.ClockMonitor --configuration Release
```

This builds the worker and copies its source JSON into the output directory.
Without an installed configuration locator, console development loads the server's
content-root JSON and the monitor's executable-directory JSON.
After changing source JSON, build again before using
`--no-build`. Restart either process after changing its effective configuration.

The monitor measures the host clock; it does not set the clock or configure
W32Time. Do not replace real measurements with a timer-generated attestation.
Only one monitor may own an attestation path; do not delete its `.lock` file
while it is running.

### Diagnosing clock measurement failures

New installations run `Yeti.TimeStamping.ClockMonitor.exe --check-sources`
against the installed configuration before starting the services. This diagnostic
mode validates NTP replies and authenticated NTS exchanges without enforcing
measurement limits, reports results as JSON and never writes an attestation or
starts a service. Network timeouts and NTS certificate/authentication checks remain
enabled. Sources that fail or exceed runtime limits produce installer warnings;
both services remain installed, while issuance remains blocked until normal
monitor checks succeed. Update/rollback startup still requires a fresh attestation
within 60 seconds.

Inspect the monitor's configured file log (by default
`%ProgramData%\yeti-time-stamping\Logs\ClockMonitor\clock-monitor.log`) or its
Application events. Rejected measurements report the signed host offset,
round trip, root distance and `absolute offset + root distance`, together with
the configured limits in milliseconds. Responses rejected here prove that the
source answered; they are not DNS or UDP timeouts. Do not relax the limits
without investigating host synchronization and network latency.

On the affected Windows host, inspect the existing time configuration and sample
the selected source without changing domain time policy:

```powershell
w32tm /query /status
w32tm /query /source
w32tm /stripchart /computer:ptbtime1.ptb.de /dataonly /samples:5
```

`w32tm /stripchart` measures an offset but does not reproduce the monitor's full
uncertainty validation. The monitor never synchronizes the host clock.
NTS source entries require actual NTS-KE endpoints; an NTP hostname alone does
not imply NTS support.

A failed new installation retains program, configuration, data and log files
after rolling back service registrations. A new attempt rejects those existing
target directories before starting the monitor; changed source answers in that
attempt do not produce new measurements. Compare log timestamps before drawing
conclusions. Preserve the logs, check any reported rollback failures, then
explicitly clean up the failed installation using the documented
[uninstall procedure](README.md#uninstall), or choose new non-overlapping
installation and data directories.

## Configuration contract

Both entry points deliberately clear the default application configuration
providers and require one `appsettings.json`, with reload disabled:

- Installed services and console/diagnostic runs of installed binaries use
  [ServiceConfiguration](src/Yeti.TimeStamping.Logging/ServiceConfiguration.cs).
  It reads the protected `configuration-directory.txt` in the common installation
  root and selects `<configuration-directory>\<component>\appsettings.json`.
  The default directory is `%ProgramData%\yeti-time-stamping\Config`; the locator
  preserves custom `-DataDirectory` installations without environment overrides.
- Without a locator, Windows services fail explicitly. Console development falls
  back only when the locator is absent: the server uses its content root and
  the monitor uses `AppContext.BaseDirectory`. Invalid/unreadable locators and
  missing installed JSON never fall back to package defaults.
- Program/content roots still contain binaries and web assets, not active installed
  JSON. Package/source JSON files are templates; the installer does not leave
  duplicate templates beside installed executables.
- The configuration root and each component directory have protected ACLs.
  SYSTEM/administrators retain FullControl. Both service SIDs can traverse the root,
  but each component directory grants only its own service SID ReadAndExecute.
  No service inherits the monitor's writable attestation-directory rights there.
- Environment variables, command-line values, User Secrets and
  `appsettings.*.json` do not override application values. The existing
  [appsettings.Development.json](src/Yeti.TimeStamping.Server/appsettings.Development.json)
  is not loaded by the current entry point.
- Host environment selection, such as `ASPNETCORE_ENVIRONMENT`, remains a host
  concern; it is not an application-settings override.

When adding an option, keep the option class, validation, JSON template, relevant
installer handling, focused tests and README configuration reference consistent.
Consider upgrades explicitly: the installer update path preserves existing JSON
files rather than merging new defaults. Document required migrations in the
changelog; do not silently change a configuration contract.

## Service logging

Both entry points use [ServiceLogging](src/Yeti.TimeStamping.Logging/ServiceLogging.cs).
It configures the Windows Application provider with the service name and
Information-through-Critical filtering only when running as a Windows service.
Framework (`Microsoft.*`/`System.*`) Information messages are excluded from
Windows events for both services; their warnings/errors remain enabled.
The file provider receives Debug-through-Critical, independently of the global
Information default and ASP.NET Core category filtering. Existing console logging
is retained. See [Logging](README.md#logging) for paths and operator configuration.
The [compact event provider](src/Yeti.TimeStamping.Logging/CompactEventLogLoggerProvider.cs)
replaces the framework Windows event provider while preserving the `EventLog`
configuration alias, service source, numeric event IDs and severity. It writes
only the formatted message and exception, without category/event-ID headers or
HTTP tracing scopes. Oversized Windows messages are split without breaking UTF-16
surrogate pairs; event-write failures propagate.

Application-generated events have stable named IDs in
[ClockMonitorEventIds](src/Yeti.TimeStamping.ClockMonitor/ClockMonitorEventIds.cs)
and [ServerEventIds](src/Yeti.TimeStamping.Server/ServerEventIds.cs).
The monitor logs availability, source failures/recovery and 100-ms threshold
crossings only on transitions. Every successful measurement still writes a real
attestation. Repeated failures remain visible at Debug and still invalidate the
attestation on every attempt. Recovery resets event suppression; restarts reset
all in-memory state. Do not suppress failed checks or retain an old attestation
merely to reduce log volume.

Debug-only event IDs are `1002` (measurement started), `1004` (accepted
measurement values), `1201` (attestation invalidated), `1300` (source measurement)
and `2002` (selected TLS certificate). Repeated `1200` (clock unavailable) and
`1301` (source failed) entries also use Debug while the fault persists.
The [operator reference](README.md#logging) lists Windows event IDs.
Server event `2100` is emitted inside `TimestampAuthority.RespondAsync` only after
successfully signing, validating and encoding a response; rejections and signing
failures never emit it. It includes the validated hash algorithm, full message
imprint in uppercase hexadecimal and the exact millisecond-normalized UTC time
encoded in `TSTInfo`, not a second clock reading. RFC 3161 provides no filename.
For Authenticode, the imprint hashes the signature value, not the complete file.
It records timestamp issuance, not receipt by the client or client-side file signing.
Server start/stop events use application lifetime callbacks, avoiding duplicate
framework Information events with ID zero.

[RollingFileLoggerProvider](src/Yeti.TimeStamping.Logging/RollingFileLoggerProvider.cs)
owns one read/write stream per service, excludes other writers using Windows
file-sharing rules and serializes
formatting writes/rotation. Entries use UTF-8 without a BOM and are flushed after
each write. A complete copy to `.save` must succeed before the current file is
truncated. Size checks use encoded bytes, not character counts; oversized entries
are split at UTF-8 boundaries. Pre-existing oversized files are archived at
startup before new writes. File-open, write and rotation failures propagate;
late messages after provider disposal are ignored like normal host-shutdown logging.
Readers must share write access while the service is running, for example
PowerShell `Get-Content -Wait`.

The installer validates dedicated, separate local log directories outside the
program/package trees and not equal to or above the attestation directory.
Each log directory grants Modify to its own service SID only, plus SYSTEM/Admin
management rights. Newly created intermediate directories grant both services
read/traverse access; existing ancestor ACLs and attestation ACLs are unchanged.
Manual path changes require equivalent directory provisioning.

Console development also enables files. Use separate writable development paths
in both JSON files instead of production ProgramData logs. HTTP test factories
use unique temporary directories, remove them after host shutdown, and never write
real Windows events. Event-log filter tests intercept the provider before any OS write.

## Public status page

The anonymous home page shows Yeti branding, the loaded server assembly's product version, process-local counters and public TSA certificate facts:
subject, issuer, serial number, SHA-1 thumbprint, SHA-256 fingerprint, UTC validity and RSA key size.
It does not reveal the private key's storage/protection details.
The configured policy OID is displayed without making an unverified compliance claim.
`WebServer.PageTitle` supplies the HTML-encoded heading and browser title.
The certificate section offers the public TSA certificate at `/tsa-certificate.cer` (DER) and
`/tsa-certificate.pem` as downloads. Both are served from `ITimestampSigner.GetCertificateAsync`, so they always
match the certificate in use; only the public certificate (no key material, no chain) is exported, and an
unavailable certificate yields HTTP 503.
`WebServer.BackgroundColor` (hex only, so it is safe to emit as CSS) is served through the
generated `/theme.css`, which also selects a light or dark text palette by luminance; this
keeps the CSP free of inline styles. `WebServer.BackgroundImagePath` and
`WebServer.HeaderLogoPath` optionally select existing absolute local images.
Only those files are served, at `/background-image` and `/header-logo`, never their directory
or a client-selected path. The UTC/local clock panel is driven by `wwwroot/clock.js` and the
section-menu highlighting by `wwwroot/nav.js`
(`script-src 'self'`; no inline scripts). The "Reference time sources" list is read
best-effort from the optional `Sources`/`MinimumSources` fields of the clock attestation
(`AttestedClock.TryReadSourcesAsync`), so it always reflects the running monitor's configuration. The same data,
including per-source offsets, is served as JSON at `/clock-status` (CSP `connect-src 'self'`) and polled every 10 s by
`wwwroot/offset.js`, which renders the "Reference offset" block below the clock using `textContent` only.
Image origins remain self-only. Keep custom
images in the protected server configuration directory so program updates leave them intact.

The highest-priority accepted `Accept-Language` selects German for `de` and German regional variants; otherwise English, including absent/invalid headers.
Quality weights are honored and `q=0` is ignored.
Cookies and query parameters do not override language.
Labels/example placeholders are localized; certificate data, OID, UTC format and version are unchanged.

## Tests and platform boundaries

The [test project](tests/Yeti.TimeStamping.Tests/Yeti.TimeStamping.Tests.csproj) uses xUnit,
ASP.NET Core's `WebApplicationFactory` and local test doubles. See the
[test map](code-map.md#tests) for the corresponding files.

- Protocol tests verify generated CMS/RFC-3161 data with .NET and OpenSSL,
  including all supported hashes, nonce handling, `certReq`, exact DER time
  encoding, rejection bits and tampered data.
- HTTP tests replace the signer and clock through dependency injection.
  Their test-only client-IP header is not a production forwarded-header feature.
- Logging tests exercise provider filtering, exact byte limits, overwritten
  backups, oversized UTF-8 entries, concurrent writes and visible I/O failures.
- Clock tests use controlled time providers and local network peers. Keep
  timeout, clock-jump, quorum ambiguity and attestation invalidation cases
  deterministic; do not depend on public time servers for regression tests.
- NTS tests cover packet authentication, key exchange, cookies, replay rejection
  and cryptographic vectors. Include NTS-KE replies without a negotiated server
  name: their fallback TCP peer can be IPv4-mapped IPv6. Normalize mapped IPv4
  before choosing the UDP socket family, without changing native IPv6 or the
  authenticated-response endpoint check.
- Windows-only tests exercise actual certificate-store signing. Use isolated
  test stores and keys and preserve cleanup. Windows HTTPS integration tests use
  uniquely named CNG keys and delete them after host shutdown; retain that key
  lifecycle.
- Installer tests are launched through both supported PowerShell hosts on
  Windows. The companion script uses its own assertions, not Pester. It can also
  be run directly. It mocks service/firewall/event-source changes, exercises
  description/firewall rollback and uninstall path guards/confirmation/WhatIf,
  and verifies key-file retention and removal of only server-SID grants:

```powershell
pwsh -NoProfile -NonInteractive -File .\tests\Yeti.TimeStamping.Tests\Install-YetiTsa.Tests.ps1
```

Installer help and prompts are English. TSA selection first checks the certificate
profile, then uses a machine-context `X509Chain` with timestamping application
policy, no ignored errors, online revocation excluding the root and a five-second
URL retrieval timeout per request. Untrusted candidates are warned about and
excluded before expiry ordering selects the winner; explicit thumbprints do not
bypass trust. TLS selection remains separate and its local startup probe pins
the selected certificate rather than proving client trust.
Interactive certificate prompts retry invalid or empty input with a warning.
TLS list selection accepts only a displayed number, or `Q` to cancel; certificate
confirmation accepts `Y`/`Yes` or `N`/`No`, ignoring case and surrounding whitespace.
Invalid input never silently selects a certificate. Noninteractive selection and
explicit-thumbprint validation remain unchanged.
The installer parameter `-TsaCertificateThumbprint` selects the signing certificate;
`-CertificateThumbprint` and `-Thumbprint` remain compatibility aliases. The JSON
setting remains `Timestamping:CertificateThumbprint`, separate from
`WebServer:CertificateThumbprint` for TLS.
Regression fixtures mock successful trust decisions without installing test roots;
the real chain helper must reject a generated untrusted self-signed TSA certificate.
Private-key ACL discovery distinguishes the key's storage provider from its .NET
wrapper: `GetRSAPrivateKey` can return `RSACng` for a legacy Microsoft software CSP,
including RSA SChannel. The installer reads that existing CSP container's metadata
to locate `Crypto\RSA\MachineKeys`, rather than treating it as a CNG `Crypto\Keys`
file. Machine scope remains mandatory and hardware/provider restrictions remain.
The regression uses an isolated named user CSP key, verifies the adapter resolves
its real container and still rejects it for service use, then deletes the test key.

Run the smallest relevant test selection during implementation, for example:

```powershell
dotnet test tests\Yeti.TimeStamping.Tests\Yeti.TimeStamping.Tests.csproj --configuration Release --no-restore --filter "FullyQualifiedName~TimestampAuthorityTests|FullyQualifiedName~OpenSslInteroperabilityTests"
```

Before release, run the solution suite on Windows and Linux as CI does. Automated
tests do not replace verification of target-host service permissions, certificate
providers, trust chains, firewall rules and genuine time sources.

## Implementation rules to preserve

- Fail closed: no issuance without the configured certificate, policy and current
  acceptable attestation. A liveness response must not be presented as readiness.
- Keep TSA and TLS certificate identities separate. Signing stays with the
  Windows key provider; do not add PFX exports or register the test signer in
  production.
- Preserve strict request decoding, supported SHA-256/384/512 imprints, RSA
  PKCS#1 v1.5/SHA-256 signatures and `SigningCertificateV2`. Verify signatures
  locally before returning tokens.
- Preserve the distinction between an HTTP transport failure and an RFC-3161
  rejection: an HTTP 200 timestamp reply may contain a rejection without a token.
- Use UTC for issued time and attestation timestamps, and monotonic elapsed time
  for cooldowns and clock-jump detection. Serial numbers are random, not a
  globally ordered persistent sequence.
- Publish attestations atomically in the same directory. Failures must invalidate
  old attestations and be logged; inability to invalidate is fatal to the monitor.
- Do not silently downgrade an NTS source to NTP. A default mixed quorum may be
  satisfied entirely by configured NTP sources unless `MinimumNtsSources`
  explicitly requires authenticated sources.
- Keep the service-SID boundary: only the monitor writes attestation data, and
  only the server receives private-key access. Avoid broad LocalService grants.
- Client identity is the direct peer IP, not arbitrary forwarded headers. Keep
  bans, global rate limiting and per-IP cooldowns distinct.
- Do not log complete request bodies, filenames, nonces, tokens or private key
  data. Successful issuance deliberately logs the validated message imprint,
  algorithm and signed TSA time in event `2100` and the file log; keep the public
  privacy notices consistent with this behavior. Surface operational failures
  through the existing structured logging paths.

### Public-page changes

Update the Razor page and both [English](src/Yeti.TimeStamping.Server/Resources/Pages/Index.resx)
and [German](src/Yeti.TimeStamping.Server/Resources/Pages/Index.de.resx) resources
together. `Accept-Language` selects German only when the highest-priority accepted
language is `de` or a German regional variant; otherwise English is used.
Preserve quality-value handling and the tests for missing or invalid headers.
Query parameters and cookies must not override this rule.

Keep certificate facts, policy OID, UTC formatting and assembly-derived product
version unchanged by localization. Do not expose private-key storage or protection
details on the public page. Static assets must remain compatible with the
content-security policy configured in the server entry point.

## Update

The README header badge shows the **version format**, not a published release:
`<major>.<yyyyMMdd><counter>`; the shared major is currently `1`, counters are independent for each component and reset daily in UTC (`01`-`99`).
Non-`main` branches append a branch suffix. This is not Semantic Versioning.
See [changelog](changelog.md) for changes and [Versioning and CI](#versioning-and-ci) for build/release details.

> [!CAUTION]
> Automatic updates support only `Yeti.TimeStamping.Server` and `Yeti.TimeStamping.ClockMonitor`.
> Legacy `TimeStamping.Server` / `TimeStamping.ClockMonitor` services are rejected before changes.
> Plan a fresh installation with new service-SID permissions; do not delete certificates or private keys.

1. Review release notes and prepare required configuration migrations; updates do not merge new JSON defaults.
   The installed TSA certificate must now pass machine-chain and revocation checks
   during installer preflight. Prepare verified machine CA trust and CRL/OCSP
   connectivity before updating; no configuration flag bypasses this check.
   For legacy installations, back up configuration, retire/remove old services, prepare new file/key permissions and deliberately remove obsolete SID grants.
   JSON section names such as `Timestamping` and `ClockMonitor` remain unchanged.
2. Extract the new package **outside both the installation and data directories**.
3. Run its installer as administrator:

   ```powershell
   C:\Packages\yeti-time-stamping\Install-YetiTsa.ps1 -WhatIf -NonInteractive
   C:\Packages\yeti-time-stamping\Install-YetiTsa.ps1 -NonInteractive
   ```

4. Verify real client requests and review logs. Archive/remove backups manually only after acceptance.

When both services exist, the installer automatically discovers their common installation path, including custom paths.
An explicit `-InstallDirectory` must match.
Partial installations or unsupported accounts/states/paths fail without changes.
Configuration-changing parameters such as `-PolicyOid`, `-Port` and `-DataDirectory` are rejected during updates; no new policy OID is required.

Both `appsettings.json` files remain **byte-for-byte unchanged**, as do data location, service registrations/accounts and private-key ACLs.
An existing executable-directory configuration is copied once to `<data>\Config`,
and its protected locator is created before starting the new programs.
If that target already exists, preflight refuses migration rather than overwrite it.
Already relocated configurations are never replaced with package defaults.
Failed migration restores the original programs/configuration and removes only
its newly created locator/configuration files; existing relocated JSON is untouched.
Uninstall discovers relocated configurations through the locator, including custom
paths and leftover installations with no registered services.
Service descriptions and the managed Windows Firewall rule are reconciled after
successful startup verification. The inbound allow rule is restricted to the TSA
executable/service and configured TCP port, on all profiles; updates reset its
profile to all but preserve other existing restrictions such as remote addresses.
Domain policy can override local rules. If reconciliation fails, its changes are
rolled back before program/service-state rollback.
The installer stages new programs before stopping server then monitor, backs up old directories as `Backup-<UTC-time>-<ID>`, and fully replaces both program directories.
Before restarting, it provisions log directories/ACLs from the preserved JSON.
Configurations without `Logging.File.Path` use the standard ProgramData paths,
including older installations with a custom attestation directory. Add explicit
paths to the deployed JSON before updating if different locations are required.
New `AllowedHosts`, listener and certificate defaults are not merged into existing
installations. Log directories created during an unsuccessful update remain for
diagnosis; program rollback does not remove them.
It starts monitor then server and requires a **new** valid attestation and a local listener/TSA-access check.
Previously stopped services are temporarily started for verification and stopped again afterward; expect downtime.
The local HTTPS check pins the selected certificate; it does not replace a client's DNS/trust-chain validation.

On failure, the installer restores previous programs/service states and reports rollback failures.
Backups and possibly failed programs remain for diagnosis/manual recovery.
There is no automatic backup cleanup during updates.

### Uninstall

Run the installer as administrator with `-Uninstall -WhatIf` to inspect paths,
then `-Uninstall` and type `YES` to delete, or use `-Uninstall -NonInteractive`.
No package/runtime, policy OID, certificate validity/trust or network access is
required. Installed JSON is required to discover the shared data path, separate
log directories and certificate thumbprints. Uninstall accepts a remaining single
service; with no services, an explicit `-InstallDirectory` is required. Other
installation settings are rejected, preventing accidental path overrides.

Uninstall stops server then monitor, removes the managed firewall rule and
explicit server-SID key grants, removes the two event sources, deletes services
in dependency order and waits for their registrations to disappear. Service
controller handles are disposed after stopping. If deletion is pending, close
`services.msc` and retry; errors remain terminating and no success is reported.
The SID is derived from the Windows service-name hash so grants can also be
removed after a service has already been deleted.

It deletes dedicated log/data directories and finally the installation directory,
including configuration and all `Backup-*` contents. Before deletion it rejects
protected system/user roots, repositories, junctions and symlinks. Certificates,
private keys, unrelated key ACL entries, the source package and existing
Application event log entries are retained. Missing certificates/linked keys
produce a warning about grants that cannot be cleaned automatically. Expired
certificates remain usable for locating key files without chain checks.
Uninstall is destructive, not transactional: review remaining paths on failure;
retry requires the original configuration to still be available.

## Versioning and CI

Product versions use `<major>.<yyyyMMdd><counter>`, for example `1.2026120601`.
This is date-based versioning, not SemVer.

- `VersionMajor` in [Directory.Build.props](Directory.Build.props) is shared by
  both services and increased manually.
- `server` and `clock-monitor` have independent counters from `01` through `99`,
  resetting at the UTC day boundary. Exhaustion is a build error, not rollover.
- Each component build allocates a version. Restore, design-time builds and
  `--no-build` do not allocate another one.
- Outside `main`, a sanitized branch suffix is appended, for example
  `1.2026120601-feature-clock`. Invalid suffix characters become hyphens; numeric
  names with leading zeroes receive a `branch-` prefix.
- Assembly/file versions use `<major>.<yyyy>.<MMdd>.<counter>`, for example
  `1.2026.1206.1`, because their numeric components have tighter size limits.
  The informational/product version has no automatically appended commit hash.

[Directory.Build.targets](Directory.Build.targets) invokes
[GenerateComponentVersion.cs](tools/GenerateComponentVersion.cs). Local counters
are locked and persisted per checkout in `.build-version/`; they are not globally
unique. Do not delete this state if local version uniqueness matters.

For detached checkouts, explicitly supply `-p:BuildBranch=main` or the appropriate
branch name. The generator also accepts `BuildDate` (`yyyyMMdd`), `BuildCounter`
(exactly `01`-`99`) and `BuildVersionStateDirectory` for controlled builds/tests.
CI can provide `ServerBuildCounter` and `MonitorBuildCounter` separately.

### Branches and promotion

Develop on feature branches based on `Dev` and merge reviewed changes into `Dev`.
Promote releases through a pull request from the same repository's `Dev` branch
to `main`. The trusted [promotion workflow](.github/workflows/promotion.yml) runs
from the base branch on `pull_request_target`, without checking out or executing
PR code, and sets the required `Dev promotion` commit status. Other main PR
sources receive a failing status; changing the workflow in a PR cannot change
the policy used for that PR.
Dependabot also targets `Dev`. Keep `Dev` after merging; do not auto-delete it.

To enforce this process, protect `main` with required pull requests and the
`Dev promotion`, `test (ubuntu-latest)` and `test (windows-latest)` checks,
apply the rules to administrators, and disable force pushes and deletion.
GitHub Free does not support this protection for private repositories.
Without an eligible plan or public visibility, the CI check is advisory:
it cannot prevent direct pushes or an administrator merging a failed PR.
Do not treat workflow configuration alone as active branch protection.

The [GitHub Actions workflow](.github/workflows/ci.yml):

1. On pushes to `main`, runs
   [New-GitHubBuildVersions.ps1](tools/New-GitHubBuildVersions.ps1) with
   `contents: write` in the version job.
2. Atomically reserves `build-counter/<component>/yyyyMMddNN` tags and creates
   `<component>/v<version>` tags at the source commit. Reservations remain used
   after a failed build; tags alone are not proof that tests passed.
3. Passes one assigned version per component to the Windows/Linux test matrix.
   Other branches and pull requests skip tag allocation and use isolated
   runner-local counters with branch suffixes.
4. Restores, tests and publishes both components with `--no-build --no-restore`
   so publishing does not rebuild or change the tested binaries.
5. After successful Windows/Linux tests, builds self-contained `win-x64` and
   `win-arm64` installer ZIPs on Windows with the same assigned component
   versions. The package job verifies the embedded versions and uploads the
   ZIPs and SHA-256 checksum files as workflow artifacts.
6. On each successful `main` push, verifies both checksums and publishes a
   GitHub Release tagged `v<server-version>` at the exact source commit with
   both ZIPs and checksum files. Each main push reserves higher daily counters;
   no version-bump commit or recursive workflow run is needed.

A version-job rerun allocates new counters; a test-job rerun with existing version
outputs reuses them. Do not delete counter or version tags. Missing write
permissions or exhausted counters stop the build. Tag pushes do not trigger this
workflow. Failed tests or packaging prevent release publication.
`Dev` pushes and manual workflow runs also build downloadable package artifacts
but never create a GitHub Release. Runs are not cancelled by subsequent pushes,
so each main commit can produce its own release.
Dependabot checks NuGet packages and GitHub Actions weekly.

## Publish and package

For framework-dependent outputs matching the solution's Release build:

```powershell
dotnet publish src\Yeti.TimeStamping.Server --configuration Release --no-build --no-restore --output publish
dotnet publish src\Yeti.TimeStamping.ClockMonitor --configuration Release --no-build --no-restore --output publish-monitor
```

For a deployable Windows x64 package with bundled runtimes:

```powershell
dotnet publish src\Yeti.TimeStamping.Server --configuration Release --runtime win-x64 --self-contained true --output C:\Packages\yeti-time-stamping\Server
dotnet publish src\Yeti.TimeStamping.ClockMonitor --configuration Release --runtime win-x64 --self-contained true --output C:\Packages\yeti-time-stamping\ClockMonitor
Copy-Item tools\Install-YetiTsa.ps1 C:\Packages\yeti-time-stamping\Install-YetiTsa.ps1
Copy-Item README.md, readme-de.md, README-TSA-CERTIFICATES.md, readme-tsa-certificates-de.md, LICENSE `
    C:\Packages\yeti-time-stamping
```

Use `win-arm64` for ARM64. These RID-specific publish commands build new outputs;
do not add `--no-build` unless a matching runtime/configuration was built first.
With `--self-contained false`, the target needs the .NET 10 runtimes, including
ASP.NET Core for the server. Self-contained packages need runtime security fixes
through republishing.

The [packaging helper](tools/New-YetiTsaPackage.ps1) automates self-contained
Windows x64/ARM64 publishing and ZIP creation. It requires Windows and includes
the installer, English/German READMEs and certificate guides, and
[Apache License 2.0](LICENSE):

```powershell
.\tools\New-YetiTsaPackage.ps1

# Optionally select one architecture:
.\tools\New-YetiTsaPackage.ps1 -Runtime win-x64
```

Installation packages belong in the repository's `release` directory.
Without arguments the helper writes `yeti-time-stamping-win-x64.zip` and
`yeti-time-stamping-win-arm64.zip` directly there, without version numbers in
the filenames. Component versions remain embedded in the binaries and are
returned by the helper as `ServerVersion` and `ClockMonitorVersion`.
Unpacked build intermediates use a unique temporary directory and are removed
after packaging. Each ZIP is completed under a temporary filename in the output
directory before atomically replacing its previous package. Older versioned ZIPs
for that architecture are deleted only after the new package is in place.
Packages for architectures not selected are left unchanged.
An explicit `-OutputDirectory` can override the default
for automation. Each publish build uses the component
version generator; different architecture builds can therefore receive different
local counters. Creating packages may need NuGet access for dependencies/runtime
packs; installing the resulting self-contained packages needs no runtime download.

Packaging does not generate production certificates, configure trust or install
services. Follow the [installation instructions](README.md#beide-windows-dienste-automatisch-installieren-oder-aktualisieren)
on a suitable test host. Exercise both fresh installation and upgrades when
changing deployment behavior; review rollback and preserved configuration.

Build and publish outputs include `LICENSE`. Keep it with redistributed binaries;
third-party components retain their own licenses and notices.

## Contribution checklist

- Keep changes focused and follow existing C# namespaces, file layout, nullable
  types, options validation and dependency-injection patterns.
- Add focused regression tests for changed behavior; avoid external-network
  dependencies and preserve temporary-file/key cleanup.
- Run relevant tests and the required platform checks; investigate warnings
  rather than suppressing them.
- Update operator-facing instructions in the README, development guidance here
  and the code map when responsibilities change.
- Add a human-readable entry under `Unreleased` in the changelog. Use only
  applicable `Added`, `Changed`, `Deprecated`, `Removed`, `Fixed` or `Security`
  sections. State breaking changes and migrations explicitly.
- When publishing a tested version, move its entries into a dated
  `YYYY-MM-DD` version section and update tag/comparison links. Identify component
  versions separately if they differ; do not turn every internal counter tag or
  preview branch into a release entry.
- Keep private keys, credentials, operational data and generated build output
  out of source control.
