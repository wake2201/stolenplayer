# Changelog

## v0.1.15

Heist plans now belong to both players, and the Haunted Mansion creatures are shared again. Both players must use v0.1.15 (protocol 74); v0.1.14 cannot join.

- **Shared heist plans:** when one player finds or buys the plans for the Warehouse, Central Bank, Museum, gun range or Drug Farm, both players have them.
- **Player 2 can pick them up:** the Warehouse and Central Bank plans no longer work for Player 1 only.
- **Paid once:** if both players buy the same plan at the same moment, only one purchase counts.
- **Existing campaigns:** if only one of you has a plan, the other one receives it after loading, free of charge.
- **Open pages update:** the heist board and the shop page change as soon as the plan arrives.
- **Haunted Mansion:** the priest and the other creatures are the same on both PCs again. The shared creatures did not start in earlier versions.

Tools such as the lockpick, stethoscope or shovel stay personal: each player needs their own to start a heist from the board.

## v0.1.14

StolenPlayer has moved to a new GitHub address: github.com/wakeyet/stolenplayer. Both players must use v0.1.14 (protocol 74); v0.1.13 cannot join.

- **Update by hand once:** if you have v0.1.13 or older, download v0.1.14 yourself from GitHub or Nexus Mods and install it over your current version.
- **Why:** older versions no longer find any updates, but still say that they are up to date.
- **After that,** automatic updates work again as before.

No gameplay changes. The known limits of v0.1.12 still apply.

## v0.1.13

StolenPlayer is now on Discord, with a What's New screen and a tidier F8 menu. Both players must use v0.1.13 (protocol 74); v0.1.12 cannot join.

- **Discord community:** find other players, report bugs, share feedback and follow the development. The Discord button is always in the F8 menu, and your browser opens only when you select it.
- **What's New screen:** after an update, the main menu shows once what the installed version changed. It never opens in a loaded world or during a session.
- **Read it again:** What's New in the F8 menu opens the same notes at any time. They are part of the mod and need no internet connection.
- **F8 menu:** clearer spacing, borders and highlights, and a slightly wider window. Hosting and joining work as before.
- **After an automatic update** you see What's New instead of the short "Update installed" message.

No gameplay changes. The known limits of v0.1.12 still apply.

## v0.1.12

Shared getaway cars in heists. Both players must use v0.1.12 (protocol 74); v0.1.11 cannot join.

- **Same car for both:** in the Drug Farm, Forestside, the Haunted Mansion, the Museum and the gun range, both players see the same getaway car.
- **Drive and escape together:** either player can drive it, and you can leave as driver and passenger. The usual rules apply: nobody gets in together during a pursuit.
- **The car never gets lost:** when nobody is left in the heist, it is back in the garage.
- **The other garage car** stays in the hideout. If no car is free, the heist starts on foot.

Known limits: Warehouse and Central Bank have no getaway car, as in the original game. You arrive at a heist on foot, also as in the original. After a lost connection Player 2 comes back in the hideout and starts the heist again from the board.

## v0.1.11

Heists together, plus bug fixes. Both players must use v0.1.11 (protocol 74); v0.1.10 cannot join.

- **Heists:** all seven heist places are now shared. Guards, doors, locks, loot and alarms are the same for both players, and the creatures in the Haunted Mansion are too.
- **Heist objectives:** Player 2 can now take gold bars, the diamond earrings, the forklift key, the ouija board and the SkyEye drone.
- **Alarms:** a laser or gas detector set off by either player now alerts the residents once for both.
- **Skills:** when both players buy a skill at the same moment, it is paid once. Points can no longer go negative, and a save that already has negative points is repaired.
- **Wanted stars:** a resident no longer calls the police on you because of noise your partner made earlier.
- **Arrival:** you arrive at the car, not beside your partner, and never on a victim's property.
- **Residents** go back to their routine after they caught a player. They also no longer freeze when the other PC takes over the region.

Known limits: in a heist each player has their own getaway car and does not see the other one's. You cannot ride there together in one car.

## v0.1.10

Performance and network update, no new gameplay. Both players must use v0.1.10 (protocol 74); v0.1.9 cannot join.

- **Shorter delay:** actions and movement leave the PC at the end of the frame instead of waiting up to 15 ms.
- **Steadier movement:** players and cars are sent 20 times per second at any frame rate. At 30 FPS it was only 15 times. This uses about 3 to 10 % more data.
- **Travel:** from the second visit to a region in one session, the search for shared objects runs once instead of once per object type.
- **Hacking minigame:** the job list is no longer rebuilt when the minigame opens.
- **Less background work** while the F8 menu is closed.

The effect on the frame rate has not been measured yet.

## v0.1.9

Bug fixes. Both players must use v0.1.9 (protocol 74); v0.1.8 cannot join.

- **Parked vans:** both players see the same van in Madison Street and Hillville, with the same locks, doors and items.
- **Keypad doors:** a hacked keypad opens the door for both players. Welded doors are shared too.
- **Micro cameras in mailboxes:** either player can take a camera that the other one placed. It is ready after 24 hours and goes to the player who takes it.
- **Sleeping gas** now also affects the other player, indoors and without a respirator.
- **Camera in cars:** the view can be turned again after an arrest.
- **Shop:** a car that is not fully loaded no longer switches off the shared shop for the second player. The second player's PC also searches for shop objects far less often.

Known limits: the driving courier van does not appear, because its route is switched off in the original game.

## v0.1.8

Stealing cars together. Both players must use v0.1.8 (protocol 74); v0.1.7 cannot join.

- **Stealable cars are shared:** both players see the same car. Locks, alarms and ignitions opened by one player are open for the other, and different parts can be worked on at the same time.
- **Drive and ride:** either player can drive a stolen car, ride along or take over the wheel, with the same wanted rules as in your own cars. When it is delivered, the passenger comes along to the hideout.
- **Garage lift:** the car on the lift and the lift position are the same for both players. Both can dismantle one car at the same time.
- **Jewelry and electronics:** a processed item can no longer exist twice after the host reloads an older save. If the item is gone when the work ends, there is no result.
- **Menus no longer pause the game** in multiplayer (inventory, TAB and similar). Your own controls stay blocked while a menu is open. Single player still pauses.
- **Carrying while crouched** is now visible to the other player.

Known limits: only the golf cart has an original passenger seat; in the other cars (not the forklift) the passenger sits mirrored to the driver. Unfinished drilling and gem cutting starts again, as in the original game. The associate can disappear after a jail attempt resets; the mission can still be completed.

## v0.1.7

Update check cleanup. Both players must use v0.1.7 (protocol 73); v0.1.6 cannot join.

- **Always a fresh update check:** every game launch asks GitHub once in the background, whatever the time of the last check. v0.1.6 already ended the 60-minute wait; v0.1.7 also removes the leftover time stamp and asks for an answer that was not stored on the way.

Gameplay is unchanged from v0.1.6.

## v0.1.6

Updater comfort. Both players must use v0.1.6 (protocol 73); v0.1.5 cannot join.

- **Restart Now or Later:** after an update is downloaded and checked, the game can close, install it and start again by itself. Later keeps the update for the next start.
- **Update check at every game launch** instead of at most once per hour.

Gameplay is unchanged from v0.1.5. The restart window first appears when you update from v0.1.6 to a later version.

## v0.1.5

Updater fix. Both players must use v0.1.5 (protocol 73); v0.1.4 cannot join.

- **One download per update:** once an update is downloaded and checked, the menu shows "Restart Required" instead of offering it again.
- **Two open game instances** no longer download the same update twice.
- **Leftover downloads** of a version that is already installed are removed.

Gameplay is unchanged from v0.1.4.

## v0.1.4

Jail stability, update notification and faster shared state. Both players must use v0.1.4 (protocol 73); v0.1.3 cannot join.

- **Jail:** when a player is caught inside the Jail, the escape attempt starts over for everybody inside: both players return to the cell, and guards, doors, locks, the crowbar and the associate are back in their original state. A player who is outside the Jail is never moved.
- **No penalty inside the Jail:** being caught there costs no money and no heart. The arrest that brings you to the Jail and every arrest outside still cost the normal penalty once.
- **Update notification:** the main menu and the F8 menu show when a newer release is available, with links to GitHub, Nexus Mods and the release notes.
- **Optional installation:** after you confirm, the update is downloaded from GitHub, checked and installed at the next game start. If anything fails, the previous version is restored. Settings, saves and other mods are not touched.
- **Performance:** shared-state lookups no longer create garbage every frame.

Install v0.1.4 by hand. Automatic installation works from v0.1.4 on.

## v0.1.3

Full campaign for both players. Both players must use v0.1.3 (protocol 72); v0.1.2 cannot join.

- **Campaign steps:** either player can now do the original objectives: marking, planning, marked spots, computer tutorial, heists, Blackbay sales, hacking, sleeping and more. The host checks every step and commits it once.
- **Purchases:** drone and tool upgrades bought by Player 2 work again and are charged once.
- **Practice locks and windows** work for both players. Real story locks stay protected.
- **HellNeighbour:** new jobs appear on both PCs as soon as the shared level allows them.
- **Digging:** a hole is dug once for both players, and its loot exists once.
- **Jail:** the cell is closed again after every arrest, which ends the repeated re-arrest loop. The associate is one shared character who follows the player who freed her.
- **Stolen cars:** either player can deliver, dismantle and sell them, with one payment.
- **Contracts, stolen heavy items and sales** of Player 2 count for the campaign.

Known limitations: a stolen car is not visible to the other player while it is being driven. Only the player who freed the associate can command her. A buried coffin stays on the PC of Player 1. The endless contract, payphone missions, Hire!Me jobs and hidden items reward only Player 1. The prologue and the ending are host-only.

## v0.1.2

Campaign progression and multiplayer integrity fixes. Both players must use v0.1.2 (protocol 71); v0.1.1 cannot join.

- **Starter car and items:** after the prologue the campaign gets its starter car once, and Player 2 receives the original prologue starter items (crowbar, flashlight) once.
- **First hideout journey:** Player 2 can travel on foot like Player 1.
- **Story pickups (drone):** either player can pick up the mission item. The story advances once, and each player ends up with their own drone. Ordinary loot stays shared as before.
- **Heavy objects:** a sold or loaded computer / TV stays consumed. It can no longer reappear in the car, in a save or after leaving the area, and it can no longer be sold twice.
- **Wanted posters:** recognition works for both players through the original mechanic. The location alert is shared, and each player is judged on their own posters and ski mask.
- **Jail:** freeing the associate works from either player's game, and the story advances once. Jail guards no longer re-arrest a player who is sitting in the closed cell (this ended the endless "Load Save → arrested again" loop).
- **Hearts:** audited against the 0.1.1 logs with no changes needed: 2 hearts per player, −5% / −10%, one charge per death.

Known limitations: the jail associate follows each player's own game (her position is not shared between the two PCs). Poster objects taken down on one PC are not removed on the other; the shared alert still ends for both.

## v0.1.1

- **Continue** after getting caught now respawns you beside your own parked car in the current area. Player 2 is only used as the respawn point when no own car is nearby.

## v0.1.0-alpha.1 — Public Alpha

First public alpha prepared for two players on Windows with Thief Simulator 2 build 1.27c.

- Press **F8** and choose **Host Game → Prepare Session** or **Join Game → Paste → Connect**. The main menu shows your configured shortcut.
- Hosts can prepare a session before the solo prologue and get a notification when friends can join. Players who try to join early can choose **Try again** or **Cancel**.
- The multiplayer and developer menus, player labels and session messages are in English. F10 stays disabled by default.
- Try shared loot, progression, vehicle travel and supported mission objectives.
- Install from a single ZIP with BepInEx, English and German quick starts and third-party notices.

Both players need the same package. Garage doors, vehicle theft, jewelry processing and later mission interactions have known gaps. See the [installation and save backup instructions](README.md) before playing.
