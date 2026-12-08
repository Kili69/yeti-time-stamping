# TSA certificates with Windows AD CS

[**English**](README-TSA-CERTIFICATES.md) | [Deutsch](readme-tsa-certificates-de.md)

This guide creates a dedicated RFC 3161 TSA signing certificate for
yeti-time-stamping using an existing **Windows Active Directory Certificate
Services (AD CS)** standalone or enterprise certification authority (CA).
Both workflows generate the private key on the TSA host in the **machine
context** and install the certificate in **`LocalMachine\My`**.

This is not a CA installation guide. A standalone CA is an AD CS CA without
certificate templates, not a self-signed TSA certificate. The TSA signing
certificate is separate from the HTTPS certificate and the client's code-signing
certificate.

## Contents

1. [Certificate profile](#1-certificate-profile)
2. [Preparation](#2-preparation)
3. [Create the machine-key request](#3-create-the-machine-key-request)
4. [Standalone CA](#4-standalone-ca)
5. [Enterprise CA](#5-enterprise-ca)
6. [Install and validate the certificate](#6-install-and-validate-the-certificate)
7. [Configure the server and key permissions](#7-configure-the-server-and-key-permissions)
8. [Trust, renewal and troubleshooting](#8-trust-renewal-and-troubleshooting)
9. [References](#9-references)

## 1. Certificate profile

The issued certificate must meet the server's
[certificate rules](src/Yeti.TimeStamping.Server/Signing.cs), not just the values
requested in a CSR.

| Property | Required profile |
|---|---|
| Store | Local computer, Personal: `Cert:\LocalMachine\My` |
| Key | Dedicated RSA key, at least 2048 bits; these examples use 3072 bits |
| Provider | `Microsoft Software Key Storage Provider` (CNG), supported by the installer |
| Exportability | Non-exportable; no PFX transfer or private-key archival in this workflow |
| Key Usage | `digitalSignature` (`0x80`) |
| Enhanced Key Usage | Exactly one EKU extension (`2.5.29.37`), **critical**, containing only `id-kp-timeStamping` (`1.3.6.1.5.5.7.3.8`) |
| Basic Constraints | End-entity certificate, not a CA (`CA=FALSE`) |
| Validity | Currently valid; the CA determines the issued validity period |
| Private-key access | The server service needs access; the clock monitor does not |

> [!IMPORTANT]
> A noncritical EKU or additional purposes such as Server Authentication, Client
> Authentication or Code Signing make the certificate unsuitable. Use the exact
> RFC 3161 OID above, not a similarly named Microsoft-specific timestamp OID.
> The TSA policy OID configured in `Timestamping.PolicyOid` is a separate value;
> it is not the Time Stamping EKU.

## 2. Preparation

- Use the **actual TSA host** and an elevated Windows PowerShell 5.1 or
  PowerShell 7 session for request creation and certificate acceptance.
- The CA must be operational and authorized to issue this certificate profile.
  CA administration and certificate approval require their respective delegated
  permissions; local administrator rights on the TSA host do not grant them.
- For the enterprise workflow, the example uses domain enrollment with access to
  AD DS and the issuing enterprise CA. A template administrator prepares a
  dedicated template.
- Use an approved subject name. `CN=Yeti TSA`, `ca01.example.test` and the CA
  names below are examples, not discovered environment values.
- Keep the TSA host's pending request and machine key until issuance completes.
  Copying a CSR to the CA does not move its private key.

Create a new working directory on the TSA host:

```powershell
New-Item -ItemType Directory -Path C:\TsaEnrollment -ErrorAction Stop
Set-Location C:\TsaEnrollment
```

If that directory already exists, use a new dedicated directory instead of
overwriting an earlier enrollment. Run subsequent requester commands there.

## 3. Create the machine-key request

Save the following literal text as `C:\TsaEnrollment\tsa.inf`, using an ASCII
text editor. Adjust the subject to the approved TSA identity.
The same INF works for both CA types; it deliberately contains no template name.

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

Generate and inspect the request **on the TSA host**:

```powershell
certreq.exe -new -machine .\tsa.inf .\tsa.req
if ($LASTEXITCODE -ne 0) { throw 'TSA request creation failed.' }
certutil.exe -dump .\tsa.req
if ($LASTEXITCODE -ne 0) { throw 'TSA request inspection failed.' }
```

`MachineKeySet = TRUE` and `-machine` select the machine key context.
`KeySpec = 0` is appropriate for the selected CNG provider. `KeyUsageProperty`
limits the key to signing, and the export settings prohibit key export.
`Critical = 2.5.29.37` requests a critical EKU.

The result is a PKCS #10 CSR (`tsa.req`) and a machine-context pending request
with its locally stored private key. The CSR contains no private key. A TSA
signing certificate does not need the HTTPS endpoint's DNS SAN; HTTPS uses a
different certificate.

Continue with **one** of the following CA workflows. Do not generate another key
while the original request is pending.

## 4. Standalone CA

### Submit the CSR

On the TSA host, replace the CA configuration string with the actual
`CAHostName\CAName`:

```powershell
$ca = 'ca01.example.test\Example Standalone Issuing CA'
certreq.exe -submit -config $ca .\tsa.req .\tsa.cer
```

Do **not** add `CertificateTemplate`: standalone CAs do not use templates.
The default standalone policy holds requests pending. Record the **Request ID**
and check the disposition. A pending response is not an issued certificate and
may return a nonzero exit code. For any other failure, stop and resolve the error
before continuing.

For an offline CA or a host without CA connectivity, transfer only `tsa.req`
through the approved channel. The CA operator can submit it on a connected
management computer or through **Certification Authority > All Tasks >
Submit new request**. Return only the public issued certificate to the TSA host;
the private key remains on the TSA host.

### Review and issue on the CA

An authorized certificate manager opens `certsrv.msc`, connects to the issuing
CA and locates the recorded ID under **Pending Requests**.

1. Verify the requester, approved subject, RSA key size, signature-only usage,
   end-entity constraints and timestamp-only critical EKU.
2. Confirm that the CA's issuance policy permits this exact profile. A CSR's
   requested extensions are not a guarantee of the final certificate.
3. Select the reviewed request, then **All Tasks > Issue**.

No CA-wide policy relaxation or automatic approval is required by this guide.
If the CA omits or changes a required extension, its administrator must correct
the approved issuance profile and issue a conforming replacement; do not
weaken the TSA server's validation.

### Retrieve the issued certificate

After approval, use the actual Request ID on the TSA host:

```powershell
$requestId = Read-Host 'Issued Request ID'
certreq.exe -retrieve -config $ca $requestId .\tsa.cer
if ($LASTEXITCODE -ne 0) { throw 'TSA certificate retrieval failed.' }
```

For offline enrollment, retrieve or export the issued certificate on the CA
side as a public `.cer` file and transfer it to `C:\TsaEnrollment\tsa.cer`.
If the original submission already issued and saved `tsa.cer`, retrieval is
unnecessary. Continue with [installation and validation](#6-install-and-validate-the-certificate).

## 5. Enterprise CA

### Prepare a dedicated machine-certificate template

A template administrator opens `certtmpl.msc` and duplicates a suitable
**computer** template, such as **Computer**, rather than editing a built-in
template. Configure the duplicate as follows; UI labels vary by Windows language.

| Template area | Settings |
|---|---|
| Compatibility | CA and recipient levels supporting CNG/KSP, for example Windows Server 2016 and Windows 10 / Windows Server 2016, if all participants support them |
| General | Display name `Yeti TSA Signing`; template short name `YetiTsaSigning`; validity and renewal periods according to CA policy |
| Request Handling | Purpose **Signature**; private-key export and archival disabled; no interactive private-key prompts for the service |
| Cryptography | **Key Storage Provider**, RSA, minimum 3072 bits; restrict providers to **Microsoft Software Key Storage Provider** |
| Subject Name | **Supply in the request**, matching the approved subject in `tsa.inf` |
| Extensions: Application Policies | Remove all inherited purposes; add only **Time Stamping**, OID `1.3.6.1.5.5.7.3.8`, and select **Make this extension critical** |
| Extensions: Key Usage | **Digital signature** only; no key encipherment, certificate signing or CRL signing |
| Extensions: Basic Constraints | End entity, not a CA |
| Issuance Requirements | Require **CA certificate manager approval** for controlled TSA enrollment |
| Security | **Read** and **Enroll** only for the authorized enrollment identities; no broad Autoenroll grant; the issuing CA must retain **Read** |

Because the template permits a supplied subject, its enrollment permissions and
approval step are security boundaries. For the `certreq -submit` workflow below,
authorize the account that actually submits the request. Machine key storage does
not, by itself, make that account the computer account. For MMC computer
enrollment, the computer account needs the applicable enrollment permissions.

Publish the duplicate on the issuing CA using `certsrv.msc`:
**Certificate Templates > New > Certificate Template to Issue > Yeti TSA Signing**.
Allow AD replication before enrollment.

> [!IMPORTANT]
> The template controls the final certificate. Verify the issued **Enhanced Key
> Usage extension `2.5.29.37`**, including its critical flag, not just the template
> name or Microsoft's separate Application Policies extension.

### Submit with the template short name

On the TSA host, using the request from [section 3](#3-create-the-machine-key-request):

```powershell
$ca = 'ca01.example.test\Example Enterprise Issuing CA'
certreq.exe -submit -config $ca -attrib 'CertificateTemplate:YetiTsaSigning' .\tsa.req .\tsa.cer
```

Use the template's **short name**, not its display name. Record the Request ID.
With manager approval enabled, the response is pending rather than an issued
certificate; a nonzero exit code is possible for that disposition. Other errors
must be resolved before proceeding.

The authorized certificate manager reviews the request in `certsrv.msc` under
**Pending Requests** and selects **All Tasks > Issue** after approval. Then
retrieve it on the TSA host:

```powershell
$requestId = Read-Host 'Issued Request ID'
certreq.exe -retrieve -config $ca $requestId .\tsa.cer
if ($LASTEXITCODE -ne 0) { throw 'TSA certificate retrieval failed.' }
```

If CA policy already permitted immediate issuance and `tsa.cer` was saved,
retrieval is unnecessary. Local administrator privileges alone do not satisfy
template enrollment or CA approval permissions.

## 6. Install and validate the certificate

For either CA type, inspect the **issued** public certificate first:

```powershell
certutil.exe -dump .\tsa.cer
if ($LASTEXITCODE -ne 0) { throw 'Issued certificate inspection failed.' }
```

Compare its subject, key size, EKU critical flag, only allowed EKU OID,
`digitalSignature`, end-entity status and validity with [the profile](#1-certificate-profile).
If they do not match, correct issuance before using the certificate.

Accept it **on the same TSA host that generated the request**, in an elevated
session:

```powershell
certreq.exe -accept -machine .\tsa.cer
if ($LASTEXITCODE -ne 0) { throw 'Machine-context certificate installation failed.' }
certlm.msc
```

The certificate must appear under **Certificates (Local Computer) > Personal >
Certificates** with a private-key association. `certmgr.msc` shows the current
user store and is not the correct console for this workflow. Importing only a
`.cer` on another machine does not bring its private key along.

Copy the issued certificate's SHA-1 thumbprint from its details, replace the
placeholder, and check the machine store:

```powershell
$thumbprint = ('<TSA-CERTIFICATE-THUMBPRINT>' -replace '\s', '').ToUpperInvariant()
$certificate = Get-Item -LiteralPath "Cert:\LocalMachine\My\$thumbprint" -ErrorAction Stop
$certificate | Format-List Subject, Thumbprint, NotBefore, NotAfter, HasPrivateKey
$certificate.Extensions |
    Where-Object { $_.Oid.Value -eq '2.5.29.37' } |
    Format-List Critical, EnhancedKeyUsages
```

Expected: `HasPrivateKey = True`, `Critical = True`, exactly one EKU containing
only `1.3.6.1.5.5.7.3.8`. The SHA-1 thumbprint identifies the certificate; it does
not select SHA-1 as its signing algorithm.

The packaged [installer](tools/Install-YetiTsa.ps1) provides the same suitability
check used during installation. Dot-sourcing loads its functions without running
an installation:

```powershell
. 'C:\Packages\yeti-time-stamping\Install-YetiTsa.ps1'
if (-not (Test-YetiCertificate -Certificate $certificate -Purpose TSA)) {
    throw 'The installed machine certificate does not meet the TSA requirements.'
}
```

This helper validates the profile and private-key association, not certificate
chain trust or the server service's actual ability to open the key. The installer
additionally requires a valid machine-trusted TSA chain during selection.

## 7. Configure the server and key permissions

For a **new installation**, pass the verified TSA thumbprint to the installer:

```powershell
Set-Location C:\Packages\yeti-time-stamping
.\Install-YetiTsa.ps1 -TsaCertificateThumbprint $thumbprint
```

The interactive installer also configures the separately required HTTPS
certificate, policy OID and time sources. Follow the
[installation guide](README.md#6-installation) for prerequisites and preview
options. The installer grants the server service SID access to supported TSA/TLS
keys; the monitor does not receive private-key access.

For an **existing installation or certificate rotation**, merge these fields
into the deployed server's existing `Timestamping` object:

```json
{
  "CertificateThumbprint": "<TSA-CERTIFICATE-THUMBPRINT>",
  "CertificateStoreName": "My",
  "CertificateStoreLocation": "LocalMachine"
}
```

Replace the placeholder; preserve the other settings, including the operator's
policy OID and clock-attestation configuration. The source JSON already selects
`LocalMachine\My`, but its empty thumbprint still needs the issued TSA certificate.

The installer update path preserves configuration and existing key ACLs. It does
not grant access to a newly selected key during rotation. With the server
service already installed:

1. Open `certlm.msc`, locate the TSA certificate under **Personal > Certificates**,
   then select **All Tasks > Manage Private Keys**.
2. Select the local computer as the location and grant
   **`NT SERVICE\Yeti.TimeStamping.Server`** **Read** access to that key.
   Preserve necessary existing system/administrator permissions.
3. Do not grant the monitor, `Everyone`, or the general `LocalService` account
   access. The server's service SID must be enabled, as it is by the installer.
4. Restart the server after changing the thumbprint or key permissions:

   ```powershell
   Restart-Service -Name Yeti.TimeStamping.Server -ErrorAction Stop
   ```

Verify a genuine RFC 3161 request using the [quick start](README.md#3-quick-start)
and review the Windows Application event log. Successful administrator access
to the key, a visible status page or HTTP 200 alone does not prove issuance by
the service.

## 8. Trust, renewal and troubleshooting

### Certificate chain and trust

Both CA types create a **private PKI**, not automatically public trust.
Distribute the verified root CA certificate to the appropriate **Trusted Root
Certification Authorities** stores and intermediate CA certificates to
**Intermediate Certification Authorities** on the TSA host and relying clients.
On the TSA host, use the **Local Computer** stores, not just the signed-in
administrator's stores: installer selection uses the machine chain engine.
Verify CA fingerprints through an approved independent channel. The TSA leaf is
not a root certificate.

Where network policy permits AIA/CRL access, inspect chain and revocation
retrieval separately:

```powershell
Set-Location C:\TsaEnrollment
certutil.exe -verify -urlfetch .\tsa.cer
if ($LASTEXITCODE -ne 0) { throw 'Certificate chain or revocation validation failed.' }
```

The installer validates the TSA chain and revocation status before installation
or update; CRL/OCSP endpoints must be reachable when information is not cached.
Failures such as `UntrustedRoot`, `PartialChain`, `Revoked` or
`RevocationStatusUnknown` exclude a candidate, even with an explicit thumbprint.
This preflight does not add continuous revocation monitoring to the running server.
The diagnostic above can also contact certificate distribution endpoints. With `certReq=true`,
TSA replies include the TSA leaf, not automatically the complete CA chain.
An AD CS-issued certificate does not make the service a qualified trust service.

### Renewal

Enroll a replacement with a new machine key before expiry, using a new working
directory. Validate the issued profile, prepare server-SID access to the new key,
update the thumbprint and restart the server. Keep public historical chains
available for verification according to policy; a non-exportable software key
is not an HSM and is not a portable PFX backup.

### Common failures

| Symptom | Cause and resolution |
|---|---|
| Only visible in `certmgr.msc` | Wrong store context; create the request on the TSA host with `MachineKeySet=TRUE` and accept with `-machine` |
| Certificate has no private key | Wrong host/context, a missing pending request/key, or a public-only import; locate the original machine request rather than exporting or inventing a replacement key association |
| EKU is noncritical or contains other purposes | Correct the CA profile/template and enroll a replacement; do not disable the server's checks |
| Template unsupported or access denied | Check the short name, CA publication, AD replication, CA Read access and the actual submitting identity's Read/Enroll permissions |
| Request remains pending | An authorized certificate manager must review and issue the recorded Request ID |
| Administrator can use the key, but signing fails as a service | Check the exact server-SID key permission and configured thumbprint; review service events |
| Key access fails with another provider | Automatic installer ACL handling supports the Microsoft software KSP and file-backed RSA CSP keys, including Microsoft RSA SChannel keys exposed through a CNG adapter. Keys must be machine-scoped; administrator rights do not turn user keys into machine keys. Arbitrary HSM/provider deployments require separate permissions |
| Chain or revocation verification fails | Check verified trust anchors, intermediate certificates, validity and AIA/CDP reachability; do not bypass trust errors |
| Installer skips an untrusted TSA certificate | Read its reported chain status; configure the verified CA chain in the Local Computer stores and restore CRL/OCSP access as needed |

## 9. References

- [Microsoft: certreq and INF reference](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/certreq_1)
- [Microsoft: request and renew certificates with Certificates MMC](https://learn.microsoft.com/en-us/windows-server/identity/ad-cs/request-renew-certificates-certificates-mmc)
- [Microsoft: manage enterprise CA certificate templates](https://learn.microsoft.com/en-us/windows-server/identity/ad-cs/manage-certificate-templates)
- [Microsoft: review and issue pending requests](https://learn.microsoft.com/en-us/windows-server/identity/ad-cs/review-dispose-pending-certificate-requests)
- [Microsoft: critical extension selection from certificate templates](https://learn.microsoft.com/en-us/openspecs/windows_protocols/ms-wcce/5c5b630c-4da9-4f37-bf43-067e1491520e)
- [RFC 3161, section 2.3: TSA key and certificate requirements](https://www.rfc-editor.org/rfc/rfc3161#section-2.3)
- [Developer guide](developer.md) and [code map](code-map.md)
