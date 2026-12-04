# Releasing and automatic updates

The scorer is released as a [Velopack](https://velopack.io) package on **GitHub Releases**. Installed scorers look at the
releases of this repository by default and update themselves; nobody has to enter an address.

## How it works

```
 you: commit + push to main
 you: ./tools/New-Release.ps1   -->  bumps <Version>, commits, tags v<version>, pushes
                                       |
 GitHub Actions (release.yml)  <-------+  tests, build (win-x64, self-contained), vpk pack, GitHub Release
                                       |
 installed scorer at next start  <-----+  finds the new release, downloads it, installs it on exit
```

| Piece | Where |
|---|---|
| Release script (tag + push) | [`tools/New-Release.ps1`](../tools/New-Release.ps1) |
| Build and publish workflow | [`.github/workflows/release.yml`](../.github/workflows/release.yml) |
| Pack and upload script (used by the workflow, or run locally) | [`tools/Publish-Release.ps1`](../tools/Publish-Release.ps1) |
| Default update address | `AppSettings.DefaultUpdateUrl` in `src/OdmpScore.Storage/AppSettings.cs` |
| Update client | `src/OdmpScore.Wpf/Updates/VelopackAppUpdater.cs` |

If you fork the repository, change `DefaultUpdateUrl` to your own repository.

## Repository requirements (once)

- The repository is **public** (the scorer reads the releases without a token).
- **Settings → Actions → General → Workflow permissions: "Read and write permissions"**, so the workflow may create releases.
- Actions are enabled for the repository.
- The default branch is `main` and you can push to it directly (the release script commits the version bump there).
  If `main` is protected, allow the release commit or use the manual way (see "Without the script" below).

No secrets are needed: the workflow uses the built-in `GITHUB_TOKEN`.

## Publishing the first release

The first release is the one new boards install by hand; every later one reaches them automatically.

1. Make sure everything is committed and pushed to `main`, and the CI workflow is green.
2. Check the version in `src/OdmpScore.Wpf/OdmpScore.Wpf.csproj` (`<Version>`, currently `1.0.0`) and publish exactly
   that version. Naming it with `-Version` tags the current commit without a version bump:
   ```powershell
   ./tools/New-Release.ps1 -Version 1.0.0 -Watch
   ```
   (Without `-Version` the script would raise the version to 1.0.1 first.)
3. Open **Actions → Release** and wait until the run is green (a few minutes).
4. Open **Releases**: it holds `OdmpScoreApp-win-Setup.exe` (the installer), the `.nupkg` package(s) and
   `releases.win.json` (the update feed).
5. Install the scorer on a board with `OdmpScoreApp-win-Setup.exe`. SmartScreen warns on the first installation (the
   installer is not code-signed); updates are not affected.
6. From now on: change something, commit, push, run `./tools/New-Release.ps1 -Watch`.

## Releasing a new version

```powershell
./tools/New-Release.ps1 -Watch          # patch: 1.0.0 -> 1.0.1
./tools/New-Release.ps1 -Bump minor     # 1.0.1 -> 1.1.0
./tools/New-Release.ps1 -Version 2.0.0  # an exact version
./tools/New-Release.ps1 -DryRun         # only show what would happen
```

The script refuses to run when the working tree is not clean, when you are not on `main`, or when `main` differs from
`origin/main`. `-Watch` needs the [GitHub CLI](https://cli.github.com/) (`gh`).

The workflow checks that the tag (`v1.4.0`) matches `<Version>` in the csproj and fails otherwise, so a release always
contains the version it is named after.

## Pre-releases (the `beta` channel)

A version with a suffix, for example `./tools/New-Release.ps1 -Version 1.4.0-beta.1`, is published as a **pre-release** on
the channel `beta`. Only boards with `"update_channel": "beta"` in their `settings.json` (or the "Update channel" field in the
settings window) see it; everyone else stays on the stable releases. Use it to try a version on a test board first.

## What the user sees

- Default: automatic updates are **on** and point at this repository. Nothing to configure.
- At every start the scorer checks in the background. A new version is downloaded and installed **when the program is
  closed**; a running match is never interrupted.
- To switch updates off, clear the tick *Automatically check for updates and install them* in the settings (applies after
  the next start).
- To use another source, enter it in the *Update address* field: another repository
  (`https://github.com/<owner>/<repo>`), a plain `https://` feed made by `vpk pack`, or a full folder path. Clearing the
  field goes back to the default.
- Updates only happen in an installation made by `OdmpScoreApp-win-Setup.exe`, never in a debug run or a copied folder.

## Running it from your own PC

```powershell
dotnet tool install -g vpk --version 1.2.161   # once; the version of the Velopack package in Directory.Packages.props
./tools/Publish-Release.ps1 -GitHub            # pack and upload; token from -Token, $env:GITHUB_TOKEN or `gh auth login`
```

`-Channel beta` publishes a pre-release. Without `-GitHub` the script only packs into `releases/`.

## Without the script

If `main` is protected or you prefer a pull request: bump `<Version>` there, merge it, then tag the merge commit by hand:

```powershell
git switch main; git pull
git tag -a v1.4.0 -m "ODMPScorer 1.4.0"
git push origin v1.4.0
```

You can also start the workflow from **Actions → Release → Run workflow**.

## Troubleshooting

| Symptom | Cause |
|---|---|
| Workflow fails with "Tag ... does not match <Version>" | The tag and the version in the csproj differ. Delete the tag (`git push origin :refs/tags/vX`, `git tag -d vX`), fix, tag again. |
| "Resource not accessible by integration" on upload | Workflow permissions are read-only: see "Repository requirements". |
| Boards do not update | Not installed with the Setup, automatic updates switched off, no network, or the release is a pre-release and the board is on the standard channel. The scorer then simply starts unchanged. |
| A published release was wrong | Delete the release and its tag on GitHub, fix, and release a **higher** version; never reuse a version number. |
