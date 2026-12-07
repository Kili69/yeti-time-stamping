$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$installer = Join-Path $root 'tools\Install-YetiTsa.ps1'
. $installer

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

    $server = Get-Content -LiteralPath (Join-Path $root 'src\Yeti.TimeStamping.Server\appsettings.json') -Raw | ConvertFrom-Json
    $monitor = Get-Content -LiteralPath (Join-Path $root 'src\Yeti.TimeStamping.ClockMonitor\appsettings.json') -Raw | ConvertFrom-Json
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

        $workspace = Join-Path $temporary 'Update'
        $installedDirectory = Join-Path $workspace 'Installed'
        $packageDirectory = Join-Path $workspace 'Package'
        $dataDirectory = Join-Path $workspace 'Data'
        [IO.Directory]::CreateDirectory($dataDirectory) | Out-Null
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
        Assert-Fails { Invoke-YetiTsaUpdate -Settings @{ ExplicitParameters = @('Port') } -Installation $installation } '*preserve existing configuration*'

        $script:updateCalls = [Collections.Generic.List[string]]::new()
        $script:failNextStart = $false
        $startYetiServices = ${function:Start-YetiServices}
        $script:testSetYetiDirectoryAcl = ${function:Set-YetiDirectoryAcl}
        function Set-YetiDirectoryAcl {
            param([string]$Path, [hashtable]$ServiceRules = @{})
            $ServiceRules[[Security.Principal.WindowsIdentity]::GetCurrent().User.Value] = [Security.AccessControl.FileSystemRights]::FullControl
            & $script:testSetYetiDirectoryAcl -Path $Path -ServiceRules $ServiceRules
        }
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
        Invoke-YetiProgramUpdate -Package $packageDirectory -Installation $installation -Server $null -WhatIf
        Assert-Test ($script:updateCalls.Count -eq 0 -and
            @(Get-ChildItem -LiteralPath $installedDirectory -Directory -Filter 'Backup-*').Count -eq 0) 'WhatIf changed files or services.'

        Invoke-YetiProgramUpdate -Package $packageDirectory -Installation $installation -Server $null
        $backup = @(Get-ChildItem -LiteralPath $installedDirectory -Directory -Filter 'Backup-*')[0].FullName
        foreach ($component in @('Server', 'ClockMonitor')) {
            $path = Join-Path $installedDirectory $component
            Assert-Test ([IO.File]::ReadAllText((Join-Path $path "Yeti.TimeStamping.$component.exe")) -eq 'new-program') 'Update did not replace programs.'
            Assert-Test ((Get-FileHash -LiteralPath (Join-Path $path 'appsettings.json')).Hash -eq $configurationHashes[$component]) 'Update changed configuration bytes.'
            Assert-Test (-not (Test-Path -LiteralPath (Join-Path $path 'obsolete.dll'))) 'Update retained an obsolete dependency.'
            Assert-Test ([IO.File]::ReadAllText((Join-Path $backup "$component\Yeti.TimeStamping.$component.exe")) -eq 'old-program') 'Backup did not retain the old program.'
        }
        Assert-Test ((Get-Acl -LiteralPath (Join-Path $installedDirectory 'Server')).Sddl -eq $componentAcl) 'Update changed the installed component ACL.'
        Assert-Test ([IO.File]::ReadAllText($dataFile) -eq 'existing-data') 'Update changed attestation data.'

        $services[0].State = 'Stopped'
        $script:updateCalls.Clear()
        Invoke-YetiProgramUpdate -Package $packageDirectory -Installation $installation -Server $null
        Assert-Test ($script:updateCalls[$script:updateCalls.Count - 1] -eq 'Stop:Yeti.TimeStamping.Server') 'Update did not restore the stopped server state.'
        foreach ($component in @('Server', 'ClockMonitor')) {
            [IO.File]::WriteAllText((Join-Path $installedDirectory "$component\Yeti.TimeStamping.$component.exe"), 'rollback-program')
        }
        $script:failNextStart = $true
        $script:updateCalls.Clear()
        Assert-Fails {
            Invoke-YetiProgramUpdate -Package $packageDirectory -Installation $installation -Server $null -WarningAction SilentlyContinue
        } '*Simulated startup verification failure*'
        foreach ($component in @('Server', 'ClockMonitor')) {
            Assert-Test ([IO.File]::ReadAllText((Join-Path $installedDirectory "$component\Yeti.TimeStamping.$component.exe")) -eq 'rollback-program') 'Rollback did not restore programs.'
            Assert-Test ((Get-FileHash -LiteralPath (Join-Path $installedDirectory "$component\appsettings.json")).Hash -eq $configurationHashes[$component]) 'Rollback changed configuration.'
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
            Invoke-YetiProgramUpdate -Package $packageDirectory -Installation $installation -Server $null -WarningAction SilentlyContinue
        } '*Simulated partial replacement failure*'
        foreach ($component in @('Server', 'ClockMonitor')) {
            Assert-Test ([IO.File]::ReadAllText((Join-Path $installedDirectory "$component\Yeti.TimeStamping.$component.exe")) -eq 'rollback-program') 'Partial replacement rollback did not restore both programs.'
        }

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
        function Wait-YetiAttestation {
            param($Path, $MaximumAge, $MaximumOffset, $NotBefore)
            Assert-Test ($NotBefore -gt [DateTimeOffset]::UtcNow.AddSeconds(-5)) 'Startup did not require a fresh measurement.'
            $script:startupOrder.Add('Attestation')
        }
        function Test-YetiWebServer {
            param($Port, $TlsCertificate, $TsaThumbprint, $Http, $HostName, $Address)
            Assert-Test ($Address -eq '::1' -and $Port -eq 8443 -and $HostName -eq 'tsa.example.test') 'Update startup ignored the existing IPv6 binding, port or host.'
            $script:startupOrder.Add('Web')
        }
        & $startYetiServices -Server ([pscustomobject]@{
            AllowedHosts = 'tsa.example.test'
            Timestamping = [pscustomobject]@{ ClockAttestationPath = $dataFile; ClockAttestationMaxAgeSeconds = 60; MaximumClockOffsetMilliseconds = 500 }
            WebServer = [pscustomobject]@{ ListenAddress = '::'; Port = 8443; Protocol = 'http' }
        })
        Assert-Test (($script:startupOrder -join ',') -eq 'Yeti.TimeStamping.ClockMonitor,Attestation,Yeti.TimeStamping.Server,Web') 'Services were not started and verified in dependency order.'
    }
    Write-Host 'Installer behavior tests passed without installing services or modifying certificate stores/private-key ACLs.'
}
finally {
    foreach ($certificate in $certificates) { $certificate.Dispose() }
    $workspace = Join-Path $temporary 'Update'
    if (Test-Path -LiteralPath $workspace) { Remove-Item -LiteralPath $workspace -Recurse -Force }
    [IO.Directory]::Delete($temporary, $false)
}
