StolenPlayer v0.1.10 | Thief Simulator 2 | Two-player Public Alpha

Before you play
Close the game. Both players should back up the following folders if present.
  %USERPROFILE%\AppData\LocalLow\CookieDev\Thief Simulator 2
  %LOCALAPPDATA%\TS2MP
Use a spare campaign. Co-op changes the host's progress. Garage doors, vehicle theft,
jewelry processing and later mission interactions may get out of sync.

Installation on both Windows x64 PCs
1. Use matching game builds (development build 1.27c) and the same mod ZIP.
2. In Steam, open Thief Simulator 2 > Manage > Browse local files.
3. Extract the contents beside Thief Simulator 2.exe. The ZIP includes BepInEx 5.4.23.5.
   If you already use this loader version, back up your installation and copy only
   BepInEx\plugins\TS2MP and BepInEx\patchers\TS2MP. Move any previous TS2MP
   folders out first.
4. Start the game through Steam. Open F8 at the main menu before loading a save.

Host
Choose Host Game > Prepare Session. Under ADDRESS FOR PLAYER 2, select
Local Network if both PCs are on the same LAN.
For internet play use your router's public IPv4 address and forward UDP 27960 to
the host PC. See BepInEx\plugins\TS2MP\DIRECT_CONNECT_SETUP_DE.md for details.
Click Copy Invitation and send the invitation privately. Traffic is unencrypted.
Select Close and start or load your campaign. You can prepare the session before
the solo prologue. Tell Player 2 when you see Multiplayer unlocked.

Player 2
Copy the invitation. Choose F8 > Join Game > Paste > Connect.
If you see Waiting for the host, select Try again when the host is ready.
Cancel returns you to the main menu.
Restart the game after joining before switching to single-player or hosting.

To remove the mod, close the game and move BepInEx\plugins\TS2MP and
BepInEx\patchers\TS2MP outside BepInEx.
Third-party notices are in BepInEx\plugins\TS2MP\THIRD-PARTY-NOTICES.txt.
Report problems at https://github.com/wake2201/stolenplayer/issues
Redact addresses, invitations and personal information before sharing logs.
