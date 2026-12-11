<#
.SYNOPSIS
Allocates unique, race-free build versions for both components in a GitHub Actions run.
.DESCRIPTION
Determines the next daily build counter of the server and the clock monitor, computes the resulting
product version and records it in the repository as two tags on the built commit:

  build-counter/<component>/<yyyyMMdd><NN>   reservation of the counter (the lock)
  <component>/v<product version>             the actual version tag

The tags are the only shared state, so parallel workflow runs cannot hand out the same counter: creating
a reservation tag fails when it already exists, and the script then re-reads the tags and retries with
the next counter (up to 10 attempts per component). Counters run from 01 to 99 per component and UTC day.

The version itself is produced by Version.proj (target WriteVersion), which uses the same
GenerateComponentVersion task as normal builds. The branch is passed through the environment variable
VERSION_BUILD_BRANCH, so builds outside 'main' receive the branch suffix.

The script refuses to run outside GitHub Actions and requires the GitHub CLI ('gh', authenticated, e.g. through
GITHUB_TOKEN with permission to write contents) and the .NET SDK.
.PARAMETER Repository
Repository in 'owner/name' form. Must equal GITHUB_REPOSITORY, which prevents tagging another repository.
.PARAMETER Commit
Full 40-character SHA of the commit that receives the tags.
.PARAMETER Branch
Name of the built branch; determines whether the product version carries a branch suffix.
.OUTPUTS
None. Results are appended to the file named by GITHUB_OUTPUT as 'server_counter=NN',
'monitor_counter=NN', 'server_version', 'monitor_version' and 'build_date=yyyyMMdd'
for use by later workflow steps.
.EXAMPLE
.\tools\New-GitHubBuildVersions.ps1 -Repository $env:GITHUB_REPOSITORY -Commit $env:GITHUB_SHA -Branch main
Allocates the next server and clock-monitor versions for the current commit (inside a workflow step).
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Repository,
    [Parameter(Mandatory)][string]$Commit,
    [Parameter(Mandatory)][string]$Branch
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
# Only an authorized workflow run may create tags; repository and commit are validated against the run context.
if ($env:GITHUB_ACTIONS -ne 'true' -or $Repository -ne $env:GITHUB_REPOSITORY -or
    $Commit -notmatch '^[0-9a-fA-F]{40}$' -or [string]::IsNullOrEmpty($env:GITHUB_OUTPUT)) {
    throw 'This script requires an authorized GitHub Actions run and its output file.'
}
# All versions of one run share the same UTC build date.
$date = [DateTime]::UtcNow.ToString('yyyyMMdd')
$temporary = [System.IO.Directory]::CreateTempSubdirectory('Yeti.TimeStamping.Version.')
# The branch reaches GenerateComponentVersion through the environment; the previous value is restored in 'finally'.
$previousBranch = $env:VERSION_BUILD_BRANCH
$env:VERSION_BUILD_BRANCH = $Branch

<#
.SYNOPSIS
Computes the product version a component would receive with the given counter, without persisting anything.
.PARAMETER Component
Component name, 'server' or 'clock-monitor'.
.PARAMETER Counter
Daily counter (1-99) to embed in the version.
.OUTPUTS
System.String. The product version, for example '1.2026121001'.
#>
function Get-CandidateVersion([string]$Component, [int]$Counter) {
    $result = Join-Path $temporary.FullName 'version.txt'
    # Version.proj writes the version into the result file; the explicit BuildCounter bypasses the local counter state.
    & dotnet msbuild (Join-Path $PSScriptRoot 'Version.proj') -nologo -t:WriteVersion `
        "-p:VersionComponent=$Component" "-p:BuildDate=$date" `
        "-p:BuildCounter=$($Counter.ToString('D2'))" "-p:VersionResultPath=$result" | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'Version generation failed.' }
    return (Get-Content -LiteralPath $result -ErrorAction Stop)[0]
}

try {
    foreach ($component in @('server', 'clock-monitor')) {
        $allocated = $false
        # Retry loop: a lost race on the reservation tag means another run took this counter in the meantime.
        for ($attempt = 0; $attempt -lt 10; $attempt++) {
            # Find the highest counter already reserved today (all pages of the tag listing).
            $json = & gh api --paginate --slurp "repos/$Repository/git/matching-refs/tags/build-counter/$component/$date"
            if ($LASTEXITCODE -ne 0) { throw "Cannot read version tags for $component." }
            $pages = $json | ConvertFrom-Json
            $highest = 0
            foreach ($page in $pages) {
                foreach ($reference in $page) {
                    $match = [regex]::Match($reference.ref,
                        "^refs/tags/build-counter/$component/$date(?<counter>[0-9]{2})$")
                    if ($match.Success) {
                        $counter = [int]$match.Groups['counter'].Value
                        if ($counter -lt 1) { throw 'A persisted version tag has an invalid counter.' }
                        $highest = [Math]::Max($highest, $counter)
                    }
                }
            }
            if ($highest -ge 99) { throw "Daily GitHub counter exhausted for $component." }
            $next = $highest + 1
            $version = Get-CandidateVersion $component $next
            $tag = "$component/v$version"
            $reservation = "build-counter/$component/$date$($next.ToString('D2'))"
            # Creating the reservation tag is the atomic step: GitHub rejects it when the ref already exists.
            & gh api --method POST "repos/$Repository/git/refs" -f "ref=refs/tags/$reservation" -f "sha=$Commit" | Out-Null
            if ($LASTEXITCODE -eq 0) {
                & gh api --method POST "repos/$Repository/git/refs" -f "ref=refs/tags/$tag" -f "sha=$Commit" | Out-Null
                if ($LASTEXITCODE -ne 0) { throw "The counter was reserved, but creating version tag $tag failed." }
                # Hand the counter to later workflow steps (ServerBuildCounter/MonitorBuildCounter in ci.yml) for the real build.
                $name = if ($component -eq 'server') { 'server_counter' } else { 'monitor_counter' }
                "$name=$($next.ToString('D2'))" | Add-Content -LiteralPath $env:GITHUB_OUTPUT
                $versionName = if ($component -eq 'server') { 'server_version' } else { 'monitor_version' }
                "$versionName=$version" | Add-Content -LiteralPath $env:GITHUB_OUTPUT
                Write-Host "Allocated $tag"
                $allocated = $true
                break
            }
            # Distinguish a lost race (the reservation exists now) from any other API failure.
            & gh api "repos/$Repository/git/ref/tags/$reservation" | Out-Null
            if ($LASTEXITCODE -ne 0) { throw "Creating version tag $tag failed for a reason other than a concurrent allocation." }
            Write-Warning "Concurrent version allocation detected for $component; retrying."
        }
        if (-not $allocated) { throw "Cannot allocate a unique version for $component." }
    }
    "build_date=$date" | Add-Content -LiteralPath $env:GITHUB_OUTPUT
}
finally {
    $env:VERSION_BUILD_BRANCH = $previousBranch
    $temporary.Delete($true)
}
