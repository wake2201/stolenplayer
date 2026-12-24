# StolenPlayer v0.1.10 · Two-PC acceptance checklist

Build: v0.1.10, protocol 74. Both PCs must run it; v0.1.9 is refused at join.
Archive: `StolenPlayer-v0.1.10-QA.zip`. **P1** = host, **P2** = client.
Use a copy of your save. After each block, keep `BepInEx\LogOutput.log` and the mod's `plugin.log` from both PCs.

**Nothing in this build has been verified in the running game yet.** Do every row twice, the second time with the roles swapped, and mark both results PASS / FAIL.
This build adds no gameplay. Anything that behaves differently from v0.1.9 is a defect.

## 1 · Connection and sending

| # | Do | Expect | P1 acts | P2 acts |
|---|---|---|---|---|
| 1.1 | Host, join, play 10 minutes | no disconnects, no new errors in either log | | |
| 1.2 | Walk, run and turn beside each other | the other player moves at least as smoothly as in v0.1.9 | | |
| 1.3 | One drives fast through curves, the other watches from outside, then rides along | smooth, no jumping forwards or backwards | | |
| 1.4 | Travel to another region together while the other PC loads more slowly | connection survives the loading screen, both arrive | | |
| 1.5 | Hold the window's title bar for 3 seconds while moving, then let go | one jump to the current position, no fast replay of old movement | | |
| 1.6 | Limit one PC to 30 FPS, the other runs freely | both players and cars move smoothly on both screens | | |
| 1.7 | P2 leaves and joins again; P1 stops hosting and hosts again | works as before, the game closes normally | | |

## 2 · Travel and world objects

Log words: `WORLD_CENSUS`, `WORLD_CENSUS_PASS`.

| # | Do | Expect | P1 acts | P2 acts |
|---|---|---|---|---|
| 2.1 | Visit every region and the hideout, each one twice in the same session | no digest mismatch; from the second visit on the line says `single pass` | | |
| 2.2 | On the second visit open doors and drawers, take loot, use switches | correct object on both PCs | | |
| 2.3 | P2 joins while P1 is already in a region | same objects, same states | | |

**The first visit to a scene in each session searches twice on purpose** (old and new way are compared). Only later visits can be faster.

## 3 · Jobs and the hacking minigame

Log words: `MISSION`, `MISSION_STATS`.

| # | Do | Expect | P1 acts | P2 acts |
|---|---|---|---|---|
| 3.1 | Start, win and cancel the hacking minigame | job list unchanged afterwards for both players; `kept=` rises | | |
| 3.2 | Accept or finish a job while the other player is in the minigame | correct status for both after the minigame | | |
| 3.3 | Travel, reload the save, host again | job list is correct each time | | |

## 4 · Menus

| # | Do | Expect | P1 acts | P2 acts |
|---|---|---|---|---|
| 4.1 | Open and close F8 ten times, in the main menu and in game | complete on the first visible frame, no flicker, no errors | | |
| 4.2 | Type in the address, port and code fields, use every button | as in v0.1.9 | | |
| 4.3 | Mouse pointer and camera after closing the menu | as in v0.1.9 | | |
| 4.4 | F10 developer menu, if you use it | as in v0.1.9 | | |
| 4.5 | Update notice in the main menu, hearts, name tag | visible with F8 closed | | |
| 4.6 | TAB, inventory and map in multiplayer | no pause, as in v0.1.9 | | |

## 5 · Regression

| # | Do | Expect | P1 acts | P2 acts |
|---|---|---|---|---|
| 5.1 | Load a v0.1.9 campaign, save, reload | money, cars, items, missions unchanged | | |
| 5.2 | Residents see and hear each player on their own | as in v0.1.9 | | |
| 5.3 | Two separate police pursuits | as in v0.1.9 | | |
| 5.4 | Traffic on both PCs over 10 minutes | same cars, none twice, wheels turn | | |
| 5.5 | Carry, throw and drop items, load a car | each item once | | |
| 5.6 | Steal and deliver a car together, shared vans, keypads, gas, mailboxes | as in v0.1.9 | | |
| 5.7 | Single player | no change | | |

## 6 · Performance comparison

Set `PerfStats = true` under `[Debug]` in the mod's config file on both PCs.
Play the same route for about 15 minutes with v0.1.9 and then with v0.1.10: same settings, same two regions, each region visited twice. Keep all four logs.

| Compare | Log line | Offline expectation |
|---|---|---|
| Player snapshots per 30 s | `SYNC_STATS` | about 600 (v0.1.9: 549 at 110 FPS) |
| One-way delay | `LATENCY` | lower by about 8 ms on average |
| Object search | `WORLD_CENSUS ... search=` | lower from the second visit on; amount unknown |
| Job list rebuild | `MISSION ... read in`, `MISSION_STATS buildMax=` | fewer rebuilds; time unknown |
| Frame times, GC, network rate | `PERF` | no forecast; this is the only valid FPS comparison |
