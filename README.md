<p align="center">
  <img src="src/OdmpScore.Wpf/Assets/odmp-logo.svg" alt="ODMP" width="320">
</p>

# ODMP Scorer

A Windows dart scorer for steel-dart X01 matches. It records matches live and sends them over HTTPS to any receiver that speaks **ODMP**, the Open Dart Match Protocol (version 1). The scorer is the **sender**; it does not depend on a particular receiver. If no receiver is reachable, the match carries on and the messages wait in a persistent outbox until they can be sent.

## Features

- **X01 scoring** with 2–3 sides: 2–9999 start score, straight/double/master in and out, 25/50 or 50/50 bull, best of / first to, legs and sets, maximum legs, round limit, handicap.
- **Fast keyboard entry:** type a total or an expression such as `T19+D19+19`, bust and checkout keys, freely configurable function-key shortcuts.
- **Editing and undo:** correct any earlier visit (the leg is recomputed, inconsistent changes are refused) and take visits, legs or the end of a match back.
- **Doubles** with optional recording of who throws first in each team, including statistics per player.
- **Computer opponent** with 12 levels (leg average 20 to 130), driven by a realistic dartboard and scatter model.
- **Live statistics:** average, first 9, tons, high visit, high out, best leg, keep/break and more, plus a match summary, a match history and player statistics over many matches.
- **Reliable sending:** persistent, ordered outbox with retry and back-off, crash recovery, capability negotiation with the receiver, and a local validator that checks every message before it is queued.
- **Player and scheduled match integration:** name suggestions and ids from the receiver's player list, creating players where the receiver allows it, taking over scheduled matches.
- **CSV backup** of every match (lossless, can be re-imported and sent later), backup and restore of settings and history, optional custom logo.
- **Interface languages:** English (built in) and German; add your own language with a simple JSON file.
- **Automatic updates** from GitHub Releases through [Velopack](https://velopack.io), on by default and switchable in the settings.

## Requirements

- Windows 10 or 11 (x64)
- To build: the .NET 10 SDK (see `global.json`; Visual Studio 2026, or 2022 17.14 with the .NET 10 SDK, also works)

## Getting started

```powershell
dotnet build OdmpScore.sln -warnaserror
dotnet test OdmpScore.sln --no-build
dotnet run --project src/OdmpScore.Wpf
```

To try the scorer without a real receiver, start the bundled fake receiver in another terminal:

```powershell
dotnet run --project tools/FakeReceiverHost -- 8787 dev-token
```

Then open **File → Settings** in a debug build of the scorer, enter `http://localhost:8787/` and the token `dev-token`, and press **Test connection**. Release builds accept `https://` addresses only.

To send matches to a real receiver you need its address and a token; [how to connect](docs/user-guide.md#connecting-to-a-receiver) is described in the user guide, which also covers operation, shortcuts and updates: [docs/user-guide.md](docs/user-guide.md).

## Documentation

| Document | Content |
|---|---|
| [docs/user-guide.md](docs/user-guide.md) | Setting up and operating the scorer |
| [docs/development.md](docs/development.md) | Building, testing, releasing and updating |
| [docs/RELEASING.md](docs/RELEASING.md) | Publishing releases on GitHub and how boards update themselves |
| [docs/settings.example.json](docs/settings.example.json) | Template for `settings.json` |

## License

MIT, see [LICENSE](LICENSE).

## ODMP

The protocol is specified in its own repository, next to this one. The scorer implements ODMP 1.0 and checks itself against the protocol's test vectors: the tests that need them look for an `examples` folder in the environment variable `ODMP_EXAMPLES`, or in an `odmp/examples` folder next to this repository, and are skipped when it is not found.

## Project layout

| Folder | Content |
|---|---|
| `src/OdmpScore.Core` | Rules, match state, statistics, input parser, computer opponent, CSV |
| `src/OdmpScore.Odmp` | ODMP messages, serialisation, mapper, validator |
| `src/OdmpScore.Sync` | HTTPS transport, outbox, capabilities, resources |
| `src/OdmpScore.Storage` | Persistence, settings, session recovery, backup |
| `src/OdmpScore.Wpf` | The Windows application |
| `tests/` | xUnit tests per project and the shared `TestKit` with a fake receiver |
| `tools/` | Fake receiver host, release and icon scripts |
| `languages/` | Interface translations |
