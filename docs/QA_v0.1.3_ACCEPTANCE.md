# StolenPlayer v0.1.3 · Two-PC acceptance checklist

Build: v0.1.3, protocol 72. Both PCs must run it; v0.1.2 is refused at join.
Archive: `StolenPlayer-v0.1.3-QA.zip`. **P1** = host, **P2** = client.
Use a copy of your save. After each block, keep `BepInEx\LogOutput.log` from both PCs.

**Nothing in this build has been verified in the running game yet.** Mark each row PASS / FAIL.

## 1 · Campaign by Player 2 alone (P1 stands still)

| # | Do | Expect | Result |
|---|---|---|---|
| 1.1 | Stage "Learn 'Marking'" to "Enter planning mode": P2 goes to the marked spot at 15:00, marks the 103 tenant, opens planning mode | each step advances once on both PCs | |
| 1.2 | P2 drives home, uses the computer, accepts the 102 job | story advances; P1's computer is not stuck in the tutorial | |
| 1.3 | P2 smashes the things in 102 | chase starts on P2's PC only; P2's escape advances the story | |
| 1.4 | P2 buys the camera module and flyby upgrades | one charge at the original price; host log has no `NullReferenceException` | |
| 1.5 | Repeat 1.1 on another save with P1 acting | same result | |

## 2 · Practice and HellNeighbour

| # | Do | Expect | Result |
|---|---|---|---|
| 2.1 | Both players open the practice lock at 102 and the one in the hideout | works for both, repeatable | |
| 2.2 | P2 tries a real story lock too early | stays protected | |
| 2.3 | Both keep the job page open while the shared level reaches 3 | "Destroy the garden gnome" (103) appears on both PCs | |
| 2.4 | P2 accepts and completes it | done on both, paid once | |

## 3 · Excavation

| # | Do | Expect | Result |
|---|---|---|---|
| 3.1 | P2 digs up a hole in Madison, P1 watches | mound gone on both, one loot item, either player can take it once | |
| 3.2 | P1 digs in the hideout | object visible for both | |
| 3.3 | Save, restart, rejoin | dug holes stay dug | |

## 4 · Jail

| # | Do | Expect | Result |
|---|---|---|---|
| 4.1 | P1 is arrested three times in a row, P2 not in jail | cell closed every time, no instant re-arrest | |
| 4.2 | Same with P2 arrested | same | |
| 4.3 | Both in jail; P2 opened the cell; P1 is arrested again | P2's escape continues | |
| 4.4 | P2 frees the associate and leads her out | P1 sees the same associate at the same place following P2; story advances once | |
| 4.5 | Same with P1 freeing her | mirrored | |

## 5 · Stolen cars, contracts, counters

| # | Do | Expect | Result |
|---|---|---|---|
| 5.1 | P2 steals the red car at 106 and leaves the area | P2 arrives at the hideout, story advances, car stands in both garages, gone from 106 on both | |
| 5.2 | P2 takes off transmission and catalytic converter | parts gone on both PCs, each part once in the locker | |
| 5.3 | P2 takes both parts from the locker and sells them on Blackbay | story advances, paid once | |
| 5.4 | P2 delivers and sells the Prospect at Car Service | paid once; P1 can no longer sell it | |
| 5.5 | P2 completes a contract | reward once, count shown on both, contract gone on both | |
| 5.6 | P2 sells a heavy item in the stage "steal 10 heavy items" | counter +1 on both | |

## 6 · Police and regression

| # | Do | Expect | Result |
|---|---|---|---|
| 6.1 | Both players chased at the same time; one is arrested | the other chase continues unchanged | |
| 6.2 | One wanted player tries to enter the car / be a passenger | existing restrictions unchanged | |
| 6.3 | v0.1.2 items: starter car and tools, shared drone pickup, heavy computer / TV, wanted posters, respawn at own car | unchanged | |
