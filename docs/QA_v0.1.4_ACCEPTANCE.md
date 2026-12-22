# StolenPlayer v0.1.4 · Two-PC acceptance checklist

Build: v0.1.4, protocol 73. Both PCs must run it; v0.1.3 is refused at join.
Archive: `StolenPlayer-v0.1.4-QA.zip`. **P1** = host, **P2** = client.
Use a copy of your save. After each block, keep `BepInEx\LogOutput.log` from both PCs.

**Nothing in this build has been verified in the running game yet.** Mark each row PASS / FAIL.

## 1 · Repeated arrests in the Jail

Log words: `JAIL`, `LIFE JAIL`, `NER`, `ASSOCIATE`.

| # | Do | Expect | Result |
|---|---|---|---|
| 1.1 | Both in the Jail, cell opened, crowbar taken. A guard catches P1 | caught screen for about 1.5 s, then both load the Jail and stand in the cell; doors and locks closed, crowbar back, guards on their normal routes | |
| 1.2 | Same with P2 caught | same | |
| 1.3 | Repeat 1.1 / 1.2 at least five times, alternating | every attempt starts the same way; nobody is arrested while standing in the closed cell | |
| 1.4 | Both caught at nearly the same moment | one reset (`JAIL reset committed` once in the host log) | |
| 1.5 | Free the associate, then get caught | she is gone from the corridor after the reset; note whether she can be freed again (see the known limit below) | |
| 1.6 | P1 in the Jail, P2 in Madison Street. P1 is caught | only P1 reloads; P2 keeps playing, position and cars unchanged | |
| 1.7 | Same with the roles swapped | same | |
| 1.8 | P2 leaves the game while a reset loads | P1 can play after the wait (at most 25 s) | |
| 1.9 | Both escape after several resets | normal escape, story advances once, no second reward | |
| 1.10 | Hardcore save: get caught twice, leave one confiscated item lying in the Jail | the item is still there after the reset, and not doubled | |

## 2 · Penalties

| # | Do | Expect | Result |
|---|---|---|---|
| 2.1 | Get arrested in Madison Street | 5 % (10 % without hearts) once, one heart less | |
| 2.2 | Get caught three times inside the Jail, both players | money and hearts unchanged on both PCs | |
| 2.3 | Escape, then get arrested outside | normal penalty again | |

## 3 · Update notification

Rows 3.1 to 3.3 can be tested now. Rows 3.4 to 4.6 need a public release that is newer than v0.1.4.

| # | Do | Expect | Result |
|---|---|---|---|
| 3.1 | Start the game with internet | no window; log says `UPDATE none` | |
| 3.1a | Start the game twice within a few minutes | both logs have an `UPDATE ... (GitHub, ...)` line, none says `cached answer`; `update-check.txt` holds only `dismissed=` | |
| 3.2 | Start without internet | game and F8 menu work normally; at most three `UPDATE check failed` lines | |
| 3.3 | `CheckForUpdates = false` | no request, log says `UPDATE check off` | |
| 3.4 | A newer release is public | window "New Update Available" with installed and available version; pointer and all buttons work; the three links open the right pages | |
| 3.5 | Later, then restart | window stays closed, notice line and F8 menu still show the offer | |
| 3.6 | Load a save, host, join | nothing about updates on screen | |

## 4 · Installation and rollback (needs a newer release)

| # | Do | Expect | Result |
|---|---|---|---|
| 4.1 | Update, Download and install, restart | "Update installed", footer shows the new version; config, saves and other mods unchanged | |
| 4.2 | Cancel during the download | back to the offer, nothing changed | |
| 4.3 | Pull the network cable during the download | message within about 30 s, nothing changed | |
| 4.4 | Let the download finish, close and reopen the update window and the F8 menu | "Restart Required" with the version; only Restart Now and Later; one `approved by the player` line in the log | |
| 4.4a | Restart, then start once more | "Update installed" once; the installed version is not offered or installed again | |
| 4.4b | A still newer release becomes public | it is offered at the next game launch | |
| 4.4d | Restart Now | the game closes, starts again by itself with the mod loaded (F8 works), "Update installed", new version in the footer; Steam launch options still active | |
| 4.4e | Later, play, quit, start normally | the staged update is installed; no second download in the log | |
| 4.4f | Prepare a session in F8, open the update details | Restart Now is disabled until the session is stopped | |
| 4.4c | Two game instances at the main menu, both show the offer. Finish the download in one, then choose Download and install in the other | the other shows "Restart Required" without a download | |
| 4.5 | End the game in Task Manager right after the start that installs | next start restores the old version or finishes the new one; the game starts | |
| 4.6 | Second game instance open while the first restarts | update waits, no error | |

## 5 · Performance

Set `PerfStats = true` under `[Debug]` on both PCs. Play ten minutes on the same route with v0.1.3 and v0.1.4.

| # | Compare | Expect | Result |
|---|---|---|---|
| 5.1 | `PERF` lines: average FPS, 1 % low, mod cost, GC count | v0.1.4 not worse | |
| 5.2 | `WORLD_STATS ... update avg` | at or below the 31 to 39 us of the logged v0.1.3 and older runs | |
| 5.3 | Jail reset: `JAIL attempt N ready here after X s` | close to a normal Jail load | |

## Known limit

After the story has moved on to the step that follows freeing the associate, the original game itself does not put her back into the cell. The reset keeps that behaviour.
