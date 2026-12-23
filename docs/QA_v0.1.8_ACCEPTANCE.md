# StolenPlayer v0.1.8 · Two-PC acceptance checklist

Build: v0.1.8, protocol 74. Both PCs must run it; v0.1.7 is refused at join.
Archive: `StolenPlayer-v0.1.8-QA.zip`. **P1** = host, **P2** = client.
Use a copy of your save. After each block, keep `BepInEx\LogOutput.log` from both PCs.

**Nothing in this build has been verified in the running game yet.** Do every row twice, the second time with the roles swapped, and mark both results PASS / FAIL.

## 1 · Preparing a theft

Log words: `THEFT`, `STOLEN`, `INTERACT`.

| # | Do | Expect | P1 acts | P2 acts |
|---|---|---|---|---|
| 1.1 | One player hacks a garage with the laptop | the garage is open for both; the other player can close and open it | | |
| 1.2 | Hillville, Mecenas RS or Prospect: disarm the alarm | alarm icon gone on both PCs; the other player drills the door without an alarm | | |
| 1.3 | One player disarms the alarm while the other drills the same car | both work at the same time, both results count | | |
| 1.4 | Both start drilling the same door | only the first one drills; the second can start after the first one stops | | |
| 1.5 | Drill the door with the alarm still active | lights and alarm sound on both PCs | | |
| 1.6 | Fail the alarm minigame | same as 1.5 | | |
| 1.7 | Thunderdrive or Vixen: unlock with the cloned key signal | door open on both PCs | | |
| 1.8 | One player opens the lock, the other gets in and does the ignition (cables or PDA) | engine starts; after getting out, the first player can start the car without the minigame | | |
| 1.9 | Leave the region with both players, come back | car is back in its place, locked again (as in the original) | | |

## 2 · Driving together

Log words: `STOLEN`, `VEHICLE`, `PASSENGER`.

| # | Do | Expect | P1 acts | P2 acts |
|---|---|---|---|---|
| 2.1 | Drive a stolen car while the other player watches from outside | one car, smooth movement, wheels, lights, engine sound, visible driver | | |
| 2.2 | The other player gets in as passenger. Try all seven cars that have two seats | **look at the passenger position:** only the golf cart has an original seat, the others are mirrored to the driver | | |
| 2.3 | Forklift: try to ride along | not possible (one seat) | | |
| 2.4 | Driver gets out, the passenger or other player drives on | control changes, the car does not jump | | |
| 2.5 | The driver becomes wanted during the ride | car brakes, the passenger is released safely, the driver can go on | | |
| 2.6 | The passenger becomes wanted during the ride | same | | |
| 2.7 | A wanted player tries to enter the occupied car | refused | | |
| 2.8 | The driver's connection drops | the car stays and the other player can use it | | |
| 2.9 | Your Ranger is in the same region | the Ranger is unchanged: position, storage and fuel | | |

## 3 · Delivery

| # | Do | Expect | P1 acts | P2 acts |
|---|---|---|---|---|
| 3.1 | Deliver alone, the other player is on foot in the same region | the car is gone there, appears in the garage, XP once | | |
| 3.2 | Deliver with a passenger | both arrive in the hideout | | |
| 3.3 | Return to the region | the delivered car is not there | | |
| 3.4 | Save, quit, load, join again | the car is in the garage once | | |

## 4 · Garage

Log words: `LIFT`, `CARS`.

| # | Do | Expect | P1 acts | P2 acts |
|---|---|---|---|---|
| 4.1 | Put a car on the lift | same car on the lift on both PCs | | |
| 4.2 | Raise and lower the lift | same position on both PCs | | |
| 4.3 | Both dismantle the same car, different parts | parts disappear on both PCs, each part once in the locker | | |
| 4.4 | Both finish the same part at nearly the same moment | the part is in the locker once | | |
| 4.5 | Use the lift while the other player dismantles | nothing happens until the other one is finished | | |
| 4.6 | Leave the hideout, reconnect, reload the save | removed parts stay removed, the car is still on the lift | | |
| 4.7 | Remove all valuable parts, reload the hideout, sell the car | sold once, money once, the other player cannot sell it again | | |
| 4.8 | Sell parts from the locker with both players | money and counts match on both PCs | | |

## 5 · Jewelry and electronics

Log word: `PROCESS`.

| # | Do | Expect | P1 acts | P2 acts |
|---|---|---|---|---|
| 5.1 | Cut the gems out of a piece of jewelry | one piece less, one result more | | |
| 5.2 | Stop halfway, start again | starts from the beginning (as in the original) | | |
| 5.3 | Drop unprocessed jewelry, the other player picks it up and processes it | one result, nothing doubled | | |
| 5.4 | Unlock a stolen electronic item | same rules as 5.1 | | |
| 5.5 | Sell the results | money once in the shared cash | | |
| 5.6 | P1 picks up jewelry, processes it and drops the result for P2. P1 quits without saving and hosts again | the jewelry does not come back while P2 owns the result | | |

## 6 · Carrying while crouched

| # | Do | Expect | P1 acts | P2 acts |
|---|---|---|---|---|
| 6.1 | Carry a heavy object, crouch, stand still, walk, stand up | the other player sees legs crouched, arms holding the object, no snapping | | |
| 6.2 | Put it down while crouched, pick it up again | object and pose match | | |

## 7 · Menus

| # | Do | Expect | P1 acts | P2 acts |
|---|---|---|---|---|
| 7.1 | Open TAB while the other player drives or walks | nothing stops on either PC; the menu player cannot walk or look around | | |
| 7.2 | Open TAB while NPCs or police are near | they keep moving and can catch you | | |
| 7.3 | Drop an item from the inventory, close the menu | the item falls once and is visible to both | | |
| 7.4 | Open TAB while driving | the car rolls on without input | | |
| 7.5 | Get arrested or change the region with an open menu | normal arrest or region change, no frozen game afterwards | | |
| 7.6 | Single player: open TAB | the game pauses as before | | |

## 8 · Regression

| # | Do | Expect | P1 acts | P2 acts |
|---|---|---|---|---|
| 8.1 | Load a campaign from v0.1.7 | cars, parts, money and missions unchanged | | |
| 8.2 | Own cars: drive, ride, travel, storage | as in v0.1.7 | | |
| 8.3 | Two separate police pursuits | independent, no shared stars | | |
| 8.4 | Jail reset | as in v0.1.7 | | |

## Known limits

- Jail: the associate can disappear after a jail attempt resets. The mission can still be completed.
- Passenger seats of six stealable cars are derived, not original. If your camera sits wrong, `PassengerSeatAdjust` in the config moves it: key 224 Prospect, 226 Mecenas, 227 Rover, 228 Thunderdrive, 229 Mecenas RS, 230 Vixen, 231 golf cart. The body the other player sees does not move with it.
- A car is sellable only after the next scene load once it is dismantled. This is the original rule.
- Drilling and gem cutting keep no partial progress when stopped. This is the original rule.
