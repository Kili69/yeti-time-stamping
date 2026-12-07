#Requires -Version 5.1


<#
.SYNOPSIS
Installiert oder aktualisiert den yeti-time-stamping-Server und den Clock-Monitor.
.DESCRIPTION
Das Skript installiert zwei bereits publizierte Windows-Programme als Dienste
unter NT AUTHORITY\LocalService. Im Programmverzeichnis muessen die Unterordner
Server und ClockMonitor mit ihren publizierten Dateien vorhanden sein.
Bei Neuinstallationen mit -NonInteractive ist -PolicyOid Pflicht; alle anderen Skriptparameter sind
optional. Ohne Angabe gelten die dokumentierten Standardwerte; die
Installationsvoraussetzungen bleiben Pflicht.

Zuerst werden Administratorrechte, Zertifikate, Zielpfade, Ports und das Paket
geprueft. Danach werden Programme kopiert, beide appsettings.json geschrieben,
Dienste registriert und dienstspezifische Zugriffsrechte eingerichtet.
Der Monitor wird zuerst gestartet. Erst nach einer gueltigen Zeitmessung wird
der TSA-Server gestartet und sein Web-Endpunkt geprueft.

Zertifikate werden ausschliesslich aus LocalMachine\My gelesen. Das Skript
importiert oder exportiert keine Zertifikate oder privaten Schluessel.
Sind beide Dienste bereits installiert, wird automatisch ein Update ausgefuehrt.
Dabei bleiben Konfigurationen, Daten, Dienstregistrierungen und Schluesselrechte
erhalten. Die bisherigen Programme werden vor dem Austausch gesichert.
.PARAMETER CertificateThumbprint
Optionaler Thumbprint des TSA-Signaturzertifikats aus LocalMachine\My; Alias: Thumbprint.
Erwartet werden 40 hexadezimale Zeichen. Ohne Angabe wird das geeignete Zertifikat
mit spaetestem Ablaufdatum verwendet; interaktiv wird die Auswahl bestaetigt.
Auch bei -NonInteractive ist der Parameter optional.
.PARAMETER TlsCertificateThumbprint
Optionaler Thumbprint des separaten TLS-Webserverzertifikats aus LocalMachine\My.
Ohne Angabe werden mehrere geeignete Zertifikate interaktiv zur Auswahl
gestellt; nicht interaktiv wird das mit spaetestem Ablaufdatum verwendet.
Auch bei -NonInteractive ist der Parameter optional.
Bei -Http wird dieser Parameter mit einer Warnung ignoriert.
.PARAMETER NonInteractive
Unterdrueckt alle Rueckfragen und Zertifikatsbestaetigungen. Nicht angegebene
Einstellungen behalten ihre Standardwerte. Ohne Thumbprints werden geeignete
TSA- und TLS-Zertifikate mit spaetestem Ablaufdatum automatisch ausgewaehlt.
Bei Neuinstallationen ist eine explizite -PolicyOid erforderlich.
Updates verwenden die vorhandene Konfiguration ohne weitere Rueckfragen.
.PARAMETER WhatIf
Prueft die Voraussetzungen und zeigt die geplante Installation, ohne Dateien,
Dienste, Ereignisquellen oder Zugriffsrechte zu veraendern. Administratorrechte,
ein publiziertes Paket und geeignete, zugreifbare Zertifikate bleiben erforderlich.
Mit -NonInteractive entfallen Rueckfragen; -PolicyOid ist nur bei Neuinstallationen Pflicht.
.PARAMETER NtpServer
Optionale Liste der DNS-Namen oder IP-Adressen der NTP-Quellen.
Standard: ptbtime1.ptb.de, ptbtime2.ptb.de, ptbtime3.ptb.de, ptbtime4.ptb.de.
Mit -NtpServer @() ausschliesslich NTS verwenden. Interaktiv: kommagetrennt,
'-' fuer keine NTP-Quelle. Der Monitor stellt die Systemzeit nicht selbst.
.PARAMETER NtpPort
Optionaler UDP-Port der NTP-Quellen, 1 bis 65535; Standard: 123.
Der Wert wird interaktiv abgefragt und in die Monitor-Konfiguration geschrieben.
.PARAMETER NtsServer
Optionale Liste der DNS-Namen oder IP-Adressen der NTS-KE-Quellen.
Standard: ptbtime1.ptb.de, ptbtime2.ptb.de, ptbtime3.ptb.de, ptbtime4.ptb.de.
Interaktiv: kommagetrennt, '-' fuer keine NTS-Quelle. NTP und NTS werden parallel
gemessen. Der NTS-KE-Server bestimmt den authentifizierten NTP-Endpunkt.
.PARAMETER NtsPort
Optionaler TCP-Port fuer NTS-Key-Establishment; Standard: 4460. Erfordert TLS 1.3.
.PARAMETER MinimumSources
Optionale Mindestzahl uebereinstimmender Quellen im Quellenlistenbetrieb; Standard: 2.
.PARAMETER MinimumNtsSources
Optionale Mindestzahl authentifizierter NTS-Quellen; Standard: 0 (kein Zwang).
Ein einzelner NTP-Server ohne NTS behaelt den bisherigen Einzelquellenbetrieb.
.PARAMETER InstallDirectory
Optionales lokales Installationsverzeichnis; Standard: %ProgramFiles%\yeti-time-stamping.
Enthaelt anschliessend Server und ClockMonitor. Wird interaktiv abgefragt.
Bei Neuinstallationen sind vorhandene Verzeichnisse verboten; Laufwerkswurzeln
und Pfade ueber Junctions sind immer verboten.
Bei Updates wird der Pfad aus den Diensten ermittelt; eine explizite Angabe muss passen.
.PARAMETER DataDirectory
Neues lokales Datenverzeichnis; Standard: %ProgramData%\yeti-time-stamping.
Hier schreibt nur der Monitor die clock-attestation.json; der Server liest sie.
Der Pfad darf nicht mit dem Installationsverzeichnis ueberlappen.
.PARAMETER ProgramDirectory
Optionales Quellverzeichnis des publizierten Pakets mit Server und ClockMonitor.
Standard ist das Verzeichnis dieses Skripts, nicht das Installationsziel.
Bei frameworkabhaengigen Paketen werden die installierten .NET-10-Runtimes geprueft.
.PARAMETER Http
Aktiviert ausdruecklich reines HTTP anstelle des standardmaessigen HTTPS.
Es gibt keinen zusaetzlichen HTTPS-Listener und kein benoetigtes TLS-Zertifikat.
HTTP verschluesselt den Transport nicht; der Standardport ist dann 80.
.PARAMETER Port
Optionaler TCP-Port fuer das gewaehlte Web-Protokoll, 1 bis 65535; Alias: HttpsPort.
Ohne Angabe gilt HTTPS 443 beziehungsweise HTTP 80. Interaktiv wird nachgefragt.
Das installierte Web-Programm lauscht auf allen IPv4-Schnittstellen (0.0.0.0).
.PARAMETER AllowedHosts
Optionaler HTTP-Hostnamenfilter fuer ASP.NET Core; Standard: * (alle Hostnamen).
Mehrere Namen werden durch Semikolon getrennt, z.B. tsa.example.test;tsa.local.
Dies ist ein Host-Header-Filter, keine Firewall- oder Client-IP-Freigabe.
.PARAMETER PolicyOid
TSA-Policy-OID, die den Wert aus der publizierten Server-Konfiguration ersetzt.
Bei -NonInteractive Pflicht; interaktiv optional, dann bleibt die Paket-OID erhalten.
Erwartet wird eine punktgetrennte OID aus nichtnegativen Dezimalzahlen ohne
fuehrende Nullen. Die erste Komponente ist 0, 1 oder 2; bei 0/1 darf die zweite
hoechstens 39 sein. Ihre Vergabe und die Policy-Inhalte verantwortet der Betreiber.
.EXAMPLE
.\Install-YetiTsa.ps1 -ProgramDirectory C:\Packages\yeti-time-stamping
Installiert interaktiv aus einem separaten Paketverzeichnis.
.EXAMPLE
.\Install-YetiTsa.ps1 -NonInteractive -PolicyOid '1.3.6.1.4.1.55555.1'
Installiert ohne Rueckfragen mit automatisch ausgewaehlten TSA- und TLS-Zertifikaten.
Die Beispiel-OID muss durch eine vom Betreiber kontrollierte Policy-OID ersetzt werden.
.EXAMPLE
.\Install-YetiTsa.ps1 -NonInteractive -PolicyOid '1.3.6.1.4.1.55555.1' -Thumbprint TSA_THUMBPRINT -TlsCertificateThumbprint TLS_THUMBPRINT
Installiert ohne Rueckfragen mit festgelegten Zertifikaten und HTTPS-Port 443.
Die Platzhalter sind durch die tatsaechlichen 40-stelligen Thumbprints zu ersetzen.
.EXAMPLE
.\Install-YetiTsa.ps1 -NonInteractive -PolicyOid '1.3.6.1.4.1.55555.1' -Thumbprint TSA_THUMBPRINT -Http -Port 8080
Installiert ohne TLS auf HTTP-Port 8080; auch hier den TSA-Thumbprint ersetzen.
.EXAMPLE
.\Install-YetiTsa.ps1 -NonInteractive -PolicyOid '1.3.6.1.4.1.55555.1' -Thumbprint TSA_THUMBPRINT -NtpServer ntp.example.test -NtsServer nts.example.test
Installiert mit parallelem NTP/NTS-Quorum: mindestens zwei uebereinstimmende Quellen,
ohne vorgeschriebenen NTS-Anteil.
.EXAMPLE
.\Install-YetiTsa.ps1 -ProgramDirectory C:\Packages\yeti-time-stamping -WhatIf
Prueft die Voraussetzungen und zeigt die geplante Installation ohne Aenderungen.
Auch -WhatIf benoetigt Administratorrechte und Zugriff auf die privaten Schluessel.
.EXAMPLE
.\Install-YetiTsa.ps1 -NonInteractive
Aktualisiert eine vorhandene Installation automatisch ohne Konfigurationsaenderung.
Ohne vorhandene Dienste ist fuer eine Neuinstallation zusaetzlich -PolicyOid Pflicht.
.NOTES
Windows PowerShell 5.1 und PowerShell 7 werden unterstuetzt. Als Administrator
ausfuehren. Der Monitor benoetigt DNS/UDP-NTP und bei NTS TCP-Zugriff zum
NTS-KE-Server sowie Vertrauen in dessen TLS-Zertifikat.
Firewallregeln, Zertifikatsvertrauen und die Systemzeitsynchronisierung werden
nicht durch dieses Skript eingerichtet.

Updates ersetzen beide Programmverzeichnisse vollstaendig und erhalten die
appsettings.json bytegenau. Andere Konfigurationsparameter sind bei Updates
nicht erlaubt. Nur ein vorhandener Dienst oder abweichende Dienstpfade fuehren
zum Abbruch. Eine Deinstallation wird nicht unterstuetzt.
Alte Dienste namens TimeStamping.Server oder TimeStamping.ClockMonitor werden
abgewiesen. Fuer diese Installation ist eine administrativ vorbereitete
Neuinstallation mit neuen Service-SIDs und Berechtigungen erforderlich.
Bei Installationsfehlern werden neue Dienstregistrierungen und Schluessel-ACLs
zurueckgenommen. Bei Updatefehlern werden die bisherigen Programme und
Dienstzustaende wiederhergestellt. Sicherungen bleiben im Installationsverzeichnis
unter Backup-* erhalten; Ruecknahmefehler werden gemeldet.

Hilfe: Get-Help .\Install-YetiTsa.ps1 -Full
Beim Dot-Sourcing werden nur Funktionen geladen, keine Dienste installiert.
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [Alias('Thumbprint')][string]$CertificateThumbprint,
    [string]$TlsCertificateThumbprint,
    [switch]$NonInteractive,
    [string[]]$NtpServer = @('ptbtime1.ptb.de', 'ptbtime2.ptb.de', 'ptbtime3.ptb.de', 'ptbtime4.ptb.de'),
    [ValidateRange(1, 65535)][int]$NtpPort = 123,
    [string[]]$NtsServer = @('ptbtime1.ptb.de', 'ptbtime2.ptb.de', 'ptbtime3.ptb.de', 'ptbtime4.ptb.de'),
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
    Prueft, ob die Zertifikatsmerkmale fuer TSA oder TLS geeignet sind.
    .DESCRIPTION
    Prueft Gueltigkeit, Schluesseltyp/-staerke, EKU und KeyUsage. Ein gesetztes
    HasPrivateKey ist erforderlich, beweist aber noch keinen Schluesselzugriff.
    Zertifikatsvertrauen und Kette werden hier nicht validiert.
    .PARAMETER Certificate
    Zu pruefendes X.509-Zertifikat.
    .PARAMETER Purpose
    TSA fuer Zeitstempelsignaturen oder TLS fuer HTTPS.
    .PARAMETER Now
    UTC-Pruefzeitpunkt; Standard ist die aktuelle UTC-Zeit.
    .OUTPUTS
    System.Boolean
    #>
    param([System.Security.Cryptography.X509Certificates.X509Certificate2]$Certificate,
        [ValidateSet('TSA', 'TLS')][string]$Purpose, [DateTime]$Now = [DateTime]::UtcNow)
    # Abgelaufene, noch nicht gueltige oder rein oeffentliche Zertifikate ausschliessen.
    if (-not $Certificate.HasPrivateKey -or $Now -lt $Certificate.NotBefore.ToUniversalTime() -or
        $Now -ge $Certificate.NotAfter.ToUniversalTime()) { return $false }
    # EKU beschreibt den Zweck, KeyUsage die erlaubte Operation; CA-Zertifikate sind ungeeignet.
    $eku = @($Certificate.Extensions | Where-Object { $_ -is [System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension] })
    $usage = @($Certificate.Extensions | Where-Object { $_ -is [System.Security.Cryptography.X509Certificates.X509KeyUsageExtension] })
    $ca = @($Certificate.Extensions | Where-Object {
        $_ -is [System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension] -and $_.CertificateAuthority
    })
    if ($eku.Count -ne 1 -or $ca.Count -gt 0 -or $usage.Count -gt 1) { return $false }
    $rsa = [System.Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPublicKey($Certificate)
    $ecdsa = $null
    try {
        # TSA: RSA >= 2048 Bit, ausschliesslich kritische timeStamping-EKU und digitalSignature.
        if ($Purpose -eq 'TSA') {
            return ($null -ne $rsa -and $rsa.KeySize -ge 2048 -and $eku[0].Critical -and
                $eku[0].EnhancedKeyUsages.Count -eq 1 -and $eku[0].EnhancedKeyUsages[0].Value -eq '1.3.6.1.5.5.7.3.8' -and
                $usage.Count -eq 1 -and ($usage[0].KeyUsages -band [System.Security.Cryptography.X509Certificates.X509KeyUsageFlags]::DigitalSignature) -ne 0)
        }
        # TLS: RSA >= 2048 oder ECDSA >= 256 Bit mit Server-Authentication-EKU.
        # Fehlt KeyUsage, wird das Zertifikat akzeptiert; sonst muss digitalSignature erlaubt sein.
        $ecdsa = [System.Security.Cryptography.X509Certificates.ECDsaCertificateExtensions]::GetECDsaPublicKey($Certificate)
        return ((($null -ne $rsa -and $rsa.KeySize -ge 2048) -or ($null -ne $ecdsa -and $ecdsa.KeySize -ge 256)) -and
            @($eku[0].EnhancedKeyUsages | Where-Object Value -eq '1.3.6.1.5.5.7.3.1').Count -gt 0 -and
            ($usage.Count -eq 0 -or ($usage[0].KeyUsages -band [System.Security.Cryptography.X509Certificates.X509KeyUsageFlags]::DigitalSignature) -ne 0))
    }
    finally {
        # Die geoeffneten oeffentlichen Schluessel freigeben, nicht das Zertifikat des Aufrufers.
        if ($null -ne $rsa) { $rsa.Dispose() }
        if ($null -ne $ecdsa) { $ecdsa.Dispose() }
    }
}

function Select-YetiCertificate {
    <#
    .SYNOPSIS
    Waehlt ein geeignetes Zertifikat und zeigt seine Metadaten an.
    .DESCRIPTION
    Ein expliziter Thumbprint muss eindeutig passen; es gibt keinen Ersatz bei
    ungueltiger Auswahl. Ohne Thumbprint entscheidet das spaeteste NotAfter.
    Bei TLS werden mehrere Kandidaten interaktiv als nummerierte Liste angeboten.
    .PARAMETER Certificates
    Zertifikatsliste; im Installationsablauf aus LocalMachine\My.
    .PARAMETER Purpose
    Gewuenschter Zertifikatszweck: TSA oder TLS.
    .PARAMETER Thumbprint
    Optionaler SHA-1-Thumbprint. Leerzeichen und unsichtbare Richtungszeichen
    aus kopierten Windows-Thumbprints werden vor der Pruefung entfernt.
    .PARAMETER NonInteractive
    Keine Auswahl-/Bestaetigungsfragen; ohne Thumbprint automatische Auswahl.
    .OUTPUTS
    System.Security.Cryptography.X509Certificates.X509Certificate2
    #>
    param([object[]]$Certificates, [ValidateSet('TSA', 'TLS')][string]$Purpose,
        [string]$Thumbprint, [switch]$NonInteractive)
    if (-not [string]::IsNullOrWhiteSpace($Thumbprint)) {
        # Normalisieren und genau einen geeigneten Treffer verlangen, ohne automatische Ausweichwahl.
        $Thumbprint = ($Thumbprint -replace '[\s\u200e\u200f]', '').ToUpperInvariant()
        if ($Thumbprint -notmatch '^[0-9A-F]{40}$') { throw "Invalid $Purpose thumbprint." }
        $matches = @($Certificates | Where-Object Thumbprint -eq $Thumbprint)
        if ($matches.Count -ne 1 -or -not (Test-YetiCertificate $matches[0] $Purpose)) {
            throw "The specified $Purpose certificate is missing or unsuitable in LocalMachine\My."
        }
        $selected = $matches[0]
    }
    else {
        # Nur geeignete Kandidaten sortieren; Thumbprint macht gleiche Ablaufdaten deterministisch.
        $candidates = @($Certificates | Where-Object { Test-YetiCertificate $_ $Purpose } |
            Sort-Object @{ Expression = { $_.NotAfter.ToUniversalTime() }; Descending = $true }, Thumbprint)
        if ($candidates.Count -eq 0) { throw "No valid $Purpose certificate with a private key exists in LocalMachine\My." }
        $selected = $candidates[0]
        if ($Purpose -eq 'TLS' -and -not $NonInteractive -and $candidates.Count -gt 1) {
            # Die angezeigte Nummer ist 1-basiert; intern wird daraus der 0-basierte Array-Index.
            for ($index = 0; $index -lt $candidates.Count; $index++) {
                Write-Host "[$($index + 1)] $($candidates[$index].Subject)"
                Write-Host "    Thumbprint: $($candidates[$index].Thumbprint); NotAfter (UTC): $($candidates[$index].NotAfter.ToUniversalTime().ToString('u'))"
            }
            $number = 0
            $answer = Read-Host 'Nummer des TLS-Zertifikats'
            if (-not [int]::TryParse($answer, [ref]$number) -or $number -lt 1 -or $number -gt $candidates.Count) {
                throw 'Invalid TLS certificate selection. Installation cancelled.'
            }
            $selected = $candidates[$number - 1]
        }
    }
    # Metadaten gehen an die Konsole, nur das Zertifikatsobjekt an die Rueckgabe-Pipeline.
    $selected | Select-Object Subject, Issuer, Thumbprint, SerialNumber,
        @{ Name = 'NotBeforeUtc'; Expression = { $_.NotBefore.ToUniversalTime().ToString('u') } },
        @{ Name = 'NotAfterUtc'; Expression = { $_.NotAfter.ToUniversalTime().ToString('u') } },
        HasPrivateKey | Format-List | Out-Host
    if (-not $NonInteractive -and (Read-Host "Dieses $Purpose-Zertifikat verwenden? [J/N]") -notmatch '^(j|ja|y|yes)$') {
        throw 'Installation cancelled. To select another certificate, supply its thumbprint.'
    }
    return $selected
}

function Read-YetiDefault {
    <#
    .SYNOPSIS
    Fragt einen Wert ab; eine leere Antwort uebernimmt den vorgeschlagenen Wert.
    .PARAMETER Prompt
    Beschriftung der Eingabeaufforderung.
    .PARAMETER Default
    Angezeigter Standardwert. Inhaltliche Validierung erfolgt beim Aufrufer.
    .OUTPUTS
    System.String
    #>
    param([string]$Prompt, [string]$Default)
    # Eingabetaste behaelt den Standard; bei eigener Eingabe Rand-Leerzeichen entfernen.
    $answer = Read-Host "$Prompt [$Default]"
    if ([string]::IsNullOrWhiteSpace($answer)) { return $Default }
    return $answer.Trim()
}

function Get-YetiPrivateKeyPath {
    <#
    .SYNOPSIS
    Ermittelt die vorhandene Maschinen-Schluesseldatei fuer die spaetere Rechtevergabe.
    .DESCRIPTION
    Oeffnet den privaten RSA-/ECDSA-Schluessel als Zugriffspruefung, ohne Export.
    Unterstuetzt Software-CNG-Maschinenschluessel und dateibasierte RSA-CSP-
    Maschinenschluessel. Andere Provider/HSMs erfordern separate Rechtekonfiguration.
    .PARAMETER Certificate
    Ausgewaehltes TSA- oder TLS-Zertifikat mit privatem Schluessel.
    .OUTPUTS
    System.String
    #>
    param([System.Security.Cryptography.X509Certificates.X509Certificate2]$Certificate)
    # HasPrivateKey allein genuegt nicht: die Schluesselverknuepfung muss wirklich oeffnen.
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
        # CNG legt Software-Maschinenschluessel unter Crypto\Keys ab; UniqueName bezeichnet die Datei.
        if ($key -is [System.Security.Cryptography.RSACng] -or $key -is [System.Security.Cryptography.ECDsaCng]) {
            if (-not $key.Key.IsMachineKey -or $key.Key.Provider.Provider -ne 'Microsoft Software Key Storage Provider') {
                throw 'Automatic key ACLs require a machine key in the Microsoft Software Key Storage Provider. Configure HSM/provider permissions separately.'
            }
            $path = Join-Path $env:ProgramData ("Microsoft\Crypto\Keys\" + $key.Key.UniqueName)
        }
        # Klassische RSA-CSP-Schluessel liegen stattdessen unter Crypto\RSA\MachineKeys.
        elseif ($key -is [System.Security.Cryptography.RSACryptoServiceProvider] -and
            $key.CspKeyContainerInfo.MachineKeyStore -and -not $key.CspKeyContainerInfo.HardwareDevice) {
            $path = Join-Path $env:ProgramData ("Microsoft\Crypto\RSA\MachineKeys\" + $key.CspKeyContainerInfo.UniqueKeyContainerName)
        }
        else { throw 'Automatic private-key ACLs are not supported by this provider.' }
        # Fehlende Dateien nicht erzeugen/reparieren: die Installation muss vor ACL-Aenderungen abbrechen.
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Private-key file not found: $path" }
        return $path
    }
    finally { $key.Dispose() }
}

function Get-YetiDestination {
    <#
    .SYNOPSIS
    Prueft einen lokalen Zielpfad und gibt dessen absoluten Pfad zurueck.
    .PARAMETER Path
    Installations- oder Datenpfad; Umgebungsvariablen werden expandiert.
    Vorhandene Pfade, UNC-Pfade, Laufwerkswurzeln und Junction-Vorfahren sind verboten.
    .PARAMETER AllowExisting
    Verlangt stattdessen ein vorhandenes Verzeichnis ohne Junctions oder symbolische Links.
    .OUTPUTS
    System.String
    #>
    param([string]$Path, [switch]$AllowExisting)
    # Eine Neuinstallation darf keine vorhandenen Dateien oder eine Laufwerkswurzel uebernehmen.
    $full = [IO.Path]::GetFullPath([Environment]::ExpandEnvironmentVariables($Path)).TrimEnd('\')
    if ($full -notmatch '^[A-Za-z]:\\.+$' -or
        ((Test-Path -LiteralPath $full) -and -not $AllowExisting)) {
        throw "Use a new absolute local directory, not a drive root or existing path: $Path"
    }
    if ($AllowExisting -and -not (Test-Path -LiteralPath $full -PathType Container)) {
        throw "Existing local directory required: $Path"
    }
    # Auch ein neuer Unterordner kann ueber einen vorhandenen Junction-Vorfahren umgeleitet werden.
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
    Prueft publizierte Windows-Programme und eventuell erforderliche Runtimes.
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
    Erkennt beide vorhandenen LocalService-Dienste und ihren gemeinsamen Installationspfad.
    #>
    param([object[]]$Services, [string]$InstallDirectory)
    if ($Services | Where-Object Name -in @('TimeStamping.Server', 'TimeStamping.ClockMonitor')) {
        throw 'Legacy TimeStamping services detected. Prepare a fresh installation with new service SIDs and permissions; automatic migration is not supported.'
    }
    if ($Services.Count -eq 0) { return $null }
    if ($Services.Count -ne 2) { throw 'Incomplete installation: both Yeti services must exist for an update.' }
    $root = $null
    foreach ($component in @('Server', 'ClockMonitor')) {
        $service = @($Services | Where-Object Name -eq "Yeti.TimeStamping.$component")
        if ($service.Count -ne 1 -or $service[0].StartName -notin @('NT AUTHORITY\LocalService', 'LocalService') -or
            $service[0].State -notin @('Running', 'Stopped')) {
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
    if (($Services | Where-Object Name -eq 'Yeti.TimeStamping.Server').State -eq 'Running' -and
        ($Services | Where-Object Name -eq 'Yeti.TimeStamping.ClockMonitor').State -ne 'Running') {
        throw 'The running TSA server requires a running clock monitor.'
    }
    return [pscustomobject]@{ Directory = Get-YetiDestination $root -AllowExisting; Services = $Services }
}

function Set-YetiDirectoryAcl {
    <#
    .SYNOPSIS
    Setzt eine abgeschottete Verzeichnis-ACL fuer Administratoren und Dienst-SIDs.
    .DESCRIPTION
    Ersetzt die bisherigen Zugriffsregeln: SYSTEM und Administratoren erhalten
    Vollzugriff, Dienste nur die explizit angegebenen Rechte. Elternrechte werden
    nicht uebernommen; die neuen Regeln gelten auch fuer untergeordnete Dateien.
    .PARAMETER Path
    Vorhandenes Installations- oder Datenverzeichnis.
    .PARAMETER ServiceRules
    Hashtable aus SID-Text und FileSystemRights; leer bedeutet nur SYSTEM/Admins.
    #>
    param([string]$Path, [hashtable]$ServiceRules = @{})
    # Eine neue ACL ohne geerbte Regeln verhindert unbeabsichtigten Zugriff anderer Benutzer.
    $acl = New-Object System.Security.AccessControl.DirectorySecurity
    $acl.SetAccessRuleProtection($true, $false)
    $inheritance = [System.Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit'
    $rules = @{ 'S-1-5-18' = [System.Security.AccessControl.FileSystemRights]::FullControl;
        'S-1-5-32-544' = [System.Security.AccessControl.FileSystemRights]::FullControl }
    # Feste Verwaltungsrechte und aufruferspezifische Dienstrechte in vererbbare Allow-Regeln umsetzen.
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

function Get-YetiClockSettings {
    <#
    .SYNOPSIS
    Prueft Quellen und Quorum und erhaelt den bisherigen Einzel-NTP-Betrieb.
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

function Test-YetiPolicyOid {
    <#
    .SYNOPSIS
    Prueft die Syntax einer absoluten, punktgetrennten OID.
    #>
    param([string]$Oid)
    return $Oid -match '\A(?:[01]\.(?:[0-9]|[12][0-9]|3[0-9])|2\.(?:0|[1-9][0-9]*))(?:\.(?:0|[1-9][0-9]*))*\z'
}

function New-YetiConfigurations {
    <#
    .SYNOPSIS
    Stimmt die JSON-Konfigurationen beider Dienste auf die Installation ab.
    .DESCRIPTION
    Veraendert die uebergebenen Objekte im Speicher, schreibt aber keine Dateien.
    Unbeteiligte Einstellungen, etwa Client-Schutz und NTP-Messgrenzen, bleiben
    erhalten. Alte Kestrel-/Tls-Abschnitte werden durch WebServer ersetzt.
    .PARAMETER Server
    Aus Server\appsettings.json eingelesenes Konfigurationsobjekt.
    .PARAMETER Monitor
    Aus ClockMonitor\appsettings.json eingelesenes Konfigurationsobjekt.
    .PARAMETER Settings
    Installationswerte: Zertifikats-Thumbprints, DataDirectory, PolicyOid,
    AllowedHosts, Http, Port, NtpServer, NtpPort, NtsServer, NtsPort und Quorum.
    .OUTPUTS
    System.Collections.Hashtable
    #>
    param($Server, $Monitor, [hashtable]$Settings)
    # Maschinenstore und gemeinsame Attestation-Datei verbinden Signierer und Monitor.
    $Server.Timestamping.CertificateThumbprint = $Settings.CertificateThumbprint
    $Server.Timestamping.CertificateStoreName = 'My'
    $Server.Timestamping.CertificateStoreLocation = 'LocalMachine'
    $attestation = Join-Path $Settings.DataDirectory 'clock-attestation.json'
    $Server.Timestamping.ClockAttestationPath = $attestation
    # Die Betreiber-Policy beibehalten oder explizit ersetzen; OID-Syntax inklusive erster zwei Arcs pruefen.
    if (-not [string]::IsNullOrEmpty($Settings.PolicyOid)) { $Server.Timestamping.PolicyOid = $Settings.PolicyOid }
    if ([string]::IsNullOrEmpty($Server.Timestamping.PolicyOid)) { throw 'Configure a PolicyOid in the package or supply -PolicyOid.' }
    if (-not (Test-YetiPolicyOid $Server.Timestamping.PolicyOid)) { throw 'Invalid PolicyOid. Supply a syntactically valid dotted-decimal OID.' }
    # Genau einen HTTP- oder HTTPS-Listener konfigurieren; keine alten Zusatz-Endpunkte uebernehmen.
    $Server.AllowedHosts = $Settings.AllowedHosts
    $protocol = if ($Settings.Http) { 'http' } else { 'https' }
    $port = if ($null -ne $Settings.Port) { [int]$Settings.Port } elseif ($Settings.Http) { 80 } else { 443 }
    if ($port -lt 1 -or $port -gt 65535) { throw 'Invalid web server port.' }
    $Server.PSObject.Properties.Remove('Kestrel')
    $Server.PSObject.Properties.Remove('Tls')
    $Server | Add-Member -Force NoteProperty WebServer ([pscustomobject]@{
        Protocol = $protocol; Port = $port; ListenAddress = '0.0.0.0'
        CertificateThumbprint = if ($Settings.Http) { '' } else { $Settings.TlsCertificateThumbprint }
    })
    # Monitor-Quelle und Offset-Grenze abstimmen; die Attestation muss bis zur naechsten Messung reichen.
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
    return @{ Server = $Server; Monitor = $Monitor }
}

function Invoke-YetiSc {
    <#
    .SYNOPSIS
    Ruft die Windows-Dienstverwaltung sc.exe auf und prueft ihren Exitcode.
    .PARAMETER Arguments
    Einzelne sc.exe-Argumente als Array, z.B. @('sidtype', Dienstname, 'unrestricted').
    Bei einem Fehler wird die Installation abgebrochen; die Ausgabe bleibt sichtbar.
    #>
    param([string[]]$Arguments)
    # PowerShell erkennt native Fehler nicht immer als Exception; deshalb LASTEXITCODE auswerten.
    & "$env:SystemRoot\System32\sc.exe" @Arguments | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Service configuration failed: sc.exe $($Arguments -join ' ')" }
}

function Wait-YetiAttestation {
    <#
    .SYNOPSIS
    Wartet bis zu 60 Sekunden auf eine aktuelle, akzeptable Monitor-Messung.
    .PARAMETER Path
    Pfad der gemeinsam verwendeten clock-attestation.json.
    .PARAMETER MaximumAge
    Maximal erlaubtes Alter der Messung in Sekunden.
    .PARAMETER MaximumOffset
    Maximal erlaubter absoluter Zeitversatz in Millisekunden.
    .PARAMETER NotBefore
    Fruehester erlaubter Messzeitpunkt, etwa der Beginn des aktuellen Monitorstarts.
    #>
    param([string]$Path, [double]$MaximumAge, [double]$MaximumOffset,
        [DateTimeOffset]$NotBefore = [DateTimeOffset]::MinValue)
    # Der Server darf erst nach erfolgreicher Messung starten; ein gestoppter Monitor ist ein Fehler.
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while ($timer.Elapsed.TotalSeconds -lt 60) {
        if ((Get-Service -Name 'Yeti.TimeStamping.ClockMonitor').Status -ne 'Running') {
            throw 'The clock monitor stopped. Inspect its Application event log.'
        }
        if (Test-Path -LiteralPath $Path) {
            try {
                # FileShare.Delete erlaubt den atomaren Dateiaustausch durch den Monitor beim Lesen.
                $stream = [IO.FileStream]::new($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read,
                    [IO.FileShare]::Read -bor [IO.FileShare]::Delete)
                $reader = [IO.StreamReader]::new($stream)
                try { $attestation = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
                # Zukuenftige/veraltete Messungen und zu grosse positive oder negative Offsets ablehnen.
                $age = ([DateTimeOffset]::UtcNow - [DateTimeOffset]$attestation.CheckedAtUtc).TotalSeconds
                if ([DateTimeOffset]$attestation.CheckedAtUtc -ge $NotBefore -and $age -ge 0 -and $age -le $MaximumAge -and
                    [Math]::Abs($attestation.OffsetMilliseconds) -le $MaximumOffset) { return }
            }
            # Zwischen Existenzpruefung und Oeffnen darf der Monitor eine Messung invalidieren.
            # Andere Datei-/JSON-Fehler bleiben sichtbar und loesen den Installationsabbruch aus.
            catch [IO.FileNotFoundException] { Write-Verbose 'The monitor invalidated its attestation; waiting for the next measurement.' }
        }
        Start-Sleep -Milliseconds 500
    }
    throw 'No valid NTP attestation within 60 seconds. Check DNS, UDP connectivity, trust and the configured measurement limits.'
}

function Test-YetiWebServer {
    <#
    .SYNOPSIS
    Prueft den gestarteten Web-Endpunkt lokal und das angezeigte TSA-Zertifikat.
    .DESCRIPTION
    Wartet bis zu 30 Sekunden auf den Listener. Bei HTTPS wird nur das exakt
    ausgewaehlte Zertifikat akzeptiert; dies ist keine allgemeine Abschaltung
    der Zertifikatspruefung und kein Test des Client-Vertrauens oder oeffentlichen DNS.
    Die Startseite muss HTTP 200 und den ausgewaehlten TSA-Thumbprint liefern.
    .PARAMETER Port
    Zu pruefender TCP-Port an 127.0.0.1.
    .PARAMETER TlsCertificate
    Erwartetes TLS-Zertifikat; fuer HTTP nicht erforderlich.
    .PARAMETER TsaThumbprint
    Thumbprint des Signaturzertifikats, der auf der Startseite sichtbar sein muss.
    .PARAMETER Http
    Prueft Klartext-HTTP statt HTTPS.
    .PARAMETER HostName
    HTTP-Host-Header fuer den AllowedHosts-Filter; Standard: localhost.
    .PARAMETER Address
    Lokale IP-Adresse des Listeners; Standard: 127.0.0.1.
    #>
    param([int]$Port, [System.Security.Cryptography.X509Certificates.X509Certificate2]$TlsCertificate,
        [string]$TsaThumbprint, [switch]$Http, [string]$HostName = 'localhost', [string]$Address = '127.0.0.1')
    $ip = [Net.IPAddress]::Parse($Address)
    if (-not $Http) {
        # Exakte Zertifikatsbytes pinnen: auch lokal darf kein anderes TLS-Zertifikat akzeptiert werden.
        $expectedCertificate = $TlsCertificate.GetRawCertDataString()
        $callback = { param($sender, $certificate, $chain, $errors)
            return $certificate.GetRawCertDataString() -eq $expectedCertificate
        }.GetNewClosure()
    }
    # Ein noch nicht geoeffneter Port ist waehrend des Starts normal; Dienstabbruch dagegen nicht.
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
                # Dasselbe TCP-Ziel kann HTTP oder TLS sprechen; nur bei HTTPS den Stream umschliessen.
                $stream = [Net.Security.SslStream]::new($stream, $false, [Net.Security.RemoteCertificateValidationCallback]$callback)
            }
            try {
                $stream.ReadTimeout = 10000
                $stream.WriteTimeout = 10000
                if (-not $Http) {
                    $stream.AuthenticateAsClient($TlsCertificate.GetNameInfo([System.Security.Cryptography.X509Certificates.X509NameType]::DnsName, $false))
                }
                # HTTP/1.0 mit Connection: close vermeidet Chunk-Aufteilung beim Lesen der HTML-Antwort.
                $request = [Text.Encoding]::ASCII.GetBytes("GET / HTTP/1.0`r`nHost: $HostName`r`nConnection: close`r`n`r`n")
                $stream.Write($request, 0, $request.Length)
                $reader = [IO.StreamReader]::new($stream)
                try { $response = $reader.ReadToEnd() } finally { $reader.Dispose() }
                # Die Startseite laedt den TSA-Signierer: der Thumbprint prueft auch dessen Schluesselzugriff.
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
    Stoppt den Server vor dem Monitor und wartet auf die Prozessfreigabe.
    #>
    param([string[]]$Names = @('Yeti.TimeStamping.Server', 'Yeti.TimeStamping.ClockMonitor'))
    foreach ($name in @('Yeti.TimeStamping.Server', 'Yeti.TimeStamping.ClockMonitor')) {
        if ($name -notin $Names) { continue }
        $service = Get-Service -Name $name
        if ($service.Status -ne 'Stopped') { Stop-Service -Name $name -ErrorAction Stop }
        $service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
    }
}

function Start-YetiServices {
    <#
    .SYNOPSIS
    Startet Monitor und Server mit neuer Attestation und lokalem Web-Test.
    #>
    param($Server, [System.Security.Cryptography.X509Certificates.X509Certificate2]$TlsCertificate,
        [string[]]$Names = @('Yeti.TimeStamping.ClockMonitor', 'Yeti.TimeStamping.Server'))
    $notBefore = [DateTimeOffset]::UtcNow
    if ('Yeti.TimeStamping.ClockMonitor' -in $Names) {
        Start-Service -Name 'Yeti.TimeStamping.ClockMonitor'
        (Get-Service -Name 'Yeti.TimeStamping.ClockMonitor').WaitForStatus('Running', [TimeSpan]::FromSeconds(30))
    }
    if ('Yeti.TimeStamping.Server' -notin $Names) { return }
    Wait-YetiAttestation $Server.Timestamping.ClockAttestationPath $Server.Timestamping.ClockAttestationMaxAgeSeconds `
        $Server.Timestamping.MaximumClockOffsetMilliseconds -NotBefore $notBefore
    Start-Service -Name 'Yeti.TimeStamping.Server'
    (Get-Service -Name 'Yeti.TimeStamping.Server').WaitForStatus('Running', [TimeSpan]::FromSeconds(30))
    $probeHost = @($Server.AllowedHosts.Split(';') | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })[0].Trim()
    if ($probeHost -eq '*') { $probeHost = 'localhost' }
    elseif ($probeHost.StartsWith('*.')) { $probeHost = 'installation-check' + $probeHost.Substring(1) }
    $address = switch ($Server.WebServer.ListenAddress) {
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
    Tauscht Programme mit Sicherung und Ruecknahme aus; Konfiguration und Daten bleiben erhalten.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([hashtable]$Settings, $Installation)
    $ErrorActionPreference = 'Stop'
    foreach ($name in $Settings.ExplicitParameters) {
        if ($name -in @('CertificateThumbprint', 'TlsCertificateThumbprint', 'NtpServer', 'NtpPort',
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
    $server = Get-Content -LiteralPath (Join-Path $directory 'Server\appsettings.json') -Raw | ConvertFrom-Json
    $monitor = Get-Content -LiteralPath (Join-Path $directory 'ClockMonitor\appsettings.json') -Raw | ConvertFrom-Json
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
        Invoke-YetiProgramUpdate -Package $package -Installation $Installation -Server $server -TlsCertificate $tls -WhatIf:$WhatIfPreference
    }
    finally {
        foreach ($certificate in $certificates) { $certificate.Dispose() }
        $store.Dispose()
    }
}

function Invoke-YetiProgramUpdate {
    <#
    .SYNOPSIS
    Sichert beide Programmverzeichnisse und stellt sie bei Fehlern wieder her.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([string]$Package, $Installation, $Server,
        [System.Security.Cryptography.X509Certificates.X509Certificate2]$TlsCertificate)
    $ErrorActionPreference = 'Stop'
    $directory = $Installation.Directory
    if (-not $PSCmdlet.ShouldProcess($directory, 'Back up and update both Yeti services; preserve configuration and data; verify startup')) { return }
    $backup = Join-Path $directory ('Backup-' + [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssZ') + '-' + [Guid]::NewGuid().ToString('N'))
    $staging = Join-Path $backup 'New'
    $oldMoved = [Collections.Generic.List[string]]::new()
    $newMoved = [Collections.Generic.List[string]]::new()
    $originalAcls = @{}
    $running = @($Installation.Services | Where-Object State -eq 'Running' | ForEach-Object Name)
    $stopped = @($Installation.Services | Where-Object State -eq 'Stopped' | ForEach-Object Name)
    $servicesTouched = $false
    try {
        [IO.Directory]::CreateDirectory($backup) | Out-Null
        Set-YetiDirectoryAcl $backup
        [IO.Directory]::CreateDirectory($staging) | Out-Null
        foreach ($component in @('Server', 'ClockMonitor')) {
            Copy-Item -LiteralPath (Join-Path $Package $component) -Destination $staging -Recurse
            Copy-Item -LiteralPath (Join-Path $directory "$component\appsettings.json") `
                -Destination (Join-Path $staging "$component\appsettings.json") -Force
            $originalAcls[$component] = Get-Acl -LiteralPath (Join-Path $directory $component)
        }
        $servicesTouched = $true
        Stop-YetiServices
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
    Fuehrt Vorpruefung, Neuinstallation, Dienststart und Abschlusspruefung aus.
    .DESCRIPTION
    Alle Vorpruefungen liegen vor ShouldProcess. Erst danach entstehen Dateien,
    Dienste und Rechteaenderungen. Der innere Fehlerpfad nimmt nur die von diesem
    Aufruf registrierten Dienste/Ereignisquellen und gesicherten Schluessel-ACLs
    zurueck; Installationsdateien bleiben absichtlich zur Diagnose erhalten.
    .PARAMETER Settings
    Hashtable mit den Skriptparametern; Schalter als Boolean. Die Funktion
    aktualisiert bestaetigte Werte, normalisierte Pfade und gewaehlte Thumbprints.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([hashtable]$Settings)
    $ErrorActionPreference = 'Stop'
    # Native sc.exe-Fehler werden im Wrapper behandelt; andere PowerShell-Fehler sind terminierend.
    $PSNativeCommandUseErrorActionPreference = $false
    # 1. Policy-Eingabe, Plattform, Berechtigung und Neuinstallationsvoraussetzungen pruefen.
    if (-not [string]::IsNullOrWhiteSpace($Settings.PolicyOid) -and -not (Test-YetiPolicyOid $Settings.PolicyOid)) {
        throw 'Invalid PolicyOid. Supply a syntactically valid dotted-decimal OID.'
    }
    $windows = [Environment]::OSVersion.Platform -eq [PlatformID]::Win32NT
    $services = @(if ($windows) {
        foreach ($name in @('Yeti.TimeStamping.Server', 'Yeti.TimeStamping.ClockMonitor', 'TimeStamping.Server', 'TimeStamping.ClockMonitor')) {
            Get-CimInstance Win32_Service -Filter "Name='$name'"
        }
    })
    $explicitDirectory = if ('InstallDirectory' -in $Settings.ExplicitParameters) { $Settings.InstallDirectory } else { '' }
    $existing = Get-YetiExistingInstallation -Services $services -InstallDirectory $explicitDirectory
    if ($null -eq $existing -and $Settings.NonInteractive -and [string]::IsNullOrWhiteSpace($Settings.PolicyOid)) {
        throw 'Non-interactive installation requires -PolicyOid.'
    }
    if (-not $windows) { throw 'This installer requires Windows.' }
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    try { $administrator = [Security.Principal.WindowsPrincipal]::new($identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) }
    finally { $identity.Dispose() }
    if (-not $administrator) { throw 'Run the installer in an elevated PowerShell, including for -WhatIf.' }
    if ($null -ne $existing) {
        Invoke-YetiTsaUpdate -Settings $Settings -Installation $existing -WhatIf:$WhatIfPreference
        return
    }
    # Den Maschinenstore nur lesend oeffnen; Zertifikate und Store am Ende immer freigeben.
    $store = [Security.Cryptography.X509Certificates.X509Store]::new('My', [Security.Cryptography.X509Certificates.StoreLocation]::LocalMachine)
    $store.Open([Security.Cryptography.X509Certificates.OpenFlags]::ReadOnly)
    $certificates = @($store.Certificates)
    $createdServices = [Collections.Generic.List[string]]::new()
    $createdSources = [Collections.Generic.List[string]]::new()
    $originalKeyAcls = @{}
    try {
        # 2. TSA-Zertifikat bestaetigen; TLS nur fuer HTTPS auswaehlen und die Auswahl festhalten.
        $tsa = Select-YetiCertificate $certificates TSA $Settings.CertificateThumbprint -NonInteractive:$Settings.NonInteractive
        $tls = $null
        if (-not $Settings.Http) {
            $tls = Select-YetiCertificate $certificates TLS $Settings.TlsCertificateThumbprint -NonInteractive:$Settings.NonInteractive
        }
        elseif (-not [string]::IsNullOrWhiteSpace($Settings.TlsCertificateThumbprint)) {
            Write-Warning 'HTTP was explicitly selected; the TLS thumbprint is not used.'
        }
        $Settings.CertificateThumbprint = $tsa.Thumbprint
        $Settings.TlsCertificateThumbprint = if ($null -ne $tls) { $tls.Thumbprint } else { '' }
        if ($null -eq $Settings.Port) { $Settings.Port = if ($Settings.Http) { 80 } else { 443 } }
        $protocol = if ($Settings.Http) { 'HTTP' } else { 'HTTPS' }
        # Rueckfragen ueberschreiben Vorschlaege; unbeaufsichtigte Aufrufe verwenden die Parameterwerte.
        if (-not $Settings.NonInteractive) {
            $ntpDefault = if (@($Settings.NtpServer).Count -gt 0) { $Settings.NtpServer -join ',' } else { '-' }
            $ntsDefault = if (@($Settings.NtsServer).Count -gt 0) { $Settings.NtsServer -join ',' } else { '-' }
            $ntpInput = Read-YetiDefault "NTP-Quellen (kommagetrennt; '-' fuer keine)" $ntpDefault
            $ntsInput = Read-YetiDefault "NTS-KE-Quellen (kommagetrennt; '-' fuer keine)" $ntsDefault
            $Settings.NtpServer = if ($ntpInput -eq '-') { @() } else { @($ntpInput.Split(',') | ForEach-Object { $_.Trim() }) }
            $Settings.NtsServer = if ($ntsInput -eq '-') { @() } else { @($ntsInput.Split(',') | ForEach-Object { $_.Trim() }) }
            $Settings.NtpPort = [int](Read-YetiDefault 'NTP-Port' $Settings.NtpPort)
            if (@($Settings.NtsServer).Count -gt 0) {
                $Settings.NtsPort = [int](Read-YetiDefault 'NTS-KE-TCP-Port' $Settings.NtsPort)
            }
            if (@($Settings.NtpServer).Count -ne 1 -or @($Settings.NtsServer).Count -gt 0) {
                $Settings.MinimumSources = [int](Read-YetiDefault 'Mindestzahl konsistenter Quellen' $Settings.MinimumSources)
                $Settings.MinimumNtsSources = [int](Read-YetiDefault 'Davon mindestens NTS-Quellen' $Settings.MinimumNtsSources)
            }
            $Settings.InstallDirectory = Read-YetiDefault 'Installationsverzeichnis' $Settings.InstallDirectory
            $Settings.Port = [int](Read-YetiDefault "$protocol-Port" $Settings.Port)
        }
        # 3. Eingaben, Portverfuegbarkeit und voneinander getrennte, neue lokale Zielpfade pruefen.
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
        # Ziele ausserhalb des Quellpakets verhindern Kopieren in die eigene Quelle.
        $package = Get-YetiPackage $Settings.ProgramDirectory
        foreach ($destination in @($Settings.InstallDirectory, $Settings.DataDirectory)) {
            if ($destination.StartsWith($package.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
                throw 'Installation and data directories must be outside the published package.'
            }
        }
        # 4. Konfiguration im Speicher vorbereiten und echte Schluesselzugriffe/Dateipfade pruefen.
        $server = Get-Content -LiteralPath (Join-Path $package 'Server\appsettings.json') -Raw | ConvertFrom-Json
        $monitor = Get-Content -LiteralPath (Join-Path $package 'ClockMonitor\appsettings.json') -Raw | ConvertFrom-Json
        $configurations = New-YetiConfigurations $server $monitor $Settings
        $keyPaths = @(Get-YetiPrivateKeyPath $tsa)
        if ($null -ne $tls) { $keyPaths += Get-YetiPrivateKeyPath $tls }
        # Denselben Schluesselpfad nur einmal bearbeiten und fuer die Ruecknahme sichern.
        $keyPaths = @($keyPaths | Select-Object -Unique)
        Write-Host "Install: $($Settings.InstallDirectory)"
        Write-Host "Attestation: $($server.Timestamping.ClockAttestationPath)"
        if (@($clockSettings.Sources).Count -eq 0) {
            Write-Host "NTP: $($clockSettings.NtpServer):$($clockSettings.NtpPort)"
        }
        else {
            foreach ($source in $clockSettings.Sources) { Write-Host "$($source.Protocol): $($source.Server):$($source.Port)" }
            Write-Host "Clock quorum: $($clockSettings.MinimumSources) sources, including $($clockSettings.MinimumNtsSources) NTS."
        }
        Write-Host "${protocol}: $($Settings.Port)"
        # Grenze zwischen Vorpruefung und Aenderungen: -WhatIf endet hier ohne Dateikopien/ACLs/Dienste.
        if (-not $PSCmdlet.ShouldProcess($Settings.InstallDirectory, 'Install and start both LocalService services; configure key and directory ACLs')) { return }
        try {
            # 5. Neue Ziele zunaechst nur fuer SYSTEM/Admins oeffnen, dann Programme und JSON schreiben.
            [IO.Directory]::CreateDirectory($Settings.InstallDirectory) | Out-Null
            Set-YetiDirectoryAcl $Settings.InstallDirectory
            [IO.Directory]::CreateDirectory($Settings.DataDirectory) | Out-Null
            Set-YetiDirectoryAcl $Settings.DataDirectory
            foreach ($component in @('Server', 'ClockMonitor')) {
                Copy-Item -LiteralPath (Join-Path $package $component) -Destination $Settings.InstallDirectory -Recurse
            }
            # UTF-8 ohne BOM ist unter Windows PowerShell 5.1 und PowerShell 7 identisch lesbar.
            $encoding = [Text.UTF8Encoding]::new($false)
            [IO.File]::WriteAllText((Join-Path $Settings.InstallDirectory 'Server\appsettings.json'),
                ($configurations.Server | ConvertTo-Json -Depth 32), $encoding)
            [IO.File]::WriteAllText((Join-Path $Settings.InstallDirectory 'ClockMonitor\appsettings.json'),
                ($configurations.Monitor | ConvertTo-Json -Depth 32), $encoding)
            # 6. Dienste mit LocalService, Ereignisquellen, Abhaengigkeit und Wiederanlauf registrieren.
            # Nur neu erstellte Registrierungen werden fuer eine moegliche Ruecknahme vermerkt.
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
                # unrestricted aktiviert die individuelle Dienst-SID im Prozess-Token, nicht Vollzugriff.
                Invoke-YetiSc @('sidtype', $name, 'unrestricted')
                Invoke-YetiSc @('failure', $name, 'reset=', '86400', 'actions=', 'restart/5000/restart/15000/restart/60000')
                Invoke-YetiSc @('failureflag', $name, '1')
            }
            # 7. Rechte ueber individuelle Dienst-SIDs trennen, obwohl beide LocalService verwenden.
            # Beide lesen Programme; nur der Monitor darf Attestation-Daten schreiben.
            $serverSid = [Security.Principal.NTAccount]::new('NT SERVICE', 'Yeti.TimeStamping.Server').Translate([Security.Principal.SecurityIdentifier])
            $monitorSid = [Security.Principal.NTAccount]::new('NT SERVICE', 'Yeti.TimeStamping.ClockMonitor').Translate([Security.Principal.SecurityIdentifier])
            Set-YetiDirectoryAcl $Settings.InstallDirectory @{
                $serverSid.Value = [Security.AccessControl.FileSystemRights]::ReadAndExecute
                $monitorSid.Value = [Security.AccessControl.FileSystemRights]::ReadAndExecute
            }
            Set-YetiDirectoryAcl $Settings.DataDirectory @{
                $serverSid.Value = [Security.AccessControl.FileSystemRights]::ReadAndExecute
                $monitorSid.Value = [Security.AccessControl.FileSystemRights]::Modify
            }
            # Schluessel-ACLs nicht ersetzen: vorherige DACL sichern und nur Server-Leserecht hinzufuegen.
            # Der Monitor und das allgemeine LocalService-Konto erhalten keinen neuen Schluesselzugriff.
            foreach ($path in $keyPaths) {
                $acl = Get-Acl -LiteralPath $path
                $originalKeyAcls[$path] = $acl.GetSecurityDescriptorSddlForm([Security.AccessControl.AccessControlSections]::Access)
                $rule = [Security.AccessControl.FileSystemAccessRule]::new(
                    $serverSid, [Security.AccessControl.FileSystemRights]::Read,
                    [Security.AccessControl.AccessControlType]::Allow)
                $acl.AddAccessRule($rule)
                Set-Acl -LiteralPath $path -AclObject $acl
            }
            # 8. Erst Monitor und gueltige Attestation, dann TSA und dessen lokaler HTTP-/HTTPS-Test.
            Start-YetiServices -Server $server -TlsCertificate $tls
            Write-Host 'Installed and verified: Yeti.TimeStamping.ClockMonitor and Yeti.TimeStamping.Server (LocalService).'
        }
        catch {
            # Originalfehler aufbewahren. Ruecknahmefehler melden, ohne den urspruenglichen Fehler zu verdecken.
            $failure = $_
            Write-Warning "Installation failed: $failure. Rolling back service registrations and private-key ACLs."
            # Umgekehrte Reihenfolge stoppt/entfernt den abhaengigen Server vor dem Monitor.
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
            # Nur den gesicherten Zugriffsregelteil (DACL) wiederherstellen, nicht Besitzer oder Auditregeln.
            foreach ($path in $originalKeyAcls.Keys) {
                try {
                    $acl = Get-Acl -LiteralPath $path
                    $acl.SetSecurityDescriptorSddlForm($originalKeyAcls[$path], [Security.AccessControl.AccessControlSections]::Access)
                    Set-Acl -LiteralPath $path -AclObject $acl
                }
                catch { Write-Warning "Private-key ACL rollback failed for ${path}: $_" }
            }
            # Bereits vorher vorhandene Ereignisquellen bleiben unangetastet.
            foreach ($name in $createdSources) {
                try { [Diagnostics.EventLog]::DeleteEventSource($name) }
                catch { Write-Warning "Event source rollback failed for ${name}: $_" }
            }
            # Keine automatische Dateiloeschung: Diagnose erhalten und Wiederholungsinstallation bewusst vorbereiten.
            Write-Warning "Files remain in $($Settings.InstallDirectory) and $($Settings.DataDirectory). Review and remove them manually before retrying."
            throw $failure
        }
    }
    finally {
        foreach ($certificate in $certificates) { $certificate.Dispose() }
        $store.Dispose()
    }
}

# Direkt ausgefuehrt: Parameter fuer den Installationsablauf sammeln und -WhatIf weiterreichen.
# Dot-Sourcing (". .\Install-YetiTsa.ps1"): nur Hilfsfunktionen laden, z.B. fuer Tests/Get-Help.
if ($MyInvocation.InvocationName -ne '.') {
    Invoke-YetiTsaInstallation -Settings @{
        CertificateThumbprint = $CertificateThumbprint; TlsCertificateThumbprint = $TlsCertificateThumbprint
        NonInteractive = [bool]$NonInteractive; NtpServer = $NtpServer; NtpPort = $NtpPort
        NtsServer = $NtsServer; NtsPort = $NtsPort; MinimumSources = $MinimumSources; MinimumNtsSources = $MinimumNtsSources
        InstallDirectory = $InstallDirectory; DataDirectory = $DataDirectory; ProgramDirectory = $ProgramDirectory
        Http = [bool]$Http; Port = $Port; AllowedHosts = $AllowedHosts; PolicyOid = $PolicyOid
        ExplicitParameters = @($PSBoundParameters.Keys)
    } -WhatIf:$WhatIfPreference
}
