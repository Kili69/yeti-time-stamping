# yeti-time-stamping

[**English**](README.md) | [Deutsch](readme-de.md)

<p align="center"><img src="./src/Yeti.TimeStamping.Server/wwwroot/images/yeti-logo.png" alt="yeti-time-stamping Logo" width="180"></p>
<p align="center"><strong>Anonymous RFC 3161 timestamps for Windows, signed through the local certificate store.</strong></p>
<p align="center"><a href="#12-update"><img src="https://img.shields.io/badge/version%20format-1.yyyyMMddNN-0A66C2" alt="Component version format 1.yyyyMMddNN"></a> <img src="https://img.shields.io/badge/platform-Windows-0078D4" alt="Windows"> <img src="https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white" alt=".NET 10"> <img src="https://img.shields.io/badge/PowerShell-5.1%20%2F%207-5391FE?logo=powershell&logoColor=white" alt="Windows PowerShell 5.1 or PowerShell 7"></p>
<p align="center">C# · ASP.NET Core · .NET 10 · PowerShell · Windows Services</p>

---

<p align="center"><a href="https://buymeacoffee.com/andreaslmuz"><img src="https://img.shields.io/badge/%E2%98%95-Buy_me_a_coffee-FFDD00?style=for-the-badge&logoColor=000000" alt="Buy me a coffee"></a></p>

<br>

## In this article

<p align="center"><a href="#3-quick-start">Quick start</a> &bull; <a href="#4-how-it-works">Architecture</a> &bull; <a href="#5-prerequisites">Prerequisites</a> &bull; <a href="#6-installation">Installation</a> &bull; <a href="#7-configuration">Configuration</a> &bull; <a href="#9-reliable-time">Time sources</a> &bull; <a href="#12-update">Update</a> &bull; <a href="#13-troubleshooting">Troubleshooting</a> &bull; <a href="#16-further-documentation">Documentation</a></p>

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
11. [Public status page](#11-public-status-page)
12. [Update](#12-update)
13. [Troubleshooting](#13-troubleshooting)
14. [Security and limitations](#14-security-and-limitations)
15. [Contributing and support](#15-contributing-and-support)
16. [Further documentation](#16-further-documentation)
17. [License](#17-license)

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

### Install both Windows services

1. Obtain the package matching your target architecture from your build/release process:
   `yeti-time-stamping-win-x64.zip` or `yeti-time-stamping-win-arm64.zip`.
   Package creation is documented in [Publish and package](developer.md#publish-and-package); CI does not automatically create GitHub Releases.
2. Extract the complete ZIP, for example to `C:\Packages\yeti-time-stamping`.
   It contains `Install-YetiTsa.ps1`, `README.md`, `Server` and `ClockMonitor`, including runtime dependencies, web assets and JSON templates.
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
   The installer waits for a valid attestation, then checks the listener and TSA certificate access in the service context.
6. Verify a real timestamp externally using the [quick-start commands](#3-quick-start).
   Review the **Application** Windows event log for both service names.

> [!TIP]
> `-WhatIf` checks prerequisites without changing files, services, event sources or ACLs.
> It still requires administrator rights, a published package and accessible certificate private keys.

The [installer](tools/Install-YetiTsa.ps1) supports these new-installation settings:

| Parameter | Description | Default |
|---|---|---|
| `-PolicyOid` | Operator-controlled TSA policy; required for a non-interactive new installation | Interactive mode may retain a valid package value |
| `-CertificateThumbprint` | Explicit TSA selection; alias `-Thumbprint` | Suitable certificate with latest `NotAfter` |
| `-TlsCertificateThumbprint` | Separate HTTPS certificate | Interactive selection; non-interactive latest suitable `NotAfter` |
| `-InstallDirectory` | New local program directory | `%ProgramFiles%\yeti-time-stamping` |
| `-DataDirectory` | New, non-overlapping local attestation directory | `%ProgramData%\yeti-time-stamping` |
| `-ProgramDirectory` | Published source directory containing both components | Installer directory |
| `-Port` | Listener port; alias `-HttpsPort` | HTTPS 443; HTTP 80 |
| `-Http` | Explicitly use HTTP instead of HTTPS, not an additional listener | Off |
| `-AllowedHosts` | Semicolon-separated HTTP host filter, not a firewall rule | `*` |
| `-NtpServer` / `-NtsServer` | Source lists; `@()` disables that protocol | `ptbtime1.ptb.de` through `ptbtime4.ptb.de` for each |
| `-NtpPort` / `-NtsPort` | NTP UDP / NTS-KE TCP port | 123 / 4460 |
| `-MinimumSources` / `-MinimumNtsSources` | Matching-source quorum / required NTS portion | 2 / 0 |
| `-NonInteractive` | Disable prompts and confirmations | Off |
| `-WhatIf` | Validate and preview without changes | Off |

Thumbprints are optional even for unattended installation. Invalid explicit selections fail rather than falling back.
The installer checks OID syntax, not ownership: use at least two decimal components without signs, spaces or leading zeros; first component 0, 1 or 2, second at most 39 when the first is 0 or 1.
The installed listener binds `0.0.0.0`; it does not retain the development loopback endpoint.
It does not configure firewall rules, certificate trust or W32Time.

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
For existing services, use [Update](#12-update), not the new-installation parameters.

<details>
<summary><b>Manual clock-monitor registration</b></summary>

Prefer the installer above for coordinated service and key permissions.
For a manual monitor installation, copy published files to `C:\Services\Yeti.TimeStamping.ClockMonitor`, configure its JSON, and create/restrict the local attestation directory yourself.
Match the server and monitor paths; grant monitor write and server read access.
Ensure the required runtime is installed for framework-dependent output.
Then run in an administrative PowerShell:

```powershell
if (-not [System.Diagnostics.EventLog]::SourceExists('Yeti.TimeStamping.ClockMonitor')) {
    [System.Diagnostics.EventLog]::CreateEventSource('Yeti.TimeStamping.ClockMonitor', 'Application')
}
sc.exe create Yeti.TimeStamping.ClockMonitor binPath= '"C:\Services\Yeti.TimeStamping.ClockMonitor\Yeti.TimeStamping.ClockMonitor.exe"' start= auto obj= 'NT AUTHORITY\LocalService'
sc.exe failure Yeti.TimeStamping.ClockMonitor reset= 86400 actions= restart/5000/restart/15000/restart/60000
sc.exe start Yeti.TimeStamping.ClockMonitor
sc.exe query Yeti.TimeStamping.ClockMonitor
```

Provision configuration/file permissions and DNS/UDP/NTS access before starting.
This only registers the monitor; it is not a complete server installation.
For console development and source builds, see [Clock monitor](developer.md#clock-monitor).

</details>

## 7. Configuration

Application settings come **only from the required `appsettings.json`** for each process:
`Server\appsettings.json` and `ClockMonitor\appsettings.json` under the installation directory.
The server uses its content root, which is its executable directory as a service; the monitor always uses its executable directory.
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
| `Timestamping:CertificateThumbprint` | Explicit TSA SHA-1 thumbprint: 40 hex characters, no spaces; SHA-1 selects the certificate, not the signing algorithm |
| `Timestamping:CertificateStoreName` | Store name; `My` |
| `Timestamping:CertificateStoreLocation` | `LocalMachine` option default and installer choice; source template uses `CurrentUser` of the running account |
| `Timestamping:PolicyOid` | Operator-controlled policy OID; no usable production default |
| `Timestamping:ClockAttestationPath` | Absolute local path matching the monitor |
| `Timestamping:ClockAttestationMaxAgeSeconds` | Maximum age; 60 seconds |
| `Timestamping:MaximumClockOffsetMilliseconds` | Maximum absolute offset; 500 ms |
| `Timestamping:RequestsPerMinute` | Global `/tsa` limit per instance; 60 |
| `Timestamping:ClientRequestIntervalSeconds` | Cooldown after an admitted request completes; 10 seconds |
| `Timestamping:BannedIpAddressesOrRanges` | IPv4/IPv6 addresses or canonical CIDR networks; empty list |
| `WebServer:Protocol` | Exactly one `https` (default) or explicit `http` listener |
| `WebServer:Port` | 1-65535; absent value uses HTTPS 443 / HTTP 80; source template explicitly uses 7102 |
| `WebServer:ListenAddress` | Bind IP; default/source template `127.0.0.1`, installer `0.0.0.0` |
| `WebServer:CertificateThumbprint` | Optional TLS selection in `LocalMachine\My`; otherwise latest suitable `NotAfter` |
| `AllowedHosts` | Semicolon-separated accepted hostnames; source template `localhost;127.0.0.1`, installer `*` |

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

Client identity is the **direct peer IP**, not `Forwarded` or `X-Forwarded-For`.
Clients behind the same NAT share a cooldown. Trusted reverse-proxy handling is not enabled automatically.
Only one admitted `/tsa` request per IP may run at a time; the cooldown starts on completion, including protocol, transport or signing failures.
HTTP 429 includes `Retry-After`; rejected retries do not extend the cooldown, and there is no queue.
Timing uses a monotonic clock.

Client state is in-memory, capped at 10,000 entries, with expired inactive entries removed as needed.
When full, new clients receive HTTP 503. Restarting clears cooldowns, not file-based bans.
The global minute limit remains additional and per-instance; these controls do not replace edge or distributed DDoS protection.

<a id="clock-monitor-konfigurieren"></a>

### Clock-monitor configuration

Edit the [monitor template](src/Yeti.TimeStamping.ClockMonitor/appsettings.json), deployed beside the monitor executable.
The template uses `ptbtime1.ptb.de` through `ptbtime4.ptb.de` for both NTP and NTS; review [PTB's service information](https://time.ptb.de/) and deliberately approve or replace them before use.
No valid source means startup fails; there is no fabricated replacement measurement.

| Key under `ClockMonitor` | Meaning and default |
|---|---|
| `NtpServer` / `NtpPort` | Legacy single NTP source / UDP port 123; used only without entries in `Sources` |
| `Sources` | Up to 16 distinct protocol/host combinations; a nonempty list fully replaces the single source |
| `Sources[].Protocol` / `Sources[].Server` | `ntp` or `nts`, and hostname/IP; NTS uses the TLS-authenticated NTS-KE host |
| `Sources[].Port` | Optional; NTP UDP 123 or NTS-KE TCP 4460; NTS negotiates its UDP endpoint |
| `MinimumSources` | Matching successful sources; 2 |
| `MinimumNtsSources` | Required NTS portion; 0, so NTS is not mandatory |
| `AttestationPath` | Absolute local file path matching the server |
| `IntervalSeconds` | Pause after a check; 15 seconds, allowed 5-30 |
| `TimeoutSeconds` | Whole per-source operation, including DNS/TLS/UDP; 3 seconds |
| `MaximumClockOffsetMilliseconds` | Absolute offset including uncertainty; 500 ms |
| `MaximumRoundTripMilliseconds` | Network round trip excluding server processing; 100 ms |
| `MaximumRootDistanceMilliseconds` | Root-delay/dispersion/network uncertainty limit; 100 ms |

Sources run in parallel. Successful offset intervals, including root distance, must overlap in one unambiguous quorum region.
Its midpoint/half-width determine offset/uncertainty; disjoint sufficient quorums are rejected.
The oldest participating measurement determines attestation age.
Set the server's maximum age to at least `IntervalSeconds + 2 * TimeoutSeconds` for parallel sources, or `IntervalSeconds + TimeoutSeconds` for a single source; the installer checks this lower bound.
Impossible quorums and duplicate protocol/host pairs prevent startup; outliers and failures are logged individually.

> [!WARNING]
> Defaults require two matching probes, **not two independent clocks**: NTP and NTS on the same host count separately.
> The eight default probes target four hosts, and an NTP-only quorum is permitted.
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
  "OffsetMilliseconds": 12.5
}
```

Positive offset means the host clock is ahead of the source.
Missing fields, future/stale timestamps or excessive offset cause `timeNotAvailable`.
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

## 11. Public status page

The anonymous home page shows Yeti branding, the loaded server assembly's product version, process-local counters and public TSA certificate facts:
subject, issuer, serial number, SHA-1 thumbprint, SHA-256 fingerprint, UTC validity and RSA key size.
It does not reveal the private key's storage/protection details.
The configured policy OID is displayed without making an unverified compliance claim.

The highest-priority accepted `Accept-Language` selects German for `de` and German regional variants; otherwise English, including absent/invalid headers.
Quality weights are honored and `q=0` is ignored.
Cookies and query parameters do not override language.
Labels/example placeholders are localized; certificate data, OID, UTC format and version are unchanged.

## 12. Update

The header badge shows the **version format**, not a published release:
`<major>.<yyyyMMdd><counter>`; the shared major is currently `1`, counters are independent for each component and reset daily in UTC (`01`-`99`).
Non-`main` branches append a branch suffix. This is not Semantic Versioning.
See [changelog](changelog.md) for changes and [Versioning and CI](developer.md#versioning-and-ci) for build/release details.

> [!CAUTION]
> Automatic updates support only `Yeti.TimeStamping.Server` and `Yeti.TimeStamping.ClockMonitor`.
> Legacy `TimeStamping.Server` / `TimeStamping.ClockMonitor` services are rejected before changes.
> Plan a fresh installation with new service-SID permissions; do not delete certificates or private keys.

1. Review release notes and prepare required configuration migrations; updates do not merge new JSON defaults.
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
The installer stages new programs before stopping server then monitor, backs up old directories as `Backup-<UTC-time>-<ID>`, and fully replaces both program directories.
It starts monitor then server and requires a **new** valid attestation and a local listener/TSA-access check.
Previously stopped services are temporarily started for verification and stopped again afterward; expect downtime.
The local HTTPS check pins the selected certificate; it does not replace a client's DNS/trust-chain validation.

On failure, the installer restores previous programs/service states and reports rollback failures.
Backups and possibly failed programs remain for diagnosis/manual recovery.
There is no automatic backup cleanup or uninstaller.

## 13. Troubleshooting

| Symptom | Likely cause | Action |
|---|---|---|
| HTTP 200 but no token | RFC 3161 rejection | Decode `response.tsr` with `openssl ts -reply -text`; inspect status/`failInfo` |
| `timeNotAvailable` | Missing, stale, future or out-of-bounds attestation | Check monitor events, source reachability/quorum, shared path, ACLs and host synchronization |
| Monitor stops processing | Cannot invalidate attestation or acquire writer ownership | Correct directory permissions; stop competing writers; do not remove an active lock |
| HTTPS startup fails | Missing/unsuitable TLS certificate or inaccessible private key | Check `LocalMachine\My`, EKU, validity, explicit thumbprint and server SID key rights |
| Signing fails | Invalid TSA EKU/key/policy, expiry or missing key access | Check dedicated certificate rules, OID and server events; restart after rotation |
| HTTP 403 / 429 / 503 | IP ban / cooldown or global limit / client-state capacity | Review direct peer IP, canonical CIDRs, `Retry-After` and edge rate limits |
| Settings appear ignored | Wrong JSON file or unsupported override | Edit the deployed process's `appsettings.json`, then restart |
| Unattended new install rejects OID | `-PolicyOid` absent or invalid | Supply your own valid policy; omit configuration parameters for an existing-service update |
| New install/update fails before changes | Existing target, busy port, legacy/partial installation or unsupported provider | Read the explicit installer error and correct the prerequisite; do not bypass validation |
| Liveness is healthy but timestamps fail | Liveness is not readiness | Verify a real RFC 3161 response and monitor certificate/clock readiness |

Read **Windows Event Viewer > Windows Logs > Application**, using the two service names as sources.
Console runs print measurement results/errors; development instructions are in [Run locally](developer.md#run-locally).

## 14. Security and limitations

- Enforce HTTPS for external clients. HTTP is explicit and should only be used behind a trusted TLS ingress or for protected local testing; there is no automatic redirect that might lose binary POSTs.
- Configure trusted-proxy handling separately; arbitrary forwarded headers are not trusted. Do not publicly expose a backend HTTP port.
- Restrict `AllowedHosts`, listener bindings, configuration writes and private-key access. Avoid broad LocalService grants.
- Plan renewal, compromise response, backup/recovery, clock/source outages and alerting. Provider-side key protection and revocation remain operational duties.
- Add edge/global rate limits and DDoS protection; in-memory controls are local to one instance.
- The application does not store/log documents, request bodies, hashes, nonces or tokens. Minimize infrastructure/IP log retention separately; anonymous access does not mean unobservability.
- Run the monitor on the affected host. Another VM's attestation or an uncontrolled sidecar cannot prove that host's time. A container may only read its own host's attestation read-only; managed hosting without host-clock access is not covered.
- Define TSA policy, privacy, retention, certificate status and trust chains. This code replaces neither a conformity assessment nor an HSM audit or qualified timestamp service.
- Builds/CI do not create production TSA certificates or credentials.

[TODO: Define a private vulnerability-reporting channel and add SECURITY.md before inviting security reports.]

## 15. Contributing and support

For development, source builds, tests and packaging, start with the [developer guide](developer.md#build-and-test) and its [contribution checklist](developer.md#contribution-checklist).
The [code reference](code-map.md) maps components and tests instead of duplicating them here.
Versioning distinguishes `main` from branch builds; see the linked versioning guide before preparing changes.
Never include keys, request payloads or sensitive operational details in reports.

[TODO: Confirm the support channel and pull-request policy with the repository maintainers.]

## 16. Further documentation

- [developer.md](developer.md) - Developer guide: architecture, data flows, interfaces, security, operations and tests.
- [Code reference](code-map.md) - Purpose and relationships of source, script, infrastructure and test files.
- [changelog.md](changelog.md) - Notable changes, version history and migration notes.

## 17. License

[TODO: Choose an SPDX license identifier and copyright owner, and add LICENSE. No license file is currently present.]
