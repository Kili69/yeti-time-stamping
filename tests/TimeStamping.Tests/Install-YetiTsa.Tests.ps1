$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$installer = Join-Path $root 'tools\Install-YetiTsa.ps1'
. $installer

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

    $selection = @($short, $long, $expired, $future, $tls, $mixed, $noncritical, $ca, $weak)
    function Read-Host { return 'j' }
    Assert-Test ((Select-YetiCertificate $selection TSA).Thumbprint -eq $long.Thumbprint) 'Did not choose the latest NotAfter.'
    function Read-Host { throw 'Unexpected interactive prompt.' }
    Assert-Test ((Select-YetiCertificate @($tls, $tlsLong) TLS -NonInteractive).Thumbprint -eq $tlsLong.Thumbprint) 'TLS automatic selection did not use latest NotAfter.'
    Assert-Test ((Select-YetiCertificate @($tls, $tlsLong) TLS $tls.Thumbprint -NonInteractive).Thumbprint -eq $tls.Thumbprint) 'Ignored explicit TLS thumbprint.'
    function Read-Host {
        param([string]$Prompt)
        if ($Prompt -eq 'Nummer des TLS-Zertifikats') { return '2' }
        return 'j'
    }
    Assert-Test ((Select-YetiCertificate @($tls, $tlsLong) TLS).Thumbprint -eq $tls.Thumbprint) 'Ignored interactive TLS selection.'
    function Read-Host { return '0' }
    Assert-Fails { Select-YetiCertificate @($tls, $tlsLong) TLS } '*Invalid TLS certificate selection*'
    function Read-Host { throw 'Unexpected interactive prompt.' }
    Assert-Test ((Select-YetiCertificate $selection TSA $short.Thumbprint.ToLowerInvariant() -NonInteractive).Thumbprint -eq $short.Thumbprint) 'Ignored explicit TSA thumbprint.'
    Assert-Test ((Select-YetiCertificate $selection TSA -NonInteractive).Thumbprint -eq $long.Thumbprint) 'TSA automatic selection without thumbprint did not use latest NotAfter.'
    Assert-Fails { Select-YetiCertificate @($tls, $expired, $future) TSA -NonInteractive } '*No valid TSA certificate with a private key*'
    Assert-Fails { Select-YetiCertificate $selection TSA ('0' * 40) -NonInteractive } '*missing or unsuitable*'
    Assert-Fails { Select-YetiCertificate $selection TSA $tls.Thumbprint -NonInteractive } '*missing or unsuitable*'
    Assert-Fails { Select-YetiCertificate $selection TSA 'invalid' -NonInteractive } '*Invalid TSA thumbprint*'
    Assert-Fails { Select-YetiCertificate @($long, $long) TSA $long.Thumbprint -NonInteractive } '*missing or unsuitable*'
    function Read-Host { return 'n' }
    Assert-Fails { Select-YetiCertificate $selection TSA } '*Installation cancelled*'
    function Read-Host { throw 'Unexpected interactive prompt.' }

    Assert-Fails { Invoke-YetiTsaInstallation -Settings @{ NonInteractive = $true } } '*requires -PolicyOid*'
    foreach ($emptyOid in @('', ' ')) {
        Assert-Fails { Invoke-YetiTsaInstallation -Settings @{ NonInteractive = $true; PolicyOid = $emptyOid } } '*requires -PolicyOid*'
    }

    $server = Get-Content -LiteralPath (Join-Path $root 'src\TimeStamping.Server\appsettings.json') -Raw | ConvertFrom-Json
    $monitor = Get-Content -LiteralPath (Join-Path $root 'src\TimeStamping.ClockMonitor\appsettings.json') -Raw | ConvertFrom-Json
    $defaultClock = Get-YetiClockSettings @{
        NtpServer = $NtpServer; NtpPort = $NtpPort; NtsServer = $NtsServer; NtsPort = $NtsPort
    }
    $expectedHosts = @('ptbtime1.ptb.de', 'ptbtime2.ptb.de', 'ptbtime3.ptb.de', 'ptbtime4.ptb.de')
    foreach ($protocol in @('ntp', 'nts')) {
        $defaultSources = @($defaultClock.Sources | Where-Object Protocol -eq $protocol)
        Assert-Test ($defaultSources.Count -eq 4 -and
            ($defaultSources.Server -join ',') -eq ($expectedHosts -join ',')) "Incorrect $protocol default server list."
        $expectedPort = if ($protocol -eq 'ntp') { 123 } else { 4460 }
        Assert-Test (@($defaultSources | Where-Object Port -ne $expectedPort).Count -eq 0) "Incorrect optional $protocol port default."
    }
    $templateSources = @($monitor.ClockMonitor.Sources)
    $defaultSourceJson = ConvertTo-Json -InputObject $defaultClock.Sources -Depth 5 -Compress
    $templateSourceJson = ConvertTo-Json -InputObject $templateSources -Depth 5 -Compress
    Assert-Test ($defaultSourceJson -eq $templateSourceJson) 'Monitor template and installer default sources differ.'
    $policy = $server.Timestamping.PolicyOid
    $interval = $server.Timestamping.ClientRequestIntervalSeconds
    $monitorRoundTrip = $monitor.ClockMonitor.MaximumRoundTripMilliseconds
    $settings = @{
        CertificateThumbprint = $long.Thumbprint; TlsCertificateThumbprint = $tls.Thumbprint
        DataDirectory = $temporary; NtpServer = 'time.example.test'; NtpPort = 124; Port = 8443; AllowedHosts = 'tsa.example.test'
    }
    $configuration = New-YetiConfigurations $server $monitor $settings
    Assert-Test ($configuration.Server.Timestamping.CertificateStoreLocation -eq 'LocalMachine') 'Incorrect certificate store location.'
    Assert-Test ($configuration.Server.Timestamping.CertificateThumbprint -eq $long.Thumbprint) 'Incorrect TSA certificate.'
    Assert-Test ($configuration.Server.WebServer.CertificateThumbprint -eq $tls.Thumbprint) 'Incorrect TLS certificate.'
    Assert-Test ($configuration.Server.WebServer.Protocol -eq 'https' -and $configuration.Server.WebServer.Port -eq 8443) 'Incorrect HTTPS endpoint.'
    Assert-Test ($null -eq $configuration.Server.Kestrel) 'Retained legacy endpoints.'
    Assert-Test ($configuration.Server.AllowedHosts -eq 'tsa.example.test') 'Incorrect AllowedHosts.'
    Assert-Test ($configuration.Server.Timestamping.PolicyOid -eq $policy) 'Changed the existing policy.'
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
    $configuration.Server.Timestamping.PolicyOid = ''
    Assert-Fails { New-YetiConfigurations $server $monitor $settings } '*Configure a PolicyOid*'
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
    }
    Write-Host 'Installer behavior tests passed without installing services or modifying certificate stores/private-key ACLs.'
}
finally {
    foreach ($certificate in $certificates) { $certificate.Dispose() }
    [IO.Directory]::Delete($temporary, $false)
}
