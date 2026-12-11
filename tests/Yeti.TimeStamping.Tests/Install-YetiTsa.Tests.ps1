$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$installer = Join-Path $root 'tools\Install-YetiTsa.ps1'
. $installer
$actualTsaTrustCheck = ${function:Get-YetiTsaTrustError}
$script:tsaTrustFailures = @{}

function Get-YetiTsaTrustError {
    param($Certificate, [DateTime]$Now = [DateTime]::UtcNow)
    if ($script:tsaTrustFailures.ContainsKey($Certificate.Thumbprint)) {
        return $script:tsaTrustFailures[$Certificate.Thumbprint]
    }
}

function Get-CimInstance {
    param([string]$ClassName, [string]$Filter)
}

function Assert-Test {
    param([bool]$Condition, [string]$Message)
    if (-not $Condition) { throw $Message }
}

function Assert-Fails {
    param([scriptblock]$Action, [string]$MessagePattern)
    $failure = $null
    try { & $Action | Out-Null } catch { $failure = $_ }
    Assert-Test ($null -ne $failure -and $failure.ToString() -like $MessagePattern) "Expected failure: $MessagePattern; actual: $failure"
}

foreach ($parameterName in @('TsaCertificateThumbprint', 'CertificateThumbprint', 'Thumbprint')) {
    $boundThumbprint = & {
        param($InstallerPath, $ParameterName)
        $arguments = @{ $ParameterName = '0123456789ABCDEF0123456789ABCDEF01234567' }
        . $InstallerPath @arguments
        return $TsaCertificateThumbprint
    } $installer $parameterName
    Assert-Test ($boundThumbprint -eq '0123456789ABCDEF0123456789ABCDEF01234567') `
        "Installer parameter -$parameterName did not bind to the TSA certificate selection."
}

function New-TestCertificate {
    param([string]$Name, [string[]]$Ekus = @('1.3.6.1.5.5.7.3.8'), [bool]$Critical = $true,
        [int]$Days = 2, [int]$Starts = -2, [bool]$Ca = $false, [int]$Bits = 2048)
    if ($PSVersionTable.PSVersion.Major -le 5) {
        $rsa = [Security.Cryptography.RSACryptoServiceProvider]::new($Bits)
        $rsa.PersistKeyInCsp = $false
    }
    else { $rsa = [Security.Cryptography.RSA]::Create($Bits) }
    try {
        $request = [Security.Cryptography.X509Certificates.CertificateRequest]::new("CN=$Name", $rsa,
            [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pkcs1)
        $usages = [Security.Cryptography.OidCollection]::new()
        foreach ($eku in $Ekus) { $usages.Add([Security.Cryptography.Oid]::new($eku)) | Out-Null }
        $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]::new($usages, $Critical))
        $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509KeyUsageExtension]::new(
            [Security.Cryptography.X509Certificates.X509KeyUsageFlags]::DigitalSignature, $true))
        $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]::new($Ca, $false, 0, $true))
        return $request.CreateSelfSigned([DateTimeOffset]::UtcNow.AddDays($Starts), [DateTimeOffset]::UtcNow.AddDays($Days))
    }
    finally { $rsa.Dispose() }
}

$certificates = [Collections.Generic.List[Security.Cryptography.X509Certificates.X509Certificate2]]::new()
$temporary = Join-Path ([IO.Path]::GetTempPath()) ("YetiInstaller.Tests." + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($temporary) | Out-Null
try {
    $short = New-TestCertificate Short
    $long = New-TestCertificate Long -Days 10
    $expired = New-TestCertificate Expired -Days -1
    $future = New-TestCertificate Future -Starts 1 -Days 100
    $tls = New-TestCertificate TLS -Ekus @('1.3.6.1.5.5.7.3.1') -Critical $false -Days 20
    $tlsLong = New-TestCertificate TLSLong -Ekus @('1.3.6.1.5.5.7.3.1') -Critical $false -Days 25
    $mixed = New-TestCertificate Mixed -Ekus @('1.3.6.1.5.5.7.3.8', '1.3.6.1.5.5.7.3.1') -Days 30
    $noncritical = New-TestCertificate Noncritical -Critical $false -Days 40
    $ca = New-TestCertificate CA -Ca $true -Days 50
    $weak = New-TestCertificate Weak -Bits 1024 -Days 60
    $publicOnly = [Security.Cryptography.X509Certificates.X509Certificate2]::new($long.RawData)
    foreach ($certificate in @($short, $long, $expired, $future, $tls, $tlsLong, $mixed, $noncritical, $ca, $weak, $publicOnly)) {
        $certificates.Add($certificate)
    }
    foreach ($invalid in @($expired, $future, $tls, $mixed, $noncritical, $ca, $weak, $publicOnly)) {
        Assert-Test (-not (Test-YetiCertificate $invalid TSA)) "Accepted unsuitable TSA certificate: $($invalid.Subject)"
    }
    Assert-Test (Test-YetiCertificate $tls TLS) 'Rejected TLS certificate.'
    Assert-Test (-not (Test-YetiCertificate $long TLS)) 'Accepted TSA certificate for TLS.'
    Assert-Fails { Get-YetiPrivateKeyPath $long } '*key*'

    if ([Environment]::OSVersion.Platform -eq [PlatformID]::Win32NT) {
        $parameters = [Security.Cryptography.CspParameters]::new(12, 'Microsoft RSA SChannel Cryptographic Provider',
            ('YetiInstaller.Csp.Tests.' + [Guid]::NewGuid().ToString('N')))
        $parameters.Flags = [Security.Cryptography.CspProviderFlags]::NoPrompt
        $legacyRsa = [Security.Cryptography.RSACryptoServiceProvider]::new(2048, $parameters)
        $issuer = [Security.Cryptography.RSACryptoServiceProvider]::new(2048)
        $issuer.PersistKeyInCsp = $false
        $publicCertificate = $null
        $legacyCertificate = $null
        $adapted = $null
        try {
            $request = [Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=Yeti CSP Test', $legacyRsa,
                [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pkcs1)
            $generator = [Security.Cryptography.X509Certificates.X509SignatureGenerator]::CreateForRSA(
                $issuer, [Security.Cryptography.RSASignaturePadding]::Pkcs1)
            $publicCertificate = $request.Create($request.SubjectName, $generator, [DateTimeOffset]::UtcNow.AddMinutes(-1),
                [DateTimeOffset]::UtcNow.AddDays(1), [Guid]::NewGuid().ToByteArray())
            $legacyCertificate = [Security.Cryptography.X509Certificates.RSACertificateExtensions]::CopyWithPrivateKey($publicCertificate, $legacyRsa)
            $adapted = [Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($legacyCertificate)
            Assert-Test ($adapted -is [Security.Cryptography.RSACng]) 'Legacy CSP fixture did not reproduce the CNG adapter.'
            $info = Get-YetiLegacyRsaKeyInfo $adapted.Key
            Assert-Test ($info.UniqueKeyContainerName -eq $legacyRsa.CspKeyContainerInfo.UniqueKeyContainerName -and
                -not $info.MachineKeyStore -and -not $info.HardwareDevice) 'CNG adapter resolved the wrong legacy CSP container or context.'
            $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
            try { $userSid = $identity.User.Value }
            finally { $identity.Dispose() }
            $keyFile = Join-Path $env:APPDATA ("Microsoft\Crypto\RSA\$userSid\" + $info.UniqueKeyContainerName)
            Assert-Test (Test-Path -LiteralPath $keyFile -PathType Leaf) 'Resolved CSP container does not identify its existing key file.'
            Assert-Fails { Get-YetiPrivateKeyPath $legacyCertificate } "*$($legacyCertificate.Thumbprint)*user key*Microsoft RSA SChannel Cryptographic Provider*"
        }
        finally {
            if ($null -ne $adapted) { $adapted.Dispose() }
            if ($null -ne $legacyCertificate) { $legacyCertificate.Dispose() }
            if ($null -ne $publicCertificate) { $publicCertificate.Dispose() }
            $issuer.Dispose()
            $legacyRsa.PersistKeyInCsp = $false
            $legacyRsa.Dispose()
        }
    }

    $untrustedReason = 'UntrustedRoot'
    if ([Environment]::OSVersion.Platform -eq [PlatformID]::Win32NT) {
        $untrustedReason = & $actualTsaTrustCheck -Certificate $long
        Assert-Test ($untrustedReason -like '*UntrustedRoot*') 'Machine chain validation accepted an untrusted self-signed TSA certificate.'
    }
    $script:tsaTrustFailures[$long.Thumbprint] = $untrustedReason
    Assert-Test (Test-YetiCertificate $long TSA) 'Trust regression fixture does not meet the TSA metadata requirements.'
    $skipped = @()
    $trustedSelection = Select-YetiCertificate @($short, $long) TSA -NonInteractive `
        -WarningVariable skipped -WarningAction SilentlyContinue
    Assert-Test ($trustedSelection.Thumbprint -eq $short.Thumbprint) 'Selected an untrusted TSA certificate with a later expiry instead of the trusted candidate.'
    Assert-Test (@($skipped).Count -eq 1 -and $skipped[0].ToString().Contains($long.Thumbprint) -and
        $skipped[0].ToString().Contains('UntrustedRoot')) 'Excluded TSA candidate has no explicit trust diagnostic.'
    Assert-Fails {
        Select-YetiCertificate @($short, $long) TSA $long.Thumbprint -NonInteractive
    } '*specified TSA certificate is not trusted by LocalMachine*UntrustedRoot*'
    Assert-Fails {
        Select-YetiCertificate @($long) TSA -NonInteractive -WarningAction SilentlyContinue
    } '*No trusted TSA signing certificate*'
    $script:tsaTrustFailures.Remove($long.Thumbprint)
    $script:tsaTrustFailures[$tls.Thumbprint] = 'UntrustedRoot'

    $selection = @($short, $long, $expired, $future, $tls, $mixed, $noncritical, $ca, $weak)
    function Read-Host { return 'yes' }
    Assert-Test ((Select-YetiCertificate $selection TSA).Thumbprint -eq $long.Thumbprint) 'Did not choose the latest NotAfter.'
    function Read-Host { throw 'Unexpected interactive prompt.' }
    Assert-Test ((Select-YetiCertificate @($tls, $tlsLong) TLS -NonInteractive).Thumbprint -eq $tlsLong.Thumbprint) 'TLS automatic selection did not use latest NotAfter.'
    Assert-Test ((Select-YetiCertificate @($tls, $tlsLong) TLS $tls.Thumbprint -NonInteractive).Thumbprint -eq $tls.Thumbprint) 'Ignored explicit TLS thumbprint.'
    function Read-Host {
        param([string]$Prompt)
        if ($Prompt -eq 'TLS certificate number') { return '2' }
        return 'y'
    }
    Assert-Test ((Select-YetiCertificate @($tls, $tlsLong) TLS).Thumbprint -eq $tls.Thumbprint) 'Ignored interactive TLS selection.'
    $script:certificateAnswers = [Collections.Generic.Queue[string]]::new()
    foreach ($answer in @('!', '', '0', '-1', '3', '2147483648', ' 2 ', '?', '', ' YES ')) {
        $script:certificateAnswers.Enqueue($answer)
    }
    function Read-Host {
        if ($script:certificateAnswers.Count -eq 0) { throw 'Unexpected additional certificate prompt.' }
        return $script:certificateAnswers.Dequeue()
    }
    $inputWarnings = @()
    $retriedSelection = Select-YetiCertificate @($tls, $tlsLong) TLS `
        -WarningVariable inputWarnings -WarningAction SilentlyContinue
    Assert-Test ($retriedSelection.Thumbprint -eq $tls.Thumbprint -and $script:certificateAnswers.Count -eq 0) `
        'Invalid input did not retry through selection and confirmation, or silently selected the default certificate.'
    Assert-Test (@($inputWarnings).Count -eq 8) 'Invalid certificate answers did not produce visible diagnostics.'
    foreach ($answer in @('!', ' Q ')) { $script:certificateAnswers.Enqueue($answer) }
    Assert-Fails {
        Select-YetiCertificate @($tls, $tlsLong) TLS -WarningAction SilentlyContinue
    } '*Installation cancelled*'
    Assert-Test ($script:certificateAnswers.Count -eq 0) 'Explicit cancellation was not read after invalid certificate input.'
    function Read-Host { throw 'Unexpected interactive prompt.' }
    Assert-Test ((Select-YetiCertificate $selection TSA $short.Thumbprint.ToLowerInvariant() -NonInteractive).Thumbprint -eq $short.Thumbprint) 'Ignored explicit TSA thumbprint.'
    Assert-Test ((Select-YetiCertificate $selection TSA -NonInteractive).Thumbprint -eq $long.Thumbprint) 'TSA automatic selection without thumbprint did not use latest NotAfter.'
    Assert-Fails { Select-YetiCertificate @($tls, $expired, $future) TSA -NonInteractive } '*No valid TSA certificate with a private key*'
    Assert-Fails { Select-YetiCertificate $selection TSA ('0' * 40) -NonInteractive } '*missing or unsuitable*'
    Assert-Fails { Select-YetiCertificate $selection TSA $tls.Thumbprint -NonInteractive } '*missing or unsuitable*'
    Assert-Fails { Select-YetiCertificate $selection TSA 'invalid' -NonInteractive } '*Invalid TSA thumbprint*'
    Assert-Fails { Select-YetiCertificate @($long, $long) TSA $long.Thumbprint -NonInteractive } '*missing or unsuitable*'
    function Read-Host { return ' no ' }
    Assert-Fails { Select-YetiCertificate $selection TSA } '*Installation cancelled*'
    function Read-Host { throw 'Unexpected interactive prompt.' }

    Assert-Fails { Invoke-YetiTsaInstallation -Settings @{ NonInteractive = $true } } '*requires -PolicyOid*'
    foreach ($emptyOid in @('', ' ')) {
        Assert-Fails { Invoke-YetiTsaInstallation -Settings @{ NonInteractive = $true; PolicyOid = $emptyOid } } '*requires -PolicyOid*'
    }

    $script:policyAnswers = [Collections.Generic.Queue[string]]::new()
    foreach ($answer in @('', ' ', '1.40.1', '1.02.3', ' 1.3.6.1.4.1.55555.1 ')) {
        $script:policyAnswers.Enqueue($answer)
    }
    function Read-Host {
        if ($script:policyAnswers.Count -eq 0) { throw 'Unexpected additional policy prompt.' }
        return $script:policyAnswers.Dequeue()
    }
    $policyWarnings = @()
    $policy = Read-YetiPolicyOid -WarningVariable policyWarnings -WarningAction SilentlyContinue
    Assert-Test ($policy -eq '1.3.6.1.4.1.55555.1' -and $script:policyAnswers.Count -eq 0) `
        'Empty or invalid policy input did not retry, or valid input was not trimmed.'
    Assert-Test (@($policyWarnings).Count -eq 4) 'Invalid policy answers did not produce visible diagnostics.'
    $script:policyAnswers.Enqueue(' Q ')
    Assert-Fails { Read-YetiPolicyOid } '*Installation cancelled*'
    function Read-Host { throw 'Unexpected interactive prompt.' }

    $server = Get-Content -LiteralPath (Join-Path $root 'src\Yeti.TimeStamping.Server\appsettings.json') -Raw | ConvertFrom-Json
    $monitor = Get-Content -LiteralPath (Join-Path $root 'src\Yeti.TimeStamping.ClockMonitor\appsettings.json') -Raw | ConvertFrom-Json
    $defaultClock = Get-YetiClockSettings @{
        NtpServer = $NtpServer; NtpPort = $NtpPort; NtsServer = $NtsServer; NtsPort = $NtsPort
    }
    $expectedHosts = @{
        ntp = @('time.windows.com', 'time.nist.gov')
        nts = @('time.cloudflare.com', 'nts.netnod.se')
    }
    foreach ($protocol in @('ntp', 'nts')) {
        $defaultSources = @($defaultClock.Sources | Where-Object Protocol -eq $protocol)
        Assert-Test ($defaultSources.Count -eq $expectedHosts[$protocol].Count -and
            ($defaultSources.Server -join ',') -eq ($expectedHosts[$protocol] -join ',')) "Incorrect $protocol default server list."
        $expectedPort = if ($protocol -eq 'ntp') { 123 } else { 4460 }
        Assert-Test (@($defaultSources | Where-Object Port -ne $expectedPort).Count -eq 0) "Incorrect optional $protocol port default."
    }
    $templateSources = @($monitor.ClockMonitor.Sources)
    $defaultSourceJson = ConvertTo-Json -InputObject $defaultClock.Sources -Depth 5 -Compress
    $templateSourceJson = ConvertTo-Json -InputObject $templateSources -Depth 5 -Compress
    Assert-Test ($defaultSourceJson -eq $templateSourceJson) 'Monitor template and installer default sources differ.'
    Assert-Test ($defaultClock.NtpServer -eq $expectedHosts.ntp[0] -and
        $monitor.ClockMonitor.NtpServer -eq $defaultClock.NtpServer) 'Legacy NTP defaults do not use the first configured NTP source.'
    $diagnosticChecks = @(
        [pscustomobject]@{
            Source = [pscustomobject]@{ Protocol = 'ntp'; Server = 'slow.example.test'; EffectivePort = 123 }
            Measurement = [pscustomobject]@{ RoundTripMilliseconds = 900; OffsetMilliseconds = 1 }
            WithinLimits = $false; Error = 'Round trip: 900 ms (maximum 500 ms).'
        },
        [pscustomobject]@{
            Source = [pscustomobject]@{ Protocol = 'nts'; Server = 'typo.example.test'; EffectivePort = 4460 }
            Measurement = $null; WithinLimits = $false; Error = 'DNS lookup failed.'
        },
        [pscustomobject]@{
            Source = [pscustomobject]@{ Protocol = 'ntp'; Server = 'valid.example.test'; EffectivePort = 123 }
            Measurement = [pscustomobject]@{ RoundTripMilliseconds = 10; OffsetMilliseconds = 1 }
            WithinLimits = $true; Error = $null
        }
    )
    $diagnosticWarnings = @(Write-YetiClockSourceChecks -Checks $diagnosticChecks -ConfigurationPath 'monitor-settings.json' 3>&1)
    Assert-Test ($diagnosticWarnings.Count -eq 2 -and
        $diagnosticWarnings[0].ToString() -like '*valid protocol response*900 ms*Installation will continue*monitor-settings.json*' -and
        $diagnosticWarnings[1].ToString() -like '*invalid or unreachable*DNS lookup failed*Installation will continue*') `
        'Source validity or measurement-limit failures aborted installation or lacked actionable warnings.'
    Assert-Fails { Write-YetiClockSourceChecks -Checks @() } '*returned no results*'
    $interval = $server.Timestamping.ClientRequestIntervalSeconds
    $monitorRoundTrip = $monitor.ClockMonitor.MaximumRoundTripMilliseconds
    $settings = @{
        TsaCertificateThumbprint = $long.Thumbprint; TlsCertificateThumbprint = $tls.Thumbprint
        DataDirectory = $temporary; NtpServer = 'time.example.test'; NtpPort = 124; Port = 8443; AllowedHosts = 'tsa.example.test'
    }
    Assert-Fails { New-YetiConfigurations $server $monitor $settings } '*Supply -PolicyOid*'
    $server.Timestamping.PolicyOid = '1.3.6.1.4.1.55555.2'
    Assert-Fails { New-YetiConfigurations $server $monitor $settings } '*Supply -PolicyOid*'
    $settings.PolicyOid = $policy
    $configuration = New-YetiConfigurations $server $monitor $settings
    Assert-Test ($configuration.Server.Timestamping.CertificateStoreLocation -eq 'LocalMachine') 'Incorrect certificate store location.'
    Assert-Test ($configuration.Server.Timestamping.CertificateThumbprint -eq $long.Thumbprint) 'Incorrect TSA certificate.'
    Assert-Test ($configuration.Server.WebServer.CertificateThumbprint -eq $tls.Thumbprint) 'Incorrect TLS certificate.'
    Assert-Test ($configuration.Server.WebServer.Protocol -eq 'https' -and $configuration.Server.WebServer.Port -eq 8443) 'Incorrect HTTPS endpoint.'
    Assert-Test ($configuration.Server.WebServer.ListenAddress -eq '*') 'Installer did not select all available IPv4/IPv6 addresses.'
    Assert-Test ($configuration.Server.Logging.File.Path -eq (Join-Path $temporary 'Logs\Server\server.log') -and
        $configuration.Monitor.Logging.File.Path -eq (Join-Path $temporary 'Logs\ClockMonitor\clock-monitor.log')) 'Default logs do not follow the installation data directory.'
    Assert-Test ($null -eq $configuration.Server.Kestrel) 'Retained legacy endpoints.'
    Assert-Test ($configuration.Server.AllowedHosts -eq 'tsa.example.test') 'Incorrect AllowedHosts.'
    Assert-Test ($configuration.Server.Timestamping.PolicyOid -eq $policy) 'Did not apply the entered policy.'
    Assert-Test ($configuration.Server.Timestamping.ClientRequestIntervalSeconds -eq $interval) 'Changed client protection.'
    Assert-Test ($configuration.Monitor.ClockMonitor.MaximumRoundTripMilliseconds -eq $monitorRoundTrip) 'Changed NTP measurement limits.'
    Assert-Test ($configuration.Monitor.ClockMonitor.NtpServer -eq 'time.example.test' -and $configuration.Monitor.ClockMonitor.NtpPort -eq 124) 'Incorrect NTP configuration.'
    Assert-Test ($null -ne $configuration.Monitor.ClockMonitor.Sources -and
        @($configuration.Monitor.ClockMonitor.Sources).Count -eq 0) 'Legacy NTP must retain an empty, non-null source list.'
    Assert-Test ($configuration.Server.Timestamping.ClockAttestationPath -eq $configuration.Monitor.ClockMonitor.AttestationPath -and
        $configuration.Monitor.ClockMonitor.AttestationPath -eq (Join-Path $temporary 'clock-attestation.json')) 'Services do not share the configured attestation.'
    $settings.Http = $true
    $settings.Port = $null
    $settings.TlsCertificateThumbprint = ''
    $configuration = New-YetiConfigurations $server $monitor $settings
    Assert-Test ($configuration.Server.WebServer.Protocol -eq 'http' -and $configuration.Server.WebServer.Port -eq 80 -and
        $configuration.Server.WebServer.CertificateThumbprint -eq '') 'HTTP did not explicitly disable TLS.'
    $settings.Http = $false
    $configuration = New-YetiConfigurations $server $monitor $settings
    Assert-Test ($configuration.Server.WebServer.Protocol -eq 'https' -and $configuration.Server.WebServer.Port -eq 443 -and
        $configuration.Server.WebServer.CertificateThumbprint -eq '') 'Default HTTPS/automatic TLS configuration is incorrect.'
    $settings.PolicyOid = ''
    Assert-Fails { New-YetiConfigurations $server $monitor $settings } '*Supply -PolicyOid*'
    $settings.PolicyOid = '1.3.6.1.4.1.55555.1'
    $configuration = New-YetiConfigurations $server $monitor $settings
    Assert-Test ($configuration.Server.Timestamping.PolicyOid -eq $settings.PolicyOid) 'Ignored policy override.'
    foreach ($validOid in @('0.39', '1.39.0', '2.40', '2.123456789012345678901234567890.0')) {
        $settings.PolicyOid = $validOid
        $configuration = New-YetiConfigurations $server $monitor $settings
        Assert-Test ($configuration.Server.Timestamping.PolicyOid -eq $validOid) "Rejected valid OID: $validOid"
    }
    foreach ($invalidOid in @('3.0', '0.40', '1.40.1', '1', '1.02.3', '1..2', '1.2.', '1.-2', '1.2a', ' 1.2', ' ', "1.2`n")) {
        $settings.PolicyOid = $invalidOid
        Assert-Fails { New-YetiConfigurations $server $monitor $settings } '*Invalid PolicyOid*'
        Assert-Fails { Invoke-YetiTsaInstallation -Settings @{ NonInteractive = $true; PolicyOid = $invalidOid } } '*PolicyOid*'
    }
    $settings.PolicyOid = '1.3.6.1.4.1.55555.1'
    $settings.NtpServer = @('time.example.test', 'backup.example.test')
    $configuration = New-YetiConfigurations $server $monitor $settings
    Assert-Test ($configuration.Monitor.ClockMonitor.Sources.Count -eq 2 -and
        $configuration.Monitor.ClockMonitor.MinimumSources -eq 2 -and
        $configuration.Monitor.ClockMonitor.MinimumNtsSources -eq 0) 'Default quorum must allow two NTP sources without requiring NTS.'
    $settings.NtsServer = @('secure.example.test')
    $settings.NtsPort = 4461
    $settings.MinimumSources = 2
    $settings.MinimumNtsSources = 1
    $configuration = New-YetiConfigurations $server $monitor $settings
    $sources = @($configuration.Monitor.ClockMonitor.Sources)
    Assert-Test ($sources.Count -eq 3 -and $sources[2].Protocol -eq 'nts' -and $sources[2].Port -eq 4461) 'Incorrect mixed NTP/NTS sources.'
    Assert-Test ($configuration.Monitor.ClockMonitor.MinimumSources -eq 2 -and
        $configuration.Monitor.ClockMonitor.MinimumNtsSources -eq 1) 'Incorrect clock quorum.'
    $roundTrip = $configuration.Monitor.ClockMonitor.MaximumRoundTripMilliseconds
    $settings.NtsServer = @('secure.example.test', 'other-secure.example.test')
    $settings.NtpServer = @()
    $configuration = New-YetiConfigurations $server $monitor $settings
    Assert-Test (@($configuration.Monitor.ClockMonitor.Sources).Count -eq 2 -and
        $configuration.Monitor.ClockMonitor.Sources[0].Protocol -eq 'nts') 'NTS-only sources were not configured.'
    $jsonRoundTrip = $configuration.Monitor | ConvertTo-Json -Depth 20 | ConvertFrom-Json
    Assert-Test ($jsonRoundTrip.ClockMonitor.Sources.Count -eq 2 -and
        $jsonRoundTrip.ClockMonitor.MaximumRoundTripMilliseconds -eq $roundTrip) 'Source list or measurement limits lost during JSON serialization.'
    $settings.MinimumSources = 3
    Assert-Fails { New-YetiConfigurations $server $monitor $settings } '*Impossible clock quorum*'
    $settings.MinimumSources = 2
    $settings.NtsServer = @('secure.example.test', 'SECURE.EXAMPLE.TEST.')
    Assert-Fails { New-YetiConfigurations $server $monitor $settings } '*distinct protocol/host time sources*'
    $settings.NtsServer = @('https://secure.example.test')
    Assert-Fails { New-YetiConfigurations $server $monitor $settings } '*Invalid NTP or NTS host*'
    $settings.NtsServer = @('secure.example.test')
    $settings.NtpServer = @('time.example.test')
    $server.Timestamping.ClockAttestationMaxAgeSeconds = $monitor.ClockMonitor.IntervalSeconds + $monitor.ClockMonitor.TimeoutSeconds
    Assert-Fails { New-YetiConfigurations $server $monitor $settings } '*twice for parallel sources*'
    $server.Timestamping.ClockAttestationMaxAgeSeconds = $monitor.ClockMonitor.IntervalSeconds + 2 * $monitor.ClockMonitor.TimeoutSeconds
    New-YetiConfigurations $server $monitor $settings | Out-Null
    $settings.NtpServer = @()
    $settings.MinimumSources = 1
    $configuration = New-YetiConfigurations $server $monitor $settings
    $single = $configuration.Monitor | ConvertTo-Json -Depth 20 | ConvertFrom-Json
    Assert-Test ($single.ClockMonitor.Sources -is [Array] -and $single.ClockMonitor.Sources.Count -eq 1 -and
        $single.ClockMonitor.Sources[0].Protocol -eq 'nts') 'Single NTS source did not remain a JSON array.'
    $server.Timestamping.ClockAttestationMaxAgeSeconds = 5
    Assert-Fails { New-YetiConfigurations $server $monitor $settings } '*must cover the monitor interval*'

    if ([Environment]::OSVersion.Platform -eq [PlatformID]::Win32NT) {
        Assert-Fails { Get-YetiDestination 'C:\' } '*new absolute local directory*'
        Assert-Fails { Get-YetiDestination $temporary } '*new absolute local directory*'
        $logInstall = Join-Path $temporary 'Programs'
        $logPackage = Join-Path $temporary 'Package'
        $logDirectories = Get-YetiLogDirectories -Server $server -Monitor $monitor -InstallDirectory $logInstall `
            -DataDirectory $temporary -PackageDirectory $logPackage
        Assert-Test ($logDirectories.Server -eq (Join-Path $temporary 'Logs\Server') -and
            -not (Test-Path -LiteralPath $logDirectories.Server)) 'Log preflight changed the filesystem or resolved an incorrect path.'
        $oldServerLog = $server.Logging.File.Path
        $oldMonitorLog = $monitor.Logging.File.Path
        foreach ($invalidLog in @('relative.log', '\\server\share\service.log', (Join-Path $temporary 'service.log'),
            (Join-Path $logInstall 'Logs\service.log'), (Join-Path $logPackage 'Logs\service.log'),
            $oldMonitorLog, (Join-Path (Split-Path $oldMonitorLog -Parent) 'Nested\service.log'))) {
            $server.Logging.File.Path = $invalidLog
            Assert-Fails {
                Get-YetiLogDirectories -Server $server -Monitor $monitor -InstallDirectory $logInstall `
                    -DataDirectory $temporary -PackageDirectory $logPackage
            } '*log*'
        }
        $server.Logging.File.Path = Join-Path $temporary 'Custom\Server\custom.log'
        $settings.DataDirectory = $temporary
        $server.Timestamping.ClockAttestationMaxAgeSeconds = 90
        New-YetiConfigurations $server $monitor $settings | Out-Null
        Assert-Test ($server.Logging.File.Path -eq (Join-Path $temporary 'Custom\Server\custom.log')) 'Installer replaced a custom log path.'
        $server.Logging.File.Path = $oldServerLog
        $legacyServer = [pscustomobject]@{}
        $legacyMonitor = [pscustomobject]@{}
        $legacyDirectories = Get-YetiLogDirectories -Server $legacyServer -Monitor $legacyMonitor -InstallDirectory $logInstall `
            -DataDirectory $temporary -PackageDirectory $logPackage
        Assert-Test ($legacyDirectories.Server -eq (Join-Path $env:ProgramData 'yeti-time-stamping\Logs\Server') -and
            $null -eq $legacyServer.Logging -and $null -eq $legacyMonitor.Logging) 'Legacy log defaults changed installed configuration.'
        $acl = Get-Acl -LiteralPath $temporary
        $serverSid = 'S-1-5-80-1-2-3-4-5'
        $monitorSid = 'S-1-5-80-5-4-3-2-1'
        try {
            Set-YetiDirectoryAcl $temporary @{
                $serverSid = [Security.AccessControl.FileSystemRights]::ReadAndExecute
                $monitorSid = [Security.AccessControl.FileSystemRights]::Modify
            }
            $installed = Get-Acl -LiteralPath $temporary
            $rules = @($installed.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier]))
            $service = @($rules | Where-Object { $_.IdentityReference.Value -eq $serverSid })
            Assert-Test ($installed.AreAccessRulesProtected -and $rules.Count -eq 4) 'Directory ACL allows unintended principals.'
            Assert-Test ($service.Count -eq 1 -and ($service[0].FileSystemRights -band [Security.AccessControl.FileSystemRights]::Write) -eq 0) 'TSA can modify the monitor attestation.'
            Assert-Test (@($rules | Where-Object { $_.IdentityReference.Value -eq 'S-1-5-19' }).Count -eq 0) 'Granted rights to all LocalService processes.'
            $service = @($rules | Where-Object { $_.IdentityReference.Value -eq $monitorSid })
            Assert-Test (($service[0].FileSystemRights -band [Security.AccessControl.FileSystemRights]::Modify) -eq [Security.AccessControl.FileSystemRights]::Modify) 'Monitor cannot maintain its attestation.'
        }
        finally {
            & "$env:SystemRoot\System32\icacls.exe" $temporary /reset | Out-Host
            if ($LASTEXITCODE -ne 0) { throw 'Cannot restore the temporary directory ACL.' }
        }

        $script:testSetYetiDirectoryAcl = ${function:Set-YetiDirectoryAcl}
        function Set-YetiDirectoryAcl {
            param([string]$Path, [hashtable]$ServiceRules = @{})
            $ServiceRules[[Security.Principal.WindowsIdentity]::GetCurrent().User.Value] = [Security.AccessControl.FileSystemRights]::FullControl
            & $script:testSetYetiDirectoryAcl -Path $Path -ServiceRules $ServiceRules
        }
        $dataAcl = (Get-Acl -LiteralPath $temporary).Sddl
        Initialize-YetiLogDirectories -Directories $logDirectories -ServerSid $serverSid -MonitorSid $monitorSid
        foreach ($component in @('Server', 'ClockMonitor')) {
            $logAcl = Get-Acl -LiteralPath $logDirectories[$component]
            $logRules = @($logAcl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier]))
            $ownerSid = if ($component -eq 'Server') { $serverSid } else { $monitorSid }
            $otherSid = if ($component -eq 'Server') { $monitorSid } else { $serverSid }
            $writer = @($logRules | Where-Object { $_.IdentityReference.Value -eq $ownerSid })
            Assert-Test ($logAcl.AreAccessRulesProtected -and $logRules.Count -eq 4 -and $writer.Count -eq 1 -and
                ($writer[0].FileSystemRights -band [Security.AccessControl.FileSystemRights]::Modify) -eq
                    [Security.AccessControl.FileSystemRights]::Modify) 'Service cannot maintain its own protected logs.'
            Assert-Test (@($logRules | Where-Object { $_.IdentityReference.Value -in @($otherSid, 'S-1-5-19') }).Count -eq 0) 'Log ACL granted another service access.'
        }
        Assert-Test ((Get-Acl -LiteralPath $temporary).Sddl -eq $dataAcl) 'Log provisioning changed attestation directory ACLs.'

        $workspace = Join-Path $temporary 'Update'
        $installedDirectory = Join-Path $workspace 'Installed'
        $packageDirectory = Join-Path $workspace 'Package'
        $dataDirectory = Join-Path $workspace 'Data'
        [IO.Directory]::CreateDirectory($dataDirectory) | Out-Null
        $protectedConfigurations = Get-YetiConfigurationPaths (Join-Path $dataDirectory 'PermissionTest')
        Set-YetiDirectoryAcl $dataDirectory @{
            $serverSid = [Security.AccessControl.FileSystemRights]::ReadAndExecute
            $monitorSid = [Security.AccessControl.FileSystemRights]::Modify
        }
        $dataSddl = (Get-Acl -LiteralPath $dataDirectory).Sddl
        Initialize-YetiConfigurationDirectories -Paths $protectedConfigurations -ServerSid $serverSid -MonitorSid $monitorSid
        foreach ($component in @('Server', 'ClockMonitor')) {
            [IO.File]::WriteAllText($protectedConfigurations[$component], '{"configuration":"protected"}')
        }
        foreach ($component in @('Server', 'ClockMonitor')) {
            $configAcl = Get-Acl -LiteralPath (Split-Path $protectedConfigurations[$component] -Parent)
            $configRules = @($configAcl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier]))
            $ownerSid = if ($component -eq 'Server') { $serverSid } else { $monitorSid }
            $otherSid = if ($component -eq 'Server') { $monitorSid } else { $serverSid }
            $reader = @($configRules | Where-Object { $_.IdentityReference.Value -eq $ownerSid })
            Assert-Test ($configAcl.AreAccessRulesProtected -and $configRules.Count -eq 4 -and $reader.Count -eq 1 -and
                ($reader[0].FileSystemRights -band [Security.AccessControl.FileSystemRights]::ReadAndExecute) -eq
                    [Security.AccessControl.FileSystemRights]::ReadAndExecute -and
                ($reader[0].FileSystemRights -band ([Security.AccessControl.FileSystemRights]::Write -bor
                    [Security.AccessControl.FileSystemRights]::Delete)) -eq 0) 'Configuration is not read-only for its service.'
            Assert-Test (@($configRules | Where-Object { $_.IdentityReference.Value -in @($otherSid, 'S-1-5-19') }).Count -eq 0) `
                'Configuration inherited writable data permissions or grants the other service access.'
        }
        Assert-Test ((Get-Acl -LiteralPath $dataDirectory).Sddl -eq $dataSddl) 'Configuration provisioning changed attestation directory ACLs.'
        $script:initializeConfigurations = ${function:Initialize-YetiConfigurationDirectories}
        $script:configurationServerSid = $serverSid
        $script:configurationMonitorSid = $monitorSid
        function Initialize-YetiConfigurationDirectories {
            param([hashtable]$Paths)
            & $script:initializeConfigurations -Paths $Paths `
                -ServerSid $script:configurationServerSid -MonitorSid $script:configurationMonitorSid
        }
        $dataFile = Join-Path $dataDirectory 'clock-attestation.json'
        [IO.File]::WriteAllText($dataFile, 'existing-data')
        $configurationHashes = @{}
        foreach ($component in @('Server', 'ClockMonitor')) {
            $old = Join-Path $installedDirectory $component
            $new = Join-Path $packageDirectory $component
            [IO.Directory]::CreateDirectory($old) | Out-Null
            [IO.Directory]::CreateDirectory($new) | Out-Null
            [IO.File]::WriteAllText((Join-Path $old 'appsettings.json'), "{ `"custom`": `"$component`" }`r`n")
            [IO.File]::WriteAllText((Join-Path $old 'obsolete.dll'), 'old-dependency')
            [IO.File]::WriteAllText((Join-Path $old "Yeti.TimeStamping.$component.exe"), 'old-program')
            foreach ($file in @("Yeti.TimeStamping.$component.exe", "Yeti.TimeStamping.$component.dll", "Yeti.TimeStamping.$component.deps.json",
                'coreclr.dll', 'hostfxr.dll', 'hostpolicy.dll')) {
                [IO.File]::WriteAllText((Join-Path $new $file), 'new-program')
            }
            [IO.File]::WriteAllText((Join-Path $new 'appsettings.json'), '{"packageDefault":true}')
            [IO.File]::WriteAllText((Join-Path $new "Yeti.TimeStamping.$component.runtimeconfig.json"),
                '{"runtimeOptions":{"includedFrameworks":[{"name":"Microsoft.NETCore.App","version":"10.0.0"}]}}')
            $configurationHashes[$component] = (Get-FileHash -LiteralPath (Join-Path $old 'appsettings.json')).Hash
        }
        Assert-Test ((Get-YetiPackage $packageDirectory -RequireSelfContained) -eq $packageDirectory) 'Rejected self-contained package.'
        $runtimeFile = Join-Path $packageDirectory 'Server\coreclr.dll'
        Remove-Item -LiteralPath $runtimeFile
        Assert-Fails { Get-YetiPackage $packageDirectory -RequireSelfContained } '*Missing bundled runtime*'
        [IO.File]::WriteAllText($runtimeFile, 'new-program')
        $runtimeConfig = Join-Path $packageDirectory 'Server\Yeti.TimeStamping.Server.runtimeconfig.json'
        $selfContainedConfig = [IO.File]::ReadAllText($runtimeConfig)
        [IO.File]::WriteAllText($runtimeConfig, '{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}')
        Assert-Fails { Get-YetiPackage $packageDirectory -RequireSelfContained } '*self-contained package is required*'
        [IO.File]::WriteAllText($runtimeConfig, $selfContainedConfig)

        $services = @(foreach ($component in @('Server', 'ClockMonitor')) {
            [pscustomobject]@{
                Name = "Yeti.TimeStamping.$component"; StartName = 'NT AUTHORITY\LocalService'; State = 'Running'
                PathName = '"' + (Join-Path $installedDirectory "$component\Yeti.TimeStamping.$component.exe") + '"'
            }
        })
        Assert-Test ($null -eq (Get-YetiExistingInstallation -Services @())) 'Detected a nonexistent installation.'
        foreach ($name in @('TimeStamping.Server', 'TimeStamping.ClockMonitor')) {
            $legacy = [pscustomobject]@{ Name = $name }
            Assert-Fails { Get-YetiExistingInstallation -Services @($legacy) } '*Legacy TimeStamping services detected*'
            Assert-Fails { Get-YetiExistingInstallation -Services (@($legacy) + $services) } '*Legacy TimeStamping services detected*'
        }
        Assert-Fails { Get-YetiExistingInstallation -Services @($services[0]) } '*Incomplete installation*'
        $installation = Get-YetiExistingInstallation -Services $services
        Assert-Test ($installation.Directory -eq $installedDirectory) 'Did not discover the custom service directory.'
        Assert-Fails { Get-YetiExistingInstallation -Services $services -InstallDirectory $packageDirectory } '*does not match*'
        $services[0].StartName = 'LocalSystem'
        Assert-Fails { Get-YetiExistingInstallation -Services $services } '*Unsupported account or state*'
        $services[0].StartName = 'NT AUTHORITY\LocalService'
        $originalCommand = $services[0].PathName
        $services[0].PathName = '"' + (Join-Path $packageDirectory 'Server\Yeti.TimeStamping.Server.exe') + '"'
        Assert-Fails { Get-YetiExistingInstallation -Services $services } '*same supported installation directory*'
        $services[0].PathName = $originalCommand + ' --extra'
        Assert-Fails { Get-YetiExistingInstallation -Services $services } '*Unsupported service command*'
        $services[0].PathName = $originalCommand
        foreach ($parameterName in @('Port', 'TsaCertificateThumbprint')) {
            Assert-Fails {
                Invoke-YetiTsaUpdate -Settings @{ ExplicitParameters = @($parameterName) } -Installation $installation
            } '*preserve existing configuration*'
        }

        $script:firewall = $null
        $script:failFirewallWrite = $false
        $script:scCalls = [Collections.Generic.List[object]]::new()
        $script:descriptions = @{
            'Yeti.TimeStamping.Server' = 'Original server description'
            'Yeti.TimeStamping.ClockMonitor' = 'Original monitor description'
        }
        function Get-CimInstance {
            param([string]$ClassName, [string]$Filter)
            $name = $Filter.Substring(6).TrimEnd("'")
            return [pscustomobject]@{ Name = $name; Description = $script:descriptions[$name] }
        }
        function Invoke-YetiSc {
            param([string[]]$Arguments)
            $script:scCalls.Add($Arguments)
            if ($Arguments[0] -eq 'description') { $script:descriptions[$Arguments[1]] = $Arguments[2] }
        }
        function Get-NetFirewallRule {
            [CmdletBinding()]
            param([string]$PolicyStore)
            Assert-Test ($PolicyStore -eq 'PersistentStore') 'Firewall query did not use the local persistent store.'
            if ($null -ne $script:firewall) { return $script:firewall }
        }
        function Get-NetFirewallPortFilter {
            [CmdletBinding()]
            param($AssociatedNetFirewallRule)
            return $AssociatedNetFirewallRule
        }
        function Get-NetFirewallApplicationFilter {
            [CmdletBinding()]
            param($AssociatedNetFirewallRule)
            return $AssociatedNetFirewallRule
        }
        function Get-NetFirewallServiceFilter {
            [CmdletBinding()]
            param($AssociatedNetFirewallRule)
            return $AssociatedNetFirewallRule
        }
        function New-NetFirewallRule {
            [CmdletBinding()]
            param($Name, $DisplayName, $Group, $PolicyStore, $Direction, $Action, $Enabled, $Profile,
                $Protocol, $LocalPort, $Program, $Service)
            Assert-Test ($null -eq $script:firewall) 'Created a duplicate firewall rule.'
            $script:firewall = [pscustomobject]@{
                Name = $Name; Group = $Group; Direction = $Direction; Action = $Action; Enabled = $Enabled
                Profile = $Profile; Protocol = $Protocol; LocalPort = $LocalPort; Program = $Program; Service = $Service
            }
            if ($script:failFirewallWrite) {
                $script:failFirewallWrite = $false
                throw 'Simulated firewall write failure.'
            }
        }
        function Set-NetFirewallRule {
            [CmdletBinding()]
            param($InputObject, $Direction, $Action, $Enabled, $Profile, $Protocol, $LocalPort, $Program, $Service)
            foreach ($name in @('Direction', 'Action', 'Enabled', 'Profile', 'Protocol', 'LocalPort', 'Program', 'Service')) {
                $InputObject.$name = $PSBoundParameters[$name]
            }
            if ($script:failFirewallWrite) {
                $script:failFirewallWrite = $false
                throw 'Simulated firewall write failure.'
            }
        }
        function Remove-NetFirewallRule {
            [CmdletBinding()]
            param($InputObject)
            Assert-Test ($InputObject.Name -eq 'Yeti.TimeStamping.Server.Inbound') 'Removed an unrelated firewall rule.'
            $script:firewall = $null
        }
        $script:failFirewallWrite = $true
        Assert-Fails { Set-YetiServiceIntegration -Directory $installedDirectory -Port 443 } '*Simulated firewall write failure*'
        Assert-Test ($null -eq $script:firewall -and
            $script:descriptions['Yeti.TimeStamping.Server'] -eq 'Original server description' -and
            $script:descriptions['Yeti.TimeStamping.ClockMonitor'] -eq 'Original monitor description') 'Failed creation did not roll back firewall and service descriptions.'
        Set-YetiServiceIntegration -Directory $installedDirectory -Port 443
        Assert-Test ($script:firewall.Direction -eq 'Inbound' -and $script:firewall.Action -eq 'Allow' -and
            $script:firewall.Enabled -eq 'True' -and $script:firewall.Profile -eq 'Any' -and
            $script:firewall.Protocol -eq 'TCP' -and $script:firewall.LocalPort -eq 443 -and
            $script:firewall.Program -eq (Join-Path $installedDirectory 'Server\Yeti.TimeStamping.Server.exe') -and
            $script:firewall.Service -eq 'Yeti.TimeStamping.Server') 'Inbound rule is not limited to the configured TSA executable, service and TCP port.'
        Assert-Test ($script:descriptions['Yeti.TimeStamping.Server'] -like '*RFC 3161*' -and
            $script:descriptions['Yeti.TimeStamping.ClockMonitor'] -like '*NTP/NTS*') 'Both service descriptions were not configured.'
        Set-YetiServiceIntegration -Directory $installedDirectory -Port 8080
        Assert-Test ($script:firewall.LocalPort -eq 8080) 'Existing rule was not updated for a custom HTTP port.'
        $script:failFirewallWrite = $true
        Assert-Fails { Set-YetiServiceIntegration -Directory $installedDirectory -Port 8443 } '*Simulated firewall write failure*'
        Assert-Test ($script:firewall.LocalPort -eq 8080) 'Failed reconciliation did not restore the previous firewall port.'
        $script:firewall.Group = 'Unrelated owner'
        Assert-Fails { Set-YetiServiceIntegration -Directory $installedDirectory -Port 443 } '*not uniquely owned*'
        $script:firewall.Group = 'yeti-time-stamping'

        $script:updateCalls = [Collections.Generic.List[string]]::new()
        $script:failNextStart = $false
        $startYetiServices = ${function:Start-YetiServices}
        Set-YetiDirectoryAcl $installedDirectory @{
            $serverSid = [Security.AccessControl.FileSystemRights]::ReadAndExecute
            $monitorSid = [Security.AccessControl.FileSystemRights]::ReadAndExecute
        }
        $componentAcl = (Get-Acl -LiteralPath (Join-Path $installedDirectory 'Server')).Sddl
        function Stop-YetiServices {
            param([string[]]$Names = @('Yeti.TimeStamping.Server', 'Yeti.TimeStamping.ClockMonitor'))
            $script:updateCalls.Add('Stop:' + ($Names -join ','))
        }
        function Start-YetiServices {
            param($Server, $TlsCertificate, [string[]]$Names = @('Yeti.TimeStamping.ClockMonitor', 'Yeti.TimeStamping.Server'))
            $script:updateCalls.Add('Start:' + ($Names -join ','))
            if ($script:failNextStart) {
                $script:failNextStart = $false
                throw 'Simulated startup verification failure.'
            }
        }
        function Initialize-YetiLogDirectories {
            param([hashtable]$Directories)
            Assert-Test ($Directories.Server -eq (Join-Path $temporary 'Logs\Server')) 'Update did not pass installed log directories.'
            $script:updateCalls.Add('Logs')
        }
        $updateServer = [pscustomobject]@{
            WebServer = [pscustomobject]@{ Port = 443 }
            Timestamping = [pscustomobject]@{ ClockAttestationPath = $dataFile }
        }
        $integrationCount = $script:scCalls.Count
        Invoke-YetiProgramUpdate -Package $packageDirectory -Installation $installation -Server $updateServer -LogDirectories $logDirectories -WhatIf
        Assert-Test ($script:updateCalls.Count -eq 0 -and
            $script:scCalls.Count -eq $integrationCount -and $script:firewall.LocalPort -eq 8080 -and
            @(Get-ChildItem -LiteralPath $installedDirectory -Directory -Filter 'Backup-*').Count -eq 0) 'WhatIf changed files, services or firewall.'

        $migrationTarget = Join-Path $dataDirectory 'Config'
        [IO.Directory]::CreateDirectory($migrationTarget) | Out-Null
        Assert-Fails {
            Invoke-YetiProgramUpdate -Package $packageDirectory -Installation $installation -Server $updateServer
        } '*migration target already exists*'
        Assert-Test ($script:updateCalls.Count -eq 0) 'A conflicting migration target changed service states.'
        [IO.Directory]::Delete($migrationTarget, $false)
        $script:failNextStart = $true
        Assert-Fails {
            Invoke-YetiProgramUpdate -Package $packageDirectory -Installation $installation -Server $updateServer `
                -LogDirectories $logDirectories -WarningAction SilentlyContinue
        } '*Simulated startup verification failure*'
        Assert-Test (-not (Test-Path -LiteralPath (Join-Path $installedDirectory 'configuration-directory.txt')) -and
            -not (Test-Path -LiteralPath (Join-Path $dataDirectory 'Config'))) 'Failed migration retained its locator or copied configurations.'
        foreach ($component in @('Server', 'ClockMonitor')) {
            Assert-Test ((Get-FileHash -LiteralPath (Join-Path $installedDirectory "$component\appsettings.json")).Hash -eq
                $configurationHashes[$component]) 'Failed migration did not restore the original configuration.'
        }
        $script:updateCalls.Clear()
        Invoke-YetiProgramUpdate -Package $packageDirectory -Installation $installation -Server $updateServer -LogDirectories $logDirectories
        Assert-Test ($script:updateCalls[0].StartsWith('Stop:') -and $script:updateCalls[1] -eq 'Logs' -and
            $script:updateCalls[2].StartsWith('Start:')) 'Update did not provision logs between stopping and starting services.'
        Assert-Test ($script:firewall.LocalPort -eq 443 -and $script:scCalls.Count -eq $integrationCount + 2) 'Update did not reconcile firewall and both descriptions.'
        $backup = @(Get-ChildItem -LiteralPath $installedDirectory -Directory -Filter 'Backup-*' |
            Sort-Object LastWriteTimeUtc -Descending)[0].FullName
        $activeConfigurations = Get-YetiInstalledConfigurationPaths $installedDirectory
        Assert-Test ($activeConfigurations.Root -eq (Join-Path $dataDirectory 'Config')) 'Legacy configurations were not migrated to the data directory.'
        foreach ($component in @('Server', 'ClockMonitor')) {
            $path = Join-Path $installedDirectory $component
            Assert-Test ([IO.File]::ReadAllText((Join-Path $path "Yeti.TimeStamping.$component.exe")) -eq 'new-program') 'Update did not replace programs.'
            Assert-Test ((Get-FileHash -LiteralPath $activeConfigurations[$component]).Hash -eq $configurationHashes[$component]) 'Update changed configuration bytes.'
            Assert-Test (-not (Test-Path -LiteralPath (Join-Path $path 'appsettings.json'))) 'Installed programs still contain an active configuration or package template.'
            Assert-Test (-not (Test-Path -LiteralPath (Join-Path $path 'obsolete.dll'))) 'Update retained an obsolete dependency.'
            Assert-Test ([IO.File]::ReadAllText((Join-Path $backup "$component\Yeti.TimeStamping.$component.exe")) -eq 'old-program') 'Backup did not retain the old program.'
        }
        Assert-Test ((Get-Acl -LiteralPath (Join-Path $installedDirectory 'Server')).Sddl -eq $componentAcl) 'Update changed the installed component ACL.'
        Assert-Test ([IO.File]::ReadAllText($dataFile) -eq 'existing-data') 'Update changed attestation data.'

        $services[0].State = 'Stopped'
        $script:updateCalls.Clear()
        Invoke-YetiProgramUpdate -Package $packageDirectory -Installation $installation -Server $updateServer
        Assert-Test ($script:updateCalls[$script:updateCalls.Count - 1] -eq 'Stop:Yeti.TimeStamping.Server') 'Update did not restore the stopped server state.'
        foreach ($component in @('Server', 'ClockMonitor')) {
            [IO.File]::WriteAllText((Join-Path $installedDirectory "$component\Yeti.TimeStamping.$component.exe"), 'rollback-program')
        }
        $script:failNextStart = $true
        $script:updateCalls.Clear()
        Assert-Fails {
            Invoke-YetiProgramUpdate -Package $packageDirectory -Installation $installation -Server $updateServer -WarningAction SilentlyContinue
        } '*Simulated startup verification failure*'
        foreach ($component in @('Server', 'ClockMonitor')) {
            Assert-Test ([IO.File]::ReadAllText((Join-Path $installedDirectory "$component\Yeti.TimeStamping.$component.exe")) -eq 'rollback-program') 'Rollback did not restore programs.'
            Assert-Test ((Get-FileHash -LiteralPath $activeConfigurations[$component]).Hash -eq $configurationHashes[$component]) 'Rollback changed configuration.'
        }
        Assert-Test ($script:updateCalls[$script:updateCalls.Count - 1] -eq 'Start:Yeti.TimeStamping.ClockMonitor') 'Rollback did not restore the original running services.'
        Assert-Test ([IO.File]::ReadAllText($dataFile) -eq 'existing-data') 'Rollback changed attestation data.'

        $script:realMoveItem = Get-Command Move-Item -CommandType Cmdlet
        $script:failNextMove = $true
        function Move-Item {
            [CmdletBinding()]
            param([string]$LiteralPath, [string]$Destination)
            if ($script:failNextMove -and $LiteralPath.EndsWith('\New\ClockMonitor')) {
                $script:failNextMove = $false
                throw 'Simulated partial replacement failure.'
            }
            & $script:realMoveItem @PSBoundParameters
        }
        Assert-Fails {
            Invoke-YetiProgramUpdate -Package $packageDirectory -Installation $installation -Server $updateServer -WarningAction SilentlyContinue
        } '*Simulated partial replacement failure*'
        foreach ($component in @('Server', 'ClockMonitor')) {
            Assert-Test ([IO.File]::ReadAllText((Join-Path $installedDirectory "$component\Yeti.TimeStamping.$component.exe")) -eq 'rollback-program') 'Partial replacement rollback did not restore both programs.'
        }
        $script:failFirewallWrite = $true
        $script:updateCalls.Clear()
        Assert-Fails {
            Invoke-YetiProgramUpdate -Package $packageDirectory -Installation $installation -Server $updateServer -WarningAction SilentlyContinue
        } '*Simulated firewall write failure*'
        foreach ($component in @('Server', 'ClockMonitor')) {
            Assert-Test ([IO.File]::ReadAllText((Join-Path $installedDirectory "$component\Yeti.TimeStamping.$component.exe")) -eq 'rollback-program' -and
                (Get-FileHash -LiteralPath $activeConfigurations[$component]).Hash -eq $configurationHashes[$component]) 'Firewall failure did not restore programs and configuration.'
        }
        Assert-Test ($script:firewall.LocalPort -eq 443 -and
            $script:updateCalls[$script:updateCalls.Count - 1] -eq 'Start:Yeti.TimeStamping.ClockMonitor') 'Firewall failure did not restore the rule and original service states.'

        $script:freshAttestationPath = Join-Path $workspace 'fresh-attestation.json'
        $notBefore = [DateTimeOffset]::UtcNow
        [IO.File]::WriteAllText($script:freshAttestationPath, (@{
            CheckedAtUtc = $notBefore.AddSeconds(-1).ToString('o'); OffsetMilliseconds = 1
        } | ConvertTo-Json))
        $script:attestationRetries = 0
        function Get-Service { return [pscustomobject]@{ Status = 'Running' } }
        function Start-Sleep {
            param([int]$Milliseconds)
            $script:attestationRetries++
            [IO.File]::WriteAllText($script:freshAttestationPath, (@{
                CheckedAtUtc = [DateTimeOffset]::UtcNow.ToString('o'); OffsetMilliseconds = 1
            } | ConvertTo-Json))
        }
        Wait-YetiAttestation -Path $script:freshAttestationPath -MaximumAge 60 -MaximumOffset 500 -NotBefore $notBefore
        Assert-Test ($script:attestationRetries -eq 1) 'Accepted an attestation from before the monitor restart.'

        $script:startupOrder = [Collections.Generic.List[string]]::new()
        function Start-Service {
            param([string]$Name)
            $script:startupOrder.Add($Name)
        }
        function Get-Service {
            $service = [pscustomobject]@{ Status = 'Running' }
            $service | Add-Member ScriptMethod WaitForStatus { param($Status, $Timeout) }
            return $service
        }
        $script:failClockReadiness = $false
        function Wait-YetiAttestation {
            param($Path, $MaximumAge, $MaximumOffset, $NotBefore)
            Assert-Test ($NotBefore -gt [DateTimeOffset]::UtcNow.AddSeconds(-5)) 'Startup did not require a fresh measurement.'
            $script:startupOrder.Add('Attestation')
            if ($script:failClockReadiness) { throw 'No acceptable clock measurement.' }
        }
        $script:failWebCheck = $false
        function Test-YetiWebServer {
            param($Port, $TlsCertificate, $TsaThumbprint, $Http, $HostName, $Address)
            Assert-Test ($Address -eq '::1' -and $Port -eq 8443 -and $HostName -eq 'tsa.example.test') 'Update startup ignored the existing IPv6 binding, port or host.'
            $script:startupOrder.Add('Web')
            if ($script:failWebCheck) { throw 'Web verification failed.' }
        }
        $startupServer = [pscustomobject]@{
            AllowedHosts = 'tsa.example.test'
            Timestamping = [pscustomobject]@{ ClockAttestationPath = $dataFile; ClockAttestationMaxAgeSeconds = 60; MaximumClockOffsetMilliseconds = 500 }
            WebServer = [pscustomobject]@{ ListenAddress = '::'; Port = 8443; Protocol = 'http' }
        }
        & $startYetiServices -Server $startupServer
        Assert-Test (($script:startupOrder -join ',') -eq 'Yeti.TimeStamping.ClockMonitor,Attestation,Yeti.TimeStamping.Server,Web') 'Services were not started and verified in dependency order.'
        $script:failClockReadiness = $true
        $script:startupOrder.Clear()
        $startupWarnings = @(& $startYetiServices -Server $startupServer -SkipClockReadiness 3>&1)
        Assert-Test (($script:startupOrder -join ',') -eq 'Yeti.TimeStamping.ClockMonitor,Yeti.TimeStamping.Server,Web' -and
            $startupWarnings.Count -eq 1 -and $startupWarnings[0].ToString() -like '*services will remain installed*issuance stays blocked*') `
            'New installations still require clock readiness or hide the issuance warning.'
        $script:startupOrder.Clear()
        Assert-Fails { & $startYetiServices -Server $startupServer } '*No acceptable clock measurement*'
        Assert-Test (($script:startupOrder -join ',') -eq 'Yeti.TimeStamping.ClockMonitor,Attestation') 'Updates no longer require a valid attestation before starting the server.'
        $script:failWebCheck = $true
        Assert-Fails {
            $WarningPreference = 'SilentlyContinue'
            & $startYetiServices -Server $startupServer -SkipClockReadiness
        } '*Web verification failed*'
        $script:failWebCheck = $false

        $uninstallServer = [pscustomobject]@{
            Timestamping = [pscustomobject]@{ ClockAttestationPath = $dataFile; CertificateThumbprint = $long.Thumbprint }
            WebServer = [pscustomobject]@{ Protocol = 'https'; CertificateThumbprint = $tls.Thumbprint }
            Logging = [pscustomobject]@{ File = [pscustomobject]@{ Path = Join-Path $dataDirectory 'Logs\Server\server.log' } }
        }
        $externalLogs = Join-Path $workspace 'ExternalMonitorLogs'
        [IO.Directory]::CreateDirectory($externalLogs) | Out-Null
        [IO.File]::WriteAllText((Join-Path $externalLogs 'monitor.save'), 'old-log')
        $uninstallMonitor = [pscustomobject]@{
            ClockMonitor = [pscustomobject]@{ AttestationPath = $dataFile }
            Logging = [pscustomobject]@{ File = [pscustomobject]@{ Path = Join-Path $externalLogs 'monitor.log' } }
        }
        [IO.File]::WriteAllText($activeConfigurations.Server, ($uninstallServer | ConvertTo-Json -Depth 10))
        [IO.File]::WriteAllText($activeConfigurations.ClockMonitor, ($uninstallMonitor | ConvertTo-Json -Depth 10))
        $script:testKeyPath = Join-Path $workspace 'retained-private-key'
        [IO.File]::WriteAllText($script:testKeyPath, 'retained-key')
        $actualServerSid = Get-YetiServerSid
        $sidOutput = & "$env:SystemRoot\System32\sc.exe" showsid Yeti.TimeStamping.Server
        Assert-Test ($LASTEXITCODE -eq 0 -and ($sidOutput -join "`n").Contains($actualServerSid.Value)) 'Uninstall computed an incorrect service SID.'
        $keyAcl = Get-Acl -LiteralPath $script:testKeyPath
        $keyAcl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
            $actualServerSid, [Security.AccessControl.FileSystemRights]::Read, [Security.AccessControl.AccessControlType]::Allow))
        Set-Acl -LiteralPath $script:testKeyPath -AclObject $keyAcl
        $unrelatedRules = @($keyAcl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier]) |
            Where-Object { $_.IdentityReference -ne $actualServerSid } | ForEach-Object ToString)
        function Get-YetiUninstallKeyPaths {
            param($Server)
            Assert-Test ($Server.WebServer.CertificateThumbprint -eq $tls.Thumbprint) 'Uninstall did not use installed certificate configuration.'
            return $script:testKeyPath
        }
        $script:eventSourcesRemoved = $false
        function Remove-YetiEventSources { $script:eventSourcesRemoved = $true }
        function Get-CimInstance { param($ClassName, $Filter) }
        $uninstallSettings = @{ NonInteractive = $true; ExplicitParameters = @('Uninstall', 'NonInteractive') }
        Assert-Fails { Invoke-YetiTsaUninstall -Settings $uninstallSettings -Installation $null } '*No Yeti installation found*'
        Assert-Fails {
            Invoke-YetiTsaUninstall -Settings @{ ExplicitParameters = @('DataDirectory') } -Installation $installation
        } '*parameter -DataDirectory is not supported*'
        $singleInstallation = Get-YetiExistingInstallation -Services @($services[0]) -ForUninstall
        Assert-Test ($singleInstallation.Directory -eq $installedDirectory -and $singleInstallation.Services.Count -eq 1) 'Uninstall cannot discover a partial installation.'
        $leftovers = Get-YetiExistingInstallation -Services @() -InstallDirectory $installedDirectory -ForUninstall
        Assert-Test ($leftovers.Directory -eq $installedDirectory -and $leftovers.Services.Count -eq 0) 'Uninstall cannot explicitly discover leftover files.'
        foreach ($protectedPath in @('C:\', $env:SystemRoot, $env:ProgramFiles, $env:ProgramData, $env:USERPROFILE)) {
            Assert-Fails { Assert-YetiRemovalDirectory $protectedPath } '*directory*'
        }
        $gitMarker = Join-Path $dataDirectory '.git'
        [IO.File]::WriteAllText($gitMarker, 'repository-marker')
        Assert-Fails { Invoke-YetiTsaUninstall -Settings $uninstallSettings -Installation $installation } '*Git repository*'
        Remove-Item -LiteralPath $gitMarker
        $junction = Join-Path $dataDirectory 'redirected'
        New-Item -ItemType Junction -Path $junction -Target $packageDirectory | Out-Null
        try {
            Assert-Fails { Invoke-YetiTsaUninstall -Settings $uninstallSettings -Installation $installation } '*junction*'
        }
        finally { [IO.Directory]::Delete($junction) }
        $script:updateCalls.Clear()
        $scCount = $script:scCalls.Count
        $keySddl = (Get-Acl -LiteralPath $script:testKeyPath).Sddl
        Invoke-YetiTsaUninstall -Settings $uninstallSettings -Installation $installation -WhatIf
        Assert-Test ($script:updateCalls.Count -eq 0 -and $script:scCalls.Count -eq $scCount -and
            -not $script:eventSourcesRemoved -and $null -ne $script:firewall -and
            (Get-Acl -LiteralPath $script:testKeyPath).Sddl -eq $keySddl -and
            (Test-Path -LiteralPath $dataFile) -and (Test-Path -LiteralPath $installedDirectory)) 'Uninstall WhatIf changed services, firewall, event sources, ACLs or files.'
        function Read-Host { return 'NO' }
        Assert-Fails {
            Invoke-YetiTsaUninstall -Settings @{ NonInteractive = $false } -Installation $installation
        } '*Uninstall cancelled*'
        Assert-Test ($script:updateCalls.Count -eq 0) 'Cancelled uninstall stopped services.'
        Invoke-YetiTsaUninstall -Settings $uninstallSettings -Installation $installation
        $deleted = @($script:scCalls | Select-Object -Skip $scCount)
        Assert-Test ($deleted.Count -eq 2 -and $deleted[0][0] -eq 'delete' -and
            $deleted[0][1] -eq 'Yeti.TimeStamping.Server' -and $deleted[1][1] -eq 'Yeti.TimeStamping.ClockMonitor' -and
            $script:updateCalls[0] -eq 'Stop:Yeti.TimeStamping.Server,Yeti.TimeStamping.ClockMonitor') 'Uninstall did not stop/delete services in dependency order.'
        Assert-Test ($script:eventSourcesRemoved -and $null -eq $script:firewall -and
            -not (Test-Path -LiteralPath $installedDirectory) -and -not (Test-Path -LiteralPath $dataDirectory) -and
            -not (Test-Path -LiteralPath $externalLogs) -and (Test-Path -LiteralPath $packageDirectory)) 'Uninstall retained artifacts or removed the source package.'
        $remainingKeyRules = @((Get-Acl -LiteralPath $script:testKeyPath).GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier]))
        Assert-Test (@($remainingKeyRules | Where-Object IdentityReference -eq $actualServerSid).Count -eq 0 -and
            (($remainingKeyRules | ForEach-Object ToString) -join "`n") -eq ($unrelatedRules -join "`n") -and
            [IO.File]::ReadAllText($script:testKeyPath) -eq 'retained-key') 'Uninstall deleted a key or changed unrelated key permissions.'
    }
    Write-Host 'Installer behavior tests passed without installing services or modifying certificate stores/private-key ACLs.'
}
finally {
    foreach ($certificate in $certificates) { $certificate.Dispose() }
    $workspace = Join-Path $temporary 'Update'
    if (Test-Path -LiteralPath $workspace) { Remove-Item -LiteralPath $workspace -Recurse -Force }
    $logs = Join-Path $temporary 'Logs'
    if (Test-Path -LiteralPath $logs) { Remove-Item -LiteralPath $logs -Recurse -Force }
    [IO.Directory]::Delete($temporary, $false)
}
