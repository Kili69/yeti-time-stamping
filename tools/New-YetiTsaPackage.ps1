#Requires -Version 5.1

<#
.SYNOPSIS
Erstellt direkt installierbare ZIP-Pakete fuer Windows x64 und ARM64.
.DESCRIPTION
Publiziert beide Dienste mit allen Abhaengigkeiten und .NET-Runtimes und legt
Install-YetiTsa.ps1, README.md sowie LICENSE bei. Nur der Build-Rechner benoetigt das
.NET-10-SDK. Auf dem Zielrechner werden weder SDK noch separat installierte
.NET-Runtimes benoetigt. Zertifikate und private Schluessel sind nicht enthalten.
.PARAMETER Runtime
Zielarchitekturen; standardmaessig win-x64 und win-arm64.
.PARAMETER OutputDirectory
Neues Ausgabeverzeichnis fuer entpackte Pakete und ZIP-Dateien.
Standard: artifacts\packages\<UTC-Zeitstempel> im Repository.
Vorhandene Verzeichnisse werden nicht ueberschrieben.
.EXAMPLE
.\tools\New-YetiTsaPackage.ps1
Erstellt beide Architekturpakete.
.EXAMPLE
.\tools\New-YetiTsaPackage.ps1 -Runtime win-x64 -OutputDirectory C:\Packages\yeti-time-stamping-Release
Erstellt nur das x64-Paket in einem neuen Verzeichnis.
.NOTES
Windows PowerShell 5.1 und PowerShell 7 unter Windows werden unterstuetzt.
Der Build benoetigt gegebenenfalls Zugriff auf NuGet fuer Pakete und Runtime-Packs.
#>
[CmdletBinding()]
param(
    [ValidateSet('win-x64', 'win-arm64')][string[]]$Runtime = @('win-x64', 'win-arm64'),
    [string]$OutputDirectory = (Join-Path (Split-Path $PSScriptRoot -Parent) ('artifacts\packages\' + [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssfffZ')))
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) { throw 'Package creation requires Windows.' }
if ($Runtime.Count -eq 0 -or @($Runtime | Select-Object -Unique).Count -ne $Runtime.Count) {
    throw 'Select at least one runtime without duplicates.'
}
$root = Split-Path $PSScriptRoot -Parent
$output = [IO.Path]::GetFullPath([Environment]::ExpandEnvironmentVariables($OutputDirectory))
if (Test-Path -LiteralPath $output) { throw "OutputDirectory must not exist: $output" }
foreach ($component in @('Server', 'ClockMonitor')) {
    $project = Join-Path $root "src\Yeti.TimeStamping.$component"
    if ($output.StartsWith($project + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'OutputDirectory must be outside the application projects.'
    }
}
$dotnet = (Get-Command dotnet -CommandType Application -ErrorAction Stop).Source
. (Join-Path $PSScriptRoot 'Install-YetiTsa.ps1')
Add-Type -AssemblyName System.IO.Compression.FileSystem

Push-Location $root
try {
    $sdk = & $dotnet --version
    if ($LASTEXITCODE -ne 0 -or $sdk -notmatch '^10\.') { throw 'The repository requires a compatible .NET 10 SDK.' }
    [IO.Directory]::CreateDirectory($output) | Out-Null
    foreach ($rid in $Runtime) {
        $package = Join-Path $output "yeti-time-stamping-$rid"
        foreach ($component in @('Server', 'ClockMonitor')) {
            $project = Join-Path $root "src\Yeti.TimeStamping.$component\Yeti.TimeStamping.$component.csproj"
            $destination = Join-Path $package $component
            & $dotnet publish $project --configuration Release --runtime $rid --self-contained true `
                -p:PublishSingleFile=false -p:PublishTrimmed=false -p:UseAppHost=true --output $destination | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Publishing $component for $rid failed (exit code $LASTEXITCODE)." }
        }
        Get-YetiPackage $package -RequireSelfContained | Out-Null
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Install-YetiTsa.ps1') -Destination $package
        Copy-Item -LiteralPath (Join-Path $root 'README.md') -Destination $package
        Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination $package
        $archive = Join-Path $output "yeti-time-stamping-$rid.zip"
        [IO.Compression.ZipFile]::CreateFromDirectory($package, $archive, [IO.Compression.CompressionLevel]::Optimal, $false)
        [pscustomobject]@{ Runtime = $rid; PackageDirectory = $package; Archive = $archive }
    }
}
finally { Pop-Location }
