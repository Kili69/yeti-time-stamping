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

- An English developer guide covering setup, tests, configuration contracts,
  versioning, packaging and contribution checks.
- An English code map describing repository structure, runtime flows and test
  responsibilities.
- This changelog with the first tagged main-branch version as its historical
  baseline.

### Changed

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
