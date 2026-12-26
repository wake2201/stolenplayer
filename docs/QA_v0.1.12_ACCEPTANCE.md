# StolenPlayer v0.1.12 · Two-PC acceptance checklist

Build: v0.1.12, protocol 74. Both PCs must run it; v0.1.10 and v0.1.11 are refused at join.
New since v0.1.11: the shared getaway cars (rows 2.15 to 2.28). Test these first. The other rows cover v0.1.11; no two-PC result for it has been recorded yet.
Archive: `StolenPlayer-v0.1.12-QA.zip`. **P1** = host, **P2** = client.
Use a copy of your save. After each block, keep `BepInEx\LogOutput.log` and the mod's `plugin.log` from both PCs.

**Nothing in this build has been verified in the running game yet.** Do every row twice, the second time with the roles swapped, and mark both results PASS / FAIL.

## 1 · Skill purchases

Log words: `PROGRESS`.

| # | Do | Expect | P1 acts | P2 acts |
|---|---|---|---|---|
| 1.1 | Exactly enough points for one skill: both open it and click Learn at the same moment | learned once, paid once, 0 points on both PCs, never a negative number | | |
| 1.2 | Points for one skill, both buy a different one at the same moment | one purchase succeeds, the other does nothing | | |
| 1.3 | Points for both skills, buy two different ones at the same moment | both learned, both paid once | | |
| 1.4 | Leave the skill page open while the other player buys that skill | the page updates, no Learn button is left for it | | |
| 1.5 | Double-click Learn quickly | one purchase | | |
| 1.6 | P2 buys, disconnects at once and joins again | points and skills are the same on both PCs | | |
| 1.7 | Load the campaign that had negative points | corrected once, a line in the log explains it | | |

## 2 · Heists

Do this for **every** heist you can start: Drug Farm, Warehouse, Central Bank, Forestside Resort, Haunted Mansion, Museum, gun range.
Log words: `NER`, `WOBJ`, `WLOOT`, `NPCACTOR`, `MISSION`.

| # | Do | Expect | P1 acts | P2 acts |
|---|---|---|---|---|
| 2.1 | One player starts the heist, the other follows through the heist board | both are in the same heist and see each other move | | |
| 2.2 | Watch the guards together from two places | same guards, same place, same movement | | |
| 2.3 | Open doors, windows, locks and safes; use switches and keypads | same state on both PCs | | |
| 2.4 | Take ordinary loot, both reach for the same item | one player gets it, it disappears for both | | |
| 2.5 | Take the objective: gold bars, diamond earrings, forklift key, ouija board, SkyEye drone | works for both players, each object exists once | | |
| 2.6 | Split the bank's gold bars between both players | the story step counts both inventories | | |
| 2.7 | Trigger a laser, a gas detector and a security camera, each player once | the alarm starts once, the wanted star goes to the player who caused it | | |
| 2.8 | Let a guard notice and chase one player, then the other | the guard follows the right player and is visible doing so on both PCs | | |
| 2.9 | Haunted Mansion: priest and other creatures | same position and behaviour on both PCs | | |
| 2.10 | One player is caught or dies, the other stays | the other player's heist goes on; the caught player can return | | |
| 2.11 | One leaves the heist and comes back; then both leave and start again | first case: state kept. Second case: original new state | | |
| 2.12 | P2 disconnects inside a heist and joins again | P2 is in the hideout and can start the same heist again; no item or reward twice | | |
| 2.13 | Finish the heist and hand in the objective | story advances once, reward once | | |
| 2.14 | Jobs inside heist places (vault photo, resort photos, warehouse package) | complete once, status the same for both | | |

### Getaway cars

Log words: `TRAVEL`, `ARRIVAL`, `VEHICLE`, `JOINT`, `HEIST ... is empty`.
Drug Farm, Forestside, Haunted Mansion, Museum and gun range have a getaway car. Warehouse and Central Bank have none in the original game: you leave the warehouse with the forklift and the bank on foot.

| # | Do | Expect | P1 acts | P2 acts |
|---|---|---|---|---|
| 2.15 | In all five car heists: one starts at the board, the other starts the same heist afterwards | one car at the original spot, the same on both PCs; the other garage car stays home | | |
| 2.16 | Both click Start at almost the same moment | one car, both arrive, neither inside the other or the car | | |
| 2.17 | The player who did not bring the car starts the heist first the next time | works even if the other player used that car last | | |
| 2.18 | One drives, the other watches; then swap the driver | smooth, same place, doors, lights and sound on both PCs | | |
| 2.19 | Get in as passenger and leave across the map border (Forestside, Museum, gun range) | driver picks the destination, both arrive with the car | | |
| 2.20 | Drug Farm and Haunted Mansion: the driver gets in, which opens the travel menu; the passenger gets in; then the driver picks the hideout | both and the car arrive in the hideout | | |
| 2.21 | One is wanted: try to get in together. Then get wanted while riding together | no shared entry; the passenger is let out safely, as in Madison Street | | |
| 2.22 | One leaves on foot, the other stays, then leaves | the car stays with the second player and comes home with them | | |
| 2.23 | Both are arrested or leave without the car, then look in the hideout | the car is back in the garage, once | | |
| 2.24 | P2 loses the connection in a heist, joins again and starts the same heist | P2 comes back in the hideout, finds the same car in the heist | | |
| 2.25 | Restart a heist after a failed attempt | fresh heist, car at its original spot | | |
| 2.26 | P1 saves and quits in a heist, then continues | the car is there | | |
| 2.27 | Warehouse: steal the forklift. Forestside: take the golf cart | visible to both, delivered once, paid once | | |
| 2.28 | Sit in the only free car in the hideout while the other starts a heist | the heist starts on foot, your car stays | | |

## 3 · Wanted stars

Log words: `WANTED`, `a non-NPC caller (...)`, `disturb`.

| # | Do | Expect | P1 acts | P2 acts |
|---|---|---|---|---|
| 3.1 | Enter every region five times without doing anything | no star | | |
| 3.2 | One player makes noise near a resident for a while; five minutes later the other makes one short noise there | no immediate police call for the second player | | |
| 3.3 | The second player keeps making noise | the original warning steps, then a police call | | |
| 3.4 | Break in while seen | star as before | | |
| 3.5 | Stand in front of a security camera at Forestside | star; the log names the source of the call | | |
| 3.6 | Both players wanted at the same time | two separate pursuits, as before | | |

If a star still appears for no reason, note the time. The log line `a non-NPC caller (...)` now says what called the police.

## 4 · Arrival

| # | Do | Expect | P1 acts | P2 acts |
|---|---|---|---|---|
| 4.1 | Follow a teammate who is far away from the car | you arrive at the region's car, not beside the teammate | | |
| 4.2 | Both travel at the same moment | both arrive at the car, not inside each other | | |
| 4.3 | Travel together in one car | both arrive in the car, as before | | |
| 4.4 | The teammate is driving the region's car at that moment | original arrival point | | |
| 4.5 | P2 joins while P1 is standing in a victim's house | P2 does not appear in the house | | |
| 4.6 | Respawn after death or arrest | as in v0.1.10 | | |

## 5 · Residents after an arrest

Log words: `ends its capture of P`, `captures recorded`.

| # | Do | Expect | P1 acts | P2 acts |
|---|---|---|---|---|
| 5.1 | Let an armed resident catch you | once you are back, they return to their routine within a few seconds | | |
| 5.2 | The same while the other player is being chased by that resident | the chase of the other player continues | | |
| 5.3 | Let a guard and a dangerous pedestrian catch you | the same | | |
| 5.4 | The player who came to the region first leaves it, the other stays | residents keep walking, none stands still | | |
| 5.5 | Get noticed again after 5.1 | the resident reacts normally | | |

## 6 · Regression

| # | Do | Expect | P1 acts | P2 acts |
|---|---|---|---|---|
| 6.1 | Load a v0.1.10 and a v0.1.11 campaign, save, reload | money, cars, items, missions unchanged | | |
| 6.2 | Drive, ride along, load heavy items, travel | as in v0.1.10 | | |
| 6.3 | Shop, shared money, storage | as in v0.1.10 | | |
| 6.4 | Hearts, death, jail for one and for both | as in v0.1.10 | | |
| 6.5 | Neighborhood jobs, hacking minigame, keypads, gas, mailbox cameras | as in v0.1.10 | | |
| 6.6 | Update notice in the main menu | shown for newer releases only | | |
| 6.7 | Single player, including a heist | no change | | |

## 7 · Performance

Set `PerfStats = true` under `[Debug]` on both PCs. Play 15 minutes with v0.1.10 and v0.1.12 on the same route, then one heist with v0.1.12. Compare the `PERF`, `SYNC_STATS` and `LATENCY` lines. Outside heists they should not differ. No frame rate has been measured for this build.
