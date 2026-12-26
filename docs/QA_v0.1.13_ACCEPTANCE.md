# StolenPlayer v0.1.13 · In-game acceptance checklist

Build: v0.1.13, protocol 74, local test package `build\test-release\StolenPlayer-v0.1.13.zip`. For a session both PCs must run it; v0.1.12 is refused at join.
New since v0.1.12: the What's New screen, the Discord button and the F8 menu layout. Gameplay code is unchanged; its open rows stay in `docs/QA_v0.1.12_ACCEPTANCE.md`.

## 0 · Install the test version

1. Close the game completely on this PC. Back up `%USERPROFILE%\AppData\LocalLow\CookieDev\Thief Simulator 2` and `%LOCALAPPDATA%\TS2MP`.
2. Steam: right-click Thief Simulator 2 > Manage > Browse local files.
3. Extract the contents of the ZIP into that folder, beside `Thief Simulator 2.exe`, and replace the existing files. Settings in `BepInEx\config` are kept.
4. Start the game through Steam. The F8 menu must show v0.1.13 at the bottom left.
5. To go back, extract the v0.1.12 release ZIP the same way.

**Manual in-game testing was intentionally skipped for this release by decision of the maintainer (2026-12-26). SKIPPED means not tested: nothing here has been verified in the running game.** The rows stay usable for a later check; one PC is enough except for row 4.3. Replace SKIPPED with PASS or FAIL only after testing.
The record of the last shown version is `%LOCALAPPDATA%\TS2MP\whats-new.txt`. Log words in `plugin.log`: `WHATSNEW`, `MENU`.
To repeat a test, close the game and delete that one file (= fresh installation) or change its line to `seen=0.1.12` (= upgrade).

## 1 · What's New screen

| # | Do | Expect | Result |
|---|---|---|---|
| 1.1 | No `whats-new.txt`, start the game, do not touch anything | the company logos end first, then the screen opens once over the main menu | SKIPPED |
| 1.2 | Look at it | version, PUBLIC ALPHA, the changelog of exactly this version, Discord section with the original symbol, Continue to Game, Close; nothing cut off or overlapping | SKIPPED |
| 1.3 | Click where Continue / New Game / Quit of the original menu are, beside and through the window | the original menu does not react; one pointer only | SKIPPED |
| 1.4 | Continue to Game | the main menu works as before, pointer and clicks normal | SKIPPED |
| 1.5 | Start the game again, twice | the screen does not open | SKIPPED |
| 1.6 | Set `seen=0.1.12`, start | opens again, "Updated from v0.1.12" | SKIPPED |
| 1.7 | Delete the file; close the screen with Close, next time with Esc, Enter and F8 (delete the file each time) | each closes it for good; F8 goes straight to the multiplayer menu | SKIPPED |
| 1.8 | Delete the file; end the game with Alt+F4 while the screen is open; start again | opens again | SKIPPED |
| 1.9 | Delete the file; during the logos press a key, then click Options at once | nothing opens over Options; the screen comes when the main page is back | SKIPPED |
| 1.10 | Delete the file; load a save before the screen appears | never appears in the world or while loading; comes at the next visit to the main menu | SKIPPED |
| 1.11 | Long notes: mouse wheel, drag the bar, arrow and page keys | text scrolls smoothly, a fade shows that more follows | SKIPPED |
| 1.12 | Join our Discord | the default browser opens the StolenPlayer invitation once; the screen stays open | SKIPPED |

## 2 · F8 menu

| # | Do | Expect | Result |
|---|---|---|---|
| 2.1 | F8 in the main menu | blue Discord button with the symbol at the upper right, What's New and Close beside it | SKIPPED |
| 2.2 | Discord | the browser opens the invitation; nothing opens without a click | SKIPPED |
| 2.3 | What's New, then Back to Multiplayer / Close / Esc / F8 | the same changelog; back in the F8 menu, typed address, port and code still there | SKIPPED |
| 2.4 | Host tab: change port, Default, Prepare Session, Copy Invitation, Code Only, choose an address, type one, Stop Hosting | all work as before | SKIPPED |
| 2.5 | Join tab: Paste, type a wrong code, Connect, Cancel | as before, hints readable | SKIPPED |
| 2.6 | While hosting is prepared open What's New and go back | the session is still prepared, same code | SKIPPED |
| 2.7 | Move the pointer over every button, hold the mouse button | hover and pressed state visible, text stays readable | SKIPPED |

## 3 · Display

| # | Do | Expect | Result |
|---|---|---|---|
| 3.1 | 1280x720, 1920x1080, 2560x1440, 3840x2160 if available, one ultrawide or 4:3 | whole window visible, text sharp enough, buttons hit where they are drawn | SKIPPED |
| 3.2 | Windowed mode, resize while the window is open | stays centred and complete | SKIPPED |

## 4 · Update window and session

| # | Do | Expect | Result |
|---|---|---|---|
| 4.1 | Only possible once a release newer than v0.1.13 is public: start with the older one | the update window offers the NEW version, What's New shows the INSTALLED one; never both at once | SKIPPED |
| 4.2 | Only possible with such a release: install it with Restart Now | What's New opens for the new version; no second window that only says "Update installed" | SKIPPED |
| 4.3 | Two PCs: host and join a session, play, return to the main menu | no window during joining, loading or play | SKIPPED |
| 4.4 | `Updates.CheckForUpdates = false` | What's New still works, no request is made | SKIPPED |
