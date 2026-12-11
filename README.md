# StolenPlayer

**Two-player co-op for Thief Simulator 2.**

Thief Simulator 2 was built as a single-player game. StolenPlayer is an ongoing attempt to make it work with a friend while keeping as much of the original game intact as possible.

The idea isn't to rebuild the game around multiplayer. It's to connect the systems that are already there: players, vehicles, interactions, time, inventory, and eventually the jobs themselves.

> **Work in progress.** This is an experimental project, not a finished mod or a public release. Expect bugs, incomplete features, and breaking changes between builds.

## Current progress

The core two-player session is running, and several systems have been tested in-game:

- **Player synchronization** — movement, basic animations, and visibility across both instances.
- **Vehicles** — shared car movement, driver handoff, passengers, wheel movement, collisions, and door interactions.
- **Passenger experience** — entry and exit, seat placement, camera modes, and native interaction prompts.
- **World state** — region-aware time synchronization and parts of the original world interactions.
- **Car storage** — the original CarBox UI with host-managed, single-player-at-a-time access.
- **Doors, locks and windows** (Madison Street) — shared doors, normal lockpicking, windows and vehicle cameras were confirmed by the user in a two-PC internet run (0.14.2); some edge cases remain under QA.
- **Host-owned campaign** — Player 2 always loads the host's world in an isolated save sandbox; an optional isolated **multiplayer test campaign** (all skills, test money, story-step selector) lives in the separate developer menu (F10, off by default) and protects real saves during testing.

- **Hideout purchases** — garage and renovations bought by either player, including the original hideout rebuild (W1.1, confirmed by the user on two PCs).

Implemented but **still pending in-game verification** (status per milestone in `docs/PROGRESS.md`): personal save rollback on the death screen (Load save / Hideout / Go to Jail, each player only rolls back their own progress), a pause menu without saving during a session, name tags and a minimap icon for the other player, crashed-drone recovery, shared furniture/containers, shared money and cross-region loot, heavy objects and Ranger cargo, the shared Shadowhawk purchase, the shared hideout parking layout of both cars, Player 2's persistent inventory, travelling together in the same car, and synchronized sleep presentation.

### Still being worked on

- NPC and police replication, vehicle damage sync and the cat's movement (audited, blockers documented; not started).
- Broader world and mission synchronization; remaining audio and gameplay edge cases.

The project is being developed and tested incrementally; a feature isn't considered finished just because it compiles or passes offline tests.

## How it works

StolenPlayer is a **BepInEx 5 / Harmony** mod for the Unity Mono version of Thief Simulator 2. Networking uses **LiteNetLib**, with a host coordinating shared state and vehicle ownership.

Players install a drag-and-drop ZIP into the game folder and start the game normally. **F8 works only in the main menu** (in a loaded world it does nothing):

- **Player 1** opens the *Spiel hosten* tab and chooses *Sitzung vorbereiten* in the main menu, which opens UDP 27960 with a per-session join code, then loads the save through the original *Continue*. Multiplayer becomes active automatically; Player 2 is admitted only once the host's world is fully initialized.
- **Player 2** joins from the main menu (address, port, code) and plays in an isolated save sandbox.
- Returning to the main menu ends the session for either player.

Direct-IP internet play between two PCs has been used by the user since 0.14.1 (doors, lockpicking, windows and vehicle cameras confirmed in 0.14.2).

**Tested game target:** Thief Simulator 2 v1.27c  
**Current development build:** 0.37.4 · protocol 55 — W10.4 NPC, police and world synchronization (street traffic now runs around both players and no longer gets stuck in a resync loop; a pedestrian or officer you hit falls on both PCs; cars hit by the player react on both PCs; a shared car is chased by one police pursuit at the higher wanted level, and an innocent driver does not keep the passenger's wanted level; still INCOMPLETE: pepper spray on the teammate, officers noticing the teammate on foot, police minimap markers on the other PC; PENDING TWO-PC QA, `docs/TESTING.md` §77). Previous: 0.37.3 · protocol 54 — W10.3 regional world and NPC synchronization (the first player in a region simulates it and keeps it - no takeover or reclaim by Player 1 / the host; pedestrians and street traffic are now simulated once and shown on the other PC instead of each PC spawning its own; a late joiner gets the full region state at once; per-category ENTITY diagnostics + a registry digest every 5 s. Police perception of the non-simulating player, traffic around a distant observer and special NPCs are still INCOMPLETE; PENDING TWO-PC QA, `docs/TESTING.md` §76). Previous: 0.37.2 · protocol 53 — W10.1.2 NPC transport bugfix (0.37.1 sent 1165 B / 1037 B NPC datagrams above LiteNetLib's 1023 B unreliable limit, the send threw and switched NPC sync off: now size-bounded snapshot parts per connection limit, per-NPC receive model, resync request, controlled recovery, oversize guard for every unfragmented send). Previous: 0.37.1 · protocol 52 — W10.1 critical synchronization repair after the failed 0.37.0 two-PC test (the teammate's minimap arrow is hidden while they sit in a vehicle; NPC sync now actually covers the residents (0.37.0 captured none, and a wrong method signature disabled the whole perception layer); routine / sleep state continues when the simulating PC changes; every police car of a pursuit is recorded, so no officer or car of an ended pursuit reaches the respawned player, however many arrests; version rejections name the answering host's version; an always-on SYNC_DIAG log line every 30 s. Police perception of the non-pursued player is still per PC (INCOMPLETE). PENDING TWO-PC QA, `docs/TESTING.md` §74). Previous: 0.37.0 · protocol 51 — W10 NPC, police and world AI synchronization, FAILED the real two-PC test (one simulation per region: the first running player simulates residents, dogs and jail guards, the other PC shows them with the original animations; NPCs see, hear and react to both players; every player has their own pursuit, which disappears immediately on both PCs at an arrest; the other player's police is visible; the teammate's minimap arrow is the original NPC arrow in pink / red; respawn never next to a chased teammate. Shared associate NOT done; PARTIAL milestone, PENDING TWO-PC QA, `docs/TESTING.md` §73). Previous: 0.36.6 · protocol 50 — W9.3.5 F8 connection hotfix (the reported "Player 2 cannot connect" was a wrong address: a Cloudflare WARP VPN exit address with both games on one PC. The F8 host panel now shows this PC's real addresses and the listening port, warns about an active VPN, takes a manual router address / DNS name, and copies a one-line invitation that Player 2 pastes. Without any reply the menu names the likely cause instead of a code error. Player 2 cannot join during the single-player prologue and is told so; PENDING TWO-PC QA, `docs/TESTING.md` §72). Previous: 0.36.5 · protocol 50 — W9.3.4 mission completion, shared notifications, knowledge and F8 connection hotfix (joining while the host is still loading no longer fails as "wrong code", the join code is fully visible with a verified Copy button and a Paste button on the join tab, Player 2 can use residence-mission targets, Player 2 sees the original mission-complete screen and gets the XP for its own completions, both PCs show the original popups / cards for the other player's completions, accepts, tips and level-ups, bought tips light their hint bulbs on both PCs, discovered cameras / stashes / residences are shared; PENDING TWO-PC QA, `docs/TESTING.md` §71). Previous: 0.36.4 · protocol 49 — W9.3.3 shared missions, police cleanup and UI hotfix (all HellNeighbour missions shared with one reward and original stars on both PCs, shared resident routines and RobTips charged once, thrown Dog Meat recoverable by either player, ended-pursuit officers retired with the original arrival step, name tag on the drone camera, minimap arrow P1 pink / P2 red on foot and in vehicles; PENDING TWO-PC QA). Previous: 0.36.2 · protocol 48 — W9.3.2 gameplay synchronization hotfix (vehicle entry during a pursuit, shared vehicle wanted level actually dispatched, no orphaned loot diamonds, shared drone drops + visible falling items, Dog Meat throw, security-camera sweep, both prisoners inside the shared jail cell, release packaging that never overwrites a published ZIP). Includes 0.36.1 — W9.3.1 Player-2 load fix (the mod pauses its gameplay systems while the original loading screen loads the host world; vehicle sound and dent state apply only in the loaded world; load stages logged to `lifecycle.log`) and a complete developer menu (host-decided test money / bank / refill / skills, start paths for every story step). Includes 0.36.0 — W9.3 complete vehicle state: the other player's car sounds exactly like on their PC (original engine, turbo, gearbox, tire, skid and scrape sounds incl. revving while parked, start / stop, handbrake, crash effect), shows their headlights and the same dents (complete deformation state, also after a rejoin; travelling to another region repairs the car like in the original); the old damage sync never worked (the component it used does not exist on the player cars) and was replaced (pending manual two-PC QA, `docs/TESTING.md` §66). Earlier: 0.35.0 · protocol 46 — W9.2 core gameplay finalization: one shared XP / level / skill points / skills / upgrades for both players (Player 2 learns skills through the host, old Player-2 values backed up once), shared cash + bank audited, thinner-edged regeneration bar, a new arrest no longer locks in a teammate who is escaping from the shared cell, Player 2's hardcore jail confiscation survives a rejoin (pending manual two-PC QA, `docs/TESTING.md` §65; police / NPCs still per PC). Earlier: 0.34.1 · protocol 45 — W9.1 repair: heart HUD above the minimap clear of the wanted stars, shared cooperative XP, observer engine audio, drone refused for the passenger and one shared crashed drone, shared player jail cell with re-imprisonment, shared wanted level for driver + passenger of one car, resident noise reactions shared (police and NPC movement still per PC; partial milestone, pending manual QA, `docs/TESTING.md` §64). Earlier: 0.34.0 · protocol 44 — W9: two hearts per player, death costs 5 % / 10 % of the shared bank (no save rollback), persistent progression, shared Darkbank, heart HUD, respawn cleanup, police guard, shared hideout cat, shared vehicle damage (partial milestone, pending manual QA, `docs/TESTING.md` §63). Earlier: 0.33.1 · protocol 43 — W7.2.1 hotfix: clear connection diagnostics for failed joins (host listening / requests received, client "host does not answer" vs. rejection), no gameplay change (`docs/TESTING.md` §62). Earlier: 0.28.0 · protocol 39 — the story cardboard box (and every cardboard box) opens exactly once for both players; its contents appear on the host's table (W6B.2, pending manual QA, `docs/TESTING.md` §56). 0.27.1: Player 2 keeps its drone in inventory reports while flying, more precise drone / camera / call logs (W6B.1); 0.27.0: the other player's drone is visible while their body stays standing, security cameras disabled permanently by either player stay disabled for both and Player 2 can complete "Disable the 104 entrance camera", story phone calls are answered once for both (W6B, pending manual QA, `docs/TESTING.md` §55). 0.26.5: F10 story tests no longer block Player 2: the House 103 note does not exist in the original game (story14 is completed with the drone on the 104 camera), one consistent host readiness status, an invalid story test stops the client instead of retrying forever (W6A.5, pending manual QA, `docs/TESTING.md` §54). 0.26.4: story tests provide the drone + camera module for index 18, Player 2 spawns beside the host, the scenario check gates joins (W6A.4, pending manual QA, `docs/TESTING.md` §53). 0.26.3: F10 story tests start a fresh isolated story campaign automatically at the chosen index (W6A.3, pending manual QA, `docs/TESTING.md` §52). 0.26.2: visible pointer in both menus, F10 test sessions without a join code, cleaner story-step list (W6A.2, pending manual QA, `docs/TESTING.md` §51). 0.26.1: redesigned F8 multiplayer menu (normal Host / Join only) and a separate F10 developer menu (`Developer.EnableDeveloperMenu`, default off; test campaign, story-step selector, scenario reset) (W6A.1, pending manual QA, `docs/TESTING.md` §50). W6A (0.26.0): shared story foundation: one story campaign (the host's), Player 2 follows it; reading the House 103 note (story step "Disable the 104 entrance camera") advances the shared story for either player (W6A, pending manual two-PC QA, `docs/TESTING.md` §49). W2B (0.25.0): shared parcel-locker codes, story clues and parcel lockers: a code found by either player works for both, parcels are taken once (W2B, pending manual two-PC QA, `docs/TESTING.md` §48). W2A shared destructibles (0.24.0) user-verified (region-reload reset not tested). H3 (0.23.0: heavy loot sale integrity, Ranger rear hatch) pending manual two-PC QA (`docs/TESTING.md` §46). S1 shared sleep control and V1.4.1 are user-verified. Version history: `ModVersion` comment in `src/Shared/Protocol.cs`.

Both instances need the same mod version and protocol.

## Building and testing

`tools/build.ps1 -Package` produces the release `build/release/TS2-Multiplayer-<version>.zip` (BepInEx 5.4.23.5 bootstrap + core, the plugin, LiteNetLib, licenses, German README and setup guide `docs/DIRECT_CONNECT_SETUP_DE.md`); `tools/build.ps1 -Test` builds everything and runs all offline suites. Every release is a pre-release until its manual two-PC QA in `docs/TESTING.md` has passed. `TS2-Multiplayer-Launcher.exe` is a developer tool for local two-instance tests only.

The project includes:

```text
src/Plugin/     Game integration and runtime hooks
src/Shared/     Protocol and shared game-state logic
tests/          Automated regression tests
tools/          Build tooling
docs/           Project notes, progress, and QA checklists
```

The build script is at `tools/build.ps1`. Building and running the mod requires a compatible local game installation and the project's development dependencies. See `docs/TESTING.md` for the manual test plans and `docs/PROGRESS.md` for the status of each milestone.

**Back up your saves before testing.** Inventory and save synchronization are still under active development.

## Project direction

The end goal is straightforward: play through Thief Simulator 2 with another person, using the original game's mechanics wherever possible. Both players should be able to drive, interact, carry items, travel, and complete objectives without either player feeling like a spectator.

There's still a lot to finish, but the foundation is taking shape.

## Disclaimer

StolenPlayer is an unofficial fan-made project and is not affiliated with the developers or publisher of Thief Simulator 2. A legitimate copy of the game is required. Game assets and binaries are not included in this repository.

No open-source license has been assigned to this repository yet.
