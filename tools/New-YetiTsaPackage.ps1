#Requires -Version 5.1

<#
.SYNOPSIS
Creates ready-to-install ZIP packages for Windows x64 and ARM64.
.DESCRIPTION
Publishes both services (server and clock monitor) as self-contained builds, including all dependencies and
the .NET runtime, and adds Install-YetiTsa.ps1, the English and German READMEs, the certificate guides and
the LICENSE. Only the build machine needs the .NET 10 SDK; the target machine needs neither the SDK nor a
separately installed .NET runtime. Certificates and private keys are never included.

Each package is built in a temporary staging directory, validated with the installer's own package check
(Get-YetiPackage) and then zipped. The ZIP replaces an existing package of the same architecture only after
a successful build, so a failed build never destroys the previous package.
.PARAMETER Runtime
Target architectures. Defaults to win-x64 and win-arm64. Each value may be given only once.
.PARAMETER OutputDirectory
Output directory for the ZIP files, named yeti-time-stamping-<runtime>.zip without a version number.
Default: the 'release' directory in the repository. An existing directory is allowed; after a successful
build the previous package of that architecture is replaced and older versioned ZIP files of the same
architecture are deleted. The directory must not be inside one of the application projects.
Temporary staging directories are created in the user's temp folder and removed afterwards.
.OUTPUTS
PSCustomObject per package with Runtime, ServerVersion, ClockMonitorVersion and Archive (the ZIP path).
.EXAMPLE
.\tools\New-YetiTsaPackage.ps1
Creates both architecture packages.
.EXAMPLE
.\tools\New-YetiTsaPackage.ps1 -Runtime win-x64
Creates only the x64 package in the release directory.
.NOTES
Windows PowerShell 5.1 and PowerShell 7 on Windows are supported.
The build may need access to NuGet for packages and runtime packs.
#>
[CmdletBinding()]
param(
    [ValidateSet('win-x64', 'win-arm64')][string[]]$Runtime = @('win-x64', 'win-arm64'),
    [string]$OutputDirectory = (Join-Path (Split-Path $PSScriptRoot -Parent) 'release')
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
# --- Validate inputs and environment before building anything ---
if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) { throw 'Package creation requires Windows.' }
if ($Runtime.Count -eq 0 -or @($Runtime | Select-Object -Unique).Count -ne $Runtime.Count) {
    throw 'Select at least one runtime without duplicates.'
}
$root = Split-Path $PSScriptRoot -Parent
$output = [IO.Path]::GetFullPath([Environment]::ExpandEnvironmentVariables($OutputDirectory))
if ((Test-Path -LiteralPath $output) -and -not (Test-Path -LiteralPath $output -PathType Container)) {
    throw "OutputDirectory must be a directory: $output"
}
# The output directory must not lie inside a project folder, where build tooling could treat the ZIPs as project content.
foreach ($component in @('Server', 'ClockMonitor')) {
    $project = Join-Path $root "src\Yeti.TimeStamping.$component"
    if ($output.StartsWith($project + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'OutputDirectory must be outside the application projects.'
    }
}
$dotnet = (Get-Command dotnet -CommandType Application -ErrorAction Stop).Source
# Dot-source the installer to reuse its package validation (Get-YetiPackage) for the finished layout.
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
        # Publish both services side by side into the package layout: <package>\Server and <package>\ClockMonitor.
        foreach ($component in @('Server', 'ClockMonitor')) {
            $project = Join-Path $root "src\Yeti.TimeStamping.$component\Yeti.TimeStamping.$component.csproj"
            $destination = Join-Path $package $component
            & $dotnet publish $project --configuration Release --runtime $rid --self-contained true `
                -p:PublishSingleFile=false -p:PublishTrimmed=false -p:UseAppHost=true --output $destination | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Publishing $component for $rid failed (exit code $LASTEXITCODE)." }
        }
        # Fail early when the layout is incomplete or not self-contained.
        Get-YetiPackage $package -RequireSelfContained | Out-Null
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Install-YetiTsa.ps1') -Destination $package
        foreach ($document in @('README.md', 'readme-de.md', 'README-TSA-CERTIFICATES.md', 'readme-tsa-certificates-de.md', 'LICENSE')) {
            Copy-Item -LiteralPath (Join-Path $root $document) -Destination $package
        }
        # Report the versions that were really compiled in, read from the published assemblies.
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
        # Write to a hidden temporary file first and swap it in, so an interrupted run never leaves a broken ZIP.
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
        # Remove superseded packages that still carry a version number in their name.
        Get-ChildItem -LiteralPath $output -File -Filter "yeti-time-stamping-$rid-*.zip" |
            ForEach-Object { Remove-Item -LiteralPath $_.FullName -Force -ErrorAction Stop }
        [pscustomobject]@{ Runtime = $rid; ServerVersion = $serverVersion; ClockMonitorVersion = $monitorVersion; Archive = $archive }
    }
}
finally {
    Pop-Location
    # The staging directory is always removed, also after a failure.
    if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction Stop }
}
