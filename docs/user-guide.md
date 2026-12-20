# ODMP Scorer – user guide

ODMP Scorer records steel-dart X01 matches live on the computer and sends them over HTTPS using ODMP (Open Dart Match Protocol) to a receiver, for example a ranking system. The program is only the **sender**; without a receiver the match goes on normally, and the messages wait and are sent later.

## Connecting to a receiver

The scorer sends to any receiver that implements ODMP 1.0. The receiver identifies the scorer by a **token**, a secret string that its operator issues for one scorer (one account or one board). Without a token the scorer still works; matches wait in the outbox.

1. **Get the two values from the receiver's operator:** the base address of the ODMP interface (for example `https://example.org/odmp/`) and the token. The scorer appends `v1/...` to the address itself, so enter the base address only.
2. **Open File → Settings** and enter the address and the token. The token field is write-only: once saved it is never shown again.
3. **Press "Test connection".** The scorer calls `GET v1/capabilities` with the typed values. On success it shows the protocol version and what the receiver accepts (detail levels, players per side, player and scheduled match lists, creating players). The match dialog is then limited to what the receiver accepts.
4. **Save.** From now on every change of a match is queued and sent in order. The footer shows online/offline and the number of waiting messages.

How the token is used:

- It is sent only as `Authorization: Bearer <token>` over HTTPS, to the address you entered. Redirects are not followed, so the token cannot be passed on to another host.
- It must be one line of plain ASCII without blanks, at most 4096 characters; anything else is refused when saving.
- It is stored encrypted with Windows DPAPI for the signed-in Windows user (`token.bin`). It never appears in `settings.json`, logs, messages, the CSV files or backups, so after restoring a backup on another computer you enter it again.
- If the receiver rejects it, sending stops with "Not sending – check the token" and the messages stay queued. Enter the correct token in the settings; sending resumes by itself and nothing is lost.
- Changing the address or the token invalidates the remembered player list; it is loaded again from the receiver.

To rotate a token, have the receiver issue a new one and replace it in the settings. To try the scorer without a receiver, see "Trying the scorer without a receiver" in [development.md](development.md).

## Setup

Menu **File → Settings**:

| Field | Meaning |
|---|---|
| Address | Address of the receiver, `https://…` only (exception: `http://localhost` in debug builds, for testing) |
| Token | Entered only, never shown; stored encrypted with Windows DPAPI for the signed-in user in `token.bin`, never in logs, messages or `settings.json` |
| Device name | Name of this computer in the messages; empty = derived from the computer name |
| Time zone | For the time stamps (empty = that of the computer) |
| Rules for new matches | Start score, in/out/bull, best of / first to, legs, sets, round limit, starter change |
| Impossible totals | Warn or block (for example 179) |
| Computer throw pause | Pause between the darts of the computer opponent (ms) |
| Saved matches | History; 0 = all |
| CSV | Automatic backup on/off and target folder |
| Language | Language of the program (applies after a restart) |
| Updates | Automatic updates on/off (default: on), update address (default: the GitHub releases of this program; or another https address or folder path) and update channel; applies after a restart |

**Test connection** reads the capabilities of the receiver with the typed address and token. A rejected token stops sending ("Not sending – check the token"); after a new token is saved sending resumes by itself.

The data lives in `%LOCALAPPDATA%\OdmpScore\` (`settings.json`, `token.bin`, `session.json`, `outbox\`, `history\`, `csv\`, `capabilities.json`). Damaged files are set aside as `.corrupt`; a file of a newer version is never overwritten.

## Operation

- **New match** (Ctrl+N): 2–3 sides, each human or computer (level 1–12), rules, optionally a scheduled match. Then choose the starter (keys 1–3 or the button).
- **Input:** a number (`60`) or an expression (`T19+D19+19`), Enter confirms. Esc takes the last visit back. When the remaining score falls to 0 the program asks for the number of darts (keys 1–3).
- **Editing earlier visits:** a single click on a cell of the table opens it (also in earlier legs; the other cells stay untouched), or select it with Ctrl+arrows and press Enter; type the new number, Enter accepts, Esc cancels. Inconsistent changes are refused with a reason.
- **Changing the starter:** at the beginning of every leg (as long as nothing has been thrown) a click on the input cell of the player who should start is enough.
- **Three players:** three names in the header with the legs won (with sets: sets and legs of the set), two small rows in the remaining-score cards (average, first 9, best leg, high out).
- **End of the match:** the program shows the summary (result, all figures, a list of all legs with starter, winner, darts and finish); a click on a leg opens it in the table, Match → "Summary on/off" switches.
- **Doubles:** choose "Doubles" in the "New match" dialog (two players per team, no computer); with "Choose each team's first thrower at the start of every leg" the program records who throws first in each leg, and the result page additionally shows the statistics per player.
- **Club players:** name suggestions and ids come from the player list of the receiver (reloaded every time "New match" is opened). If a name is unknown and the receiver allows it, "Create" adds the player there.
- **Match history:** File → Match history shows finished matches with statistics, legs and visits.
- **Player statistics:** File → Player statistics evaluates all finished matches of the history per player (matches, wins, legs, average, first 9, tons, high out, best leg), selectable for all matches, 30 days or 12 months; a click on a column heading sorts. Computer opponents and abandoned matches do not count.
  The window adds, in the style of common dart statistics tools: keep and break percentage (legs won when throwing first / second), worst leg and darts per won leg; **Group by** year, month or day (one row per player and period, with a period column); filters for **singles / doubles**, **player**, **opponent** (pick a name from the list of all players, or type one name, several separated by commas, or `*` as wildcard), **date range** and **start score**; **Columns …** to show or hide columns; and **Export CSV …**, which saves the table as shown (semicolon-separated, for a spreadsheet). A **double-click on a row** opens the matches it is made of (date, opponent, result, legs and the player's figures in each match); a double-click on a match there shows its statistics, all legs and the visits of a leg. Best leg, worst leg and darts per leg only count for 501 singles. There is no checkout percentage and no 2–80 / 81–130 / 131+ finish figures, because the scorer records no double attempts.
- **Backup:** File → Create backup saves settings, history, logo and own language files into a zip file; File → Restore backup loads it on another computer (matches are added to the history, the previous settings stay as `settings.json.before-restore`). The **token is never included** and is entered again on the new computer; settings, logo and language apply after the next start (check `device` on another board).
- **Computer opponent:** levels 1–12 correspond to an average of 20 (level 1) to 130 (level 12) in steps of ten; level 9 is roughly a very good tournament player. It throws dart by dart on a timer; Match → "Stop the computer …" asks (stop = enter the visit yourself, or keep throwing).
- **End:** Match → "End match …" (won by / drawn / abandoned); "Discard match" deletes the running match after a confirmation.
- **Crash:** at the next start a dialog asks whether to continue or discard the running match.
- **Footer:** online/offline, number of waiting messages, last transfer; the notice list shows code, message and time (texts of the receiver are shown as plain text only).
- **View:** zones individually, full screen (F11, the menu appears at the upper edge), colour scheme (see below), text size (small/medium/large), figures.

## Shortcuts

Settings → tab **Shortcuts**: a list (action, key with Ctrl/Alt/Shift, value), add, remove, "Restore defaults"; duplicate keys are reported and block saving. Default assignment:

| Key | Action |
|---|---|
| F1–F8 | Score 0, 26, 41, 45, 60, 81, 85, 100 |
| F9 | Left Score (the next number is the remaining score, not the throw) |
| F10 / F11 / F12 | 1st / 2nd / 3rd dart: checkout in 1 / 2 / 3 darts |
| Ctrl+F1 / F2 | Score 140 / 180 |
| Ctrl+F3 | Full screen |
| Ctrl+O | Settings |
| Ctrl+B | Bust |
| Ctrl+Z / Ctrl+Y | Undo / Redo |
| Ctrl+N | New match |
| Ctrl+E | Save CSV now |
| Ctrl+P | Statistics on/off |
| Ctrl+Plus | Change text size |
| Ctrl+S | Choose starter |
| Ctrl+L | Previous leg |
| Ctrl+arrows | Select a cell of the table |

Plain letters and digits belong to typing in a text field; function keys and Ctrl combinations work everywhere.

## CSV backup

Every match is saved at the end of every leg and at the end of the match as `{yyyyMMdd}_{HHmmss}_{match_id}.csv` (UTF-8 with BOM, default folder `%LOCALAPPDATA%\OdmpScore\csv\`, configurable). Match → "Save CSV now" (Ctrl+E) writes immediately. File → **Send match from CSV …** reads a file and queues the match with its stored match id for the receiver, so even a match played offline is not lost.

## Language

English is built in. German comes with the program (`languages\de.json`). To add a language, copy `de.json`, translate the values, name the file after the language code (for example `fr.json`) and put it in `%LOCALAPPDATA%\OdmpScore\languages`. Keys that a file lacks fall back to English. Choose the language in the settings; it applies after a restart. If nothing is chosen, the language of Windows is used if a file for it exists.

## Logo

### Colour schemes

*View → Colour scheme* offers Like Windows, Light, Dark, Blue night, Green, Sepia and High contrast. **Own colours …** opens an editor with every colour of the window (background, text, accent, score table, active player and so on): pick a scheme to start from, select a colour and change it with the hex field (`#RRGGBB`) or the R/G/B sliders. The main window shows every change at once. Changed colours are shown in bold; *Reset this colour* and *Reset all colours* go back to the starting scheme. A hint appears when text and background are hard to tell apart. *Export …* and *Import …* write and read a small `.json` file, to use the same colours on another board. Save keeps the colours (in `settings.json`), Cancel drops the changes.

**File → Settings → Logo** replaces the logo: *Choose logo …* takes a PNG or JPG and shows it at once (the picture is copied, the original stays where it is; Cancel in the settings does not undo it). *Back to built-in logo* removes it again. The logo is shown in a strip at the bottom of the main window, at most 36 points high.

Best is a wide picture of about 4:1 (like the built-in logo), for example 520 × 128 pixels, as PNG with a transparent background; twice the displayed size keeps it sharp on high-resolution screens. Use a colour that reads on light and dark colour schemes. At most 1 MB and 2048 × 2048 pixels. Without an own logo the built-in ODMP logo is shown, in light or dark ink to match the theme.

The file is `logo.png` (or `logo.jpg`) in `%LOCALAPPDATA%\OdmpScore\logo`; it can also be put there by hand and applies after the next start.

## Sharing settings over the home network

Several boards can take over the same settings. On the **Home network** group of the settings, enter the same **passphrase** (at least 4 characters) on every board and tick *Accept settings and colours from other boards* on those that should listen. On the board where you made the settings, click **Send settings to the home network**: every board with the same passphrase that accepts settings takes them over at once and shows a note in the status line. A new language applies there after a restart.

What is sent: the rule defaults, the input options (impossible scores, pause of the computer, CSV auto-save on or off), the display (colour scheme, own colours, text size, which zones and statistics are shown), the language and the shortcuts. The values in the open settings window are sent, so you do not have to save first; the colours are the ones in use. What stays on each computer: address and token of the receiver, device name, time zone, folders, logo, full screen and the debug line.

How it works and what to know: the settings travel as one signed UDP message to port 45454 on the local network (a broadcast, nothing goes to the internet). The passphrase is never sent; a message signed with another passphrase, a changed or an old message is ignored. Boards that do not tick *Accept settings* never change. While the settings window is open on a board, incoming settings are not applied there. The first start may ask Windows to allow the program in the firewall; allow it for the private network. Some routers and WLAN repeaters block broadcasts between WLAN and cable (client isolation); then the boards do not see each other.

## Updates

See [development.md](development.md#updates-on-the-boards-velopack) for installing, publishing and configuring updates.
