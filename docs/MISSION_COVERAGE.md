# Mission coverage matrix (v0.1.3, protocol 72, game 1.27c)

Status words: **Automated** = checked offline (original IL, shared rules, the real host dispatch). It does not prove Unity behaviour. **Manual** = two-PC check in `docs/QA_v0.1.3_ACCEPTANCE.md`. **Every row of this document is still PENDING MANUAL QA**; nothing here was verified in the running game.

Sources: `docs/game-atlas/02_STORY_CAMPAIGN.md`, `03_SIDE_MISSIONS.md`, `src/Shared/StoryCampaign.cs`. Prerequisite of a stage is the stage before it. The host saves the index (`Story`) and all reward keys. Player 2's keys and items go into the durable Player-2 journal first.

## 1. Campaign (81 stages)

"Host only" is a kept boundary: the solo prologue (0–2) and the original ending (77), which plays credits and writes the save.

| # | Stage | Objective | Original trigger | P1 | P2 | How Player 2's step reaches the campaign | Automated |
|---|---|---|---|---|---|---|---|
| 0 | `story1_escape` | Check the security camera view | CheckCameras.story_name, intro story++ (INFERRED) | yes | no (host only) | host-only prologue | S1.01 |
| 1 | `story2_escapeB` | Get your things from the shed, quietly | IntroMap, intro story++ (INFERRED) | yes | no (host only) | host-only prologue | S1.01 |
| 2 | `story3_escape` | Escape through the back gate | intro story++ (INFERRED) | yes | no (host only) | host-only prologue | S1.01 |
| 3 | `story4_breakin` | Break into 102 and steal enough to level up | advance_if_level_up | yes | yes | Shared: shared XP: the host's RefreshXP levels up (host condition reads shared state) | S1.01 |
| 4 | `story5` | Drive to Joe's pawnshop and sell your loot | advance_if_sell_anything | yes | yes | Trigger: sale in the shop (original trigger proposed, checked and run once on the host) | S1.04-05 |
| 5 | `story5b` | Learn 'Marking' skill | if_learned_skill_advance | yes | yes | Shared: shared skills (host condition reads shared state) | S1.01 |
| 6 | `story5c` | Go to a marked spot at 15:00 | AdvanceTrigger.storyDesc | yes | yes | Trigger: marked spot, region hour 15 or 16 (original trigger proposed, checked and run once on the host) | S1.04-05 |
| 7 | `story5d` | Mark the 103 tenant to learn his routine | AI.story_name | yes | yes | Trigger: tenant marked (original trigger proposed, checked and run once on the host) | S1.04-05 |
| 8 | `story5e` | Enter planning mode (look at the marked tenant and press [planning_mode]) | advanceIfInPlanningMode | yes | yes | Trigger: planning mode (original trigger proposed, checked and run once on the host) | S1.04-05 |
| 9 | `story6a` | Drive out of the area, and go to your hideout | advance_if_home | yes | yes | Watch: at home (host checks Player 2's committed place / backpack once per second) | S1.07 |
| 10 | `story6` | Use the computer | Tutorial_PC | yes | yes | Trigger: computer tutorial, 102 job accepted (original trigger proposed, checked and run once on the host) | S1.04, H6.04 |
| 11 | `story7` | Get to 102 and complete the task (smash a few things) | Mission_Item(resmission:102:1) | yes | yes | Mission: 102 job 1 (residence mission transaction) | W933, H6.* |
| 12 | `story8` | Hide from the police | advance_on_police_escape | yes | yes | Trigger: escaped the police (original trigger proposed, checked and run once on the host) | S1.04, S1.08 |
| 13 | `story9` | Learn the 'Lockpicking (Level 1)' skill | if_learned_skill_advance | yes | yes | Shared: shared skills (host condition reads shared state) | S1.01 |
| 14 | `story10` | Buy a basic lockpicking tool on your phone {take_out_phone} | advance_if_has_item | yes | yes | Watch: carries item 1 (host checks Player 2's committed place / backpack once per second) | S1.07 |
| 15 | `story11` | Break into 103 and steal the drone [tenant is out 17-21] | Pickupable.story_name | yes | yes | Shared: shared mission pickup (host condition reads shared state) | S1.01 |
| 16 | `story12` | Go home and buy a 'Camera disable module' on Dronetech | DroneTech.storyName | yes | yes | Shared: drone module bought through the host transaction (host condition reads shared state) | P4.01-04 |
| 17 | `story13` | Buy all 104 info on RobTips | Lockpick.story_name, advance_if_tips_bought | yes | yes | Shared: shared RobTips (or the practice lock at 102) (host condition reads shared state) | S1.01, L5.03 |
| 18 | `story14` | Disable the 104 entrance camera with your drone | ReadNote.storyDesc, SecurityCamera.storyName | yes | yes | Shared: shared camera disable (or note 103) (host condition reads shared state) | S1.01 |
| 19 | `story15` | Steal the cardboard box from 104 and bring it home | advance_if_item_pref | yes | yes | Shared: shared heavy box brought home (host condition reads shared state) | S1.01 |
| 20 | `story16` | Open the cardboard box from 104 and send the contents via Blackbay | BlackBay_Object.story_name | yes | yes | Trigger: Blackbay PACKAGE (original trigger proposed, checked and run once on the host) | S1.04-05 |
| 21 | `story17` | Complete a task at 110 (plant a package) | Mission_Item(resmission:110:0) | yes | yes | Mission: 110 job 0 (residence mission transaction) | W933, H6.* |
| 22 | `story18` | Complete the task at 105 (photograph kitchen) | Mission_Item(resmission:105:0) | yes | yes | Mission: 105 job 0 (residence mission transaction) | W933, H6.* |
| 23 | `story19` | Learn 'Lockpicking (Level 2)' and buy 3 lockpicks | advance_if_has_item | yes | yes | Watch: carries 3 x item 2 (host checks Player 2's committed place / backpack once per second) | S1.07 |
| 24 | `story20` | Try a test lockpick at your hideout | Lockpick.story_name | yes | yes | Trigger: hideout practice lock (original trigger proposed, checked and run once on the host) | S1.04, L5.03 |
| 25 | `story21` | Buy all the info about 116 on Robtips | advance_if_tips_bought | yes | yes | Shared: shared RobTips (host condition reads shared state) | S1.01 |
| 26 | `story22` | Get caught by police and go to jail | advance_if_jail | yes | yes | Watch: in jail (host checks Player 2's committed place / backpack once per second) | S1.07, J2.* |
| 27 | `story23` | Break out the associate from her jail cell | ActivateAssociateJail.storyName, Pickupable.story_name | yes | yes | Trigger: associate's cell opened (original trigger proposed, checked and run once on the host) | S1.04, J3.* |
| 28 | `story24` | Escape jail together (find the exit key) | advance_if_home | yes | yes | Watch: at home (host checks Player 2's committed place / backpack once per second) | S1.07 |
| 29 | `story26` | Steal a briefcase from 108 and send it via Blackbay | BlackBay_Object.story_name | yes | yes | Trigger: Blackbay BRIEFCASE (original trigger proposed, checked and run once on the host) | S1.04-05 |
| 30 | `story27` | Complete 7 missions from HellNeighbour | complete_missions_amount | yes | yes | Shared: shared mission count (host condition reads shared state) | S1.01 |
| 31 | `story28` | Learn 'Agility (Level 1)' | if_learned_skill_advance | yes | yes | Shared: shared skills (host condition reads shared state) | S1.01 |
| 32 | `story29` | Complete 109 residences and go home (all loot, missions) | advance_if_residence_complete | yes | yes | Shared: shared residence state (host condition reads shared state) | S1.01 |
| 33 | `story30` | Get to the Heist board at your hideout | AdvanceStoryTrigger.storyDesc | yes | yes | Trigger: heist board reached (original trigger proposed, checked and run once on the host) | S1.04-05 |
| 34 | `story30b` | Start the 'Forestside Resort' heist in your hideout | Heist.storyName, HeistManager | yes | yes | Trigger: heist started (original trigger proposed, checked and run once on the host) | S1.04-05 |
| 35 | `story30c` | Steal diamond earrings from Forestside Resort and send them via Blackbay | BlackBay_Object.story_name | yes | yes | Trigger: Blackbay EARRINGS (original trigger proposed, checked and run once on the host) | S1.04-05 |
| 36 | `story31` | Pickpocket a guy with pink hair (Madison St.) | Pickpocket_Object.story_name | yes | yes | Trigger: pickpocketed (original trigger proposed, checked and run once on the host) | S1.04-05 |
| 37 | `story32` | Break into 107, steal the warehouse plan and go home | advance_if_item_pref | yes | yes | Shared: shared unique pickup key (host condition reads shared state) | S1.01 |
| 38 | `story33` | Start the warehouse heist at your hideout | Heist.storyName, HeistManager | yes | yes | Trigger: heist started (original trigger proposed, checked and run once on the host) | S1.04-05 |
| 39 | `story34` | Steal the forklift from Warehouse 401 | advance_if_item_pref | yes | yes | Shared: delivered stolen vehicle (host condition reads shared state) | C8.02-03 |
| 40 | `story35` | Learn 'Lockpicking (Level 3)' and buy an automatic lockpick | advance_if_has_item | yes | yes | Watch: carries item 19 (host checks Player 2's committed place / backpack once per second) | S1.07 |
| 41 | `story36` | Steal a bracelet from a safe in 111 and go home | advance_if_item_pref | yes | yes | Shared: shared unique pickup key (host condition reads shared state) | S1.01 |
| 42 | `story37` | Prepare the bracelet and sell it on Blackbay | BlackBay_Object.story_name | yes | yes | Trigger: Blackbay BRACELET (original trigger proposed, checked and run once on the host) | S1.04-05 |
| 43 | `story38` | Take a few photos in 106 | Mission_Item(resmission:106:0) | yes | yes | Mission: 106 job 0 (residence mission transaction) | W933, H6.* |
| 44 | `story39` | Buy a garage at your hideout | advance_if_garage_bought | yes | yes | Shared: shared garage purchase (host condition reads shared state) | S1.01 |
| 45 | `story40` | Learn 'Car theft (Level 1)' and buy a car lock pick gun | advance_if_has_item | yes | yes | Watch: carries item 23 (host checks Player 2's committed place / backpack once per second) | S1.07 |
| 46 | `story41` | Steal the red car from 106 and drive home | advance_if_item_pref | yes | yes | Shared: delivered stolen vehicle (host condition reads shared state) | C8.02-03 |
| 47 | `story43` | Take off the Transmission and catalytic converter and send them via BlackBay | BlackBay_Object.story_name | yes | yes | Trigger: Blackbay STORY CAR (original trigger proposed, checked and run once on the host) | S1.04, C8.05 |
| 48 | `story43b` | Complete 5 contracts | complete_contracts_amount | yes | yes | Shared: contract count (host condition reads shared state) | C8.09 |
| 49 | `story44` | Go to 204 and leave a note at garage 2A (unspotted) | Mission_Item(resmission:204:0) | yes | yes | Mission: 204 job 0 (residence mission transaction) | W933, H6.* |
| 50 | `story45` | Learn 'Electronics (Level 1)' | if_learned_skill_advance | yes | yes | Shared: shared skills (host condition reads shared state) | S1.01 |
| 51 | `story46` | Steal a laptop with confidential data from 207 and go home | Pickupable.story_name | yes | yes | Shared: shared mission pickup (host condition reads shared state) | S1.01 |
| 52 | `story47` | Hack the laptop at home and send it via BlackBay | BlackBay_Object.story_name | yes | yes | Trigger: Blackbay CONF LAPTOP (original trigger proposed, checked and run once on the host) | S1.04-05 |
| 53 | `story48` | Learn 'Specialization (Level 1)' | if_learned_skill_advance | yes | yes | Shared: shared skills (host condition reads shared state) | S1.01 |
| 54 | `story49` | Go to 208 and plant bombs in containers, unspotted (blowtorch needed) | Mission_Item(resmission:208:0) | yes | yes | Mission: 208 job 0 (residence mission transaction) | W933, H6.* |
| 55 | `story50` | Escape home | advance_if_home | yes | yes | Watch: at home (host checks Player 2's committed place / backpack once per second) | S1.07 |
| 56 | `story51` | Repaint your car at the Car Service | on_repaint_advance_story | yes | yes | Trigger: car repainted (original trigger proposed, checked and run once on the host) | S1.04-05 |
| 57 | `story52` | Learn 'Car Theft (Level 2)' | if_learned_skill_advance | yes | yes | Shared: shared skills (host condition reads shared state) | S1.01 |
| 58 | `story53` | Steal a car from 206 and take it home | advance_if_item_pref | yes | yes | Shared: delivered stolen vehicle (host condition reads shared state) | C8.02-03 |
| 59 | `story54` | Sell 'Prospect' at Car Service | advance_if_item_sold | yes | yes | Trigger: Prospect sold (original trigger proposed, checked and run once on the host) | S1.04, C8.04 |
| 60 | `story55` | Buy an ATM hacking tool and hack the ATM in Madison St. | ATM_Object.story_name | yes | yes | Trigger: ATM hacked (original trigger proposed, checked and run once on the host) | S1.04-05 |
| 61 | `story55_2` | Steal 10 heavy items | steal_heavy_items | yes | yes | Shared: heavy item count (host condition reads shared state) | C8.10 |
| 62 | `story55_3` | Complete 201 residence (all loot, missions) | advance_if_residence_complete | yes | yes | Shared: shared residence state (host condition reads shared state) | S1.01 |
| 63 | `story56` | Learn 'Specialization (Level 2)' and buy sleeping gas | advance_if_has_item | yes | yes | Watch: carries item 26 (host checks Player 2's committed place / backpack once per second) | S1.07 |
| 64 | `story57` | Complete the 203 residence (all loot, missions) | advance_if_residence_complete | yes | yes | Shared: shared residence state (host condition reads shared state) | S1.01 |
| 65 | `story60` | Get to 113 and disable a camera security panel | SecurityPanel.story_name | yes | yes | Trigger: security panel disabled (original trigger proposed, checked and run once on the host) | S1.04-05 |
| 66 | `story61` | Take a few photos at 113 | Mission_Item(resmission:113:0) | yes | yes | Mission: 113 job 0 (residence mission transaction) | W933, H6.* |
| 67 | `story62` | Get home | advance_if_home | yes | yes | Watch: at home (host checks Player 2's committed place / backpack once per second) | S1.07 |
| 68 | `story63` | Go to sleep | advance_if_slept | yes | yes | Trigger: slept (original trigger proposed, checked and run once on the host) | S1.04-05 |
| 69 | `story63_2` | Complete 25 HellNeighbour missions | complete_missions_amount | yes | yes | Shared: shared mission count (host condition reads shared state) | S1.01 |
| 70 | `story64` | Learn 'Electronics (Level 2)' and buy a hacking laptop | advance_if_has_item | yes | yes | Watch: carries item 11 (host checks Player 2's committed place / backpack once per second) | S1.07 |
| 71 | `story65` | Steal the bank construction plan from 202 and go home | advance_if_item_pref | yes | yes | Shared: shared unique pickup key (host condition reads shared state) | S1.01 |
| 72 | `story66` | Start the 'Central Bank' heist | Heist.storyName, HeistManager | yes | yes | Trigger: heist started (original trigger proposed, checked and run once on the host) | S1.04-05 |
| 73 | `story67` | Steal 350k$ worth of gold | display_amount_money_required | yes | yes | Watch: gold carried by both players (host checks Player 2's committed place / backpack once per second) | S1.07 |
| 74 | `story68` | You got the gold, escape home! | advance_if_home | yes | yes | Watch: at home (host checks Player 2's committed place / backpack once per second) | S1.07 |
| 75 | `story69` | Send the gold bars via Blackbay | BlackBay_Object.story_name | yes | yes | Trigger: Blackbay GOLD BARS (original trigger proposed, checked and run once on the host) | S1.04-05 |
| 76 | `story70` | Get some sleep | advance_if_slept | yes | yes | Trigger: slept (original trigger proposed, checked and run once on the host) | S1.04-05 |
| 77 | `story71` | Meet your friend in a secluded place on Madison St. | ActivateEnd | yes | no (host only) | original ending, host-only | S1.01 |
| 78 | `story72_end` | Keep making money | complete_money_amount | yes | yes | Shared: money made (host condition reads shared state) | C8.10 |
| 79 | `story73_end` | Do whatever you want | terminal | – | – | - | S1.01 |
| 80 | `story73_freemode` | Free mode | terminal | – | – | - | S1.01 |


Notes:

- 12: the police chase runs on the PC of the player who began the stage.
- 39, 46, 58: Player 2's delivery writes the original keys on the host; the original story poll then advances. The drive is not visible to the other player.
- 47: parts taken off by either player go to the shared locker. The Blackbay sale needs both parts in the seller's own backpack.
- 48: contracts 1–24 count from both players. The endless contract counts only for Player 1.
- 61: a heavy item counts once per heavy sale the host granted.
- 78: Player 2's sales count; money picked up in the world does not (original rule).

## 2. Residence missions (HellNeighbour, 51)

All use one path: accept (`w93acc`) and step (`w93step`) are host transactions, reward and completion key are written once by the host. Rows appear on both PCs as soon as the shared level allows it (`MissionBoard`). Tests: W933, W934, W116 H6.01–04.

|---|---|---|---|---|---|---|---|
| `111_mission_0` | MadisonSt | Destroy the washing machine. | 9 | 500 / 75 |  | yes | yes |
| `111_mission_1` | MadisonSt | Plant a package, unspotted | 12 | 750 / 75 |  | yes | yes |
| `200_mission_0` | Hillville | Plant a package, unspotted | 9 | 2000 / 100 |  | yes | yes |
| `112_mission_0` | MadisonSt | Take a photo of the bedroom. | 9 | 400 / 50 |  | yes | yes |
| `112_mission_1` | MadisonSt | Plant a note unspotted | 10 | 600 / 50 |  | yes | yes |
| `110_mission_0` | MadisonSt | Plant a suspicious package inside the home, unspotted | 3 | 250 / 50 | story17 | yes | yes |
| `110_mission_1` | MadisonSt | Photograph the kitchen. | 5 | 150 / 50 |  | yes | yes |
| `201_mission_0` | Hillville | Destroy the golden deer. | 12 | 2000 / 150 |  | yes | yes |
| `402_mission_0` | DrugFarm | Photograph several rooms | 9 | 1500 / 100 |  | yes | yes |
| `402_mission_1` | DrugFarm | Plant a package, unspotted | 16 | 1500 / 150 |  | yes | yes |
| `205_mission_0` | Hillville | Knock out the muscular guy. | 16 | 2500 / 100 |  | yes | yes |
| `208_mission_0` | Hillville | Plant bombs unspotted | 13 | 2500 / 50 | story49 | yes | yes |
| `210_mission_0` | SwatRange | Photograph several rooms | 9 | 2500 / 100 |  | yes | yes |
| `210_mission_1` | SwatRange | Knock out Briggy | 16 | 4500 / 150 |  | yes | yes |
| `101_mission_0` | MadisonSt | Destroy the AC unit. | 5 | 400 / 30 |  | yes | yes |
| `101_mission_1` | MadisonSt | Plant a suspicious package inside the home, unspotted | 5 | 600 / 50 |  | yes | yes |
| `114_mission_0` | MadisonSt | Knock out the guard. | 16 | 1500 / 150 |  | yes | yes |
| `114_mission_1` | MadisonSt | Take a photo of a room | 16 | 1000 / 150 |  | yes | yes |
| `114_mission_2` | MadisonSt | Plant a package, unspotted | 18 | 1250 / 150 |  | yes | yes |
| `114_mission_3` | MadisonSt | Destroy the wooden chair | 16 | 1250 / 125 |  | yes | yes |
| `203_mission_0` | Hillville | Plant a note unspotted | 12 | 1000 / 100 |  | yes | yes |
| `203_mission_1` | Hillville | Photograph several rooms | 15 | 2000 / 100 |  | yes | yes |
| `115_mission_0` | MadisonSt | Photograph inside of the container | 13 | 500 / 50 |  | yes | yes |
| `108_mission_0` | MadisonSt | Smash a few things | 5 | 400 / 100 |  | yes | yes |
| `108_mission_1` | MadisonSt | Plant a package, unspotted | 8 | 500 / 100 |  | yes | yes |
| `204_mission_0` | Hillville | Plant a note unspotted | 0 | 2000 / 100 | story44 | yes | yes |
| `401_mission_0` | Warehouse | Plant a package, unspotted | 15 | 2000 / 100 |  | yes | yes |
| `109_mission_0` | MadisonSt | Photograph the shed | 6 | 250 / 50 |  | yes | yes |
| `109_mission_1` | MadisonSt | Smash plates | 7 | 500 / 100 |  | yes | yes |
| `406_mission_0` | BankScene | Photograph the vault door | 16 | 2500 / 150 |  | yes | yes |
| `104_mission_0` | MadisonSt | Photograph several rooms | 5 | 500 / 50 |  | yes | yes |
| `103_mission_0` | MadisonSt | Destroy the garden gnome. | 3 | 75 / 25 |  | yes | yes |
| `202_mission_0` | Hillville | Plant a package, unspotted | 16 | 2000 / 150 |  | yes | yes |
| `202_mission_1` | Hillville | Knock out guard in the suit | 16 | 2500 / 150 |  | yes | yes |
| `202_mission_2` | Hillville | Destroy the golden deer. | 18 | 2000 / 150 |  | yes | yes |
| `102_mission_0` | MadisonSt | Destroy the window. | 1 | 75 / 50 |  | yes | yes |
| `102_mission_1` | MadisonSt | Smash a few things | 1 | 250 / 150 | story7 | yes | yes |
| `100_mission_0` | MadisonSt | Knock out the guard. | 12 | 500 / 100 |  | yes | yes |
| `100_mission_1` | MadisonSt | Photograph the security booth interior. | 5 | 150 / 50 |  | yes | yes |
| `207_mission_0` | Hillville | Feed the dog some meat. | 12 | 1000 / 50 |  | yes | yes |
| `106_mission_0` | MadisonSt | Take a few photos | 9 | 1000 / 100 | story38 | yes | yes |
| `106_mission_1` | MadisonSt | Destroy the window. | 9 | 1000 / 150 |  | yes | yes |
| `309_mission_0` | Forestside Resort | Photograph several rooms | 12 | 2000 / 200 |  | yes | yes |
| `113_mission_0` | MadisonSt | Take a few photos | 0 | 500 / 250 | story61 | yes | yes |
| `113_mission_1` | MadisonSt | Destroy the vase | 12 | 750 / 100 |  | yes | yes |
| `206_mission_0` | Hillville | Destroy the statue. | 12 | 1500 / 150 |  | yes | yes |
| `206_mission_1` | Hillville | Photograph several rooms | 16 | 1500 / 200 |  | yes | yes |
| `105_mission_0` | MadisonSt | Photograph the kitchen. | 4 | 250 / 50 | story18 | yes | yes |
| `105_mission_1` | MadisonSt | Plant a package, unspotted | 6 | 250 / 50 |  | yes | yes |
| `107_mission_0` | MadisonSt | Destroy the chair. | 7 | 500 / 50 |  | yes | yes |
| `107_mission_1` | MadisonSt | Feed the dog some meat. | 10 | 500 / 50 |  | yes | yes |

## 3. Tutorials, practice objects, shared discoveries

| System | P1 | P2 | Sync | Automated |
|---|---|---|---|---|
| Marking, planning mode, marked spot (stages 5–8) | yes | yes | trigger to host; markers and planning UI stay personal | S1.04–06 |
| Practice locks (102 fence, hideout level 2), practice windows | yes | yes | local for each player; story step to host | L5.01–03 |
| Real story locks | yes | yes, when the story allows it | protected host objects | L5.02 |
| Pickpocket practice, safe practice | yes | yes | personal original minigame; the safe practice object is inactive in 1.27c | none |
| Computer tutorial (stage 10) | yes | yes | trigger to host; buttons released when the other player finished it | H6.04 |
| Camera / drone / tool upgrades (Dronetech, tools) | yes | yes | host purchase, one charge | P4.01–04 |
| RobTips, routines, cameras, stashes | yes | yes | shared (0.38.x) | W933, W934 |
| Excavations (27 holes) | yes | yes | one result, one shared loot item | E7.01–06 |

## 4. Jail and associate

| Objective | P1 | P2 | Sync | Automated |
|---|---|---|---|---|
| Arrest, cell, escape | yes | yes | cell closed after every arrival; the other player's progress is kept | J2.01–06 |
| Free the associate, lead her out (stages 26–28) | yes | yes | one owner (the player who freed her); her original AI runs on that PC, the other PC shows her | J3.01–06 |

## 5. Side systems

| System | P1 | P2 | State |
|---|---|---|---|
| Contracts 1–24 | yes | yes | IMPLEMENTED, automated C8.09–10. The accepted contract is personal; each contract pays once. |
| Endless contract | yes | not counted, no money | INCOMPLETE: its goal uses personal statistics the host cannot check |
| Stolen cars (8), garage dismantling, sale | yes | yes | IMPLEMENTED, automated C8.01–08 |
| Heists (stages 34, 38, 72) | yes | yes | trigger to host, original travel; since 0.1.11 all seven heist places are shared regions (guards, objects, loot, objectives); since 0.1.12 one shared getaway car (none in Warehouse and Bank, as in the original); since 0.1.15 the heist plans belong to both players, tools stay personal |
| Blackbay sales | yes | yes | from the seller's own backpack (existing) |
| Payphone missions (17) | yes | no reward | INCOMPLETE: not synchronized, not part of the campaign |
| Hire!Me job offers | yes | no reward | INCOMPLETE: not synchronized, not part of the campaign |
| Hidden items (+100 $) | yes | no money | INCOMPLETE: not synchronized, not part of the campaign |
