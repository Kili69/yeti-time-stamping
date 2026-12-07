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
before starting it. The checked-in certificate thumbprint and policy OID are not
credentials or a usable signing setup for another machine: use your own test
certificate and an appropriate operator-controlled policy OID.

```powershell
dotnet run --project src\Yeti.TimeStamping.Server --configuration Release --no-build --launch-profile https
```

The template listener is `https://localhost:7102/`. HTTPS requires a suitable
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
   `IntervalSeconds + TimeoutSeconds`.
5. Run the monitor in a second terminal:

```powershell
dotnet run --project src\Yeti.TimeStamping.ClockMonitor --configuration Release
```

This builds the worker and copies its source JSON into the output directory.
Unlike the server's ordinary console run, the monitor always loads configuration
beside its executable. After changing source JSON, build again before using
`--no-build`. Restart either process after changing its effective configuration.

The monitor measures the host clock; it does not set the clock or configure
W32Time. Do not replace real measurements with a timer-generated attestation.
Only one monitor may own an attestation path; do not delete its `.lock` file
while it is running.

## Configuration contract

Both entry points deliberately clear the default application configuration
providers and require one `appsettings.json`, with reload disabled:

- The server uses its content root; as a Windows service this is the executable
  directory.
- The monitor always uses `AppContext.BaseDirectory`.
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

## Tests and platform boundaries

The [test project](tests/Yeti.TimeStamping.Tests/Yeti.TimeStamping.Tests.csproj) uses xUnit,
ASP.NET Core's `WebApplicationFactory` and local test doubles. See the
[test map](code-map.md#tests) for the corresponding files.

- Protocol tests verify generated CMS/RFC-3161 data with .NET and OpenSSL,
  including all supported hashes, nonce handling, `certReq`, exact DER time
  encoding, rejection bits and tampered data.
- HTTP tests replace the signer and clock through dependency injection.
  Their test-only client-IP header is not a production forwarded-header feature.
- Clock tests use controlled time providers and local network peers. Keep
  timeout, clock-jump, quorum ambiguity and attestation invalidation cases
  deterministic; do not depend on public time servers for regression tests.
- NTS tests cover packet authentication, key exchange, cookies, replay rejection
  and cryptographic vectors.
- Windows-only tests exercise actual certificate-store signing. Use isolated
  test stores and keys and preserve cleanup. Windows HTTPS integration tests use
  uniquely named CNG keys and delete them after host shutdown; retain that key
  lifecycle.
- Installer tests are launched through both supported PowerShell hosts on
  Windows. The companion script uses its own assertions, not Pester. It can also
  be run directly:

```powershell
pwsh -NoProfile -NonInteractive -File .\tests\Yeti.TimeStamping.Tests\Install-YetiTsa.Tests.ps1
```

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
- Do not log request bodies, document hashes, nonces, tokens or private key data.
  Surface operational failures through the existing structured logging paths.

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

The [GitHub Actions workflow](.github/workflows/ci.yml):

1. On branch pushes, runs
   [New-GitHubBuildVersions.ps1](tools/New-GitHubBuildVersions.ps1) with
   `contents: write` in the version job.
2. Atomically reserves `build-counter/<component>/yyyyMMddNN` tags and creates
   `<component>/v<version>` tags at the source commit. Reservations remain used
   after a failed build; tags alone are not proof that tests passed.
3. Passes one assigned version per component to the Windows/Linux test matrix.
   Pull requests skip tag allocation and use isolated runner-local counters.
4. Restores, tests and publishes both components with `--no-build --no-restore`
   so publishing does not rebuild or change the tested binaries.

A version-job rerun allocates new counters; a test-job rerun with existing version
outputs reuses them. Do not delete counter or version tags. Missing write
permissions or exhausted counters stop the build. Tag pushes do not trigger this
workflow, and it creates neither release commits nor GitHub Releases. Its publish
steps do not upload downloadable artifacts or create Windows installer ZIPs.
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
Copy-Item README.md C:\Packages\yeti-time-stamping\README.md
```

Use `win-arm64` for ARM64. These RID-specific publish commands build new outputs;
do not add `--no-build` unless a matching runtime/configuration was built first.
With `--self-contained false`, the target needs the .NET 10 runtimes, including
ASP.NET Core for the server. Self-contained packages need runtime security fixes
through republishing.

The [packaging helper](tools/New-YetiTsaPackage.ps1) automates self-contained
Windows x64/ARM64 publishing and ZIP creation. It requires Windows and a new output
directory, and includes the installer and README:

```powershell
.\tools\New-YetiTsaPackage.ps1

# Optionally select one architecture and a new output directory:
.\tools\New-YetiTsaPackage.ps1 -Runtime win-x64 -OutputDirectory C:\Packages\yeti-time-stamping-Release
```

Without arguments it writes `yeti-time-stamping-win-x64.zip`, `yeti-time-stamping-win-arm64.zip` and
matching unpacked directories under `artifacts\packages\<UTC-timestamp>`.
Existing output directories are rejected. Each publish build uses the component
version generator; different architecture builds can therefore receive different
local counters. Creating packages may need NuGet access for dependencies/runtime
packs; installing the resulting self-contained packages needs no runtime download.

Packaging does not generate production certificates, configure trust or install
services. Follow the [installation instructions](README.md#beide-windows-dienste-automatisch-installieren-oder-aktualisieren)
on a suitable test host. Exercise both fresh installation and upgrades when
changing deployment behavior; review rollback and preserved configuration.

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
