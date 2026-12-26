# StolenPlayer

**Two-player co-op for Thief Simulator 2 · Public Alpha · Windows x64**

Scout a house together, split up to collect loot, then meet at the car for the getaway. StolenPlayer lets a second player join the host’s campaign over a direct connection. It’s an unofficial mod, and some actions can still leave the two players seeing different things.

[Download the latest version](https://github.com/wakeyet/stolenplayer/releases/latest) · [Join our Discord](https://discord.gg/gkaJA4qNeU) · [Watch Gameplay](https://streamable.com/rjtx5x) · [What's changed](CHANGELOG.md) · [Report a bug](https://github.com/wakeyet/stolenplayer/issues/new/choose) · [Support on Ko-fi](https://ko-fi.com/wakee)

> **Back up your saves before playing.** Co-op can change the host’s campaign. With the game closed, both players should copy `%USERPROFILE%\AppData\LocalLow\CookieDev\Thief Simulator 2` and, if present, `%LOCALAPPDATA%\TS2MP` to a separate location. Use a campaign you can afford to lose.

## What you can try together

- Explore on foot, follow your partner on the minimap and ride together as driver and passenger.
- Pick locks, open doors and windows, collect loot and move heavy items into a vehicle.
- Share money, experience and skills while keeping separate inventories. The host stores the campaign and Player 2’s multiplayer inventory.
- Play the campaign together: either player can do the story objectives between the prologue and the ending.
- Break into all seven heist places as a team and share the getaway car where the original heist has one.
- Steal cars together, then dismantle or sell them in the hideout.

Two hearts beside the minimap show recovery and the next bank penalty. To hide them, set `ShowHearts = false` under `[UI]` in `BepInEx\config\com.ts2mp.multiplayer.cfg` (`UI.ShowHearts`).

## Known limitations

This is a public alpha. Most features pass automated tests but haven’t been confirmed in a full two-PC playthrough, so expect bugs.

- The prologue and the ending are host-only. Player 2 can join once the host reaches the first story task after the intro.
- The endless contract, payphone missions, Hire!Me jobs and hidden items reward only Player 1.
- Garage doors can get out of sync. Vehicle seats, collisions and NPC behavior still need more testing across two PCs.
- After a lost connection during a heist, Player 2 comes back in the hideout and starts the heist again from the board.

The [changelog](CHANGELOG.md) lists the known limits of each version.

## Download and install

Both players need a Windows x64 PC, their own copy of **Thief Simulator 2** and the same game and mod versions. The game build used for development is **1.27c**. Compatibility with other builds and other mods is unconfirmed.

1. Open the [latest release](https://github.com/wakeyet/stolenplayer/releases/latest) and download **StolenPlayer-v** followed by the version number and **.zip** under Assets. GitHub’s automatic source archives lack the compiled mod.
2. Close the game. In Steam, right-click **Thief Simulator 2 → Manage → Browse local files**.
3. On a clean installation, extract the ZIP contents directly beside `Thief Simulator 2.exe`. You should see `winhttp.dll` beside the game and `BepInEx\plugins\TS2MP\TS2MP.Plugin.dll` beneath it. The ZIP includes BepInEx 5.4.23.5.
4. Launch through Steam. At the **main menu**, press **F8** to open **Co-op Session**. The shortcut in the upper right reflects your `Network.MenuKey` setting and disappears when you open the menu.

Already using BepInEx 5.4.23.5 x64? Back up the existing installation and copy only `BepInEx\plugins\TS2MP` and `BepInEx\patchers\TS2MP`, replacing any previous TS2MP folders as a unit. Avoid mixing loader versions. To uninstall the mod, close the game and move both TS2MP folders out of `BepInEx`. Keep any loader files used by other mods.

**v0.1.13 or older:** download the latest version by hand once. The project moved to a new GitHub address, so older versions find no more updates and still say they are up to date. From v0.1.14 on, the main menu tells you when a newer release is available. **Update** downloads it from GitHub after you confirm, checks it and installs it the next time the game starts. Choose **Restart Now** to do that at once or **Later** to keep playing; **Download** opens the release page. To switch the check off, set `CheckForUpdates = false` under `[Updates]` in the mod's file in `BepInEx\config`. After an update, **What's New** opens once in the main menu and shows what changed. You can read it again from the F8 menu.

## Start a session

Use a trusted connection and share invitations privately. The invite includes the host’s address, port and session code. **Gameplay traffic is unencrypted.**

### Host

1. Before loading a save, press **F8 → Host Game → Prepare Session**.
2. Under **ADDRESS FOR PLAYER 2**, choose **Local Network** if both PCs are on the same LAN. For internet play, enter your router’s public IPv4 address or a DNS name pointing to it. The default port is **UDP 27960**. Internet hosting requires that port to reach the host PC. CGNAT or DS-Lite can prevent this. See the [German connection guide](docs/DIRECT_CONNECT_SETUP_DE.md).
3. Select **Copy Invitation** and send the invitation privately. Select **Close** and start or load your campaign. To cancel before loading, select **Stop Hosting**.
4. You can prepare a session before starting the solo prologue. **Multiplayer temporarily locked** means you need to finish it first. When the world is ready, **Multiplayer unlocked** lets you know your friend can join. The same invitation still works.

### Player 2

1. Stay at the main menu. Copy the invitation and select **F8 → Join Game → Paste → Connect**.
2. If you see **Waiting for the host**, select **Try again** once the host confirms multiplayer is unlocked. **Cancel** returns you to the main menu.
3. Wait for the host’s world to load. Leave your own campaign closed.

Returning to the main menu ends the session. After joining as Player 2, restart the game before hosting or playing solo.

## Troubleshooting and feedback

If F8 does nothing, check the extraction path and look for the plugin in `BepInEx\LogOutput.log`. If joining fails, check both versions, the host’s campaign progress and the address in a fresh invitation. A loopback address (`127.0.0.1`) won’t reach another PC.

Ask questions and find other players on [Discord](https://discord.gg/gkaJA4qNeU). For bugs, [open an issue](https://github.com/wakeyet/stolenplayer/issues/new/choose) with steps to reproduce, the region or mission, who performed the action and what each player saw. Relevant excerpts from both players’ `plugin.log` files in `%LOCALAPPDATA%\TS2MP\logs` are useful. Remove addresses, invite codes, usernames and personal paths before posting.

Future work will focus on reproducible sync problems, vehicle interactions and gaps in mission coverage. If you’d like to support development, [buy wakee a coffee](https://ko-fi.com/wakee).

## Build from source

On Windows x64, use Windows PowerShell, the .NET Framework 4.x compiler and a local game installation. From the repository root, run the following with your game folder.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\build.ps1 -GamePath "C:\Games\Thief Simulator 2" -Test
```

The build downloads and checks the pinned BepInEx archive on first use. It compiles the plugin, developer launcher and tests, creates a test ZIP under `build\test-release\` and runs the offline suites. The launcher is for local development. Players use F8. The English F10 developer menu is disabled by default (`Developer.EnableDeveloperMenu = false`).

The game is distributed separately. See the [third-party notices](release/THIRD-PARTY-NOTICES.txt), [loader licenses](licenses/) and [LiteNetLib license](lib/LICENSE-LiteNetLib.txt).
