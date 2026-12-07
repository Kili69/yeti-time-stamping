[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Repository,
    [Parameter(Mandatory)][string]$Commit,
    [Parameter(Mandatory)][string]$Branch
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
if ($env:GITHUB_ACTIONS -ne 'true' -or $Repository -ne $env:GITHUB_REPOSITORY -or
    $Commit -notmatch '^[0-9a-fA-F]{40}$' -or [string]::IsNullOrEmpty($env:GITHUB_OUTPUT)) {
    throw 'This script requires an authorized GitHub Actions run and its output file.'
}
$date = [DateTime]::UtcNow.ToString('yyyyMMdd')
$temporary = [System.IO.Directory]::CreateTempSubdirectory('Yeti.TimeStamping.Version.')
$previousBranch = $env:VERSION_BUILD_BRANCH
$env:VERSION_BUILD_BRANCH = $Branch

function Get-CandidateVersion([string]$Component, [int]$Counter) {
    $result = Join-Path $temporary.FullName 'version.txt'
    & dotnet msbuild (Join-Path $PSScriptRoot 'Version.proj') -nologo -t:WriteVersion `
        "-p:VersionComponent=$Component" "-p:BuildDate=$date" `
        "-p:BuildCounter=$($Counter.ToString('D2'))" "-p:VersionResultPath=$result" | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'Version generation failed.' }
    return (Get-Content -LiteralPath $result -ErrorAction Stop)[0]
}

try {
    foreach ($component in @('server', 'clock-monitor')) {
        $allocated = $false
        for ($attempt = 0; $attempt -lt 10; $attempt++) {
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
            & gh api --method POST "repos/$Repository/git/refs" -f "ref=refs/tags/$reservation" -f "sha=$Commit" | Out-Null
            if ($LASTEXITCODE -eq 0) {
                & gh api --method POST "repos/$Repository/git/refs" -f "ref=refs/tags/$tag" -f "sha=$Commit" | Out-Null
                if ($LASTEXITCODE -ne 0) { throw "The counter was reserved, but creating version tag $tag failed." }
                $name = if ($component -eq 'server') { 'server_counter' } else { 'monitor_counter' }
                "$name=$($next.ToString('D2'))" | Add-Content -LiteralPath $env:GITHUB_OUTPUT
                Write-Host "Allocated $tag"
                $allocated = $true
                break
            }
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
