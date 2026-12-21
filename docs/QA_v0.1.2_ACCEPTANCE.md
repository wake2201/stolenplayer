# StolenPlayer v0.1.2 · Two-PC acceptance checklist

Build: v0.1.2, protocol 71 (both PCs must run it; a v0.1.1 peer is refused at join).
QA archive: `StolenPlayer-v0.1.2-QA.zip` (made by `tools\package.ps1 -Label QA`).
Roles: **P1** = host, **P2** = client. Collect `BepInEx\LogOutput.log` from both PCs after each block.

## Status legend

| Status | Meaning |
|---|---|
| Implemented | Code is in this build |
| Automated | Covered by the offline suite (`tools\build.ps1 -Test`, W115 + the existing suites) |
| Manual | Needs this two-PC checklist. **None of v0.1.2 has been verified in game on two PCs yet.** |

| # | Fix | Implemented | Automated | Manual (two PCs) |
|---|---|---|---|---|
| 1 | Post-prologue starter car + P2 starter items, once | yes | W115 C1.* | pending |
| 2 | P2 on-foot travel parity, first hideout journey | yes (tests pin the existing behaviour) | W115 T2.* | pending |
| 3 | Shared story pickups (drone): one advance, one drone each | yes | W115 M3.* | pending |
| 4 | Consumed heavy objects stay consumed | yes | W115 K4.* | pending |
| 5 | Wanted posters / recognition for both players | yes | W115 R5.* | pending |
| 6 | Jail associate cell + story23 shared | yes (associate movement **not** replicated) | W115 J6.* | pending |
| 7 | No recapture loop in the jail cell | yes | W115 J7.* | pending |
| 8 | Hearts / penalty audit | no change needed | W115 H8.* (replay of the 0.1.1 logs) | pending |

## 1 · Starter car and P2 starter items

1. Start a new campaign on P1, then prepare the session before the prologue ends. P2 joins.
2. Finish the prologue.
   - Expected: the starter car exists **once** in the campaign.
   - Log: no second `FLEET` registration.
3. On P2, open the inventory.
   - Expected: crowbar and flashlight are present.
   - Host log: `P2INV prologue starter grant committed once`.
4. Disconnect P2, reconnect, then reload P1's save.
   - Expected: no second car and no extra crowbar or flashlight.

## 2 · First hideout journey on foot

1. After the prologue, P2 walks (no car) to the hideout travel point and travels.
   - Expected: travel works exactly as it does for P1.
   - P2 log: no `TRAVEL ... refused`.

## 3 · Drone story pickup

1. At the drone story step, **P2** picks up the drone.
   - Expected: the story advances once (both HUDs show the next step).
   - P1 later has its own drone. Host log: `P2INV mission item ... owed to Player 2` (when P1 picked) or the P2 pickup `ACCEPTED`; host log after a claim: `P2INV mission grant #... claimed by Player 2`.
2. Repeat on a fresh save with **P1** picking it up.
   - Expected: P2 receives its own drone within ~2 s.
3. Both players press E on the drone in the same second.
   - Expected: one pickup wins, the story advances once, each player ends up with exactly one drone.
4. P2 disconnects before the claim, then reconnects.
   - Expected: the drone is claimed once after reconnecting, never twice.
5. Ordinary loot check: P1 picks up a normal valuable.
   - Expected: P2 does **not** receive a copy.

## 4 · Heavy objects (computer cargo #2 / TV cargo #3)

1. P1 loads the computer into the car (cargo #2), drives to the junkyard, and sells it.
   - Expected: paid once.
   - Expected after leaving and re-entering the house: the computer is not back in the room and not back in the car.
2. Same with the TV (cargo #3). Then save, quit and reload.
   - Expected: no TV in the car or the house.
   - Host log: `CARGO host save ... (0 shared)` and no `host-local` object for it.
3. P2 sells a heavy object while P1 is in another region.
   - Expected: paid once; P1's scene never shows the object again.
4. Note: a v0.1.1 save may already contain the duplicate in the original car keys. It is not repaired retroactively.

## 5 · Wanted posters and recognition

1. P1 triggers a police chase in Madison Street twice, so the location alert reaches ≥ 3.
   - Expected on P2 (in Madison Street): posters are visible after its next scene entry.
   - P2 log: mirror write of `madison`.
2. P2 without a ski mask does something illegal in front of pedestrians.
   - Expected: pedestrians can recognize **P2** ("you are recognized", police chase) even when P1 is not recognized or is wearing a ski mask.
3. P2 wears the ski mask.
   - Expected: P2 is not recognized; P1 (no mask) still can be.
4. P2 causes a chase.
   - Host log: `RECOGNITION host ran the original SetAlert ... for P2`.
5. Take down all posters of a location (on either PC).
   - Expected: the alert ends for both. A player who was recognized there gets `RECOGNITION shared alert ... ended`.

## 6 · Jail: associate cell (story23)

1. Reach story22 ("get caught") and both get arrested (Go to Jail).
2. **P2** lockpicks the associate's cell.
   - Expected on both PCs: the cell is open, the story moves to story24 once, and each PC shows the associate.
   - Client log: `STORY Player-2 story 27 'story23' via AssociateJail` proposed, then `Accepted` or `Stale`.
3. Repeat with **P1** opening the cell.
   - Expected: the same result, story advanced once.
4. Repeat with P1 **outside** the jail, so only P2 is inside.
   - Expected: P2 frees the associate and the host story still advances.
5. Known limitation: the associate follows each player on that player's own PC. Her position is not the same on both screens.

## 7 · Jail recapture loop

1. P2 escapes the cell and stays in the jail (P2 now simulates the jail NPCs). P1 gets arrested and lands in the closed cell.
   - Expected: P1 is **not** tazed or arrested while sitting in the closed cell.
   - Host log: no `Tazed ... on this PC's player` within seconds of `JAIL arrival`.
2. P1 leaves the cell (door open) and walks in front of a guard.
   - Expected: the guard reacts normally. This is a valid encounter, not invulnerability.
3. The same with roles swapped (P1 escaped, P2 arrested).

## 8 · Hearts and death penalty

1. Each player dies or is arrested three times in a row (no hideout visit).
   - Expected: hearts go 2 → 1 → 0, penalties are 5%, 5%, then 10% of the shared wealth (cash + bank), charged to cash.
   - Expected: one `LIFE TRANSACTION` line per death on the host.
2. P2 disconnects right after dying and reconnects.
   - Expected: no second charge for that death (`REPLAY, nothing charged again` if it was re-reported).
3. The HUD on both PCs shows each player's own hearts and the next percentage.
4. In an ordinary (not developer test) campaign, cash never refills on its own.
5. After being caught, Continue respawns the player beside their own parked car when one is in the area.

## Logs to attach

- `LogOutput.log` from both PCs for every failed step, with the step number.
