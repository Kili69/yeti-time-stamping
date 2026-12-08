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

### Added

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
