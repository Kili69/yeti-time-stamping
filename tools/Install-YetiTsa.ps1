#Requires -Version 5.1


<#
.SYNOPSIS
Installs, updates or uninstalls the yeti-time-stamping server and clock monitor.
.DESCRIPTION
Installs two published Windows applications as NT AUTHORITY\LocalService services.
The package directory must contain Server and ClockMonitor subdirectories with
their published files. New installations with -NonInteractive require -PolicyOid;
all other parameters are optional and use the documented defaults when omitted.
Installation prerequisites still apply.
Active configuration is stored in DataDirectory\Config\Server and
DataDirectory\Config\ClockMonitor, not beside the installed executables.

Checks administrator rights, certificates, destination paths, ports and package
contents before copying programs, writing both appsettings.json files, registering
services and configuring service-specific permissions. New installations check
NTP/NTS protocol responses without applying RTT, offset or uncertainty limits,
then start the monitor and verify the TSA listener and certificate access.
Unavailable/invalid sources or exceeded measurement limits produce warnings,
not removal of the new installation. Issuance remains blocked until the monitor
obtains a valid measurement and source quorum within its configured limits.

Reads certificates only from LocalMachine\My. TSA candidates must also have a
valid chain trusted by the machine, including revocation checks. The script does
not import or export certificates or private keys.
When both services already exist, automatically performs an update that preserves
configuration, data, service registrations and private-key permissions.
Existing programs are backed up before replacement.
.PARAMETER Uninstall
Stops and removes both services, the managed firewall rule, event sources,
service-specific private-key permissions, programs, configuration, data, logs
and update backups. Certificates and private keys are never deleted.
Discovers paths from registered services and installed configuration. If both
services are already absent, supply -InstallDirectory explicitly for cleanup.
Does not require a published package, valid certificates or network access.
Prompts before deletion unless -NonInteractive is specified. Supports -WhatIf.
.PARAMETER TsaCertificateThumbprint
Optional TSA signing certificate thumbprint from LocalMachine\My.
Compatibility aliases: CertificateThumbprint and Thumbprint.
Requires 40 hexadecimal characters and a trusted machine-context chain.
When omitted, selects the suitable trusted certificate with the latest expiry
date and requests confirmation in interactive mode. Optional with -NonInteractive.
.PARAMETER TlsCertificateThumbprint
Optional thumbprint of the separate TLS web server certificate in LocalMachine\My.
When omitted, offers multiple suitable certificates for interactive selection;
non-interactive mode selects the one with the latest expiry date.
Optional with -NonInteractive. Ignored with a warning when -Http is selected.
.PARAMETER NonInteractive
Disables all prompts and certificate confirmations. Omitted settings retain
their defaults. Without explicit thumbprints, automatically selects suitable
TSA and TLS certificates with the latest expiry dates.
New installations require an explicit -PolicyOid.
Updates use the existing configuration without further prompts.
.PARAMETER WhatIf
Checks prerequisites and previews installation without changing application
files, services, event sources or permissions. Administrator rights, a published
package and suitable accessible certificates are still required.
Use -NonInteractive to disable prompts; -PolicyOid is required only for new installations.
.PARAMETER NtpServer
Optional list of NTP source DNS names or IP addresses.
Default: time.windows.com, time.nist.gov, in that order.
Use -NtpServer @() for NTS only. Interactive input is comma-separated;
'-' disables NTP sources. The monitor does not set the system clock.
.PARAMETER NtpPort
Optional NTP source UDP port, 1 through 65535; default: 123.
Requested interactively and written to the monitor configuration.
.PARAMETER NtsServer
Optional list of NTS-KE source DNS names or IP addresses.
Default: time.cloudflare.com, nts.netnod.se, in that order.
Interactive input is comma-separated; '-' disables NTS sources. NTP and NTS
measurements run in parallel. The NTS-KE server selects the authenticated NTP endpoint.
.PARAMETER NtsPort
Optional NTS key establishment TCP port; default: 4460. Requires TLS 1.3.
.PARAMETER MinimumSources
Optional minimum number of agreeing sources in source-list mode; default: 2.
.PARAMETER MinimumNtsSources
Optional minimum number of authenticated NTS sources; default: 0 (not required).
A single NTP server without NTS retains single-source operation.
.PARAMETER InstallDirectory
Optional local installation directory; default: %ProgramFiles%\yeti-time-stamping.
Contains Server, ClockMonitor and a protected configuration-directory.txt locator.
Requested interactively.
New installations require a new directory. Drive roots and paths through
junctions are never allowed.
Updates discover the path from the services; an explicit value must match.
.PARAMETER DataDirectory
New local data directory; default: %ProgramData%\yeti-time-stamping.
Only the monitor writes clock-attestation.json; the server has read-only access.
Also contains protected per-service configuration under Config and the default,
separately protected log subdirectories. Only administrators/SYSTEM change configuration;
each service reads only its own configuration.
Must not overlap the installation directory.
.PARAMETER ProgramDirectory
Optional published package source directory containing Server and ClockMonitor.
Defaults to this script's directory, not the installation destination.
Framework-dependent packages require installed .NET 10 runtimes, which are checked.
.PARAMETER Http
Explicitly selects plain HTTP instead of the default HTTPS.
No additional HTTPS listener or TLS certificate is required.
HTTP does not encrypt transport; its default port is 80.
.PARAMETER Port
Optional TCP port for the selected web protocol, 1 through 65535; alias: HttpsPort.
Defaults to HTTPS 443 or HTTP 80. Requested interactively.
The installed server listens on all available IPv4/IPv6 interfaces.
.PARAMETER AllowedHosts
Optional ASP.NET Core HTTP hostname filter; default: * (all hostnames).
Separate multiple names with semicolons, for example tsa.example.test;tsa.local.
This filters Host headers, not firewall access or client IP addresses.
.PARAMETER PolicyOid
Operator-controlled TSA policy OID for new installations.
Required for non-interactive new installations; requested interactively when
omitted. There is no default, and package values are not used.
Requires a dotted OID of nonnegative decimal components without leading zeros.
The first component is 0, 1 or 2; when it is 0 or 1, the second is at most 39.
The operator is responsible for OID allocation and policy contents.
.EXAMPLE
.\Install-YetiTsa.ps1 -ProgramDirectory C:\Packages\yeti-time-stamping
Installs interactively from a separate package directory.
.EXAMPLE
.\Install-YetiTsa.ps1 -NonInteractive -PolicyOid '1.3.6.1.4.1.55555.1'
Installs without prompts using automatically selected TSA and TLS certificates.
Replace the example OID with an operator-controlled policy OID.
.EXAMPLE
.\Install-YetiTsa.ps1 -NonInteractive -PolicyOid '1.3.6.1.4.1.55555.1' -TsaCertificateThumbprint TSA_THUMBPRINT -TlsCertificateThumbprint TLS_THUMBPRINT
Installs without prompts using explicit certificates and HTTPS port 443.
Replace the placeholders with the actual 40-character thumbprints.
.EXAMPLE
.\Install-YetiTsa.ps1 -NonInteractive -PolicyOid '1.3.6.1.4.1.55555.1' -TsaCertificateThumbprint TSA_THUMBPRINT -Http -Port 8080
Installs without TLS on HTTP port 8080; replace the TSA thumbprint as above.
.EXAMPLE
.\Install-YetiTsa.ps1 -NonInteractive -PolicyOid '1.3.6.1.4.1.55555.1' -TsaCertificateThumbprint TSA_THUMBPRINT -NtpServer ntp.example.test -NtsServer nts.example.test
Installs with a parallel NTP/NTS quorum: at least two agreeing sources,
with no mandatory NTS portion.
.EXAMPLE
.\Install-YetiTsa.ps1 -ProgramDirectory C:\Packages\yeti-time-stamping -WhatIf
Checks prerequisites and previews installation without changes.
Even -WhatIf requires administrator rights and private-key access.
.EXAMPLE
.\Install-YetiTsa.ps1 -NonInteractive
Automatically updates an existing installation without configuration changes.
Without existing services, a new installation additionally requires -PolicyOid.
.EXAMPLE
.\Install-YetiTsa.ps1 -Uninstall -WhatIf
Previews complete removal, including configuration, data, logs and backups.
.EXAMPLE
.\Install-YetiTsa.ps1 -Uninstall -NonInteractive
Completely removes the installation without prompting; retains certificates and keys.
.NOTES
Supports Windows PowerShell 5.1 and PowerShell 7. Run as administrator.
The monitor needs DNS/UDP-NTP access; NTS also requires TCP access to NTS-KE
servers and trust in their TLS certificates.
The default Netnod NTS source also requires outbound UDP port 4123.
Installation and updates configure service descriptions and an inbound Windows
Firewall TCP allow rule for the TSA executable/service and configured port on
all profiles. Domain policy and upstream firewalls can still block connections.
The script does not configure certificate trust or host-clock synchronization.
TSA chain validation requires access to the relevant CRL/OCSP
endpoints when revocation information is not cached.

Updates fully replace both program directories while preserving appsettings.json
byte-for-byte. Existing executable-directory configurations are migrated once to
the data directory under Config. An existing migration target is never overwritten.
Configuration-changing parameters are not allowed during updates.
Partial installations or inconsistent service paths are rejected for updates.
Uninstall also supports a remaining single service; installed configuration is required.
Legacy TimeStamping.Server and TimeStamping.ClockMonitor services are rejected;
prepare a fresh installation with new service SIDs and permissions.
Installation failures roll back new service registrations and private-key ACLs.
Update failures restore the previous programs and service states. Backups remain
under Backup-* in the installation directory; rollback failures are reported.

Help: Get-Help .\Install-YetiTsa.ps1 -Full
Dot-sourcing loads helper functions only; it does not install services.
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [Alias('CertificateThumbprint', 'Thumbprint')][string]$TsaCertificateThumbprint,
    [string]$TlsCertificateThumbprint,
    [switch]$NonInteractive,
    [switch]$Uninstall,
    [string[]]$NtpServer = @('time.windows.com', 'time.nist.gov'),
    [ValidateRange(1, 65535)][int]$NtpPort = 123,
    [string[]]$NtsServer = @('time.cloudflare.com', 'nts.netnod.se'),
    [ValidateRange(1, 65535)][int]$NtsPort = 4460,
    [ValidateRange(1, 16)][int]$MinimumSources = 2,
    [ValidateRange(0, 16)][int]$MinimumNtsSources = 0,
    [string]$InstallDirectory = [Environment]::ExpandEnvironmentVariables('%ProgramFiles%\yeti-time-stamping'),
    [string]$DataDirectory = [Environment]::ExpandEnvironmentVariables('%ProgramData%\yeti-time-stamping'),
    [string]$ProgramDirectory = $PSScriptRoot,
    [switch]$Http,
    [Alias('HttpsPort')][ValidateRange(1, 65535)][Nullable[int]]$Port,
    [string]$AllowedHosts = '*',
    [string]$PolicyOid
)

function Test-YetiCertificate {
    <#
    .SYNOPSIS
    Checks whether certificate properties are suitable for TSA or TLS.
    .DESCRIPTION
    Checks validity, key type/strength, EKU and KeyUsage. HasPrivateKey is required
    but does not prove actual key access. TSA selection checks chain trust separately.
    .PARAMETER Certificate
    X.509 certificate to inspect.
    .PARAMETER Purpose
    TSA for timestamp signatures or TLS for HTTPS.
    .PARAMETER Now
    UTC validation time; defaults to the current UTC time.
    .OUTPUTS
    System.Boolean
    #>
    param([System.Security.Cryptography.X509Certificates.X509Certificate2]$Certificate,
        [ValidateSet('TSA', 'TLS')][string]$Purpose, [DateTime]$Now = [DateTime]::UtcNow)
    # Exclude expired, not-yet-valid and public-only certificates.
    if (-not $Certificate.HasPrivateKey -or $Now -lt $Certificate.NotBefore.ToUniversalTime() -or
        $Now -ge $Certificate.NotAfter.ToUniversalTime()) { return $false }
    # EKU identifies the purpose, KeyUsage the operation; CA certificates are unsuitable.
    $eku = @($Certificate.Extensions | Where-Object { $_ -is [System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension] })
    $usage = @($Certificate.Extensions | Where-Object { $_ -is [System.Security.Cryptography.X509Certificates.X509KeyUsageExtension] })
    $ca = @($Certificate.Extensions | Where-Object {
        $_ -is [System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension] -and $_.CertificateAuthority
    })
    if ($eku.Count -ne 1 -or $ca.Count -gt 0 -or $usage.Count -gt 1) { return $false }
    $rsa = [System.Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPublicKey($Certificate)
    $ecdsa = $null
    try {
        # TSA requires RSA >= 2048, exclusively critical timeStamping EKU and digitalSignature.
        if ($Purpose -eq 'TSA') {
            return ($null -ne $rsa -and $rsa.get_KeySize() -ge 2048 -and $eku[0].Critical -and
                $eku[0].EnhancedKeyUsages.Count -eq 1 -and $eku[0].EnhancedKeyUsages[0].Value -eq '1.3.6.1.5.5.7.3.8' -and
                $usage.Count -eq 1 -and ($usage[0].KeyUsages -band [System.Security.Cryptography.X509Certificates.X509KeyUsageFlags]::DigitalSignature) -ne 0)
        }
        # TLS allows RSA >= 2048 or ECDSA >= 256 with Server Authentication EKU.
        # An absent KeyUsage is accepted; otherwise digitalSignature must be allowed.
        $ecdsa = [System.Security.Cryptography.X509Certificates.ECDsaCertificateExtensions]::GetECDsaPublicKey($Certificate)
        return ((($null -ne $rsa -and $rsa.get_KeySize() -ge 2048) -or ($null -ne $ecdsa -and $ecdsa.get_KeySize() -ge 256)) -and
            @($eku[0].EnhancedKeyUsages | Where-Object Value -eq '1.3.6.1.5.5.7.3.1').Count -gt 0 -and
            ($usage.Count -eq 0 -or ($usage[0].KeyUsages -band [System.Security.Cryptography.X509Certificates.X509KeyUsageFlags]::DigitalSignature) -ne 0))
    }
    finally {
        # Dispose opened public keys, not the caller's certificate.
        if ($null -ne $rsa) { $rsa.Dispose() }
        if ($null -ne $ecdsa) { $ecdsa.Dispose() }
    }
}

function Get-YetiTsaTrustError {
    <#
    .SYNOPSIS
    Returns the TSA chain failure, or no output when machine trust is valid.
    .DESCRIPTION
    Uses the machine chain engine, not the administrator's personal trust store.
    Requires timestamp-signing usage throughout the chain, current validity and
    online revocation validation excluding the root. URL retrieval is bounded
    to five seconds per request. Does not install trust anchors or ignore errors.
    #>
    param([System.Security.Cryptography.X509Certificates.X509Certificate2]$Certificate,
        [DateTime]$Now = [DateTime]::UtcNow)
    $chain = [System.Security.Cryptography.X509Certificates.X509Chain]::new($true)
    try {
        $chain.ChainPolicy.VerificationTime = $Now
        $chain.ChainPolicy.VerificationFlags = [System.Security.Cryptography.X509Certificates.X509VerificationFlags]::NoFlag
        $chain.ChainPolicy.RevocationMode = [System.Security.Cryptography.X509Certificates.X509RevocationMode]::Online
        $chain.ChainPolicy.RevocationFlag = [System.Security.Cryptography.X509Certificates.X509RevocationFlag]::ExcludeRoot
        $chain.ChainPolicy.UrlRetrievalTimeout = [TimeSpan]::FromSeconds(5)
        $chain.ChainPolicy.ApplicationPolicy.Add([System.Security.Cryptography.Oid]::new('1.3.6.1.5.5.7.3.8')) | Out-Null
        if ($chain.Build($Certificate)) { return }
        $status = @($chain.ChainStatus | ForEach-Object { $_.Status.ToString() })
        if ($status.Count -eq 0) { return 'Certificate chain validation failed without a status code.' }
        return $status -join ', '
    }
    finally { $chain.Dispose() }
}

function Select-YetiCertificate {
    <#
    .SYNOPSIS
    Selects a suitable certificate and displays its purpose and metadata.
    .DESCRIPTION
    An explicit thumbprint must match exactly once; invalid selections never
    fall back to another certificate. TSA candidates must pass machine-context
    chain validation. Otherwise selects the latest suitable NotAfter.
    Multiple TLS candidates are offered as a numbered list in interactive mode.
    Invalid interactive answers are retried; Q cancels the numbered selection,
    and N cancels certificate confirmation.
    .PARAMETER Certificates
    Certificate list; loaded from LocalMachine\My during installation.
    .PARAMETER Purpose
    Required certificate purpose: TSA or TLS.
    .PARAMETER Thumbprint
    Optional SHA-1 thumbprint. Whitespace and invisible direction marks from
    copied Windows thumbprints are removed before validation.
    .PARAMETER NonInteractive
    Disables selection/confirmation prompts; selects automatically without a thumbprint.
    .OUTPUTS
    System.Security.Cryptography.X509Certificates.X509Certificate2
    #>
    [CmdletBinding()]
    param([object[]]$Certificates, [ValidateSet('TSA', 'TLS')][string]$Purpose,
        [string]$Thumbprint, [switch]$NonInteractive)
    if (-not [string]::IsNullOrWhiteSpace($Thumbprint)) {
        # Normalize and require exactly one suitable match, without a fallback.
        $Thumbprint = ($Thumbprint -replace '[\s\u200e\u200f]', '').ToUpperInvariant()
        if ($Thumbprint -notmatch '^[0-9A-F]{40}$') { throw "Invalid $Purpose thumbprint." }
        $matches = @($Certificates | Where-Object Thumbprint -eq $Thumbprint)
        if ($matches.Count -ne 1 -or -not (Test-YetiCertificate $matches[0] $Purpose)) {
            throw "The specified $Purpose certificate is missing or unsuitable in LocalMachine\My."
        }
        $selected = $matches[0]
        if ($Purpose -eq 'TSA') {
            $trustError = Get-YetiTsaTrustError $selected
            if ($null -ne $trustError) {
                throw "The specified TSA certificate is not trusted by LocalMachine: $trustError. Check the issuing CA chain and CRL/OCSP access."
            }
        }
    }
    else {
        # Use the thumbprint as a deterministic tie-breaker for identical expiry dates.
        $candidates = @($Certificates | Where-Object { Test-YetiCertificate $_ $Purpose } |
            Sort-Object @{ Expression = { $_.NotAfter.ToUniversalTime() }; Descending = $true }, Thumbprint)
        if ($candidates.Count -eq 0) { throw "No valid $Purpose certificate with a private key exists in LocalMachine\My." }
        if ($Purpose -eq 'TSA') {
            $candidates = @(
                foreach ($candidate in $candidates) {
                    $trustError = Get-YetiTsaTrustError $candidate
                    if ($null -ne $trustError) {
                        Write-Warning "Skipping untrusted TSA certificate $($candidate.Thumbprint) ($($candidate.Subject)): $trustError"
                        continue
                    }
                    $candidate
                }
            )
            if ($candidates.Count -eq 0) {
                throw 'No trusted TSA signing certificate with a private key exists in LocalMachine\My. Check the issuing CA chain and CRL/OCSP access.'
            }
        }
        $selected = $candidates[0]
        if ($Purpose -eq 'TLS' -and -not $NonInteractive -and $candidates.Count -gt 1) {
            Write-Host 'TLS/HTTPS server certificates (separate from TSA signing):'
            for ($index = 0; $index -lt $candidates.Count; $index++) {
                Write-Host "[$($index + 1)] $($candidates[$index].Subject)"
                Write-Host "    Thumbprint: $($candidates[$index].Thumbprint); NotAfter (UTC): $($candidates[$index].NotAfter.ToUniversalTime().ToString('u'))"
            }
            Write-Host "Enter a number from 1 to $($candidates.Count), or Q to cancel."
            while ($true) {
                $answer = ([string](Read-Host 'TLS certificate number')).Trim()
                if ($answer -eq 'q') { throw 'Installation cancelled.' }
                $number = 0
                if ([int]::TryParse($answer, [ref]$number) -and $number -ge 1 -and $number -le $candidates.Count) {
                    $selected = $candidates[$number - 1]
                    break
                }
                Write-Warning "Invalid TLS certificate selection. Enter a number from 1 to $($candidates.Count), or Q to cancel."
            }
        }
    }
    if ($Purpose -eq 'TSA') { Write-Host 'Selected TSA signing certificate (trusted LocalMachine chain):' }
    else { Write-Host 'Selected TLS/HTTPS server certificate (separate from TSA signing):' }
    # Send metadata to the console and only the certificate object to the output pipeline.
    $selected | Select-Object Subject, Issuer, Thumbprint, SerialNumber,
        @{ Name = 'NotBeforeUtc'; Expression = { $_.NotBefore.ToUniversalTime().ToString('u') } },
        @{ Name = 'NotAfterUtc'; Expression = { $_.NotAfter.ToUniversalTime().ToString('u') } },
        HasPrivateKey | Format-List | Out-Host
    if (-not $NonInteractive) {
        while ($true) {
            $answer = ([string](Read-Host "Use this $Purpose certificate? [Y/N]")).Trim()
            if ($answer -match '^(y|yes)$') { break }
            if ($answer -match '^(n|no)$') {
                throw 'Installation cancelled. To select another certificate, supply its thumbprint.'
            }
            Write-Warning 'Invalid confirmation. Enter Y/Yes to confirm or N/No to cancel.'
        }
    }
    return $selected
}

function Read-YetiDefault {
    <#
    .SYNOPSIS
    Prompts for a value; an empty response accepts the suggested default.
    .PARAMETER Prompt
    Input prompt label.
    .PARAMETER Default
    Displayed default value. The caller validates its contents.
    .OUTPUTS
    System.String
    #>
    param([string]$Prompt, [string]$Default)
    # Enter keeps the default; explicit input has surrounding whitespace removed.
    $answer = Read-Host "$Prompt [$Default]"
    if ([string]::IsNullOrWhiteSpace($answer)) { return $Default }
    return $answer.Trim()
}

function Get-YetiLegacyRsaKeyInfo {
    <#
    .SYNOPSIS
    Reads existing software RSA CSP container metadata exposed through CNG.
    #>
    param([System.Security.Cryptography.CngKey]$Key)
    $provider = $Key.Provider.Provider
    $providerTypes = @{
        'Microsoft Base Cryptographic Provider v1.0' = 1
        'Microsoft Enhanced Cryptographic Provider v1.0' = 1
        'Microsoft Strong Cryptographic Provider' = 1
        'Microsoft RSA SChannel Cryptographic Provider' = 12
        'Microsoft Enhanced RSA and AES Cryptographic Provider' = 24
    }
    if (-not $providerTypes.ContainsKey($provider)) {
        throw "Automatic key ACLs do not support CNG provider '$provider'. Configure HSM/provider permissions separately."
    }
    $parameters = [System.Security.Cryptography.CspParameters]::new($providerTypes[$provider], $provider, $Key.KeyName)
    $parameters.Flags = [System.Security.Cryptography.CspProviderFlags]::UseExistingKey -bor
        [System.Security.Cryptography.CspProviderFlags]::NoPrompt
    if ($Key.IsMachineKey) {
        $parameters.Flags = $parameters.Flags -bor [System.Security.Cryptography.CspProviderFlags]::UseMachineKeyStore
    }
    return [System.Security.Cryptography.CspKeyContainerInfo]::new($parameters)
}

function Get-YetiPrivateKeyPath {
    <#
    .SYNOPSIS
    Finds the existing machine key file for subsequent permission changes.
    .DESCRIPTION
    Opens the private RSA/ECDSA key to check access without exporting it.
    Supports software CNG machine keys and file-based RSA CSP machine keys.
    Other providers/HSMs require separate permission configuration.
    .PARAMETER Certificate
    Selected TSA or TLS certificate with a private key.
    .OUTPUTS
    System.String
    #>
    param([System.Security.Cryptography.X509Certificates.X509Certificate2]$Certificate)
    # HasPrivateKey is insufficient: opening the linked key must actually succeed.
    try {
        $key = [System.Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($Certificate)
        if ($null -eq $key) {
            $key = [System.Security.Cryptography.X509Certificates.ECDsaCertificateExtensions]::GetECDsaPrivateKey($Certificate)
        }
    }
    catch [System.Security.Cryptography.CryptographicException] {
        throw [InvalidOperationException]::new(
            "Cannot open the private key for certificate $($Certificate.Thumbprint). Run elevated and verify the certificate is linked to an existing machine private key. No key is imported automatically.",
            $_.Exception)
    }
    if ($null -eq $key) { throw 'The private key cannot be opened by the installer.' }
    try {
        $cspInfo = $null
        if ($key -is [System.Security.Cryptography.RSACng] -or $key -is [System.Security.Cryptography.ECDsaCng]) {
            $provider = $key.Key.Provider.Provider
            if (-not $key.Key.IsMachineKey) {
                throw "The private key for certificate $($Certificate.Thumbprint) is a user key (provider '$provider'). Enroll a machine-context key for LocalService; administrator rights do not change the key context."
            }
            if ($provider -eq 'Microsoft Software Key Storage Provider') {
                $path = Join-Path $env:ProgramData ("Microsoft\Crypto\Keys\" + $key.Key.UniqueName)
            }
            elseif ($key -is [System.Security.Cryptography.RSACng]) {
                # GetRSAPrivateKey can expose a legacy CSP through a CNG adapter.
                $cspInfo = Get-YetiLegacyRsaKeyInfo $key.Key
            }
            else {
                throw "Automatic key ACLs do not support provider '$provider' for certificate $($Certificate.Thumbprint). Configure HSM/provider permissions separately."
            }
        }
        elseif ($key -is [System.Security.Cryptography.RSACryptoServiceProvider]) {
            $cspInfo = $key.CspKeyContainerInfo
        }
        else { throw "Automatic private-key ACLs are not supported for certificate $($Certificate.Thumbprint) by this provider." }
        if ($null -ne $cspInfo) {
            if (-not $cspInfo.MachineKeyStore) {
                throw "The private key for certificate $($Certificate.Thumbprint) is a user key (provider '$($cspInfo.ProviderName)'). Enroll a machine-context key for LocalService; administrator rights do not change the key context."
            }
            if ($cspInfo.HardwareDevice) {
                throw "Automatic private-key ACLs do not support hardware provider '$($cspInfo.ProviderName)' for certificate $($Certificate.Thumbprint). Configure provider permissions separately."
            }
            $path = Join-Path $env:ProgramData ("Microsoft\Crypto\RSA\MachineKeys\" + $cspInfo.UniqueKeyContainerName)
        }
        # Do not create or repair missing key files; fail before changing ACLs.
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Private-key file not found: $path" }
        return $path
    }
    finally { $key.Dispose() }
}

function Get-YetiDestination {
    <#
    .SYNOPSIS
    Validates a local destination and returns its absolute path.
    .PARAMETER Path
    Installation or data path; environment variables are expanded.
    Existing paths, UNC paths, drive roots and junction ancestors are rejected.
    .PARAMETER AllowExisting
    Requires an existing directory instead, without junctions or symbolic links.
    .OUTPUTS
    System.String
    #>
    param([string]$Path, [switch]$AllowExisting)
    # A new installation must not take over existing files or a drive root.
    $full = [IO.Path]::GetFullPath([Environment]::ExpandEnvironmentVariables($Path)).TrimEnd('\')
    if ($full -notmatch '^[A-Za-z]:\\.+$' -or
        ((Test-Path -LiteralPath $full) -and -not $AllowExisting)) {
        throw "Use a new absolute local directory, not a drive root or existing path: $Path"
    }
    if ($AllowExisting -and -not (Test-Path -LiteralPath $full -PathType Container)) {
        throw "Existing local directory required: $Path"
    }
    # An existing junction ancestor could redirect even a newly created subdirectory.
    $parent = [IO.DirectoryInfo]::new($full)
    while ($null -ne $parent) {
        if ($parent.Exists -and ($parent.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw "Installation through a junction or symbolic link is not supported: $($parent.FullName)"
        }
        $parent = $parent.Parent
    }
    return $full
}

function Get-YetiPackage {
    <#
    .SYNOPSIS
    Checks published Windows applications and any required installed runtimes.
    #>
    param([string]$Path, [switch]$RequireSelfContained)
    $package = Get-Item -LiteralPath $Path -ErrorAction Stop
    if (-not $package.PSIsContainer) { throw 'ProgramDirectory must be a directory.' }
    foreach ($component in @('Server', 'ClockMonitor')) {
        $prefix = "Yeti.TimeStamping.$component"
        foreach ($file in @("$prefix.exe", "$prefix.dll", "$prefix.deps.json", "$prefix.runtimeconfig.json", 'appsettings.json')) {
            if (-not (Test-Path -LiteralPath (Join-Path $package.FullName "$component\$file") -PathType Leaf)) {
                throw "Incomplete published Windows package: $component\$file"
            }
        }
        $runtime = Get-Content -LiteralPath (Join-Path $package.FullName "$component\$prefix.runtimeconfig.json") -Raw | ConvertFrom-Json
        $frameworks = @(@($runtime.runtimeOptions.frameworks) + @($runtime.runtimeOptions.framework) | Where-Object { $null -ne $_ })
        if ($RequireSelfContained) {
            if ($frameworks.Count -gt 0 -or @($runtime.runtimeOptions.includedFrameworks | Where-Object { $null -ne $_ }).Count -eq 0) {
                throw "A self-contained package is required: $component"
            }
            foreach ($file in @('coreclr.dll', 'hostfxr.dll', 'hostpolicy.dll')) {
                if (-not (Test-Path -LiteralPath (Join-Path $package.FullName "$component\$file") -PathType Leaf)) {
                    throw "Missing bundled runtime: $component\$file"
                }
            }
        }
        if ($frameworks.Count -gt 0) {
            $dotnet = Get-Command dotnet -ErrorAction Stop
            $installed = & $dotnet.Source --list-runtimes
            if ($LASTEXITCODE -ne 0) { throw 'Cannot inspect installed .NET runtimes.' }
            foreach ($framework in $frameworks) {
                if (-not ($installed -match ("^" + [regex]::Escape($framework.name) + " 10\."))) {
                    throw "Install the .NET 10 runtime $($framework.name), or use a self-contained Windows package."
                }
            }
        }
    }
    return $package.FullName
}

function Get-YetiExistingInstallation {
    <#
    .SYNOPSIS
    Discovers both existing LocalService services and their common installation path.
    #>
    param([object[]]$Services, [string]$InstallDirectory, [switch]$ForUninstall)
    if ($Services | Where-Object Name -in @('TimeStamping.Server', 'TimeStamping.ClockMonitor')) {
        throw 'Legacy TimeStamping services detected. Prepare a fresh installation with new service SIDs and permissions; automatic migration is not supported.'
    }
    if ($Services.Count -eq 0) {
        if ($ForUninstall -and -not [string]::IsNullOrWhiteSpace($InstallDirectory)) {
            return [pscustomobject]@{ Directory = Get-YetiDestination $InstallDirectory -AllowExisting; Services = @() }
        }
        return $null
    }
    if ($Services.Count -gt 2 -or ($Services.Count -ne 2 -and -not $ForUninstall)) {
        throw 'Incomplete installation: both Yeti services must exist for an update.'
    }
    $root = $null
    foreach ($component in @('Server', 'ClockMonitor')) {
        $service = @($Services | Where-Object Name -eq "Yeti.TimeStamping.$component")
        if ($service.Count -eq 0 -and $ForUninstall) { continue }
        if ($service.Count -ne 1 -or $service[0].StartName -notin @('NT AUTHORITY\LocalService', 'LocalService') -or
            (-not $ForUninstall -and $service[0].State -notin @('Running', 'Stopped'))) {
            throw "Unsupported account or state for Yeti.TimeStamping.$component."
        }
        $command = $service[0].PathName
        if ($command -match '^"([^"]+\.exe)"\s*$' -or $command -match '^([^"]+\.exe)$') {
            $exe = [IO.Path]::GetFullPath($Matches[1])
        }
        else { throw "Unsupported service command: $command" }
        $directory = Split-Path (Split-Path $exe -Parent) -Parent
        if ($exe -ne (Join-Path $directory "$component\Yeti.TimeStamping.$component.exe") -or
            ($null -ne $root -and $directory -ne $root)) {
            throw 'The Yeti services do not reference the same supported installation directory.'
        }
        $root = $directory
    }
    if (-not [string]::IsNullOrWhiteSpace($InstallDirectory) -and
        [IO.Path]::GetFullPath([Environment]::ExpandEnvironmentVariables($InstallDirectory)).TrimEnd('\') -ne $root) {
        throw 'InstallDirectory does not match the registered service paths.'
    }
    if (-not $ForUninstall -and ($Services | Where-Object Name -eq 'Yeti.TimeStamping.Server').State -eq 'Running' -and
        ($Services | Where-Object Name -eq 'Yeti.TimeStamping.ClockMonitor').State -ne 'Running') {
        throw 'The running TSA server requires a running clock monitor.'
    }
    return [pscustomobject]@{ Directory = Get-YetiDestination $root -AllowExisting; Services = $Services }
}

function Set-YetiDirectoryAcl {
    <#
    .SYNOPSIS
    Sets a protected directory ACL for administrators and service SIDs.
    .DESCRIPTION
    Replaces existing access rules: SYSTEM and administrators receive full control;
    services receive only the explicitly supplied permissions. Parent permissions
    are not inherited; the new rules also apply to child files and directories.
    .PARAMETER Path
    Existing installation or data directory.
    .PARAMETER ServiceRules
    Hashtable mapping SID strings to FileSystemRights; empty means SYSTEM/Admins only.
    #>
    param([string]$Path, [hashtable]$ServiceRules = @{})
    # A new ACL without inherited rules prevents unintended access by other users.
    $acl = New-Object System.Security.AccessControl.DirectorySecurity
    $acl.SetAccessRuleProtection($true, $false)
    $inheritance = [System.Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit'
    $rules = @{ 'S-1-5-18' = [System.Security.AccessControl.FileSystemRights]::FullControl;
        'S-1-5-32-544' = [System.Security.AccessControl.FileSystemRights]::FullControl }
    # Combine fixed management rights and caller-supplied service rights as inheritable allow rules.
    foreach ($sid in $ServiceRules.Keys) { $rules[$sid] = $ServiceRules[$sid] }
    foreach ($sid in $rules.Keys) {
        $identity = New-Object System.Security.Principal.SecurityIdentifier($sid)
        $rule = New-Object System.Security.AccessControl.FileSystemAccessRule(
            $identity, $rules[$sid], $inheritance, [System.Security.AccessControl.PropagationFlags]::None,
            [System.Security.AccessControl.AccessControlType]::Allow)
        $acl.AddAccessRule($rule)
    }
    Set-Acl -LiteralPath $Path -AclObject $acl
}

function Get-YetiConfigurationPaths {
    param([string]$Directory)
    if ($Directory -notmatch '^[A-Za-z]:\\') { throw 'Configuration directory must be an absolute local path.' }
    $directory = Get-YetiDestination $Directory -AllowExisting:(Test-Path -LiteralPath $Directory)
    $paths = @{ Root = $directory }
    foreach ($component in @('Server', 'ClockMonitor')) {
        $parent = Join-Path $directory $component
        Get-YetiDestination $parent -AllowExisting:(Test-Path -LiteralPath $parent) | Out-Null
        $path = Join-Path $parent 'appsettings.json'
        if (Test-Path -LiteralPath $path) {
            $item = Get-Item -LiteralPath $path -Force
            if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw "Configuration files must not be directories or symbolic links: $path"
            }
        }
        $paths[$component] = $path
    }
    return $paths
}

function Get-YetiInstalledConfigurationPaths {
    param([string]$Directory)
    $locator = Join-Path $Directory 'configuration-directory.txt'
    if (Test-Path -LiteralPath $locator) {
        $item = Get-Item -LiteralPath $locator -Force
        if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw 'The configuration directory locator must be a regular file.'
        }
        return Get-YetiConfigurationPaths ([IO.File]::ReadAllText($locator).Trim())
    }
    return Get-YetiConfigurationPaths $Directory
}

function Initialize-YetiConfigurationDirectories {
    param([hashtable]$Paths, [string]$ServerSid, [string]$MonitorSid)
    if ([string]::IsNullOrEmpty($ServerSid)) { $ServerSid = (Get-YetiServiceSid 'Yeti.TimeStamping.Server').Value }
    if ([string]::IsNullOrEmpty($MonitorSid)) { $MonitorSid = (Get-YetiServiceSid 'Yeti.TimeStamping.ClockMonitor').Value }
    $readers = @{
        $ServerSid = [Security.AccessControl.FileSystemRights]::ReadAndExecute
        $MonitorSid = [Security.AccessControl.FileSystemRights]::ReadAndExecute
    }
    [IO.Directory]::CreateDirectory($Paths.Root) | Out-Null
    Set-YetiDirectoryAcl $Paths.Root $readers
    foreach ($component in @('Server', 'ClockMonitor')) {
        $parent = Split-Path $Paths[$component] -Parent
        [IO.Directory]::CreateDirectory($parent) | Out-Null
        $sid = if ($component -eq 'Server') { $ServerSid } else { $MonitorSid }
        Set-YetiDirectoryAcl $parent @{ $sid = [Security.AccessControl.FileSystemRights]::ReadAndExecute }
    }
}

function Get-YetiClockSettings {
    <#
    .SYNOPSIS
    Validates sources and quorum while preserving single-source NTP operation.
    #>
    param([hashtable]$Settings)
    $ntp = @()
    $nts = @()
    if ($null -ne $Settings.NtpServer) { $ntp = @($Settings.NtpServer) }
    if ($null -ne $Settings.NtsServer) { $nts = @($Settings.NtsServer) }
    $ntsPort = if ($Settings.ContainsKey('NtsPort')) { [int]$Settings.NtsPort } else { 4460 }
    $minimum = if ($Settings.ContainsKey('MinimumSources')) { [int]$Settings.MinimumSources } else { 2 }
    $minimumNts = if ($Settings.ContainsKey('MinimumNtsSources')) { [int]$Settings.MinimumNtsSources } else { 0 }
    if ($Settings.NtpPort -lt 1 -or $Settings.NtpPort -gt 65535 -or $ntsPort -lt 1 -or $ntsPort -gt 65535) {
        throw 'Invalid NTP or NTS port.'
    }
    $sources = @(
        foreach ($hostName in $ntp) { [pscustomobject]@{ Protocol = 'ntp'; Server = $hostName; Port = [int]$Settings.NtpPort } }
        foreach ($hostName in $nts) { [pscustomobject]@{ Protocol = 'nts'; Server = $hostName; Port = $ntsPort } }
    )
    foreach ($source in $sources) {
        if ([string]::IsNullOrWhiteSpace($source.Server) -or $source.Server -ne $source.Server.Trim() -or
            $source.Server -match '[^\x00-\x7f]|%' -or [Uri]::CheckHostName($source.Server) -eq [UriHostNameType]::Unknown) {
            throw 'Invalid NTP or NTS host.'
        }
    }
    if ($sources.Count -lt 1 -or $sources.Count -gt 16 -or
        @($sources | ForEach-Object { $_.Protocol + ':' + $_.Server.TrimEnd('.').ToLowerInvariant() } | Select-Object -Unique).Count -ne $sources.Count) {
        throw 'Configure 1 to 16 distinct protocol/host time sources.'
    }
    $legacy = $ntp.Count -eq 1 -and $nts.Count -eq 0
    if (-not $legacy -and ($minimum -lt 1 -or $minimum -gt $sources.Count -or
        $minimumNts -lt 0 -or $minimumNts -gt $minimum -or $minimumNts -gt $nts.Count)) {
        throw 'Impossible clock quorum: check MinimumSources and MinimumNtsSources.'
    }
    $configuredSources = @()
    if (-not $legacy) { $configuredSources = $sources }
    return [pscustomobject]@{
        NtpServer = if ($ntp.Count -gt 0) { $ntp[0] } else { '' }
        NtpPort = [int]$Settings.NtpPort
        Sources = $configuredSources
        MinimumSources = $minimum
        MinimumNtsSources = $minimumNts
    }
}

function Get-YetiLogDirectories {
    <#
    .SYNOPSIS
    Validates separate local log directories without changing files or ACLs.
    #>
    param($Server, $Monitor, [string]$InstallDirectory, [string]$DataDirectory, [string]$PackageDirectory,
        [string]$ConfigurationDirectory)
    $directories = @{}
    foreach ($component in @('Server', 'ClockMonitor')) {
        $configuration = if ($component -eq 'Server') { $Server } else { $Monitor }
        $file = if ($component -eq 'Server') { 'server.log' } else { 'clock-monitor.log' }
        $path = $configuration.Logging.File.Path
        if ($null -eq $path) { $path = Join-Path $env:ProgramData "yeti-time-stamping\Logs\$component\$file" }
        $path = [Environment]::ExpandEnvironmentVariables($path)
        if ($path -notmatch '^[A-Za-z]:\\' -or $path.Substring(3).Contains(':') -or
            [IO.Path]::GetExtension($path) -ne '.log') {
            throw "Logging:File:Path must be an absolute local .log file path: $component"
        }
        $path = [IO.Path]::GetFullPath($path)
        $parent = Split-Path $path -Parent
        $parent = Get-YetiDestination $parent -AllowExisting:(Test-Path -LiteralPath $parent)
        foreach ($protected in @($InstallDirectory, $DataDirectory, $PackageDirectory, $ConfigurationDirectory) |
            Where-Object { -not [string]::IsNullOrWhiteSpace($_) }) {
            if ($parent -eq $protected -or $protected.StartsWith($parent + '\', [StringComparison]::OrdinalIgnoreCase) -or
                ($protected -ne $DataDirectory -and $parent.StartsWith($protected + '\', [StringComparison]::OrdinalIgnoreCase))) {
                throw 'Log directories must be dedicated, outside program/package directories and below or separate from the attestation directory.'
            }
        }
        foreach ($logFile in @($path, [IO.Path]::ChangeExtension($path, '.save'))) {
            if (Test-Path -LiteralPath $logFile) {
                $item = Get-Item -LiteralPath $logFile -Force
                if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                    throw "Log files must not be directories or symbolic links: $logFile"
                }
            }
        }
        $directories[$component] = $parent
    }
    if ($directories.Server -eq $directories.ClockMonitor -or
        $directories.Server.StartsWith($directories.ClockMonitor + '\', [StringComparison]::OrdinalIgnoreCase) -or
        $directories.ClockMonitor.StartsWith($directories.Server + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Both services require separate, non-nested log directories.'
    }
    return $directories
}

function Initialize-YetiLogDirectories {
    <#
    .SYNOPSIS
    Grants each service write access only to its own log directory.
    #>
    param([hashtable]$Directories, [string]$ServerSid, [string]$MonitorSid)
    if ([string]::IsNullOrEmpty($ServerSid)) {
        $ServerSid = [Security.Principal.NTAccount]::new('NT SERVICE', 'Yeti.TimeStamping.Server').
            Translate([Security.Principal.SecurityIdentifier]).Value
    }
    if ([string]::IsNullOrEmpty($MonitorSid)) {
        $MonitorSid = [Security.Principal.NTAccount]::new('NT SERVICE', 'Yeti.TimeStamping.ClockMonitor').
            Translate([Security.Principal.SecurityIdentifier]).Value
    }
    foreach ($component in @('Server', 'ClockMonitor')) {
        $path = $Directories[$component]
        $missing = [Collections.Generic.List[string]]::new()
        $parent = [IO.DirectoryInfo]::new($path).Parent
        while ($null -ne $parent -and -not $parent.Exists) {
            $missing.Add($parent.FullName)
            $parent = $parent.Parent
        }
        for ($index = $missing.Count - 1; $index -ge 0; $index--) {
            [IO.Directory]::CreateDirectory($missing[$index]) | Out-Null
            Set-YetiDirectoryAcl $missing[$index] @{
                $ServerSid = [Security.AccessControl.FileSystemRights]::ReadAndExecute
                $MonitorSid = [Security.AccessControl.FileSystemRights]::ReadAndExecute
            }
        }
        [IO.Directory]::CreateDirectory($path) | Out-Null
        $sid = if ($component -eq 'Server') { $ServerSid } else { $MonitorSid }
        Set-YetiDirectoryAcl $path @{ $sid = [Security.AccessControl.FileSystemRights]::Modify }
    }
}

function Test-YetiPolicyOid {
    <#
    .SYNOPSIS
    Validates the syntax of an absolute dotted-decimal OID.
    #>
    param([string]$Oid)
    return $Oid -match '\A(?:[01]\.(?:[0-9]|[12][0-9]|3[0-9])|2\.(?:0|[1-9][0-9]*))(?:\.(?:0|[1-9][0-9]*))*\z'
}

function Read-YetiPolicyOid {
    <#
    .SYNOPSIS
    Requires an operator-controlled policy OID without a suggested default.
    #>
    [CmdletBinding()]
    param()
    while ($true) {
        $answer = ([string](Read-Host 'TSA policy OID (operator-controlled; Q to cancel)')).Trim()
        if ($answer -eq 'q') { throw 'Installation cancelled.' }
        if (Test-YetiPolicyOid $answer) { return $answer }
        Write-Warning 'Invalid PolicyOid. Enter a syntactically valid dotted-decimal OID, or Q to cancel.'
    }
}

function New-YetiConfigurations {
    <#
    .SYNOPSIS
    Adapts both services' JSON configurations to the installation.
    .DESCRIPTION
    Mutates the supplied objects in memory without writing files. Preserves
    unrelated settings such as client protection and NTP measurement limits.
    Replaces legacy Kestrel/Tls sections with WebServer.
    .PARAMETER Server
    Configuration object loaded from Server\appsettings.json.
    .PARAMETER Monitor
    Configuration object loaded from ClockMonitor\appsettings.json.
    .PARAMETER Settings
    Installation settings: certificate thumbprints, DataDirectory, PolicyOid,
    AllowedHosts, Http, Port, NtpServer, NtpPort, NtsServer, NtsPort and quorum.
    .OUTPUTS
    System.Collections.Hashtable
    #>
    param($Server, $Monitor, [hashtable]$Settings)
    # Connect the signer and monitor through the machine store and shared attestation file.
    $Server.Timestamping.CertificateThumbprint = $Settings.TsaCertificateThumbprint
    $Server.Timestamping.CertificateStoreName = 'My'
    $Server.Timestamping.CertificateStoreLocation = 'LocalMachine'
    $attestation = Join-Path $Settings.DataDirectory 'clock-attestation.json'
    $Server.Timestamping.ClockAttestationPath = $attestation
    if ([string]::IsNullOrEmpty($Settings.PolicyOid)) { throw 'Supply -PolicyOid or enter a policy OID during interactive installation.' }
    if (-not (Test-YetiPolicyOid $Settings.PolicyOid)) { throw 'Invalid PolicyOid. Supply a syntactically valid dotted-decimal OID.' }
    $Server.Timestamping.PolicyOid = $Settings.PolicyOid
    # Configure exactly one HTTP or HTTPS listener, without retaining legacy extra endpoints.
    $Server.AllowedHosts = $Settings.AllowedHosts
    $protocol = if ($Settings.Http) { 'http' } else { 'https' }
    $port = if ($null -ne $Settings.Port) { [int]$Settings.Port } elseif ($Settings.Http) { 80 } else { 443 }
    if ($port -lt 1 -or $port -gt 65535) { throw 'Invalid web server port.' }
    $Server.PSObject.Properties.Remove('Kestrel')
    $Server.PSObject.Properties.Remove('Tls')
    $Server | Add-Member -Force NoteProperty WebServer ([pscustomobject]@{
        Protocol = $protocol; Port = $port; ListenAddress = '*'
        CertificateThumbprint = if ($Settings.Http) { '' } else { $Settings.TlsCertificateThumbprint }
    })
    # Align sources and offset limits; the attestation must remain usable until the next measurement.
    $clockSettings = Get-YetiClockSettings $Settings
    foreach ($property in $clockSettings.PSObject.Properties) {
        $Monitor.ClockMonitor | Add-Member -Force NoteProperty $property.Name $property.Value
    }
    $Monitor.ClockMonitor.AttestationPath = $attestation
    $Monitor.ClockMonitor.MaximumClockOffsetMilliseconds = $Server.Timestamping.MaximumClockOffsetMilliseconds
    $timeoutBudget = $Monitor.ClockMonitor.TimeoutSeconds
    if (@($clockSettings.Sources).Count -gt 1) { $timeoutBudget *= 2 }
    if ($Server.Timestamping.ClockAttestationMaxAgeSeconds -lt
        ($Monitor.ClockMonitor.IntervalSeconds + $timeoutBudget)) {
        throw 'ClockAttestationMaxAgeSeconds must cover the monitor interval and measurement timeout (twice for parallel sources).'
    }
    foreach ($component in @('Server', 'ClockMonitor')) {
        $configuration = if ($component -eq 'Server') { $Server } else { $Monitor }
        $file = if ($component -eq 'Server') { 'server.log' } else { 'clock-monitor.log' }
        if ($null -eq $configuration.Logging) {
            $configuration | Add-Member NoteProperty Logging ([pscustomobject]@{})
        }
        if ($null -eq $configuration.Logging.File) {
            $configuration.Logging | Add-Member NoteProperty File ([pscustomobject]@{})
        }
        $path = $configuration.Logging.File.Path
        if ($null -eq $path -or $path -eq "%ProgramData%\yeti-time-stamping\Logs\$component\$file") {
            $configuration.Logging.File | Add-Member -Force NoteProperty Path (
                Join-Path $Settings.DataDirectory "Logs\$component\$file")
        }
    }
    return @{ Server = $Server; Monitor = $Monitor }
}

function Invoke-YetiSc {
    <#
    .SYNOPSIS
    Invokes the Windows service controller sc.exe and checks its exit code.
    .PARAMETER Arguments
    Individual sc.exe arguments as an array, for example @('sidtype', serviceName, 'unrestricted').
    A failure aborts installation and leaves the command output visible.
    #>
    param([string[]]$Arguments)
    # Native failures do not always become PowerShell exceptions; check LASTEXITCODE explicitly.
    # Legacy native argument passing drops empty strings, including cleared descriptions.
    if ($PSVersionTable.PSVersion.Major -le 5 -or $PSNativeCommandArgumentPassing -eq 'Legacy') {
        $Arguments = @($Arguments | ForEach-Object { if ($_ -eq '') { '""' } else { $_ } })
    }
    & "$env:SystemRoot\System32\sc.exe" @Arguments | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Service configuration failed: sc.exe $($Arguments -join ' ')" }
}

function Get-YetiFirewallRule {
    $rules = @(Get-NetFirewallRule -PolicyStore PersistentStore -ErrorAction Stop |
        Where-Object Name -eq 'Yeti.TimeStamping.Server.Inbound')
    if ($rules.Count -gt 1 -or ($rules.Count -eq 1 -and $rules[0].Group -ne 'yeti-time-stamping')) {
        throw 'The firewall rule name Yeti.TimeStamping.Server.Inbound is not uniquely owned by this installer.'
    }
    if ($rules.Count -eq 1) { return $rules[0] }
}

function Set-YetiServiceIntegration {
    <#
    .SYNOPSIS
    Configures service descriptions and the scoped inbound rule, restoring them on failure.
    #>
    param([string]$Directory, [ValidateRange(1, 65535)][int]$Port)
    $ErrorActionPreference = 'Stop'
    $rule = Get-YetiFirewallRule
    $previousRule = $null
    if ($null -ne $rule) {
        $portFilter = Get-NetFirewallPortFilter -AssociatedNetFirewallRule $rule -ErrorAction Stop
        $applicationFilter = Get-NetFirewallApplicationFilter -AssociatedNetFirewallRule $rule -ErrorAction Stop
        $serviceFilter = Get-NetFirewallServiceFilter -AssociatedNetFirewallRule $rule -ErrorAction Stop
        $previousRule = @{
            Direction = $rule.Direction; Action = $rule.Action; Enabled = $rule.Enabled; Profile = $rule.Profile
            Protocol = $portFilter.Protocol; LocalPort = $portFilter.LocalPort
            Program = $applicationFilter.Program; Service = $serviceFilter.Service
        }
    }
    $descriptions = @{
        'Yeti.TimeStamping.Server' = 'Provides RFC 3161 timestamps over HTTP/HTTPS using the TSA signing certificate and verified clock attestations.'
        'Yeti.TimeStamping.ClockMonitor' = 'Monitors clock accuracy using NTP/NTS sources and writes clock attestations for the Yeti TSA server; does not change the system clock.'
    }
    $previousDescriptions = @{}
    foreach ($name in $descriptions.Keys) {
        $service = Get-CimInstance Win32_Service -Filter "Name='$name'" -ErrorAction Stop
        if ($null -eq $service) { throw "Cannot configure description: service $name is missing." }
        $previousDescriptions[$name] = [string]$service.Description
    }
    $changedDescriptions = [Collections.Generic.List[string]]::new()
    $firewallTouched = $false
    try {
        foreach ($name in $descriptions.Keys) {
            $changedDescriptions.Add($name)
            Invoke-YetiSc @('description', $name, $descriptions[$name])
        }
        $arguments = @{
            Direction = 'Inbound'; Action = 'Allow'; Enabled = 'True'; Profile = 'Any'; Protocol = 'TCP'; LocalPort = $Port
            Program = Join-Path $Directory 'Server\Yeti.TimeStamping.Server.exe'; Service = 'Yeti.TimeStamping.Server'
            ErrorAction = 'Stop'
        }
        $firewallTouched = $true
        if ($null -eq $rule) {
            New-NetFirewallRule @arguments -PolicyStore PersistentStore -Name 'Yeti.TimeStamping.Server.Inbound' `
                -DisplayName 'Yeti TSA Server (TCP inbound)' -Group 'yeti-time-stamping' | Out-Null
        }
        else { Set-NetFirewallRule @arguments -InputObject $rule | Out-Null }
    }
    catch {
        $failure = $_
        if ($firewallTouched) {
            try {
                if ($null -ne $previousRule) { Set-NetFirewallRule -InputObject $rule @previousRule -ErrorAction Stop | Out-Null }
                else {
                    $createdRule = Get-YetiFirewallRule
                    if ($null -ne $createdRule) { Remove-NetFirewallRule -InputObject $createdRule -ErrorAction Stop }
                }
            }
            catch { Write-Warning "Firewall rollback failed: $_" }
        }
        foreach ($name in $changedDescriptions) {
            try { Invoke-YetiSc @('description', $name, $previousDescriptions[$name]) }
            catch { Write-Warning "Service description rollback failed for ${name}: $_" }
        }
        throw $failure
    }
}

function Get-YetiServiceSid {
    # Service SIDs are SHA-1 hashes of the uppercase UTF-16 service name, even after service removal.
    param([string]$Name)
    $sha1 = [Security.Cryptography.SHA1]::Create()
    try { $hash = $sha1.ComputeHash([Text.Encoding]::Unicode.GetBytes($Name.ToUpperInvariant())) }
    finally { $sha1.Dispose() }
    $parts = for ($offset = 0; $offset -lt 20; $offset += 4) { [BitConverter]::ToUInt32($hash, $offset) }
    return [Security.Principal.SecurityIdentifier]::new('S-1-5-80-' + ($parts -join '-'))
}

function Get-YetiServerSid {
    return Get-YetiServiceSid 'Yeti.TimeStamping.Server'
}

function Get-YetiUninstallKeyPaths {
    param($Server)
    $thumbprints = @($Server.Timestamping.CertificateThumbprint)
    if ($Server.WebServer.Protocol -eq 'https') { $thumbprints += $Server.WebServer.CertificateThumbprint }
    $store = [Security.Cryptography.X509Certificates.X509Store]::new('My', [Security.Cryptography.X509Certificates.StoreLocation]::LocalMachine)
    $store.Open([Security.Cryptography.X509Certificates.OpenFlags]::ReadOnly)
    $certificates = @($store.Certificates)
    try {
        foreach ($thumbprint in @($thumbprints | Select-Object -Unique)) {
            if ($thumbprint -notmatch '^[0-9A-Fa-f]{40}$') {
                throw 'Uninstall requires the configured certificate thumbprints to identify private-key permissions.'
            }
            $certificate = @($certificates | Where-Object Thumbprint -eq $thumbprint)
            if ($certificate.Count -eq 0 -or -not $certificate[0].HasPrivateKey) {
                Write-Warning "Certificate $thumbprint or its linked key no longer exists; its private-key permissions cannot be cleaned automatically."
                continue
            }
            Get-YetiPrivateKeyPath $certificate[0]
        }
    }
    finally {
        foreach ($certificate in $certificates) { $certificate.Dispose() }
        $store.Dispose()
    }
}

function Remove-YetiEventSources {
    foreach ($name in @('Yeti.TimeStamping.Server', 'Yeti.TimeStamping.ClockMonitor')) {
        if ([Diagnostics.EventLog]::SourceExists($name)) { [Diagnostics.EventLog]::DeleteEventSource($name) }
    }
}

function Assert-YetiRemovalDirectory {
    <#
    .SYNOPSIS
    Rejects broad system/user paths, repositories and trees containing reparse points.
    #>
    param([string]$Path)
    $full = Get-YetiDestination $Path -AllowExisting:(Test-Path -LiteralPath $Path)
    $protected = @($env:SystemRoot, $env:ProgramFiles, ${env:ProgramFiles(x86)}, $env:ProgramData, $env:USERPROFILE,
        [Environment]::GetFolderPath('CommonDesktopDirectory'), [Environment]::GetFolderPath('Desktop'),
        [Environment]::GetFolderPath('MyDocuments'))
    foreach ($directory in $protected) {
        if ([string]::IsNullOrWhiteSpace($directory)) { continue }
        $directory = [IO.Path]::GetFullPath($directory).TrimEnd('\')
        if ($full -eq $directory -or $directory.StartsWith($full + '\', [StringComparison]::OrdinalIgnoreCase)) {
            throw "Refusing to remove a protected directory or its ancestor: $full"
        }
    }
    foreach ($directory in @($env:SystemRoot, (Join-Path $env:ProgramData 'Microsoft'),
        (Join-Path $env:USERPROFILE '.copilot'), (Join-Path $env:USERPROFILE '.ssh'))) {
        if ($full.StartsWith($directory.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase) -or $full -eq $directory) {
            throw "Refusing to remove a protected directory: $full"
        }
    }
    $pending = [Collections.Generic.Stack[string]]::new()
    if (Test-Path -LiteralPath $full) { $pending.Push($full) }
    while ($pending.Count -gt 0) {
        foreach ($item in Get-ChildItem -LiteralPath $pending.Pop() -Force -ErrorAction Stop) {
            if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0 -or $item.Name -eq '.git') {
                throw "Refusing to remove a tree containing a junction, symbolic link or Git repository: $($item.FullName)"
            }
            if ($item.PSIsContainer) { $pending.Push($item.FullName) }
        }
    }
}

function Invoke-YetiTsaUninstall {
    [CmdletBinding(SupportsShouldProcess)]
    param([hashtable]$Settings, $Installation)
    $ErrorActionPreference = 'Stop'
    foreach ($name in $Settings.ExplicitParameters) {
        if ($name -in @('TsaCertificateThumbprint', 'TlsCertificateThumbprint', 'NtpServer', 'NtpPort',
            'NtsServer', 'NtsPort', 'MinimumSources', 'MinimumNtsSources', 'DataDirectory',
            'ProgramDirectory', 'Http', 'Port', 'AllowedHosts', 'PolicyOid')) {
            throw "Uninstall discovers existing configuration; parameter -$name is not supported."
        }
    }
    if ($null -eq $Installation) { throw 'No Yeti installation found. For leftover files, supply -InstallDirectory explicitly.' }
    $directory = $Installation.Directory
    foreach ($component in @('Server', 'ClockMonitor')) {
        Get-YetiDestination (Join-Path $directory $component) -AllowExisting | Out-Null
    }
    $configurationPaths = Get-YetiInstalledConfigurationPaths $directory
    $server = Get-Content -LiteralPath $configurationPaths.Server -Raw | ConvertFrom-Json
    $monitor = Get-Content -LiteralPath $configurationPaths.ClockMonitor -Raw | ConvertFrom-Json
    $attestation = [Environment]::ExpandEnvironmentVariables([string]$server.Timestamping.ClockAttestationPath)
    if ($attestation -notmatch '^[A-Za-z]:\\' -or
        $attestation -ne [Environment]::ExpandEnvironmentVariables([string]$monitor.ClockMonitor.AttestationPath) -or
        (Split-Path $attestation -Leaf) -ne 'clock-attestation.json') {
        throw 'Uninstall requires a consistent absolute clock-attestation.json path in both configurations.'
    }
    $data = Get-YetiDestination (Split-Path $attestation -Parent) -AllowExisting:(Test-Path -LiteralPath (Split-Path $attestation -Parent))
    if ($data -eq $directory -or $data.StartsWith($directory + '\', [StringComparison]::OrdinalIgnoreCase) -or
        $directory.StartsWith($data + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Installation and writable data directories must be separate.'
    }
    $logs = Get-YetiLogDirectories -Server $server -Monitor $monitor -InstallDirectory $directory `
        -DataDirectory $data -PackageDirectory $PSScriptRoot -ConfigurationDirectory $configurationPaths.Root
    $paths = @(@($logs.Server, $logs.ClockMonitor, $configurationPaths.Root, $data, $directory) | Select-Object -Unique)
    foreach ($path in $paths) { Assert-YetiRemovalDirectory $path }
    $keyPaths = @(Get-YetiUninstallKeyPaths $server | Select-Object -Unique)
    $serverSid = Get-YetiServerSid
    $firewallRule = Get-YetiFirewallRule
    Write-Host 'Permanently remove services, managed firewall rule, event sources, key grants and these directories:'
    foreach ($path in $paths) { Write-Host "  $path" }
    Write-Host 'Certificates and private keys will be retained. Existing Application event log entries will be retained.'
    if (-not $PSCmdlet.ShouldProcess(($paths -join '; '), 'Permanently uninstall both Yeti services and delete all installation artifacts')) { return }
    if (-not $Settings.NonInteractive) {
        $answer = ([string](Read-Host 'Delete programs, configuration, data, logs and backups permanently? Type YES to confirm')).Trim()
        if ($answer -cne 'YES') { throw 'Uninstall cancelled. No changes were made.' }
    }
    Stop-YetiServices -Names @($Installation.Services | ForEach-Object Name)
    if ($null -ne $firewallRule) { Remove-NetFirewallRule -InputObject $firewallRule -ErrorAction Stop }
    foreach ($path in $keyPaths) {
        $acl = Get-Acl -LiteralPath $path
        $acl.PurgeAccessRules($serverSid)
        Set-Acl -LiteralPath $path -AclObject $acl
    }
    Remove-YetiEventSources
    foreach ($name in @('Yeti.TimeStamping.Server', 'Yeti.TimeStamping.ClockMonitor')) {
        if ($name -notin @($Installation.Services | ForEach-Object Name)) { continue }
        Invoke-YetiSc @('delete', $name)
        $timer = [Diagnostics.Stopwatch]::StartNew()
        while ($null -ne (Get-CimInstance Win32_Service -Filter "Name='$name'" -ErrorAction Stop)) {
            if ($timer.Elapsed.TotalSeconds -ge 30) {
                throw "Service $name is marked for deletion but still registered. Close services.msc and retry uninstall."
            }
            Start-Sleep -Milliseconds 250
        }
    }
    foreach ($path in $paths) {
        if (Test-Path -LiteralPath $path) {
            Assert-YetiRemovalDirectory $path
            Remove-Item -LiteralPath $path -Recurse -Force -ErrorAction Stop
        }
    }
    Write-Host 'Uninstalled both Yeti services and removed installation artifacts. Certificates and private keys were retained.'
}

function Write-YetiClockSourceChecks {
    <#
    .SYNOPSIS
    Reports protocol validity separately from runtime measurement acceptance.
    #>
    param([object[]]$Checks, [string]$ConfigurationPath)
    if ($Checks.Count -eq 0) { throw 'Clock-source diagnostics returned no results.' }
    foreach ($check in $Checks) {
        if ($null -eq $check.Source -or $check.Source.Protocol -notin @('ntp', 'nts') -or
            [string]::IsNullOrWhiteSpace($check.Source.Server) -or
            $check.Source.EffectivePort -lt 1 -or $check.Source.EffectivePort -gt 65535) {
            throw 'Clock-source diagnostics returned an invalid source result.'
        }
        $source = "$($check.Source.Protocol) $($check.Source.Server):$($check.Source.EffectivePort)"
        if ($null -eq $check.Measurement) {
            if ([string]::IsNullOrWhiteSpace($check.Error)) { throw "Missing source diagnostic error: $source" }
            Write-Warning "$source is invalid or unreachable: $($check.Error) Installation will continue. Correct the NTP/NTS sources in '$ConfigurationPath'."
            continue
        }
        if ($null -eq $check.Measurement.RoundTripMilliseconds -or $null -eq $check.WithinLimits) {
            throw "Incomplete measurement diagnostic: $source"
        }
        if (-not $check.WithinLimits) {
            Write-Warning "$source returned a valid protocol response, but not an acceptable runtime measurement: $($check.Error) Installation will continue. Adjust the time sources in '$ConfigurationPath' to meet RTT and other measurement limits."
        }
        else {
            Write-Host "Valid source: $source; RTT $($check.Measurement.RoundTripMilliseconds) ms; offset $($check.Measurement.OffsetMilliseconds) ms."
        }
    }
}

function Wait-YetiAttestation {
    <#
    .SYNOPSIS
    Waits up to 60 seconds for a fresh, acceptable monitor measurement.
    .PARAMETER Path
    Path to the shared clock-attestation.json.
    .PARAMETER MaximumAge
    Maximum acceptable measurement age in seconds.
    .PARAMETER MaximumOffset
    Maximum acceptable absolute clock offset in milliseconds.
    .PARAMETER NotBefore
    Earliest acceptable measurement time, such as the start of the current monitor launch.
    #>
    param([string]$Path, [double]$MaximumAge, [double]$MaximumOffset,
        [DateTimeOffset]$NotBefore = [DateTimeOffset]::MinValue)
    # Start the server only after a successful measurement; a stopped monitor is a failure.
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while ($timer.Elapsed.TotalSeconds -lt 60) {
        if ((Get-Service -Name 'Yeti.TimeStamping.ClockMonitor').Status -ne 'Running') {
            throw 'The clock monitor stopped. Inspect its Application event log.'
        }
        if (Test-Path -LiteralPath $Path) {
            try {
                # FileShare.Delete permits the monitor's atomic replacement while this file is read.
                $stream = [IO.FileStream]::new($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read,
                    [IO.FileShare]::Read -bor [IO.FileShare]::Delete)
                $reader = [IO.StreamReader]::new($stream)
                try { $attestation = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
                # Reject future/stale measurements and excessive positive or negative offsets.
                $age = ([DateTimeOffset]::UtcNow - [DateTimeOffset]$attestation.CheckedAtUtc).TotalSeconds
                if ([DateTimeOffset]$attestation.CheckedAtUtc -ge $NotBefore -and $age -ge 0 -and $age -le $MaximumAge -and
                    [Math]::Abs($attestation.OffsetMilliseconds) -le $MaximumOffset) { return }
            }
            # The monitor may invalidate a measurement between the existence check and open.
            # Other file/JSON errors remain visible and abort installation.
            catch [IO.FileNotFoundException] { Write-Verbose 'The monitor invalidated its attestation; waiting for the next measurement.' }
        }
        Start-Sleep -Milliseconds 500
    }
    throw ('No valid NTP/NTS attestation within 60 seconds. Inspect the clock monitor file log or Application event log ' +
        'for source failures and measured values versus configured limits. Check host time synchronization, DNS, ' +
        'NTP UDP/NTS-KE TCP connectivity, certificate trust and source quorum.')
}

function Test-YetiWebServer {
    <#
    .SYNOPSIS
    Checks the started web endpoint locally and verifies the displayed TSA certificate.
    .DESCRIPTION
    Waits up to 30 seconds for the listener. HTTPS accepts only the exact selected
    certificate; this is not a general certificate-validation bypass or a check
    of client trust or public DNS. The home page must return HTTP 200 and show
    the selected TSA thumbprint.
    .PARAMETER Port
    Local listener TCP port to check.
    .PARAMETER TlsCertificate
    Expected TLS certificate; not required for HTTP.
    .PARAMETER TsaThumbprint
    Signing certificate thumbprint that must appear on the home page.
    .PARAMETER Http
    Checks plain HTTP instead of HTTPS.
    .PARAMETER HostName
    HTTP Host header for the AllowedHosts filter; default: localhost.
    .PARAMETER Address
    Local listener IP address; default: 127.0.0.1.
    #>
    param([int]$Port, [System.Security.Cryptography.X509Certificates.X509Certificate2]$TlsCertificate,
        [string]$TsaThumbprint, [switch]$Http, [string]$HostName = 'localhost', [string]$Address = '127.0.0.1')
    $ip = [Net.IPAddress]::Parse($Address)
    if (-not $Http) {
        # Pin the exact certificate bytes; a local check must not accept another TLS certificate.
        $expectedCertificate = $TlsCertificate.GetRawCertDataString()
        $callback = { param($sender, $certificate, $chain, $errors)
            return $certificate.GetRawCertDataString() -eq $expectedCertificate
        }.GetNewClosure()
    }
    # An unopened port is normal during startup; a stopped service is not.
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while ($timer.Elapsed.TotalSeconds -lt 30) {
        if ((Get-Service -Name 'Yeti.TimeStamping.Server').Status -ne 'Running') { throw 'The TSA service stopped. Inspect its Application event log.' }
        $client = [Net.Sockets.TcpClient]::new($ip.AddressFamily)
        try {
            try { $client.Connect($ip, $Port) }
            catch [Net.Sockets.SocketException] {
                Write-Verbose 'Waiting for the web server listener.'
                Start-Sleep -Milliseconds 500
                continue
            }
            $stream = $client.GetStream()
            if (-not $Http) {
                # Wrap the TCP stream only for HTTPS; the same endpoint can use HTTP or TLS.
                $stream = [Net.Security.SslStream]::new($stream, $false, [Net.Security.RemoteCertificateValidationCallback]$callback)
            }
            try {
                $stream.ReadTimeout = 10000
                $stream.WriteTimeout = 10000
                if (-not $Http) {
                    $stream.AuthenticateAsClient($TlsCertificate.GetNameInfo([System.Security.Cryptography.X509Certificates.X509NameType]::DnsName, $false))
                }
                # HTTP/1.0 with Connection: close avoids chunk framing in the HTML response.
                $request = [Text.Encoding]::ASCII.GetBytes("GET / HTTP/1.0`r`nHost: $HostName`r`nConnection: close`r`n`r`n")
                $stream.Write($request, 0, $request.Length)
                $reader = [IO.StreamReader]::new($stream)
                try { $response = $reader.ReadToEnd() } finally { $reader.Dispose() }
                # The home page loads the TSA signer, so its thumbprint also verifies key access.
                if ($response -notmatch '^HTTP/1\.[01] 200 ' -or
                    -not $response.Contains("<code>$TsaThumbprint</code>")) {
                    throw 'Web server or TSA private-key access verification failed. Inspect the server Application event log.'
                }
                return
            }
            finally { $stream.Dispose() }
        }
        finally { $client.Dispose() }
    }
    throw 'The TSA listener did not become available within 30 seconds.'
}

function Stop-YetiServices {
    <#
    .SYNOPSIS
    Stops the server before the monitor and waits for process shutdown.
    #>
    param([string[]]$Names = @('Yeti.TimeStamping.Server', 'Yeti.TimeStamping.ClockMonitor'))
    foreach ($name in @('Yeti.TimeStamping.Server', 'Yeti.TimeStamping.ClockMonitor')) {
        if ($name -notin $Names) { continue }
        $service = Get-Service -Name $name
        try {
            if ($service.Status -ne 'Stopped') { Stop-Service -Name $name -ErrorAction Stop }
            $service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
        }
        finally { $service.Dispose() }
    }
}

function Start-YetiServices {
    <#
    .SYNOPSIS
    Starts the monitor and server with a fresh attestation and a local web check.
    .PARAMETER SkipClockReadiness
    For new installations only: retain services without waiting for attestation.
    Runtime measurement limits and fail-closed timestamp issuance are unchanged.
    #>
    param($Server, [System.Security.Cryptography.X509Certificates.X509Certificate2]$TlsCertificate,
        [string[]]$Names = @('Yeti.TimeStamping.ClockMonitor', 'Yeti.TimeStamping.Server'),
        [switch]$SkipClockReadiness)
    $notBefore = [DateTimeOffset]::UtcNow
    if ('Yeti.TimeStamping.ClockMonitor' -in $Names) {
        Start-Service -Name 'Yeti.TimeStamping.ClockMonitor'
        (Get-Service -Name 'Yeti.TimeStamping.ClockMonitor').WaitForStatus('Running', [TimeSpan]::FromSeconds(30))
    }
    if ('Yeti.TimeStamping.Server' -notin $Names) { return }
    if ($SkipClockReadiness) {
        Write-Warning ('Clock readiness is not an installation prerequisite. Source diagnostics ignore RTT, offset and uncertainty limits. ' +
            'The services will remain installed, but timestamp issuance stays blocked until the monitor meets its configured limits and source quorum. ' +
            'Review the NTP/NTS sources in the data directory under Config\ClockMonitor\appsettings.json to meet RTT limits.')
    }
    else {
        Wait-YetiAttestation $Server.Timestamping.ClockAttestationPath $Server.Timestamping.ClockAttestationMaxAgeSeconds `
            $Server.Timestamping.MaximumClockOffsetMilliseconds -NotBefore $notBefore
    }
    Start-Service -Name 'Yeti.TimeStamping.Server'
    (Get-Service -Name 'Yeti.TimeStamping.Server').WaitForStatus('Running', [TimeSpan]::FromSeconds(30))
    $probeHost = @($Server.AllowedHosts.Split(';') | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })[0].Trim()
    if ($probeHost -eq '*') { $probeHost = 'localhost' }
    elseif ($probeHost.StartsWith('*.')) { $probeHost = 'installation-check' + $probeHost.Substring(1) }
    $address = switch ($Server.WebServer.ListenAddress) {
        '*' { '127.0.0.1' }
        '0.0.0.0' { '127.0.0.1' }
        '::' { '::1' }
        default { $Server.WebServer.ListenAddress }
    }
    Test-YetiWebServer -Port $Server.WebServer.Port -TlsCertificate $TlsCertificate `
        -TsaThumbprint $Server.Timestamping.CertificateThumbprint -Http:($Server.WebServer.Protocol -eq 'http') `
        -HostName $probeHost -Address $address
}

function Invoke-YetiTsaUpdate {
    <#
    .SYNOPSIS
    Updates programs with backup and rollback while preserving configuration and data.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([hashtable]$Settings, $Installation)
    $ErrorActionPreference = 'Stop'
    foreach ($name in $Settings.ExplicitParameters) {
        if ($name -in @('TsaCertificateThumbprint', 'TlsCertificateThumbprint', 'NtpServer', 'NtpPort',
            'NtsServer', 'NtsPort', 'MinimumSources', 'MinimumNtsSources', 'DataDirectory',
            'Http', 'Port', 'AllowedHosts', 'PolicyOid')) {
            throw "Updates preserve existing configuration; parameter -$name is only supported for new installations."
        }
    }
    $directory = $Installation.Directory
    $package = Get-YetiPackage $Settings.ProgramDirectory
    foreach ($component in @('Server', 'ClockMonitor')) {
        Get-YetiDestination (Join-Path $directory $component) -AllowExisting | Out-Null
    }
    $configurationPaths = Get-YetiInstalledConfigurationPaths $directory
    $server = Get-Content -LiteralPath $configurationPaths.Server -Raw | ConvertFrom-Json
    $monitor = Get-Content -LiteralPath $configurationPaths.ClockMonitor -Raw | ConvertFrom-Json
    if ($server.Timestamping.CertificateStoreName -ne 'My' -or
        $server.Timestamping.CertificateStoreLocation -ne 'LocalMachine' -or
        [string]::IsNullOrWhiteSpace($server.Timestamping.CertificateThumbprint) -or
        -not (Test-YetiPolicyOid $server.Timestamping.PolicyOid) -or
        $server.WebServer.Protocol -notin @('http', 'https') -or
        $server.WebServer.Port -lt 1 -or $server.WebServer.Port -gt 65535 -or
        [string]::IsNullOrWhiteSpace($server.AllowedHosts) -or
        $server.Timestamping.ClockAttestationPath -ne $monitor.ClockMonitor.AttestationPath) {
        throw 'Unsupported installed configuration. Check certificate store, policy, WebServer and shared attestation path.'
    }
    $data = Get-YetiDestination (Split-Path $server.Timestamping.ClockAttestationPath -Parent) -AllowExisting
    if ($data -eq $directory -or $data.StartsWith($directory + '\', [StringComparison]::OrdinalIgnoreCase) -or
        $directory.StartsWith($data + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Installation and writable data directories must be separate.'
    }
    foreach ($path in @($directory, $data)) {
        if ($package -eq $path -or $package.StartsWith($path + '\', [StringComparison]::OrdinalIgnoreCase) -or
            $path.StartsWith($package.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
            throw 'The update package must be outside the installation and data directories.'
        }
    }
    $logDirectories = Get-YetiLogDirectories -Server $server -Monitor $monitor -InstallDirectory $directory `
        -DataDirectory $data -PackageDirectory $package -ConfigurationDirectory $configurationPaths.Root
    $store = [Security.Cryptography.X509Certificates.X509Store]::new('My', [Security.Cryptography.X509Certificates.StoreLocation]::LocalMachine)
    $store.Open([Security.Cryptography.X509Certificates.OpenFlags]::ReadOnly)
    $certificates = @($store.Certificates)
    try {
        $tsa = Select-YetiCertificate $certificates TSA $server.Timestamping.CertificateThumbprint -NonInteractive
        $tls = $null
        if ($server.WebServer.Protocol -eq 'https') {
            $tls = Select-YetiCertificate $certificates TLS $server.WebServer.CertificateThumbprint -NonInteractive
        }
        Get-YetiPrivateKeyPath $tsa | Out-Null
        if ($null -ne $tls) { Get-YetiPrivateKeyPath $tls | Out-Null }
        Invoke-YetiProgramUpdate -Package $package -Installation $Installation -Server $server -TlsCertificate $tls `
            -LogDirectories $logDirectories -WhatIf:$WhatIfPreference
    }
    finally {
        foreach ($certificate in $certificates) { $certificate.Dispose() }
        $store.Dispose()
    }
}

function Invoke-YetiProgramUpdate {
    <#
    .SYNOPSIS
    Backs up both program directories and restores them on failure.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([string]$Package, $Installation, $Server,
        [System.Security.Cryptography.X509Certificates.X509Certificate2]$TlsCertificate,
        [hashtable]$LogDirectories)
    $ErrorActionPreference = 'Stop'
    $directory = $Installation.Directory
    $installedConfigurations = Get-YetiInstalledConfigurationPaths $directory
    $migrateConfiguration = $installedConfigurations.Root -eq $directory
    $configurationPaths = $installedConfigurations
    if ($migrateConfiguration) {
        $data = Split-Path $Server.Timestamping.ClockAttestationPath -Parent
        $configurationPaths = Get-YetiConfigurationPaths (Join-Path $data 'Config')
        if (Test-Path -LiteralPath $configurationPaths.Root) {
            throw 'The configuration migration target already exists. Review it before retrying; no configuration will be overwritten.'
        }
    }
    if (-not $PSCmdlet.ShouldProcess($directory, 'Back up and update both Yeti services; preserve configuration and data; verify startup')) { return }
    $backup = Join-Path $directory ('Backup-' + [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssZ') + '-' + [Guid]::NewGuid().ToString('N'))
    $staging = Join-Path $backup 'New'
    $oldMoved = [Collections.Generic.List[string]]::new()
    $newMoved = [Collections.Generic.List[string]]::new()
    $originalAcls = @{}
    $running = @($Installation.Services | Where-Object State -eq 'Running' | ForEach-Object Name)
    $stopped = @($Installation.Services | Where-Object State -eq 'Stopped' | ForEach-Object Name)
    $servicesTouched = $false
    $configurationCreated = $false
    try {
        [IO.Directory]::CreateDirectory($backup) | Out-Null
        Set-YetiDirectoryAcl $backup
        [IO.Directory]::CreateDirectory($staging) | Out-Null
        foreach ($component in @('Server', 'ClockMonitor')) {
            Copy-Item -LiteralPath (Join-Path $Package $component) -Destination $staging -Recurse
            Remove-Item -LiteralPath (Join-Path $staging "$component\appsettings.json") -Force
            $originalAcls[$component] = Get-Acl -LiteralPath (Join-Path $directory $component)
        }
        $servicesTouched = $true
        Stop-YetiServices
        if ($migrateConfiguration) {
            $configurationCreated = $true
            Initialize-YetiConfigurationDirectories -Paths $configurationPaths
            foreach ($component in @('Server', 'ClockMonitor')) {
                Copy-Item -LiteralPath $installedConfigurations[$component] -Destination $configurationPaths[$component]
            }
            [IO.File]::WriteAllText((Join-Path $directory 'configuration-directory.txt'),
                $configurationPaths.Root, [Text.UTF8Encoding]::new($false))
        }
        if ($null -ne $LogDirectories) { Initialize-YetiLogDirectories -Directories $LogDirectories }
        foreach ($component in @('Server', 'ClockMonitor')) {
            Move-Item -LiteralPath (Join-Path $directory $component) -Destination (Join-Path $backup $component)
            $oldMoved.Add($component)
            Move-Item -LiteralPath (Join-Path $staging $component) -Destination (Join-Path $directory $component)
            $newMoved.Add($component)
            Set-Acl -LiteralPath (Join-Path $directory $component) -AclObject $originalAcls[$component]
        }
        Start-YetiServices -Server $Server -TlsCertificate $TlsCertificate
        Stop-YetiServices -Names $stopped
        [IO.Directory]::Delete($staging, $false)
        Set-YetiServiceIntegration -Directory $directory -Port $Server.WebServer.Port
        Write-Host "Updated and verified both Yeti services. Previous service states restored. Backup: $backup"
    }
    catch {
        $failure = $_
        Write-Warning "Update failed: $failure. Restoring previous programs and service states. Backup: $backup"
        if ($servicesTouched) {
            try {
                Stop-YetiServices
                foreach ($component in $oldMoved) {
                    if ($newMoved.Contains($component)) {
                        Move-Item -LiteralPath (Join-Path $directory $component) -Destination (Join-Path $backup "Failed-$component")
                    }
                    Move-Item -LiteralPath (Join-Path $backup $component) -Destination (Join-Path $directory $component)
                }
                if ($configurationCreated) {
                    $locator = Join-Path $directory 'configuration-directory.txt'
                    if (Test-Path -LiteralPath $locator) { Remove-Item -LiteralPath $locator -Force }
                    foreach ($component in @('Server', 'ClockMonitor')) {
                        if (Test-Path -LiteralPath $configurationPaths[$component]) {
                            Remove-Item -LiteralPath $configurationPaths[$component] -Force
                        }
                        $parent = Split-Path $configurationPaths[$component] -Parent
                        if (Test-Path -LiteralPath $parent) { [IO.Directory]::Delete($parent, $false) }
                    }
                    if (Test-Path -LiteralPath $configurationPaths.Root) { [IO.Directory]::Delete($configurationPaths.Root, $false) }
                }
                Start-YetiServices -Server $Server -TlsCertificate $TlsCertificate -Names $running
            }
            catch { Write-Warning "Update rollback failed; inspect services and restore programs manually from ${backup}: $_" }
        }
        throw $failure
    }
}

function Invoke-YetiTsaInstallation {
    <#
    .SYNOPSIS
    Performs preflight checks, installation, service startup and final verification.
    .DESCRIPTION
    All preflight checks precede ShouldProcess. Only then are application files,
    services and permissions changed. The inner failure path rolls back only
    services/event sources created by this invocation and saved private-key ACLs.
    Installation files are deliberately retained for diagnosis.
    .PARAMETER Settings
    Hashtable of script parameters, with switches represented as Boolean values.
    Updated with confirmed values, normalized paths and selected thumbprints.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([hashtable]$Settings)
    $ErrorActionPreference = 'Stop'
    # The wrapper handles native sc.exe failures; other PowerShell errors terminate execution.
    $PSNativeCommandUseErrorActionPreference = $false
    # 1. Check policy input, platform, privileges and installation prerequisites.
    if (-not $Settings.Uninstall -and -not [string]::IsNullOrWhiteSpace($Settings.PolicyOid) -and -not (Test-YetiPolicyOid $Settings.PolicyOid)) {
        throw 'Invalid PolicyOid. Supply a syntactically valid dotted-decimal OID.'
    }
    $windows = [Environment]::OSVersion.Platform -eq [PlatformID]::Win32NT
    $services = @(if ($windows) {
        foreach ($name in @('Yeti.TimeStamping.Server', 'Yeti.TimeStamping.ClockMonitor', 'TimeStamping.Server', 'TimeStamping.ClockMonitor')) {
            Get-CimInstance Win32_Service -Filter "Name='$name'"
        }
    })
    $explicitDirectory = if ('InstallDirectory' -in $Settings.ExplicitParameters) { $Settings.InstallDirectory } else { '' }
    $existing = Get-YetiExistingInstallation -Services $services -InstallDirectory $explicitDirectory -ForUninstall:([bool]$Settings.Uninstall)
    if (-not $Settings.Uninstall -and $null -eq $existing -and $Settings.NonInteractive -and [string]::IsNullOrWhiteSpace($Settings.PolicyOid)) {
        throw 'Non-interactive installation requires -PolicyOid.'
    }
    if (-not $windows) { throw 'This installer requires Windows.' }
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    try { $administrator = [Security.Principal.WindowsPrincipal]::new($identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) }
    finally { $identity.Dispose() }
    if (-not $administrator) { throw 'Run the installer in an elevated PowerShell, including for -WhatIf.' }
    if ($Settings.Uninstall) {
        Invoke-YetiTsaUninstall -Settings $Settings -Installation $existing -WhatIf:$WhatIfPreference
        return
    }
    if ($null -ne $existing) {
        Invoke-YetiTsaUpdate -Settings $Settings -Installation $existing -WhatIf:$WhatIfPreference
        return
    }
    # Open the machine store read-only and always dispose the store and certificates afterward.
    $store = [Security.Cryptography.X509Certificates.X509Store]::new('My', [Security.Cryptography.X509Certificates.StoreLocation]::LocalMachine)
    $store.Open([Security.Cryptography.X509Certificates.OpenFlags]::ReadOnly)
    $certificates = @($store.Certificates)
    $createdServices = [Collections.Generic.List[string]]::new()
    $createdSources = [Collections.Generic.List[string]]::new()
    $originalKeyAcls = @{}
    try {
        # 2. Confirm the TSA certificate; select TLS only for HTTPS and retain the selection.
        $tsa = Select-YetiCertificate $certificates TSA $Settings.TsaCertificateThumbprint -NonInteractive:$Settings.NonInteractive
        $tls = $null
        if (-not $Settings.Http) {
            $tls = Select-YetiCertificate $certificates TLS $Settings.TlsCertificateThumbprint -NonInteractive:$Settings.NonInteractive
        }
        elseif (-not [string]::IsNullOrWhiteSpace($Settings.TlsCertificateThumbprint)) {
            Write-Warning 'HTTP was explicitly selected; the TLS thumbprint is not used.'
        }
        $Settings.TsaCertificateThumbprint = $tsa.Thumbprint
        $Settings.TlsCertificateThumbprint = if ($null -ne $tls) { $tls.Thumbprint } else { '' }
        if ($null -eq $Settings.Port) { $Settings.Port = if ($Settings.Http) { 80 } else { 443 } }
        $protocol = if ($Settings.Http) { 'HTTP' } else { 'HTTPS' }
        # Prompts can override suggestions; unattended calls use the supplied parameter values.
        if (-not $Settings.NonInteractive) {
            if ([string]::IsNullOrWhiteSpace($Settings.PolicyOid)) {
                $Settings.PolicyOid = Read-YetiPolicyOid
            }
            $ntpDefault = if (@($Settings.NtpServer).Count -gt 0) { $Settings.NtpServer -join ',' } else { '-' }
            $ntsDefault = if (@($Settings.NtsServer).Count -gt 0) { $Settings.NtsServer -join ',' } else { '-' }
            $ntpInput = Read-YetiDefault "NTP sources (comma-separated; '-' for none)" $ntpDefault
            $ntsInput = Read-YetiDefault "NTS-KE sources (comma-separated; '-' for none)" $ntsDefault
            $Settings.NtpServer = if ($ntpInput -eq '-') { @() } else { @($ntpInput.Split(',') | ForEach-Object { $_.Trim() }) }
            $Settings.NtsServer = if ($ntsInput -eq '-') { @() } else { @($ntsInput.Split(',') | ForEach-Object { $_.Trim() }) }
            $Settings.NtpPort = [int](Read-YetiDefault 'NTP port' $Settings.NtpPort)
            if (@($Settings.NtsServer).Count -gt 0) {
                $Settings.NtsPort = [int](Read-YetiDefault 'NTS-KE TCP port' $Settings.NtsPort)
            }
            if (@($Settings.NtpServer).Count -ne 1 -or @($Settings.NtsServer).Count -gt 0) {
                $Settings.MinimumSources = [int](Read-YetiDefault 'Minimum number of agreeing sources' $Settings.MinimumSources)
                $Settings.MinimumNtsSources = [int](Read-YetiDefault 'Minimum number of NTS sources within that quorum' $Settings.MinimumNtsSources)
            }
            $Settings.InstallDirectory = Read-YetiDefault 'Installation directory' $Settings.InstallDirectory
            $Settings.Port = [int](Read-YetiDefault "$protocol port" $Settings.Port)
        }
        # 3. Validate input, port availability and separate, new local destination paths.
        $clockSettings = Get-YetiClockSettings $Settings
        if ($Settings.Port -lt 1 -or $Settings.Port -gt 65535 -or
            [string]::IsNullOrWhiteSpace($Settings.AllowedHosts)) { throw 'Invalid web port or AllowedHosts.' }
        if ([Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners() |
            Where-Object Port -eq $Settings.Port) { throw 'The web server port is already in use. Supply another -Port.' }
        $Settings.InstallDirectory = Get-YetiDestination $Settings.InstallDirectory
        $Settings.DataDirectory = Get-YetiDestination $Settings.DataDirectory
        if ($Settings.InstallDirectory -eq $Settings.DataDirectory -or
            $Settings.InstallDirectory.StartsWith($Settings.DataDirectory + '\', [StringComparison]::OrdinalIgnoreCase) -or
            $Settings.DataDirectory.StartsWith($Settings.InstallDirectory + '\', [StringComparison]::OrdinalIgnoreCase)) {
            throw 'Installation and writable data directories must be separate.'
        }
        # Destinations outside the package prevent copying into the source itself.
        $package = Get-YetiPackage $Settings.ProgramDirectory
        foreach ($destination in @($Settings.InstallDirectory, $Settings.DataDirectory)) {
            if ($destination.StartsWith($package.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
                throw 'Installation and data directories must be outside the published package.'
            }
        }
        # 4. Prepare configuration in memory and verify actual key access and file paths.
        $server = Get-Content -LiteralPath (Join-Path $package 'Server\appsettings.json') -Raw | ConvertFrom-Json
        $monitor = Get-Content -LiteralPath (Join-Path $package 'ClockMonitor\appsettings.json') -Raw | ConvertFrom-Json
        $configurations = New-YetiConfigurations $server $monitor $Settings
        $configurationPaths = Get-YetiConfigurationPaths (Join-Path $Settings.DataDirectory 'Config')
        $logDirectories = Get-YetiLogDirectories -Server $server -Monitor $monitor `
            -InstallDirectory $Settings.InstallDirectory -DataDirectory $Settings.DataDirectory -PackageDirectory $package `
            -ConfigurationDirectory $configurationPaths.Root
        $keyPaths = @(Get-YetiPrivateKeyPath $tsa)
        if ($null -ne $tls) { $keyPaths += Get-YetiPrivateKeyPath $tls }
        # Process each key path once and save its permissions for rollback.
        $keyPaths = @($keyPaths | Select-Object -Unique)
        Write-Host "Install: $($Settings.InstallDirectory)"
        Write-Host "Server configuration: $($configurationPaths.Server)"
        Write-Host "Clock monitor configuration: $($configurationPaths.ClockMonitor)"
        Write-Host "Attestation: $($server.Timestamping.ClockAttestationPath)"
        Write-Host "Server logs: $($logDirectories.Server)"
        Write-Host "Clock monitor logs: $($logDirectories.ClockMonitor)"
        if (@($clockSettings.Sources).Count -eq 0) {
            Write-Host "NTP: $($clockSettings.NtpServer):$($clockSettings.NtpPort)"
        }
        else {
            foreach ($source in $clockSettings.Sources) { Write-Host "$($source.Protocol): $($source.Server):$($source.Port)" }
            Write-Host "Clock quorum: $($clockSettings.MinimumSources) sources, including $($clockSettings.MinimumNtsSources) NTS."
        }
        Write-Host "${protocol}: $($Settings.Port)"
        # Preflight ends here: -WhatIf returns without copying files or changing ACLs/services.
        if (-not $PSCmdlet.ShouldProcess($Settings.InstallDirectory, 'Install and start both LocalService services; configure key and directory ACLs')) { return }
        try {
            # 5. Set data permissions before creating protected configuration subdirectories.
            $serverSid = Get-YetiServiceSid 'Yeti.TimeStamping.Server'
            $monitorSid = Get-YetiServiceSid 'Yeti.TimeStamping.ClockMonitor'
            [IO.Directory]::CreateDirectory($Settings.InstallDirectory) | Out-Null
            Set-YetiDirectoryAcl $Settings.InstallDirectory
            [IO.Directory]::CreateDirectory($Settings.DataDirectory) | Out-Null
            Set-YetiDirectoryAcl $Settings.DataDirectory @{
                $serverSid.Value = [Security.AccessControl.FileSystemRights]::ReadAndExecute
                $monitorSid.Value = [Security.AccessControl.FileSystemRights]::Modify
            }
            foreach ($component in @('Server', 'ClockMonitor')) {
                Copy-Item -LiteralPath (Join-Path $package $component) -Destination $Settings.InstallDirectory -Recurse
                Remove-Item -LiteralPath (Join-Path $Settings.InstallDirectory "$component\appsettings.json") -Force
            }
            Initialize-YetiConfigurationDirectories -Paths $configurationPaths
            # UTF-8 without a BOM is readable in both Windows PowerShell 5.1 and PowerShell 7.
            $encoding = [Text.UTF8Encoding]::new($false)
            [IO.File]::WriteAllText($configurationPaths.Server,
                ($configurations.Server | ConvertTo-Json -Depth 32), $encoding)
            [IO.File]::WriteAllText($configurationPaths.ClockMonitor,
                ($configurations.Monitor | ConvertTo-Json -Depth 32), $encoding)
            [IO.File]::WriteAllText((Join-Path $Settings.InstallDirectory 'configuration-directory.txt'),
                $configurationPaths.Root, $encoding)
            $sourceChecks = & (Join-Path $Settings.InstallDirectory 'ClockMonitor\Yeti.TimeStamping.ClockMonitor.exe') --check-sources
            if ($LASTEXITCODE -ne 0) { throw "Clock-source diagnostics could not run (exit code $LASTEXITCODE)." }
            Write-YetiClockSourceChecks -Checks (($sourceChecks -join [Environment]::NewLine) | ConvertFrom-Json) `
                -ConfigurationPath $configurationPaths.ClockMonitor
            # 6. Register LocalService services, event sources, dependency and recovery settings.
            # Track only newly created registrations for possible rollback.
            $credential = [Management.Automation.PSCredential]::new('NT AUTHORITY\LocalService', [Security.SecureString]::new())
            foreach ($component in @('ClockMonitor', 'Server')) {
                $name = "Yeti.TimeStamping.$component"
                if (-not [Diagnostics.EventLog]::SourceExists($name)) {
                    [Diagnostics.EventLog]::CreateEventSource($name, 'Application')
                    $createdSources.Add($name)
                }
                $arguments = @{
                    Name = $name; DisplayName = "Yeti TSA $component"; StartupType = 'Automatic'; Credential = $credential
                    BinaryPathName = '"' + (Join-Path $Settings.InstallDirectory "$component\$name.exe") + '"'
                }
                if ($component -eq 'Server') { $arguments.DependsOn = 'Yeti.TimeStamping.ClockMonitor' }
                New-Service @arguments | Out-Null
                $createdServices.Add($name)
                # unrestricted enables the individual service SID in its process token, not full control.
                Invoke-YetiSc @('sidtype', $name, 'unrestricted')
                Invoke-YetiSc @('failure', $name, 'reset=', '86400', 'actions=', 'restart/5000/restart/15000/restart/60000')
                Invoke-YetiSc @('failureflag', $name, '1')
            }
            # 7. Separate permissions by service SID, although both services run as LocalService.
            # Both read programs; only the monitor can write attestation data.
            Set-YetiDirectoryAcl $Settings.InstallDirectory @{
                $serverSid.Value = [Security.AccessControl.FileSystemRights]::ReadAndExecute
                $monitorSid.Value = [Security.AccessControl.FileSystemRights]::ReadAndExecute
            }
            Initialize-YetiLogDirectories -Directories $logDirectories -ServerSid $serverSid.Value -MonitorSid $monitorSid.Value
            # Preserve key ACLs: save the current DACL and add only server read access.
            # Neither the monitor nor the general LocalService account receives new key access.
            foreach ($path in $keyPaths) {
                $acl = Get-Acl -LiteralPath $path
                $originalKeyAcls[$path] = $acl.GetSecurityDescriptorSddlForm([Security.AccessControl.AccessControlSections]::Access)
                $rule = [Security.AccessControl.FileSystemAccessRule]::new(
                    $serverSid, [Security.AccessControl.FileSystemRights]::Read,
                    [Security.AccessControl.AccessControlType]::Allow)
                $acl.AddAccessRule($rule)
                Set-Acl -LiteralPath $path -AclObject $acl
            }
            # 8. Verify services and key access without making clock readiness an installation prerequisite.
            Start-YetiServices -Server $server -TlsCertificate $tls -SkipClockReadiness
            Set-YetiServiceIntegration -Directory $Settings.InstallDirectory -Port $Settings.Port
            Write-Host 'Installed both LocalService services and verified the TSA listener and certificate access. Clock readiness is monitored separately.'
        }
        catch {
            # Preserve the original failure; report rollback errors without masking it.
            $failure = $_
            Write-Warning "Installation failed: $failure. Rolling back service registrations and private-key ACLs."
            # Reverse order stops/removes the dependent server before the monitor.
            for ($index = $createdServices.Count - 1; $index -ge 0; $index--) {
                $name = $createdServices[$index]
                try {
                    $service = Get-Service -Name $name
                    if ($service.Status -ne 'Stopped') {
                        Stop-Service -Name $name -ErrorAction Stop
                        $service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
                    }
                    Invoke-YetiSc @('delete', $name)
                }
                catch { Write-Warning "Service rollback failed for ${name}: $_" }
            }
            # Restore only the saved access rules (DACL), not the owner or audit rules.
            foreach ($path in $originalKeyAcls.Keys) {
                try {
                    $acl = Get-Acl -LiteralPath $path
                    $acl.SetSecurityDescriptorSddlForm($originalKeyAcls[$path], [Security.AccessControl.AccessControlSections]::Access)
                    Set-Acl -LiteralPath $path -AclObject $acl
                }
                catch { Write-Warning "Private-key ACL rollback failed for ${path}: $_" }
            }
            # Leave pre-existing event sources untouched.
            foreach ($name in $createdSources) {
                try { [Diagnostics.EventLog]::DeleteEventSource($name) }
                catch { Write-Warning "Event source rollback failed for ${name}: $_" }
            }
            # Retain files for diagnosis; a retry requires explicit preparation.
            Write-Warning "Files remain in $($Settings.InstallDirectory) and $($Settings.DataDirectory). Review and remove them manually before retrying."
            throw $failure
        }
    }
    finally {
        foreach ($certificate in $certificates) { $certificate.Dispose() }
        $store.Dispose()
    }
}

# Direct execution collects installation settings and forwards -WhatIf.
# Dot-sourcing (". .\Install-YetiTsa.ps1") loads helpers only, for example for tests/Get-Help.
if ($MyInvocation.InvocationName -ne '.') {
    Invoke-YetiTsaInstallation -Settings @{
        TsaCertificateThumbprint = $TsaCertificateThumbprint; TlsCertificateThumbprint = $TlsCertificateThumbprint
        NonInteractive = [bool]$NonInteractive; Uninstall = [bool]$Uninstall; NtpServer = $NtpServer; NtpPort = $NtpPort
        NtsServer = $NtsServer; NtsPort = $NtsPort; MinimumSources = $MinimumSources; MinimumNtsSources = $MinimumNtsSources
        InstallDirectory = $InstallDirectory; DataDirectory = $DataDirectory; ProgramDirectory = $ProgramDirectory
        Http = [bool]$Http; Port = $Port; AllowedHosts = $AllowedHosts; PolicyOid = $PolicyOid
        ExplicitParameters = @($PSBoundParameters.Keys)
    } -WhatIf:$WhatIfPreference
}
