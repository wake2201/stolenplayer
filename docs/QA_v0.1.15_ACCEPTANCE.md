# StolenPlayer v0.1.15 · Two-PC acceptance checklist

Build: v0.1.15, protocol 74, archive `StolenPlayer-v0.1.15-QA.zip`. Both PCs must run it; v0.1.14 is refused at join. **P1** = host, **P2** = client.
Use a copy of your save. After each block, keep `BepInEx\LogOutput.log` and the mod's `plugin.log` from both PCs.

**Nothing in this build has been verified in the running game yet.** Mark each result PASS / FAIL.

Tools stay personal. To start from the board, each player needs their own: Warehouse = stethoscope; Central Bank = hacking laptop and tranquilizer gun; Museum = auto lockpick and glass cutter; gun range = auto lockpick; Drug Farm = Basic Lockpicking Tool and stethoscope; Forestside = auto lockpick and shovel; Haunted Mansion = Basic Lockpicking Tool, stethoscope and flashlight. The board shows the same list.

## 1 · Your existing campaign (do this first)

Log words: `HEISTPLAN`, `P2INV mission grant`.

| # | Do | Expect | Result |
|---|---|---|---|
| 1.1 | Load the campaign in which only P1 has the Warehouse plans, P2 joins | within a few seconds P2 has the plans; money unchanged | |
| 1.2 | P2 opens the heist board and selects the Warehouse | plan requirement met, information pages open; Start works if P2 has a stethoscope | |
| 1.3 | P2 starts the heist, P1 follows | both are in the same heist | |
| 1.4 | Save, quit, load, P2 joins again | both still have exactly one plan each, money unchanged | |

## 2 · Getting a plan

| # | Do | Expect | P1 acts | P2 acts |
|---|---|---|---|---|
| 2.1 | Pick up the Warehouse plan (Madison Street 107) | both have it, the object is gone on both PCs, the story continues once | | |
| 2.2 | Pick up the Central Bank plan (Hillville 202) | the same | | |
| 2.3 | Buy the Drug Farm, gun range and Museum plan in the shop ($1500 / $2000 / $2500) | both have it, the shared money drops once by that price | | |
| 2.4 | The other player has the heist board open on that heist | the board updates without closing it | | |
| 2.5 | The other player has the shop open on that plan | it shows Sold Out, clicking Buy changes nothing | | |
| 2.6 | Both click Buy for the same plan at the same moment, several tries on a copy of the save | price paid once, one plan each | | |
| 2.7 | P2 disconnects right after the purchase and joins again | both have the plan, paid once | | |
| 2.8 | Buy a plan, travel at once | both have it after the scene change | | |
| 2.9 | P1 buys a plan and quits without saving, then loads | both have the plan, the price is paid once | | |

## 3 · Nothing unearned

| # | Do | Expect | P1 acts | P2 acts |
|---|---|---|---|---|
| 3.1 | Campaign in which nobody has a plan | no plan appears, the board stays locked | | |
| 3.2 | Plan present, but a required tool, skill or the garage is missing | Start stays locked, as in the original | | |
| 3.3 | Select all seven heists on both PCs | same requirements and pages, apart from your own tools | | |

## 4 · Haunted Mansion creatures

Log words: `NER`, `creatures`.

| # | Do | Expect | P1 acts | P2 acts |
|---|---|---|---|---|
| 4.1 | Start the game and a session, read both logs | no `NER adapter 'creatures' failed`, no `Could not find property ... maxSpeed` | | |
| 4.2 | Enter the mansion together, watch the priest and the imps from two places | same place and movement on both PCs | | |
| 4.3 | Let the priest notice and chase one player, then the other | follows the right player, visible on both PCs | | |
| 4.4 | One player looks at a mannequin, the other looks away; then both look away | it stands still while one of you looks, then moves on both PCs | | |
| 4.5 | One player is caught, the other stays | the heist goes on for the other player | | |
| 4.6 | The player who came first leaves, the other stays | the creatures keep moving | | |

## 5 · Regression

| # | Do | Expect | P1 acts | P2 acts |
|---|---|---|---|---|
| 5.1 | Buy ordinary items and tools, also both at once | each player gets their own, each is paid | | |
| 5.2 | Pick up the drone in the story | each player has one drone, as before | | |
| 5.3 | Normal loot, storage, travel, getaway cars, police | as in v0.1.14 | | |
| 5.4 | Single player: buy a plan, start a heist | as in the original | | |
| 5.5 | Madison Street: P2 arrives first, P1 joins, P2 leaves. P1 stays near the houses for at least one game hour, then read P1's log | no `simulated here but its agent is disabled`; sleeping and seated residents get up at their next walking hour | | |

The open rows of `docs/QA_v0.1.12_ACCEPTANCE.md` still apply.
