<#
.SYNOPSIS
    Builds a release of the scorer (Setup.exe and update feed) with Velopack.

.DESCRIPTION
    Reads the version from src/OdmpScore.Wpf/OdmpScore.Wpf.csproj (<Version>), publishes self-contained and packs
    with vpk into <repo>/releases. Upload the contents of releases/ to the web space (the update address of the scorer).
    With -FeedUrl the script first fetches the previous packages so that small delta updates are produced.

.PARAMETER Channel
    Update channel (default: win). A test board gets "update_channel": "beta" in settings.json and sees only its releases.

.PARAMETER FeedUrl
    Address of the previous feed (https) from which the latest packages are fetched for deltas.

.PARAMETER GitHub
    Publish as a GitHub Release (the update source the scorer uses by default): fetches the previous release for deltas,
    packs, and uploads and publishes the new release with the tag v<version>. Needs a token (-Token, $env:GITHUB_TOKEN,
    or a logged-in `gh`). A channel other than "win" is published as a pre-release.

.PARAMETER RepoUrl
    The repository for -GitHub (default: the address in AppSettings.DefaultUpdateUrl, which is the one the boards look at).

.PARAMETER Token
    GitHub token with write access to the contents of the repository (default: $env:GITHUB_TOKEN, else `gh auth token`).

.EXAMPLE
    ./tools/Publish-Release.ps1 -FeedUrl https://example.org/odmp-scorer/updates

.EXAMPLE
    ./tools/Publish-Release.ps1 -GitHub

.NOTES
    Once: dotnet tool install -g vpk  (version matching the Velopack package in OdmpScore.Wpf.csproj)
#>
[CmdletBinding()]
param(
    [string]$Channel = 'win',
    [string]$FeedUrl,
    [switch]$GitHub,
    [string]$RepoUrl,
    [string]$Token
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src/OdmpScore.Wpf/OdmpScore.Wpf.csproj'
$publish = Join-Path $root 'publish'
$releases = Join-Path $root 'releases'

if (-not (Get-Command vpk -ErrorAction SilentlyContinue)) {
    throw 'vpk is missing: dotnet tool install -g vpk'
}

$version = ([xml](Get-Content $project)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $version) { throw "No <Version> in $project" }

Write-Host "Release $version, channel $Channel"

if ($GitHub) {
    if (-not $RepoUrl) {
        # One source of truth with the program: the address the boards look at by default.
        $settingsSource = Get-Content (Join-Path $root 'src/OdmpScore.Storage/AppSettings.cs') -Raw
        if ($settingsSource -match 'DefaultUpdateUrl\s*=\s*"([^"]+)"') { $RepoUrl = $Matches[1] }
        else { throw 'No -RepoUrl and no DefaultUpdateUrl found.' }
    }
    if (-not $Token) { $Token = $env:GITHUB_TOKEN }
    if (-not $Token -and (Get-Command gh -ErrorAction SilentlyContinue)) { $Token = (gh auth token) }
    if (-not $Token) { throw 'No GitHub token: -Token, $env:GITHUB_TOKEN or `gh auth login`.' }
    $pre = if ($Channel -ne 'win') { @('--pre') } else { @() }
    $tag = "v$version"
    Write-Host "GitHub release $tag of $RepoUrl"
}

if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
dotnet publish $project -c Release -r win-x64 --self-contained -o $publish
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }

if ($GitHub) {
    # The previous release, so that small delta updates are produced; the first release has none.
    vpk download github --repoUrl $RepoUrl --channel $Channel --token $Token --outputDir $releases @pre
    if ($LASTEXITCODE -ne 0) { Write-Warning 'Previous release not fetched (first release?); a full package is produced.' }
}
elseif ($FeedUrl) {
    vpk download http --url $FeedUrl --channel $Channel --outputDir $releases
    if ($LASTEXITCODE -ne 0) { Write-Warning 'Previous packages not fetched (first release?); a full package is produced.' }
}

# The id decides the install folder (%LOCALAPPDATA%\OdmpScoreApp); kept apart from the data profile %LOCALAPPDATA%\OdmpScore
# so that an uninstall does not delete token, history and outbox.
vpk pack --packId OdmpScoreApp --packTitle 'ODMPScorer' --packVersion $version --packDir $publish `
    --mainExe ODMPScorer.exe --channel $Channel --runtime win-x64 --outputDir $releases
if ($LASTEXITCODE -ne 0) { throw 'vpk pack failed' }

if ($GitHub) {
    # The tag is created on the current commit if it does not exist yet (the commit must be on GitHub).
    $commit = (git -C $root rev-parse HEAD)
    vpk upload github --repoUrl $RepoUrl --channel $Channel --token $Token --outputDir $releases `
        --publish --releaseName "ODMPScorer $version" --tag $tag --targetCommitish $commit @pre
    if ($LASTEXITCODE -ne 0) { throw 'vpk upload failed' }
    Write-Host "Done. Release $tag is published: $RepoUrl/releases/tag/$tag"
}
else {
    Write-Host "Done. Upload the contents of '$releases' to the web space."
}
