# Changelog

Notable changes to yeti-time-stamping are recorded here.

The structure follows [Keep a Changelog 1.0.0](https://keepachangelog.com/en/1.0.0/).
This project uses date-based component versions, **not Semantic Versioning**:
`<major>.<yyyyMMdd><counter>`, with independent UTC daily counters for the server
and clock monitor and a branch suffix outside `main`. See
[Versioning and CI](developer.md#versioning-and-ci).

Only versions on the main branch are listed below. Branch-specific preview builds
and internal `build-counter/*` reservation tags are not releases.
When component versions differ, identify the affected component in each entry.

## [Unreleased]

### Changed

- Redesigned the public page: header bar with clock image and optional custom logo,
  TSA description with RFC compliance statement, certificate, RFC 3161 interface,
  policy and data protection, plus a UTC/browser-local clock at the right edge.
  The default background is now a solid color.
- Page heading now defaults to "Digital Time Stamping"; the section navigation is an icon
  menu that highlights the section in view; the TSA introduction explains what a TSA is,
  where timestamps are used, what the service provides and which reference time sources
  the clock monitor uses.
- The home page shows the current reference offset below the clock: the attested offset,
  the age of the measurement and each reference source's offset, refreshed every 10 seconds
  from the new anonymous `/clock-status` endpoint. The clock monitor adds per-source results
  to the clock attestation for this purpose.
- The public page offers the TSA certificate currently in use as a download
  (`/tsa-certificate.cer` and `/tsa-certificate.pem`); only the public certificate is exported.
- The clock monitor additionally writes `MinimumSources` and `Sources` into the clock
  attestation so the public page can list the configured reference time sources.

### Added

- GitHub Releases for successful `main` pushes, with automatically increased
  component versions, self-contained Windows x64/ARM64 ZIPs and SHA-256 checksums.
  `Dev` is the integration branch, Dependabot targets `Dev`, and CI checks
  that promotions to `main` originate from the same repository's `Dev` branch.
  Enforced branch protection still requires an eligible GitHub plan or visibility.
- `WebServer.BackgroundColor` and `WebServer.HeaderLogoPath` settings for the page
  background color and the header logo.
- Configurable public-page heading/browser title and an optional local background
  image through `WebServer.PageTitle` and `WebServer.BackgroundImagePath`.
  Existing defaults are retained; only the selected image is published, with no
  external image origins or inline styles enabled.
- Service descriptions and a managed inbound Windows Firewall rule for the TSA
  executable/service and configured TCP port on all profiles, including existing
  installation updates, with rollback on registration-setting failures.
- Installer `-Uninstall` mode with `-WhatIf`, interactive deletion confirmation
  and unattended operation. Removes both services, managed firewall/event sources,
  server-SID key grants, programs, configuration, data, logs and backups while
  retaining certificates/private keys and unrelated permissions. Rejects broad
  protected paths, repositories and junction/symlink trees.
- Shared logging for both services: Application events at Information and higher,
  plus configurable ProgramData debug files with a strict 1,048,576-byte active
  limit and one overwritten `.save` backup. Installer provisioning separates
  per-service log writes without granting the server attestation write access.
- English and German TSA certificate guides for standalone and enterprise AD CS,
  machine-context keys, certificate validation and server service permissions.
- Apache License 2.0 for the project, shared SPDX package metadata and license
  copies in build outputs, publish outputs and Windows ZIP packages.
- An English developer guide covering setup, tests, configuration contracts,
  versioning, packaging and contribution checks.
- An English code map describing repository structure, runtime flows and test
  responsibilities.
- This changelog with the first tagged main-branch version as its historical
  baseline.

### Fixed

- Read certificate key sizes through their getters to avoid PowerShell's
  write-only-property error on Linux CI; certificate strength limits are unchanged.
- New installations require an operator-supplied policy OID, prompting and retrying
  invalid input in interactive mode when `-PolicyOid` is omitted. Removed the
  preconfigured server policy OID; package values are no longer used as a fallback.
  Updates continue to preserve the installed configuration.
- Clock measurement rejections now include measured offset, round trip, root
  distance and the combined offset/uncertainty budget with configured limits.
  Installer attestation timeouts point to monitor logs and host synchronization;
  acceptance checks and safety limits remain unchanged.
- Retry invalid or empty interactive certificate answers instead of aborting
  installation. TLS selection validates the displayed range and offers `Q` to
  cancel; TSA/TLS confirmations accept trimmed `Y`/`Yes` and `N`/`No` answers.
  Noninteractive selection and certificate trust checks remain unchanged.
- Normalize IPv4-mapped IPv6 time-source endpoints before choosing the UDP socket
  family. This fixes Windows socket error 10049 when an NTS-KE server omits the
  optional UDP server name and the dual-mode TCP peer is exposed as `::ffff:IPv4`.
  Native IPv6, NTS authentication and measurement limits remain unchanged.
- Corrected installer private-key discovery for machine RSA SChannel and other
  built-in Microsoft software CSP keys returned as `RSACng` adapters. Resolve
  their actual RSA CSP containers instead of rejecting them as unsupported CNG
  providers. User keys and hardware providers remain excluded from automatic ACLs;
  user-key errors now identify the certificate and explain the required context.

### Changed

- Windows installation ZIPs now include both English and German READMEs and
  TSA certificate guides.
- Server event `2100` now includes the validated hash algorithm, full message
  imprint and exact signed TSA UTC time. RFC 3161 does not supply filenames.
  Windows event messages no longer repeat category, event-ID or HTTP tracing
  scopes; event metadata and file-log diagnostics are retained. Privacy notices
  now disclose successful-issuance hash logging.
- Active installed JSON configuration now lives in the data directory under
  `Config\Server` and `Config\ClockMonitor` (ProgramData by default). A protected
  program-directory locator supports custom paths and leftover-file uninstall.
  Administrators/SYSTEM can change configuration; each service only reads its
  own JSON, without inheriting writable attestation-directory access. Updates
  migrate the previous layout byte-for-byte, refuse existing migration targets
  and roll back failed migrations. Missing installed configuration never falls
  back to package defaults; source/console development remains supported.
- Clock monitor Windows events now describe state changes instead of every
  measurement: repeated source/check failures and routine measurements remain
  in Debug file logs, while failures, recovery and 100-ms warning transitions
  have stable event IDs. Server events use dedicated IDs for lifecycle,
  warnings/errors and every successfully signed timestamp response; framework
  Information events and TLS-selection details remain in file logs.
- Default monitor interval is now 60 seconds and configurable from 5 to 1800
  seconds; explicitly configured shorter intervals remain supported. Default
  server attestation maximum age is 90 seconds to cover the longer interval and
  measurement timeouts. Updates preserve installed JSON: adjust both interval
  and server maximum age explicitly, then restart both services.
- Installation package creation now defaults to fixed ZIP filenames without
  version numbers directly in `release`. Successful builds atomically replace
  the previous package and delete older versioned ZIPs for that architecture;
  failed builds preserve the previous package. Temporary build files are removed
  after packaging.
- New installations validate NTP/NTS protocol responses without applying RTT,
  offset or uncertainty limits. Source failures and out-of-limit measurements
  produce actionable warnings instead of rolling back the services. Listener,
  certificate and other installation failures remain fatal. Runtime attestation
  limits and fail-closed issuance are unchanged; updates still require a fresh
  acceptable attestation. The monitor's installation-only `--check-sources`
  command reports JSON diagnostics without writing attestations.
- New installations list `time.windows.com` first and `time.nist.gov` second as
  their default NTP sources, and `time.cloudflare.com` first and `nts.netnod.se`
  second as their default NTS sources. The legacy single-NTP default is
  `time.windows.com`; parallel quorum checks and existing installation settings
  are unchanged. Netnod's negotiated NTS UDP endpoint requires outbound port 4123.
- Raised default clock-monitor round-trip and root-distance limits to 500 ms for
  new installations. Successful measurements warn independently above 100 ms
  absolute clock offset or round trip; the 500 ms combined offset/uncertainty
  budget and explicitly configured limits in existing installations are unchanged.
- Renamed the installer signing-certificate parameter to `-TsaCertificateThumbprint`
  to distinguish it from `-TlsCertificateThumbprint`. The previous
  `-CertificateThumbprint` and `-Thumbprint` names remain compatibility aliases;
  JSON configuration keys are unchanged.
- Translated all installer help, comments and prompts to English, with explicit
  TSA-signing versus TLS/HTTPS selection labels and English confirmations.
- TSA certificate selection now requires a valid LocalMachine-trusted chain with
  timestamping usage and revocation validation, also for explicit thumbprints
  and updates. Untrusted candidates are excluded with chain-status diagnostics.
  Existing deployments need verified machine CA trust and CRL/OCSP access before
  installer preflight can succeed; no trust anchors are imported automatically.
- Source configuration now defaults to `AllowedHosts: "*"`, an all-interface
  IPv4/IPv6 listener (`ListenAddress: "*"`), empty TSA/TLS thumbprints and
  `LocalMachine\My`. Restrict hosts/network exposure before public deployment.
  Existing installation JSON remains unchanged during updates; missing log-path
  settings use standard ProgramData paths, which the updated installer provisions.
- Renamed the repository and public product label to `yeti-time-stamping`, and
  projects, assemblies, namespaces and Windows services to `Yeti.TimeStamping.*`.
  Package names and default installation/data directories now use
  `yeti-time-stamping`. Existing legacy Windows services require a fresh
  installation with new service-SID permissions; automatic migration is not
  supported. JSON configuration keys remain unchanged.
- Moved development, build, test and versioning instructions out of the README
  into the developer guide, keeping installation and operating guidance in the
  README.

## [1.2026120601] - 2026-12-06

Both components were tagged with this version:
[server](https://github.com/Kili69/yeti-time-stamping/tree/server/v1.2026120601)
and [clock monitor](https://github.com/Kili69/yeti-time-stamping/tree/clock-monitor/v1.2026120601).
These are component version tags; CI does not automatically create GitHub Releases.

### Added

- A separate Windows-service-capable clock monitor with NTP and authenticated
  NTS measurements, parallel sources and configurable source quorums.
- Atomic clock-attestation publication, exclusive writer ownership and
  invalidation on measurement failures or controlled shutdown.
- A PowerShell installer for both Windows services, certificate selection,
  service-specific directory and private-key permissions, and startup checks.
- Configurable HTTPS or explicit HTTP hosting, separate TLS certificate selection,
  IP/CIDR bans and per-client request cooldowns.
- English and German public-page localization, public TSA certificate details,
  Yeti branding and the running server's product version.
- Independent daily component build counters, GitHub version tags and a
  Windows/Linux build-and-test matrix.

### Changed

- Replaced Azure Key Vault signing with RSA signing through the Windows
  certificate store for Windows on-premises deployment.
- Made application configuration JSON-file-only, without environment-variable,
  command-line, User Secrets or environment-specific JSON overrides.
- Moved listener and TLS settings to the `WebServer` configuration section;
  legacy `Kestrel:Endpoints`, `Kestrel:Certificates` and `Tls:CertificateThumbprint`
  settings are no longer used.

### Removed

- Microsoft Entra authentication and the administrative web interface, including
  `/Admin`, `/login` and `/denied`.
- Runtime dependencies on Azure Key Vault and Entra.

[Unreleased]: https://github.com/Kili69/yeti-time-stamping/compare/server/v1.2026120601...HEAD
[1.2026120601]: https://github.com/Kili69/yeti-time-stamping/tree/server/v1.2026120601
