# StolenPlayer v0.1.9 · Two-PC acceptance checklist

Build: v0.1.9, protocol 74. Both PCs must run it; v0.1.8 is refused at join.
Archive: `StolenPlayer-v0.1.9-QA.zip`. **P1** = host, **P2** = client.
Use a copy of your save. After each block, keep `BepInEx\LogOutput.log` from both PCs.

**Nothing in this build has been verified in the running game yet.** Do every row twice, the second time with the roles swapped, and mark both results PASS / FAIL.

## 1 · Parked vans you can rob

Log words: `VAN`, `INTERACT`. Madison Street and Hillville only. The original has no van on about half of all days.

| # | Do | Expect | P1 acts | P2 acts |
|---|---|---|---|---|
| 1.1 | Travel to Madison together, look for a parked van | same van at the same place on both PCs, or none on both. The `VAN` line shows the same result in both logs | | |
| 1.2 | Repeat 1.1 in Hillville | same | | |
| 1.3 | One player opens the van's lock (drill, weld or lockpick, depending on the van) | open for both; the other player can enter without doing it again | | |
| 1.4 | One player takes an item from the van | gone for the other player | | |
| 1.5 | Both take the same item at the same moment | one player gets it | | |
| 1.6 | One player travels to the region later than the other | same van, same open doors, same missing items | | |
| 1.7 | P2 disconnects and joins again beside the van | same van and state | | |
| 1.8 | Both leave the region and return | a new choice, again the same on both PCs. A van whose main item was stolen does not return | | |

## 2 · Micro camera in mailboxes

Log word: `INTERACT mailbox`.

| # | Do | Expect | P1 acts | P2 acts |
|---|---|---|---|---|
| 2.1 | Place a camera in a mailbox | one camera less in your inventory; the other player cannot place a second one there | | |
| 2.2 | Try to take it before 24 hours have passed | not possible for either player | | |
| 2.3 | After 24 hours the **other** player takes it | camera in that player's inventory, residents' habits discovered | | |
| 2.4 | Both take it at the same moment | one camera, one player | | |
| 2.5 | Place one, both travel away, sleep, come back | ready for both | | |
| 2.6 | Place one, P2 joins again; P1 saves, reloads and hosts again | camera and remaining time kept | | |
| 2.7 | Load a save that already has a camera in a mailbox | both players see it | | |

## 3 · Hacked keypad doors

Log word: `INTERACT`.

| # | Do | Expect | P1 acts | P2 acts |
|---|---|---|---|---|
| 3.1 | One player hacks a keypad door | unlocked for both; only this door | | |
| 3.2 | The other player opens and closes it | works, no second minigame | | |
| 3.3 | Both start the minigame on the same keypad | only the first can hack | | |
| 3.4 | Fail or cancel the minigame | still locked for both, the other player can try | | |
| 3.5 | Join again, or come to the region later | still unlocked | | |
| 3.6 | Both leave the region and return | locked again as in the original | | |
| 3.7 | Weld open a door (house or van) | open for both | | |

## 4 · Sleeping gas

Log word: `GAS`.

| # | Do | Expect | P1 acts | P2 acts |
|---|---|---|---|---|
| 4.1 | Release gas inside a house, the other player stands close by without a respirator | the other player inhales it as the holder would, and passes out if they stay | | |
| 4.2 | Same, the other player wears a respirator | no effect on them | | |
| 4.3 | Holder with respirator, other player without | only the other player is affected | | |
| 4.4 | Same outdoors | no effect (original rule) | | |
| 4.5 | Other player in another room or out of range | no effect | | |
| 4.6 | Stop the gas, walk in afterwards | no effect from the tool; fog that is still visible works as before | | |
| 4.7 | Gas on residents | they fall asleep as before | | |

## 5 · Camera after entering a car

Log words: `RESPAWN`, `car camera restored`.

| # | Do | Expect | P1 acts | P2 acts |
|---|---|---|---|---|
| 5.1 | Get arrested, respawn, get in your car as driver | camera turns freely with the mouse | | |
| 5.2 | Get arrested, respawn, get in as passenger | same | | |
| 5.3 | Get arrested three times in a row, enter the car after each | same every time | | |
| 5.4 | Get arrested while sitting in the car | same after the respawn | | |
| 5.5 | Die (not arrested), respawn, enter the car | same | | |
| 5.6 | Become wanted as passenger, get thrown out, get in again | same | | |

**If the camera is stuck without an arrest before it,** note the time: the logs only prove the arrest as a cause.

## 6 · Shop

Log word: `SHOP`.

| # | Do | Expect | P1 acts | P2 acts |
|---|---|---|---|---|
| 6.1 | P2 joins a campaign with car upgrades, both travel through every region | no `SHOP update exception` in the P2 log | | |
| 6.2 | Buy engine, traction, brakes, paint, a tool upgrade and a drone upgrade | paid once, active on both PCs at once | | |
| 6.3 | Buy and sell shares | same price and share count on both PCs | | |
| 6.4 | Travel right after a purchase | upgrade and paint are kept | | |

## 7 · Regression

| # | Do | Expect | P1 acts | P2 acts |
|---|---|---|---|---|
| 7.1 | Load a v0.1.8 campaign | money, cars, items, missions unchanged | | |
| 7.2 | Residents see and hear each player on their own | as in v0.1.8 | | |
| 7.3 | Two separate police pursuits, wanted player at a car, passenger thrown out | as in v0.1.8 | | |
| 7.4 | Drive, ride, travel together, traffic | as in v0.1.8 | | |
| 7.5 | Steal and deliver a car together, use the lift, process jewelry | as in v0.1.8 | | |
| 7.6 | Carry heavy items standing and crouched | as in v0.1.8 | | |
| 7.7 | TAB, inventory and drops | no pause, each item once | | |
| 7.8 | Normal doors, lockpicks, alarms, garage laptops | as in v0.1.8 | | |
| 7.9 | Jail reset, hearts, respawn beside the car | as in v0.1.8 | | |
| 7.10 | Single player | no change | | |

## 8 · Performance comparison

Play the same route with v0.1.8 and v0.1.9 for about 15 minutes, same settings, both players in Hillville. Keep all four logs.
Compare the lines `PERF`, `SHOP_STATS passes / avg / max / searches` (new, P2 only counts passes), `VEHICLE_STATS update avg`, `WORLD_STATS update avg`, `NER ... tick`, `LATENCY`.

## Known limits

- The driving courier van never appears: in game version 1.27c its only route is switched off. This is the original state.
- The camera in a mailbox is ready when 24 hours have passed for **either** player.
