# Code map

yeti-time-stamping contains two .NET 10 executables, a shared logging library and one test project.
The server issues RFC-3161 timestamps; the clock monitor independently measures
the same host's clock and publishes a local attestation. There is no
database, Azure dependency or administrative web application.

For setup and contribution workflow, read the [developer guide](developer.md).
For installation and operating requirements, read the [README](README.md).

## Repository layout

```text
yeti-time-stamping\
|-- README.md                         Operator and client documentation (German)
|-- README-TSA-CERTIFICATES.md        TSA certificate enrollment guide (English)
|-- readme-tsa-certificates-de.md     TSA certificate enrollment guide (German)
|-- changelog.md                      Notable changes and version history
|-- developer.md                      Development and maintenance guide
|-- code-map.md                       Repository and runtime navigation
|-- yeti-time-stamping.sln             Executables, logging library and tests
|-- global.json                       SDK selection
|-- Directory.Build.props             Shared major version and build policy
|-- Directory.Build.targets           Component version-generation hook
|-- .github\
|   |-- workflows\ci.yml            Tests, packages and releases
|   |-- workflows\promotion.yml     Trusted Dev-to-main PR policy
|   `-- dependabot.yml              Weekly dependency update configuration
|-- src\
|   |-- Yeti.TimeStamping.Server\       ASP.NET Core/Razor Pages application
|   |-- Yeti.TimeStamping.ClockMonitor\ Worker service and NTP/NTS implementation
|   `-- Yeti.TimeStamping.Logging\      Shared event/file logging
|-- tests\
|   `-- Yeti.TimeStamping.Tests\        xUnit and companion PowerShell tests
`-- tools\                          Versioning, packaging and installer tools
```

Build-generated directories such as `bin\`, `obj\`, `.build-version\` and publish
outputs are not application source. In particular, `.build-version\` contains
local version-counter state, not release notes.

## Project dependencies

- [Yeti.TimeStamping.Server](src/Yeti.TimeStamping.Server/Yeti.TimeStamping.Server.csproj) uses
  ASP.NET Core, Windows-service hosting and .NET PKCS cryptography.
- [Yeti.TimeStamping.ClockMonitor](src/Yeti.TimeStamping.ClockMonitor/Yeti.TimeStamping.ClockMonitor.csproj)
  uses the generic host, Windows-service hosting and Bouncy Castle cryptographic
  primitives for NTS AES-SIV.
- Both executables reference
  [Yeti.TimeStamping.Logging](src/Yeti.TimeStamping.Logging/Yeti.TimeStamping.Logging.csproj),
  which uses Microsoft.Extensions.Logging configuration and Windows EventLog
  without adding an ASP.NET runtime dependency to the monitor.
- [Yeti.TimeStamping.Tests](tests/Yeti.TimeStamping.Tests/Yeti.TimeStamping.Tests.csproj)
  references both executables and uses xUnit, ASP.NET Core test hosting and the
  .NET test SDK.

Neither executable references the other. Their runtime boundary is a local JSON
file containing `CheckedAtUtc` and `OffsetMilliseconds`; file ACLs establish who
may publish it and who may read it.

## Timestamp server

All paths in this section are under
[src/Yeti.TimeStamping.Server](src/Yeti.TimeStamping.Server/).

| File or directory | Responsibility |
|---|---|
| [Program.cs](src/Yeti.TimeStamping.Server/Program.cs) | Composition root: file-only configuration, service registration, Kestrel, localization, security headers, IP admission, rate limiting, routes and HTTP/protocol error mapping. |
| [ServerEventIds.cs](src/Yeti.TimeStamping.Server/ServerEventIds.cs) | Stable IDs for server lifecycle, successful timestamp issuance, warnings/errors and Debug-only TLS selection. |
| [TimestampAuthority.cs](src/Yeti.TimeStamping.Server/TimestampAuthority.cs) | Strict RFC-3161 request decoding, policy/hash checks, DER `TSTInfo`, CMS signed attributes including `SigningCertificateV2`, signature verification and response/rejection encoding. |
| [Signing.cs](src/Yeti.TimeStamping.Server/Signing.cs) | `ITimestampSigner`, the Windows certificate-store signer, cached certificate lifetime and TSA certificate rules. |
| [AttestedClock.cs](src/Yeti.TimeStamping.Server/AttestedClock.cs) | `ITimestampClock`, attestation JSON contract and fail-closed freshness/offset checks before returning host UTC. It does not discipline the clock. |
| [TsaOptions.cs](src/Yeti.TimeStamping.Server/TsaOptions.cs) | Timestamping options, the request-size limit and `TimestampRejectedException`. |
| [ClientRequestProtection.cs](src/Yeti.TimeStamping.Server/ClientRequestProtection.cs) | IPv4/IPv6 and canonical CIDR bans, direct-peer client admission, monotonic cooldowns and bounded in-memory client state. |
| [ServiceCounters.cs](src/Yeti.TimeStamping.Server/ServiceCounters.cs) | Process-local issued/rejected counters and process start time; no persistent audit store. |
| [WebServerOptions.cs](src/Yeti.TimeStamping.Server/WebServerOptions.cs) | Listener option validation and configuration of exactly one explicit HTTP or HTTPS endpoint. |
| [TlsCertificateLoader.cs](src/Yeti.TimeStamping.Server/TlsCertificateLoader.cs) | TLS certificate selection and validation in `LocalMachine\My`, independently of the TSA signing certificate. |
| [Pages/Index.cshtml](src/Yeti.TimeStamping.Server/Pages/Index.cshtml) and [Index.cshtml.cs](src/Yeti.TimeStamping.Server/Pages/Index.cshtml.cs) | Anonymous public page, usage examples, public certificate facts, policy OID and loaded-assembly product version. |
| [Pages/_ViewImports.cshtml](src/Yeti.TimeStamping.Server/Pages/_ViewImports.cshtml) | Shared Razor imports and tag helpers. |
| [Resources/Pages/Index.resx](src/Yeti.TimeStamping.Server/Resources/Pages/Index.resx) and [Index.de.resx](src/Yeti.TimeStamping.Server/Resources/Pages/Index.de.resx) | English and German page resources. Language selection is configured in the entry point. |
| [wwwroot/site.css](src/Yeti.TimeStamping.Server/wwwroot/site.css) and [images/yeti-logo.png](src/Yeti.TimeStamping.Server/wwwroot/images/yeti-logo.png) | Public static styling and branding. |
| [appsettings.json](src/Yeti.TimeStamping.Server/appsettings.json) | Required application configuration template: logging, host filter, listener and TSA settings. |
| [appsettings.Development.json](src/Yeti.TimeStamping.Server/appsettings.Development.json) | Existing environment-specific file; deliberately not loaded by the current configuration pipeline. |
| [Properties/launchSettings.json](src/Yeti.TimeStamping.Server/Properties/launchSettings.json) | IDE/CLI launch profiles; they do not override JSON listener settings. |

### Request flow

```text
Client connection
  -> security headers, localization and routing
  -> direct-peer IP ban check
  -> per-IP admission/cooldown for /tsa
  -> endpoint global rate limit
  -> POST /tsa: content type and body-size checks
  -> TimestampAuthority: decode request, validate hash and policy
  -> signer: obtain configured TSA certificate
  -> AttestedClock: validate local attestation, obtain host UTC
  -> validate certificate at issuance time
  -> encode TSTInfo and signed attributes
  -> signer: sign digest through Windows key provider
  -> verify signature locally
  -> DER timestamp reply
```

`GET /` serves the public page; `GET /health/live` reports liveness only.
IP bans also apply to those routes and static assets. HTTP transport errors and
DER-encoded RFC-3161 rejections are separate outcomes; HTTP 200 does not by itself
mean a token was issued.

## Clock monitor

All paths in this section are under
[src/Yeti.TimeStamping.ClockMonitor](src/Yeti.TimeStamping.ClockMonitor/).

| File | Responsibility |
|---|---|
| [Program.cs](src/Yeti.TimeStamping.ClockMonitor/Program.cs) | Worker composition root, installed external JSON or development executable-directory configuration, options validation and selection of single-source or multi-source probing. |
| [ClockSourceDiagnostics.cs](src/Yeti.TimeStamping.ClockMonitor/ClockSourceDiagnostics.cs) | Installation-only `--check-sources` protocol diagnostics without measurement-limit gating; reports validity and runtime-limit compliance separately, without publishing attestations. |
| [ClockMonitorOptions.cs](src/Yeti.TimeStamping.ClockMonitor/ClockMonitorOptions.cs) | Monitor/source options, protocol/host validation, thresholds and feasible quorum checks. |
| [ClockMonitorEventIds.cs](src/Yeti.TimeStamping.ClockMonitor/ClockMonitorEventIds.cs) | Stable IDs for lifecycle, measurements, threshold transitions, source status and attestation failures. |
| [ClockMonitorWorker.cs](src/Yeti.TimeStamping.ClockMonitor/ClockMonitorWorker.cs) | Owns the writer lock, configurable measurement loop, transition-only Windows events and attestation invalidation on startup, every failure and controlled shutdown. |
| [NtpClockProbe.cs](src/Yeti.TimeStamping.ClockMonitor/NtpClockProbe.cs) | `INtpClockProbe`, measurement/error types, DNS/UDP probing and `NtpProtocol` parsing, timestamp-era handling and measurement limits. |
| [MultiSourceClockProbe.cs](src/Yeti.TimeStamping.ClockMonitor/MultiSourceClockProbe.cs) | Parallel probes, per-source failure/recovery transitions, clock-jump detection and unambiguous offset-interval quorum selection. |
| [NtsClockProbe.cs](src/Yeti.TimeStamping.ClockMonitor/NtsClockProbe.cs) | Authenticated UDP measurement, in-memory NTS sessions/cookies and key-establishment retry/backoff. |
| [NtsKeyExchange.cs](src/Yeti.TimeStamping.ClockMonitor/NtsKeyExchange.cs) | TLS 1.3 NTS-KE, certificate validation, exported keys and disposable session state. |
| [NtsProtocol.cs](src/Yeti.TimeStamping.ClockMonitor/NtsProtocol.cs) | NTS-KE records and authenticated NTP extensions, request identifiers, cookie handling and response authentication. |
| [NtsAesSiv.cs](src/Yeti.TimeStamping.ClockMonitor/NtsAesSiv.cs) | RFC 5297 AES-SIV composition using Bouncy Castle AES/CMAC primitives. |
| [AttestationWriter.cs](src/Yeti.TimeStamping.ClockMonitor/AttestationWriter.cs) | Exclusive `.lock` ownership, same-directory temporary writes, disk flush, atomic replacement and removal of attestations. |
| [appsettings.json](src/Yeti.TimeStamping.ClockMonitor/appsettings.json) | Source list, quorum, measurement thresholds, interval and shared attestation path; copied to build/publish output. |

### Measurement and handoff flow

```text
ClockMonitorWorker acquires <AttestationPath>.lock
  -> invalidate any prior attestation
  -> single NTP probe OR parallel configured NTP/NTS probes
  -> validate measurements and select a consistent quorum where applicable
  -> flush temporary JSON and atomically replace attestation
  -> wait configured interval, then repeat

Measurement/write failure -> invalidate attestation and log
Invalidation failure      -> log critical error and stop processing
Controlled shutdown       -> invalidate attestation and release ownership

Server reads attestation -> validates age/offset -> accepts or blocks issuance
```

The monitor and server must observe the same host clock. The monitor never sets
system time, and the attestation is not a replacement for W32Time configuration.
After a crash, an existing file can remain; the server's maximum-age check bounds
how long it can still be accepted.

## Shared logging

| File | Responsibility |
|---|---|
| [ServiceConfiguration.cs](src/Yeti.TimeStamping.Logging/ServiceConfiguration.cs) | Shared protected-locator resolution of per-service ProgramData JSON, with explicit failure for incomplete installations and development-only local defaults. |
| [ServiceLogging.cs](src/Yeti.TimeStamping.Logging/ServiceLogging.cs) | Shared registration, deferred JSON path selection, Debug+ file filtering and Application Information+ service-only events without routine framework Information entries. |
| [CompactEventLogLoggerProvider.cs](src/Yeti.TimeStamping.Logging/CompactEventLogLoggerProvider.cs) | Windows Application messages without redundant category/event-ID headers or request scopes; preserves source, ID, severity and exception details. |
| [RollingFileLoggerProvider.cs](src/Yeti.TimeStamping.Logging/RollingFileLoggerProvider.cs) | Exclusive writer, UTF-8 formatting, synchronized strict 1-MiB rotation, overwritten `.save` backup and explicit I/O errors. |

## Tests

All files are in [tests/Yeti.TimeStamping.Tests](tests/Yeti.TimeStamping.Tests/).

| File | Main coverage or role |
|---|---|
| [TimestampAuthorityTests.cs](tests/Yeti.TimeStamping.Tests/TimestampAuthorityTests.cs) | Token verification, supported algorithms, nonce/policy/certificate behavior, DER validation and failure bits. |
| [OpenSslInteroperabilityTests.cs](tests/Yeti.TimeStamping.Tests/OpenSslInteroperabilityTests.cs) | Independent OpenSSL verification and rejection of tampered data. |
| [ClockAndCertificateTests.cs](tests/Yeti.TimeStamping.Tests/ClockAndCertificateTests.cs) | Attestation boundaries, certificate rules and Windows certificate-store integration; Windows-only test attribute. |
| [HttpTests.cs](tests/Yeti.TimeStamping.Tests/HttpTests.cs) | In-memory server factory, HTTP contract, localization, public-page content, configuration behavior and removed administration routes. |
| [ClientRequestProtectionTests.cs](tests/Yeti.TimeStamping.Tests/ClientRequestProtectionTests.cs) | IP/CIDR validation, bans, concurrent requests, cooldown timing and admission capacity. |
| [WebServerTests.cs](tests/Yeti.TimeStamping.Tests/WebServerTests.cs) | TLS selection, listener validation and real HTTP/HTTPS endpoint isolation. |
| [LoggingTests.cs](tests/Yeti.TimeStamping.Tests/LoggingTests.cs) | File/event provider filtering, exact byte limits, UTF-8 splitting, concurrency, rotation failures and shutdown lifecycle. |
| [RecordingLogger.cs](tests/Yeti.TimeStamping.Tests/RecordingLogger.cs) | Thread-safe log capture for worker/source transition and server lifecycle tests. |
| [ServiceConfigurationTests.cs](tests/Yeti.TimeStamping.Tests/ServiceConfigurationTests.cs) | External configuration selection, custom paths, required installed JSON, invalid/missing locators and console-development compatibility. |
| [ClockMonitorTests.cs](tests/Yeti.TimeStamping.Tests/ClockMonitorTests.cs) | NTP validation, local UDP measurement, timing limits and attestation writer/worker behavior. |
| [ClockQuorumTests.cs](tests/Yeti.TimeStamping.Tests/ClockQuorumTests.cs) | Parallel-source configuration, quorum agreement, outliers, ambiguity and source failures. |
| [NtsTests.cs](tests/Yeti.TimeStamping.Tests/NtsTests.cs) | NTS-KE, AEAD vectors, authenticated packets, cookies and replay/error handling. |
| [InstallerTests.cs](tests/Yeti.TimeStamping.Tests/InstallerTests.cs) and [Install-YetiTsa.Tests.ps1](tests/Yeti.TimeStamping.Tests/Install-YetiTsa.Tests.ps1) | PowerShell-host integration, certificate/configuration/update checks, firewall/description rollback and safe uninstall/WhatIf/key-permission regression checks. |
| [VersioningTests.cs](tests/Yeti.TimeStamping.Tests/VersioningTests.cs) | Built versions, independent counters, UTC reset, suffixes, invalid state and concurrent allocation. |
| [TestSigning.cs](tests/Yeti.TimeStamping.Tests/TestSigning.cs) | Local test signer, test clock and shared test policy/options; not registered in production. |

## Build, versioning and deployment tooling

| File | Responsibility |
|---|---|
| [yeti-time-stamping.sln](yeti-time-stamping.sln) | Solution membership and configurations. |
| [global.json](global.json) | SDK compatibility and roll-forward policy. |
| [Directory.Build.props](Directory.Build.props) | Shared major, per-project component mapping, supplied CI counters, warnings-as-errors and NuGet audit policy. |
| [Directory.Build.targets](Directory.Build.targets) | Loads the inline MSBuild task and assigns product, informational, assembly and file versions before assembly-version generation. |
| [tools/GenerateComponentVersion.cs](tools/GenerateComponentVersion.cs) | Validates version inputs, determines branch suffixes and atomically advances locked local daily counters. |
| [tools/Version.proj](tools/Version.proj) | Small MSBuild entry point for writing a generated version without building an executable. |
| [tools/New-GitHubBuildVersions.ps1](tools/New-GitHubBuildVersions.ps1) | GitHub Actions-only atomic tag reservations and version-job outputs through `gh api`. |
| [tools/Install-YetiTsa.ps1](tools/Install-YetiTsa.ps1) | Elevated Windows install/update/uninstall workflow, package/certificate checks, LocalService registrations/descriptions, scoped inbound firewall rule, service-SID ACLs, startup verification and guarded artifact/key-grant cleanup. |
| [tools/New-YetiTsaPackage.ps1](tools/New-YetiTsaPackage.ps1) | Windows self-contained x64/ARM64 publishing into fixed-name ZIPs under `release`; successful builds replace the previous package and delete older versioned ZIPs of that architecture; temporary builds are cleaned up. |
| [.github/workflows/ci.yml](.github/workflows/ci.yml) | Main-only version allocation, Windows/Linux solution tests, Windows x64/ARM64 ZIP artifacts and versioned GitHub Releases after successful main builds. |
| [.github/workflows/promotion.yml](.github/workflows/promotion.yml) | Trusted base-branch workflow publishing the required `Dev promotion` status without checking out PR code. |
| [.github/dependabot.yml](.github/dependabot.yml) | Weekly NuGet and GitHub Actions update checks. |
| [.gitignore](.gitignore) | Excludes generated outputs and local build state. |

## Where to start a change

- **Protocol or signing:** start with the authority and signer, then their unit
  tests and OpenSSL interoperability tests.
- **Clock correctness or NTS:** start with the relevant probe/protocol and quorum
  logic, then worker/writer invalidation and the server's reader contract.
- **HTTP admission or hosting:** start with the server entry point, request
  protection and listener/TLS helpers, then HTTP and real-listener tests.
- **Public UI:** change the Razor page/model, both language resources and
  HTTP content/localization tests.
- **New configuration:** follow the option class through validation, JSON
  templates, installer handling, tests and README; account for preserved upgrade
  configurations.
- **Versioning or distribution:** follow the shared MSBuild files into version
  tooling and CI, or the packaging/installer scripts into their tests.

Keep this map about responsibilities and relationships. Detailed commands and
maintenance rules belong in the developer guide; operational settings and
procedures belong in the README.
