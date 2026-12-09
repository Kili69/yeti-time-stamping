#Requires -Version 5.1

<#
.SYNOPSIS
Erstellt direkt installierbare ZIP-Pakete fuer Windows x64 und ARM64.
.DESCRIPTION
Publiziert beide Dienste mit allen Abhaengigkeiten und .NET-Runtimes und legt
Install-YetiTsa.ps1, englische/deutsche READMEs und Zertifikatsanleitungen sowie
LICENSE bei. Nur der Build-Rechner benoetigt das
.NET-10-SDK. Auf dem Zielrechner werden weder SDK noch separat installierte
.NET-Runtimes benoetigt. Zertifikate und private Schluessel sind nicht enthalten.
.PARAMETER Runtime
Zielarchitekturen; standardmaessig win-x64 und win-arm64.
.PARAMETER OutputDirectory
Ausgabeverzeichnis fuer ZIP-Dateien ohne Versionsnummer im Namen.
Standard: release im Repository. Vorhandene Verzeichnisse sind erlaubt;
nach erfolgreichem Neubau wird das bisherige Architekturpaket ersetzt.
Aeltere versionierte ZIP-Dateien derselben Architektur werden danach geloescht.
Entpackte Zwischenstaende werden temporaer erstellt und danach entfernt.
.EXAMPLE
.\tools\New-YetiTsaPackage.ps1
Erstellt beide Architekturpakete.
.EXAMPLE
.\tools\New-YetiTsaPackage.ps1 -Runtime win-x64
Erstellt nur das x64-Paket im release-Verzeichnis.
.NOTES
Windows PowerShell 5.1 und PowerShell 7 unter Windows werden unterstuetzt.
Der Build benoetigt gegebenenfalls Zugriff auf NuGet fuer Pakete und Runtime-Packs.
#>
[CmdletBinding()]
param(
    [ValidateSet('win-x64', 'win-arm64')][string[]]$Runtime = @('win-x64', 'win-arm64'),
    [string]$OutputDirectory = (Join-Path (Split-Path $PSScriptRoot -Parent) 'release')
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) { throw 'Package creation requires Windows.' }
if ($Runtime.Count -eq 0 -or @($Runtime | Select-Object -Unique).Count -ne $Runtime.Count) {
    throw 'Select at least one runtime without duplicates.'
}
$root = Split-Path $PSScriptRoot -Parent
$output = [IO.Path]::GetFullPath([Environment]::ExpandEnvironmentVariables($OutputDirectory))
if ((Test-Path -LiteralPath $output) -and -not (Test-Path -LiteralPath $output -PathType Container)) {
    throw "OutputDirectory must be a directory: $output"
}
foreach ($component in @('Server', 'ClockMonitor')) {
    $project = Join-Path $root "src\Yeti.TimeStamping.$component"
    if ($output.StartsWith($project + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'OutputDirectory must be outside the application projects.'
    }
}
$dotnet = (Get-Command dotnet -CommandType Application -ErrorAction Stop).Source
. (Join-Path $PSScriptRoot 'Install-YetiTsa.ps1')
Add-Type -AssemblyName System.IO.Compression.FileSystem
$staging = Join-Path ([IO.Path]::GetTempPath()) ('YetiTsaPackage.' + [Guid]::NewGuid().ToString('N'))
if (Test-Path -LiteralPath $staging) { throw "Temporary package directory already exists: $staging" }

Push-Location $root
try {
    $sdk = & $dotnet --version
    if ($LASTEXITCODE -ne 0 -or $sdk -notmatch '^10\.') { throw 'The repository requires a compatible .NET 10 SDK.' }
    [IO.Directory]::CreateDirectory($output) | Out-Null
    [IO.Directory]::CreateDirectory($staging) | Out-Null
    foreach ($rid in $Runtime) {
        $package = Join-Path $staging "yeti-time-stamping-$rid"
        foreach ($component in @('Server', 'ClockMonitor')) {
            $project = Join-Path $root "src\Yeti.TimeStamping.$component\Yeti.TimeStamping.$component.csproj"
            $destination = Join-Path $package $component
            & $dotnet publish $project --configuration Release --runtime $rid --self-contained true `
                -p:PublishSingleFile=false -p:PublishTrimmed=false -p:UseAppHost=true --output $destination | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Publishing $component for $rid failed (exit code $LASTEXITCODE)." }
        }
        Get-YetiPackage $package -RequireSelfContained | Out-Null
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Install-YetiTsa.ps1') -Destination $package
        foreach ($document in @('README.md', 'readme-de.md', 'README-TSA-CERTIFICATES.md', 'readme-tsa-certificates-de.md', 'LICENSE')) {
            Copy-Item -LiteralPath (Join-Path $root $document) -Destination $package
        }
        $serverVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo(
            (Join-Path $package 'Server\Yeti.TimeStamping.Server.dll')).ProductVersion
        $monitorVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo(
            (Join-Path $package 'ClockMonitor\Yeti.TimeStamping.ClockMonitor.dll')).ProductVersion
        foreach ($version in @($serverVersion, $monitorVersion)) {
            if ([string]::IsNullOrWhiteSpace($version)) {
                throw 'Published component version is missing.'
            }
        }
        $archiveName = "yeti-time-stamping-$rid.zip"
        $archive = Join-Path $output $archiveName
        $stagedArchive = Join-Path $output ('.' + $archiveName + '.' + [Guid]::NewGuid().ToString('N') + '.tmp')
        try {
            [IO.Compression.ZipFile]::CreateFromDirectory($package, $stagedArchive, [IO.Compression.CompressionLevel]::Optimal, $false)
            if (Test-Path -LiteralPath $archive -PathType Leaf) {
                [IO.File]::Replace($stagedArchive, $archive, [NullString]::Value)
            }
            else {
                [IO.File]::Move($stagedArchive, $archive)
            }
        }
        finally {
            if (Test-Path -LiteralPath $stagedArchive) { Remove-Item -LiteralPath $stagedArchive -Force -ErrorAction Stop }
        }
        Get-ChildItem -LiteralPath $output -File -Filter "yeti-time-stamping-$rid-*.zip" |
            ForEach-Object { Remove-Item -LiteralPath $_.FullName -Force -ErrorAction Stop }
        [pscustomobject]@{ Runtime = $rid; ServerVersion = $serverVersion; ClockMonitorVersion = $monitorVersion; Archive = $archive }
    }
}
finally {
    Pop-Location
    if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction Stop }
}
