# Development and releases

## Building and testing

The target framework is .NET 10 (LTS). `global.json` asks for the .NET 10 SDK (10.0.100 or a later 10.0 feature band); Visual Studio 2026 or 2022 17.14 with the .NET 10 SDK works too. Package versions are set in one place, `Directory.Packages.props`; every project has a `packages.lock.json` that pins the whole package graph. After changing a package version run `dotnet restore OdmpScore.sln --force-evaluate` and commit the changed lock files. Language version and analyzer level are pinned in `Directory.Build.props`, so a newer SDK does not bring new warnings by itself.

```powershell
dotnet build OdmpScore.sln -warnaserror
dotnet test OdmpScore.sln --no-build
dotnet format OdmpScore.sln --verify-no-changes
dotnet publish src/OdmpScore.Wpf -c Release -r win-x64 --self-contained -o publish
```

Notes:

- Run the commands from the repository root. `dotnet test` needs a build first.
- The same steps run on every push and pull request in GitHub Actions (`.github/workflows/ci.yml`), with `dotnet restore --locked-mode`.
- If the app runs from Visual Studio it locks the DLLs; build and test with `--artifacts-path <folder>` then.
- After adding files run `dotnet format OdmpScore.sln` once, otherwise `--verify-no-changes` fails.
- The conformance tests use the test vectors of the ODMP specification repository. They look for the `examples` folder in the environment variable `ODMP_EXAMPLES`, then in an `odmp/examples` folder next to this repository, and are skipped when it is missing.
- New texts go into `src/OdmpScore.Wpf/Resources/Strings.resx` (English) **and** `languages/de.json`; the language test checks that both have the same keys and placeholders.

## Trying the scorer without a receiver

`dotnet run --project tools/FakeReceiverHost -- 8787 dev-token` starts a test receiver on `http://localhost:8787/` (token `dev-token`) and prints every message it applies; in a debug build of the scorer enter this address and the token. The release build allows `https://` only.

## Updates on the boards (Velopack)

Boards can receive updates over the internet without a USB stick. `OdmpScoreApp-win-Setup.exe` runs once per PC (it installs to `%LOCALAPPDATA%\OdmpScoreApp` without administrator rights, with shortcuts; the data stays separate in `%LOCALAPPDATA%\OdmpScore`, an uninstall does not delete it). After that the scorer checks in the background at every start whether the update feed has a newer version:

- An update downloaded earlier is installed **at start, before the first window**; the scorer then restarts.
- A newly downloaded update is installed **on exit**; a running match is never interrupted. A saved match is offered for continuation at the next start as usual.
- No network, no feed or an error: the scorer starts unchanged. Updates are looked for only in an installation made by the setup, never in a debug run or a copied program folder.

**The update address:** nothing to enter. The program looks at the GitHub Releases of this repository by default (`AppSettings.DefaultUpdateUrl`, shown in the settings under "Updates"). The `update_url` of the settings (or the field in the settings window) overrides it: `https://github.com/<owner>/<repo>` (a fork), another `https://` feed made by `vpk pack`, or a full folder path (also a network share); no `http://`. Clearing the field goes back to the default. Optionally `"update_channel": "beta"`: this board sees only pre-releases of the channel `beta` (default `win` = stable releases), so a test board can get news first. `docs/settings.example.json` shows the possible members; copy it as `settings.json` to `%LOCALAPPDATA%\OdmpScore\` before the first start only if you want to set the device name and the like.

**Turning automatic updates off:** remove the tick under "Updates" in the settings (default: on; applies after the next start), or set `"auto_update": false` in `settings.json`. 

**Shipping a logo:** put `logo.png` (or `logo.jpg`) into a folder `logo` in the repository root; it is copied next to the program when building and so ends up in the setup. A logo in the profile folder of the board (`%LOCALAPPDATA%\OdmpScore\logo`) takes precedence. Without a logo of its own the scorer shows the built-in ODMP logo.

**Autostart:** Windows key + R, `shell:startup`, and put a shortcut to `%LOCALAPPDATA%\OdmpScoreApp\current\ODMPScorer.exe` (or the start-menu shortcut) there. The board then starts the scorer after booting and checks for updates.

**Publishing a new release (GitHub, the default):**

1. Work, commit and push to `main` as usual (see also [RELEASING.md](RELEASING.md)).
2. Run `./tools/New-Release.ps1` (`-Watch` waits for the result, `-Bump minor|major` or `-Version 2.0.0` instead of the default patch step, `-DryRun` only shows what would happen). It checks that the tree is clean and `main` equals `origin/main`, raises `<Version>` in `src/OdmpScore.Wpf/OdmpScore.Wpf.csproj`, commits, tags `v<version>` and pushes. The tag starts the workflow `.github/workflows/release.yml`, which checks that the tag matches `<Version>`, runs the tests, builds self-contained for win-x64, packs with Velopack (small delta updates from the previous release) and publishes the GitHub Release with `OdmpScoreApp-win-Setup.exe` and the update files. A version with a suffix (`1.4.0-beta.1`) goes to the channel `beta` as a pre-release. The workflow can also be started by hand in the Actions tab (Release, Run workflow).
3. Every installed board with automatic updates on finds the release at its next start, downloads it in the background and installs it on exit. `OdmpScoreApp-win-Setup.exe` from the release page is for new boards.

**The same from your own PC** (without the workflow): `dotnet tool install -g vpk --version <the Velopack version of the csproj>` once, then `./tools/Publish-Release.ps1 -GitHub` (token from `-Token`, `$env:GITHUB_TOKEN` or a logged-in `gh`; the commit must be pushed). `-Channel beta` publishes a pre-release.

**Publishing to an own web space instead:** `./tools/Publish-Release.ps1 -FeedUrl https://example.org/odmp-scorer/updates` (with `-Channel beta` for the test channel; `-FeedUrl` downloads the previous packages for deltas), then upload the contents of `releases/` to that address (all files, `releases.<channel>.json` last), and enter the address as update address on the boards.

In the installed version `settings.json` lives in the profile folder (not next to the exe), because an update replaces the program folder. An existing board that so far ran from a copied folder does not take over its old `settings.json` by itself: copy the file once to `%LOCALAPPDATA%\OdmpScore\`. Token, history and outbox live there anyway. Without a code-signing certificate SmartScreen warns on the first installation; updates are not affected.
