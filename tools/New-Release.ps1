<#
.SYNOPSIS
    Starts a release: raises the version, tags it and pushes; the GitHub workflow builds and publishes it.

.DESCRIPTION
    Work, commit and push as usual. Then run this script. It
      1. checks that the working tree is clean, you are on main and main is the same as origin/main,
      2. raises <Version> in src/OdmpScore.Wpf/OdmpScore.Wpf.csproj (patch by default) and commits it,
      3. creates the tag v<version> and pushes commit and tag.
    The tag starts .github/workflows/release.yml: tests, build, Velopack pack, GitHub Release. Boards with automatic updates
    on find it at their next start. A version with a suffix (1.4.0-beta.1) is published as a pre-release on the channel "beta".

.PARAMETER Bump
    patch (default), minor or major: which part of the current version is raised.

.PARAMETER Version
    The exact version instead of -Bump, for example 2.0.0 or 1.4.0-beta.1. The version that is already in the csproj
    (the very first release) is tagged as it is, without a version commit.

.PARAMETER Watch
    Waits for the workflow run and reports the result (needs the GitHub CLI `gh`).

.PARAMETER DryRun
    Only shows what would happen.

.EXAMPLE
    ./tools/New-Release.ps1 -Watch

.EXAMPLE
    ./tools/New-Release.ps1 -Bump minor

.EXAMPLE
    ./tools/New-Release.ps1 -Version 1.4.0-beta.1

.EXAMPLE
    ./tools/New-Release.ps1 -Version 1.0.0   # first release: the version of the csproj, only tag and push
#>
[CmdletBinding()]
param(
    [ValidateSet('patch', 'minor', 'major')]
    [string]$Bump = 'patch',
    [string]$Version,
    [switch]$Watch,
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src/OdmpScore.Wpf/OdmpScore.Wpf.csproj'
$branch = 'main'

function Invoke-Git {
    $output = git -C $root @args
    if ($LASTEXITCODE -ne 0) { throw "git $($args -join ' ') failed" }
    $output
}

# --- Checks -----------------------------------------------------------------------------------------------------------
if (Invoke-Git status --porcelain) { throw 'The working tree is not clean: commit or stash your changes first.' }
if ((Invoke-Git rev-parse --abbrev-ref HEAD) -ne $branch) { throw "Releases are made from $branch." }
Invoke-Git fetch origin $branch --tags --quiet | Out-Null
if ((Invoke-Git rev-parse HEAD) -ne (Invoke-Git rev-parse "origin/$branch")) {
    throw "$branch and origin/$branch differ: push (or pull) first, so the release contains exactly what is on GitHub."
}

# --- New version ------------------------------------------------------------------------------------------------------
$text = [IO.File]::ReadAllText($project)
$match = [regex]::Match($text, '<Version>\s*([^<\s]+)\s*</Version>')
if (-not $match.Success) { throw "No <Version> in $project" }
$current = $match.Groups[1].Value

if (-not $Version) {
    if ($current -notmatch '^(\d+)\.(\d+)\.(\d+)$') { throw "Current version '$current' is not plain x.y.z; give -Version." }
    $major, $minor, $patch = [int]$Matches[1], [int]$Matches[2], [int]$Matches[3]
    switch ($Bump) {
        'major' { $major++; $minor = 0; $patch = 0 }
        'minor' { $minor++; $patch = 0 }
        'patch' { $patch++ }
    }
    $Version = "$major.$minor.$patch"
}
if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') { throw "'$Version' is not a version like 1.4.0 or 1.4.0-beta.1." }
$tag = "v$Version"
if (Invoke-Git tag --list $tag) { throw "The tag $tag exists already." }
$channel = if ($Version.Contains('-')) { 'beta (pre-release)' } else { 'win (stable)' }

$what = if ($Version -eq $current) { 'no version commit' } else { "version $current -> $Version" }
Write-Host "Release $Version ($what), tag $tag, channel $channel"
if ($DryRun) { Write-Host 'Dry run: nothing changed.'; return }

# --- Commit, tag, push ------------------------------------------------------------------------------------------------
if ($Version -ne $current) {
    $bom = [IO.File]::ReadAllBytes($project)[0..2] -join ',' -eq '239,187,191'
    $updated = $text.Substring(0, $match.Index) + "<Version>$Version</Version>" + $text.Substring($match.Index + $match.Length)
    [IO.File]::WriteAllText($project, $updated, (New-Object Text.UTF8Encoding($bom)))

    Invoke-Git add -- $project | Out-Null
    Invoke-Git commit -m "Release $Version" | Out-Null
}
Invoke-Git tag -a $tag -m "ODMPScorer $Version" | Out-Null
Invoke-Git push origin $branch | Out-Null
Invoke-Git push origin $tag | Out-Null
Write-Host "Pushed $tag. The workflow builds and publishes the release now: https://github.com/$((Invoke-Git remote get-url origin) -replace '^.*github\.com[/:]','' -replace '\.git$','')/actions"

if ($Watch) {
    if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { Write-Warning 'The GitHub CLI (gh) is missing: watch the run in the Actions tab.'; return }
    Start-Sleep -Seconds 8
    $run = gh run list --workflow release.yml --branch $tag --limit 1 --json databaseId --jq '.[0].databaseId'
    if ($run) {
        gh run watch $run --exit-status
        if ($LASTEXITCODE -ne 0) { throw 'The release workflow failed; see the log in the Actions tab.' }
        Write-Host "Release $tag is published."
    }
    else { Write-Warning 'The workflow run was not found yet; look in the Actions tab.' }
}
