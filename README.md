# Windows Time Stamping Service

[**English**](README.md) | [Deutsch](readme-de.md)

<p align="center"><img src="./src/Yeti.TimeStamping.Server/wwwroot/images/yeti-logo.png" alt="yeti-time-stamping Logo" width="180"></p>
<p align="center"><strong>Anonymous RFC 3161 timestamp Windows service</strong></p>
<p align="center"><a href="developer.md#update"><img src="https://img.shields.io/badge/version%20format-1.yyyyMMddNN-0A66C2" alt="Component version format 1.yyyyMMddNN"></a> <img src="https://img.shields.io/badge/platform-Windows-0078D4" alt="Windows"> <img src="https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white" alt=".NET 10"> <img src="https://img.shields.io/badge/PowerShell-5.1%20%2F%207-5391FE?logo=powershell&logoColor=white" alt="Windows PowerShell 5.1 or PowerShell 7"></p>
<p align="center">C# · ASP.NET Core · .NET 10 · PowerShell · Windows Services</p>

---

<p align="center"><a href="https://buymeacoffee.com/andreaslmuz"><img src="https://img.shields.io/badge/%E2%98%95-Buy_me_a_coffee-FFDD00?style=for-the-badge&logoColor=000000" alt="Buy me a coffee"></a></p>

<br>

## In this article

<p align="center"><a href="#3-quick-start">Quick start</a> &bull; <a href="#4-how-it-works">Architecture</a> &bull; <a href="#5-prerequisites">Prerequisites</a> &bull; <a href="#6-installation">Installation</a> &bull; <a href="#7-configuration">Configuration</a> &bull; <a href="#9-reliable-time">Time sources</a> &bull; <a href="developer.md#update">Update</a> &bull; <a href="#11-troubleshooting">Troubleshooting</a> &bull; <a href="#14-further-documentation">Documentation</a></p>

<details>
<summary><b>All sections</b></summary>

1. [Why use it](#1-why-use-it)
2. [What it provides](#2-what-it-provides)
3. [Quick start](#3-quick-start)
4. [How it works](#4-how-it-works)
5. [Prerequisites](#5-prerequisites)
6. [Installation](#6-installation)
7. [Configuration](#7-configuration)
8. [Certificates and key access](#8-certificates-and-key-access)
9. [Reliable time](#9-reliable-time)
10. [Client usage and protocol](#10-client-usage-and-protocol)
11. [Troubleshooting](#11-troubleshooting)
12. [Security and limitations](#12-security-and-limitations)
13. [Contributing and support](#13-contributing-and-support)
14. [Further documentation](#14-further-documentation)
15. [License](#15-license)

</details>

## Overview

yeti-time-stamping is an **anonymous RFC 3161 timestamp authority** for Windows on-premises environments.
**Time-stamping** adds a digitally signed time confirmation to the hash of a file or digital signature, providing evidence that the corresponding data existed no later than the stated time.
These timestamps are used for signed software, PowerShell scripts and digital documents to establish when the data existed and support long-term signature verification.

## 1. Why use it

Microsoft does not ship a ready-to-use **RFC 3161 timestamp authority (TSA)** with Windows.
Signing tools such as SignTool can request timestamps from a TSA, but do not provide a TSA server themselves.
**yeti-time-stamping fills this gap**, allowing you to run your own timestamp authority on your Windows infrastructure.

### Why signed scripts need a timestamp

**Script signing** presents a common problem: without a trusted timestamp, a signature can no longer be considered valid once its **code-signing certificate** expires.
If the PowerShell execution policy requires a valid signature, as with `AllSigned`, the script may then be blocked even though its content has not changed.

This is where **time-stamping** helps:

1. The script is signed with a code-signing certificate that is valid at that time.
2. While that certificate is still valid, the signing tool requests a timestamp for the hash of the signature.
   The timestamp authority (TSA) uses its own digital signature to confirm that this signature existed no later than the stated time, and the tool embeds the timestamp in the script's signature.
3. During later verification, Windows can use this trusted timestamp to establish that the code-signing certificate was valid at the confirmed time.
   Its expiration today therefore does not, by itself, invalidate the earlier signature.

An unchanged script can thus **continue to be recognized as validly signed and run after the code-signing certificate expires**, provided the applicable policies allow it.
It does not need to be re-signed solely because of that expiration.
For example, a script signed and given a trusted timestamp in December 2026 can remain usable in 2027 even if its code-signing certificate expires at the end of 2026.

The timestamp must be issued within the certificate's validity period; it cannot retroactively make an already expired certificate usable.
The script must remain unchanged, the timestamp must be valid, and the signer and TSA certificate chains must be trusted.
Certificate revocation, lifetime-signing restrictions and local execution policies still apply: a timestamp neither extends the certificate nor grants unconditional permission to run.
For more background, see Microsoft's [Prevent the signature from expiring](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.core/about/about_signing#prevent-the-signature-from-expiring).

> [!IMPORTANT]
> This implementation is not a qualified trust service and does not automatically provide public trust or regulatory compliance.

## 2. What it provides

| Feature | Description |
|---|---|
| Standard timestamp client support | RFC 3161-compatible clients such as SignTool and OpenSSL can request timestamps for digital signatures and document hashes. |
| Clock verification | Clock verification against configured NTP/NTS sources. |

## 3. Quick start

For a new host, complete [prerequisites](#5-prerequisites) and [installation](#6-installation) first.
With a configured HTTPS endpoint, OpenSSL and curl, request a timestamp and verify it:

```powershell
openssl ts -query -data document.pdf -sha256 -cert -out request.tsq
curl.exe --fail-with-body -H "Content-Type: application/timestamp-query" --data-binary "@request.tsq" https://tsa.example.test/tsa -o response.tsr
openssl ts -reply -in response.tsr -text
openssl ts -verify -queryfile request.tsq -in response.tsr -CAfile root-ca.pem -untrusted tsa-chain.pem
```

Replace the example hostname and supply your trusted root and TSA chain files.
The expected result is a granted timestamp reply and successful OpenSSL verification.
HTTP 200 alone does **not** prove issuance: an RFC 3161 rejection also uses HTTP 200.
OpenSSL is a client/verification tool, not a server-installation prerequisite.

**Alternatively, use Windows SignTool** (part of the Windows SDK): sign and timestamp a file in one step, or add a timestamp to a script that is already Authenticode-signed:

```powershell
# Sign and timestamp in one step
signtool sign /fd SHA256 /sha1 <code-signing-certificate-thumbprint> /tr https://tsa.example.test/tsa /td SHA256 script.ps1

# Timestamp an already signed file
signtool timestamp /tr https://tsa.example.test/tsa /td SHA256 script.signed.ps1

# Verify signature and timestamp
signtool verify /pa /v script.signed.ps1
```

`/tr` uses RFC 3161; `/td SHA256` sets the hash algorithm of the timestamp request and is required together with `/tr`.
The client must trust the TSA chain for `signtool verify` to succeed.
See [Client usage and protocol](#10-client-usage-and-protocol) for more details.

## 4. How it works

```mermaid
flowchart LR
    C["Anonymous client"] -->|"HTTPS POST /tsa"| S["Yeti.TimeStamping.Server<br/>Creates and verifies the signature"]
    T["Trusted NTP / NTS sources"] -->|"Parallel measurements"| M["Yeti.TimeStamping.ClockMonitor"]
    M -->|"Atomic write"| A["Local clock-attestation.json"]
    A -->|"Read and validate"| S
    S -->|"Locally verified RFC 3161 reply"| C
```

| Component | Role and boundary |
|---|---|
| `Yeti.TimeStamping.Server` | Validates requests, clock attestation and signing certificate; creates and verifies CMS signatures within the server service |
| `Yeti.TimeStamping.ClockMonitor` | Measures the same host's UTC clock; writes attestation only after an acceptable measurement/quorum |

Both installed services run as `NT AUTHORITY\LocalService`, with automatic startup and failure recovery.
Service-specific SIDs separate permissions: only the monitor writes attestation data, and only the server SID receives private-key access.
The server depends on the monitor.
See the [repository layout](code-map.md#repository-layout) for file responsibilities and runtime flows.

## 5. Prerequisites

- [ ] Windows on x64 or ARM64.
- [ ] A [TSA certificate](#8-certificates-and-key-access) for timestamp signing.
- [ ] A TLS certificate for HTTPS.
- [ ] A unique, operator-controlled policy OID, preferably allocated beneath your organization's **IANA-assigned Private Enterprise Number (PEN)**, for example `1.3.6.1.4.1.<PEN>.<Policy>`.
- [ ] Configured **Windows time synchronization**, independent of `Yeti.TimeStamping.ClockMonitor`.

Self-contained packages need **no SDK, compiler, NuGet access, OpenSSL or separately installed .NET runtime on the target**.
Installation itself performs no download; time probes and certificate/network dependencies still require the appropriate connectivity.
For source builds and development tools, use the [developer prerequisites](developer.md#prerequisites).

## 6. Installation

<a id="beide-windows-dienste-automatisch-installieren-oder-aktualisieren"></a>

1. Download the package matching your target architecture from [Releases](https://github.com/Kili69/yeti-time-stamping/releases):
   `yeti-time-stamping-win-x64.zip` or `yeti-time-stamping-win-arm64.zip`.
   Each successful `main` build publishes both installation ZIPs and SHA-256
   checksums as a versioned GitHub Release.
2. Extract the complete ZIP, for example to `C:\Packages\yeti-time-stamping`.
   It contains `Install-YetiTsa.ps1`, English/German READMEs and certificate guides, `LICENSE`, `Server` and `ClockMonitor`, including runtime dependencies, web assets and JSON templates.
   Certificates and private keys are never included.
3. Provision the certificates and review the time sources. Open an **administrative PowerShell** and inspect the help:

   ```powershell
   Set-Location C:\Packages\yeti-time-stamping
   Get-Help .\Install-YetiTsa.ps1 -Full
   ```

4. Preview a new installation. Replace the example OID with your own:

   ```powershell
   .\Install-YetiTsa.ps1 -WhatIf -NonInteractive -PolicyOid '1.3.6.1.4.1.55555.1'
   ```

5. Install using the same reviewed settings:

   ```powershell
   .\Install-YetiTsa.ps1 -NonInteractive `
       -PolicyOid '1.3.6.1.4.1.55555.1' `
       -InstallDirectory 'C:\Program Files\yeti-time-stamping' -Port 443
   ```

   Omit `-NonInteractive` for certificate confirmations and prompts for directories, port and sources.
   If `-PolicyOid` is omitted, the installer also requires entry of your own policy OID, without a default.
   New installations check NTP/NTS protocol responses without applying RTT, offset or uncertainty limits.
   Unavailable/invalid sources and measurements outside runtime limits produce warnings, not rollback.
   Both services start and the installer verifies the listener and TSA certificate access in the service context.
   Timestamp issuance stays blocked until the monitor obtains an acceptable measurement and quorum.
   Adjust sources in the data directory's `Config\ClockMonitor\appsettings.json` to meet RTT and other measurement limits, then restart the monitor.
6. Verify a real timestamp externally using the [quick-start commands](#3-quick-start).
   Review the **Application** Windows event log for both service names.

> [!TIP]
> `-WhatIf` checks prerequisites without changing files, services, event sources or ACLs.
> It still requires administrator rights, a published package and accessible certificate private keys.

The [installer](tools/Install-YetiTsa.ps1) supports these new-installation settings:

| Parameter | Description | Default |
|---|---|---|
| `-PolicyOid` | Operator-controlled TSA policy; required for a non-interactive new installation | None; prompted interactively when omitted |
| `-TsaCertificateThumbprint` | Explicit TSA selection; compatibility aliases `-CertificateThumbprint` and `-Thumbprint` | Suitable machine-trusted certificate with latest `NotAfter` |
| `-TlsCertificateThumbprint` | Separate HTTPS certificate | Interactive selection; non-interactive latest suitable `NotAfter` |
| `-InstallDirectory` | New local program directory | `%ProgramFiles%\yeti-time-stamping` |
| `-DataDirectory` | New, non-overlapping local configuration, attestation and default log directory | `%ProgramData%\yeti-time-stamping` |
| `-ProgramDirectory` | Published source directory containing both components | Installer directory |
| `-Port` | Listener port; alias `-HttpsPort` | HTTPS 443; HTTP 80 |
| `-Http` | Explicitly use HTTP instead of HTTPS, not an additional listener | Off |
| `-AllowedHosts` | Semicolon-separated HTTP host filter, not a firewall rule | `*` |
| `-NtpServer` / `-NtsServer` | Source lists; `@()` disables that protocol | NTP: `time.windows.com`, `time.nist.gov`; NTS: `time.cloudflare.com`, `nts.netnod.se` |
| `-NtpPort` / `-NtsPort` | NTP UDP / NTS-KE TCP port | 123 / 4460 |
| `-MinimumSources` / `-MinimumNtsSources` | Matching-source quorum / required NTS portion | 2 / 0 |
| `-NonInteractive` | Disable prompts and confirmations | Off |
| `-WhatIf` | Validate and preview without changes | Off |

Thumbprints are optional even for unattended installation. Invalid explicit selections fail rather than falling back.
The installer uses English prompts/help and clearly separates **TSA signing** from
**TLS/HTTPS** certificate selection. TSA candidates must pass machine-context
chain validation, including timestamping usage and revocation checks. Untrusted
candidates are skipped with their thumbprint and chain status; an explicitly
selected untrusted certificate is rejected. Configure verified CA certificates in
the machine's trusted-root/intermediate stores and allow required CRL/OCSP access.
The installer never imports trust anchors or bypasses validation failures.
The installer checks OID syntax, not ownership: use at least two decimal components without signs, spaces or leading zeros; first component 0, 1 or 2, second at most 39 when the first is 0 or 1.
The installed listener uses `ListenAddress: "*"` for all available IPv4/IPv6 addresses, as does the source template.
Installation and updates add descriptions for both services and maintain the
`Yeti.TimeStamping.Server.Inbound` Windows Firewall rule: inbound TCP on the
configured port, limited to the TSA executable/service, on all network profiles.
Restrict remote addresses/profiles as required; updates reset the profile to all.
Domain policy or upstream firewalls can still block access. Certificate trust
and W32Time are not configured.

For custom sources, replace the reserved example hostnames with real trusted sources:

```powershell
.\Install-YetiTsa.ps1 -NonInteractive -PolicyOid '1.3.6.1.4.1.55555.1' `
    -NtpServer 'ntp.example.test' `
    -NtsServer 'nts.example.test','backup-nts.example.test' `
    -MinimumSources 2 -MinimumNtsSources 1
```

Use `-NtpServer @()` for NTS-only, or `-NtsServer @()` for NTP-only.
Interactive source lists are comma-separated; `-` disables a protocol group.
Ports apply to each protocol's whole list; edit the monitor JSON afterward for per-source ports.
For explicit protected-network HTTP, use `-Http -Port 8080`; no TLS certificate is loaded and the TSA certificate is still required.

Existing target directories and occupied listener ports block a new installation.
Failures roll back newly registered services/event sources and private-key ACL changes; files remain for inspection and rollback errors are reported.
Framework-dependent published programs are also supported, but require installed .NET 10 and ASP.NET Core runtimes, which the installer checks.
For existing services, use [Update](developer.md#update), not the new-installation parameters.

### Uninstall

Run as administrator, using the installer script (no published binaries required):

```powershell
.\Install-YetiTsa.ps1 -Uninstall -WhatIf
.\Install-YetiTsa.ps1 -Uninstall
```

> [!CAUTION]
> Uninstall permanently deletes both services, their programs, configuration,
> attestation data, log directories and update backups. It also removes the managed
> firewall rule, event sources and server-SID private-key grants. Certificates,
> private keys and existing Application event log entries are retained.

Review the listed paths and type `YES` to confirm. `-NonInteractive` skips this
confirmation. Paths come from service registrations and installed configuration;
do not supply installation settings such as `-Port` or `-DataDirectory`.
If services were already removed, supply the original `-InstallDirectory`.
The installed configuration must still exist; missing certificates produce an
explicit warning when key-permission cleanup is impossible.
Protected directories, Git repositories and junction/symlink trees are rejected.
Deletions are not rolled back; inspect any error and remaining paths before retrying.

<details>
<summary><b>Manual clock-monitor registration</b></summary>

Prefer the installer above for coordinated service and key permissions.
For a manual monitor installation, copy published files to `C:\Services\yeti-time-stamping\ClockMonitor`.
Copy the JSON template to `%ProgramData%\yeti-time-stamping\Config\ClockMonitor\appsettings.json`
and restrict its directory to administrators/SYSTEM write and monitor read access.
Protect the program directory and locator the same way, and grant the monitor
read/traverse access to the configuration root.
Create/restrict the local attestation directory yourself.
Match the server and monitor paths; grant monitor write and server read access.
Create a separate protected log directory and grant the monitor write access to it.
Ensure the required runtime is installed for framework-dependent output.
Then run in an administrative PowerShell:

```powershell
if (-not [System.Diagnostics.EventLog]::SourceExists('Yeti.TimeStamping.ClockMonitor')) {
    [System.Diagnostics.EventLog]::CreateEventSource('Yeti.TimeStamping.ClockMonitor', 'Application')
}
[IO.File]::WriteAllText('C:\Services\yeti-time-stamping\configuration-directory.txt', 'C:\ProgramData\yeti-time-stamping\Config')
sc.exe create Yeti.TimeStamping.ClockMonitor binPath= '"C:\Services\yeti-time-stamping\ClockMonitor\Yeti.TimeStamping.ClockMonitor.exe"' start= auto obj= 'NT AUTHORITY\LocalService'
sc.exe sidtype Yeti.TimeStamping.ClockMonitor unrestricted
sc.exe failure Yeti.TimeStamping.ClockMonitor reset= 86400 actions= restart/5000/restart/15000/restart/60000
sc.exe start Yeti.TimeStamping.ClockMonitor
sc.exe query Yeti.TimeStamping.ClockMonitor
```

Provision configuration/file permissions and DNS/UDP/NTS access before starting.
This only registers the monitor; it is not a complete server installation.
For console development and source builds, see [Clock monitor](developer.md#clock-monitor).

</details>

## 7. Configuration

Application settings come **only from the required `appsettings.json`** for each process.
The installed default paths are:

```text
C:\ProgramData\yeti-time-stamping\Config\Server\appsettings.json
C:\ProgramData\yeti-time-stamping\Config\ClockMonitor\appsettings.json
```

`-DataDirectory` relocates this `Config` tree together with the attestation and default logs.
Only administrators/SYSTEM can change configuration; each service can read its own
protected configuration directory, not modify it or read the other service's JSON.
The installer stores only a protected `configuration-directory.txt` path locator in
the program directory; do not edit the package templates to change an installed service.
Updates preserve JSON bytes and migrate the old executable-directory layout once.
An existing migration target is never overwritten. Without a locator, Windows services
fail to start rather than use package defaults. Source/console development without
an installed locator retains the server content-root and monitor executable-directory JSON.
Missing or malformed JSON prevents startup. **Restart the affected service after every change**; live reload is disabled.

Environment variables, User Secrets, command-line values and `appsettings.*.json` do not override these application settings.
Host environment selection, such as `ASPNETCORE_ENVIRONMENT`, remains a .NET host concern.
Keep operator write access restricted and grant services only the access they need; do not put secrets or private keys in the repository.

| # | Step | Where | Required |
|---|---|---|---|
| 1 | Set TSA certificate and policy | Server `Timestamping` | Yes |
| 2 | Select protocol, port, address, TLS certificate and allowed hosts | Server `WebServer` / `AllowedHosts` | Yes; TLS only for HTTPS |
| 3 | Match absolute attestation paths | Server `Timestamping` / monitor `ClockMonitor` | Yes |
| 4 | Choose sources, quorum and measurement limits | Monitor `ClockMonitor` | Yes |
| 5 | Align maximum age with interval/timeouts and restrict ACLs | Both processes and local directories | Yes |
| 6 | Review bans, request limits, restart and verify externally | Server and operational checks | Before exposure |

The [server template](src/Yeti.TimeStamping.Server/appsettings.json) contains these settings.
Colon notation below means nested JSON objects; escape backslashes as `\\` inside JSON paths.

| JSON key | Meaning and default |
|---|---|
| `Timestamping:CertificateThumbprint` | Empty in the template; configure 40 hex characters without spaces. SHA-1 selects the certificate, not the signing algorithm |
| `Timestamping:CertificateStoreName` | Store name; `My` |
| `Timestamping:CertificateStoreLocation` | `LocalMachine`, including the source template and installer; suitable for `LocalService` with private-key permission |
| `Timestamping:PolicyOid` | Operator-controlled policy OID; no usable production default |
| `Timestamping:ClockAttestationPath` | Absolute local path matching the monitor |
| `Timestamping:ClockAttestationMaxAgeSeconds` | Maximum age; 90 seconds |
| `Timestamping:MaximumClockOffsetMilliseconds` | Maximum absolute offset; 500 ms |
| `Timestamping:RequestsPerMinute` | Global `/tsa` limit per instance; 60 |
| `Timestamping:ClientRequestIntervalSeconds` | Cooldown after an admitted request completes; 10 seconds |
| `Timestamping:BannedIpAddressesOrRanges` | IPv4/IPv6 addresses or canonical CIDR networks; empty list |
| `WebServer:Protocol` | Exactly one `https` (default) or explicit `http` listener |
| `WebServer:Port` | 1-65535; absent value uses HTTPS 443 / HTTP 80; source template explicitly uses 7102 |
| `WebServer:ListenAddress` | `*` by default: all available IPv4/IPv6 interfaces; an explicit IP restricts binding |
| `WebServer:CertificateThumbprint` | Empty by default; optional TLS selection in `LocalMachine\My`, otherwise latest suitable `NotAfter` |
| `WebServer:PageTitle` | Heading and browser title as plain text; `Digital Time Stamping` |
| `WebServer:BackgroundColor` | Solid page background as hex color (`#RGB` or `#RRGGBB`); `#eaf4ff` (light blue). Text colors switch automatically between light and dark backgrounds |
| `WebServer:BackgroundImagePath` | Empty by default (no image); optional absolute local path to an existing image, such as PNG, JPEG, SVG or WebP, drawn over the background color |
| `WebServer:HeaderLogoPath` | Empty by default (no logo); optional absolute local image path shown at the right end of the header bar |
| `AllowedHosts` | Semicolon-separated accepted hostnames; default `*` allows every host header, not just trusted clients |

### Website appearance

The page has a header bar (clock image on the left, optional custom logo and a clock-with-stamp
illustration on the right), a sticky section navigation, a short TSA description with its RFC compliance statement, the TSA certificate, the
RFC 3161 interface usage, the TSA policy and data protection, and the Yeti footer with
the product version. A side panel at the right edge shows the current time in UTC and
in the browser's local time zone; it uses a small same-origin script (`script-src 'self'`).

Edit the existing `WebServer` object in the installed server configuration, for example:

```json
"PageTitle": "Example TSA",
"BackgroundColor": "#14202e",
"HeaderLogoPath": "C:\\ProgramData\\yeti-time-stamping\\Config\\Server\\logo.png",
"BackgroundImagePath": ""
```

Copy your images to those paths and allow the server service SID to read them, with
write access restricted to administrators/SYSTEM. The protected server configuration
directory already supplies those permissions. Restart `Yeti.TimeStamping.Server`.
Use empty image paths to remove the images. Invalid titles or colors, missing
images, relative/UNC paths and non-image extensions prevent startup.
The images are public at `/background-image` and `/header-logo`; their directory and
local paths are not published. No external image host or inline CSS is enabled. Keep
custom images outside the program directory so updates preserve them.

### Logging

Both Windows services write **Information, Warning, Error and Critical** messages to
**Windows Logs > Application**, using `Yeti.TimeStamping.Server` and
`Yeti.TimeStamping.ClockMonitor` as event sources. The installer registers these sources.
Console runs do not write Windows events.
Windows event messages contain only the application message and exception details;
the source, event ID and severity remain event metadata. Category and HTTP tracing
scopes are not repeated in the message.

The clock monitor emits Windows events only for startup/shutdown and state
changes: attestation availability, source failures/recovery and crossing the
100-ms warning thresholds in either direction. Repeated failures and routine
measurements stay in the Debug file log. The server emits startup/shutdown,
warnings/errors and one Information event for each successfully signed timestamp
response. TLS selection and framework Information messages stay in the file log.

| Service | Event IDs | Meaning |
|---|---|---|
| Clock monitor | `1000` / `1001` | Started / stopped |
| Clock monitor | `1003` | Attestation available initially or after recovery |
| Clock monitor | `1100` / `1101` | Absolute offset above 100 ms / recovered |
| Clock monitor | `1102` / `1103` | Round trip above 100 ms / recovered |
| Clock monitor | `1200` / `1202` | Attestation unavailable / invalidation failed critically |
| Clock monitor | `1301` / `1302` | Source failed / recovered |
| Server | `2000` / `2001` | Started / stopped |
| Server | `2100` | Timestamp issued, including hash algorithm, full message imprint and token UTC time; not proof of client-side file signing |
| Server | `2200` / `2201` / `2202` | Invalid language header / missing source IP / admission capacity exhausted |
| Server | `2203` / `2204` | Attestation read failed / timestamp issuance blocked |
| Server | `2205` / `2206` | Timestamp signing failed / public certificate unavailable |

Event `2100` records the message imprint actually timestamped, not a separately
computed file hash. For Authenticode this is the hash of the signature value.
RFC 3161 does not transmit a filename; none is inferred or logged. The TSA time
matches the signed token's millisecond precision, rather than the log-write time.

Both services also write **Debug and higher** messages to UTF-8 files, including UTC
timestamps, event IDs, categories and exception details. See the
[developer guide](developer.md#service-logging) for Debug-only event IDs:

| Service | Default `Logging:File:Path` |
|---|---|
| Server | `%ProgramData%\yeti-time-stamping\Logs\Server\server.log` |
| Clock monitor | `%ProgramData%\yeti-time-stamping\Logs\ClockMonitor\clock-monitor.log` |

The active `.log` never grows beyond **1 MiB (1,048,576 bytes)**. Before it would
overflow, its contents are copied to the same filename with extension `.save`,
replacing the previous backup, and the active file is emptied. An oversized
individual entry is split on UTF-8 character boundaries. Only the current file
and one backup are retained; this is diagnostic logging, not an archival audit trail.

Set `Logging:File:Path` in each service's existing `appsettings.json` to an absolute
local `.log` path, then restart. Environment variables inside this path are expanded.
For example, merge this into the server's existing `Logging` object:

```json
"File": {
  "Path": "D:\\YetiLogs\\Server\\server.log",
  "LogLevel": {
    "Default": "Debug"
  }
}
```

Each service needs its own dedicated directory. The installer provisions protected
directories and grants only the corresponding service SID write access; the server's
attestation access remains read-only. For new installations, `-DataDirectory` also
relocates the default log subdirectories; explicitly customized log paths are preserved.
When changing a deployed path manually, provision its directory/ACLs before restarting.
Invalid paths or write/rotation errors are reported rather than silently discarding logs.

### IP bans and request admission

Example properties inside the existing `Timestamping` object:

```json
"ClientRequestIntervalSeconds": 10,
"BannedIpAddressesOrRanges": [
  "192.0.2.5",
  "198.51.100.0/24",
  "2001:db8::/32"
]
```

Bans cover the whole server, including the public page and health endpoint, returning HTTP 403 before global rate limiting.
CIDR entries must identify the network, for example `192.0.2.0/24`, not `192.0.2.5/24`; invalid entries prevent startup.
IPv4-mapped IPv6 peers are handled as IPv4.

Client identity is the **direct peer IP** (IPv6 clients are tracked per /64), not `Forwarded` or `X-Forwarded-For`.
Clients behind the same NAT share a cooldown. Trusted reverse-proxy handling is not enabled automatically.
Only one admitted `/tsa` request per IP may run at a time; the cooldown starts on completion, including protocol, transport or signing failures.
HTTP 429 includes `Retry-After`; rejected retries do not extend the cooldown, and there is no queue.
Timing uses a monotonic clock.

Client state is in-memory, capped at 10,000 entries, with expired inactive entries removed as needed.
When full, the oldest completed cooldown is evicted; new clients receive HTTP 503 only if all entries are running requests. Restarting clears cooldowns, not file-based bans.
The global minute limit remains additional and per-instance and is charged only for requests that passed validation and reach signing; these controls do not replace edge or distributed DDoS protection.

<a id="clock-monitor-konfigurieren"></a>

### Clock-monitor configuration

Edit the installed data directory's `Config\ClockMonitor\appsettings.json`.
The [monitor template](src/Yeti.TimeStamping.ClockMonitor/appsettings.json) supplies defaults for new installations only.
The template lists `time.windows.com` first and `time.nist.gov` second for NTP.
NTS remains separate and lists `time.cloudflare.com` first and `nts.netnod.se` second; review the [Cloudflare](https://developers.cloudflare.com/time-services/nts/) and [Netnod](https://www.netnod.se/netnod-time/how-to-use-nts) service information and deliberately approve or replace the sources before use.
Allow outbound NTS-KE TCP port 4460 and the negotiated UDP endpoints; Netnod currently uses UDP port 4123.
Sources are queried in parallel, not as an ordered failover chain. The legacy single-NTP default is `time.windows.com`.
Without an acceptable source quorum, timestamp issuance remains blocked; there is no fabricated replacement measurement.
New installations retain both services and warn instead of rolling back for source or measurement-limit failures.

| Key under `ClockMonitor` | Meaning and default |
|---|---|
| `NtpServer` / `NtpPort` | Legacy single NTP source / UDP port 123; used only without entries in `Sources` |
| `Sources` | Up to 16 distinct protocol/host combinations; a nonempty list fully replaces the single source |
| `Sources[].Protocol` / `Sources[].Server` | `ntp` or `nts`, and hostname/IP; NTS uses the TLS-authenticated NTS-KE host |
| `Sources[].Port` | Optional; NTP UDP 123 or NTS-KE TCP 4460; NTS negotiates its UDP endpoint |
| `MinimumSources` | Matching successful sources; 2 |
| `MinimumNtsSources` | Required NTS portion; 0, so NTS is not mandatory |
| `AttestationPath` | Absolute local file path matching the server |
| `IntervalSeconds` | Pause after a completed check; 60 seconds, allowed 5-1800 |
| `TimeoutSeconds` | Whole per-source operation, including DNS/TLS/UDP; 3 seconds |
| `MaximumClockOffsetMilliseconds` | Absolute offset including uncertainty; 500 ms |
| `MaximumRoundTripMilliseconds` | Network round trip excluding server processing; 500 ms |
| `MaximumRootDistanceMilliseconds` | Root-delay/dispersion/network uncertainty limit; 500 ms |

Successful checks log separate warnings when the absolute clock offset or network round trip first exceeds 100 ms.
Unchanged warnings do not repeat in Windows events; returning within the threshold logs recovery.
Exactly 100 ms does not warn. Warnings do not block issuance while all acceptance checks pass;
the default budget for absolute offset plus uncertainty remains 500 ms.
New installations copy these defaults from the package. Updates preserve explicitly configured limits;
review existing monitor configuration before changing them.

Sources run in parallel. Successful offset intervals, including root distance, must overlap in one unambiguous quorum region.
Its midpoint/half-width determine offset/uncertainty; disjoint sufficient quorums are rejected.
The oldest participating measurement determines attestation age.
Set the server's maximum age to at least `IntervalSeconds + 2 * TimeoutSeconds` for parallel sources, or `IntervalSeconds + TimeoutSeconds` for a single source; the installer checks this lower bound.
The defaults are a 60-second pause and a 90-second maximum age, leaving measurement
and scheduling headroom. Updates preserve existing values: to change the cadence,
edit `ClockMonitor:IntervalSeconds` and the matching server maximum age in the
installed JSON files, then restart both services. Explicit shorter intervals remain supported.
Impossible quorums and duplicate protocol/host pairs prevent startup; outliers and failures are logged individually.

> [!WARNING]
> Defaults require two matching probes, **not two independent clocks**: NTP and NTS on the same host count separately.
> The four default probes target four hostnames, and an NTP-only quorum is permitted.
> Choose independent operators/networks and set `MinimumNtsSources` to at least `1` when authentication must be required.

Two NTP sources, two NTS sources or a mixed pair may satisfy the default quorum.
For one NTS source set `MinimumSources` to `1`.
An empty/absent `Sources` list uses legacy single-NTP operation, where quorum settings do not apply.

<details>
<summary><b>Measurement validation and NTS behavior</b></summary>

Measurements validate NTP version/server mode, stratum, request association, timestamps, round trip and uncertainty.
Unsynchronized sources, announced leap seconds and clock jumps over 10 ms during a query are rejected.
Classic NTP v3/v4 accepts only 48-byte replies and is **not cryptographically authenticated**; MACs and arbitrary extensions are unsupported.
Use it only on a protected network.

NTS implements [RFC 8915](https://www.rfc-editor.org/rfc/rfc8915): TLS 1.3 with ALPN `ntske/1`, TLS-exporter keys, AES-SIV-CMAC-256, random 32-byte request IDs, authenticated NTPv4 and renewed cookies.
Unauthenticated/replayed responses and invalid TLS certificates never count as NTS; an NTS source does not silently downgrade.
Other configured NTP sources may still satisfy the quorum unless `MinimumNtsSources` forbids it.

The NTS-KE certificate must match the host, be time-valid and suitable for Server Authentication.
Trust comes from the service account's OS certificate store; servers must send intermediates.
Automatic certificate downloads and online revocation queries are disabled to bound measurement time, so compromised-certificate blocking is an operational responsibility.
The host clock must already be sufficiently correct for TLS validation; there is no validity bypass.
NTS authenticates a source, not its clock correctness or resistance to network delay.

Keys and cookies stay in memory and disappear at shutdown.
Successful probes renew cookies without another TLS connection.
After failures, NTS-KE retries use exponential backoff: at least 10 seconds, factor 1.5, maximum 5 days.
Allow DNS, NTP UDP, NTS-KE TCP and the negotiated UDP endpoint through the network.

</details>

The monitor flushes a temporary file in the same directory and atomically replaces the attestation.
It invalidates existing attestation at startup, on measurement/write failure and during controlled shutdown.
Failure to invalidate is logged as critical and stops processing; a crash may leave a file that the server rejects once its maximum age expires.
Choose age/offset bounds no looser than operations require.
Only one writer may own an attestation path; its `.lock` file remains after shutdown but is no longer locked.
Do not delete that lock file while running.

## 8. Certificates and key access

### TSA signing certificate

The [TSA certificate guide](README-TSA-CERTIFICATES.md) covers standalone and
enterprise AD CS enrollment with a machine-context key in `LocalMachine\My`.

1. Create a dedicated RSA key of at least 2048 bits, preferably 3072, on the target host; prefer a non-exportable key.
   Submit a CSR to your CA and associate the issued certificate with the local private key.
2. Require exactly **one critical EKU**, `id-kp-timeStamping` (`1.3.6.1.5.5.7.3.8`), `KeyUsage` permitting `digitalSignature`, and a non-CA certificate.
   General TLS certificates, extra EKUs and noncritical timestamping EKUs are rejected.
3. For services, prefer `LocalMachine\My`. Grant the server's service SID access to the private key.
   `CurrentUser` means the running service account, not the signed-in administrator.
   The installer supports Microsoft Software Key Storage Provider CNG keys and file-backed RSA CSP keys.
   It rejects automatic ACL handling for hardware/HSM/other providers; those need a separately prepared provider-specific deployment.
4. Configure the explicit thumbprint and your policy OID. There is no signing-certificate fallback.
   Missing/invalid certificates, inaccessible keys and missing RSA private keys block issuance; access failures are logged.
5. Publish the chain and trust anchor separately. With `certReq=true`, replies include the TSA leaf certificate, not automatically the full CA chain.

The certificate is cached per process; validity is checked before each signature.
For rotation, validate the replacement, update the thumbprint/permissions and restart instances.
Removing a certificate from the store alone does not revoke a key already opened by a running process.
For compromise, stop the service and revoke key access. Independent CA revocation checking is not implemented.
Non-exportability must be enforced during key creation and by the provider, not by this application.
The self-signed test signer exists only in the test project and is not registered in production.

### HTTPS certificate

TLS and TSA certificates are separate identities.
HTTPS uses a currently valid non-CA certificate in `LocalMachine\My`, with a private key and Server Authentication EKU; supported keys are RSA of at least 2048 bits or ECDSA of at least 256 bits.
Its SAN/DNS name and chain must match what clients trust.
Without an explicit TLS thumbprint, the service chooses the suitable certificate with the latest `NotAfter`.
An invalid explicit selection or inaccessible selected key aborts startup: no certificate or HTTP fallback.

Selection happens at startup. After rotation, grant the server SID access to the new key and restart; the running service never changes key ACLs itself.
The installer records its selected TSA and TLS thumbprints in the respective JSON sections.
Clear the TLS thumbprint only if you intentionally want automatic selection and have prepared the corresponding permissions.
For explicit HTTP set `WebServer.Protocol` to `http` and configure the port; there is no second listener or redirect.
Legacy `Kestrel:Endpoints`, `Kestrel:Certificates` and `Tls:CertificateThumbprint` settings must be migrated to `WebServer`.

## 9. Reliable time

The monitor **measures the host clock; it does not set it or configure W32Time**.
A measurement proves the observed offset, not W32Time's internal state or configured source.
Run both processes on the same host and independently maintain trustworthy synchronization.
Never generate attestations with a timer that merely writes the current time.

The local handoff has this schema; the historical timestamp is illustrative, not a usable attestation:

```json
{
  "CheckedAtUtc": "2026-11-11T12:00:00Z",
  "OffsetMilliseconds": 12.5,
  "MinimumSources": 2,
  "Sources": [
    { "Protocol": "ntp", "Server": "time.windows.com", "Port": 123 },
    { "Protocol": "nts", "Server": "time.cloudflare.com", "Port": 4460 }
  ]
}
```

Positive offset means the host clock is ahead of the source.
Missing `CheckedAtUtc`/`OffsetMilliseconds`, future/stale timestamps or excessive offset cause `timeNotAvailable`.
`MinimumSources` and `Sources` are informational: the monitor copies them from its
`ClockMonitor` configuration so the public home page can list the reference time sources.
Each source may carry `OffsetMilliseconds`, `RoundTripMilliseconds`, `UncertaintyMilliseconds` and `InQuorum`
from the latest measurement (null for a source that did not answer); the server publishes them anonymously at
`/clock-status`, and the home page shows them live below the clock.
Only the monitor may write this file; the server needs read access only.

## 10. Client usage and protocol

The [quick start](#3-quick-start) demonstrates independent OpenSSL verification.
For an already Authenticode-signed PowerShell script, Windows SDK SignTool can add a timestamp without executing the script:

```powershell
signtool timestamp /tr https://tsa.example.test/tsa /td SHA256 script.signed.ps1
signtool verify /pa /v script.signed.ps1
Get-AuthenticodeSignature -LiteralPath .\script.signed.ps1 | Format-List Status, SignerCertificate, TimeStamperCertificate
```

Back up the original before modifying an existing signature, and ensure the client trusts the TSA chain.
For a loopback-only HTTP test, explicitly configure `WebServer.Protocol: "http"`, `WebServer.Port: 5167` and `WebServer.ListenAddress: "127.0.0.1"`, then use `http://localhost:5167/tsa`.
That listener is not enabled by default and is not a recommendation for external HTTP.

- Imprints: SHA-256/384/512; CMS signature: RSA PKCS#1 v1.5 / SHA-256.
- Strict request validation checks version, complete decoding, hash length, policy and extensions; all unknown extensions are rejected, even noncritical ones. Nonce and `certReq` are honored.
- Protocol rejection: DER `TimeStampResp`, status `rejection`, matching `failInfo`, no token, HTTP 200 and `application/timestamp-reply`.
- Transport failures are not timestamp replies: HTTP 413 over 16 KiB, 415 for incorrect content type, 429 for rate/cooldown rejection, 403 for banned IPs and 503 for exhausted client-state capacity.
- `genTime` is UTC with millisecond resolution. No `accuracy` guarantee or `ordering=true` is asserted.
- Positive random serial numbers have up to 160 bits; uniqueness is probabilistic. Strict global sequencing would require a transactional cross-instance serial-number store before production.
- `/health/live` proves process liveness only. Monitor time sources, certificates and key access, and externally verify real requests for readiness.

## 11. Troubleshooting

| Symptom | Likely cause | Action |
|---|---|---|
| HTTP 200 but no token | RFC 3161 rejection | Decode `response.tsr` with `openssl ts -reply -text`; inspect status/`failInfo` |
| `timeNotAvailable` | Missing, stale, future or out-of-bounds attestation | Check monitor events, source reachability/quorum, shared path, ACLs and host synchronization |
| Installation completes with clock-source warnings | Invalid/unreachable sources or RTT/offset/uncertainty outside runtime limits | Correct sources in the data directory's `Config\ClockMonitor\appsettings.json` and restart the monitor; services remain installed, but issuance stays blocked until clock checks pass |
| Monitor stops processing | Cannot invalidate attestation or acquire writer ownership | Correct directory permissions; stop competing writers; do not remove an active lock |
| HTTPS startup fails | Missing/unsuitable TLS certificate or inaccessible private key | Check `LocalMachine\My`, EKU, validity, explicit thumbprint and server SID key rights |
| TCP connection to the TSA port fails | Missing listener, local/domain firewall policy or upstream filtering | Check `Get-NetTCPConnection -State Listen -LocalPort 443` locally (adapt port); inspect `Get-NetFirewallRule -Name Yeti.TimeStamping.Server.Inbound` and network policy; older installations need the updated installer |
| Signing fails | Invalid TSA EKU/key/policy, expiry or missing key access | Check dedicated certificate rules, OID and server events; restart after rotation |
| HTTP 403 / 429 / 503 | IP ban / cooldown or global limit / client-state capacity | Review direct peer IP, canonical CIDRs, `Retry-After` and edge rate limits |
| Settings appear ignored | Wrong JSON file or unsupported override | Edit the deployed process's `appsettings.json`, then restart |
| Unattended new install rejects OID | `-PolicyOid` absent or invalid | Supply your own valid policy; omit configuration parameters for an existing-service update |
| New install/update fails before changes | Existing target, busy port, legacy/partial installation or unsupported provider | Read the explicit installer error and correct the prerequisite; do not bypass validation |
| Liveness is healthy but timestamps fail | Liveness is not readiness | Verify a real RFC 3161 response and monitor certificate/clock readiness |

Read **Windows Event Viewer > Windows Logs > Application**, using the two service names as sources.
Console runs print measurement results/errors; development instructions are in [Run locally](developer.md#run-locally).

## 12. Security and limitations

- **HTTPS:** HTTPS protects timestamp requests in transit. Explicit HTTP is intended only for protected local tests or a backend behind a trusted TLS ingress. There is no automatic HTTP-to-HTTPS redirect.
- **Host and network restrictions:** `AllowedHosts` restricts accepted HTTP hostnames, not client IP addresses. The permissive `*` host/listener defaults are not network access controls; restricted host lists, listener bindings, firewall rules and IP bans define deployment exposure. A backend HTTP port is not intended for public exposure.
- **Reverse proxies:** Arbitrary forwarded headers are not trusted. Trusted-proxy handling requires separate configuration; the application uses the direct peer IP for client identification.
- **Access permissions:** The security model relies on restricted configuration writes and private-key access. Service-specific SIDs separate monitor write access from server read/signing access; broad LocalService permissions weaken this boundary.
- **Certificate and key lifecycle:** Certificate renewal, revocation, compromise response, backup/recovery and provider-side key protection remain deployment responsibilities. Builds and CI do not create production TSA certificates or credentials.
- **Availability:** In-memory rate limits apply to one instance and do not replace edge/global rate limits or DDoS protection. Clock/source outages can prevent timestamp issuance; operational monitoring and alerting remain external concerns.
- **Data protection:** Successful issuance logs the hash algorithm, full submitted message imprint and signed TSA UTC time in event `2100` and the file log. Documents, filenames, complete request bodies, nonces and tokens are not logged. Framework diagnostic file logs can contain URLs, IP addresses and other connection metadata; log access and retention are therefore restricted operational concerns. Infrastructure/network components may retain additional metadata; anonymous access does not imply unobservability.
- **Host-clock boundary:** The monitor measures the clock of the host on which it runs. Another VM's attestation or an uncontrolled sidecar cannot prove that host's time. A container is limited to read-only access to its own host's attestation; managed hosting without host-clock access is not covered.
- **Trust and compliance:** TSA policy, privacy, retention, certificate status and trust chains depend on the deployment. This implementation is not a qualified timestamp service and replaces neither a conformity assessment nor an HSM audit.

## 13. Contributing and support

The project is managed entirely through [GitHub Issues](https://github.com/Kili69/yeti-time-stamping/issues): bug reports, feature requests, questions and support requests are filed and discussed there as issues.
Before opening an issue, check whether a matching one already exists. Include the version (shown on the service's home page), the Windows version, the installation type, expected and actual behavior, and relevant excerpts from the **Application** Windows event log.
Changes to source code or documentation are submitted as pull requests linked to the corresponding issue.
For development, source builds, tests and packaging, start with the [developer guide](developer.md#build-and-test) and its [contribution checklist](developer.md#contribution-checklist).
The [code reference](code-map.md) maps components and tests instead of duplicating them here.
Never include keys, request payloads or sensitive operational details in issues, pull requests or log excerpts.

## 14. Further documentation

- [TSA certificates](README-TSA-CERTIFICATES.md) - Standalone and enterprise CA issuance, machine-key storage, verification and service permissions.
- [developer.md](developer.md) - Developer guide: architecture, data flows, interfaces, security, operations and tests.
- [Public status page](developer.md#public-status-page) - Displayed certificate facts and language selection.
- [Update](developer.md#update) - Update procedure, preserved configuration and rollback.
- [Code reference](code-map.md) - Purpose and relationships of source, script, infrastructure and test files.
- [changelog.md](changelog.md) - Notable changes, version history and migration notes.

## 15. License

This project's source code, documentation and project-owned assets are licensed under the [Apache License 2.0](LICENSE) (`Apache-2.0`).
Third-party components remain subject to their respective licenses.
