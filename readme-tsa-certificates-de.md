# TSA-Zertifikate mit Windows AD CS

[English](README-TSA-CERTIFICATES.md) | [**Deutsch**](readme-tsa-certificates-de.md)

Diese Anleitung erstellt ein dediziertes RFC-3161-TSA-Signaturzertifikat für
yeti-time-stamping mit einer vorhandenen **Windows Active Directory Certificate
Services (AD CS)** Standalone- oder Enterprise-Zertifizierungsstelle (CA).
Beide Varianten erzeugen den privaten Schlüssel auf dem TSA-Host im
**Maschinenkontext** und installieren das Zertifikat in **`LocalMachine\My`**.

Dies ist keine Anleitung zur Installation einer CA. Eine Standalone-CA ist eine
AD-CS-Zertifizierungsstelle ohne Zertifikatvorlagen, kein selbstsigniertes
TSA-Zertifikat. TSA-Signaturzertifikat, HTTPS-Zertifikat und Code-Signing-Zertifikat
des Clients sind getrennte Zertifikate.

## Inhalt

1. [Zertifikatsprofil](#1-zertifikatsprofil)
2. [Vorbereitung](#2-vorbereitung)
3. [Anfrage mit Maschinenschlüssel erstellen](#3-anfrage-mit-maschinenschlüssel-erstellen)
4. [Standalone-CA](#4-standalone-ca)
5. [Enterprise-CA](#5-enterprise-ca)
6. [Zertifikat installieren und prüfen](#6-zertifikat-installieren-und-prüfen)
7. [Server und Schlüsselrechte konfigurieren](#7-server-und-schlüsselrechte-konfigurieren)
8. [Vertrauen, Erneuerung und Fehlerbehebung](#8-vertrauen-erneuerung-und-fehlerbehebung)
9. [Referenzen](#9-referenzen)

## 1. Zertifikatsprofil

Das ausgestellte Zertifikat muss die
[Zertifikatsregeln des Servers](src/Yeti.TimeStamping.Server/Signing.cs) erfüllen,
nicht nur die in einer CSR angefragten Werte.

| Eigenschaft | Erforderliches Profil |
|---|---|
| Speicher | Lokaler Computer, Eigene Zertifikate: `Cert:\LocalMachine\My` |
| Schlüssel | Dedizierter RSA-Schlüssel, mindestens 2048 Bit; diese Beispiele verwenden 3072 Bit |
| Provider | `Microsoft Software Key Storage Provider` (CNG), vom Installer unterstützt |
| Exportierbarkeit | Nicht exportierbar; kein PFX-Transfer und keine private Schlüsselarchivierung in diesem Ablauf |
| Schlüsselverwendung | `digitalSignature` (`0x80`) |
| Erweiterte Schlüsselverwendung | Genau eine EKU-Erweiterung (`2.5.29.37`), **kritisch**, ausschliesslich mit `id-kp-timeStamping` (`1.3.6.1.5.5.7.3.8`) |
| Basiseinschränkungen | Endzertifikat, keine CA (`CA=FALSE`) |
| Gültigkeit | Aktuell gültig; die CA legt den ausgestellten Gültigkeitszeitraum fest |
| Privater Schlüsselzugriff | Der Serverdienst benötigt Zugriff, der Clock-Monitor nicht |

> [!IMPORTANT]
> Eine nichtkritische EKU oder zusätzliche Zwecke wie Server Authentication,
> Client Authentication oder Code Signing machen das Zertifikat ungeeignet.
> Entscheidend ist die genaue RFC-3161-OID oben, nicht eine ähnlich benannte
> Microsoft-spezifische Zeitstempel-OID. Die TSA-Policy-OID in
> `Timestamping.PolicyOid` ist ein separater Wert und nicht die Time-Stamping-EKU.

## 2. Vorbereitung

- Anfrageerstellung und Zertifikatsannahme erfolgen auf dem **tatsächlichen
  TSA-Host** in einer erhöhten Windows PowerShell 5.1 oder PowerShell 7.
- Die CA muss betriebsbereit und zur Ausstellung dieses Profils berechtigt
  sein. CA-Verwaltung und Zertifikatsfreigabe erfordern die jeweiligen
  delegierten Berechtigungen; lokale Administratorrechte auf dem TSA-Host
  verleihen diese nicht.
- Die Enterprise-Variante verwendet Domänenregistrierung mit Zugriff auf AD DS
  und die ausstellende Enterprise-CA. Eine Vorlagenadministration bereitet eine
  dedizierte Vorlage vor.
- Verwende einen freigegebenen Antragstellernamen. `CN=Yeti TSA`,
  `ca01.example.test` und die folgenden CA-Namen sind Beispiele, keine
  ermittelten Werte der Betriebsumgebung.
- Die ausstehende Anfrage und der Maschinenschlüssel bleiben bis zum Abschluss
  der Ausstellung auf dem TSA-Host. Das Kopieren der CSR zur CA überträgt
  keinen privaten Schlüssel.

Erstelle auf dem TSA-Host ein neues Arbeitsverzeichnis:

```powershell
New-Item -ItemType Directory -Path C:\TsaEnrollment -ErrorAction Stop
Set-Location C:\TsaEnrollment
```

Existiert das Verzeichnis bereits, verwende ein neues dediziertes Verzeichnis,
statt einen früheren Antrag zu überschreiben. Die folgenden Antragstellerbefehle
werden dort ausgeführt.

## 3. Anfrage mit Maschinenschlüssel erstellen

Speichere den folgenden Text unverändert mit einem ASCII-Texteditor als
`C:\TsaEnrollment\tsa.inf`. Passe den Subject an die freigegebene TSA-Identität
an. Die INF gilt für beide CA-Typen und enthält bewusst keinen Vorlagennamen.

```ini
[Version]
Signature = "$Windows NT$"

[NewRequest]
Subject = "CN=Yeti TSA"
FriendlyName = "Yeti TSA signing"
RequestType = PKCS10
MachineKeySet = TRUE
Exportable = FALSE
ExportableEncrypted = FALSE
ProviderName = "Microsoft Software Key Storage Provider"
ProviderType = 0
KeyAlgorithm = RSA
KeyLength = 3072
KeySpec = 0
KeyUsage = 0x80
KeyUsageProperty = NCRYPT_ALLOW_SIGNING_FLAG
HashAlgorithm = SHA256
SMIME = FALSE
UserProtected = FALSE
UseExistingKeySet = FALSE

[Extensions]
2.5.29.19 = "{text}CA=FALSE"
2.5.29.37 = "{text}1.3.6.1.5.5.7.3.8"
Critical = 2.5.29.37
```

Erzeuge und prüfe die Anfrage **auf dem TSA-Host**:

```powershell
certreq.exe -new -machine .\tsa.inf .\tsa.req
if ($LASTEXITCODE -ne 0) { throw 'TSA request creation failed.' }
certutil.exe -dump .\tsa.req
if ($LASTEXITCODE -ne 0) { throw 'TSA request inspection failed.' }
```

`MachineKeySet = TRUE` und `-machine` wählen den Maschinenschlüsselkontext.
`KeySpec = 0` passt zum gewählten CNG-Provider. `KeyUsageProperty` beschränkt den
Schlüssel auf Signaturen; die Exporteinstellungen untersagen den
Schlüsselexport. `Critical = 2.5.29.37` fordert eine kritische EKU an.

Das Ergebnis ist eine PKCS-#10-CSR (`tsa.req`) und eine ausstehende Anfrage im
Maschinenkontext mit lokal gespeichertem privaten Schlüssel. Die CSR enthält
keinen privaten Schlüssel. Das TSA-Signaturzertifikat benötigt keinen DNS-SAN
des HTTPS-Endpunkts; HTTPS verwendet ein anderes Zertifikat.

Wähle jetzt **einen** der folgenden CA-Abläufe. Erzeuge keinen weiteren
Schlüssel, solange die ursprüngliche Anfrage aussteht.

## 4. Standalone-CA

### CSR einreichen

Ersetze auf dem TSA-Host den CA-Konfigurationsnamen durch den tatsächlichen
Wert `CAHostName\CAName`:

```powershell
$ca = 'ca01.example.test\Example Standalone Issuing CA'
certreq.exe -submit -config $ca .\tsa.req .\tsa.cer
```

Füge **kein** `CertificateTemplate` hinzu: Standalone-CAs verwenden keine
Vorlagen. Die Standardrichtlinie hält Anträge zunächst ausstehend.
Notiere die **Anforderungs-ID (Request ID)** und prüfe den Status. Eine
ausstehende Antwort ist noch kein ausgestelltes Zertifikat und kann einen
Exitcode ungleich null liefern. Bei anderen Fehlern endet der Ablauf bis zur
Klärung des Fehlers.

Bei einer Offline-CA oder fehlender CA-Verbindung wird nur `tsa.req` über den
freigegebenen Weg übertragen. Die CA-Verwaltung kann sie auf einem verbundenen
Verwaltungsrechner oder über **Zertifizierungsstelle > Alle Aufgaben >
Neue Anforderung einreichen** übermitteln. Nur das öffentliche ausgestellte
Zertifikat geht an den TSA-Host zurück; der private Schlüssel bleibt dort.

### Auf der CA prüfen und ausstellen

Eine berechtigte Zertifikatsverwaltung öffnet `certsrv.msc`, verbindet sich mit
der ausstellenden CA und sucht die notierte ID unter **Ausstehende Anforderungen**.

1. Antragsteller, freigegebenen Subject, RSA-Schlüsselgrösse, reine
   Signaturverwendung, Endzertifikatsstatus und ausschliesslich kritische
   Time-Stamping-EKU prüfen.
2. Bestätigen, dass die CA-Ausstellungsrichtlinie genau dieses Profil erlaubt.
   Angefragte CSR-Erweiterungen garantieren nicht den Inhalt des ausgestellten
   Zertifikats.
3. Die geprüfte Anfrage auswählen und **Alle Aufgaben > Ausstellen** ausführen.

Diese Anleitung erfordert weder eine CA-weite Lockerung der Richtlinien noch
eine automatische Freigabe. Entfernt oder verändert die CA eine erforderliche
Erweiterung, muss die CA-Administration das freigegebene Ausstellungsprofil
korrigieren und einen passenden Ersatz ausstellen; die TSA-Prüfung bleibt aktiv.

### Ausgestelltes Zertifikat abholen

Verwende nach der Freigabe die tatsächliche Request ID auf dem TSA-Host:

```powershell
$requestId = Read-Host 'Issued Request ID'
certreq.exe -retrieve -config $ca $requestId .\tsa.cer
if ($LASTEXITCODE -ne 0) { throw 'TSA certificate retrieval failed.' }
```

Bei Offline-Registrierung wird das ausgestellte Zertifikat auf CA-Seite als
öffentliche `.cer`-Datei abgeholt oder exportiert und nach
`C:\TsaEnrollment\tsa.cer` übertragen. Hat die ursprüngliche Einreichung
`tsa.cer` bereits ausgestellt und gespeichert, entfällt das Abholen.
Weiter geht es mit [Installation und Prüfung](#6-zertifikat-installieren-und-prüfen).

## 5. Enterprise-CA

### Dedizierte Maschinenzertifikatvorlage vorbereiten

Eine Vorlagenadministration öffnet `certtmpl.msc` und dupliziert eine geeignete
**Computervorlage**, beispielsweise **Computer**, statt eine integrierte Vorlage
zu bearbeiten. Für das Duplikat gelten die folgenden Einstellungen; die
Oberflächenbezeichnungen hängen von der Windows-Sprache ab.

| Vorlagenbereich | Einstellungen |
|---|---|
| Kompatibilität | CA- und Empfängerstufen mit CNG/KSP-Unterstützung, beispielsweise Windows Server 2016 und Windows 10 / Windows Server 2016, sofern alle Beteiligten sie unterstützen |
| Allgemein | Anzeigename `Yeti TSA Signing`; interner Vorlagenname `YetiTsaSigning`; Gültigkeit und Erneuerungszeitraum gemäss CA-Richtlinie |
| Anforderungsverarbeitung | Zweck **Signatur**; Export und Archivierung privater Schlüssel deaktiviert; keine interaktiven Schlüsselabfragen für den Dienst |
| Kryptografie | **Schlüsselspeicheranbieter / Key Storage Provider**, RSA, mindestens 3072 Bit; Provider auf **Microsoft Software Key Storage Provider** beschränken |
| Antragstellername | **Informationen werden in der Anforderung angegeben / Supply in the request**, passend zum freigegebenen Subject in `tsa.inf` |
| Erweiterungen: Anwendungsrichtlinien | Alle geerbten Zwecke entfernen; nur **Zeitstempel / Time Stamping**, OID `1.3.6.1.5.5.7.3.8`, hinzufügen und **Diese Erweiterung als kritisch markieren / Make this extension critical** aktivieren |
| Erweiterungen: Schlüsselverwendung | Nur **Digitale Signatur**; keine Schlüsselverschlüsselung, Zertifikats- oder CRL-Signatur |
| Erweiterungen: Basiseinschränkungen | Endzertifikat, keine CA |
| Ausstellungsvoraussetzungen | **Genehmigung von Zertifikatverwaltungsstelle / CA certificate manager approval** für kontrollierte TSA-Registrierung verlangen |
| Sicherheit | **Lesen** und **Registrieren / Enroll** nur für berechtigte Registrierungsidentitäten; kein pauschales Autoenroll; die ausstellende CA behält **Lesen** |

Da die Vorlage einen angegebenen Subject erlaubt, bilden Registrierungsrechte
und Freigabe eine Sicherheitsgrenze. Für `certreq -submit` unten muss das
tatsächlich einreichende Konto berechtigt sein. Ein Maschinenschlüsselspeicher
macht dieses Konto nicht automatisch zum Computerkonto. Bei der
Computerregistrierung über MMC benötigt das Computerkonto die passenden
Registrierungsrechte.

Veröffentliche das Duplikat auf der ausstellenden CA mit `certsrv.msc`:
**Zertifikatvorlagen > Neu > Auszustellende Zertifikatvorlage > Yeti TSA Signing**.
Warte die AD-Replikation ab.

> [!IMPORTANT]
> Die Vorlage bestimmt das ausgestellte Zertifikat. Entscheidend ist die
> ausgestellte **EKU-Erweiterung `2.5.29.37`** einschliesslich Kritisch-Flag,
> nicht nur der Vorlagenname oder die separate Microsoft-Erweiterung für
> Anwendungsrichtlinien.

### Mit internem Vorlagennamen einreichen

Auf dem TSA-Host mit der Anfrage aus
[Abschnitt 3](#3-anfrage-mit-maschinenschlüssel-erstellen):

```powershell
$ca = 'ca01.example.test\Example Enterprise Issuing CA'
certreq.exe -submit -config $ca -attrib 'CertificateTemplate:YetiTsaSigning' .\tsa.req .\tsa.cer
```

Verwende den **internen Vorlagennamen**, nicht den Anzeigenamen. Notiere die
Request ID. Bei aktivierter Verwaltungsfreigabe ist die Antwort ausstehend und
noch kein ausgestelltes Zertifikat; dieser Status kann einen Exitcode ungleich
null liefern. Andere Fehler müssen vor dem Fortfahren behoben werden.

Die berechtigte Zertifikatsverwaltung prüft die Anfrage in `certsrv.msc` unter
**Ausstehende Anforderungen** und wählt nach Freigabe **Alle Aufgaben >
Ausstellen**. Hole sie anschliessend auf dem TSA-Host ab:

```powershell
$requestId = Read-Host 'Issued Request ID'
certreq.exe -retrieve -config $ca $requestId .\tsa.cer
if ($LASTEXITCODE -ne 0) { throw 'TSA certificate retrieval failed.' }
```

Erlaubte die CA-Richtlinie bereits eine sofortige Ausstellung und wurde
`tsa.cer` gespeichert, entfällt das Abholen. Lokale Administratorrechte allein
erfüllen weder Vorlagenregistrierungs- noch CA-Freigabeberechtigungen.

## 6. Zertifikat installieren und prüfen

Prüfe bei beiden CA-Typen zürst das **ausgestellte** öffentliche Zertifikat:

```powershell
certutil.exe -dump .\tsa.cer
if ($LASTEXITCODE -ne 0) { throw 'Issued certificate inspection failed.' }
```

Vergleiche Subject, Schlüsselgrösse, EKU-Kritisch-Flag, ausschliesslich erlaubte
EKU-OID, `digitalSignature`, Endzertifikatsstatus und Gültigkeit mit
[dem Profil](#1-zertifikatsprofil). Bei Abweichungen wird die Ausstellung
korrigiert, bevor das Zertifikat verwendet wird.

Akzeptiere es in einer erhöhten Sitzung **auf demselben TSA-Host, der die
Anfrage erzeugt hat**:

```powershell
certreq.exe -accept -machine .\tsa.cer
if ($LASTEXITCODE -ne 0) { throw 'Machine-context certificate installation failed.' }
certlm.msc
```

Das Zertifikat muss unter **Zertifikate (Lokaler Computer) > Eigene Zertifikate >
Zertifikate** mit zugeordnetem privaten Schlüssel erscheinen. `certmgr.msc`
zeigt den aktuellen Benutzerspeicher und ist für diesen Ablauf nicht die
richtige Konsole. Ein reiner `.cer`-Import auf einem anderen Rechner überträgt
keinen privaten Schlüssel.

Kopiere den SHA-1-Thumbprint aus den Details des ausgestellten Zertifikats,
ersetze den Platzhalter und prüfe den Maschinenspeicher:

```powershell
$thumbprint = ('<TSA-CERTIFICATE-THUMBPRINT>' -replace '\s', '').ToUpperInvariant()
$certificate = Get-Item -LiteralPath "Cert:\LocalMachine\My\$thumbprint" -ErrorAction Stop
$certificate | Format-List Subject, Thumbprint, NotBefore, NotAfter, HasPrivateKey
$certificate.Extensions |
    Where-Object { $_.Oid.Value -eq '2.5.29.37' } |
    Format-List Critical, EnhancedKeyUsages
```

Erwartet werden `HasPrivateKey = True`, `Critical = True` und genau eine EKU
ausschliesslich mit `1.3.6.1.5.5.7.3.8`. Der SHA-1-Thumbprint identifiziert das
Zertifikat; er wählt nicht SHA-1 als Signaturalgorithmus.

Der paketierte [Installer](tools/Install-YetiTsa.ps1) enthält dieselbe
Eignungsprüfung wie der Installationsablauf. Dot-Sourcing lädt seine Funktionen,
ohne eine Installation auszuführen:

```powershell
. 'C:\Packages\yeti-time-stamping\Install-YetiTsa.ps1'
if (-not (Test-YetiCertificate -Certificate $certificate -Purpose TSA)) {
    throw 'The installed machine certificate does not meet the TSA requirements.'
}
```

Diese Hilfsfunktion validiert das Profil und die Zuordnung des privaten Schlüssels,
nicht das Vertrauen in die Zertifikatskette oder den tatsächlichen
Schlüsselzugriff des Serverdienstes. Bei der Auswahl verlangt der Installer
zusätzlich eine gültige, im Maschinenkontext vertrauenswürdige TSA-Kette.

## 7. Server und Schlüsselrechte konfigurieren

Übergib den geprüften TSA-Thumbprint bei einer **Neuinstallation** an den
Installer:

```powershell
Set-Location C:\Packages\yeti-time-stamping
.\Install-YetiTsa.ps1 -TsaCertificateThumbprint $thumbprint
```

Der interaktive Installer konfiguriert auch das separat erforderliche
HTTPS-Zertifikat, die Policy-OID und die Zeitquellen. Voraussetzungen und
Vorschauoptionen beschreibt die [Installationsanleitung](readme-de.md#6-installation).
Der Installer gibt der Server-Dienst-SID Zugriff auf unterstützte
TSA-/TLS-Schlüssel; der Monitor erhält keinen privaten Schlüsselzugriff.

Füge bei einer **bestehenden Installation oder Zertifikatsrotation** diese
Felder in das vorhandene `Timestamping`-Objekt der bereitgestellten
Serverkonfiguration ein:

```json
{
  "CertificateThumbprint": "<TSA-CERTIFICATE-THUMBPRINT>",
  "CertificateStoreName": "My",
  "CertificateStoreLocation": "LocalMachine"
}
```

Ersetze den Platzhalter und erhalte die anderen Einstellungen einschliesslich
eigener Policy-OID und Clock-Attestation-Konfiguration. Die Quell-JSON wählt bereits
`LocalMachine\My`; ihr leerer Thumbprint muss noch auf das ausgestellte TSA-Zertifikat zeigen.

Der Installer-Updatepfad erhält Konfiguration und vorhandene Schlüssel-ACLs.
Er vergibt bei Rotation keine Rechte für einen neu ausgewählten Schlüssel.
Bei bereits installiertem Serverdienst:

1. Öffne `certlm.msc`, suche das TSA-Zertifikat unter **Eigene Zertifikate >
   Zertifikate** und wähle **Alle Aufgaben > Private Schlüssel verwalten**.
2. Wähle den lokalen Computer als Suchpfad und erteile
   **`NT SERVICE\Yeti.TimeStamping.Server`** **Lesen** für diesen Schlüssel.
   Erhalte notwendige vorhandene System-/Administratorrechte.
3. Weder Monitor noch `Everyone` oder das allgemeine `LocalService`-Konto
   erhalten Zugriff. Die Server-Dienst-SID muss wie bei Installerinstallation
   aktiviert sein.
4. Starte den Server nach Änderung von Thumbprint oder Schlüsselrechten neu:

   ```powershell
   Restart-Service -Name Yeti.TimeStamping.Server -ErrorAction Stop
   ```

Prüfe eine echte RFC-3161-Anfrage mit dem [Schnellstart](readme-de.md#3-schnellstart)
und lies das Windows-Ereignisprotokoll **Anwendung**. Erfolgreicher
Administratorschlüsselzugriff, eine sichtbare Statusseite oder HTTP 200 allein
belegen keine Ausstellung durch den Dienst.

## 8. Vertrauen, Erneuerung und Fehlerbehebung

### Zertifikatskette und Vertrauen

Beide CA-Typen bilden eine **private PKI**, nicht automatisch öffentliches
Vertrauen. Das verifizierte Root-CA-Zertifikat gehört in die passenden Speicher
**Vertrauenswürdige Stammzertifizierungsstellen**, Zwischen-CA-Zertifikate in
**Zwischenzertifizierungsstellen** auf TSA-Host und prüfenden Clients.
Auf dem TSA-Host sind die Speicher des **lokalen Computers** erforderlich, nicht
nur die des angemeldeten Administrators: Der Installer verwendet die Maschinen-Kettenprüfung.
CA-Fingerabdrücke werden über einen freigegebenen unabhängigen Kanal
verifiziert. Das TSA-Endzertifikat ist kein Stammzertifikat.

Soweit die Netzwerkrichtlinie AIA-/CRL-Zugriff erlaubt, lassen sich Kette und
Sperrinformationsabruf separat prüfen:

```powershell
Set-Location C:\TsaEnrollment
certutil.exe -verify -urlfetch .\tsa.cer
if ($LASTEXITCODE -ne 0) { throw 'Certificate chain or revocation validation failed.' }
```

Der Installer prüft TSA-Kette und Sperrstatus vor Installation oder Update;
ohne zwischengespeicherte Informationen müssen CRL-/OCSP-Endpunkte erreichbar sein.
Fehler wie `UntrustedRoot`, `PartialChain`, `Revoked` oder
`RevocationStatusUnknown` schliessen einen Kandidaten auch bei explizitem Thumbprint aus.
Diese Vorprüfung führt keine laufende Sperrüberwachung im Server ein.
Auch die obige Diagnose kann Zertifikatsverteilpunkte kontaktieren. Bei `certReq=true` enthalten
TSA-Antworten das TSA-Endzertifikat, nicht automatisch die gesamte CA-Kette.
Ein AD-CS-Zertifikat macht den Dienst nicht zum qualifizierten Vertrauensdienst.

### Erneuerung

Beantrage vor Ablauf einen Ersatz mit neuem Maschinenschlüssel in einem neuen
Arbeitsverzeichnis. Prüfe das ausgestellte Profil, bereite den Zugriff der
Server-Dienst-SID auf den neuen Schlüssel vor, aktualisiere den Thumbprint und
starte den Server neu. Öffentliche historische Ketten bleiben gemäss Richtlinie
für Verifikation verfügbar; ein nicht exportierbarer Softwareschlüssel ist
weder ein HSM noch eine portable PFX-Sicherung.

### Häufige Fehler

| Symptom | Ursache und Abhilfe |
|---|---|
| Nur in `certmgr.msc` sichtbar | Falscher Speicherkontext; Anfrage auf dem TSA-Host mit `MachineKeySet=TRUE` erzeugen und mit `-machine` akzeptieren |
| Zertifikat ohne privaten Schlüssel | Falscher Host/Kontext, fehlende ausstehende Anfrage/Schlüssel oder reiner öffentlicher Import; die ursprüngliche Maschinenanfrage suchen, statt einen Schlüssel zu exportieren oder eine Ersatzzuordnung zu erfinden |
| EKU nichtkritisch oder mit weiteren Zwecken | CA-Profil/Vorlage korrigieren und Ersatz beantragen; Serverprüfungen nicht abschalten |
| Vorlage nicht unterstützt oder Zugriff verweigert | Internen Vorlagennamen, CA-Veröffentlichung, AD-Replikation, CA-Lesezugriff und Lesen/Registrieren des tatsächlich einreichenden Kontos prüfen |
| Anfrage bleibt ausstehend | Berechtigte Zertifikatsverwaltung muss die notierte Request ID prüfen und ausstellen |
| Administrator kann signieren, der Dienst nicht | Schlüsselrecht der genauen Server-Dienst-SID und konfigurierten Thumbprint prüfen; Dienstereignisse auswerten |
| Schlüsselzugriff mit anderem Provider schlägt fehl | Automatische Installer-ACLs unterstützen Microsoft Software KSP und dateibasierte RSA-CSP-Schlüssel, auch Microsoft-RSA-SChannel-Schlüssel über einen CNG-Adapter. Der Schlüssel muss im Maschinenkontext liegen; Administratorrechte machen aus einem Benutzerschlüssel keinen Maschinenschlüssel. Andere HSM-/Providerbereitstellungen benötigen separate Rechte |
| Ketten- oder Sperrprüfung schlägt fehl | Verifizierte Vertrauensanker, Zwischenzertifikate, Gültigkeit und AIA-/CDP-Erreichbarkeit prüfen; Vertrauensfehler nicht umgehen |
| Installer überspringt ein nicht vertrauenswürdiges TSA-Zertifikat | Gemeldeten Kettenstatus auswerten, verifizierte CA-Kette im lokalen Computerspeicher bereitstellen und bei Bedarf CRL-/OCSP-Zugriff wiederherstellen |

## 9. Referenzen

- [Microsoft: certreq- und INF-Referenz](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/certreq_1)
- [Microsoft: Zertifikate mit der Zertifikate-MMC beantragen und erneuern](https://learn.microsoft.com/en-us/windows-server/identity/ad-cs/request-renew-certificates-certificates-mmc)
- [Microsoft: Zertifikatvorlagen einer Enterprise-CA verwalten](https://learn.microsoft.com/en-us/windows-server/identity/ad-cs/manage-certificate-templates)
- [Microsoft: Ausstehende Anforderungen prüfen und ausstellen](https://learn.microsoft.com/en-us/windows-server/identity/ad-cs/review-dispose-pending-certificate-requests)
- [Microsoft: Kritische Erweiterungen aus Zertifikatvorlagen](https://learn.microsoft.com/en-us/openspecs/windows_protocols/ms-wcce/5c5b630c-4da9-4f37-bf43-067e1491520e)
- [RFC 3161, Abschnitt 2.3: TSA-Schlüssel und Zertifikatsanforderungen](https://www.rfc-editor.org/rfc/rfc3161#section-2.3)
- [Entwicklerhandbuch](developer.md) und [Code-Referenz](code-map.md)
