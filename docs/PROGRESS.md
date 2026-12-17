# PROGRESS

## W11.4 QA4WORLD — 0.38.4, protocol 67 (2026-12-17) — PARTIAL, PENDING MANUAL QA

- **Seats** IMPLEMENTED BUT UNVERIFIED. Fresh holder stop history and brake until the host confirms driving, including non-Busy refusals. QA3 independent police preserved. QA3SEAT manual acceptance outstanding.
- **NER** IMPLEMENTED BUT UNVERIFIED and HIGH-RISK. Ordered non-recursive release and epoch checks, connected timeout guard, snapshot watermark, scan/adapter rebinding, native navigation state and traffic startup pose. The former 107 unbound natives, moonwalking and frozen agents need traces from both PCs. A departing or disconnected owner may leave only the last received state. A missing final native can delay takeover indefinitely.
- **Interaction census** IMPLEMENTED BUT UNVERIFIED in Unity. Sealed live and installed-file identities, separate legacy dispatch, host checks, census invalidation and revision tracking. Offline Hillville count 125. **Garages** IMPLEMENTED BUT UNVERIFIED. Original laptop and gate chain, retained hack flag, switch and door state. Real sound, collision, passage, reset and persistence remain untested.
- **Security, power, light and safes** IMPLEMENTED BUT UNVERIFIED for original actions and results. INCOMPLETE for remote cable visuals outside the private rig, exact reactivation timing after split loads and all race outcomes. Instant actions can run locally before the host answers. **Mailbox** IMPLEMENTED BUT UNVERIFIED for exclusive actor, due hour, native display and retrieval. HIGH-RISK for disconnect between native item mutation and commit. No durable two-phase compensation or proof of exactly-once rewards across interruptions.
- **Respawn** IMPLEMENTED BUT UNVERIFIED for identified controllers. INCOMPLETE for unidentified rigs and overlapping native coroutines. Check delayed exits and interrupted arrests with §88.
- **Windows** 71/71 suites passed including original-assembly plugin compilation and the two-process join smoke test. QA ZIP TS2-Multiplayer-0.38.4-QA4WORLD.zip, SHA256 2e1d0ed31d1fefcc2194d7e7a419acc7190734149632e114abfa087f98fc2444. No deployment. See CODEBASE_MAP §55, TESTING §88 and [execution plan](milestones/W11.4_QA4WORLD_EXECUTION_PLAN.md) for evidence, costs and limits. Mandatory follow-ups in PROJECT_PLAN remain open.

## W11.4 — QA3 seat reliability and passenger exit latency, 0.38.4-QA3SEAT / protocol 66 (2026-12-17) — IMPLEMENTED, PENDING MANUAL QA (W11.4 stays PARTIAL)

- **Scope (user prompt "W11.4 — QA3 Seat Reliability and Exit Latency").** Only the shared-seat path of QA3; independent native police, NER, world interactions, stolen vehicles and developer tools untouched. Classification before the change: QA3 police + seats VERIFIED by the user's practical two-PC test (2026-12-17), automatic exit slightly delayed (DEFECTIVE: latency), the other items below found by code review (HIGH-RISK, not reproduced in game).
- **Changes.** (1) Tri-state occupants `SeatWanted`: a CONFIRMED pursuit (reliable encounter report or a fresh same-scene snapshot) is the only reason for a release; a missing / stale / other-scene / caught / unresolved state is Unknown and only blocks new shared seating (QA3 evicted on any `BothClear()` false). (2) Event-driven wanted edges: the original `Police_Manager.Activate_Chase` postfix flushes the encounter report at once and notifies `VehicleSync`, which evaluates immediately (host latch, holder brake) instead of the next frame / 4 Hz poll; the teammate's applied report notifies too. (3) The holder brakes through the native EVP inputs as soon as it sees a confirmed pursuit (before the host's latch arrives). (4) One stationary check, measured on the simulating PC's original body (`ExitStopGate`: < 0.1 m/s for 0.1 s, tracked continuously so a parked car acknowledges at once) instead of the 0.5 s motion latch + the observer's 1.0 s window; the observer only checks that its replica reached the acknowledged pose (< 0.1 m). (5) While a car is held for an exit the holder streams at 10 Hz (QA3: 2 s parked heartbeat against a 2.0 s freshness window); the passenger requires an acknowledgement younger than 0.5 s. (6) The passenger can always use the original E exit (same moving / ground / clearance / recovery checks); during a pending release the seat offers only the exit. (7) `AllowEnterVehicle` no longer refuses a car whose record is still synchronizing (pre-QA3 decision). (8) A Busy driver lease is retried every 0.5 s until committed or the driver leaves (QA3: once). (9) The holder brakes the relevant car (`StopPick`: committed release, then its own driven car) instead of the last one checked. (10) `SEATREL` monotonic timing per PC for every step (Wanted, Latched, LatchSeen, Brake, Stationary, FlagSent, FlagSeen, ExitStart, SeatFreed, Control).
- **Protocol 66** (skips 65, which the reverted QA4 / DEVQA packages used): `StoppedForExit` now means "the simulator holds this car and measured it still"; a QA3 peer would wait for its old double check. Pins moved in the test files and `package-test.ps1`.
- **Not removed:** ground, clearance, capsule, recovery-ring and line-of-sight checks (`FindExitSpot`, `FindRecoverySpot`, `ExitRecovery.Decide`), joint-travel and UI holds, the moving-car refusal for voluntary exits, the host's latch until the real exit.
- **Evidence (this session, Linux Mono 6.12 csc against the pinned BepInEx 5.4.23.5 core):** see the W11.4 plan "QA3SEAT" phase log for the per-suite results. Windows full run, plugin compile against the installed game, packaging and two-PC QA: see the plan; two-PC TESTING §87 NOT TESTED.
- **Performance.** No new periodic message. Per frame: one tri-state evaluation only while a car with a passenger is bound (same accessors as QA3 plus one encounter-book read), one float compare for the stop gate per held car, no allocation outside one-shot log lines. Bandwidth: 55 B snapshots at 10 Hz only while a car is held for an exit (QA3: ~0.5 Hz parked) — about 550 B/s for the few seconds of a release. FPS not measured.

## W11.4 — original police restoration, 0.38.4-QA3 / protocol 64 (2026-12-15) — PARTIAL; police + shared seats PASSED the user's two-PC test (user report, 2026-12-17)

- **Two-PC outcome (user report, 2026-12-17).** QA3 passed the user's practical two-PC test within the police and shared-seat scope. The only reported issue in that scope is a slightly delayed automatic passenger exit. No logs or row-level outcomes were supplied, so individual rows are not marked PASS here. Open defect: passenger exit latency after a pursuit starts during a shared ride (investigate before W11.4 continues). Outside that scope the open items below are unchanged.
- **Repository state.** The user reset `main` to `c32b4e3` (0.38.4-QA3). The QA4 / DEVQA commits that followed (`68572035` .. `69440e1b`: host seat release + EVP braking on pursuit edges, interactable binding / garage identities / lease ordering, protocol 65, scene controller pinning, workshop catalog, jewelry guard, F10 developer QA tools) were intentionally reverted and must not be restored; any item they addressed is open again. Claude Code is primary developer again, Codex optional secondary developer / reviewer (AGENTS.md).

- **QA2 FAILED on two PCs.** See TESTING §85 outcome. P2 arrests transferred units, police records survived departure, Hillville leases arrived out of order, empty baselines left 107 unbound natives, and both PCs logged zero Hillville interactables. The earlier pending entries below are historical.
- **IMPLEMENTED BUT UNVERIFIED.** Independent original pursuits with owner-only decisions, credit, spawns and arrest cleanup. Removed star inheritance, shared HUD, merging, retargeting, budgets, transfer and remote attacks. Kept native observer replication, lamp/icon state, civilian targeting and attributed calls. Police-only receive book cleanup on departure. Host-gated shared seats require both clear, recheck at commit and use an acknowledged stop before a validated exit. Details and IL in the W11.4 plan, navigation in CODEBASE_MAP §53.
- **AUTOMATED TESTS PASSED.** Windows PowerShell `powershell -NoProfile -ExecutionPolicy Bypass -File tools/build.ps1 -Test -Release -Label QA3` passed all 71 suites including W11.4 (38/38), save isolation, launcher, packaging (17/17) and two-process smoke (6/6). Four compiler warnings. Verified `build/release/TS2-Multiplayer-0.38.4-QA3.zip` (27 files, protocol 64), SHA256 `529988f88fe1f8e2011ed57ee8add6d18a4fa1363510146b0489d4cc2dc97a18`. Two-PC QA3 remains NOT TESTED.
- **Performance (offline).** Three 1M-iteration .NET runs of SeatSafety + cached FleetBook.MayShare with a test predicate took 4.09–4.23 ms each, zero gen-0 collections. Excludes Unity accessors and Harmony. Simulated 10 s idle at 60 frames/s through VehicleSendPolicy gave 5 snapshots (275 B) vs 6 (330 B) when the stop bit toggled at 1.5 and 2.5 s, before audio and transport. No new periodic stream. Flags reuse the 9 B registry record and 55 B vehicle packet. Lamp changes reuse Aux. EVP has a per-physics-step instance check. Repeated exit searches back off when blocked. Real traffic, GC, FPS and effects on slopes are unknown.
- **Open.** Hillville lease ordering, empty baselines, disabled resident agents, traffic pose deviations, missing interaction bindings, laptop garage hacking, mailbox camera placement, respawn interaction cleanup, mass-correct cross-owner collisions and phase 3 (stolen, parked and mission cars). Vehicle foundation acceptance still gates phase 3. QA3 requires TESTING §86 only for this phase.

## W11.4 (continued) — world objects, sleep gas, NPC equipment, shop host transactions, slow-motion fix — **PARTIAL — phases 1, 2, 4, 5, 6, 7 BUILT + OFFLINE TESTED; phase 3 NOT IMPLEMENTED (waits for vehicle foundation acceptance); mass-correct cross-owner ramming INCOMPLETE — TWO-PC ACCEPTANCE FAILED (TESTING §85) — QA RELEASE 0.38.4-QA2 (protocol 63)**, 2026-12-13
- **Phase 4 (1df4ed2):** `InteractSync` shares security panels (one hacker, cable progress, result without the client's story step), light switches, fuse boxes, garage switches + doors and safes (stethoscope reservation, open state) on the original objects via host book `wactTxn` / pages `wact<kind>`.
- **Phase 5:** `GasSync` (MsgType 47): teammate's original gas particle + fog clouds, tool sensor sets `AI.is_inhaling_gas` on NPCs simulated here + gas detectors; gas-mask protection stays per player (each PC's original PlayerScript). Armed residents: `NerResidentBits.Armed` mirrors `AI.armed_weapon` (the bat, the only resident weapon in 1.27c).
- **Phase 7b:** `ShopSync` + `w114buy`: Player-2 car engine / traction / brakes / paint, tool upgrades, drone upgrades, drone restore, shares buy / sell are host transactions (host decides on its originals, charges the shared cash once, publishes `w114shop[.p]`); only the cheat edit stays refused.
- **Phase 2 review:** slow-motion ROOT CAUSE found in IL: `CarController.Update` calls `PauseCar` (drag 3) while the player is caught / tazed / gassed in a running car and 1.27c never resets it (single player reloads the checkpoint); the in-place multiplayer respawn kept drag 3. Fixed by restoring the recorded drag after the caught state (VehicleSync.Authority). Cross-owner ramming: one result per authority, but not mass-correct (kinematic replica) -> INCOMPLETE.
- **Evidence:** W114Tests 34/34 (P2.08, P4.01–06, P5.01–05, P7.04–07 with 0.38.3 / 0.38.4-QA negative controls), WalletTests 23/23; protocol 63 pins in 38 test files + package-test. Full `tools\build.ps1 -Test`: ALL 71 SUITES PASSED. **QA release:** `build\release\TS2-Multiplayer-0.38.4-QA2.zip` (protocol 63, 27 files, manifest verified), sha256 `eac96091c980cc7b3eac6f2f25cc335a8e504576caee55a26e24311c28a48412` (plugin `20bc986b…`); 0.38.4-QA (`6bcba3d0…`) and all earlier releases untouched.
- **Performance (offline):** gas state 30 B × 5 Hz only while released (+ one fog message per cloud), sensor OverlapSphere 5 Hz on the receiver; interact / shop messages only on use; host market poll every 2 s (publishes only changes); PauseCar bridge = one dictionary check per frame while non-empty.
- **Outcome (2026-12-14).** QA2 failed. Use §86 for QA3. Phase 3 remains gated.

## W11.4 — Complete gameplay replication & vehicle stability 0.38.4 — **PARTIAL — phases 1, 2, 6, 7 BUILT + OFFLINE TESTED; phases 3, 4, 5 NOT IMPLEMENTED — NOT IN-GAME TESTED — QA RELEASE 0.38.4-QA (not the W11.4 release)**, 2026-12-13
Plan, 0.38.3 log audit B1–B7, phase log, requirement matrix: `docs/milestones/W11.4_EXECUTION_PLAN.md`. Mod 0.38.4 / protocol 62 (QA release 0.38.4-QA below; no final W11.4 release: the milestone is knowingly incomplete).
- **QA release:** `build\release\TS2-Multiplayer-0.38.4-QA.zip` (protocol 62, 27 files, manifest verified), sha256 `6bcba3d0abf3f77548bb6b333e57ac6294d877ea07b1f1c124f5c7996b4c3c60` (plugin `a916b24f…`); `tools\build.ps1 -Test -Release -Label QA`: ALL 71 SUITES PASSED. Intermediate build for TESTING §84; every unfinished W11.4 requirement stays open. Previous releases untouched (0.38.3 sha256 re-verified).
- **Root causes (0.38.3 logs):** B1 `NerPolice` installed its replication in the constructor before `Attach` (`W.Enc.RemoteLifeEnded` NRE) -> police replication OFF on both PCs while SELFTEST passed; vehicle handover zeroed momentum, observers interpolated linearly without velocity (clearance / miss counters), passenger exit had no recovery (`no free spot beside the seat` x9); `EncounterRules.Accept` applied the pursuit rule to resident tasers (`Tazed(6) of Resident:… rejected: NotPursued`); two name tags, projected from overlay cameras.
- **Fixes:** adapter lifecycle (construct -> attach -> initialize -> readiness, rollback, stacks; SELFTEST fails when not ready); snapshot v2 with authority generation + original velocity, host `vgen`, stale rejection, Hermite observer, momentum on handover, kinematic observed police cars, drive diagnostics, passenger recovery; source-aware taser rule, stable NPC ids, MsgType 46 `NpcAlarm` handover of alarm owner + escalation memory; one gamertag from the gameplay camera; Cecil money catalog audit.
- **Evidence:** `tests/W114Tests*.cs` 18/18 (0.38.3 negative controls: police init NRE, 39 B snapshot / no generation, zeroed handover, resident NotPursued, instance-id escalation memory, overlay camera). Older scans retargeted (W113 04 / 09 / acc, W933 12, V161, snapshot sizes in Vehicle / Handoff / Travel / W93), all version pins 62 / 0.38.4. Full `tools\build.ps1 -Test`: ALL 71 SUITES PASSED (protocol 62 / 0.38.4).
- **Not implemented (INCOMPLETE):** vehicle categories + stolen-car lifecycle (phase 3), security panels / switches / garage doors / safes (phase 4), sleep gas + NPC equipment (phase 5), Player-2 car / drone upgrade and share purchases (refused as before). Slow motion: diagnostics only.
- **Performance (offline, not FPS):** vehicle snapshot 55 B (was 39) at the same rate (≈ 1.1 KB/s per moving car at 20 Hz); NpcAlarm ≤ 42 B per alarm change; drive diagnostics every 10 s per driven car; camera pick = one GetAllCameras pass per Repaint (reused buffer, no allocation); WantedGate key lookup adds one dictionary lookup per call.
- **Pending:** TESTING §84 on two PCs (then §83 / §82 / §81 / §80), then phase 3.

## W11.3 — Wanted state, police targeting & respawn integrity 0.38.3 — **BUILT — OFFLINE TESTS PASSED — NOT IN-GAME TESTED — PENDING TWO-PC QA (W10.3–W10.6, W11, W11.1, W11.2 and W11.3 stay OPEN)**, 2026-12-13
Plan, audit E1–E6 / L1 (0.38.2 host + client logs, original IL), design G1–G5, phase log, completion matrix: `docs/milestones/W11.3_EXECUTION_PLAN.md`. Mod 0.38.3 / protocol 61.
- Release `TS2-Multiplayer-0.38.3.zip` (protocol 61), sha256 `2a7006abe88ea94ddeb6d49b5a74630567595ca4a6659d828c233eb00fd06c3e` (plugin `415914ab…`); `tools\build.ps1 -Test -Release`: ALL 70 SUITES PASSED. Previous releases kept.
- **Root causes:** E1 police units chose any present player (`NerActors.Select`), original PolicemanAI / CopCar never check the wanted state; E2 units on the other PC kept their taser / chase state and late `Tazed` consequences ran on the respawned player; E3 a busy resident switched to the innocent P2 after P1's arrest and its `Delayed_Police_Call` was charged to the context target P2; E4 `AI.policeStarsAmount` (+1 after every call, also refused ones) survives the in-place respawn (single player reloads the scene); E5 consequences and replicated calls ran unvalidated (`NerWorld.Replaying` bypass); E6 180 s timer + local-only stale officers.
- **Fixes:** G1 encounter / pursuit generations (MsgType 45, consequence stamps validated before the original runs); G3 NPC encounter owners (offence re-owns, delayed calls keep owner + life); G4 escalation memory per NPC / player / life (6 transpiled `policeStarsAmount` sites, refused calls do not escalate); G5 one `Priority.First` call decision for every origin + `WANTED` diagnostics on every original writer, none inside a remote context; G2 police eligibility (active pursuit + unit binding, disengage with the original state, teammate life end, Update guard, taser refusal).
- **Evidence:** `tests/W113Tests.cs` 9/9 (Cecil IL anchors; 0.38.2 negative controls: P2 selected after P1 down, AtCreation charged P2, one star field reaching 3, unvalidated consequences, Replaying bypass). Older scans retargeted: W9Tests (timer anchor -> `WantedGate.Resolve`), all version pins 61 / 0.38.3.
- **Limits (stated):** NPC escalation memory and encounter owners live on the simulating PC (a lease transfer starts them fresh); a unit never serves a later encounter of a player it already served (fresh units of the new pursuit do); police helicopters only follow their own PC's pursued player (unchanged).
- **Performance (offline, not FPS):** Encounter message 7 B on change / connect / 5 s; consequence +4 B; officer / car Update guard = one cached eligibility lookup per owned unit per frame (field writes only when set); call decision per StartPoliceChase (sporadic); escalation memory = dictionary per call; owner poll 1 Hz over engaged NPCs. No new per-frame allocations.
- **Pending:** TESTING §83 on two PCs, then §82 / §81 / §80.

## W11.2 — Dynamic NPC targeting, instant events & police pursuit continuity 0.38.2 — **BUILT — OFFLINE TESTS PASSED — NOT IN-GAME TESTED — PENDING TWO-PC QA (W10.3–W10.6, W11, W11.1 and W11.2 stay OPEN)**, 2026-12-13
Plan, two-PC audit D1–D7 (0.38.1 host + client logs), design K1 / T1 / T2 / P1 / R1, phase log, completion matrix: `docs/milestones/W11.2_EXECUTION_PLAN.md`. Mod 0.38.2 / protocol 60.
- Release `TS2-Multiplayer-0.38.2.zip` (protocol 60), sha256 `6f136c42e76e6313f28e185a85e993a5dbd6eef2838c78b9386715a857dccc0c` (plugin `58bde9c6…`); `tools\build.ps1 -Test -Release`: ALL 69 SUITES PASSED. Previous releases kept.
- **Root causes:** D1 the routines panel refreshes only on the game-hour change (`NPCHabits.Update`) and the client waited for the host's periodic flush; D2 NPC marking per PC; D3 zero consequences = exclusive engagement + `PS.transform` read in the remote context; D4 pedestrians / officers / police cars bind one PlayerScript; D5 a partial arrest destroyed the arrested PC's units and the survivor's pursuit Left at the split; D6 delayed police calls resolved at resume time; D7 fleet prefab rolled per PC.
- **Fixes:** instant discovery flush + original UI refresh loop + live join replay (phase 2); `NerTargets` per-player perception and stable selection, `NerContext` remote context with `PS.transform` redirect, `NerCallAttribution` (phase 3); `NerActors` for pedestrians / officers / police cars, player-side calls as consequences (phase 4); police unit handover on a partial arrest (`NerPolice.Handover.cs`, NER event Handover, `NerWorld.ReleaseTo` / `Adopt`, `UnifiedPursuit.TeammateArrested`) (phase 5); seeded fleet roll, pepper spray per player (phase 6).
- **Evidence:** `tests/W112Tests.cs` 14/14 (Cecil IL anchors; 0.38.1 negative controls: bucket rule, exclusive engagement, resume-time attribution, Leave at the split, unseeded fleet rolls, collider-less avatar never sprayed). Older source scans updated where code moved: W10Tests 05 (marking through the original `SpotNPC(false)`), W10Tests.Police 26 (`ObserverOnly`), V161Tests C6 (protocol pin).
- **INCOMPLETE / limits (not faked):** the helicopter is not handed over (HelicopterAI has no remote context; the survivor's own budget spawns its own); a fleet spawned before the session existed can still differ in model (logged `model mismatch`); a delayed call for a player who left the region is dropped (logged); vehicle seat after the teammate's arrest uses the existing exit / entry paths (not changed).
- **Performance (offline, not FPS):** target upkeep 10 Hz per engaged NPC; remote context = 12 bool swaps + 1 transform redirect per Update of an NPC that targets the teammate; spray test only while a resident's spray works (1 s); fleet seeding once per route at scene load; handover one-shot (one reliable event per unit). Consequences are sporadic reliable messages. No new per-frame allocations in hot paths.
- **Pending:** TESTING §82 on two PCs, then §81 / §80.

## W11.1 — NER stabilization & unified police pursuits 0.38.1 — **BUILT — OFFLINE TESTS PASSED — NOT IN-GAME TESTED — PENDING TWO-PC QA (W10.3–W10.6, W11 and W11.1 stay OPEN)**, 2026-12-12
Plan, baseline audit B1–B8 (0.38.0 client log `20261212-204726_game_18340`; the host log was not on this PC, host facts from the milestone prompt), design R1–R5, phase log: `docs/milestones/W11.1_EXECUTION_PLAN.md`. Mod 0.38.1 / protocol 59 (reported wanted level is always the personal level).
- Release `TS2-Multiplayer-0.38.1.zip` (protocol 59), sha256 `48e7e24dd8af897a53bfde18a923b7dca9b63deaf5532240e5d939b92dcc6b0c` (plugin `530b2a64…`); `tools\build.ps1 -Test -Release`: ALL 68 SUITES PASSED. 0.38.0 release kept.
- **Root causes:** B1 `AI.Startt` / `ChangeBehaviour` coroutines re-enable the A* agent of observed residents (mid-air walker, "agent enabled" self-test problems); B2 visibility (LOD / at work) lives in the skipped part of `AI.Update`, so observed residents kept the renderer state of the moment they were observed (invisible indoor residents with visible icons); B3 the simulator's LOD uses only its own player (NPCs next to the teammate froze); B4 fleet ids could coincide (3 collisions per scan logged without names; traffic 1 car); B5 the first baseline arrived before the first scan (107 records, 0 bound); B6 the self-test measured against the newest state (3.1 m = the designed lag), and the 4 Hz tier extrapolated half the time; B7 the holder re-raised every original `DriveAway → One_Police_Less` decrement (waves, HUD 1 ↔ 2); B8 a merge destroyed the passenger's units.
- **Fixes:** `NerResidents` coroutine agent gate + per-frame re-gate, observer visibility bridge (original LOD rule on this PC's distance, at-work bit streamed), `LodTranspiler` (simulator LOD includes the teammate); `NerTrafficRules.Assign` fleet ids + named collision log; scan before binding a baseline + missing natives per kind; `NerInterp` adaptive delay + measured presentation error, speed / approach-aware rate, same-time self-test, `SYNC_DIAG NER precision`; `UnifiedPursuit` in `WantedShare` (own units kept, one raise per real increase, no holder input, debounced split), `NerPolice.LeaveWithoutCredit` / `SendCarsAway` (original End_Chase / DriveAway), helicopter budget on the original `spawnedHeli` gate.
- **Evidence:** `tests/W111Tests.cs` 6/6 (IL anchors via Cecil; 0.38.0 negative controls: renderer state, frozen LOD, shared fleet id, 0.33 m mean / 6.2 m newest-state gap vs 0.02 m, 5 re-raise waves in 40 steps vs 0).
- **INCOMPLETE (not faked):** pedestrian perception of the non-simulating player; cross-PC unit retargeting (each PC's units chase its own player; in a shared car that is the car, but ramming / tasing consequences come only from the simulating PC); the kind behind the 0.38.0 id collisions is not proven offline (new log names it); zero-consequence NPC interaction diagnostics need the host log / a new run.
- **Performance (offline, not FPS):** resident visibility evaluated once per second per observed resident, writes only on change; agent re-gate one bool read per frame; rate promotion raises a fast car from 4 to ≈ 8–10 states/s (≈ 265 B/s payload per car); fleet ranking once per 3 s scan. No new per-frame allocation in the hot paths (precision stats are counters).
- **Pending:** TESTING §81 on two PCs, then §80.

## W11 — Native entity synchronization rewrite 0.38.0 — **BUILT — OFFLINE TESTS PASSED — NOT IN-GAME TESTED — PENDING TWO-PC QA (W10.3, W10.4, W10.5, W10.6 and W11 stay OPEN)**, 2026-12-12
Plan, 0.37.6 baseline audit, reverse-engineered original architecture, NER design, phase log: `docs/milestones/W11_EXECUTION_PLAN.md`. Mod 0.38.0 / protocol 58 (MsgType 37..44 on `ChannelEntity` 3; 24..36 retired).
- Release `TS2-Multiplayer-0.38.0.zip` (protocol 58), sha256 `20637858d58277c1fc463ccc382abf77b9bcc3addf1ba998877019d3e6a8d309` (plugin `344fc488…`); `tools\build.ps1 -Test -Release`: ALL 67 SUITES PASSED; 0.37.6 ZIP untouched (sha256 b171824d…).
- **Architecture:** one replication system (NER) on the ORIGINAL entities: host lease book (first active player keeps the region; revoke → final baseline + release → grant), complete regional baselines, ordered events derived from state transitions, MTU-bounded adaptive state stream with 120 ms timestamped interpolation, actions (non-owner → owner) and consequences (owner → engaged player), gap resync. Adapters: residents / dogs, pedestrians, traffic (fleets + pooled, drivers), police (officers, cars, helicopter owned by the spawning PC).
- **Removed:** every 0.37.x entity writer (NpcWorld, NpcSync*, NpcAuthoritySync, NpcHearSync, PoliceIncidents, PoliceReplica, TrafficSync, HitRouter, EntityDiag), their shared models and legacy suites. No legacy writer runs beside NER.
- **Evidence:** `tests/W11Tests.cs` 14/14 over real LiteNetLib (0.37.6 lease flapping reproduced: 6 transfers in 3 min vs 0; late join with 11 buffered events; 500 states in 17 parts ≤ 1009 B; interpolation mean 0.3 cm; 229 original members + 17 IL facts via Mono.Cecil); W10 reflection audit of every NER lookup against Assembly-CSharp 1.27c.
- **INCOMPLETE (documented, not faked):** pedestrians perceive only the simulating PC's player; officers chase / taze only their own PC's player (the other player's sighting starts that player's own pursuit on its PC); traffic driver concern marker per PC; pepper spray on the remote player; AI car deformation on observed cars.
- **Performance (offline, not FPS):** 500-entity baseline 0.17 ms, state apply 0.02 µs, interpolation sample 13 ns, 100k applies 0 gen-0 GCs; busy region ≈ 460 states/s ≈ 15.7 KB/s one way. FPS only from the two-PC run (TESTING §80 row 15).
- **Pending:** TESTING §80 on two instances / PCs (F10 SELFTEST in Madison, Hillville, one more region).

## W10.6 — Game reverse engineering & multiplayer architecture repair 0.37.6 — **BUILT — OFFLINE TESTS PASSED — PENDING TWO-PC QA (W10.3, W10.4, W10.5, W10.6 stay OPEN, several items INCOMPLETE)**, 2026-12-12
Plan, IL reference, root causes R1-R7, phase log: `docs/milestones/W10.6_EXECUTION_PLAN.md`. Mod 0.37.6 / protocol 57 (ActorEvent.F carries perception gates, TrafficState Peace carries the driver concern code; no new message types, wire sizes unchanged).
- Release `TS2-Multiplayer-0.37.6.zip` (protocol 57), sha256 `b171824dc27b629ed33f3032b811b0b882ada50c9eb19dddc06da853ded264da` (plugin `4fbc49e1…`); `tools\build.ps1 -Test -Release`: ALL 68 SUITES PASSED; 0.37.5 ZIP untouched (sha256 b78825bf…).
- **Root causes (0.37.5 logs, host pid 12664 / client pid 6560):** R1 police prefabs are stored inactive and the originals call `SetActive(true)` right after `Instantiate` (`Police_Manager.SpawnNewPoliceCar` IL_00bb / IL_010f) - `PoliceReplica.Spawn` never did → `policeCopies 2 visible 0 placed 0`; R2 `PursuitTracker` never attributed stars the holder earned while merged → a seat re-lease ended the merge and `EndBorrowed` wiped them (`stars 1 -> 0`, `2 -> 0`); R3 no per-NPC call limit (85 calls of `NPC_Dog 2`) and the coroutine `AI.<Delayed_Police_Call>d__277` resumes outside the remote context → the simulating PC's player got the teammate's call; R4 the observer never ran the sensor pulses of `AI.Update` (IL_0091..IL_00c8 / IL_01a3..IL_0201) → no NPC perceived the observer's player (`events sent 2`, `actors engaged 0`), and `isOnPossesion` / `isOnPossesionRange` are written only by `OnPossesion` triggers for the local player; R5 exclamation icon / colour / minimap colour sit in the skipped decision block, traffic copies kept the prefab's `ConcernTxt`; R6 observer cross-faded the collapse clip at default speed (original freezes at normalizedTime 0.8, IL_2f55) → stand / fall loop; R7 shared routines applied silently (original `DiscoverHabit` plays `DiscoverAnim "SideAnim"`).
- **Fixes:** `PoliceReplica` activates copies after stripping + SELFTEST counts only verified copies (active, rendered, placed, ≤ 4 m from the stream pose: `PoliceReplicaRules.Verified`); `PursuitTracker` attribution (holder: original raise above the requested level = own; passenger: own original call while merged = own; escape / arrest while merged clears + 3 s hold); `PoliceCallGate` (same NPC, equal / lower stars, < 2 s = duplicate; escalation passes) + `NpcSync.ConsPolice` routes delayed calls of an NPC engaged with the teammate; `NpcSync.Observer.cs` (sensor pulses on the observer with the original rates, perception flags in `ActorEvent.F`, authority remote context swaps `isOnPossesion` / `isOnPossesionRange` / `PlayerScript.isInvisible` and restores them, original indicator + minimap colour, knockdown freeze); `TrafficSync` streams `SidewalkNPCDetect.concern` as `TrafficConcern` code, copies clear and apply `ConcernTxt` with the original texts / colours; `KnowledgeSync.Present` plays the original notice for a routine only the teammate found (silent on join / load).
- **Evidence:** `tests/W106Tests.cs` 12/12 PASS (0.37.5 rules reproduced in-suite as negative controls: EndBorrowed wipe, 85 accepted calls, 0 observer pulses, F = 0 possession, 8 collapse restarts in 10 s; Cecil IL facts for every member / offset used); full `tools\build.ps1 -Test`: ALL 68 SUITES PASSED (version pins 57 / 0.37.6; W10 / W9.3.3 source checks updated to the new wiring).
- **INCOMPLETE (not faked):** police officers perceiving / tasering the teammate on foot (`PolicemanAI` binds one `PS`; needs its own remote context); pedestrian (`SidewalkAI`) perception of the observer's player; pepper spray on the remote player; AI car deformation on copies; traffic occupant interactions on copies; police copy minimap markers. Nothing here is IN-GAME TESTED.
- **Performance:** observer: two float timers + one distance per observed resident per frame, a sensor pulse only within `detectDistance` / possession range (the same pulse the original runs on the simulating PC); indicator written only on change; rules 1.6 µs per frame for 200 NPCs (W106 11); traffic concern: one cached component lookup per car instance, one float read per 10 Hz send, an extra pose only when the code changes; call gate O(1), ≤ 64 entries; no new messages, sizes unchanged, no per-frame allocation. FPS NOT measured.

## W10.5 — Critical synchronization repair 0.37.5 — **BUILT — REAL-TRANSPORT TESTS PASSED — PENDING TWO-PC QA (W10.3, W10.4, W10.5 stay OPEN, several items INCOMPLETE)**, 2026-12-12
Plan, root causes, coverage matrix: `docs/milestones/W10.5_EXECUTION_PLAN.md`. Mod 0.37.5 / protocol 56 (traffic variant = prefab name hash; no new message types).
- Release `TS2-Multiplayer-0.37.5.zip` (protocol 56), sha256 `b78825bf3af91ae33a6246c76892a7211239949e45bd8c61911008adb75ccffb` (plugin `e4e8f9c9…`); `tools\build.ps1 -Test -Release`: ALL 67 SUITES PASSED; 0.37.4 ZIP untouched (sha256 072a3466…).
- **Root causes (0.37.4 logs, host pid 9588 / client pid 6272, Madison):** R1 variant = index in `trafficPrefabs`, but Madison's cars are route cars (`AITrafficWaypointRoute.SpawnTrafficVehicles`, never `EnableCar`) → `variantUnknown 4` → viewers `copyFailed 4`, `replicated 0`; R2 Madison is a fixed fleet (no pooling) - the W10.4 gate parked the non-authority's cars for good (`gatePooled 4`, `activeOriginals 0`); R3 digest compared books, not physical copies ("match" with no car on screen); R4 the merged passenger had no level to show on its HUD; R5 misleading `original StartPoliceChase` log during a ragdoll replay.
- **Fixes:** `src/Shared/TrafficFleet.cs` (name-hash variants, catalog of controller + route + runtime prefabs, fixed-fleet rule: one fleet per region, park / resume with original `MoveCarToPool` / `EnableCar` + `ChangeToRouteWaypoint` setters, takeover at the copies' poses, `ReplicaAudit`, `WantedHudRules`); `TrafficSync` rewrite (catalog, fleet gate, physical audit every 2 s, PHYSICAL MISMATCH vs book mismatch, copy-failure reasons, self-test); `PursuitTracker.Display` + `WantedShare` drives the original Police_Manager HUD objects on the passenger PC (never `isPoliceChase` / `current_stars` / music); `PursuitGuard` returns early in the replay scope; `SELFTEST PASS|FAIL` every 30 s and via the F10 button "Sync-Selbsttest (Ergebnis im Log)".
- **Evidence:** `tests/W105Tests.cs` 9/9 PASS (real LiteNetLib + Cecil; 0.37.4 rules reproduced in-suite as negative controls: variantUnknown 4/4, copyFailed 4 / copies 0 / book match, double fleet, passenger level 0); full `tools\build.ps1 -Test`: ALL 67 SUITES PASSED (version pins 56 / 0.37.5 updated).
- **INCOMPLETE (not faked):** police perception of the remote player on foot; police copy minimap markers; pepper spray on the remote player; AI car deformation on copies; drivers on traffic copies not verified in game; takeover routing is best effort (nearest waypoint ≤ 40 m ahead). Fully automated in-game scenarios not possible (no input injection) - F10 self-test reports actual Unity object state. Two-PC plan TESTING §78.
- **Performance:** catalog once per region start; audit every 2 s (, ≈ 27 µs / 200 copies); hash lookup 0.24 µs; takeover pairing 2.2 ms per 64 cars once; HUD 4 Hz, writes on change; self-test every 30 s; no per-frame allocation; wire sizes unchanged. FPS NOT measured.

## W10.4 — Complete NPC, police & world synchronization 0.37.4 — **BUILT — REAL-TRANSPORT TESTS PASSED — PENDING TWO-PC QA (milestone stays OPEN, W10.3 stays OPEN, several items INCOMPLETE)**, 2026-12-11
Plan, root causes, coverage matrix and phase log: `docs/milestones/W10.4_EXECUTION_PLAN.md`. Mod 0.37.4 / protocol 55 (new MsgTypes 34 EntityHit, 35 TrafficDigest, 36 TrafficResync).
- Release `TS2-Multiplayer-0.37.4.zip` (protocol 55), sha256 `072a34667d2b79f44a2d4681775b746379bef67acb2c515793421b6a3a7d36d8`; `tools\build.ps1 -Test -Release`: ALL 66 SUITES PASSED (incl. W104Tests 12/12); 0.37.3 ZIP untouched (sha256 26c008f2…).
- **Root causes (0.37.3 logs, host pid 15196 / client pid 17164, Madison):** R1 `SessionNode` handed ONE reader to every subscriber of a message type - NpcSync consumed NpcResync, TrafficSync's full-set request never parsed → client `TrafficCar 4/0` all session (lifeRecv 1, fullSets 0), 18 resyncs; R2 `SidewalkAI.ActivateRagdoll` refused on the observer and never routed → host `Pedestrian 6/5`, dead pedestrians kept walking on the other PC; R3 `WantedShare` raised the passenger with `Activate_Chase` → two original pursuits of one car; R4 traffic only around the authority player; R5 (hypothesis) kinematic copies moved by transform teleports → PhysX depenetration "floating" cars after police impacts.
- **Phases 1-2:** dispatch rewinds the reader for every subscriber, a throwing handler is isolated; per-car traffic owners (each PC simulates the cars around its own player, spawn gate inside the authority player's zone, owner epochs, own digest 35 / resync 36, NPC authority change keeps every car); copies are kinematic interpolated rigidbodies moved by `MovePosition`/`MoveRotation` in FixedUpdate (traffic + police cars); `HitRouter` routes a player car's hit on a copy to the owner (original rigidbody impulse + `PlayAngry`), throttled.
- **Phase 3:** pedestrian ragdoll both directions (original `SidewalkAI.ActivateRagdoll` replayed once with a proxy hitter, player-side `StartPoliceChase` / `Update_Last_Location` skipped in the replay), officer ragdoll owner ↔ copy (original `PolicemanAI.ActivateRagdoll` / ragdoll prefab on copies), registry removal.
- **Phase 4:** one original pursuit per shared vehicle on the holder PC at max(personal levels); the passenger PC ends its own pursuit without escape credit (`PoliceIncidents.EndWithoutCredit`); personal levels kept; separation ends a borrowed pursuit / restarts at the personal level / resumes the passenger's own pursuit; vehicle escape clears the passenger's level.
- **Evidence:** `tests/W104Tests.cs` 12/12 PASS (real LiteNetLib + Cecil; in-suite 0.37.3 reproductions of the shared reader, 4/0, 6/5, duplicate pursuit); `tests/w104-negative.ps1` on git c96025f: 2 of 2 defects REPRODUCED (exit 1); full `tools\build.ps1 -Test`: ALL 66 SUITES PASSED (version pins in V161, W91, W932, package-test updated; the W9.1 passenger raise checks now pin the W10.4 PursuitTracker).
- **INCOMPLETE (not faked):** pepper spray on the remote player (`PepperSpray.Update` → tag "Player" = local player only); police perception of the remote player (PolicemanAI / CopCar bind the local PS); police copy minimap markers; AI traffic car deformation on copies; stars added during a merged pursuit are not attributed to a personal level (design choice). Unity side (Harmony hooks, copies, PhysX) not automatable - two-PC plan TESTING §77.
- **Performance:** no per-frame scans added (traffic gate 2 Hz, reconcile 1 Hz, digest every 5 s, hits only on original `OnCollisionEnter` events, pursuit tracker 4 Hz); bookkeeping 2 owners × 60 cars ≈ 0.8 µs per owner per tick (W104 10); EntityHit 41 B reliable, lifecycle ≤ 894 B per message (MTU-safe); copies add one MovePosition per copy per FixedUpdate. FPS NOT measured (two-PC QA).

## W10.3 — Complete regional world and NPC synchronization 0.37.3 — **BUILT — REAL-TRANSPORT TESTS PASSED — PENDING TWO-PC QA (milestone stays OPEN, several categories INCOMPLETE)**, 2026-12-11
Plan, root causes, coverage matrix and phase log: `docs/milestones/W10.3_EXECUTION_PLAN.md`. Mod 0.37.3 / protocol 54 (new MsgTypes 31 EntityLife, 32 TrafficState, 33 EntityDigest; NpcResync reasons Digest / Join).
- Release `TS2-Multiplayer-0.37.3.zip` (protocol 54), sha256 `26c008f283098079683cefbde93537c0bbe00522c42d91a0a53141d1a3eff857`; `tools\build.ps1 -Test -Release`: ALL 65 SUITES PASSED (incl. W103Tests 11/11); 0.37.2 ZIP untouched (sha256 b4987784…).
- **Root causes (0.37.2 logs, host `LogOutput.log` / client `plugin.log`):** R1 pedestrians (`SidewalkAI`, MadisonSt 6 / Hillville 4) were census kind Unsupported → simulated per PC; R2 street traffic (TurnTheGameOn `AITrafficController`, spawned around the LOCAL player) not synced at all → each PC its own random cars; R3 `NpcAuthorityRules.Choose` = lowest running slot → P1 took the region from P2 and reclaimed it after its arrest (host l.407 / l.419); R4 the observer refused 152 states before its authority record arrived and waited 2 s for a resync; R5 police copies have no perception / markers (unchanged, INCOMPLETE).
- **Authority (phase 1):** first active player keeps the region (host-observed arrival per region, tie = lower slot, frozen = paused / caught / loading skipped, no reclaim by the former owner or the host); host stays coordinator (commits `w9npcA`, campaign transactions unchanged). Generations / epochs / late-packet refusal unchanged.
- **Registry (phase 2):** `src/Shared/Entities.cs` — `EntityLedger` (authority: a new id per activation, pool reuse = new id), `EntityBook` (observer: reliable lifecycle, full sets reconcile extras, duplicate / unknown / stale counted, reset per region / generation / sender), `EntityDigests` (per-category count + xor + sum of mixed ids) + `DigestWatch` (2 mismatches → resync).
- **Pedestrians (phase 3):** census identity for `SidewalkAI` (cars of the traffic system skipped), streamed with the residents; observer skips `SidewalkAI.Update` + 11 decision methods, pose / clip / flags from the stream; the original minimap item follows the object. **INCOMPLETE:** pedestrians perceive only the simulating PC's player (SidewalkAI binds one PlayerScript in `OnEnable` IL_0012).
- **Traffic (phase 4):** `TrafficSync` — authority: lifecycle per `EnableCar` / `MoveCarToPool` + 1 Hz reconcile, reliable full sets / batches ≤ 40, poses 10 Hz on the part path (MsgType 32); observer: the three `GetCarFromPool` callers suppressed (`SpawnTraffic`, `SpawnRandomFromPool.Update`, `SpawnTypeFromPool.Update`), own cars pooled by the original `MoveAllCarsToPool`, the authority's cars shown as stripped original-prefab copies. **INCOMPLETE:** no copy minimap marker (original traffic marker is a per-PC alert, `SidewalkNPCDetect.Update` IL_029f), traffic not continuous at an authority handover (new authority's own pool), no traffic near a distant observer (spawn center = the authority's player).
- **Join state + diagnostics (phase 5):** observer start → immediate NpcResync Join (full NPC snapshot + traffic set); `EntityDiag` digest every 5 s from the authority, mismatch → `ENTITY_DIGEST` warning, 2 in a row → full resync; `SYNC_DIAG ENTITY <kind>` lines (originals / registered / authoritative / replicated / missing / duplicates / spawns / despawns / suppressed / deviation).
- **Evidence:** `tests/W103Tests.cs` 11/11 PASS (real LiteNetLib): 100 residents + 10 pedestrians + 30 cars with 210 spawns / 180 despawns → every category applied, digests equal, 0 ghosts / duplicates; lossy relay (30 %, 5–150 ms) during churn → set converges, 0 ghosts; late join with churn between full-set parts → exact set, older snapshot never overwrites newer; authority host → client: late gen-1 lifecycle refused, set replaced; two regions refused cross-wise; 700 entities 0.05 ms / tick, lifecycle ≤ 894 B, pose parts ≤ 1023 B, digest 53 B. **Negative control** `tests/w103-negative.ps1` (0.37.2 sources, git bc87cde): exit 1 — P2-first → P1 takes over, reclaim after arrest, pedestrians 0/10 + traffic 0/30 missing while "residents 100/100".
- **Still INCOMPLETE (not faked):** police perception of the non-simulating player (PolicemanAI bound to the local `PS` / `player`; copies have no sensors), police copy markers; cat / associate (CodenameAI) / MobGuy / Priest / Mannequin / Imp / Demon / helicopter-as-entity; Unity side (Harmony prefixes, copies, minimap) not automatable — two-PC plan TESTING §76.
- Hot paths: traffic 10 Hz pose plan (≤ ~30 cars), 1 Hz reconcile pass over `carList`, observer one dictionary lookup per pose; digest one pass per 5 s; ENTITY diag `FindObjectsOfType` only every 30 s. FPS not measured.
## W10.1.2 — Critical bugfix 0.37.2: NPC network transport — **BUILT — REAL-TRANSPORT TESTS PASSED — PENDING TWO-PC QA (milestone stays OPEN)**, 2026-12-11
- **P0 root cause (both 0.37.1 logs, host l.229 / client l.370, DEFECTIVE):** `NpcSync.Stream` wrote a fixed `NpcStateCodec.MaxEntries` = 48 NPCs per datagram = 13 + 48 × 24 = **1165 B**, `StreamBehaviour` 64 × 16 + 13 = **1037 B**. LiteNetLib 1.3.1 never fragments `Unreliable`; `NetPeer.GetMaxSinglePacketSize(Unreliable)` = Mtu − 1 = **1023 B** (InitialMtu 1024). `NetPeer.Send` threw `TooBigPacketException` on the first authority tick, `NpcWorld` disposed the NPC sync for the session → `SYNC_DIAG NPCSYNC off`, observer frozen without states, takeover "100 without a fresh snapshot". The W10 test asserted "< 1100 B" (wrong bound). Police MsgType 28 used the same chunking (only > 42 entities overflow).
- Release `TS2-Multiplayer-0.37.2.zip` (protocol 53), sha256 `b498778471b19acce4ee9bf00ba4e0866a572959d69f350607f8ad737fd88516`; `tools\build.ps1 -Test -Release`: ALL 64 SUITES PASSED (incl. NpcTransportTests 17/17); 0.37.1 release files untouched.
- **Fix:** `src/Shared/SnapshotParts.cs`: one snapshot number per tick, parts planned on the REAL serialized bytes against the live connection's `GetMaxSinglePacketSize(Unreliable)` (asked per tick), 15 B part header (region, generation, sender, snapshot, part/parts, count); receiver `SnapshotModel` keeps the newest snapshot PER NPC (parts never discard each other; late parts only lose against newer states; period reset on region / generation / sender); `NpcResync` MsgType 30 (reliable) → authority forces a full state + behaviour snapshot; observer asks after 2 s with missing NPCs and hands NPCs back to the original AI after 8 s without any state (logged, re-observed on the next packet); `RecoveryGate` in `NpcWorld`: an exception recovers (NPCs back to original AI, census rebuilt after 2 s, full snapshot / resync), disabled only after 5 failures / 60 s. `SessionNode.TrySend`: every unfragmented send (Unreliable / Sequenced / ReliableSequenced) checked against the limit, refused + logged `NET_OVERSIZE MsgType n (Name) size B > limit B allowed for method on channel c (mtu m)` instead of throwing. Protocol 53 (wire change of 25 / 28 / 29 + MsgType 30), mod 0.37.2.
- **Evidence (real LiteNetLib, two local endpoints, production codec / send path / receive model):** `tests/NpcTransportTests.cs` 17/17 PASS. 1 / 32 / 100 / 200 / 500 NPCs both directions with maximal values: states 1 / 1 / 3 / 5 / 12 parts, behaviour 1 / 1 / 2 / 4 / 8 parts, largest 1023 B (limit 1023 B, mtu 1024), every id sent = received = applied, missing 0. Loss + reorder: lossy UDP relay inside the live connection (30 % loss both ways, 5–150 ms delay): 27 % NPC datagrams lost, out-of-order arrivals, 0 regressions, 1 heartbeat → 100/100; replay 35 % dropped + shuffled: 0 regressions (the 0.37.1 sequence filter would have dropped 13 of 15 delivered datagrams). Authority host → client → host (gen 1..3): 100/100 each, late gen-1 / gen-2 datagrams refused. Injected send exception → recovery + resync → 200/200 applied. **Negative control** `tests/npc-transport-negative.ps1` (0.37.1 sources from git 8f3df8f, verbatim old loop): 100 / 200 / 500 NPCs FAIL with `TooBigPacketException … 1023 bytes (datagram 1165 B, MsgType 25)`, 0 NPCs applied — the log defect reproduced; 1 / 32 pass (single datagram ≤ 781 B).
- **Other dynamic unreliable packets audited:** CameraSweep 23 ≤ 10 + 64 × 15 = 970 B (bounded; > 64 cameras would be truncated, MadisonSt has 22); PlayerState / VehicleState / HeavyMotion / ItemMotion fixed size; PoliceState 28 now on the part path; VehicleDeform / reliable messages fragment. Every send now goes through the oversize guard.
- **P1 marking (original IL, Mono.Cecil):** `PlayerScript.Update` IL_3eff (SpotNPC = observation highlight), IL_3f50 (mark prompt + `mark_npc` → `AI.DiscoverHabit(10)` IL_3fee = routine discovery), IL_4047 (camera marking) all require `PlayerScript.markingSkill`, set only by `Inventory.CheckSkills` from `Skill_Manager.Check_If_Skill_Learned("marking_skill")` (SPrefs pref ≥ 1 or isLearned). Other SpotNPC paths without that gate: drone sensor (`PlayerRemoteDrone.Update` IL_01ef), planning mode (`PlanningMode.Update` IL_0091), associate (`CodenameAI.Update`); `AI.SpotNPC` itself refuses in hard mode / while the player's vehicle runs. Both 0.37.1 logs: shared progression `skills 0` (2 points unspent) → the original refuses every press; no mod prefix suppresses SpotNPC / DiscoverHabit (KnowledgeSync = postfix only). Purchases run `CheckSkills` on both PCs (host transaction `AfterApply(true)`, client mirror `AfterApply`). VERIFIED CORRECT (gate) / IMPLEMENTED BUT UNVERIFIED (two-PC purchase).
- **P2 police flicker (original IL):** `PolicemanAI.Update` IL_0cba / IL_0d60: an officer that reached its car (`backToCar` / `runCarNewLocation`, < 3 m) is removed from `spawned_policemen` and `Destroy`ed, the car `DriveAway` / `DriveToNewPlace`s, new officers spawn there (`OnEnable` adds). The owner's incident count 2 → 0 → 2 and new copies are that original lifecycle (new GameObject = new entity id, correct); the old copy disappears 2.5 s later (unseen timeout). Not a visibility filter, id or streaming defect. Copies still have no own perception: INCOMPLETE (reported).
- Hot paths: authority 10 Hz plan + serialize ≤ 2 × entries (no allocation per tick except the 3 s census); observer per packet one dictionary lookup per entry; starvation check one pass at most every 2 s; TrySend one comparison. Traffic unchanged except +2 B per part. FPS not measured (needs the real game).

## W10.1 — Critical synchronization repair after the failed 0.37.0 two-PC test — **BUILT — AUTOMATED TESTS PASSED — PENDING TWO-PC QA (milestone stays OPEN)**, 2026-12-10
- Plan / root causes: `docs/milestones/W10.1_EXECUTION_PLAN.md` (R1–R8 from both 0.37.0 LogOutput files). Release `TS2-Multiplayer-0.37.1.zip` (protocol 52), sha256 `af8957c6a67718794a5ba9665da53469c2e238e47de8a5251585c83fd8eb5be1`.
- **R1 NPC set empty (DEFECTIVE in 0.37.0):** `NpcSync.Rebuild` read only the region namespace; all residents are MainScene census AIs → 0 NPCs, sync never ran. Now MainScene + region scene, re-checked every 3 s. IMPLEMENTED BUT UNVERIFIED.
- **R2 perception layer off (DEFECTIVE):** `AI.FallAsleep` is `(float, bool)`; the `(float)` lookup returned null and `InstallActors` disabled the whole layer. Fixed lookup / forwarding / replay; MainScene residents forwarded. New Cecil test 32 resolves every reflection lookup of the W10 code against Assembly-CSharp (mutation-checked: fails on the old signature).
- **R3 repeated arrests (DEFECTIVE):** only the first car is in `spawned_cars`; `SpawnNewPoliceCar` cars are in no list, so their officers survived the arrest and the next pursuit started with a leftover officer. Every car is recorded at `CopCar.Awake`; cars / officers of a terminated pursuit arriving later are removed (1 Hz sweep, respawn sweep); escape keeps the original drive-away. Offline: 10 cycles per player (test 36).
- **R4 no counters in the logs:** `SYNC_DIAG` every 30 s while connected, independent of `Debug.PerfStats` (sent / recv / applied / unmapped / deviation / losses / takeovers / police late removals / strip failures).
- **R5 marking:** `markingSkill=false` matches the save (no learned skills); original gate kept, purchases already refresh `Inventory.CheckSkills` on both PCs; state now logged (`MARK marking skill …`).
- **R6 ProtocolMismatch:** the 0.37.0 host logged no request for the rejected attempt → another program answered (not provable from the logs). Version rejections now carry the answering host's protocol / mod (old clients keep 1 byte).
- **R7 minimap:** arrow object deactivated while the teammate sits in a vehicle (driver / passenger), reactivated on foot (original OnDisable / OnEnable).
- **R8 double reactions:** W9.1 hearing bridge skips NPCs managed by the NPC authority.
- **NPC handover:** MsgType 29 decision state (routine hour, sleep, sitting, out of house, escape, alarm, peace) written into the original AI when this PC takes over.
- **INCOMPLETE (reported, not faked):** police perception of the NON-pursued player (one pursuit per original Police_Manager bound to its local PlayerScript); shared associate (W10).
- Hot paths: NpcSync behaviour snapshot 1 Hz (≤ 64 × 16 B), Rebuild every 3 s (one pass over ~100 census NPCs), police sweep 1 Hz only outside a pursuit, minimap one `activeSelf` check per frame, SYNC_DIAG 4 lines / 30 s. FPS not measured (needs real game).

## W10 — Full NPC, police & world AI synchronization — **PARTIAL — BUILT — AUTOMATED TESTS PASSED — PENDING TWO-PC QA**, 2026-12-10
Plan + phase log: `docs/milestones/W10_EXECUTION_PLAN.md`. Mod 0.37.0 / protocol 51 (new MsgTypes 24-28, Session key `w9npcA`).
- **Minimap (phase 1):** the teammate arrow is the original NPC arrow (`GameManager.newNPCicon`), size 8, P1 pink #EC4899 / P2 red #FF4C4C, no fallback icon. Root cause of "too big / missing / unrelated symbols": the fallback copied whatever minimap item was loaded first (garage icon, size 0 copies).
- **Discovery / marking (phase 2):** root cause NOT established offline; `MarkDiag` logs the failing original gate of `mark_npc` (`MARK` log lines, `MARK_STATS`). Planning mode verified per PC (original `PlayerScript` state, never synchronized).
- **Police incidents (phase 3):** one incident per player (id / target / region / generation / stars / officers / vehicles / state), reliable MsgType 24, idempotent book (duplicate / stale / after-termination refused). Arrest: the caught PC removes its incident's officers, cars and helicopter at the first `GotCaught` (immediately, no 6-30 s retire delay); pending spawn coroutines of the old incident are refused by epoch. The W9.3.3 stale-officer retirement was removed.
- **Regional NPC authority (phase 4):** host commits `w9npcA` per region: lowest present player that is not paused / caught / loading simulates, 1 s hysteresis, generation per owner change; packets need owner + generation.
- **Observer mode (phase 5):** the authority PC runs the original AI and streams residents / dogs / jail guards (MsgType 25: pose, dominant original clip, flags); the observer runs only the original per-player presentation block of `AI.Update` (transpiler, IL_257c..IL_278c), pathing off, decisions refused.
- **Two-player perception (phase 6):** observer forwards sensor / hearing / knock-out events (MsgType 26); the authority runs the original method in a remote context (remote avatar as `AI.player` + the remote player's perception inputs, restored in a finalizer); engaged-actor rule (no switching, 5 s calm release); player consequences (police call, taser, spotted, detection, seen flags) go to the engaged player's PC (MsgType 27).
- **Police copies (phase 7):** the other player's incident officers / cars / helicopter are shown as stripped copies of the original prefabs (MsgType 28), removed at once at incident end.
- **Dogs / meat / cameras / associate (phase 8):** dogs and jail guards follow the NPC authority; Dog Meat claimed only by the authority's dog; camera detection per PC (audit); police copies untagged. **Associate sharing INCOMPLETE** (per-PC original associate; hire once / shared action points / commands from both not built).
- **Integration (phase 9):** respawn never next to a pursued teammate (`TeammateState.Pursued`); a paused / caught PC hands the NPC simulation to the running player; W10 never changes `timeScale`.
- **Known limitations:** NPC one-shot sounds / warning texts not replicated to the observer; in the remote context other PlayerScript inputs are the simulating PC's; ThiefRating counters may count a teammate's sighting; whether the remote avatar carries the "Player" tag / colliders for every sensor is UNVERIFIED; police copies have no minimap icon.
- **Tests:** new suite W10 (29 cases incl. reordered / duplicated / stale packets, IL anchors of every hook); intentional updates W933 11/12, W9 21, W42B 472; version pins 0.37.0 / 51.
### Performance
Authority: 10 Hz stream of the region's NPCs (24 B per changed NPC, all every 1 s; max 48 per packet), cached AnimationState arrays (no per-tick allocation after warm-up). Observer: presentation block + pose blend per NPC per frame instead of the full AI decision code (expected cheaper than the original). Perception events rate-limited 4/s per NPC. Police copies: owner 10 Hz reads of a handful of entities; one component strip per copy (event). Counters: `NPCAUTH_STATS`, `NPCSYNC_STATS`, `POLICE_STATS`, `POLICECOPY_STATS`, `MARK_STATS` in the periodic stats line. No in-game FPS measured.
### Release
`.\tools\build.ps1 -Test -Release`: ALL 63 SUITES PASSED (1121 PASS lines; W10 29/29, package OK). `build/release/TS2-Multiplayer-0.37.0.zip` sha256 `7944ff82a760bccdafbc9428ffe392a89239ca102bbb119f1c789b9d6c59ad25` (27 files, plugin `e3fb9ed5…`); `.sha256` file and certutil match; all 435 previously released files byte-identical.
### PENDING MANUAL QA
Everything above (TESTING §73).

## W9.3.5 — Critical F8 connection hotfix — **BUILT — AUTOMATED TESTS PASSED — PENDING TWO-PC QA**, 2026-12-10
Plan + phase log: `docs/milestones/W9.3.5_EXECUTION_PLAN.md`. Mod 0.36.6 / protocol 50 (kept: the only wire addition is reject code 15, and a 0.36.5 peer is refused earlier by `ModVersionMismatch`).
- **Root cause (evidence):** the destination 104.28.249.174 is a Cloudflare WARP exit address. This PC has an active `CloudflareWARP` tunnel adapter, and the host and client logs come from one PC (pids 17928 / 18204). The host bound 0.0.0.0:27960 and verified its receive loop, but received 0 connection requests. The client got 0 packets back. An F10 join to the same address failed the same way at 17:23, while earlier F10 joins to residential addresses succeeded. The mod has no IP discovery: the address was typed by Player 2, following F8 text that asked for "deine öffentliche IPv4". This was not an F8 pipeline, join-code or authentication defect.
- **Endpoints** (`src/Shared/Endpoints.cs`): address classes (loopback / LAN / link-local / CGNAT / Cloudflare / public / name); adapter kinds (physical / VPN / virtual LAN / VM). Candidates: 127.0.0.1, then LAN addresses of real adapters (gateway first), then virtual LANs. VPN / VM adapters are excluded (WARP's 172.16.0.2 is never offered). There is no web lookup.
- **F8 host:** the panel shows the listening port, the address choice (candidate buttons + manual field, persisted as `Network.InviteAddress` on "Einladung kopieren") and a VPN warning. The invitation format is `TS2MP <address>:<port> <CODE>`; the code is unchanged and still derives the same HMAC key. Log lines: `HOST_ENDPOINTS`, `HOST_VPN_ACTIVE`, `HOST_INVITE_SUSPECT`.
- **F8 client:** "Einfügen" reads a full invitation (otherwise the code alone, as before). `CONNECT_TARGET` logs the destination class, whether the address is this PC's own, a local port in use and any VPN adapters, plus `CONNECT_TARGET_SUSPECT`. If no reply arrives, `JOIN_DIAGNOSIS` and the menu name the likely cause (Cloudflare/VPN, host on this PC = 127.0.0.1, LAN firewall, internet forwarding, CGNAT), never a code problem. The code is put back into the field after any failure except `AuthFailed`. `JOIN_STAGE` logs connecting -> preparing -> synchronizing -> connected (campaign load); `TRANSPORT_CONNECTED` / `HANDSHAKE_OK` are unchanged.
- **Prologue:** `HostFacts.Prologue` = host region IntroHouse or committed story index 0..2. `HostReadiness` returns "Prolog läuft – nur Host" and the host answers with `RejectCode.HostInPrologue` (15). That code is final for the attempt, with no retry loop; the client explains it and joins work again from story index 3. Before this, the host log showed `HOST_READINESS ready` at story 0 in IntroHouse.
- **External limits (cannot be fixed in the mod):** a VPN on the host (WARP routes the host's replies through the tunnel, so internet joins need it off), router UDP forwarding, Windows firewall, CGNAT / DS-Lite, and NAT loopback when the same PC uses its own public address.
- **Tests:** new suite W935 (11 cases, real LiteNetLib sessions with the host on 0.0.0.0 and clients over 127.0.0.1 and over this PC's LAN address 192.168.178.25, F10 regression, unreachable, wrong code, prologue refusal then join, reconnect). Pins moved to 0.36.6.
### Performance
No per-frame work added. The adapter scan + candidates run once per host start and once per join click: measured 26 ms on the first call and ~5 ms afterwards (.NET Framework on this PC; Mono in game not measured). The exclusive bind probe takes 0.07–0.7 ms per join click. Host readiness adds one int compare plus one registry read per 0.25 s gate refresh. The IMGUI panel classifies the typed address only while the menu is open. Network traffic: none added (one existing reject byte). GC: one small list per scan. Expected FPS impact: none in a loaded world (nothing runs there).
### Release
`.\tools\build.ps1 -Test -Release` on the final tree: ALL 62 SUITES PASSED (1092 PASS lines; W935 11/11, launcher 21/21, developer launcher 18/18, package 17/17, N1 smoke 6/6). `build/release/TS2-Multiplayer-0.36.6.zip` sha256 `f5d12c32204f4e4d8b15f58adfb41aad72094e8392b39e31179420a5ab347843` (27 files, plugin `3129eeb5…`); `.sha256` matches; the 13 older release ZIPs verified against their `.sha256` files.
### PENDING MANUAL QA
Everything above (TESTING §72); internet join between two separate connections NOT TESTED.

## W9.3.4 — Mission completion, shared notifications, knowledge & F8 connection hotfix — **BUILT — AUTOMATED TESTS PASSED — PENDING TWO-PC QA**, 2026-12-10
Plan + phase log: `docs/milestones/W9.3.4_EXECUTION_PLAN.md`. Mod 0.36.5 / protocol 50.
- F8: root cause of the reported join failure = a retransmitted connection request after a `HostNotReady` deferral reused the burned client nonce -> `REPLAY` -> fatal `AuthFailed`. The nonce is now consumed only when the host accepts (replay protection kept, NetAuth 17). Join code: fitted selectable field, "Code kopieren" with clipboard read-back, "Einfügen" + validation on the join tab, panel scaled into small windows; code length / entropy unchanged.
- Mission objects: host census split story locks (host-only) from residence-mission targets (open to Player 2 while shared missions run); no ids hardcoded.
- Mission completion: done book entries keep their completing step id -> Player 2's own final step runs the original completion once (popup, XP); other player's completions show the original popup only (no reward); `missionsCompleted` re-applied; log shows the key after application.
- Notifications: `OriginalNotify` (original side-info cards "new_task" / "new_tip"), Player-2 level-up sound + original popup queue; live only, never replayed on join.
- Knowledge: hint bulbs (Diamond_Marker cache) re-read on tip changes + scene load; shared camera / stash / residence discoveries (`w93d0..7`, `w93dsc`) via the original methods.
- Final review: the host commits the mission book before answering the step proposal - an own unanswered step waits for its answer (no popup without the original, no second original run); pending timeout forces a full re-follow. Reward once verified (host pays once, client mission pay excluded, XP once via the shared ledger, popups grant nothing). Player 2's provisional local level-up (XP taken back the same frame) is no longer presented (sound stopped, popup flag restored); the shared revision presents it once, compared with the last shared level (either arrival order). Camera discovery vs sweep: disjoint original fields; a disabled camera is never re-spotted (OnEnable IL_015b), so its light stays off.
- Tests: new suite W934 (17 cases, Cecil IL facts), NetAuth 17; pins moved to 0.36.5 / 50; W933 05 (done entries now carry one id) and W6A2 06 (join field 64 chars) follow the intended design change. `.\tools\build.ps1 -Test -Release`: ALL 61 SUITES PASSED (1081 PASS lines, launcher 21/21, developer launcher 18/18, package 17/17, N1 smoke 6/6).
### Release
`build/release/TS2-Multiplayer-0.36.5.zip` sha256 `f22f7b544b5e5464085156fade9cea3a594466432b1152216118244f8ad003c8` (27 files, plugin `45ec8084…`); `.sha256` file matches; the 12 older release ZIPs verified byte-identical.

### Performance
Event-driven: discovery postfixes (one string read + hash lookup; residence trigger also one SPrefs read), one FindObjectsOfType per type only on a discovery / tip event and once per scene load (+1 s). Per frame: popup queue check (empty = one int compare), side-info queue (empty = one compare). Network: one proposal per new discovery / accept / step; host commits one bucket (< 1 KB) per change. No per-frame GC. FPS: not measured in game.
### PENDING MANUAL QA
Everything above (TESTING §71).

## W9.3.3 — Shared missions, police cleanup & UI hotfix
 — **BUILT — AUTOMATED TESTS PASSED — PENDING TWO-PC QA**, 2026-12-09
Plan + phase log: `docs/milestones/W9.3.3_EXECUTION_PLAN.md`. Mod 0.36.4 / protocol 49. Includes the death-penalty commit `a4f8f80`.
- Dog Meat: resting thrown meat = shared world item (`ItemOp.Place` / `Consume`, `WorldItemSync.RegisterThrown`, `AI.DogSmellMeat` claim, one winner pickup vs dog); in-flight copies not pickable.
- Residence missions: `MissionSync` + `MissionBook` (`w93mis`, proposals `w93acc` / `w93step`): all 51 original missions, one step count per target, reward once into the shared cash, `missionsCompleted`, story; original stars via `Mission_Item.LoadAll`; P2 mission windows / breakables usable. Listed W6B.3 tasks unchanged.
- Routines / RobTips: `KnowledgeSync` (`w93h0..7`, `w93hab`; `w93t`, `w93tip`); `BuyTip.BuyTipp` = `MoneyPolicy.HostTxn`.
- Police: stale officers of an ended pursuit never enter the taser branch (`StaleUpdatePrefix`) and are retired with the original arrival step (`RetireStale`, dynamic officers only).
- UI: name tag on the rendering camera (drone); minimap arrow from the original NPC item on the synced pose (foot + vehicle), P1 #EC4899 / P2 #FF4C4C; F10 index 0 host-only note.
- Death penalty audit: one original money write in `GotCaught` (hardcore r6); OPEN DECISION: hardcore r6 = original half + shared penalty.
- Tests: new suite W933 (14 cases, original IL via Mono.Cecil); old pins moved to 0.36.4 / 49 (V161, W72 blip, W9 guard rule updated to the new design). `.\tools\build.ps1 -Test -Release`: ALL 60 SUITES PASSED (incl. both launcher suites, package test 17/17).
### Performance
Hooks only at events (step, accept, discovery, purchase, throw rest, dog claim). Per frame: client one registry head compare per system; host 1 Hz mission key poll (51 SPrefs reads) + 2 s tip poll (cached page list); minimap arrow one transform write; name tag GetAllCameras into a reused buffer (no GC); stale-officer Update prefix = one dictionary lookup only while stale officers exist. Network: one record commit per change (`w93mis` ≤ 1000 B, habit bucket ≤ 1000 B, tips ≤ 963 B), 13-17 B proposals. FPS not measured (no in-game run).
### Release
`build/release/TS2-Multiplayer-0.36.4.zip` sha256 `31b8616c58663adc275425c2b0f06e633ccb263b685e92b65f4753146da93fa5` (plugin `8656d354…`); older release ZIPs verified unchanged.
### PENDING MANUAL QA
Everything above (TESTING §70).

## Death penalty on the shared cash — **BUILT — AUTOMATED TESTS PASSED (2 launcher suites blocked by a running game) — PENDING TWO-PC QA**, 2026-12-09
Rule change (user request): the death penalty is 5 % (heart left, one personal heart consumed) / 10 % (0 hearts) of the total shared wealth (host `PlayerScript.moneyAm` + `BankBalance`) and is deducted ONLY from the shared cash; capped at the available cash (never negative), the bank is never written. Replaces the W9 bank-only penalty.
- `src/Shared/Lives.cs`: `LifeRules.CashPenalty` (64-bit wealth, floor), `LifeLedger.Death(slot, id, cash, bank)`, `DeathOutcome` cash before / after + bank + due, journal kind 4, `Replay(mark, cash)`, ledger v2 (v1 still read: old bank entries keep replaying against `TS2MP_BankTxn`, old event ids stay replays).
- `src/Plugin/LifeSync.cs`: host applies the penalty to moneyAm only after the durable write; Busy / pending until the scene's cash is bound; watermark `TS2MP_CashTxn` written with the original "Money" key (own SPrefs.SetInt prefix); unsaved-quit replay once per scene. `Player2Sync.PublishWalletNow` sends the new cash to Player 2 at once.
- Hearts, regeneration, refill, respawn, protocol (48) and mod version (0.36.2) unchanged. Tests: W9Tests 31-35 (new), old W9 / W9.1 / W9.2 penalty tests moved to the new signature. Manual QA: `docs/TESTING.md` §69.
- Performance: event-only (one death); host SPrefs.SetInt prefix = one string compare per SetInt; one forced 16 B wallet publish per death. No per-frame cost added. FPS not measured.

## W9.3.2 — Gameplay synchronization & regression hotfix — **BUILT — AUTOMATED TESTS PASSED — PENDING TWO-PC QA**, 2026-12-09
Mod **0.36.2, protocol 48** (new MsgType 21 ItemMotion, 22 ThrowEvent, 23 CameraSweep). Plan + log audit + phase log: `docs/milestones/W9.3.2_EXECUTION_PLAN.md`. Commits: `70d7182` (1), `142592d` (2), `151288f` (3), `edcc4fd` (4), `befa3ff` (5), `bf2ce4c` (6), `c3eeb2e` (7), integration commit. Manual QA: `docs/TESTING.md` §68. Map: `docs/CODEBASE_MAP.md` §38.

| Area | Root cause (0.36.1 logs / IL) | Status |
|---|---|---|
| Entry during a pursuit | mod check `isPoliceChase` after the grant (original SitCar branch has none) | AUTOMATED TESTS PASSED → PENDING MANUAL QA |
| Shared vehicle wanted | `WantedShare.Update` never called since W9.1 (`3f718f7`) | AUTOMATED TESTS PASSED → PENDING MANUAL QA |
| Stuck loot diamonds | mod `Destroy` without the original `DestroyMarker` (INFERRED trigger: crashed-drone copies) | AUTOMATED TESTS PASSED → PENDING MANUAL QA |
| Drone drops / falling motion | drones excluded from `Shareable`; nothing streamed while falling | AUTOMATED TESTS PASSED → PENDING MANUAL QA |
| Dog Meat throw | not synchronized | IMPLEMENTED BUT UNVERIFIED (dogs per PC: DESIGN COMPROMISE until NPC authority) |
| Camera sweep | each PC ran `SecurityCamera.Update` on its own clock | IMPLEMENTED BUT UNVERIFIED (census-identified cameras only) |
| Jail placement | P2-only, 8 directions, A* snap out of the cell, 3 m ray through the ceiling, 1.2 m clearance | AUTOMATED TESTS PASSED → PENDING MANUAL QA |
| Load timing / death region | `LoadingSince` never reset on world loss (1375.7 s); P2 report sent region 255 | AUTOMATED TESTS PASSED |
| Packaging | test runs packaged into `build\release` (overwrote 0.36.0 once) | AUTOMATED TESTS PASSED (previous 20 release files byte-identical) |

### Performance
- ItemMotion: 39 B payload (≈ 68 B on the wire), ≤ 15/s per falling object, only while the original body moves before its first rest (≤ 8 streams, ≤ 30 s); 0 B at rest. Owner: one `ShouldSend` per streamed item per frame; observer: one buffer sample per followed item per frame. No per-frame allocation (writer reused; one `VehiclePoseBuffer` per followed item).
- ThrowEvent: 31 B reliable per throw / landing sound / gone + ≤ 15 × 39 B/s for the 1-3 s flight; one small object per throw.
- CameraSweep: owner 10 Hz poll, 3 delegate field reads per camera; 10 + 15 B per camera per direction change and per 2 s (6 cameras ≈ 50 B/s); lists reused.
- LootMarkers: postfix per `Pickupable.<Start>` step (scene load) + 1 s audit, one null check per tracked pair (≤ 4096).
- Jail / load / death: event-only.
- FPS: not measured in game (no runtime here).

### Release
`build/release/TS2-Multiplayer-0.36.2.zip` — 1,224,291 bytes, 27 files, SHA-256 `1fa792db019fb76d9f423bd6e99a2d51e213988ac0752acc1472984110ebf110` (`.zip.sha256` beside it), plugin `TS2MP.Plugin.dll` SHA-256 `122eb170c9b097ad5806142bbad63425882973afc6e61abff2bff6850f36bba1`. Built by `tools\build.ps1 -Test -Release` after ALL 59 SUITES PASSED (W932 21/21, package-test 17/17). The 20 earlier release files in `build\release` were verified byte-identical before / after.

### PENDING MANUAL QA
Everything in §68 (and §66 / §67 still open). Nonzero bank death penalty still unverified (the 0.36.1 run used bank 0).

## W9.3.1 — Critical client crash fix & complete developer menu — **BUILT — AUTOMATED TESTS PASSED — CRASH FIX PENDING TWO-PC VERIFICATION**, 2026-12-08
Mod **0.36.1, protocol 47** (wire: optional 10 B Welcome trailer for a test host only; older readers ignore it). Plan + crash evidence + phase log: `docs/milestones/W9.3.1_EXECUTION_PLAN.md`. Commits: `09d15bb` (phases 1–3), `4b5caee` (phase 4), `282fbc6` (phase 5), docs / release commit. Manual QA: `docs/TESTING.md` §67. Map: `docs/CODEBASE_MAP.md` §37.

| Area | Status |
|---|---|
| Crash root cause | **NOT ESTABLISHED** (native Unity worker-thread crash inside the original async load, no dump, no event-log entry; hypotheses H1–H4 in the plan) |
| Load gate (subsystems paused while loading; W9.3 mesh / audio only in the ready world; no `UpdateMeshFilter`) | IMPLEMENTED BUT UNVERIFIED — corrected defects: mod-initiated `ImpactDeformable` init + clean uploads before the world was ready |
| Lifecycle markers + `lifecycle.log` + `[Diagnostics]` switches | AUTOMATED TESTS PASSED |
| Developer test options (host-decided, Welcome trailer, seed once, Player 2 grants nothing) | AUTOMATED TESTS PASSED → PENDING MANUAL QA |
| Story start paths 0–80 (intro, staged, item seeds, free mode separate) | AUTOMATED TESTS PASSED → PENDING MANUAL QA (item seeds / staged starts inferred from asset data) |
| Log strings (shared progression wording) | done |

### Performance
- Per frame: `LoadGate.Tick` = one time compare (≤ 4 Hz: two reflection getters while SceneLoaded / Ready), `Suspended` / `Ready` = field reads; no allocation. While loading the mod does LESS than before (gameplay Update / FixedUpdate / LateUpdate / HUD skipped).
- Markers: one log line + ≤ 48-line file write per stage change (≈ 10 per load), never per frame.
- Network: +10 B once per test-host Welcome; nothing per frame. Damage: a clean car no longer uploads its mesh on bind (fewer uploads than 0.36.0).
- FPS: not measured in game (no runtime here).

### Release
`build/release/TS2-Multiplayer-0.36.1.zip` — 1,209,495 bytes, SHA-256 `e06f30957b29fa9428acc93fdd2b378918061230f9fe9a7ed12ba362361ddacf`, plugin `TS2MP.Plugin.dll` SHA-256 `a9f6db6d56d501fe298aee1e238cf36367cdffafbf33b3a411201e6bd145cb86`. Incident: the phase 1–5 `-Test` runs (which imply `-Package`) rebuilt the 0.36.0 ZIP from in-progress code; 0.36.0 was rebuilt from its own commit `1e42c58` (new SHA-256 `d2950587abfb336ca8ea1b024124c6d61075efc8fdf6afafaea6d135cb8c1237`, same size 1,201,021 B; the original `96700358…1c64fa` file no longer exists), the overwritten file is kept in `build/release/_superseded-0.36.0-rebuilt-from-w931-worktree/`.

### PENDING MANUAL QA
Everything in §67 (and §66 still open). The crash is corrected only if Player 2 loads the host world on two PCs without crashing.

## W9.3 — Complete vehicle state synchronization (original systems first) — **BUILT — AUTOMATED TESTS PASSED — READY FOR TWO-PC QA**, 2026-12-08
Mod **0.36.0, protocol 47** (both PCs must run 0.36.0). Plan + audit + phase log: `docs/milestones/W9.3_EXECUTION_PLAN.md`. Commits: `f8f5c41` (phases 1–2 audio / lights / one-shots), `c32aed5` (phase 3 damage), `7c16b4e` (phase 4 lifecycle), docs / release commit. Manual QA: `docs/TESTING.md` §66 (30 W9.3 rows A/B + 7 W9.1 / W9.2 regression rows). Map: `docs/CODEBASE_MAP.md` §36.

| Phase | Content | Status |
|---|---|---|
| 0 | Audit (scene assets + IL): ImpactDeformable is the real damage, **EVP.VehicleDamage exists on no car** (W9 damage sync never ran), no in-place repair in the original, EVP audio role mapping per car, headlights only | done |
| 1 | Snapshot audio block (8 original EVP sources: playing / pitch / volume) + LightsOn; revving while parked is sent; observer plays the same original sources; headlights via the original SetActive + emission | AUTOMATED TESTS PASSED → READY FOR TWO-PC QA |
| 2 | Original one-shots as events: engine on (`!startingcar`) / off, handbrake, crash effect (`ImpactParticle`), EVP `PlayOneTime` clips; dedup window + expiry + limiter | AUTOMATED TESTS PASSED → READY FOR TWO-PC QA |
| 3 | Damage = complete ImpactDeformable sparse vertex state, host book, generation only on a genuine travel reset (Examples A–D), observer collisions never deform, not persisted, no charges | AUTOMATED TESTS PASSED → READY FOR TWO-PC QA |
| 4 | Lifecycle / bidirectional audit; fix: stale engine edge after a handoff | AUTOMATED TESTS PASSED |
| 5 | Integration: docs, versions, release | done |

**Status per subsystem:** audio mirror, one-shots, lights, deformation = IMPLEMENTED BUT UNVERIFIED (PENDING MANUAL QA). Not synchronized because the original has no such state: brake / reverse / indicator / hazard lights, in-place repair. DESIGN COMPROMISE (necessary): the observer's dashboard RPM gauge (driven by the paused EVP audio's simulated RPM) is not mirrored; a dent made in the first ~0.25 s after arriving with a car, before the host's new generation, can be dropped (the host then resends its state). Alarm sound / flashing of player cars not mirrored (no evidence it triggers on player cars).

### Performance (offline: sizes measured with the real codecs, CPU with .NET Framework on this PC — no in-game Mono / FPS measurement)
- Stream: 39 B without sound (parked, engine off), **58 B** Shadowhawk / **61 B** Ranger while driving (6 / 7 sources), max 64 B; 20 Hz cap → ≤ 1.28 KB/s payload per driven car (was 0.78 KB/s); parked + engine running: sends only on an audible change (pitch ≥ 0.01, volume ≥ 1.2 %) or the 2 s heartbeat.
- Events: 21 B each, ≤ 10 per car per second (typ. a few per minute).
- Damage: per deformation ≤ 4 Hz Delta, ~7.3 B per changed vertex + 24 B header; Full state (reconnect / region entry) e.g. 500 dented vertices = 3.6 KB in 5 messages, once. Holder diff 0.14 ms (20 000 vertices, first diff) – 0.71 ms (unchanged re-diff) offline, only after an original deformation; observer upload = one original `ImmediateApplyChanges` per frame with new data.
- Per frame: `ObservedAudioFrame` loops ≤ 2 observed cars × 8 sources (no allocation); `CarController.Update` postfix = one reference compare loop over ≤ 3 cars; holder `ReadAudio` 8 `isPlaying` reads per held car. GC: no per-frame allocation added (events / deltas allocate only when sent). FPS impact expected negligible; PENDING real measurement (TESTING §66 row 29).

### Release
`build/release/TS2-Multiplayer-0.36.0.zip` — 1,201,021 bytes, SHA-256 `9670035823b4458ee2d5d83b833463fd32c441c26081be0dfb7da0e87e1c64fa`, plugin `TS2MP.Plugin.dll` SHA-256 `7c9133cf90005880ff1f82f5f023155d7e020178c1cba3e73c678051fcefa4b4`, manifest + versions verified by the package test (`versions pinned: manifest 0.36.0 / protocol 47`). `tools/build.ps1 -Test`: **ALL 57 SUITES PASSED** (new W93 18); warnings pre-existing CS0649 `Player2Sync.ClientHold`, CS0414 `Launcher._yes`. Not installed into the game folder. Note: the baseline `-Test` run of this milestone regenerated `TS2-Multiplayer-0.35.0.zip` from the unchanged commit `19d7f6d` (new SHA-256 `78e78dc0…5a6c4e`, content = 0.35.0 plugin); the originally published 0.35.0 hash `46c2a8c1…854d74` is no longer reproducible from disk.

### PENDING MANUAL QA
Everything in §66; nothing above is gameplay-verified on two PCs. Deferred (not W9.3 failures): police / pedestrian / resident / jail-guard AI synchronization.

## W9.2 — Core gameplay finalization — **BUILT — AUTOMATED TESTS PASSED — READY FOR TWO-PC QA**, 2026-12-08
Mod **0.35.0, protocol 46** (both PCs must run 0.35.0). Plan + phase log: `docs/milestones/W9.2_EXECUTION_PLAN.md`. Commits: `6f23438` (phase 1 progression), `2972acf` (phases 2–7), docs/version/release commit. Manual QA: `docs/TESTING.md` §65 (31 rows). Map: `docs/CODEBASE_MAP.md` §35.

| Phase | Content | Status |
|---|---|---|
| 1 | ONE shared progression (XP / level / normal + special + extra points / skills / upgrades): host-canonical `w9prog`, P2 skill purchases = host transaction `w9skill` with the original gates, P2 pre-migration backup | AUTOMATED TESTS PASSED → READY FOR TWO-PC QA |
| 2 | Cash + bank: already one shared balance (W4.1B / W9); W9.1 "cash per player" was a documentation error; unique purchases charged once | audit, AUTOMATED TESTS PASSED |
| 3 | Hearts / regeneration bar (3 px + edge) / cooldown survives death / refill / respawn cleanup / Continue | AUTOMATED TESTS PASSED → READY FOR TWO-PC QA |
| 4 | Drone: driver (original rule) + passenger (mod) refused with `cant_launch_drone_location`; crash → one shared item | audit, AUTOMATED TESTS PASSED |
| 5 | Vehicles: observer engine audio both ways | AUTOMATED TESTS PASSED; **INCOMPLETE**: tyre / skid / impact sounds not on the observer; damage component state needs the runtime log |
| 6 | Jail: arrest keeps a teammate's escape while they are inside the cell; P2 hardcore confiscation in the host record (v4) | AUTOMATED TESTS PASSED → READY FOR TWO-PC QA |
| 7 | Shared vehicle wanted level: committed seat + fresh snapshot, never lowered, no stale restore | audit, AUTOMATED TESTS PASSED |
| 8 | Persistence / reconnect / regression | audit, AUTOMATED TESTS PASSED |
| 9 | Version, docs, workflow rule (AGENTS / CLAUDE), release | done |

### Performance (offline analysis — no in-game FPS measurement)
Host `PersonalSaveSync.HostFrame` 2 Hz capture + `SameShared` compare (no commit without change; ~70 B commit per change). P2 `ClientFrame` 2 Hz registry read + compare. `ProgressionSync`: event-driven (skill clicks only); `RefreshPage` only on a progression change. Jail rule: once per Jail arrival. P2 confiscation: once per arrest (30 SPrefs reads), +1..121 B in the existing report only when non-empty. No new per-frame work. FPS impact expected negligible; PENDING real measurement.

### Release
`build/release/TS2-Multiplayer-0.35.0.zip` — 1,192,626 bytes, SHA-256 `46c2a8c1b96c176d9a022ce24100f28298dab3a3f9e61ed5d9138d3732854d74`, plugin `TS2MP.Plugin.dll` SHA-256 `3badf9d5327f9d25f245439a754bd9640e8851762b5fe6b4ede13efcc8c1eee5`, manifest verified (package test). `tools/build.ps1 -Test`: ALL 56 SUITES PASSED (W92 23); warnings pre-existing CS0649 `Player2Sync.ClientHold`, CS0414 `Launcher._yes`. Not installed into the game folder.

### PENDING MANUAL QA
Everything in §65; nothing above is gameplay-verified on two PCs. Deferred (not W9.2 failures): police / pedestrian / resident / jail-guard AI synchronization.

## W9.1 — Critical gameplay and synchronization repair — **BUILT — PARTIAL — READY FOR MANUAL TWO-PC QA**, 2026-12-08
Mod **0.34.1, protocol 45** (both PCs must run 0.34.1). Commits: `dd2192e` (WP2/8/9/10), `151ed47` (WP3/17a), `63ed796` (WP6/7), `bd404b0` (WP5), `0d8c630` (WP14), `ce7ff9d` (WP1), `3f718f7` (WP13 + WP11 partial), docs/release commit. Manual QA: `docs/TESTING.md` §64. Map: `docs/CODEBASE_MAP.md` §34. Source logs: host `C:\Users\wake\Downloads\LogOutput.log`, client `D:\Thief Simulator 2\BepInEx\LogOutput.log`.

| WP | Content | Status |
|---|---|---|
| 1 | Heart HUD above the minimap, never over the wanted stars (`HeartHudRules.Place`), 40×36 supersampled hearts, game font | IMPLEMENTED BUT UNVERIFIED (no screenshot) |
| 2 | Death penalty: bank was 0 in the test save (5 % of 0); economy QA scenario `DevTestMoneyTopUp` documented | VERIFIED CORRECT (log evidence) |
| 3 | Shared cooperative XP: each original XP grant is reported once and granted to both players (host-owned for P2) | IMPLEMENTED BUT UNVERIFIED |
| 4 / 15 | Bank / cash policy and save audit: unchanged from W9 (host bank, cash per player) | audit only |
| 5 | Observer engine audio: `vehicleAudioObj` stayed inactive on the PC that never started the car (CarController.Start IL_0145..0150) → activated by `VehicleSync.ActivateAudioObj`; damage: `minVelocity` filter + diagnostics | IMPLEMENTED BUT UNVERIFIED; VehicleDamage enabled state on the cars unverified until runtime |
| 6 / 7 | Drone: passenger launch refused with the original warning `cant_launch_drone_location`; crashed drone is one shared world item (`RegisterLostDrone`) | IMPLEMENTED BUT UNVERIFIED |
| 8 / 9 / 10 | Stale-officer guard, instant pepper spray / gas cleanup on respawn, "Continue" label on the first death | IMPLEMENTED BUT UNVERIFIED |
| 11 | Resident reaction bridge: original `AI.HeardSoundAction` replayed on the same census resident (`w9hear` / `w9hearLog`) | **PARTIAL** — no NPC position / animation / perception authority; the remote avatar is not seen by residents |
| 12 | Shared police | **INCOMPLETE** — police still per PC |
| 13 | Shared vehicle wanted level (`WantedShare`, stars in life byte bits 5-6): driver + passenger of the same car inherit the higher level (never lowered) via the original `Police_Manager` calls | IMPLEMENTED BUT UNVERIFIED; new user-approved mechanic; each PC spawns its own police |
| 14 | Shared player jail cell (door + lock), arrest re-imprisons (`WorldObjectSync.Reimprison`), P2 placed beside the cell spawn | IMPLEMENTED BUT UNVERIFIED; P2 hardcore confiscation across a rejoin **INCOMPLETE** |
| 16 | Tests: `tests/W91Tests.cs` 20 cases | VERIFIED CORRECT (offline: 55 suites) |
| 17 | Docs / version / release `TS2-Multiplayer-0.34.1.zip` | done |

### Performance (offline analysis — no in-game FPS measurement)
New hot paths: `WantedShare` 4 Hz poll (no allocation, original calls ≤ 1 per 2 s); `NpcHearSync` one dictionary lookup per original reaction + 0.2 s registry read; `VehicleSync.EngineAudioFrame` one `activeInHierarchy` check per observed car; `HeartHud` placement per Repaint (cached textures). Traffic: stars ride in the existing 20 Hz snapshot (0 extra bytes); ≤ ~430 B reliable log commit per resident reaction (window 16, 1.5 s rate limit per resident). FPS impact expected negligible; PENDING real measurement.

### Release
`build/release/TS2-Multiplayer-0.34.1.zip` — 1,185,349 bytes, SHA-256 `0c9f2e09e988acf49ac7e0472a7820168423718e3b0dfe9cdc3ec99d9c8e0419`, plugin SHA-256 `974d0bc3c047e7de3ef89cc97d8f071d4fbbe9b4626fbd1f5f4f3354b2294dc0`, 27 entries (manifest verified, reproducible). `tools/build.ps1 -Test`: ALL 55 SUITES PASSED (W91 20, W9 30); warnings: pre-existing CS0649 `Player2Sync.ClientHold`, CS0414 `Launcher._yes`. Not installed into the game folder.

### PENDING MANUAL QA
Everything in §64; nothing above is gameplay-verified on two PCs.

## W9 — Major multiplayer overhaul (consolidated, WP0–WP19) — **BUILT — PARTIAL — READY FOR MANUAL TWO-PC QA**, 2026-12-07
Mod **0.34.0, protocol 44** (both PCs must run 0.34.0). Commits: `9f10a42` (WP0–8), `dcb47ba` (WP11.2/12/13.2/14.2), docs/release commit. Manual QA: `docs/TESTING.md` §63. Map: `docs/CODEBASE_MAP.md` §33.

### Status per package
| WP | Content | Status |
|---|---|---|
| 0 | Baseline 0.33.1 / 53 suites green, working features recorded | VERIFIED CORRECT (offline) |
| 1 | Death rollback removed (`DeathSync` BeginRollback/PollRollback gone, "Continue" = in-place respawn, `PersonalRollback.RollbackFor` false) | IMPLEMENTED BUT UNVERIFIED |
| 2 | Persistent progression: host `progress-p1-<profile>.dat` + watermark `TS2MP_ProgRev`; P2 XP host-owned, older reports refused; dev config `DevTestMoneyTopUp` / `DevTestSkillUnlock` | IMPLEMENTED BUT UNVERIFIED |
| 3 | Shared bank: host-authoritative `BankBalance`, Darkbank deposit/withdraw of P2 as nonce'd host transaction (`w9bankOp`), journal + `TS2MP_BankTxn` replay | IMPLEMENTED BUT UNVERIFIED |
| 4 | Two hearts per player, death costs −5 % (heart left) / −10 % (no heart) of the shared bank exactly once per event id (`lives-<profile>.dat`, 32-event window) | IMPLEMENTED BUT UNVERIFIED |
| 5 | Regeneration: 1 heart / 20 min of eligible real play (≤ 2 s per tick, P2 only while connected + fresh), full refill when going home from the hideout path (`HomeRules.Legit`) | IMPLEMENTED BUT UNVERIFIED |
| 6 | Heart HUD beside the original minimap (IMGUI, AGENTS rule 4 exception: hearts, "-5%"/"-10%", optional mm:ss) | IMPLEMENTED BUT UNVERIFIED |
| 7 | Respawn status cleanup (pepper spray / gas / cough / run lock), death screen "Continue" / "Hideout" | IMPLEMENTED BUT UNVERIFIED; drunk state deliberately kept (self-applied, saved) |
| 8 | Police return after respawn: `PursuitGuard` refuses StartPoliceChase from AIs that were engaged at the death for 180 s, marks escaping callers `calledCops` | IMPLEMENTED BUT UNVERIFIED |
| 9 | Region-authoritative NPC architecture (owner simulates, observer presents) | **INCOMPLETE** — only the cat (WP12) uses the owner/observer pattern; civilians / guards are still simulated per PC |
| 10 | Shared police | **INCOMPLETE / BLOCKED** — police stays per PC (WP8 guard only); needs perception adapters (AI.sees_player, PolicemanAI targeting the remote avatar) that were not audited in this milestone |
| 11 | Jail | WP11.2 shared jail objects with the personal cell / associate doors kept local: IMPLEMENTED BUT UNVERIFIED. 11.3–11.5 (guards, escape, confiscation): **INCOMPLETE** |
| 12 | One hideout cat: original CatAI on the owner (host in hideout, else P2), 16 B block in the 20 Hz snapshot, observer presentation + original meow clips | IMPLEMENTED BUT UNVERIFIED |
| 13 | 13.1 Ranger rear hatch: no defect evidence in code/logs (hatch bound as door 2, no `vdoor` refusals) — unchanged, needs a reproduction. 13.2 damage: original EVP impact replay — IMPLEMENTED BUT UNVERIFIED (non-persistent like the original). 13.3 observer audio beyond the engine: **INCOMPLETE**. 13.4 recovery: unchanged | partial |
| 14 | Drone: only a death returns the lost drone, a voluntary scene change loses it like the original — IMPLEMENTED BUT UNVERIFIED; heavy cargo / name tags unchanged | partial |
| 15 | Next five story objectives (index 23–27: story19 learn Lockpicking L2 + buy 3 lockpicks, story20 test lockpick at hideout, story21 buy RobTips info 116, story22 get caught → jail, story23 break out associate) | **INCOMPLETE / BLOCKED** — `StorySync` knows only ReadNote / BlackbaySale triggers; every objective needs its own IL audit of the original condition (not done; nothing faked) |
| 16 | Network / persistence / performance | see below |
| 17 | Tests: `tests/W9Tests.cs` 30 cases; updated W7 / W72 / Wallet / Interaction / V161 pins | VERIFIED CORRECT (offline: 54 suites) |
| 18 | Two-PC checklist | `docs/TESTING.md` §63 |
| 19 | Docs / version / release `TS2-Multiplayer-0.34.0.zip` | done |

### Root causes / decisions
- Death rollback (W7.2) restored checkpoints and lost progress → product decision W9: no rollback; penalty only bank % + heart.
- Quit without save lost XP → host progression record with save watermark; P2 XP host-owned.
- Two wallets / bank on P2 drifted → bank only on the host, P2 Darkbank as host transaction (old expectation "Refuse" in `WalletTests` changed to "HostTxn").
- Police chased again after respawn: AI.Update escape arrival (IL_3173..IL_31e5) calls the police if the AI had escaped and not yet `calledCops` → guard + mark.
- Respawn kept pepper spray / gas (expiry IL_1023..IL_10b4, IL_18ab..IL_198e run only while alive) → explicit cleanup.
- Observer cars kept their own (empty) deformation; EVP damage has no persistence (no game code calls Restore*) → impact replay instead of mesh transfer.

### Network / persistence / performance (offline analysis — no in-game FPS measurement)
- Hot paths added: `LifeSync` per-frame life bits + 1 s regen tick (host), 0.5 s bank mirror (client); `HeartHud` IMGUI Repaint only while visible (cached textures, no per-frame allocation besides label strings on change); `CatSync` +16 B per 20 Hz snapshot only while owning the cat in the hideout, observer lerp per frame; `DamageSync` 4 Hz poll over ≤ 2 cars, one ≤ ~772 B log commit per impact (window 32); `PursuitGuard` 1 s poll over marked AIs only; `WorldCensus` jail exclusion once per scene.
- Reliable traffic: death report 1×/death (resend same id until result), bank op per Darkbank click, life/bank commits on change. No new unreliable stream besides the cat block.
- Persistence: `lives-<HostProfile>.dat` (+ `.bak`, corrupt copy kept), `progress-p1-<profile>.dat`, atomic `FleetStore.WriteAtomic`; save watermarks `TS2MP_BankTxn`, `TS2MP_ProgRev`; genuine campaign saves never touched by tests.
- FPS impact: expected negligible; PENDING real measurement (F11 overlay / log `*_STATS`).

### Release
`build/release/TS2-Multiplayer-0.34.0.zip` — 1,164,148 bytes, SHA-256 `5afd6e781fd27fffbdeba6ae36c535635b5fa350a922473ca92eea262668d794`, `TS2MP.Plugin.dll` FileVersion 0.34.0.0, 27 entries (manifest verified, reproducible). `tools/build.ps1 -Test`: ALL 54 SUITES PASSED (W9 30 cases); warnings: pre-existing CS0649 `Player2Sync.ClientHold`, CS0414 `Launcher._yes`. Not installed into the game folder.

### PENDING MANUAL QA
Everything in §63; nothing above is gameplay-verified.

## W7.2.1 — Hotfix: multiplayer join failure diagnostics — **BUILT — PENDING TWO-PC QA**, 2026-12-06
Mod **0.33.1, protocol 43 unchanged** (no wire change; the mod-version check still requires 0.33.1 on both PCs). Manual QA: `docs/TESTING.md` §62.

### Evidence (client PC logs, `%LOCALAPPDATA%\TS2MP\logs`)
- 0.33.0 client (19:14:29 and 19:15:47, F10 developer join → 89.245.251.113:27960): 5 × `ConnectionFailed` ~3 s each (LiteNetLib `MaxConnectAttempts` 5 × 500 ms), 3 s retry delay, menu timeout after 30 s. `ConnectionFailed` = **no UDP packet at all came back** – a listening host answers even a refusal (`ConnectionRejected` / `RemoteConnectionClose` with a code: HostNotReady, AuthFailed, version mismatch).
- Same client with **0.32.1** on the same day: 16:18:56 identical 5 × `ConnectionFailed` + timeout, 16:22:36 joined in 0.1 s (host now running). 16:05: the host left, `ConnectionFailed` until the user stopped. The pattern is the normal "host not reachable at this moment" path, not new in 0.33.0.
- W7.2 (`e3d88a9..89a2404`) changed **no** network file: `SessionNode`, `MultiplayerLifecycle`, `JoinAuth`, `MultiplayerMenu(.Dev)`, `Launcher`, `lib/LiteNetLib.dll` untouched; `Plugin.cs` only adds systems after `AttachSession` and their Update calls after `_node.Tick()`; `Protocol.cs` only the version pins.
- Root cause therefore **not determinable from the client log alone**: the host was not reachable on UDP 27960 at those times (not started / not yet hosting, start failed, other port, firewall, router forwarding or address). The host log of that evening was not supplied; 0.33.0 also did not log whether connection requests reached the host. **Missing evidence:** the host's `plugin.log` – now with the diagnostics below.

### Changes
- `SessionNode`: host `HOST_START_REQUESTED`, `HOST_SOCKET_BOUND` (actual `LocalPort` must equal the requested port), `HOST_LISTEN_FAILED` (with the socket error from a plain bind probe, e.g. `AddressAlreadyInUse`), loopback **receive probe** (16 random bytes via `SendUnconnectedMessage` to its own port; `UnconnectedMessagesEnabled` only until it returns or 3 s pass, any other unconnected packet ignored) → `HOST_RECEIVE_LOOP_STARTED` + `HOST_LISTENING`; `HOST_CONNECT_REQUEST #n from …` (first 20, then every 100th), `HOST_LISTEN_STATUS` once per minute while waiting (`connectionRequests`, last source), `HOST_SESSION_STOPPED … socketReleased` (bind probe after `Stop`). Client: `ConnectFailure` classification (`NoResponse`, `DnsFailed`, `SocketFailed`, `Rejected`, `HandshakeTimeout`, `HostNotAuthenticated`, `ConnectionLost`), `CONNECT_NO_RESPONSE`, `TRANSPORT_CONNECTED`, `CONNECT_REJECTED … <meaning> [this PC: protocol / mod / game]`.
- `MultiplayerLifecycle`: `ClientTick` overload with the failure; `TimeoutText` ("Host antwortet nicht – kein einziges Paket kam zurück …" only for NoResponse; the neutral old text when the cause is unknown); `Explain` names this PC's version on Protocol / ModVersion mismatch, HostNotReady = "Host bereitet die Sitzung noch vor".
- `MultiplayerMenu`: passes `LastFailure`; `JOIN_GAVE_UP` summary line. Security unchanged (auth, replay cache, limiter, readiness gate, version checks).
- Tests: `tests/W721Tests.cs` (18 cases, real UDP incl. port 27960, one-way relay, host stall), `tests/n1-smoke.ps1` + diagnostics checks and a client process started before the host process. Version pins 0.33.1.


### Five-case diagnosis + timing investigation (added before commit)
- Socket-level counters (LiteNetLib `Statistics.PacketsReceived/Sent`, counted on the receive thread for every datagram, verified offline: 4 datagrams counted with no `PollEvents`) separate "arrives at the socket" from "handled by the main thread". Decision table: `docs/TESTING.md` §62. `HOST_LISTEN_STATUS … => NOTHING_ARRIVES / PACKETS_ARRIVE_BUT_NO_VALID_REQUEST / REQUESTS_ARRIVE / PLAYER2_JOINED / LOCAL_RECEIVE_NOT_PROVEN`.
- `HOST_POLL_STALL` (main-thread gap > 2000 ms while the socket is bound) + `HOST_CONNECT_REQUEST … delivered late`: LiteNetLib delivers connection requests only in `PollEvents`; a client attempt gives up after ~3 s (5 × 500 ms). Client `CONNECT_NO_RESPONSE … socketPacketsIn=N` per attempt.
- **Timing result (offline, W721 test 17):** a 3.9 s host stall reproduces the reported client symptom exactly (`ConnectionFailed`, no packet) for the attempt inside the stall; the next attempt joins. It is an existing property of the design since N1 (not new in 0.33.0), and it explains isolated failures during a host scene load / hitch – it **cannot** by itself explain 5 consecutive failures over 30 s (that needs the host not answering for the whole 30 s). One-way loss (W721 test 16, relay that drops host → client) gives the same client picture with `HOST_CONNECT_REQUEST` + `AUTH_TIMEOUT` on the host. Which case happened on 2026-12-06 19:14 / 19:15 needs the host log of a new attempt with 0.33.1.
- 0.32.1 history in the same client logs: 16:05:25 host closed the session (`RemoteConnectionClose`), then `ConnectionFailed` until stopped; 16:18:56 30 s of `ConnectionFailed`; 16:22:36 joined in 0.1 s; later rejoins at 16:34 / 16:36 immediately. Consistent with "no listening host at those moments" (a host returning to the main menu ends its session by design), not with a 0.33.0 regression – but not provable without the host logs.
### Performance
Host: per frame one clock read + two counter reads in `Tick` and two comparisons in `HostListenTick`, one log line per minute while waiting, one line per main-thread stall > 2 s (first 20, then every 100th), one 16-byte loopback packet per session start, one bind syscall at start failure / stop. Client: none per frame. No GC per frame, no network traffic added beyond the probe. FPS impact: none expected (not measured in game).

### Pending manual QA
`docs/TESTING.md` §62 on two PCs (host log lines are the deciding evidence). External connectivity is **not** proven by the offline tests.

## W7.2 / W8 — Personal save rollback, session pause menu, respawn regressions, drone / vehicle / labels / cat — **BUILT — READY FOR MANUAL TWO-PC QA**, 2026-12-06
Mod **0.33.0, protocol 43** (new keys `pcp`, `p2xpRep`, `p2xp`; both PCs need 0.33.0). Player-2 book file **p2inv v6** (v1-v5 migrate on write). Manual QA: `docs/TESTING.md` §61. User decisions (2026-12-06): rollback money = **undo own net change**; **Player-2 XP persistent** (host book).

### Root causes from the 0.32.1 two-PC logs (evidence)
- Permanent wanted star / taser loop: a tasered cop keeps `PolicemanAI.shot = true` (frozen); `SendBackToCar` / `AllBoolsFalse` never clear it, so it never returns to its car and `Police_Manager.current_stars` never reaches 0 (`CopCar.DriveAway` -> `One_Police_Less`). A dismissed car's late `DriveAway` also decremented a NEW chase.
- Log spam: the original calls `GotCaught` every frame while a bleeding / tazed player stays down (one line per frame in 0.32.1).
- Jail: `GotCaught(6)` inside the jail found no in-place position (no checkpoints / leave points there).
- Tiny TV in the Ranger: the cargo copy was parented with `SetParent(_root, false)` and inherited the car root's scale.
- Crashed drone (story14 / index 18): `ActivateDrone` IL_0589..IL_05e5 instantiates `drop_object` at runtime; Player 2's pickup was refused by the v0.16.1 "runtime object" rule.

### Work packages (status)
| Part | Result | Evidence | Remaining |
|---|---|---|---|
| 1 personal checkpoint + rollback, death menu (Load Save / Home / Go to Jail) | IMPLEMENTED BUT UNVERIFIED | W72 03-19, 23; W6C1, W7 glue updated | §61 1-10 |
| 2 pause menu (no save in a session, "Zurück zum Hauptmenü") | IMPLEMENTED BUT UNVERIFIED | W72 18, 20; Interaction 15 (`cant_save_now` original key) | §61 11-13 |
| 3 respawn regressions (stars, taser, camera / free look, car entry) | IMPLEMENTED BUT UNVERIFIED; exact free-look trigger not proven (flags repaired twice: restore + 1.5 s sanity) | W72 21, W7 10/16 | §61 14-17 |
| 4 heavy object scale | IMPLEMENTED BUT UNVERIFIED | W72 01, 22 | §61 18 |
| 5 drone crash recovery | IMPLEMENTED BUT UNVERIFIED (Player 2); host unchanged (already worked) | W72 25-26 | §61 19-20 |
| 6 vehicles | doors / hatch: existing H3 (unchanged); **observer engine audio IMPLEMENTED BUT UNVERIFIED**; damage sync **NOT IMPLEMENTED** (blocker below); state after death: seat released by the original exit (W7), car keeps its holder record | W72 27 | §61 21-22 |
| 7 name tags + minimap blip | IMPLEMENTED BUT UNVERIFIED (`[UI] ShowPlayerNames`, `ShowPlayerBlip`) | W72 27 | §61 23-24 |
| 8 hideout cat | duplicate-XP fix IMPLEMENTED BUT UNVERIFIED (own `catty1` travels with the personal XP); position sync NOT IMPLEMENTED | W72 28 | §61 25 |
| 9 NPC sync | AUDIT ONLY - BLOCKED (below) | - | separate milestone |
| 10 police sync | AUDIT ONLY - BLOCKED (below); per-PC police unchanged, stale-pursuit repair only | - | separate milestone |
| 11 shared jail | per-player original jail (both choosing it end in the same original jail scene); hardcore limitation unchanged | W6C1, W7 09 | §61 9 |

### Design notes
- Checkpoint = allowlist only (backpack counts, baton / crowbar, own-money mark, XP / skills, own cat week). Never world, story, heavy objects, cargo, parcels, boxes, storage, vehicles, position. Events: successful original save (`SaveGame.SaveGameNewSystem` postfix: hideout sleep, travel / hideout departure, original jail / hideout transitions) + a session-start checkpoint when none exists. P1: `personal-p1-<profile>.dat` (atomic, FNV checksum, corrupt -> `.corrupt-<time>`, never applied). P2: in the host book (v6), so it survives disconnect / restart / host scene changes.
- Rollback = one transaction: target = checkpoint count + net units moved to / from SHARED places since (storage, locker, world drops / pickups, world loot) -> nothing shared is duplicated or destroyed; money = undo of the own net change (P1 mark = balance - P2 wallet; world money taken since is kept); exactly once per nonce (P2, 32-entry window persisted). A refused rollback (no / corrupt checkpoint) changes nothing and the respawn continues (logged). An unanswered P2 request (10 s) re-opens the caught screen.
- Known limitation: world money picked up by Player 1 since its checkpoint is undone by a Player-1 rollback (no separate P1 world-money counter); Player 2's is kept (`SharedMoney`).
- Death menu: the original police button set for every reason except the bank heist (original never offers jail there); labels from the game's own keys `load_save` / `hideout`; original fonts / layout; `GameManager.LoadCheckpoint` never called; hardcore keeps its hidden Load button.
- Pause menu (session only): `Inventory.QuitGame / QuitGameDesktop(save)` forced to `false`, manual quicksave (`Quicksave(true)`: key, `SaveOnTheRun`) refused with the original `cant_save_now` warning, `SaveToProfile` refused, save tab hidden, quit dialog relabelled "Zurück zum Hauptmenü" + the requested confirmation text. The original autosave (`Quicksave(false)`) stays (a checkpoint event). Single-player untouched. No asymmetric P1 / P2 save rule was added.

### Blockers (evidence, not faked)
- **Vehicle damage:** damage lives in `EVP.VehicleDamage` (mesh / collider / node deformation) + `Car.CarDamage` / `GameManager.UpdateCarDamageValue`; replicating deformed meshes needs a vertex-level or impact-replay protocol (a new message family, bandwidth budget, host arbitration of repairs). Out of a bounded fix; observers never charge damage (`CarController.OnCollisionEnter` returns unless the local player sits inside).
- **NPC / police sync:** NPCs and police are simulated independently on each PC (RichAI / PolicemanAI / CopCar, local perception). Host-authoritative NPC state needs stable NPC identity per region scene (census has none for spawned NPCs / police), an ownership + interest model and a replica mode that disables the local AI without breaking original scripts - a milestone of its own (roadmap W8a/b, W9). Not started to avoid fake replicas.
- **Cat position:** `CatAI` walks with RichAI on each PC; a replica mode needs the same AI-off bridge as NPCs.

### Performance (hot paths added / changed)
- Death menu / rollback: event-only; client polls one int per frame only while a rollback request is in flight (<= 10 s).
- PersonalSaveSync: pause-menu save-tab check every 0.5 s; Player-2 XP capture every 2 s (one small object + skill loop, ~0.1 KB GC per 2 s); network: `pcp` 12 B per checkpoint / rollback event, `p2xpRep` ~70 B only on change (<= 1 per 2 s).
- Name tag: one `WorldToScreenPoint` + two labels per Repaint; blip check 1 Hz, one `FindObjectsOfType` per avatar object.
- Drone recovery: two field reads per `ActivateDrone` call, one `OverlapSphere` on a loss, 1 Hz alive check while a drone lies.
- Observer engine audio: a few float ops per observed car per frame. Respawn sanity: one `FindObjectsOfType(CarController)` 1.5 s after a respawn.
- FPS impact: not measured in game (offline only).
Tests: `tools/build.ps1 -Test` **ALL 52 SUITES PASSED** (new W72 28/28; W6C1 / W7 / Interaction / Durability / Wallet / WorldLoot / V161 pins updated for the death menu, p2inv v6 and protocol 43), plugin 0 warnings (pre-existing launcher CS0414 only), release `build/release/TS2-Multiplayer-0.33.0.zip` SHA-256 `ad739a1b…cdbd`. Offline only - every in-game item is PENDING MANUAL QA (§61).

## W7.1 — W7 integration review & requirement compliance — **BUILT — READY FOR MANUAL TWO-PC QA**, 2026-12-06
Mod **0.32.1, protocol 42** (no wire change; equal mod versions required: both PCs 0.32.1). Manual QA: `docs/TESTING.md` §60 (rows 15, 17, 20, 21 updated / new).

### Corrections
- **No cross-region hideout fallback:** respawn anchors now include every original leave point of the current region (nearest first, max 6; `VehicleSync.RegionSpawnPoints`) before this scene's first placement; budget 400 candidates. If nothing validates outside the hideout, the caught screen stays open (`_ep.Failed()`, `RESPAWN failure … NOT moved to another region`): retry Continue / Go to Jail / Quit. The original `SelectHideout` is used only when the player already is in the hideout (`RespawnRules.HideoutFallbackAllowed`). Stationary teammate car = first anchor (`TeammateVehicle`); moving car -> checkpoints / regional spawns.
- **Story:** a story index below the committed one right after the host's own scene load is never published (no timeout acceptance). During a session every original scene load saves first and checkpoint reloads are refused, so such an index is stale initialization. After the window (proven save-gap 30 s, otherwise 5 s) the host restores the committed stage with the original `BeginStory` path (`StorySync.RestoreCommitted`: `story`, `InitiateStory`, `SaveStory`, stage key must match; otherwise held + warned). A lower index later in a scene is the original's live change and published as before. No max().

### Review evidence (IL, 1.27c)
- `PlayerScript.CheckIfCanSave`: only side effect `door_blockade_checker.Pulse()` inside the `is_in_vehicle` branch; DeathSync never calls it while seated -> pure field reads (exception if `currentStoryScript` is null is caught).
- Police: `CopCar.DriveAway` -> `One_Police_Less` (stars -1) -> `End_Chase`, which returns at `if (!PS.isPoliceChase)` (cleared first): no `CheckPoliceEscaped`, no ESCAPE_COPS / GTA, no autosave. Police are simulated per PC (not replicated): the other player's game is untouched.
- Heavy drop: `DropCarried` = `GetTazed` IL_000b..0051 without the push; `HeavySync.DropPostfix` -> `StartMoving` commits it (tracked, one record); time restored before the drop.
- NetAuth: check characters are a 10-bit SHA-256 typo check (UX); security = 115-bit CSPRNG secret + HMAC challenge-response (wrong code / replay / rate-limit cases unchanged). The tolerance change only affects the statistical test.

### Work packages (status)
| WP | Result | Evidence | Remaining |
|---|---|---|---|
| 1 in-place respawn | IMPLEMENTED BUT UNVERIFIED | W7 10, 16; IL above | in-game feel, HUD / camera restore (§60 1-2, 7) |
| 2 regional placement | IMPLEMENTED BUT UNVERIFIED | W7 2-5, 15 | real spot validation in tight interiors (§60 3-5, 17, 20) |
| 3 life state / both caught | IMPLEMENTED BUT UNVERIFIED | W7 1, 5, 8 | §60 6, 16 |
| 4 mission integrity | IMPLEMENTED BUT UNVERIFIED | W7 16 (respawn path writes no registry / story / heavy / cargo state; drop via original DropHeavy), H1 06/15, H2, W6B2, W6B3, W6C1 05-08 | mandatory box run §60 9 |
| 5 jail | IMPLEMENTED BUT UNVERIFIED; P2 hardcore jail list across rejoin UNSUPPORTED | W7 9 | §60 11, 21 (P2Inventory v4 would exceed the 1024 B registry value at 150 items; not changed) |
| 6 lean | IMPLEMENTED BUT UNVERIFIED | W7 6-8, 11 | look in game (§60 13) |
| 7 markers | IMPLEMENTED BUT UNVERIFIED | W7 14 | §60 14 |
| 8 story | IMPLEMENTED BUT UNVERIFIED | W7 13, 17; W6C1 09 | §60 15 |
| 9 reconnect | REVIEWED: death episode is per local GameManager (independent of the link); life / lean from live snapshots (stale -> neutral); heavy leases of a disconnected player released by the host (H1 06, 15), abandoned pickup requests released; cargo host registry (H2); markers parked while the avatar is gone (W7 14); client re-follows the committed story on rejoin (W6A) | §60 16 |
| 10 performance / tests | DONE offline | 51 suites, NetAuth flake fixed | FPS in game |

Tests: `tools/build.ps1 -Test` **ALL 51 SUITES PASSED** (W7 17/17, W6C1 12/12), plugin 0 warnings (pre-existing launcher CS0414 only), DLL 0.32.1.0 / 0.32.1, release `build/release/TS2-Multiplayer-0.32.1.zip` SHA-256 `f6335e5d…65c8`. Offline only - no in-game run.
Performance delta vs 0.32.0: respawn search bound 240 -> 400 candidates (event-only, ms logged); story restore event-only; no per-frame or network change.

## W7 — Cooperative respawn, campaign integrity & stability (consolidated) — **BUILT — READY FOR MANUAL TWO-PC QA**, 2026-12-06
Mod **0.32.0, protocol 42** (player snapshot 34 -> 36 B: life + lean). Both PCs need 0.32.0. Manual QA: `docs/TESTING.md` §60 (one consolidated checklist). Game used for read-only IL inspection: `D:\Thief Simulator 2` (v1.27c files; user-declared install, not deployed to, no save touched).

### A. Work packages
- **WP1 in-place respawn:** caught-screen "Continue" in a session no longer loads a scene. `DeathSync.RespawnInPlace` -> `Restore` undoes exactly what `GotCaught` / `GetTazed` / `CollapseFromGas` set (values remembered in the `GotCaught` prefix), original `Heal`, original `DropHeavy` of a carried object, personal pursuit ended with `isPoliceChase = false` first (so `End_Chase` returns at its own guard: no escape achievement / story escape / autosave) and the original call-off (`SendBackToCar` / `DriveAway`). Seat released through the original exit. The W6C.1 hideout transition remains only as the fallback.
- **WP2 placement:** `RespawnRules` (Rule A teammate alive + same scene + not in a moving car; Rule B/C own checkpoints in this region newest first, then original regional spawn, then this scene's original placement; never another region). Checkpoints are recorded only where the original `CheckIfCanSave` allows a save (grounded, on foot). <= 240 physics-validated candidates (`IsSafe`, 1.2 m player gap, 15 m police clearance with a relaxed second pass). Vanilla checkpoint research: the last running-car exit IS a vanilla autosave checkpoint (`ExitRunningCar` -> `tryToSave`); the ring covers it without reading the disk save.
- **WP3 life state:** `LifeFlags.Down` on the snapshot; teammate view for the respawn rules (stale > 1.5 s, other scene, down, hiding, drone, moving car); both caught -> each uses its own checkpoints, slot-rotated candidates; Down -> alive snaps the remote avatar (never slides across the map); host keeps processing transactions while caught (Update is not timeScale-bound, W6C.1 case 08).
- **WP4 integrity:** no reload, no save, no story / box / cargo / contents rollback by construction on the success path; fallback = W6C.1 save-first transition. Box scenario covered by W6B.2/W6B.3/W6C1 models + §60 row 9 (manual).
- **WP5 jail:** original `SelectJail` unchanged for the affected player; `ItemJail0..29` classified `PlayerOwnP1` (P1's confiscation never reaches P2's sandbox). P2's own hardcore confiscation across a rejoin stays INCOMPLETE (needs a P2Inventory v4 field; not changed).
- **WP6 lean:** sender measures the original `HeadTilt` head offset (blocked sides + original lerp included), -100..100; receiver interpolates, smooths, spine roll on the avatar (visual only); neutral in car / hiding / drone / stale / not present.
- **WP7 markers:** markers following the remote carrier are revalidated (4 Hz while any follows): parked off when the avatar is hidden / destroyed, retargeted when recreated, cleared on scene change.
- **WP8 story:** host remembers the `Story` value of its last original save; a lower index after its scene load that equals that value is a proven save-ordering gap (held up to 30 s); unexplained lower values keep the 5 s window.
- **WP9 reconnect:** life / lean derive from live snapshots (stale -> neutral / not down); `LocalDown` cleared on dispose; reconnect during a caught screen covered by §60 row 16.
- **WP10:** NetAuthTests 02 flake root cause: Poisson(0.76) misses vs "<= 3" bound (~0.75 % failure per run) -> "<= 8" (p ~ 1e-8). Version consistency: DLL assembly / file / informational version = `ProtocolInfo.ModVersion`.

### B. Status
| Subsystem | Status |
|---|---|
| In-place respawn (state restore, pursuit end, placement rules) | IMPLEMENTED BUT UNVERIFIED (PENDING MANUAL QA) |
| Region-aware checkpoints / spawn validation | IMPLEMENTED BUT UNVERIFIED |
| Life state, both caught, avatar snap | IMPLEMENTED BUT UNVERIFIED |
| Lean replication | IMPLEMENTED BUT UNVERIFIED (Mixamo spine bone names from the existing avatar rig mapping; missing bones -> lean presentation off; look not verified in game) |
| Marker carrier revalidation, story save-gap hold | IMPLEMENTED BUT UNVERIFIED |
| P2 hardcore jail items across rejoin | INCOMPLETE (documented limitation) |
| Respawn when no in-scene spot validates | SUPERSEDED by W7.1: caught screen stays open outside the hideout (no cross-region move) |

### C. Performance
Per frame: `DeathSync.Update` a few field reads; one original `CheckIfCanSave` call every 0.5 s (realtime) while alive on foot; `HeavySync` marker check only while a marker follows (4 Hz). Respawn search: event-only, <= 240 candidates, ms logged on `RESPAWN begin`. Network: +2 B per snapshot (+40 B/s per direction at 20 Hz). GC: per-frame none (preallocated lists); respawn allocates small lists once. FPS: not measured (PENDING MANUAL QA).

### D. Tests
`tools/build.ps1 -Test`: plugin 0 warnings (the only warning is the pre-existing launcher CS0414), **ALL 51 SUITES PASSED** (new W7 14/14; W6C1 12/12 with assertions updated for the superseded hideout-only respawn; snapshot-size / protocol pins updated in W3, W6B, V161 and the version pins), release `build/release/TS2-Multiplayer-0.32.0.zip` (SHA-256 `dc263391…8a52`), DLL file / product version 0.32.0.0 / 0.32.0. Offline only - no in-game run.

## W6C.1 — Multiplayer-safe death / arrest without world rollback — **BUILT — PENDING MANUAL TWO-PC QA**, 2026-11-21
Mod **0.31.0, protocol 41** (no wire change; the handshake requires equal mod versions, so both PCs need 0.31.0). Manual QA: `docs/TESTING.md` §59.

### A. Verified root cause (0.30.0 client log `20261121-222911_game_19076` + IL + `level1` button bindings)
- **LoadCheckpoint #1 (21:32:12, host caught):** `GotCaught` -> caught-screen button `CAUGHT /Buttons*/Buttons/LOAD CHECKPOINT` (persistent call `GameManager.LoadCheckpoint`) -> `LoadCheckpointIE` -> `Application.LoadLevel("MainScene")` **without a save**: FBPP re-reads the disk file, every in-memory change since the host's last save is gone. The host's `WorldKeyMirror` rebases on every replaced FBPP model (new generation: `MIRROR_SNAPSHOT gen=3 keys=0` + 31-key delta) and Player 2 followed it. Lost: story 19 -> 18 (re-advanced by the persistent camera state 55 ms later, call replayed), P2's take of the story box (`ItemDay_CardboardBox_FlybyLiteDrone`): the box re-appeared at House 104 on the host while P2 already had it in the Ranger (`CARGO #1`). The host later took that copy (`CARGO #2`, 21:37:05) -> second unpack -> contents item 91 twice (`WITEM pickup #1`, `#2`). DEFECTIVE since W6B.3 (that milestone classified the reload as vanilla behaviour; in a session it is not acceptable).
- **LoadCheckpoint #2 (21:34:39, `gen=5`, host in the hideout, reloaded into the hideout):** no `CAUGHT` before it, so not the caught screen. The only other callers (verified): `PAUSE MENU/Load save?/Yes` (button -> `LoadCheckpoint`) and the pause-menu save-slot load (`GameManager.LoadProfile` IL_009f, after `File.Copy` of the slot). The 0.30.0 log line cannot tell these two apart (no host log on this PC); 0.31.0 logs the exact source.
- **Not a load:** every other mirror generation in that log is a host travel (`Select*` saves first; snapshot identical). The story 20 -> 19 -> 20 at 21:37:05-09 is a host travel race: an advance after the travel save (LoadWait waits 0.35 s) is not in the save, the fresh StoryManager starts one lower and the original re-advances.

### B. Original paths examined (Mono.Cecil IL, 1.27c; scene `level1`)
`GameManager.GotCaught` (whole method), `LoadCheckpoint`, `<LoadCheckpointIE>`, `LoadProfile`, `SelectJail`, `SelectHideout`, `<LoadWait>`, `LoadMenu`, callers of `GotCaught` / `LoadCheckpoint` / `SelectJail` / `SelectHideout` / `End_Chase`; `PlayerScript.GetTazed`, `CollapseFromGas`, `Update` (blood IL_0ce3..0d67, caughtUp branch IL_9089..9180, bail IL_543d..54a8), field writers of `caught` / `caughtUp` (never cleared outside a scene load); `Police_Manager.End_Chase` (escape achievement + `CheckPoliceEscaped` + autosave: unusable for a respawn); `StoryManager.RespawnOnDetect`; `SaveGame.Reset*Position` / `LoadPlayerPosition`; GleyLocalization `UnityUILocalizationComponent`; localization keys `load_checkpoint`, `go_to_jail`, `Continue` (no "respawn" key exists).

### C. Implementation
- `src/Shared/Death.cs` (new): `DeathRules` (load routing, reason keys, DEATH/CAUGHT, jail offer), `DeathEpisode` (one choice per caught screen, duplicate / timeout / failure), `StoryLoadRule`.
- `src/Plugin/DeathSync.cs` (new, installed only with the session systems): `GotCaught` prefix/postfix (diagnostics; the two `LOAD CHECKPOINT` buttons show the game's own `Continue` text), `LoadCheckpoint` prefix (caught screen -> **Respawn** = original `SelectHideout`, the game's own hardcore respawn and jail exit: live state saved, then hideout load, spawn `SpawnHideoutPlayer`; pause-menu load refused), `LoadProfile` prefix (refused before the file copy), `SelectJail` prefix/postfix (original kept, one choice), `LoadMenu` prefix (log). Exceptions fail closed (no reload). Label restored at session end.
- `src/Plugin/StorySync.cs`: host holds a LOWER story index for 5 s after its own scene load (published only if it stays lower; never a max() merge). `CommittedText`, `heldLoads` stat.
- `src/Plugin/TravelHooks.cs`: no longer patches `GotCaught` / `LoadCheckpoint` (DeathSync owns them). `HeavySync` / `HeavyCargoSync`: `IdentityText` for the diagnostics. `Plugin.cs`: build / update / release / PERF.
- Versions 0.31.0 / 41, pins in tests + `package-test.ps1`; new `tests/W6C1Tests.cs` (12) in `tools/build.ps1`.

### D. Status
| Subsystem | Status |
|---|---|
| Caught screen in a session: Respawn (no LoadCheckpoint), Go to Jail, Quit | IMPLEMENTED BUT UNVERIFIED (PENDING MANUAL QA) |
| Shared world kept on respawn / jail (story, box take, cargo, contents once) | IMPLEMENTED BUT UNVERIFIED (offline model of the original save semantics) |
| Pause-menu / slot loads refused during a session | IMPLEMENTED BUT UNVERIFIED |
| Host story hold after its own scene load | IMPLEMENTED BUT UNVERIFIED |
| Respawn location = hideout, not near the arrest place | DESIGN COMPROMISE (necessary: an in-place respawn leaves the original `caught` / `caughtUp` set and the police chase running; ending it with `End_Chase` grants the "escaped" achievement / story check. The hideout transition is the original's own respawn; all local state is rebuilt by the original scene start) |
| Vanilla personal consequence of a reload (lose unsaved loot) | DESIGN COMPROMISE (necessary: it IS the rollback). Normal-mode respawn has no extra penalty; jail keeps all original jail consequences |
| Hardcore (no caught screen; jail confiscation of P2 items into P2's sandbox `ItemJail` keys) | INCOMPLETE / HIGH-RISK for P2 hardcore only (unchanged original path) |
| Caught while seated in a car (scripted transition leaves the car) | IMPLEMENTED BUT UNVERIFIED (existing scripted-travel path, as jail / hardcore before) |
| Durability | The respawn / jail transition writes the host's live state to its save (as every travel). A crash between a P2 action and the next host save still loses that action (unchanged W4 durability rules). |

### E. Performance
Per frame: `DeathSync.Update` = one bool check while no caught screen is open; one reference compare while it is open. Hooks run only on death / clicks / loads (event-driven logs, one `GetComponentsInChildren<Transform>` on the caught screen once). StorySync: one comparison per frame only when the host index changes. Network: no new traffic. GC: none per frame. FPS: not measured (PENDING MANUAL QA).

### F. Tests
`tools/build.ps1 -Test`: plugin 0 warnings, **ALL 50 SUITES PASSED** (new W6C1 12/12), release `build/release/TS2-Multiplayer-0.31.0.zip`. One earlier run hit a pre-existing probabilistic failure in `NetAuthTests` 02 (random join code, 771/775 typos detected vs >= 772 required; untouched file); the rerun passed. Offline only - no in-game run.

## W6B.4 — Shared original story calls, mission minimap markers — **BUILT — PENDING MANUAL TWO-PC QA**, 2026-11-21
Mod **0.30.0, protocol 41** (`storyCall` / `storyCallAnswer` record v2; both PCs need 0.30.0). Built on the 0.29.0 tree (no git in this checkout: not committed, see D). Manual QA: `docs/TESTING.md` §58.

### A. Verified root causes
- **Calls answered only locally (DEFECTIVE since W6B):** the call identity was the sequence's index in `GameManager.StorySequences`. IL: that array is read only by `StorySequence.SequenceBegin` (force-stop list) and holds no story call -> index -1 -> `not shared` (0.29.0 logs, story15..18). The `call_sequence` reference is not stable either: `InitiateStory` IL_03c9..IL_03d0 nulls it once `<key>_Call >= 1`.
- **Ghost / duplicate minimap markers (DEFECTIVE since H1/H2):** `HeavySync.Hide` hid a heavy object by disabling renderers + colliders only. Its `STORY MARKER`'s `bl_MiniMapItem` icon lives under the minimap UI (not a child) and `Diamond_Marker.Update` re-enables its sprite every frame, so the marker stayed where the object was hidden: house (other player carries it), car (loaded = Removed; synthetic copy without record), table (unpacked). The cargo `drop_object` copy shows its own original marker -> second marker.

### B. Original methods examined (Mono.Cecil IL dump, 1.27c)
`StorySequence` (`PhoneCall`, `PhoneCall1`, `Beginn`, `<CallDelayLittle>`, `ForceStop`, `SequenceBegin`, `Update`), `StoryManager.InitiateStory` (call block IL_038c..IL_042c), callers of `StorySequence::*` (`Payphone.TryActivate`, `Tutorial_PC.Check`, `GetStoryCalls.SetLombardi`), `bl_MiniMapItem` (`OnEnable`, `OnDisable`, `CreateIcon`, `FixedUpdate`, `OnUpdateItem`, `HideItem`, `ShowItem`, `DestroyItem`, `OnDestroy`, `TargetPosition`), `Diamond_Marker` (`Start`, `Update`), game users of `bl_MiniMapItem`; scene index `docs/game-atlas/data/instances/MadisonSt.json` (story box + `STORY MARKER`s).

### C. Changes
- `src/Shared/Story.cs`: `StoryCallState` v2 (key, stage, FNV-1a scene-path hash, by, phase Answered / Finished), `StoryCallRules.PathHash / Decide (finish) / Merge`, mirror `Decide(…, played, sawLive)` with `CallMirror.Silence`.
- `src/Shared/WorldTime.cs`: `AnswerStoryCall` commits `Merge` (first answerer kept), counts `CallFinishes`.
- `src/Plugin/StorySync.cs` (call section rewritten): ring record at `PhoneCall1` (key/stage at ring time + path hash); answer = original answer branch detection as before; host commits / P2 proposes; other PC: original answer branch (ringing) / bypass branch (ring pending); `FinishCheck` reports Finished when `having_phone_convo` drops; a finished call never seen live or already played here -> ring skipped / original decline branch. `GameManager.StorySequences` no longer read.
- `src/Shared/HeavyItems.cs`: `MarkerMode` / `MarkerRules.For`.
- `src/Plugin/MissionMarkers.cs` (new): toggles the ORIGINAL `bl_MiniMapItem` / `Diamond_Marker` behaviours of a hidden object; follow mode retargets the same icon to the remote avatar. `HeavySync.Hide / Unhide / Apply` call it; `RemoteGear.CurrentAvatar`.
- Versions: `Protocol.cs` 41 / 0.30.0; version pins in tests; `tests/package-test.ps1`. New `tests/W6B4Tests.cs` (14), `W6BTests` call tests moved to the v2 API; `tools/build.ps1` suite list.

### D. Status / evidence
| Subsystem | Status |
|---|---|
| Shared story call (either answers, other stops ringing, one record) | IMPLEMENTED BUT UNVERIFIED (PENDING MANUAL QA) |
| No replay after reconnect / reload; reused call objects distinct | IMPLEMENTED BUT UNVERIFIED |
| Both PCs hear the dialogue | IMPLEMENTED BUT UNVERIFIED (original branches; start offset = network delay) |
| Mission box marker: one marker, follows carrier / car / table, none left behind | IMPLEMENTED BUT UNVERIFIED |
| Carrier avatar not shown here (other scene / spawning) | DESIGN COMPROMISE: marker off until the next heavy-registry change, never stale |
| Commit | **NOT DONE**: `D:\stolenplayer-main` has no `.git` and no git executable is installed (BLOCKER for the commit step only) |
`tools/build.ps1 -Test`: plugin 0 warnings, **ALL 49 SUITES PASSED** (W6B4 14/14, W6B 13/13), release `build/release/TS2-Multiplayer-0.30.0.zip`. Offline only - no in-game run.

### E. Performance
Calls: ring / answer / finish are events; `CallTick` 4 Hz walks <= a few ring records (no allocation when idle); wire: one 9 B + key record per answer and per finish. Markers: only on heavy presentation changes (one `GetComponentsInChildren` pair per hidden object), no per-frame work, no scene scans. FPS: not measured (PENDING MANUAL QA).

## W6B.3 — Shared mission-box contents, cooperative story tasks (story16-18), checkpoint check — **BUILT — PENDING MANUAL TWO-PC QA**, 2026-11-19
Mod **0.29.0, protocol 40** (new `missionAct` proposal + `missions` state, `storyAdvance` kind 2; both PCs need 0.29.0). Built on `5289ca7` (W6B.2). Manual QA: `docs/TESTING.md` §57.

### A. Root causes (confirmed from code + the 0.28.0 P2 log)
- **Contents invisible on P2:** W6B.2 created the package only with the host's original `SpawnItem` and blocked `SpawnItem` on P2 (correct, prevents a second package), but nothing presented the host's object to P2. `WorldItemSync` excluded story items (`Shareable`: `isStoryItem`), so the package was never a shared world object. DEFECTIVE in 0.28.0 (design gap, not a race).
- **"P1 still saw the box closed":** NOT reproduced from evidence. The only log is P2's; the P2-open path destroys the host's box in `RunUnpack` and consumes the record. Kept as a QA row (§57 row 4) with the host log line to check.
- **Story17/18 not shared:** `Mission_Item.Mission_Complete` on P2 ran the original locally (UI, key 2 in the sandbox), its `AdvanceStory` was suppressed (unlisted trigger) and its 250 payout reverted (`MoneyPolicy.Exclude`). No host path existed, so only the host's own completion counted. INCOMPLETE in 0.28.0.
- **Story16 by P2:** once P2 can hold the package, its original `BlackBay_Object.SellIt` advance would be suppressed the same way -> would block the campaign. Added as a listed trigger.
- **Story 22 -> 21:** legitimate vanilla rollback. `GameManager.LoadCheckpoint` (caught / manual load, `GameManager.cs` caller after copying `saveDataN.thief`) reloads `MainScene` from the last save; the P2 log shows the host's new save history (`MIRROR_SNAPSHOT … gen=5`), day 2 -> 1, money -250 and story 22 -> 21 in the same step. Not a multiplayer persistence bug; story and money already followed it. Mission keys now follow too.

### B. Original methods inspected (ilspycmd 1.27c + byte-exact scene decode)
`CardboardMinigame` (`SpawnItem`, `SpawnItemOnStart`, `SkipMinigameWin`, `MinigameWon`, `TrySaveItem`, `Start`), `PlaceCardboard.Update`, `SaveGame` (`TrySaveItem` caller), `Mission_Item` (`Mission_Complete`, `MissionComplete1`, `LoadAll`), `Mission_Inventory`, `Mission_UI_Object.Accept_Job`, `StoryManager.InitiateStory` (accept_job_on_start), `PlantEvidence.Planted`, `PlayerScript.Update` (`PlantEvidence` ray 2.25 m, `GM.plantPackageItem` = `ITEM IDs/347_item_plant` item_amount--), `PlayerScript.PhotoFlash` (`takingPhoto`), `Photograph.Update`, `BlackBay_Object.SellIt`, `ItemID.Start` (story item weight), `SelectResidence.Start` (`<house>_mission_<i>`), `GameManager.LoadCheckpoint`. Scene data: MainScene `RESIDENCES SCRIPTS/110`, `/105`, `PACKAGE` Blackbay listing (story16, 250), MadisonSt `DOM 110/MISSION PLANT/Fake|Trigger`, `Soda Store/STORY PHOTOGRAPH/GameObject/PHOTOGRAPH MISSION` (`docs/research/STORY_SYSTEM.md` §4c/§4d).

### C. Implementation
- **Contents (Phase A):** host postfixes on the ORIGINAL `SpawnItem` / `SpawnItemOnStart` register `spawnedObj1` as ONE host world item (`WorldItemSync.HostRegisterContents`, origin P1, txn 0, flag `Keep`). P2 sees the original `drop_object` (`paczka_1_a_low`) at the host's pose (settle reports as for dropped items); either player claims it with the existing W3 pickup transaction (one winner, P2 record durable). `Keep`: the host's original object is never destroyed by a region change / region clear / dropped-item conversion; it is destroyed only when P2 took it. Taken by anyone -> host `ItemCardboard = -1` at once. 1 Hz host check re-registers a live unregistered `spawnedObj1` in the hideout (load before region known, region cleared). P2's `SpawnItem` / `SpawnItemOnStart` stay blocked. W6B.2 exactly-once box consumption unchanged.
- **Tasks (Phase B):** registry `MissionTargets` (2 entries): 110[0] plant (story17), 105[0] kitchen photo (story18). P2: `Mission_Complete` prefix withholds the original, validates the original trigger (plant: inside `PlantEvidence.Planted` for this mission; photo: `takingPhoto` + the task's `Photograph`), stage key, connection; proposes `missionAct`. Host (`WorldHost.CompleteMission` + `MissionRules.Decide`): listed, live index/stage, host key == 1, P2 in MadisonSt, distance (only when the host shares the scene) -> key 2, `display_as_complete`, payout to the shared balance once (`moneyAm`, `AddMoneyMade`), `AdvanceStory` as `MissionComplete1`, world part on loaded objects; publishes `missions`. P2 on acceptance runs its ORIGINAL `Mission_Complete` (UI, own XP; money reverted by the wallet; story follows host). Refusal / timeout: the original interaction is undone (plant objects + `item_plant` count, photo trigger re-enabled). P1's own original completion publishes `missions`; P2 writes the host key into its sandbox and shows the completion on loaded objects. Story16: `StoryTriggers` entry `BlackbaySale` for the PACKAGE listing.
- **Checkpoint:** no forced monotonic progress; `missions` follows the host's restored keys (rollback logged, P2 objects refresh at its next scene load).

### D. Status
| Subsystem | Status |
|---|---|
| One shared contents item, visible on both, claim once | IMPLEMENTED BUT UNVERIFIED (PENDING MANUAL QA) |
| Box transition on both PCs | IMPLEMENTED BUT UNVERIFIED (W6B.2 path unchanged; P1-side report not reproduced) |
| Story16 Blackbay sale by P2 | IMPLEMENTED BUT UNVERIFIED |
| 110 plant / 105 photo by either player, payout + story once | IMPLEMENTED BUT UNVERIFIED |
| Checkpoint rollback | VERIFIED CORRECT as vanilla behaviour (log + IL); mission-key follow IMPLEMENTED BUT UNVERIFIED |
| Distance check when host is in another scene | DESIGN COMPROMISE (necessary): region check only, logged |
| P2 objects after a rollback | DESIGN COMPROMISE (avoidable later): key restored at once, loaded objects refresh at the next scene load |
| P2 inventory vs host checkpoint (P2 picked the package, host reloads an older save with `ItemCardboard` > 0) | HIGH-RISK, pre-existing W4.1 class: a second package can reappear on the host after such a reload |
| Phone calls answered separately, stale minimap markers | INCOMPLETE — follow-up milestones, not touched |

### E. Performance
Hot paths: host 1 Hz `ContentsFrame` (one field read + dictionary lookup), host 1 Hz `missions` publish check (2 `SPrefs.GetInt`, no allocation unless changed), client per-frame registry head compare (no allocation). Scene searches (`FindObjectsOfType`) only at a commit / follow event. Network: `missionAct` 15 B per task, `missions` 10 B per change, contents = one W3 item record (37 B txn). No in-game FPS measurement (PENDING MANUAL QA).

### F. Tests
`tools/build.ps1 -Test`: all suites PASS, new `W6B3Tests` 10/10 (codecs, exactly-once, P1/P2 order, refusals, checkpoint, Blackbay, contents claims, Unity glue scans, regressions). Offline only.

## W6B.2 — Mission box unpacking exactly once — **BUILT — PENDING MANUAL TWO-PC QA**, 2026-11-17
Mod **0.28.0, protocol 39** (new heavyTxn op 9 Unpack; both PCs need 0.28.0). Built on `19942bb` (W6B.1). Manual QA: `docs/TESTING.md` §56.

### A. Verified original (ilspycmd 1.27c + scene reads)
- Table: hideout `CARDBOARD BOX MINIGAME/Place_Trigger` (`PlaceCardboard`, TriggerSensor): a box with `ItemID.is_cardboard` on it -> `PlayerScript.cardboard_minigame_script.current_box`, knife trigger (tag `CardboardTrigger`) shown.
- Open: `PlayerScript.Update` ray on `CardboardTrigger` + interact -> `CardboardMinigame.SkipMinigameWin()` = `SpawnItem()` (Instantiate `current_box` `Pickupable.itemScript.cardboard_spawn_item_ID.drop_object` at `spawn_pos` -> `spawnedObj1`), `PS.animVentFade.Play()`, `cutSound.Play()`, `Object.Destroy(current_box)`. `MinigameWon` = same via the tape minigame; `ActivateMinigame` has no caller in 1.27c.
- No story / XP / money in the open. Persistence: `SaveGame` -> `TrySaveItem`: SPrefs `ItemCardboard` = content id while `spawnedObj1` exists; `CardboardMinigame.Start` -> `SpawnItemOnStart` re-creates it (MainScene `MINIGAMES CONTAINER/Cutboard Minigame`).
- Story box: `ITEM IDs/90_cardboard_box` -> `91_black_package` (`isStoryItem`; its drop object is the runtime `paczka_1_a_low`).

### B. Root cause
The open ran only on the opener's PC. The box record (`Hideout:805A0001` = cargo object of item 90, Ranger cargo #1) was never consumed, so the other PC kept a closed box; its own original `SkipMinigameWin` created a second package. `WLOOT` refused P2's pickup of that runtime package only because runtime objects are never verified scene loot - not an exactly-once guarantee. `ItemCardboard` (World key) would also re-create a package on P2 at load.

### C. Changes
- `src/Shared/HeavyItems.cs`: `HeavyOp.Unpack = 9`, `IUnpackHost`, `UnpackRules`; `HeavyBook.Sell(..., undoable)` - an unpack leaves no Unsell right.
- `src/Shared/WorldTime.cs`: host `HeavyOp.Unpack`: box in a car -> Stale; consumed / gone -> Stale; Player 2: the host's own copy must lie on the host's table (`IUnpackHost.CanUnpack`) else Busy (nothing committed); then the H3 consume (first committed wins, lease view, replays Stale); Player 2: `RunUnpack` in the same host step.
- `src/Plugin/HeavyUnpackSync.cs` (new, partial `HeavySync`): prefixes `SkipMinigameWin` / `MinigameWon` (host: commit then original; P2: propose, original never runs, fade + cut sound on acceptance), `SpawnItem` / `SpawnItemOnStart` (P2 never creates contents); host `CanUnpack` (`PlaceCardboard.placedObj` = that box, has contents) / `RunUnpack` (original `SpawnItem` on its copy, cut sound, `Destroy(box)`, no fade); untracked box: host vanilla, P2 refused; pending hold, 15 s timeout.
- `src/Plugin/HeavySync.cs`: wiring, stats.
- Tests: new `tests/W6B2Tests.cs` (10); changed: op-9 pins in H1 / H3, version pins.

### D. Evidence
- `tools/build.ps1 -Test`: plugin 0 warnings; **ALL 47 SUITES PASSED** (W6B2 10/10). No in-game run.

### E. Limitations (explicit)
- Contents are **host-owned**: they appear only on Player 1's table (story item 91 is never a shared drop). Player 2 sees its box disappear and no package; P1 picks the package (story16 / Blackbay is host-driven anyway).
- Player 2 can open only while Player 1 is in the hideout and P1's copy of the box lies on P1's table (fail closed: nothing happens otherwise, the log names the reason).
- Same rule for every `is_cardboard` box (383 antique horn, 256 3D printer): contents always on the host's table.
- Untracked boxes (not a census / cargo heavy object): host opens locally (vanilla); Player 2 refused.

## W6B.1 — Two-PC log follow-up (0.26.5 logs) — **BUILT — PENDING MANUAL TWO-PC QA**, 2026-11-17
Mod **0.27.1, protocol 38** (no wire change vs 0.27.0). Built on `e6a4951` (W6B).

### A. Log findings mapped
- `STORY Player-2 story step 'story14' (18) from an unlisted trigger / poll`: the call came from `SecurityCamera.DisableCamera` (`onDisableAdvanceStory`) on P2; 0.26.5 had no camera sync, so nothing reached the host (W6B cause 3). Since 0.27.0 the host applies the committed disable with its original `DisableCamera`, which advances the host story. 0.27.1 logs this case precisely instead of "unlisted trigger".
- Host published story 19 and P2 followed: story publication works; the host advanced through its OWN camera / trigger, not P2's.
- Cameras in the census but no committed state: correct for 0.26.5 (`SecurityCamera` was not a shared kind; W6B cause 2). Since 0.27.0: kind `SecurityCamera`, `wobj6` pages, `disabled cameras N` in the ready log.
- **P2 inventory "items 1" <-> "items 0":** original equipment behaviour, verified IL: `DroneManager.ActivateDrone` does `assigned_drone_script.item_amount--` at take-off and `++` on an in-range landing; `Player2Sync.Capture` reports `item_amount > 0`, so every flight dropped the drone from the report. Risk: a disconnect mid-flight commits the record without the drone (the original never saves during a flight: `CheckIfCanSave`). Fix: `Capture` counts the flown drone as owned (`DroneRules.OwnedCount`); a drone really lost by the original (out-of-range landing: drop object + `UnassignDrone`) is still reported as gone after landing.

### B. Diagnostics (event-driven, no per-frame lines)
- `DRONE local flight started` (item, body, drone, PlayerScript transform) / `DRONE local flight ended` (body, last drone) - both roles.
- `DRONE remote flight shown` (item, slot, remote body) / `hidden`.
- `WOBJ camera … disable proposed / accepted / disabled by the host / disabled from the shared state / disabled locally only (region not shared)`.
- `STORY Player-2 story step … from SecurityCamera onDisableAdvanceStory: not advanced here; the host applies …` (context flag `WorldObjectSync.InCameraDisable`, prefix + finalizer).
- `STORY call ringing here: stage … sequence N`, existing answer / mirror lines.
- `P2INV drone item N in flight: counted as owned …` / `flight over …`.

### C. Evidence
- `tools/build.ps1 -Test`: plugin 0 warnings; **ALL 46 SUITES PASSED** (W6B 13/13 incl. new 12 inventory-in-flight, 13 diagnostics). No in-game run.

## W6B — Shared drone flight, persistent security cameras, cooperative story call — **BUILT — PENDING MANUAL TWO-PC QA**, 2026-11-17
Mod **0.27.0, protocol 38** (wire change: both PCs need 0.27.0). Built on `41361f2` (W6A.5). Manual QA: `docs/TESTING.md` §55.

### A. Verified root causes (decompiled 1.27c + our code)
1. **Body flies with the drone:** `DroneManager.Update` sets `PS.transform.position / rotation` to the drone every frame while `activated && playerAttach`; the standing body is the separate `joystick_character` (placed at `PS.y - 0.829` by `ActivateDrone`). `PlayerSync.SendSnapshot` used `PS.transform` (CharacterController disabled) → the other PC saw the body fly. `CampaignBootstrap` position reports could also record the drone position.
2. **Camera "re-enables" for P1:** the mod had no SecurityCamera sync at all (grep: no hook). `DisablePermamently` ran only on P2's PC; P1's camera was never disabled. It only looked off because `SecurityCamera.Update` hides the light beyond 50 m of `PS.transform`; when P1 flies its drone, `PS.transform` is at the drone, so the never-disabled camera lights up.
3. **P2 cannot finish story14:** `SecurityCamera.DisableCamera` calls `AdvanceStory` (`onDisableAdvanceStory`, storyName story14). On P2 the W6A `StorySync` prefix suppresses it, and only `ReadNote` triggers were listed → nothing reached the host.
4. **Call answered only locally:** `StorySequence.Update` answer branch (`accept_call` → `isCalling = false`, `pickUp`, `Beginn`, vibrate stop, `StopPhoneCall`) is per PC; both PCs ring because P2 follows `InitiateStory`. No answer was shared.

### B. Changes
- `src/Shared/PlayerState.cs`: `MoveFlags.Drone`, optional 18 B drone block (item, pose), validation, `DroneRules` (body feet, flags, drone sample, visibility, report guard).
- `src/Plugin/RemoteDrone.cs` (new): `LocalDrone` (original `DroneManager` members) + `RemoteDrone` (renderer-only clone of the original `ItemID.droneObject`, instantiated under an inactive holder, stripped like `RemoteAvatar`).
- `src/Plugin/PlayerSync.cs`: while piloting send the `joystick_character` body (fallback: latched pre-flight feet) + drone pose; observer keeps a second `SnapshotBuffer` for the drone; cleanup on landing, scene change, disconnect, shutdown.
- `src/Plugin/CampaignBootstrap.cs`: no Player-2 position report mid-flight; host live position = body.
- `src/Shared/RegionState.cs` + `WorldIdentity.cs` + `src/Plugin/WorldCensus.cs`: region object kind `SecurityCamera` (0 active / 1 disabled permanently, terminal per region epoch).
- `src/Plugin/WorldObjectBridge.cs` / `WorldObjectSync.cs`: prefix `SecurityCamera.DisableCamera(float)` (only 999 = permanent; temporary disables stay local), same gate as W2A breakables; Player 2 proposes and runs the original on acceptance; replicas run the ORIGINAL `DisableCamera(999)` - on the host its `onDisableAdvanceStory` advances story14 once; `OnEnable` postfix re-applies to cameras in culled interiors.
- `src/Shared/Story.cs` / `WorldState.cs` / `WorldTime.cs`: `StoryCallState`, `StoryCallRules`, keys `storyCall` (host state) / `storyCallAnswer` (P2 proposal), host `AnswerStoryCall`.
- `src/Plugin/StorySync.cs`: `StorySequence.Beginn` prefix detects an answer (callIncoming / vibrate playing); commit once; the other PC runs the original answer branch (ringing) or the original `bypassCall` branch at `PhoneCall1` (ring pending). Declining stays personal.
- Tests: new `tests/W6BTests.cs` (11). Changed pins: protocol / version, W2A 11 (kind order, census list), V161 C6.

### C. Evidence
- `tools/build.ps1 -Test`: plugin 0 warnings; **ALL 46 SUITES PASSED** (W6B 11/11).
- Scene data: all 22 MadisonSt `SecurityCamera` paths unique (atlas), the story camera `Junkyard/SECURITY CAM (1)/Security Camera` included → census-identifiable.
- No in-game run.

### D. Limitations / risks
- Remote pilot body uses the associate avatar idle (no remote joystick animation; `joystick_character` is the local original stand-in).
- Remote drone propellers do not spin (`DronePropelers` stripped).
- Player 2 pressing disable twice during the host round trip spends a second camera charge (original `CameraDisabled` runs before our prefix); the second press does nothing else.
- Temporary camera disables (fuse box, hack, remote ground drone) and security panels stay local.
- Story call: subtitle / audio timing per PC; a call declined on one PC keeps ringing on the other until answered or declined there.

## W6A.5 — Story-test join deadlock fixed, cooperative drone ownership defined — **BUILT — PENDING MANUAL TWO-PC QA**, 2026-11-17
Mod **0.26.5, protocol 37** (no wire-format change; new reject value 14, both PCs need 0.26.5). Built on `c87eb3d` (W6A.4). Manual QA: `docs/TESTING.md` §54.

### A. Verified root cause (real two-PC log + scene asset + IL)
- The log shows a valid index-18 world (`Story = 18`, `Item_89 = 1`, `Drone = 89`, `flyby_upgrade3 = 1`, story 18 'story14' published). The W6A.4 check then required `story object 103 notka` to be active. It never was, so the check failed after 20 s, joins stayed closed, and the client got `HostNotReady (13)` forever. Not an auth or network fault.
- MadisonSt asset (level3, `tools/research/unity_reader.py`, 1.27c): `DOMY/Dom 103/Interior_103` activeSelf False; `.../story object 103 notka` activeSelf **False**. It is the only story-keyed `StoryObject` serialized inactive. Its `obj_to_activate` is the child `pPlane3` (the `ReadNote`), not itself. No MonoBehaviour references the holder, and no game code finds it by name. An inactive object runs no `Start` / `Update`, so `StoryObject.UpdateObject` never runs and **the note never appears in the original game**. The note is unavailable, not mis-detected.
- Second, independent defect: `Interior_103` is only active while the local player stands in House 103's info trigger on foot (`AssignInteriors.Start` deactivates it; `OnPossesion.Update` toggles `interior_holder`). `GameObject.Find` from the Madison spawn could never see anything inside it.
- The live story14 objective is the drone camera: `Junkyard/SECURITY CAM (1)/Security Camera` (`SecurityCamera` `canBeDisabledDrone`, `onDisableAdvanceStory`, `storyName story14`), gated by `DISABLE CAMERA 104 MISSION` (`StoryObject` story14, scene root, not culled). This matches the objective text "Disable the 104 entrance camera with your drone".
- Inconsistent readiness: `HOST_READINESS` / F10 / F8 read only the world gate ("Player 2 may join"), while the network applied `_hostGateReason ?? _scenarioGate` and refused.

### B. Changes
- `src/Shared/DevScenario.cs`: `RequiredObjects` removed from the critical check. New `ScenarioActions` (diagnostics only: `camera_104_drone` primary, `note_103` statically unavailable with the asset evidence). New `ScenarioState` + `JoinGate` (one readiness state: reason, fatal, reject code, log line). New `ScenarioPrereqs.P2Grants` (developer grant rule, pure).
- `src/Shared/Protocol.cs`: `RejectCode.ScenarioInvalid = 14` (fatal, client stops). Mod 0.26.5.
- `src/Shared/SessionNode.cs`: `HostGateFatal`; connection request and Welcome re-check both use `JoinGate.Reject`.
- `src/Shared/MultiplayerLifecycle.cs`: client text for `ScenarioInvalid`.
- `src/Plugin/MultiplayerMenu.cs`: `UpdateGate` / `_gateNow` = the one state for `HostGate`, `HostGateFatal`, `HOST_READINESS` log, lifecycle status (`HostTick`), launcher host. Order: world gate, scenario tick, combined gate, lifecycle.
- `src/Plugin/MultiplayerMenu.Dev.cs`: scenario fields replaced by `_scenarioState` / `_scenarioDetail`; final failure and invalid seed are permanent (`ScenarioInvalid`); story actions evaluated once after OK and logged as diagnostics; F10 menu and in-world status use `HostLine` (BEREIT / NICHT BEREIT, wartet automatisch / BEITRITT GESPERRT).
- `src/Plugin/MultiplayerMenu.Ui.cs`: F8 chip reads `_gateNow`.
- `src/Plugin/Player2Sync.cs`: grant through `ScenarioPrereqs.P2Grants` (same behaviour: fresh isolated record only, absolute `Set`).
- Tests: new `tests/W6A5Tests.cs` (9). Changed expectations: version pins, W6A3 04 / 06, W6A4 05 / 06 / 03, LifecycleTests 21, W42B 22.

### C. Evidence
- `tools/build.ps1 -Test`: plugin 0 warnings (launcher's pre-existing `_yes` warning unchanged); **ALL 45 SUITES PASSED** incl. W6A5 9/9 (real-log facts pass; UDP join before host world -> HostNotReady through loading + checking -> automatic join once valid; invalid -> `ScenarioInvalid`, client Failed, no further attempts; join after ready; normal F8 code join).
- No in-game run.

### D. Drone ownership (decision recorded, normal-campaign change deferred)
- Design: `docs/research/DRONE_SYSTEM.md` §9. Existing behaviour already matches the per-player item model (`Item_<id>` = `PlayerOwnP1`, Player 2 in its own record; `Drone` / `flyby_*` upgrade keys = `World`, bought once per campaign). Not implemented in W6A.5: Player 2 receiving its own drone from the shared story unlock in a normal campaign (needs the story11 pickup to be host-transacted per player + Player-2 `DroneTech` purchase / restore as a host transaction). That is an inventory milestone, deferred.
- Test-only grants unchanged: F10 isolated seeds only; normal campaigns never get developer equipment (`P2Grants` returns nothing without a scenario / developer host).

### E. Limitations
- W6A's shared note trigger (`note_103`) is kept but unreachable in the original game. Story14 can be completed in QA only by **Player 1's** drone on camera 104 (host original `AdvanceStory`, shared). Player 2's camera disable is not a listed shared trigger (and camera state is not synced) - a separate W6 slice.
- `ScenarioActions` lists only story14.

## W6A.4 — Story-test prerequisites, Player-2 spawn, scenario check — **BUILT — PENDING MANUAL TWO-PC QA**, 2026-11-17
Mod **0.26.4, protocol 37** (no wire change). Built on `cf247e0` (W6A.3). Manual QA: `docs/TESTING.md` §53. Cursor and developer connection unchanged.

### A. Verified causes
1. **No drone at index 18:** the seed is a new game at the selected index; the drone comes from index 15 (story11, `STEAL DRONE 103 MISSION/enable/flyby drone pickup`, item 89 "Flyby Lite' Drone") and the camera module from index 16 (story12, DroneTech). Persistence (IL): `ItemID.Save_Item_Amount` -> `Item_89`; `SaveGame.SaveGameNewSystem` IL_03c8..IL_03fa -> `Drone = assigned_drone_script.item_ID`; load: `ItemID.Start` + `DroneManager.<FindDrone>` IL_003e..IL_0095 (Drone key -> `PS.item_IDs` entry with `item_amount > 0` -> `AssignDrone`) -> `ApplyUpgrades` IL_0013..IL_002f (`drone_upgrade_pref == 1`). Scene data (level1 `DroneShopScript`): `flyby_upgrade1` speed_module, `flyby_upgrade2` battery_module, **`flyby_upgrade3` camera_module** (camera_upgrade, advanceStory story12).
2. **Player 2 in the hideout:** a fresh skip-intro seed has `CurrentLocation 99`, `Saved_Pos 0` and no `MadisonPoint`, so `SpawnRules.Checkpoint` takes "no usable leave point -> hideout original spawn" (reproduced offline).
3. **World check "Index 0":** the W6A.3 check ran 1 s after the world scene appeared, when `currentStoryScript` already existed but `StoryManager.BeginStory` (called from `GameManager.Update` after the map is loaded) had not run yet; HOST READY was logged independently of it.

### B. Changes
- `src/Shared/DevScenario.cs`: `ScenarioPrereq` / `ScenarioPrereqs` (reusable table: id, first index, original seed keys, Player-2 item, equipped drone, evidence; `flyby_drone` from index 16: `Item_89 = 1`, `Drone = 89`, Player 2 item 89; `drone_camera_module` from index 17: `flyby_upgrade3 = 1`), `RequiredObjects` (story14: `story object 103 notka`), `SeedKeys`, `VerifySeed`, `ScenarioFacts`, `Check` (index + objective, region, prerequisites, Player-2 record, story objects, spawn plan).
- `MultiplayerMenu.Dev.cs`: seed writes `DevScenario.SeedKeys` after the original StartNewGame; `ActiveScenario`; `DevHostTick` runs the full check every 0.5 s only after HOST_READINESS, max 20 s; HOST READY only after it passed; Player-2 own-drone check (`DevClientTick`).
- `MultiplayerMenu.cs`: `HostGate = _hostGateReason ?? _scenarioGate` (joins wait with the reason; a failed check keeps them closed); scenario cleared with the session.
- `Player2Sync.cs`: a NEW Player-2 record of an active scenario gets item 89 once (isolated record only). Player 2 receives `Drone` / `flyby_upgrade3` as World keys of the host campaign, so its own original load equips its own drone.
- `Campaign.cs` `SpawnRules.TestScenario` + `CampaignBootstrap`: story-test first join = `RestoreNear` (client's checked ring) around the host's live position; rejoins keep their own position; normal F8 untouched.

### C. Evidence
- `tools/build.ps1 -Test`: plugin 0 warnings; **ALL 44 SUITES PASSED** incl. new `tests/W6A4Tests.cs` (7/7). Changed expectations: version pins, LifecycleTests 21 (HostGate), W6A1 06 (seed keys), W6A3 04 (required objects).
- No in-game run.

### D. Limitations
- Only the drone + camera module chain (indices >= 16 / 17) is a modelled prerequisite; other later-step prerequisites are not reconstructed (StoryCatalog reasons).
- The drone's battery / upgrades other than the camera module are not granted (not required by story14).
- The spawn ring placement is the client's existing check; exact P2 position beside P1 is [Q].

## W6A.3 — Reliable isolated story-test startup — **BUILT — PENDING MANUAL TWO-PC QA**, 2026-11-17
Mod **0.26.3, protocol 37** (no wire change). Built on `28f5067` (W6A.2). Manual QA: `docs/TESTING.md` §52. Cursor code unchanged.

### A. Root causes (confirmed by the user's logs + IL)
1. W6A.1 / W6A.2 wrote the story index into a COPY of the genuine save. The user's genuine save is a free-mode save (`FreeMode = 1`): `StoryManager.Start` sets `isFreeMode`, `InitiateStory` forces index 80, `AdvanceStory` does nothing - no story step can exist in such a copy. The refusal (`TEST_STORY refused: ... FreeMode = 1`) released the copy (redirect back to the genuine folder) and left the original main menu; the user's next click started / loaded a genuine campaign at the first mission.
2. The host listener is created only after the preparation; the refusal came first, so Player 2 saw repeated `ConnectionFailed` on 27960.

### B. Startup flow (F10)
Host: F10 → choose a story index (preselected: Index 18 · story14) → **Testkampagne starten**:
1. `DevScenario.Plan` (unsupported index refused before anything changes); the previous `<TS2MP>\testcampaign\story` folder is moved aside (`story.old-<time>`, never deleted).
2. `SaveGuard.PrepareTestHostSave(<...>\story, seedFromReal: false)`: redirect + guards armed and verified on `<...>\story\host-save`; the genuine folder is not read.
3. Host session starts (listener, developer key) - only after 1-2 succeeded.
4. Automatic original load: `MainMenu.StartNewGame` with `skipIntro = true` inside the verified sandbox (IL: DeleteAll, CurrentLocation 99, Story 3, defaults, Save, LoadNewSceneAsync), then `Story` / `StoryBackup` = index before `BeginStory` reads it; seed prefs checked (FreeMode 0, index, Madison). No click in the original menu.
5. In the world: live StoryManager checked once (`TEST_STORY world check OK/FAILED`, note_103 presence for story14); `TEST_CAMPAIGN HOST READY` when HOST_READINESS is ready. F10 in the world shows a read-only status (host ready / loading, story check, Player 2).
Any failure: persistent F10 error "TESTKAMPAGNE NICHT GESTARTET – … keine Testkampagne aktiv", sandbox released, host cancelled.
Client: F10 → address + port → **Testkampagne beitreten** (no code; waits automatically with HostNotReady until the host is ready; unreachable host explained).
Copy mode (no index): the W4.2B.2 copy of the genuine save, loaded automatically through the original Continue.

### C. Baseline
Story seed = original new game (skip intro) at the selected index; earlier steps are not replayed (StoryCatalog per-step reasons; DevTestMode still gives all skills + test money). Not an authentic checkpoint.

### D. Evidence
- `tools/build.ps1 -Test`: plugin 0 warnings; **ALL 43 SUITES PASSED** incl. new `tests/W6A3Tests.cs` (8/8) and W6A 11/11, W2B 12/12, W6A.1 8/8, W6A.2 8/8. Changed expectations: version pins, W6A1 (prepare / story write moved), LifecycleTests (3 release paths in StartHost), W42BTests 26 (new PrepareTestCampaign signature).
- No in-game run.

### E. Limitations / risks
- Player spawn position of a skip-intro new game loaded on an index > 3 is untested ([Q]): stage 3's `first_mission` teleport does not run.
- Steps that need earlier progress (items, residence state, counters) start from the new-game baseline (Limited reasons shown).
- The in-world F10 status is a developer-only, explicitly opened text box (developer menu enabled), like `Debug.ShowOverlay`.

## W6A.2 — Menu pointer, developer join without code, story list cleanup — **BUILT — PENDING MANUAL QA**, 2026-11-17
Mod **0.26.2, protocol 37** (no wire change). Built on `6a32ddf` (W6A.1). Manual QA: `docs/TESTING.md` §51.

### A. Root causes (IL 1.27c)
- **Invisible pointer:** `MainMenu.Update` IL_0000 sets `Cursor.visible = false` every frame. The main-menu pointer is a software cursor: `Cooldhands.UICursorStandaloneInputModule` (on the EventSystem) moves the UI image `UICursorInputModule.m_cursor` from its own axis input (`UpdateModule` IL_004c..00b4) and hides the hardware pointer (IL_0000..0027). W6A.1 disables the EventSystem while a window is open (no click-through), so that image freezes under the IMGUI panel, while IMGUI hit-tests the hidden hardware pointer: clicks worked, nothing was visible.
- **Checkboxes under the story selector:** they were the 81 story-step rows themselves, drawn with `GUILayout.Toggle` (default IMGUI checkbox) in W6A.1. "14 story10 – Buy a basic lockpicking tool ..." is step 14's row. Each only set `_devStory` (the selected step); none touched skills, prerequisites, saves or test preparation. Function needed (step choice), presentation misleading -> replaced.

### B. Implementation
- `MultiplayerMenu.Ui.cs`: own pointer (procedural arrow texture, point-filtered, scaled with the screen height) drawn as the LAST IMGUI call at `Event.current.mousePosition` = the exact hover / click / text / scroll hit-test position, matrix restored first. While a window is open: the game's cursor image (`m_cursor` GameObject) is hidden, `Cursor.lockState` forced to None, `Cursor.visible` kept false (no second pointer). On close (button, key, scene change, shutdown): lockState / visibility restored, the game's cursor image re-shown and moved to the pointer position (`UICursorStandaloneInputModule.SetCursorPosition`), EventSystem re-enabled. The game's cursor is never drawn or reused by the menus.
- `MultiplayerMenu.Dev.cs`: plain area instead of `GUI.Window` (windows draw above later controls and would cover the pointer); story list = one selectable row per step (selected row highlighted); no join-code field; host view without code.
- Developer session key: `JoinAuth.DevTestKey(protocol)` (fixed, domain-separated) for the F10 test host and F10 test join only (`MenuRouting.SessionKey`, `Lifecycle.RequestDevJoin` = address + port). Normal F8 host / join keys and code validation unchanged. A developer client at a normal host fails authentication (`AuthFailed`, clear message); an F8 client with a code at a developer host fails too; routing (`JoinMismatch`) stays as the second check.

### C. Evidence
- `tools/build.ps1 -Test`: plugin 0 warnings; **ALL 42 SUITES PASSED** incl. new `tests/W6A2Tests.cs` (8/8: key separation over 2000 codes, request validation, real loopback handshakes: developer connect, no bypass of F8 hosts both ways, reconnect after client / host restart; glue, pointer, story list). W6A 11/11, W2B 12/12, W6A.1 8/8 (pin for the pointer call).
- No in-game run: pointer look / accuracy at several resolutions PENDING MANUAL QA.

### D. Limitations / risks
- The developer key is not a secret: while an F10 test host is open, anyone with the same mod version and the developer menu enabled who knows the address can join it (isolated test copy only). Normal F8 sessions keep code security.
- If the game's cursor module is absent (other build), only the mod pointer is drawn; the hardware pointer stays hidden by the original MainMenu.

## W6A.1 — Public F8 multiplayer menu + separate F10 developer menu — **BUILT — PENDING MANUAL QA**, 2026-11-17
Mod **0.26.1, protocol 37** (no wire change). Built on `3fd8db1` (W6A). Manual QA: `docs/TESTING.md` §50.

### A. Preserved (classified before the change)
- Session controller (`MultiplayerMenu.cs`: `Lifecycle`, host / client frames, save isolation `Prepare`, `ContinueOriginal`, `CancelHost` / `ReleaseTestIfDue`, join loading screen) VERIFIED in earlier QA - unchanged except the join-kind check and the input-block hand-over. Test-campaign preparation (`PrepareTestCampaign`, `SaveGuard.PrepareTestHostSave`, `DevTestMode` skills / money) moved unchanged into the developer partial.
- Before: the F8 window mixed normal Host / Join with "Testkampagne hosten"; F8 joins silently switched to the test sandbox when the host played the test campaign; clicks went through the window into the original main menu (DESIGN COMPROMISE, now fixed).

### B. Implementation
- `MultiplayerMenu.Ui.cs` (new): F8 = styled IMGUI panel (charcoal / graphite, amber accent, the game's main-menu font `MainMenu.currentProfileTxt.font` and click sound `MainMenu.audioClick`, 1080p-relative scale, 0.14 s fade). Tabs *Spiel hosten* / *Spiel beitreten*, hosting view (status chip, join code, copy, cancel), client view, error banner, footer with version / protocol / status. Original main-menu input (uGUI EventSystem) blocked while a window is open, handed to the join loading screen when it shows.
- `MultiplayerMenu.Dev.cs` (new): F10 developer window (plain IMGUI): Dev Host (test campaign + optional story step), Dev Join (test campaigns only), story selector 0-80 with support marks / reasons, scenario reset, technical status (cached 2x/s).
- `MultiplayerMenu.cs`: one `MenuPanel` instead of `_open`, `Hotkey` routing, `JoinKind` per join, `MenuRouting.JoinMismatch` after Welcome (before any sandbox is selected / armed) and on an armed re-join, public host / join refused in a test process, story-step application between test-copy preparation and the host session (refusal releases the copy).
- `src/Shared/MultiplayerLifecycle.cs`: `MenuPanel`, `JoinKind`, `MenuRouting` (Toggle, JoinMismatch, PublicHost / PublicJoin, DevReset, DevStoryRefusal, DevMenuAllowed). `SaveIsolation.ResetDestination`. `src/Shared/StoryCatalog.cs` (generated from `mission_catalog.json`): 81 steps, Supported / Limited / Unsupported with reasons.
- `Plugin.cs`: `Developer.EnableDeveloperMenu` (default **false**) and `Developer.DeveloperMenuKey` (F10; never equal to the F8 key).

### C. Story-step selection (research: `docs/research/STORY_SYSTEM.md` §8)
- The step is written as `Story` / `StoryBackup` into the armed, verified isolated copy only; the original `MainMenu.Continue` -> `StoryManager.BeginStory` -> `InitiateStory` runs that step's start effects once (the same path as loading any save at that step). Earlier steps are never replayed (items, completed tasks, debt deductions, counters come from the copy) - stated in the menu for every step.
- 16 steps refused (intro 0-2, chained items / heist scenes / jail 20, 27, 28, 35, 39, 42, 47, 52, 59, 73-75, free mode 80), each naming the step to select instead; 12 Limited (special start or copy-dependent counters / ending). Also refused: copy without a save, copy in free mode.
- Reset moves `<TS2MP>\testcampaign` aside (`testcampaign.reset-<time>`, never deleted) while nothing uses it; the next Dev Host copies the real save again.

### D. Evidence
- `tools/build.ps1 -Test`: plugin 0 warnings; **ALL 41 SUITES PASSED** incl. new `tests/W6A1Tests.cs` (8/8: hotkey matrix, join routing, gating, isolation order + reset, catalog vs mission_catalog.json, step application, menu safety scans, W6A / W2B regressions). Changed expectations: version pins, InteractionTests 15 (menu partials may draw), LifecycleTests 21 / 25 (window plumbing in Ui.cs, 4 release paths), W42BTests 26 (preparation in Dev.cs).
- No in-game run: look, font, focus, click blocking are PENDING MANUAL QA.

### E. Performance
- Closed: two key checks per frame. Open: IMGUI layout (~20 controls F8, ~100 rows F10), styles / textures built once per process, status strings cached; one EventSystem lookup per opening. No network traffic added.

### F. Open / risks
- The game font is taken from the main menu's profile text; if absent the Unity default font is used (logged `MENU look:`).
- A player who enabled the developer menu and hosted a test campaign must restart the game for a normal session (unchanged process-sticky isolation).
- Story steps are test scenarios on a copy, not authentic checkpoints: prior-step state comes from the copied save.

 — **BUILT — PENDING MANUAL TWO-PC QA**, 2026-11-17
Mod **0.26.0, protocol 37** (wire change: proposal `storyAdvance`, session state `story`). Both PCs need 0.26.0. Built on `35adae2` (W2B). Manual QA: `docs/TESTING.md` §49. Research / mission-system map: `docs/research/STORY_SYSTEM.md`.

### A. Preserved (classified before the change)
- W2B parcel codes (`ParcelSync`: discovery proposal, host apply, shared set, locker doors, parcel loot) IMPLEMENTED BUT UNVERIFIED (QA pending) - unchanged except the story restriction, which is now a fallback only (used when StorySync is not running).
- Campaign bootstrap (`CampaignBootstrap`: host `Story` key in the join snapshot), `WorldMirror` (`Story` key family HostWorld, not mirrored) - unchanged.
- Before W6A: Player 2's own triggers / polls advanced a private sandbox copy of the story (DEFECTIVE for a shared campaign, WORLD_SYNC_AUDIT K); W2B blocked only the note_103 path.

### B. Original (Cecil IL 1.27c)
- `StoryManager.AdvanceStory` = `if (isFreeMode) return; story++; InitiateStory()`; `InitiateStory` = HUD + stage-start effects (calls, tutorials, unlocks, jobs, debt, chase, teleport, home / jail skips in place); `BeginStory` = `Story` key + `InitiateStory`; no checkpoints, `Story` saved only if higher. 29 `AdvanceStory` call sites. note_103 (`story object 103 notka/pPlane3`) exists only during stage 18 `story14` and calls `AdvanceStory` when the current key is `story14`; `ReadNote.Start` hides it when its parcel was taken (`SPrefs >= 2`).

### C. Implementation
- `src/Shared/Story.cs`: `StoryTriggers` (verified trigger table; W6A: note_103 -> story14), `StoryAdvanceRequest` / `StoryState` codecs, `IStoryHost`, `StoryRules` (host decision, client-stripped stage-start flags). `WorldTime.cs`: `WorldHost.AdvanceStory` / `PublishStory` + `storyAdvance` dispatch. `WorldState.cs`: keys.
- `src/Plugin/StorySync.cs`: host publishes its live index (per-frame int compare, commit on change, only consistent states); Player 2: `AdvanceStory` prefix never runs the original, listed triggers (context from `ReadNote.BeginRead` prefix / postfix) are proposed (Busy retried <= 5), others logged once; follow = original `BeginStory` path (`story = host index`, `InitiateStory`, `SaveStory`) with `advance_if_home`, `advance_if_jail`, `police_chase_on_start`, `first_mission`, `deduct_debt` cleared for that call and restored; `ReadNote.Start` postfix keeps a parcel-hidden note while its step is current.
- `ParcelSync.cs`: W2B story suppression only when StorySync is not running. `Plugin.cs`: lifecycle, update, PERF line. `WorldSync.cs`: result hook 12.

### D. Evidence
- `tools/build.ps1 -Test`: plugin 0 warnings; **ALL 40 SUITES PASSED** incl. new `tests/W6ATests.cs` (11/11: P2 and P1 read note_103, exactly once / retransmission / replay, concurrent both orders, prerequisites + host-only start effects on real stage data 0..40, personal XP vs shared code / step, save / reload / reconnect / late join / disconnect, note visibility, unlisted triggers, glue scans). Changed expectations only: version pins (13 suites + package test), V161 protocol pin, W2B story messages + glue (fallback condition).
- Proves the host model, rules and glue structure only; no in-game run.

### E. Performance
- Per frame: one `story` int read (both roles); client + one registry head compare. Hooks: `AdvanceStory` prefix (one static check on the host), `ReadNote.BeginRead` / `Start` (once per read / note activation; path string built only for advancing notes). Follow: at most once per second while the index differs (normally once per story change). Traffic: <= 140 B proposal per Player-2 trigger, ~20 B `story` state per story change. FPS: no measurable impact expected; not measured in game.

### F. Open / risks
- Only note_103 / story14 is a supported Player-2 story action. All other Player-2 story triggers and polls now do nothing on Player 2 (before: private divergent copy). Player 2 still sees every host step. Next slices: `docs/research/STORY_SYSTEM.md` §6.
- Player 2's `SecurityCamera` route for story14 is not listed (camera state not shared).
- Direct `story++` paths on Player 2 (heist start, ending) are reset to the host index within 1 s; heists / ending need their own slice.
- Location-based steps (home / jail skips) follow the host's location only (original runs on the host).
- Player 2's debt display is not deducted by stage starts (host-only; W7).
- Trust boundary: the host cannot verify that Player 2 really read the note (as for minigames / W2B).

## W2B — Shared parcel lockers, codes & story clues — **BUILT — PENDING MANUAL TWO-PC QA**, 2026-11-17
Mod **0.25.0, protocol 36** (wire change: proposal `parcelCode`, session state `parcels`, region-object kind `ParcelLocker = 22` / registry `wobj22`). Both PCs need 0.25.0. Built on `bbfe919` (W2A). Manual QA: `docs/TESTING.md` §48. Research: `docs/research/PARCEL_SYSTEM.md`.

### A. Preserved (classified before the change)
- W4.2D shared parcel loot (`WorldLootSync`: one take, taker's inventory, host `mission_strings_to_set` / `parcel_strings_to_set` mutation) VERIFIED BY USER QA earlier - unchanged and reused for "each parcel once". `Player2Inventory`, `WalletSync` (shared balance, sales once) unchanged. Region-object registry (W4.2B..W2A) reused for locker doors.

### B. Original (Cecil IL + real scene files, 1.27c)
- 14 codes in MainScene `ParcelStorage`; discovery = `ReadNote.BeginRead` (addParcelCode) or `ItemID.HackedElectronic`; code check = `ParcelMinigame.PressNumberButton` (needs `discoveredOnMap`); `SPrefs` pref 0/1/2 via `parcel_strings_to_set` / `mission_strings_to_set` at the checkpoint; `ParcelLocker.wasOpened` runtime only. 12 code notes found, incl. the first story code note `note_103` (parcel1_madison, advanceStory story14).

### C. Implementation
- `src/Shared/Parcels.cs`: `ParcelCodeRequest`, `ParcelState` (sorted unique prefs, <= 20 codes / 982 B), `IParcelHost`, `ParcelRules` (original conditions). `WorldTime.cs`: `WorldHost.DiscoverParcel` / `PublishParcels` + `parcelCode` dispatch. `WorldState.cs`: keys.
- `src/Plugin/ParcelSync.cs`: hooks `ReadNote.BeginRead` / `ItemID.HackedElectronic` (originals run unchanged on the reader's PC); Player 2's new code proposed, Busy retried (<= 5); host applies the exact original mutation (note: `discoveredOnMap` + phone animation + `parcel_strings_to_set`; hack: queue only) and publishes its live `discoveredOnMap` set (2 s scan, publish on change). Every PC sets `discoveredOnMap = true` for shared codes (never false), silently after scene loads / joins, with the original "new code" animation for live changes.
- Story clue: Player 2's read of an `advanceStory` note clears `advanceStory` for that call only (restored in the postfix) - no private story step; the host's own read keeps the original step and condition.
- Locker doors: `ObjectKind.ParcelLocker` region kind (open terminal per epoch); capture `ParcelCode.OpenLocker` postfix; replica `WorldObjectBridge.OpenLocker` (both `wasOpened` flags + open sound; no statistic, no minigame).

### D. Evidence
- `tools/build.ps1 -Test`: plugin 0 warnings; **ALL 39 SUITES PASSED** incl. new `tests/W2BTests.cs` (12/12: first story note by P2, independent Hillville code by P1, maps / saves / travel / reconnect / reload, duplicates / replays, simultaneous discovery, hack path, invalid requests, story restriction, locker doors, parcel loot once, glue scans). Changed expectations only: version pins, W2A glue (apply order / census kind list).
- Proves the host model, rules and glue structure only; no in-game run.

### E. Performance
- Client: one field read + one registry head compare per frame. Host: one 14-entry bool scan every 2 s (no allocation unless the set changed). Hooks once per note read / hack / locker opening. Traffic: <= 50 B proposal per Player-2 discovery, <= 250 B `parcels` state per change (14 codes), one 19 B `objTxn` + `wobj22` page per locker opening. FPS: no measurable impact expected; not measured in game.

### F. Open / risks
- Shared story steps (e.g. note_103 -> story14) need shared missions (W6): only the host's own read advances the story.
- A host reload without saving loses unsaved discoveries (original rule); Player 2 keeps them until its next scene load.
- Trust boundary: the host cannot verify that Player 2 really read the note / hacked the item (as for minigames).
- [Q] Hacked-code items in game; `locker_myst` / `lockerMysterious` station sound (container lookup by hierarchy root).

## W2A — Shared destructible world objects — **USER-VERIFIED (two-PC QA, reported 2026-11-17); region-reload reset NOT TESTED**, 2026-11-17
Mod **0.24.0, protocol 35** (wire change: new region-object kind `Breakable = 26`, registry `wobj26[.page]`, carried by the existing `objTxn` / `objInit`). Both PCs need 0.24.0. Built on `5f5eecd` (H3). Manual QA: `docs/TESTING.md` §47.

### A. Preserved (classified before the change)
- Region-object registry, epochs, initializer, reconcile, door / furniture / lock / window paths (`WorldObjectSync`, `RegionStateBook`, `WorldObjectBridge`): IMPLEMENTED BUT UNVERIFIED for furniture, user-tested for doors / locks / windows - kept unchanged; breakables are one more kind on the same machinery (apply order locks -> windows -> breakables -> doors).

### B. Original mechanism (Cecil IL 1.27c, re-verified 2026-11-17)
- Only caller of `DestroyObject.Destroy_Thing` is `PlayerScript.CrowbarHit` IL_068c (tag `Destructible` / `DrinkBottle`); afterwards the actor's crowbar sound, shake, `MakeNoise += 0.75`, `brokeLoud` (IL_0691..IL_06eb, actor only, untouched).
- `Destroy_Thing`: one-shot `destroyed` guard; `FindGameObjectWithTag("Player")`; destroy own `BoxCollider` / `MeshCollider` + `AlertNPCs_DistanceBased(1)` (try/catch); activate `destroyed_objects` (+ detach); `Mission_Item.Mission_Complete` if `activate_mission_completion`; deactivate `normal_objects`. No save key.
- House 102: two independent components (`PLANK DESTROYABLE/plywood_001a`, `DESTROYABLE PLANKS/Destroy`; stage 2 switches off the blocking `Collider`) - two ids, two independent one-bit states. Census counts from the real scene files: Madison 64, Hillville 9, hideout 7 DestroyObject; 0 ambiguous.

### C. Implementation
- `WorldIdentity.cs`: census kind `Breakable = 26` (`DestroyObject`, static identity). `RegionState.cs`: `SupportedKind` + one-bit state (`BreakDestroyed`, terminal for the epoch: `CheckTransition` refuses destroyed -> intact), `WorldBreakRules.Decide` (apply) / `Gate` (prefix decision). Host book, epochs, catalog, restriction, rate limit, capacity: unchanged code.
- `WorldCensus.cs`: breakables shared (`Shared` = `ObjectStateRules.SupportedKind`); `activate_mission_completion` / `Mission_Item` breakables restricted for Player 2 (fail closed).
- `WorldObjectSync.cs`: Harmony **prefix** on `Destroy_Thing` (`AllowBreak`). Host: in-place commit, original runs in the same call only when Accepted (Unchanged = Player 2 won the race -> replica). Player 2: proposal, the swing breaks nothing until the host accepted (`_breakWait`), then the original runs once via the bypass (`ResumeBreak`: actor fragments, sound, NPC alert around Player 2). Further swings while waiting / on a committed object never run the original. Hook exception: Player 2 fails closed. Initializer reports locally broken objects; full reconcile applies committed breaks silently.
- `WorldObjectBridge.cs`: `Shatter` = `Destroy_Thing` IL_000b..IL_00d7 minus PlayerScript lookup, NPC alert and mission completion; silent mode stops the activated roots' AudioSource. `BreakOk` separate: missing DestroyObject members only disable breakables.

### D. Evidence
- `tools/build.ps1 -Test`: plugin 0 warnings; **ALL 38 SUITES PASSED** incl. new `tests/W2ATests.cs` (11/11: House 102 both stages / both players, furniture, exactly-once, retransmission, concurrent hits both orders, stale epoch / region / state / NPC op, late join silent, reload / disconnect reset, mission restriction, initializer, capacity + rate limit, glue scans). Updated only version pins (protocol 35 / 0.24.0) and W4.2D A2 (real scene-file census now includes DestroyObject: MadisonSt 711D4CF3/2575, PlayerHideout 4FB73DBB/81; MainScene unchanged).
- Proves the host model, rules and glue structure only; no in-game run.

### E. Performance
- Hot paths: none per frame. Prefix once per crowbar hit on a DestroyObject (dictionary lookups, one bool read). Host decision incl. registry page commit 3.0-3.7 us per object (offline, 64 objects). Reconcile: only changed `wobj26` pages parsed; full region-ready pass 64 / 9 / 7 objects once per visit. Census: one more `GetComponentsInChildren` type per scene load (once). Traffic: one 19 B `objTxn` proposal + one `wobj26` page delta (<= 804 B; 516 B with 64 broken) per break. GC: one small proposal + page buffer per break. FPS: no measurable impact expected; not measured in game.

### F. Open / risks
- [Q] Whether stage 2 can be hit through the intact plywood (original sensor reach) - the sync does not force an order (neither does the IL).
- Player 2's break shows after one host round trip (fragments + alert delayed by the RTT); the crowbar swing sound / noise play at once (original, after `Destroy_Thing`).
- Mission-completing breakables (e.g. House 101 AC): Player 2 refused (nothing happens); the host keeps the original incl. its own `Mission_Complete`, replicated to Player 2 without mission effect (same rule as story locks).
- Late-join replica fragments start from their authored pose (fall / settle locally); debris positions may differ between PCs (local physics, presentation only).

## H3 — Heavy loot sale integrity + Ranger rear hatch sync — **BUILT — PENDING MANUAL TWO-PC QA**, 2026-11-17
Mod **0.23.0, protocol 34** (wire change: `heavyTxn` ops Sell = 7 / Unsell = 8; `vdoor` mask v2). Both PCs need 0.23.0. Built on `63dadf8` (S1). Manual QA: `docs/TESTING.md` §46.

### A. Heavy sale - root cause (evidence: host `LogOutput (2).log`, ilspycmd 1.27c)
- Original: `Inventory.OpenShop` marks heavy objects in the `HeavyShopTrigger` sensor (`ItemID.heavy_in_shop` / `heavyAmountInShop`); `Inventory.Sell_Item_NewSystem` adds the value to `PlayerScript.moneyAm`, then `FindHeavyInShopAndDestroy` destroys the first sensor object of that item. No mod hook existed on this path.
- In a session the sale destroyed only the seller's copy. `HeavySync.SimFrame` then sent `Release ... (object destroyed)`; `HeavyBook.Release` kept the record Placed at its pose, so the other PC kept the TV and the seller's `HeavySync.Get` -> `HeavyCargoSync.SyntheticObject` re-created the cargo object from the record (log: `Release Hideout:cargo 801C0001 lease 11 (object destroyed) -> Accepted`, CARGO `spawned` 2 -> 11, shared balance +298 per sale on both PCs). Classification of the touched systems: HeavySync / HeavyCargoSync leases, drops, cargo = IMPLEMENTED BUT UNVERIFIED, kept unchanged; the missing sale consumption = DEFECTIVE (fixed). WalletSync money flow = kept (Player-2 sale money still travels in the p2report, `MoneyPolicy.Count`).

### B. Heavy sale - fix
- `HeavyBook.Sell` (host, `src/Shared/HeavyItems.cs`): consumes the record once (first committed wins): cargo object -> record deleted (its synthetic object is removed on both PCs, never back in a car); census object -> `Removed` (hidden; original region reload restores it). Requires a resting object (or one the seller itself simulates), the seller's view of the record lease (0 = untouched census object, host catalog check for Player 2). Repeated / concurrent / stale / replayed sales -> Stale; moving under the other player -> Busy; carried -> Stale.
- `HeavySaleSync.cs` (partial `HeavySync`): `Inventory.Sell_Item_NewSystem(bool)` prefix on both roles, target resolved with the original selection rule. Host: decided in place, then the original sale runs once (money on the shared balance, original destroy / XP / story). Client: original refused, `heavyTxn Sell` proposal; on Accepted the original runs exactly once if the same item / object is still selected (`WalletSync.CountNow` sends the money report at once); otherwise `Unsell` returns the object (no money paid; host undo window 10 s, seller only, nothing changed since). A pending sale keeps its object shown (`Reconcile` hold). Untracked heavy objects: host original only, Player 2 refused. A listed heavy item whose object is gone is refused in a session.

### C. Ranger rear hatch
- Original component: plain `Door` (`isCarDoor`, `openRotation` -114.5) on `PLAYER CAR/.../Car04_Body/Car04_Door_Back/Car04_Door_Back_LOD0` (MainScene scan). No `CarController` field references it; `VanDoor` / `VanDoorTrigger` exist only as scripts and are instantiated in no 1.27c scene. Existing `vdoor` covered only `car_door_L/R` (DEFECTIVE for the hatch, side doors kept).
- `VehicleDoors.Count` 3 (door 2 = hatch, open bits 0-2, slow bits 3-5); `VehicleSync.FindHatch` binds the only other `isCarDoor` Door child once per car binding; the existing replica (quick / slow / fast finish, moving-car rule, region reset) drives it. `CloseDoorsLocal` (entry close) stays L/R only like the original.

### D. Evidence
- `tools/build.ps1 -Test`: plugin 0 warnings; **ALL 37 SUITES PASSED** incl. new `tests/H3Tests.cs` (11/11: double / concurrent / stale / replayed sales, Player 1/2, cargo, undo, reconnect / reload, hatch sync, glue scans). Updated expectations only where the wire changed: H1 op 7, InteractionTests / HandoffTests door masks, version pins.
- Proves the host model and glue structure only; no in-game run.

### E. Performance
- Hot paths: none per frame except a null check (`SaleFrame`); sale prefix once per sale click (field reads, one `FindGameObjectWithTag`, one sensor list walk); host decision measured 0.58 us incl. registry commit (offline). `FindHatch` once per car binding. Traffic: one 35 B proposal + one `wheavy` update per sale; `vdoor` unchanged size (1 B). FPS impact: not measured in game (expected none).

### F. Open
- A census heavy object sold on one PC stays listed (hidden) in the other PC's already open sale screen; clicking it does nothing. Region reload restores sold scene heavy objects like the original reload (single-player rule).
- Disconnect between a Player-2 grant and its original sale: the object is consumed without money (no duplication).

## S1 — Shared sleep control — **USER-VERIFIED (two-PC QA, reported 2026-11-17)**, 2026-11-16
Mod **0.22.1, protocol 33 (wire unchanged; no new keys)**. Both PCs need 0.22.1. Built on `cbb4e43` (V1.4.1). Manual QA: `docs/TESTING.md` §45.

### A. Classification of the existing sleep sync (kept)
- `SleepHooks` (`GameAccess.cs`: PassStart / StopIt / passingTime edge), `SleepTransaction`, `sleepStart` / `sleep` proposals, `WorldHost` Active sleep + `Busy`, region clocks, M3.1.2 time-lapse, catch-up stepping: IMPLEMENTED BUT UNVERIFIED in two-PC QA, logic correct - unchanged.
- `SleepPresenter` (M4.3.3 original PassTime presentation for the other player, `sleepShow` event): kept. **DEFECTIVE** parts found:
  1. The observer could cancel the shared presentation with the original controls: `PassTime.Update` Esc -> `StopIt` / `QuitIt` (and the time-passing / picker buttons). On a host observer this also stopped the region clock's fast-forward while the client still slept (client then corrected backwards).
  2. The observer finished independently when its own PassTime reached the target before the sleeper's end.
  3. A client cancel below `SleepTransaction.MinAdvance` (0.05 h) sent nothing: the host kept the transaction (up to 40 s) and a host observer fast-forwarded the region clock to the target although the sleeper had cancelled.
  4. A temporarily busy observer (paused, menu, own picker open, driving a moving car) was never presented the sleep (one attempt per event).
  5. Simultaneous host + client sleep in one region (race): `SleepShowFrame` alternated the event per frame (new event id each frame). Nothing stopped the second player's own PassStart while the other one slept there (client: local fast-forward then snap back; host: two sleeps on one region clock).
  6. Client observer disconnect left the presentation running until its own target / 120 s timeout; a reconnect never re-presented the running sleep.

### B. Changes (original PassTime IL 1.27c, ilspycmd)
- **Control gate** (`SleepPresenter.InstallControlGate`, both roles): transpiler on `PassTime.Update` (`SleepControlIL.Rewrite`): the single `Input.GetKeyDown(Escape)` read -> `ObserverKeyDown` (false while presenting, logged once per event); the survival `StopIt` before it -> `RuleStopIt` (the game's own rule, kept). Applied only on the exact verified pattern (1 key read, 1 StopIt before it; verified on the real assembly by `RedirectTest`: 158 -> 158 instructions). Prefixes `StopIt` / `QuitIt`: refused while presenting unless the mod calls them (`_own`) or the survival rule runs. Without a presentation every control is original (the sleeper is never gated).
- **Hold**: observer at the target first -> presentation held (original time-passing panel re-shown, picker hidden, clock stopped at the target) until the sleeper's end (host: `StopAtHours` from the `sleep` completion, or Active gone; client: `sleepShow` inactive) or `SleepControl.HoldMaxSeconds` (8 s).
- **Own sleep refused** (`PassStart` prefix + `WorldSync.OwnSleepBlocked`): while the other player's committed sleep runs in this region (host: accepted Active there; both: `sleepShow` of the region active by the other slot) the local PassStart takes the original refusal path (warning key `you_cant_sleep`, picker stays open). Exact ties: host decides via `sleepStart` -> `Busy` (existing).
- **One event per region** (`WorldHost.UpdateSleepShows`, moved from `WorldSync.SleepShowFrame`): an accepted client sleep keeps its event if the host also sleeps there (lost race): no per-frame commits.
- **Short cancel**: the client reports every started end (`SleepControl.ReportEnd`, payload advance >= 0.001 h); the host releases the transaction and commits nothing below `MinAdvance` when not watched (watched: `StopAtHours` ends the host presentation).
- **Busy retry** (`SleepShowFollower`): client and host retry the presentation of a running sleep every 0.5 s (reason logged on change); the host makes itself authoritative (`SetWatching(true)`) when its late presentation starts and a running day-speed time-lapse hands over without resetting the day length. A moving car the observer drives is never interrupted (TryStart refuses, retried when it stops).
- **Disconnect**: client stops the presentation and re-adopts; `_follow.Reset()` re-presents a still running sleep after reconnect (snapshot). Host: sleeper disconnect drops Active -> presentation stops (existing).

### C. Files
New `src/Plugin/SleepControlIL.cs`, `tests/S1Tests.cs`. Changed `src/Plugin/SleepPresenter.cs`, `src/Plugin/WorldSync.cs`, `src/Shared/Player2Inventory.cs` (`SleepControl`, `SleepCall`, `ObserverAtTarget`, `SleepShowFollower`), `src/Shared/WorldTime.cs` (`UpdateSleepShows`, short cancel), `src/Shared/Protocol.cs` (0.22.1), `tools/build.ps1` (S1 suite; RedirectTest compiles `SleepControlIL.cs`), `tests/RedirectTest.cs` (PassTime IL check), `tests/InteractionTests.cs` (`you_cant_sleep` allowed: original key), version pins.

### D. Tests / performance
`tools/build.ps1 -Test`: **ALL 36 SUITES PASSED** (705 PASS lines, 0 FAIL; S1 12/12; RedirectTest S1 IL PASS). Offline only, no game started. Hot paths: `PassTime.Update` +1 static call per frame (`ObserverKeyDown`: one field read + the original key read); `PassStart` prefix one registry lookup per PassStart click; presentation retry <= 2 `TryStart` per second only while the other player's sleep runs and this player is busy (cheap checks first, `FindObjectsOfTypeAll` only after them). No allocations per frame. Network: no new keys; +1 x 8 B `sleep` proposal per very short client cancel (previously none). FPS not measured.

### E. Risks / limitations
- Survival mode: the game's own energy rule (>= 125) can still stop the observer's PassTime (kept deliberately; blocking it would spam the original warning every frame). The presentation then holds; a host observer's region clock stops fast-forwarding and the client sleeper is corrected afterwards.
- Hold limit 8 s: a sleeper's end delayed longer (packet loss) ends the observer's presentation by itself (logged `sleeper's end not received`); clocks still follow the host.
- The PassStart refusal relies on the committed `sleepStart` / `sleepShow`; within one round trip both players can press Start - the host returns `Busy` to the client (existing re-adopt path, client snaps back after its local fast-forward).
- If the 1.27c `PassTime.Update` IL pattern differs, the Esc gate is not applied (logged `SLEEP_CONTROL ... gate: esc=.. rule=..`); the button prefixes still apply.

## V1.4.1 — First-arrival hideout main spot + Player-2 medkit — **USER-VERIFIED (two-PC QA, 2026-11-16); Ranger rear hatch: not synchronized at the time (fixed in H3)**, 2026-11-16
Mod **0.22.0, protocol 33** (new proposal `medkitUse`, new state `medkit`). Both PCs need 0.22.0. Built on `841fe9e` (V1.4 follow-up). Manual QA: `docs/TESTING.md` §44.

### A. Hideout parking (change of the V1.4 rule)
- `HideoutLayout.Plan` (`src/Shared/Travel.cs`): an arriving real car without a committed hideout pose takes **`SpawnHideoutCar` first, whichever car it is** (V1.4: identity spot, Ranger main / Shadowhawk second), else `secondCarHideoutPos`. Proxies keep their identity preference and are planned after the real cars, so the other car's AwayProxy yields to the second spot. Both cars keep their travel proxy while away (presentation rules unchanged).
- Arrangeable cars **with a committed hideout pose go first** (then lowest id): a car that settled earlier keeps its place on a PC that just loaded, before the poseless new arrival claims a spot (the host commits hideout poses of settled cars continuously, `ParkPolicy` / `IngestRemote` -> `vpark`). Without this the first arrival lost the main spot on the second arriver's PC (found by V14 test 14).
- **Proxies hold while a car in the hideout moves** (`Plan(..., holdProxies)`, `anyMoving` in `VehicleHideoutLayout.LayoutFrame`): no proxy jump while someone drives off or past; the next pass after it stopped decides (same function on both PCs).
- Unchanged: settled / driven / seated cars never moved, committed poses kept, no park pose written for a proxy, collision clearance 3.5 m.

### B. Player-2 medkit (verified IL 1.27c, ilspycmd)
- Original: `Medkit.Start` destroys the object when `SPrefs Medkit == 1` (one key for both cars' medkits). `Medkit.Update` (2 s) tags it `Medkit` only while `myCar.car_door_R.isOpen || (myCar.is_sitting_inside && !engine_running)`. `PlayerScript.Update` IL_729c: tag `Medkit` + E -> `isBleeding` ? IL_72f0 `Heal()`, `healSound.Play()`, `Object.Destroy(medkit)`, `SPrefs.SetInt("Medkit", 1)` : warning `not_bleeding`. `Heal()` has exactly one call site in `PlayerScript` (IL_72f1).
- Bridge: one transpiler (`MedkitIL.Rewrite`) replaces exactly IL_72f0..IL_7328 by `ldarg.0; ldloca.s <hit>; call MedkitSync.OriginalUse`. Tag branch, highlight, E, bleeding check and warning stay original. Verified on the real `Assembly-CSharp.dll` by `RedirectTest` (1 site, 11072 -> 11060 instructions). Pattern not found exactly once -> feature disabled, method unpatched (logged).
- Host / no session: the hook runs the replaced sequence unchanged, then commits `medkit` (used, car, by). Client: the use is the proposal `medkitUse` (arg = car id); `WorldHost.UseMedkit` decides (`MedkitRules.Decide`: unknown car Invalid, already used Stale, car region != requester region NotAuthorized = travel proxy, host loading Busy) and applies on the host (original key + removal) in one step; accepted -> the same original sequence runs on the client. `ProposalGate` caches a retransmission -> exactly once.
- Committed `medkit` used -> both PCs remove every medkit object (`FindObjectsOfType` on that change only; the original `Medkit.Start` rule for key 1); the client sandbox key follows the host. **DESIGN DECISION:** the original removes only the used object until the next load (the other car's medkit stays usable once more in that scene); here both go at once, so the medkit is single use per save on both PCs as the persistent key says.
- Passenger seat (`PassengerInteraction.Seated` -> `SeatAction.UseMedkit`): first person, the original 2.25 m ray on the medkit, reachable when the original rule tags it on this PC (right door open) **or** the car's engine is off (`MedkitRules.SeatReachable`, host-committed fleet flag; the original seated-driver rule). Then the original bleeding check / `not_bleeding` warning and the same use path. Not reachable -> nothing happens (as before).
- Travel proxies: no medkit interaction (use refused locally and by the host; `Medkit.Update` postfix keeps a proxy's medkit `Untagged`, so no prompt).

### C. Files
New `src/Shared/Medkit.cs`, `src/Plugin/MedkitSync.cs`, `src/Plugin/MedkitIL.cs`. Changed `src/Shared/Travel.cs`, `src/Plugin/VehicleHideoutLayout.cs`, `src/Shared/WorldTime.cs` (`UseMedkit`, `PublishMedkit`, dispatch), `src/Shared/WorldState.cs` (keys), `src/Shared/Vehicles.cs` (`SeatAction.UseMedkit`, `SeatProbe.MedkitReachable`), `src/Plugin/VehicleSync.cs` (seat case, medkit object), `src/Plugin/VehicleShopSync.cs` (`CarOf`, `EngineOn`), `src/Plugin/WorldSync.cs` (`ProposalResultHook10`), `src/Plugin/Plugin.cs`, `src/Shared/Protocol.cs`, `tools/build.ps1` (RedirectTest compiles `MedkitIL.cs`), tests `V14Tests.cs` (8, 13 reworked; 14-18 new), `RedirectTest.cs`, version pins.

### D. Tests / performance
`tools/build.ps1 -Test`: **ALL 35 SUITES PASSED** (V14 18/18; RedirectTest medkit IL PASS). Offline only. Cost: medkit - no per-frame work except one float compare per medkit object in the `Medkit.Update` postfix (2 objects) and a registry head compare; `FindObjectsOfType` only on a committed change. Network: 1 B proposal per use, 4 B state per change. Layout: unchanged cost (one bool more). FPS not measured.

### E. Remaining risks
- Medkit reach from the passenger seat is a rule (right door open or engine off), not a measured arm reach; the 2.25 m original ray must also hit the medkit collider from the seat — unverified per car in game.
- The heal sound is on the medkit object (`Medkit.healSound`), destroyed in the same frame like the original; audibility is the original's.
- Two players pressing E on the medkit at the same moment: the host decides; the loser's PC gets Stale (no heal, medkit removed by the commit).
- Layout: a proxy may move once when a car stops (after holding); still a single jump, never during driving.

## V1.4 — Hideout vehicle overlap, parking and missing vehicle visuals — **BUILT — PENDING MANUAL TWO-PC QA**, 2026-11-16
Mod **0.21.3, protocol 32 (wire unchanged)**. Both PCs need 0.21.3 (0.21.2 = first V1.4 build, superseded by the follow-up in G). Built on `b65ca51` (W1.1, confirmed in game). Manual QA: `docs/TESTING.md` §43.

### A. Evidence
- The two supplied logs (`LogOutput(20261116-014155).log`, `LogOutput.log(20261116-014155).1`) were not found by the first V1.4 build (later located, see G); that analysis used the quoted lines (client `VEHICLE_BIND … van:MUSTANG#2(locked)(active)`, Ranger `Hidden -> AwayProxy (kind=0 @AutoShop parked)`, Shadowhawk `Hidden -> Real (@Hideout reserved holder=P2)`; host Shadowhawk `ParkedOther`, Ranger `AwayProxy`), the original IL and the scene data.
- Original (ilspycmd 1.27c): `VehiclesManager.InitiateMainCar` deactivates both cars, activates `CurrentCar`; at the hideout the other car is also activated at `secondCarHideoutPos` (if `VanBought == 1`, or always when `CurrentCar == 1`). `GameManager.Start` (hideout) then moves `GameManager.Car` (= the current car) to `SpawnHideoutCar` with yaw `CarController.rotY_hideout`. Scene scan level1: `SpawnCarHideout` (-97.72, 76.43, -169.62), `Second Car Hideout Position` (-109.80, 76.41, -168.81): ~12 m apart.
- `LocalCar.Placed = lc.Active` is correct: `InitiateMainCar` only ever activates a car at one of the two original spots (it deactivates both first). `PlaceNewHideoutCar` is skipped only for such cars. No mod code disables renderers or child objects of the cars (scan of VehicleSync / VehicleShopSync / CarBox / cargo).

### B. Root cause
| # | Finding | Effect | Verdict |
|---|---|---|---|
| 1 | Each PC's original places the cars by **its own** `CurrentCar` (the car that PC last drove). After independent trips: host `CurrentCar 0` → Ranger at the main spot; Player 2 `CurrentCar 1` (client log: van active although locked in the sandbox) → Shadowhawk at the main spot, Ranger at the second spot | the two PCs disagree which car stands where | DESIGN GAP (multiplayer adds two sources of truth) |
| 2 | The host's Ranger `AwayProxy` kept the host's main spot; the Shadowhawk `ParkedOther` followed Player 2's pose (main spot) onto it. `KeepClearOfOtherCars` ran once, when the proxy appeared, and only against cars already there | **two cars on one spot on the host** | DEFECTIVE |
| 3 | Player 2 showed the Ranger proxy at the second spot, Player 1 at the main spot — where Player 2 sees the Shadowhawk | "Ranger missing" for Player 2 at the spot where Player 1 sees it (positional inconsistency, not hidden renderers — unverified in game, now logged) | DEFECTIVE |
| 4 | Two real cars arriving: each holder's own car at its main spot → both at the main spot | overlap with two real cars | DEFECTIVE |
| 5 | A Real car already activated by the original ignored its committed hideout pose (only `Activate` of an inactive object applied it) | a car parked in the hideout was reset to an original spot after every reload | INCOMPLETE |

### C. Fix — rules
- `HideoutLayout.Plan` (`src/Shared/Travel.cs`, pure) from shared data only (identity, committed hideout poses, settled poses of cars present), never `CurrentCar`: Fixed cars (driven/moving excluded; a Real car already arranged in this scene; an observed car following its holder's snapshots) are obstacles → arrangeable cars present (own Real car on arrival, observed car before snapshots), lowest id first: committed hideout pose if clear, else identity spot (**Ranger = `SpawnHideoutCar`, other = `secondCarHideoutPos`**), else the other original spot, else stays → travel proxies, lowest id first: identity spot, else the other spot, else stays. Clear = 3.5 m horizontal. No invented coordinates.
- `VehicleHideoutLayout.cs` (partial `VehicleSync`): runs after every reconcile in the hideout and ≤ 1 Hz for settled poses; original rotations (`rotY_hideout` like `GameManager.Start`, `secondCarHideoutPos.rotation`); a Real car is arranged once per scene and never while driven / moving or with the player on the target; a handoff in place is never rearranged; a moving observed car is no obstacle (a proxy reacts only after it settles); a proxy moved onto the player starts non-solid (`GhostIfAroundPlayer`). Never writes a park pose / record / proposal; the Real car's new pose reaches the other PC through the existing snapshots / `vpark`.
- `KeepClearOfOtherCars` removed (superseded). `PlaceNewHideoutCar` kept as the initial valid pose of an object the original left inactive.
- Diagnostics `VEHICLE_HIDEOUT_LAYOUT` per car (record region + holder, presentation, role, root active, renderers on/total, pos, yaw, spot, park pose validity/region, overlap) on scene bind / change, `corrected … (reason)` per move; `VEHICLE_STATS … hideoutLayout passes/moves`.

### D. Files
New `src/Plugin/VehicleHideoutLayout.cs`, `tests/V14Tests.cs` (suite 35). Changed `src/Shared/Travel.cs` (`LayoutRole`, `LayoutChoice`, `LayoutCar`, `LayoutResult`, `HideoutLayout`), `src/Plugin/VehicleSync.cs` (`LocalCar.Arranged`, layout call, handoff mark, KeepClear removed), `src/Plugin/VehicleShopSync.cs` (stats), `src/Shared/Protocol.cs` (0.21.2), `tools/build.ps1`, `tests/V12Tests.cs` (proxy-spot pin), version pins.

### E. Tests / performance
`tools/build.ps1 -Test`: **ALL 35 SUITES PASSED**; V14 12/12 with a two-PC model of the original hideout load: reported sequence, root cause reproduced without the layout, reversed roles, two real cars, three arrival orders, all four `CurrentCar` combinations, transitions Real↔AwayProxy / AwayProxy→ParkedOther / handoff, persistence + conflicting poses, never while driven, determinism. Offline tests do not prove the in-game result. Cost: ≤ 1 pass per second in the hideout over ≤ 2 cars (distance compares, reused lists, no scene search, no allocation except the change-signature string); renderer counting only when logging. No network change. FPS not measured.

### F. Remaining risks
- Whether Player 2 also saw hidden renderers cannot be proven from the 0.21.1 logs (no renderer logging then); no mod code disables car renderers, and the new log line reports root + renderer state.
- The layout may move a frozen proxy (or an observed car before its first snapshot) once when the obstacles settle — a single visible jump, no physics.
- If both original spots are blocked, a proxy stays where it is (logged as overlap).

### G. Follow-up review (0.21.3)
- **Logs located** on the development PC (`<game>\BepInEx\LogOutput.log` host, `LogOutput.log.1` client, last written 02:41 local = `20261116-014155` UTC; mod 0.21.1, protocol 32). They confirm B1–B3: host after the return `VEHICLE_BIND firstCar(active) van(active)` (host `CurrentCar 0`: Ranger at the main spot) → Ranger `AwayProxy`, Shadowhawk `ParkedOther` (follows Player 2); client `VEHICLE_BIND firstCar(active) van(locked)(active)` (client `CurrentCar 1`: Shadowhawk main, Ranger second) → Ranger `AwayProxy`, Shadowhawk `Real`. No overlap / relocation line (W1 `KeepClearOfOtherCars` never fired: it ran before the observed Shadowhawk received Player 2's pose). The Ranger was a proxy on both PCs, never a second real car.
- **Defect found in the first V1.4 build (0.21.2):** a Real car with the local driver seated before its arrangement was dropped from the plan (not an obstacle → a proxy could be placed on it) and stayed un-arranged → after the driver parked elsewhere and got out it was moved to its identity spot (unwanted relocation). The holder also ignored its own stopped, seated car while the other PC's observer counts it as an obstacle (`Remote.Stopped`) → proxy spots could differ between the PCs.
- **Fix** (`VehicleHideoutLayout.LayoutFrame`): seated or moving → `Arranged = true` (driver's place, never repositioned, logged once); moving → still not an obstacle; stopped with the driver seated → `Fixed` obstacle (same rule as the observer). V14 test 13; all 35 suites pass.

## W1.1 — Player-2-initiated hideout renovation reload on Player 1 — **VERIFIED IN GAME BY THE USER (two PCs, reported in the V1.4 prompt)**, 2026-11-16
Mod **0.21.1, protocol 32 (wire unchanged)**. Both PCs need 0.21.1. Built on `5dce0db` (W1). Manual QA: `docs/TESTING.md` §42.

### A. Evidence reconciliation (supplied host log `LogOutput (1).log`, header `TS2 Multiplayer 0.16.0`)
- The one Player-2 reload renovation in that log (AudioUpgrade, line 354) **did** rebuild Player 1's hideout: `SelectHideout` → MainScene + PlayerHideout reloaded, and the next scene bind did **not** trigger a second rebuild — so the keys read by the new scene already contained `AudioUpgrade` (the `SelectHideout` save writes `parcel_strings_to_set`, `SaveGame.SaveGameNewSystem`, ilspycmd decompile lines 255–260). In that instance invocation, native loading (LoadWait is the same call the original `BuyAddition` makes) and the rebuilt state were all correct.
- The log contains no failing instance; the unreliable cases are therefore paths the log does not exercise. Verified original facts: `HouseRenovator.BuyAddition / BuyRepairs` → `SPrefs` key + `GM.SelectHideout()` (identical call to ours); `SelectHideout` → `SaveGameNewSystem` → `LoadWait` (`disablesound = true`, `LoadPanel.Play("ShowLoad")`, MainScene reload); `EnableDisablePref` / `CheckRenovations` read the keys only in `Start`; `GameManager.disablesound` is set only by `LoadWait`, `LoadCheckpoint` and the story ending and never cleared on that GameManager.
- Log line 1370: the host's own `BuyGarage` was re-presented as "garage bought by the other player" (harmless double swap, misleading log).

### B. Root causes (W1 `HideoutSync`)
| # | Defect | Effect | Verdict |
|---|---|---|---|
| 1 | Deferred rebuild retry lost: `Update` cleared `_retry` on any registry head change; `Present` then returned at `now < _nextReloadTry` without re-arming | after one deferral (car, carrying, caught, menu, loading) any commit inside the 1 s window (e.g. the region-owner / vehicle commits around Player 2's own reload - inferred, not seen in the supplied log) consumed the retry; the quiet hideout registry then never re-ran it → **"travel away and back"** | DEFECTIVE → fixed |
| 2 | `_reloadGm` "rebuilt once per GameManager" marker set for purchases that never reload (client wallpaper / garage `OnProposalResult`), a refused "too poor" host click, and a `SelectHideout` the travel hook did not run | the other player's later renovation was never rebuilt in that scene | DEFECTIVE → replaced |
| 3 | Host applied a Player-2 purchase while its own scene was being left (`TryState`/`TryBalance` only needed a GameManager) | key queued into a GameManager whose checkpoint was already written → purchase lost on the next bind while charged | HIGH-RISK → Busy |
| 4 | Busy list missed the seated mod passenger and passing time (sleep) | rebuild could cut into a passenger seat / sleep | INCOMPLETE → added |
| 5 | Own garage / wallpaper purchase re-presented | double swap / CheckAll + wrong log | DEFECTIVE → fixed |

### C. Fix
- `src/Shared/Hideout.cs` `HideoutRebuild` (pure, tested): scene bind → `Bound(keys)` (verdict of our last rebuild: APPLIED / MISSING); `Decide(committed, inHideout, ownPending, leaving, busy, now)` → None / Wait (1 s retry, survives unrelated commits) / Rebuild; `Invoked(target, loadStarted)`. Leaving = `GameManager.disablesound` (a native load is already under way: own purchase, travel, caught, earlier rebuild). A started rebuild whose next scene still lacks the state is never repeated for that state (no loop); a call the original does not start is retried at most 3 times per scene.
- `HideoutSync`: `Present` uses the planner; `Busy()` = scene loading, in a car, seated as passenger (`PlayerSync.LocalSeated`), carrying, caught, travel menu (`openedTownSelection` or `TownSelectObj` active), passing time (`passingTimeOn` / `SleepPresenter.Observing`); after `SelectHideout` the load start is verified via `disablesound`; host `TryBalance` / `Apply` refuse while the host scene is not loaded or is being left (Decide → Busy, nothing charged); `NoteOwnPresentation` after an own original purchase. Purchase transaction logic unchanged.
- Logs (event-driven, never per frame): `HIDEOUT_REBUILD invoke …` → `native loading screen presented …` / `did not start …` → at the next bind `scene reloaded and built with … renovation applied (scene: AudioUpgrade shown, …)` (the original `EnableDisablePref` objects, one lookup per reload) or `MISSING`; `waits (reason)` once per reason / every 30th retry; `HIDEOUT_STATS … rebuilds req/started/notStarted/applied/missing/waits`, `hostLoadingBusy`.

### D. Files
`src/Shared/Hideout.cs` (`RebuildStep`, `HideoutRebuild`), `src/Plugin/HideoutSync.cs`, `src/Plugin/Plugin.cs` (PlayerSync passed), `src/Shared/Protocol.cs` (0.21.1), `tests/W1Tests.cs` (tests 14–20, 09/10/12 updated), version pins in 8 suites + `tests/package-test.ps1`.

### E. Tests / performance
`tools/build.ps1 -Test`: **ALL 34 SUITES PASSED**; W1 suite 20/20 (both buyer directions × AudioUpgrade / AntiTheft / CatStuff / LoreBooks / repairs, observer in / out of the hideout, 7 busy states with the retry surviving an unrelated commit, stale-marker cases, no-loop cases, host transition Busy, reconnect / restart). Offline tests do not prove the in-game visual result. Hot path unchanged in kind: per frame two reference compares + head revision + (while a rebuild is held back) one time compare; the planner runs only on a state change or at the 1 Hz retry; `FindObjectsOfType(EnableDisablePref)` once per reload after our own rebuild. No network change, no per-frame allocation. FPS not measured.

### F. Remaining risks
- The supplied log's 0.16.0 header means the build behind the report is not certain; if the 0.21.1 logs show `scene reloaded … applied` but Player 1 still sees no change, the visual layer (objects outside `EnableDisablePref`) needs a new look.
- `disablesound` as "leaving" relies on the original never clearing it (verified for 1.27c only).
- A Player-2 purchase during the host's load is refused (Busy) — the click must be repeated.

## W1 — Shared hideout purchases, renovations & scene synchronization — **BUILT — PENDING MANUAL TWO-PC QA**, 2026-11-15
Mod **0.21.0, protocol 32** (client proposal `hbuy` 3 B, host-committed state `hideout` 8 B). Both PCs need 0.21.0. Built on `6826735` (V1.2, confirmed in game by the user). Manual QA: `docs/TESTING.md` §41.

### A. Original mechanisms (verified: ilspycmd 1.27c + scene scans level1 MainScene / level4 PlayerHideout, read-only)
| Purchase | Original path | Price | Key / timing | Scene effect |
|---|---|---|---|---|
| Garage | hideout trigger tag `BuyGarage` → `Tutorial.OpenBuyGarage` (button if money ≥ 8000) → `Inventory.BuyGarage` → `Garage.BoughtSeq` | 8000 | `mission_strings_to_set` "garage" → saved as **2** at the next `SaveGameNewSystem`; `GM.boughtGarage` | live swap `garageDisable` off / `garageEnable` on (walls, gate, colliders, entrance, porch, lamps, laptop), `RefreshLightObjects`, 4 s buy animation with camera lock (buyer); `Garage.Start` reads `garage >= 1` |
| Home additions | hideout computer (`SCENE OBJECTS/HIDEOUT/COMPUTER`) → MainScene `HouseRenovator.BuyAddition` | AudioUpgrade 1000, AntiTheft 1500, CatStuff 1500, LoreBooks 1500 (scene data) | `SPrefs.SetInt(pref, 1)` at once, then **`GM.SelectHideout()`** (save + reload) | `EnableDisablePref` ×4 (radio, cams, compendium, cat stuff), `CatAI.Start`, `HeavyItemsShed.LoadItems` — Start only |
| House repairs | `HouseRenovator.BuyRepairs` | 2500 | `HouseRepairs = 1` at once, then **`GM.SelectHideout()`**, achievement `UPGRADE_HOUSE` | `CheckRenovations` ×67 swaps / materials — Start (and `CheckAll`) |
| Wallpapers / floors | `HouseRenovator.SetWallpaperBedroom` (5 settings) | 50 per change | `WallpaperBedroom`, `FloorBedroom`, `WallpaperLivingRoom`, `FloorLivingRoom`, `FloorStorage` at once | live `CheckRenovations.CheckAll` (no reload) |
The two extensions with the original loading/rebuild sequence are **home additions** and **house repairs** (`SelectHideout` = the original hideout travel: save, loading screen, rebuild). `HouseRenovator` lives in MainScene (`GameManager.houseRenovations`) — present in every region; `Garage` / `CheckRenovations` / `EnableDisablePref` only in the hideout scene.

### B. Root causes
| Issue | Root cause | Verdict |
|---|---|---|
| Player 2 cannot buy the garage / renovations | `WalletPolicy` = `Refuse` for `Inventory.BuyGarage` and `HouseRenovator.BuyAddition / BuyRepairs / SetWallpaperBedroom` (W4.1B interim, HIDEOUT_SYSTEM §6) | DESIGN COMPROMISE → replaced |
| Player 2 does not see Player 1's garage live | no shared hideout state: the keys reach Player 2 only in the next campaign snapshot (join); the scene swap runs only on the buyer | INCOMPLETE |
| Renovations not shared | same; additions / repairs additionally need a hideout rebuild on the other instance | INCOMPLETE |

### C. Design
- **One host transaction for all hideout items** (`HideoutShop.Decide` → `WorldHost.BuyHideout`, the `VehicleShop` pattern of V1.2): buyer in the hideout; item not owned / wallpaper differs (else **Stale**); price = original constant (8000 / 2500 / 50) or the host's live `HouseRenovator.additions` cost (checked against the verified pref order); live shared balance ≥ price → `IHideoutHost.Apply` on the host's ORIGINAL state → state re-derived and committed (`hideout`), all in one host step; retransmission = cached answer.
- **Host apply (persistence = original timing, money and ownership in the same checkpoint):** moneyAm −= price; garage → `mission_strings_to_set` "garage" + `boughtGarage` (saved as 2); additions / repairs → `parcel_strings_to_set` (saved as 1 with the money at the next checkpoint; `HomeAddition.bought` for the original window); wallpapers → `SPrefs.SetInt` at once (the original's own timing and rollback). A checkpoint reload without a save drops money and ownership together. No achievement / animation / camera lock on the host for Player 2's purchase.
- **Host's own purchases:** the original methods run unchanged (prefix refuses only an item already owned); postfix commits the re-derived state. Host state = keys + queued purchases; published at every host scene bind.
- **Client:** original button → `hbuy`; accepted → the ORIGINAL method runs once (buy animation, camera lock, sound, `UPGRADE_HOUSE` / `BUY_GARAGE`, window, its own `SelectHideout`), with the price credited right before so its deduction nets to zero (balance from the wallet mirror). Below the price the original's own "too poor" page runs (no money change). Hook fails closed.
- **Presentation (both instances, event-driven on `hideout`):** the hideout scene remembers the state it was built with (keys after `loadedMap`). Client sandbox keys always mirror the committed state (the next original load builds it). In the hideout: garage → `BoughtSeq` scene swap (objects, `boughtGarage`, lights); wallpapers → `CheckRenovations.CheckAll`; new addition / repairs → the original **`GameManager.SelectHideout()`** rebuild, once per scene, deferred while in a car, carrying, caught or in the travel menu, never during an own pending purchase.
- **Scenarios:** A (both in the hideout) — the buyer's original reloads, the other instance runs the original rebuild on the state delta. B (other player elsewhere) — keys only; the next original hideout load builds the upgraded hideout. C (reconnect / restart) — registry snapshot + campaign snapshot overlay (queued host purchases included); no replay, no payment. D (host elsewhere) — decision and apply use only MainScene objects and GameManager lists.
- **Wallet:** the four writers are `MoneyPolicy.HostTxn`; `HostTxnHooks` claims (also `Tutorial.BuyVan`) — `WalletSync` refuses a writer as before when its hook is not installed.

### D. Files
New: `src/Shared/Hideout.cs`, `src/Plugin/HideoutSync.cs` (incl. `HostTxnHooks`), `tests/W1Tests.cs` (suite 34). Changed: `src/Shared/WorldTime.cs` (`HideoutHost`, `BuyHideout`, `PublishHideout`, `hbuy` dispatch), `src/Shared/WorldState.cs` (keys), `src/Shared/Wallet.cs` (4 × HostTxn), `src/Shared/Protocol.cs` (32 / 0.21.0), `src/Plugin/Plugin.cs` (build before WalletSync / update / dispose), `src/Plugin/WalletSync.cs` (claims), `src/Plugin/WorldSync.cs` (result hook 9, log), `src/Plugin/VehicleSync.cs` (BuyVan claim), `src/Plugin/CampaignBootstrap.cs` (snapshot overlay), `tools/build.ps1`, tests (WalletTests policy, V12 scan, version pins).

### E. Performance
Per frame: two reference compares + registry head revision. Scene lookups (`FindObjectOfType(Garage)`, `FindObjectsOfType(CheckRenovations)` — the original's own lookups) only after a state change in the hideout. Network: 3 B per purchase request, 8 B state per change. No new hot path; FPS not measured.

### F. Limitations
- The coordinated rebuild puts the other player at the original hideout spawn (the original rebuild behaviour of `SelectHideout`).
- Hideout doors stay local (unchanged, HIDEOUT_SYSTEM §2). Cat XP (`CatStuff`) and shed theft (`AntiTheft`) keep their original local readers (separate milestones); only the keys are shared.
- A wallpaper bought by Player 2 is written on the host at once (original timing): like the original, a caught-screen reload keeps it while the money returns.

## V1.2 — Shared Shadowhawk purchase / unlock + Auto Shop travel proxy — **BUILT — PENDING MANUAL TWO-PC QA**, 2026-11-15
Mod **0.20.0, protocol 31** (new client proposal `vbuy`, never stored). Both PCs need 0.20.0 (0.19.x is refused). Built on `52999e4` (H2). The Ranger tailgate is synchronized by the existing `vdoor` Door-component sync (Ranger `Door` on front L/R + tailgate) — no separate tailgate commit exists locally; that path is unchanged. Manual QA: `docs/TESTING.md` §40.

### A. Original purchase (verified: ilspycmd 1.27c + Auto Shop scene scan, read-only)
- Sign `BUY VAN OBJ` (tag `BuyVan`) exists only in the **Auto Shop** scene (level5) with two `DestroyIfPref`: hidden when `VanBought >= 1` or `garage == 0` (Start only). E → `Tutorial.OpenBuyVan`: buy button only if `PS.moneyAm >= 25000`.
- `Tutorial.BuyVan`: `TurnOff`, `GM.parcel_strings_to_set.Add(VehiclesManager.vanBoughtPref)` (= `VanBought`, written as 1 by the next `SaveGameNewSystem`), message `bought_van`, `BuySound`, `moneyAm -= 25000`, achievement `BUY_MUSTANG`, `GameObject.Find("BUY VAN OBJ").SetActive(false)`. **No car activation**: `VehiclesManager.InitiateMainCar` activates `van` at `secondCarHideoutPos` on a later hideout load once `VanBought == 1` (after a travel save).
- Auto Shop arrival: `GameManager.Start` CurrentLocation 3 → player `SpawnGaragePlayer`, car `SpawnGarageCar`, `open_town_selection_on_car`. The Auto Shop scene has **0 MapBorder, 0 LeavePoint, no ExitMapDoor** (scan): the car is its only original travel opener.

### B. Root causes
| Issue | Root cause (evidence) | Verdict |
|---|---|---|
| Player 2 cannot buy | `WalletPolicy` classified `Tutorial.BuyVan` as `Refuse` → `WalletSync.RefusePrefix` skipped it on the client (W4.1B); Player 2 saw sign + button (`garage` is a World key in the campaign snapshot, shared money ≥ 25000) but the click did nothing | DESIGN COMPROMISE → replaced |
| Player 1's car never appears | `VehicleSync.EnsureHostFleet` registers `Unlocked` **once per profile** from the `VanBought` pref; the purchase only queues the key, and no later code re-registered it → fleet record stayed locked → `PresentationRules.Decide` = `Hidden` → the van that `InitiateMainCar` activated in the hideout was deactivated by `Reconcile` | DEFECTIVE |
| Auto Shop: no travel after the car leaves | `Decide` outside the hideout returns `Hidden` for a car in another region; the Auto Shop has no other travel opener (A) → the remaining player depended on F7 | INCOMPLETE |

### C. Design
- **Purchase (both players, one host transaction).** Host: the original `BuyVan` runs (host prefix refuses only when the fleet already owns the car); postfix `SyncHostUnlock`: unlocked = `VanBought` pref ≥ 1 **or** `VanBought` queued in the host's `parcel_strings_to_set` → `WorldHost.SetUnlocked` (registry delta + `ReassignHolders` at once). Client: `TravelHooks.BuyVanPrefix` (fail closed) → proposal `vbuy` (Session, arg = vehicle id, `{1}`) → `WorldHost.BuyVehicle`: `VehicleShop.Decide` (purchasable car, not owned → else **Stale**, buyer in the Auto Shop, garage owned, live shared balance ≥ 25000) → `IVehicleShopHost.Charge` (host `moneyAm -= 25000` + `VanBought` queued — the original's field, amount and key) → `SetUnlocked`, all in one host step (validated before any change; retransmission = cached answer). Accepted → the client runs the ORIGINAL `BuyVan` once for its presentation (window, `bought_van`, sound, achievement, sign) and undoes its local money / key change in a `finally` (the balance comes from the wallet mirror; the client sandbox never holds a purchase key). Refused / timeout / disconnect → nothing charged locally, logged.
- **Wallet:** new `MoneyPolicy.HostTxn` for `Tutorial.BuyVan`; `WalletSync` leaves it to the hook only when `TravelHooks.BuyVanPatched`, otherwise refuses it as before.
- **Durability:** the purchase is durable exactly when the host's original checkpoint writes `Money` and `VanBought` together (travel / save point). Host restart registers from the saved key; a checkpoint reload without a save drops money **and** unlock (re-derived at every scene bind). The client's isolated save is never consulted.
- **Hideout visibility:** with the fleet unlocked, the existing presentation applies (holder in the hideout → `Real`, the other → `ParkedOther`, car elsewhere → `AwayProxy`). New: a car object the original did not place on this instance (`LocalCar.Placed` = activated by `InitiateMainCar` at bind) is placed at `secondCarHideoutPos`, else `SpawnHideoutCar`, clear of other cars and ≥ 3.5 m from the local player; `Activate` no longer replaces `GameManager.Car` when this instance already simulates another car in the hideout (like the original's second car).
- **Auto Shop proxy:** `PresentationRules.AutoShopProxyCar` — in a car-only-travel region (`TravelRules.CarOnlyTravel` = Auto Shop) with **no** owned car committed there, ONE owned car elsewhere (preferred: the car last presented here, else the lowest id) is `AwayProxy`: the existing hideout proxy path (frozen original object, `FreezeAll`, CarBox / van door / cargo triggers off, ghost while the player stands inside, local doors only, E → `OpenTravelMenu` → original `ShowTownSelection`, travel request without a car = on foot). Spot: its last presented pose here (≤ 60 m from the spawn), else `GameManager.SpawnGarageCar`. A real car committed to the Auto Shop removes it (same car: proxy → observed/Real in place via the unchanged M5.0 path; other car: proxy hidden). The record, holder, region and reservations of the car are never touched. F7 unchanged.
- **Cargo:** `HeavyCargoSync` presents no cargo on a car that is only a local travel proxy (`VehicleSync.IsTravelProxy`; hideout and Auto Shop) — copies are dropped after the existing 3 s grace and return when the car is present.
- **Bridges (documented):** sign switch-off on the instance that did not run `BuyVan` (`GameObject.Find("BUY VAN OBJ")` = the original's own lookup, ≤ 1/s, Auto Shop only, ≤ 30 tries per scene); new-car placement at the original hideout spots.

### D. Files
New: `src/Plugin/VehicleShopSync.cs` (partial `VehicleSync`: purchase, unlock sync, sign, placements), `tests/V12Tests.cs` (suite 33). Changed: `src/Shared/Vehicles.cs` (`IVehicleShopHost`, `VehicleShop`), `src/Shared/WorldTime.cs` (`Shop`, `BuyVehicle`, `SetUnlocked`, `vbuy` dispatch), `src/Shared/WorldState.cs` (`WorldKeys.VehicleBuy`), `src/Shared/Travel.cs` (`TravelRules.AutoShop/CarOnlyTravel`, `Decide(…, travelProxy)`, `AutoShopProxyCar`), `src/Shared/Wallet.cs` (`MoneyPolicy.HostTxn`), `src/Shared/Protocol.cs` (31 / 0.20.0), `src/Plugin/VehicleSync.cs` (partial, wiring, `Placed`, Auto Shop proxy in `Reconcile`, `Activate` placement / `GameManager.Car` rule), `src/Plugin/TravelHooks.cs` (`Tutorial.BuyVan` pre/post), `src/Plugin/WalletSync.cs`, `src/Plugin/HeavyCargoSync.cs` (no cargo on proxies), `src/Plugin/WorldSync.cs` (log), `tools/build.ps1`, `AGENTS.md` (local-commit rule), version pins (7 suites + `package-test.ps1`), `WalletTests` (policy).

### E. Performance
Event-driven: one 7 B proposal per client purchase click; one `vehicle` registry delta per unlock change; `AutoShopProxyCar` = one pass over ≤ 2 records per `Reconcile` (only on registry / region change); `SignFrame` = early-return compares per frame, one dictionary lookup per second in the Auto Shop until the car is owned, `GameObject.Find` ≤ 30× per Auto Shop scene; placement once per activation; cargo proxy check = 2-element loop per `HeavyCargoSync.Update`. No new per-frame allocation, no scene-wide search. FPS not measured (no hot path added).

### F. Limitations
- Achievement `BUY_MUSTANG` is set on the buyer's instance only (original: the buyer).
- The client sandbox keeps `VanBought = 0`; presentation and the purchase record come from the host only (by design).
- The Auto Shop proxy appears also when Player 2 arrives at the Auto Shop on foot with no car there (it is the only original travel opener there).
- Other one-car regions (Madison, Hillville, Verwood) keep their original on-foot openers and get no proxy.

## H2 — Shared heavy cargo / original vehicle loading — **BUILT — PENDING MANUAL TWO-PC QA**, 2026-11-15
Mod **0.19.0, protocol 30** (new registry `hcargo`, `heavyTxn` op `Load` = 6 + cargo flag 0x80, `wheavy` list v3 with a Cargo bit). Both PCs need 0.19.0 (0.18.x is refused). Built on `12a5567` (H1.1 accepted in game). Manual QA: `docs/TESTING.md` §39.

### A. Original heavy-cargo lifecycle (verified: ilspycmd 1.27c decompile + MainScene scene scan, read-only)
- **Two different original systems.** (1) Ranger cargo bed `VanHeavyItems` (root of MainScene `PLAYER CAR`; the scan finds exactly one instance, none on `MUSTANG`): physical cargo detected by `triggerSensor` (SensorToolkit `TriggerSensor.DetectedObjects`); `CarController` enter → `BlockHeavyFromMoving` (kinematic, trigger colliders, parented, mass + weight×10), exit → `UnblockHeavy` (dynamic, unparented). (2) Single trunk slot `Place_Heavy_Trigger.OnTriggerEnter` → `PlayerScript.HeavyItemPlacedInCar` → `Pickupable.PlacedInTrunk` + `CarController.HeavyItemPlaced` (`heavyItem` lerped to `heavy_item_place[]`, `WasPlacedInCar` story hook). The Ranger's `Place Heavy Trigger` is inactive in the asset; other instances belong to mission cars (thunderdrive, prospect, golf cart).
- **Persistence:** `SaveGame.SaveGameNewSystem` → `PlayerScript.TrySaveTrunkItem` → `VehiclesManager.SaveAllCarsTrunks` → `firstCar.van_heavy.SaveItems()` **only while firstCar is active**: `HeavyVan_<i>` (item_ID, −1 empty) + `PosX/Y/Z_item<i>`, `RotX/Y/Z_item<i>` car-local, 30 slots cleared, ≤ 24 written; `FBPP.Save` follows at the end. `VanHeavyItems.OnEnable` re-arms `LoadItems` (0.5 s after every activation): `item_IDs2[id].drop_object` instances parented at the saved local pose, `x10XP`/`add_any_XP` false, kinematic + `PlacedInTrunk` if `blockHeavysOnStart`. The trunk slot is **never** persisted (`TrunkItem` is read by `LoadTrunkItem`, written nowhere).
- **Side effects of bed loading: none** — no XP, key, story or `StolenBigItems`. `VanHeavyItems.SaveXPForItems` (XP, `Item_<name>`, `stolenBigItemsNr++`) has no caller; `StolenBigItems` grows only at the heavy-shop sale (`Inventory.FindHeavyInShopAndDestroy`). In-game evidence: the H1.1 host log shows the user's loading as `HEAVY Remove … rests on / in the vehicle 'PLAYER CAR'` = the bed path.
- **Pre-H2 state (classification):** H1 heavy carry/drop/motion = VERIFIED CORRECT (user, H1.1); Player-1 bed loading = original, but the object was `Removed` (hidden for P2 **and** hidden by HeavySync on the host itself) and never shared = INCOMPLETE; Player-2 drop at a car = DESIGN COMPROMISE (refused); trunk slot / shop = INCOMPLETE (blocked for P2, host-local for P1).

### B. Design (`src/Shared/HeavyCargo.cs`, `src/Plugin/HeavyCargoSync.cs`, H2 parts of `HeavySync` / `WorldHost`)
- **Host cargo list** `hcargo` (Session scope, arg = vehicle id): entries {cargo id, item id, car-local pose}, capacity 24 (original save limit), ≤ 32 incl. restored carries. Supported cars = `WorldHost.CargoVehicles`, filled by the host plugin only when the original car has a `VanHeavyItems` (Ranger).
- **Load** (both players, same path): the lease holder's object comes to rest (H1 rest rule) and the ORIGINAL cargo sensor lists it (or it lies in the sensor volume) → H1 `Settle` first, then `heavyTxn Load` (vehicle id, car-local pose). Host: lease held, vehicle supported + placed, requester / object / car in one region, local pose inside a car, item id from the **host** catalog, room → `HeavyBook.Stow` (census → `Removed`; cargo record → deleted) + `CargoBook.Add`, one host step (validated completely before any mutation). Refused → nothing changes (H1 rest state kept, logged).
- **Presentation** on both PCs: each entry = one instance of the item's original `drop_object` parented to the local car object at the committed pose, kinematic + `PlacedInTrunk` — the original `LoadItems` representation of saved cargo. The car object is VehicleSync's (driven or observed), the cargo follows it; nothing is streamed for stored cargo. The census object is hidden (Removed) on both PCs: exactly one visible object.
- **Unload:** the original `PickUpHeavy` on a cargo object → lease on its synthetic id (`HeavyCargo.Synthetic(item, id)`, request cargo flag) → host: entry → H1 record `Carried` (Cargo bit); from there every H1/H1.1 rule (drop, motion, settle, handover, re-load with the same id). A carry that ends **without** a pose (grant unusable, disconnect, region change) puts the entry back into its car (`CarryAbandoned` → `CargoBook.Restore`).
- **Ids:** census hashes use all 32 bits, so the kind is never derived from the value: `HeavyRecord.Cargo` + `HeavyTxnRequest.Cargo`; a synthetic id equal to a census hash of the region is refused (object stays in the car). Found by the first H2 test run (half of all census hashes were misrouted) and fixed before any commit.
- **Persistence:** host `VehiclesManager.SaveAllCarsTrunks` postfix writes the committed list in the original key format (also when the host's car object is inactive, which the original skips) plus heavy objects the sensor sees that are not shared at all (e.g. MainScene heavy objects, host-local as before); the original `SaveItems` (sensor view only) is skipped on both PCs during a session; a save before the first seed seeds first. First sight of the car per host session: list seeded from `HeavyVan_*` (original `LoadItems` order); `LoadItems` objects that already existed are adopted (`(Clone)` + item id). `LoadItems` is replaced by an empty coroutine on both PCs during a session. Player 2 never writes or restores cargo keys (`CampaignPolicy`: `HeavyVan_` / `Pos*_item` / `Rot*_item` / `TrunkItem` = HostStorage, unchanged).
- **Player-2 drop rule:** original drop next to the Ranger; next to any other car still refused (H1). Trunk slot / heavy-shop triggers stay blocked for Player 2.
- **Bridge (documented):** `VanHeavyItems.UnblockHeavy` postfix puts committed cargo back to its committed bed pose (kinematic, parented). **DESIGN COMPROMISE (necessary):** in the original, parked cargo is a dynamic body; two instances cannot both simulate it and the observed car is kinematic, so committed cargo stays kinematic at its committed pose (as the original's own `blockHeavysOnStart` load). A player can still pick it up.

### C. Files
New: `src/Shared/HeavyCargo.cs`, `src/Plugin/HeavyCargoSync.cs`, `tests/H2Tests.cs` (suite 32). Changed: `src/Shared/HeavyItems.cs` (op Load, Cargo flags, list v3, `Stow` / `AddCarried` / `Holds` / `SyntheticIds` / `CarryAbandoned`), `src/Shared/WorldTime.cs` (`Cargo`, `CargoVehicles`, `HeavyItemId`, `CargoLoad`, `CargoLease`, `CargoSeed`), `src/Shared/WorldState.cs` (`WorldKeys.Cargo`), `src/Shared/Protocol.cs` (30 / 0.19.0), `src/Plugin/HeavySync.cs` (cargo pickup, `TryLoad` after the Settle, synthetic objects, `Forget` / `Knows` / `HoldsLocally`, Player-2 drop rule), `src/Plugin/Plugin.cs` (build / update / dispose), `tools/build.ps1` (suite 32), `tests/H1Tests.cs` (op 6 = Load), version pins (6 suites + `package-test.ps1`).

### D. Tests
`tools/build.ps1 -Test` (run with a scratch copy that only redirects the launcher exe output, which was locked by two running launcher processes; the launcher source is unchanged): `ALL 32 SUITES PASSED` + save redirect test + launcher (21/21), developer launcher (18/18), release package (14/14), two-process smoke (3/3); H2Tests 14/14, H1Tests 17/17. Plugin 0 warnings. Offline tests prove host decisions, wire formats and source wiring only — **not** gameplay.

### E. Performance
Per frame: `HeavyCargoSync.Update` = two reference compares + registry head revision (lists parsed only on entry revision change; a short per-object loop only while an unreferenced object waits for its 3 s grace). Event-only: one `Instantiate` per new entry on each PC, one sensor read + bounds check per rest report, one `FindObjectOfType(VehiclesManager)` per scene instance, key writes at the host's save. Network: Load 35 B per loading; registry deltas `hcargo` ≤ 772 B (typ. 28–150 B) + `wheavy` per change; nothing while idle or while driving with cargo. GC: one small list per list change. FPS: not measured (§39 row 13).

### F. Limitations / not shared
- Trunk slot (`Place_Heavy_Trigger`) and heavy-shop sale stay H1 (P2 blocked; P1 host-local, hidden by HeavySync on the host too = pre-existing H1 behaviour, not changed here). Hideout shed storage not started (out of scope).
- A cargo object dropped outside the car is a world object: lost with an emptied region / the original MainScene reload, exactly like an original dropped heavy object.
- The census object a player loaded reappears at its scene pose after its region reloads (original single-player behaviour: no key is written for bed loading).
- More than 24 entries (only via restored carries) are kept in the session but the save keeps 24, like the original.

## H1.1 — Immediate heavy-drop synchronization — **BUILT — PENDING MANUAL TWO-PC QA**, 2026-11-15
Revision of the uncommitted H1 build. Still **mod 0.18.0 / protocol 29** (H1 was never released), but the `wheavy` list is now **version 2** and `MsgType.HeavyMotion = 18` is new: **both PCs must run this build**. An earlier H1 build logs `HEAVY registry list … unreadable` and ignores the snapshots (no corruption, but no handshake refusal either). Manual QA: `docs/TESTING.md` §38 (rows 2, 3, 5 changed; 16–24 new). Nothing committed.

### User architecture decisions (2026-11-15, recorded as given)
1. Preserve original mechanics / assets wherever technically possible. 2. No temporary workarounds, arbitrary delays, hidden defects or fake replacements. 3. Maximize reuse of proven systems across regions, maps and compatible object categories. 4. One shared implementation with data-driven / type-specific adapters, no map-specific duplicates. 5. Do not force fundamentally different vanilla mechanics into one method. 6. Excellent FPS on both PCs is mandatory. 7. Host authority ≠ host-side simulation: physics stays on the participating instance that owns the object. 8. No regression of user-verified features.
Applied here: ordinary TAB drops (`Inventory.DropItemNewSystem`, `WorldItemSync`) and heavy drops (`Pickupable.DropHeavy`, `HeavySync`) stay separate original operations with separate presentation strategies; only the generic pose / network helpers are shared.

### A. Root cause (H1 observer gap)
H1 presented `Carried` → **hidden** on the observer, and the holder committed nothing until the W3 rest rule fired (`SimFrame`: 0.2 s checks, `MinUnpaused` 0.2 s, asleep or < 2 cm/s, 8 s fallback). Meanwhile the avatar's carried copy ended with the player snapshot's carry flag (rendered 100 ms late). Result: the object was invisible on the other PC from the drop until the first `Drop` (= rest) commit — typically 1–3 s, up to 8 s.

### B. Verified original drop (ilspycmd 11.2, Assembly-CSharp 1.27c, `Pickupable` / `PlayerScript` only)
- `Pickupable.DropHeavy()`: tag `Pickupable`, `dropMakeSound`, `can_flash`, layer 15, `SetTriggerCollider(false)`, noise timers, `thisRigid.useGravity = true`, `isKinematic = false`, `interpolation = Interpolate`, `PS.isCarrying = false`, `isCarried = false`. **No transform change.**
- `PlayerScript.StopCarryingItem(float)`: `if (isCarrying && !dropBigItemBlock)` → UI / speed reset → `CarryItem.GetComponent<Pickupable>().DropHeavy()` → **then** `AddForce(forward * power)` + `AddForce(up * power / 2)` → `CarryItem = null`.
- `PlayerScript.GetTazed`: `isCarrying = false; DropHeavy(); AddForce(forward * 100); CarryItem = null`.
- ⇒ A `DropHeavy` postfix sees the object dynamic, at the exact carry (release) pose, before any force: the correct hook for the immediate commit. Both callers are covered.

### C. Lifecycle (H1.1)
1. **Pickup / carry:** unchanged H1 lease + original `PickUpHeavy` / carry; the observer hides the scene object. The avatar copy now follows the **lease record** (`HeavySync.CarryShown`, called by `RemoteGear` once per frame, runs the registry check first), so the copy and the scene object switch in the same frame. A just-ended leased carry suppresses the snapshot fallback for that item type until the snapshot also shows the end (event latch, no timer).
2. **Immediate drop:** `DropHeavy` postfix → `StartMoving` → `Drop` (Placed + **Moving**, release pose, holder lease). Host: committed in place; client: `heavyTxn` proposal → host commit. The observer reveals the original scene object, kinematic, at that pose in the frame the record arrives.
3. **Movement:** only the holder's original Rigidbody simulates. Per frame while Moving: `VehicleSendPolicy` (20 Hz cap, ≥ 1 cm / 1°, no heartbeat) → `HeavyMotion` (40 B, unreliable, own sequence, lease + region). Observer: `HeavyMotionFilter` (holder, lease, region, newer sequence; `Buffer` while the reliable Drop is still in flight; `NotMoving` after the Settle) → `VehiclePoseBuffer` (120 ms interpolation, no extrapolation) → transform of the kinematic object (Rigidbody interpolation off while followed, restored after).
4. **Settle:** W3 `SettleRules.OwnerShouldReport` (unchanged) → final snapshot + `Settle` (exact pose, Moving cleared) → streaming stops. The observer plays out the buffer, then snaps to the committed pose (final correction logged). A resting object that moves again (0.5 s check) starts a new Drop → motion → Settle cycle. Re-pickup works at any time (Placed is leasable; `Lease` clears Moving).
5. **Robustness:** stale / reordered / duplicate snapshots rejected by sequence; old-lease Drop / Settle / Release are `Stale` at the host; a snapshot never applies to a record carried by the other player, Removed, or settled. **Handover:** if the simulator leaves / disconnects / releases while the object is Moving, `HeavyBook` gives the record (new lease) to the other player when that player is in the region; its instance `Adopt`s (original post-DropHeavy Rigidbody state from its shown pose) and settles it. Nobody else there → record removed = original scene pose (vanilla reload rule), never frozen mid-air.

### D. Changed files / reuse
- `src/Shared/HeavyItems.cs`: `HeavyRecord.Moving` (flag bit, list v2, invariant check), `HeavyOp.Settle`, `HeavyMotion`, `HeavyMotionFilter`, `HeavyBook.Drop` / `Settle` (shared `Place`), handover in `Release` / `ReleaseSlot` / `Revert`, counters `Settles` / `Handovers`.
- `src/Shared/WorldTime.cs`: `Settle` dispatch; `Release` / `ReleaseSlot` get the other slot's region.
- `src/Shared/Protocol.cs`: `MsgType.HeavyMotion = 18`.
- `src/Shared/Vehicles.cs`: additive `VehiclePoseBuffer.Add(timeMs, pos, rot, now)` + `Drained(now)` (vehicle path unchanged).
- `src/Plugin/HeavySync.cs`: `StartMoving`, `Stream`, `Refresh`, `MotionFrame`, `OnMessage`, `Adopt`, `CarryShown`, record cache, `SimFrame` rewrite, stats.
- `src/Plugin/RemoteGear.cs`: `ShowCarry(item, scene, ps)` fed by `CarryShown`.
- `tests/H1Tests.cs`: suites 11–17 added; 01 / 02 / 04 / 06 / 07 / 10 updated to the Drop / Settle semantics.
- **Reused, not duplicated:** `VehiclePoseBuffer` (interpolation), `VehicleSendPolicy` (rate / epsilon), `SnapshotValidation.IsNewer` / `MaxCoordinate`, `Quat16` / `Vec3` / `WorldItemList.Finite`, `SettleRules` (rest rule), registry + proposal gate, census identity. **Deliberately separate:** `WorldItemSync` (TAB drops: the original object exists while physics is paused at `timeScale` 0 → surface projection + later rest report; streaming would only send a static pose). Not changed.

### E. Phase D — ordinary TAB drops (code + tests, no change)
`WorldItemSync.AllowDrop` → host `DropDecision.HostOriginal`: the original `DropItemNewSystem` runs at once with TAB open; its `Instantiate` result is captured (`DropTranspiler`), registered in the postfix and committed to `witems`. Client: proposal, then the original runs on acknowledgement. Observers `Spawn` the item's `drop_object` kinematic and project it onto the surface (`SettleRules.ProjectToSurface(!Settled)`) until the dropper's original physics, which resumes when TAB closes, reports the rest pose. Nothing in H1.1 touches this path; `W3Tests`, `V161Tests` and `WorldLootTests` pass unchanged, and `H1Tests` 17 checks that `WorldItemSync` never writes `Time.timeScale` and never uses the heavy path. No ordinary-item defect found.

### F. Evidence
`tools\build.ps1 -Test` (2026-11-15 07:09–07:11): plugin 0 warnings; **ALL 31 SUITES PASSED** — `H1Tests` 17/17 (10 H1 + 7 H1.1), every earlier suite unchanged and green (incl. `W3Tests`, `V161Tests`, `WorldLootTests`, `VehicleTests`), launcher / developer-launcher tests ran (no game process open), `package-test.ps1` 14/14, `n1-smoke.ps1` 3/3. Release `build\release\TS2-Multiplayer-0.18.0.zip` (27 files, manifest verified), SHA-256 `53d2f2ad903e6fe7a21c8182818269c902f5d159b7b9be4599c15b091134eab3`, plugin SHA-256 `36834f6c61db7c414f47b4e22a12c1649c605933d4a69138b827052bba715404`; not deployed. Offline proves: Drop / Settle / handover decisions through the real `WorldHost.HandleProposal` path, stale / reordered / foreign snapshot rejection, codec limits, interpolation / send-rate behaviour of the reused helpers, source wiring (commit point, no delays / fake objects / `timeScale` writes, TAB-drop path untouched). NOT proven: anything in game — visible handoff, motion smoothness, rest poses on two PCs, handover physics, FPS.

### G. Performance (instrumented, not measured in game)
- Holder, per moving object per frame: one `VehicleSendPolicy.ShouldSend` (struct math), at most 20 sends/s; one 40 B write into a reused `NetDataWriter`. Settle check unchanged (5x/s while moving; 2x/s at rest instead of 1x/s — one Rigidbody read + compare).
- Observer, per followed object per frame: one ring-buffer sample + `SetPositionAndRotation`. Allocation: one `Motion` (+ 16-entry ring) per drop; snapshots are allocation-free.
- Registry: 2 commits per drop cycle (Drop + Settle, ≤ 930 B each, typically 31–150 B) instead of 1; motion never touches the registry.
- Traffic: ≤ 20 × 40 B ≈ 0.8 kB/s per moving object, only while it moves and only when the other player is in the region; 0 at rest.
- `HEAVY_STATS` counters: `motion sent/recv (bytes) stale rejected malformed unknown following followed maxCorrection adopted`, book `settles handovers`, `frameMax`. FPS: NOT measured (§38 row 24).

### H. Known limitations / risks
- The avatar's carried copy uses H1's heuristic chest offset; at the drop the object appears at the holder's true carry pose, so a small visual offset (tens of cm) is visible at the handoff.
- The observer shows the holder's physics 120 ms late (interpolation delay) plus one-way latency; no prediction (by decision).
- 8 s cap per movement cycle (bounded stream): a still-rolling object is committed, then a new cycle starts at the next movement check.
- An object that moves AND comes to rest between two 0.5 s rest checks is committed at the new pose without motion snapshots (jump on the observer).
- Handover restarts the adopter's physics from rest (velocity not transferred).
- Same version number as H1: mixed H1 / H1.1 builds are not refused at the handshake (see header).

## H1 — Heavy object synchronization (pickup / carry / drop for both players) — **BUILT — PENDING MANUAL TWO-PC QA**, 2026-11-15
Mod **0.18.0, protocol 29** (29: proposal `heavyTxn`, registry `wheavy`; a 0.17.x peer is refused). Built on commit `83b0f9e` (clean tree). Manual QA: `docs/TESTING.md` §38. Nothing committed.

### A. Existing state (classified before the change)
| System | File / method | Status | Evidence |
|---|---|---|---|
| Player-1 heavy carry, visible to P2 | `PlayerSync` gear (`isCarrying` + `CarryItem` item id) → `RemoteGear.ShowCarry` (drop_object copy + `CarryRun`) | IMPLEMENTED BUT UNVERIFIED (kept, reused) | W3 code; P2's own scene copy stayed visible = visual duplicate (DEFECTIVE part, fixed here) |
| Player-2 heavy pickup | `WorldLootSync.HeavyPrefix` client refusal (v0.16.1) | DESIGN COMPROMISE (necessary until H1) → replaced by the lease where it applies, kept as fallback | `WorldLootSync.cs` |
| Heavy drop / deposits | none (each PC local) | INCOMPLETE → drop shared (H1); deposits still INCOMPLETE (H2) | atlas 08 §4 |

### B. Verified original flow (ilspycmd decompile of Assembly-CSharp 1.27c, read-only)
| Step | Evidence |
|---|---|
| Pickup | `PlayerScript.Update` interact branch (tag `Pickupable`, `!isCarrying`, `!is_in_vehicle`, `!PMB.isRunning`): `SwitchWepSound.Play()` → `Pickupable.PickUpHeavy(hitInfo.distance)` — its only caller; `codenameAI.PickHeavy(go)` instead while the associate's heavy mode is on. No PlayerScript state is written before the call. |
| `PickUpHeavy` | `DiscoverItem`, `pickedItemsSinceSave++`, optional `missingItemObj` marker, `parent = null`, tag `HeavyCarried`, layer 11, `SetTriggerCollider(true)`, Rigidbody interpolate / continuous / kinematic / no gravity, `PS.canInteract = false`, `PS.CarryItem`, `PS.isCarrying`, `CarryItemInfo`, `CarryItem_PositionArray = heavy_carry_array`, `heavy_drop_prompt`, `isCarried`. No key, no reward. |
| Carry | `PlayerScript.Update`: `CarryItem` lerped to `carryPos[CarryItem_PositionArray]`; interact → `StopCarryingItem(100)`, throw → `StopCarryingItem(300)` unless `heavyObstructed`; walk speed from `isCarrying`; travel menu blocked while carrying. |
| Drop | `StopCarryingItem` (skipped while `dropBigItemBlock`) / `GetTazed` → `Pickupable.DropHeavy` (tag `Pickupable`, layer 15, solid colliders, dynamic Rigidbody + gravity) + throw force. The Rigidbody stays (`deleteRigidInTime` false for heavy). Not saved. |
| Deposits | `Place_Heavy_Trigger` / `Shop_Heavy_Trigger.OnTriggerEnter` → `PlayerScript.HeavyItemPlacedInCar` → `Pickupable.PlacedInTrunk` (+ `CarController.HeavyItemPlaced` / shop pose); `VanHeavyItems` (cargo `TriggerSensor`, `SaveItems` / `SaveXPForItems`); `HeavyItemsShed` (sensor at save); `CodenameAI.PickHeavy` (associate carries it to the car). |

### C. Design (host-authoritative lease on the census identity)
- **Identity:** census id (`LootCatalog` of the object's region scene, `LootFlags.Heavy`, not `Ambiguous`). MainScene heavy objects (2) are excluded (MainScene reloads at every region change of either player) and keep the v0.16.1 rule.
- **Lease (`HeavyBook`, `src/Shared/HeavyItems.cs`):** per region a list of touched objects (`wheavy`, ≤ 32 records, ≤ 930 B): `Carried(holder) / Placed(simulating slot or 0) / Removed`, lease id (stale guard), last rest pose. Player 1's pickup is decided in place inside its original `PickUpHeavy` call; Player 2's `Lease` proposal is validated against the host's scene-file catalog + census digest (`HeavySync.HostCatalog`). First committed wins; retransmissions are cached by the proposal gate, duplicates are `Unchanged`.
- **Player 2's pickup:** click → original refused + proposal → grant → precondition re-check (`HeavyRules.GrantBlock`: object alive, not carrying, not in a vehicle, controls on, not paused, ≤ 3.5 m) → the ORIGINAL `PickUpHeavy(distance)` exactly once (resume guard); otherwise the lease is released at once.
- **Observer presentation:** carried by the other player → scene object hidden (renderers + colliders off, kinematic); `RemoteGear` shows a script-free copy of THAT object (`HeavySync.RemoteCarried`), item prefab as fallback. Placed → kinematic at the committed pose. No record → original scene pose (restored exactly).
- **Drop:** `DropHeavy` postfix → the holder's original physics alone → W3 `SettleRules` rest rule (5x/s falling, 1x/s at rest, 8 s fallback) → `Drop` commit; later real movements are re-committed by the simulating instance only.
- **Lifetime:** carry ends without a drop (scene reload / object destroyed) → `Release` (previous rest pose or scene pose); region change / menu / disconnect → `HeavyBook.ReleaseSlot` (host, in `SetPlayerRegion`); region emptied → `ClearRegion` (the original reload restores every object).
- **Downstream (H1 scope boundary):** Player 2: trunk / shop triggers blocked while carrying a leased object; its drop is refused when the object would land on / in a vehicle (keeps carrying, like an obstructed drop); an object that still ends on a car is fixed at its pose and released. Player 1: original deposits unchanged; the object leaves shared tracking (`Removed` → hidden for P2, never a second copy; P1's original can take it out again = tracked again); an object resting on a vehicle after P1's drop is treated the same. The associate's heavy carry (`CodenameAI.PickHeavy`) of supported objects is refused during a session (both roles).

### D. Changed files
New: `src/Shared/HeavyItems.cs` (`HeavyRecord`, `HeavyList`, `HeavyTxnRequest`, `HeavyRules`, `HeavyBook`), `src/Plugin/HeavySync.cs`, `tests/H1Tests.cs` (suite 31). Changed: `src/Shared/WorldTime.cs` (`WorldHost.Heavy`, `HeavyCatalog`, `HeavyTransaction`, `heavyTxn` dispatch with client `Remove` refused, `ReleaseSlot` / `ClearRegion` in `SetPlayerRegion`), `src/Shared/WorldState.cs` (`WorldKeys.Heavy` / `HeavyTxn`), `src/Plugin/WorldLootSync.cs` (PickUpHeavy hook on both roles → `HeavySync.AllowPickUpHeavy`, v0.16.1 refusal as fallback), `src/Plugin/RemoteGear.cs` (leased scene object as carry model), `src/Plugin/WorldSync.cs` (`ProposalResultHook8`, `HEAVY` decision log), `src/Plugin/Plugin.cs` (build / update / dispose), `src/Shared/Protocol.cs` (29 / 0.18.0), `tools/build.ps1` (suite 31); tests: version pins (6 suites + `package-test.ps1`), `V161Tests` A9 + C6, `W42DTests` B3 source scans.

### E. Evidence
`tools\build.ps1 -Test`: plugin builds with 0 warnings; **all 31 C# suites pass** (H1Tests 10/10; every earlier suite unchanged in count) + the redirect test; `package-test.ps1` 14/14 and `n1-smoke.ps1` 3/3 run separately. **NOT RUN:** `launcher-test.ps1` / `launcher-dev-test.ps1` — they refuse while a `Thief Simulator 2` process is running (the user's instance, PID 15948, left open). Release `build\release\TS2-Multiplayer-0.18.0.zip`, SHA-256 `91bdbed419569e6af0c9f1fc805320564ba283464f8df5fdff8fe34740253e6b`; not deployed. Offline proves: lease decisions (single winner, stale guards, release / disconnect / region rules, capacity, host validation) through the real `WorldHost.HandleProposal` path, codec limits, source wiring. NOT proven: anything in game (original carry after a grant, settle poses on two PCs, avatar model, deposit / drop blocks).

### F. Performance
Hot paths: `HeavySync.Update` per frame = field reads + the `wheavy` entry revision check (the list is parsed only when that entry changes); held objects 5x/s falling, 1x/s at rest (one Rigidbody read + compare); `RemoteGear.ShowCarry` adds one O(1) lookup per avatar frame while the remote player carries. Event-only: pickup hook (catalog dictionary lookups), drop / deposit hooks, one `OverlapBoxNonAlloc` per Player-2 drop click, one `RaycastNonAlloc` per rest report. GC: a small list / set per `wheavy` change; no per-frame allocation. Network: Lease 35 B per pickup click, Drop 35 B per rest report (+ one per later movement), Release 35 B; registry delta ≤ 930 B per change (typically 31–150 B); nothing while idle. FPS: not measured (manual QA §38 row 15).

### G. Risks / open
- Observer gap: between the holder's drop and the rest commit (≤ ~2 s, 8 s worst case) the object is not visible on the other PC (hidden while carried; the avatar copy ends with the carry flag). **Superseded by H1.1** (immediate Drop commit + motion snapshots).
- Rest poses come from the holder's physics only; the observer's copy is kinematic, so a hit on the observer's PC does not move it there (DESIGN COMPROMISE, necessary: one simulation per object).
- ≤ 32 touched heavy objects per region at a time; a further pickup does nothing (logged).
- Player 1's deposits make the object host-local (hidden for P2); trunk / van / shed / shop sync, `StolenBigItems` and story `WasPlacedInCar` are H2.
- `VehicleNear` refuses Player 2's drops within 0.3 m of any car collider (conservative).
- Launcher scripts not re-run (game process open).

## Game Atlas — full gameplay reverse-engineering audit — **RESEARCH COMPLETE (static), AWAITING ARCHITECTURE REVIEW**, 2026-11-15
Documentation and research tooling only. No gameplay source, game file or save was changed. The game was not launched. Nothing was committed. The uncommitted W4.2D files are untouched.
- **Package:** `docs/game-atlas/00_README.md` … `13_UNVERIFIED_AND_RUNTIME_TESTS.md` + `docs/game-atlas/data/*.json`, generated by `tools/research/*.py`.
- **Tools:** ILSpy 11.2 project decompile kept in the scratchpad only; dependency-free byte-exact scene reader.
- **Key results:**
  - 81 story stages, each with a mapped completion path (stage 2 INFERRED);
  - 51 residence missions plus independent side systems;
  - 452 item types;
  - 56 world-object types / 8,665 instances;
  - 48-row sync matrix.
- **User-reported cases analyzed:**
  - Player 2 drone at 103 = BLOCKED story + drone pickup;
  - Player 2 heavy items = refused by design (lease family missing);
  - sliding window at 108 = `Door` moveOpen + `LockedWindow`, diagnostic in 05 §6.
- **Evidence:** `validate_atlas.py` reports 0 errors.
- **PENDING:** runtime confirmation of the items in 13 §1. The roadmap proposal (R0–R14) needs an architect decision before any PROJECT_PLAN change.

## W4.2D — Cross-region loot synchronization — **BUILT — PENDING MANUAL TWO-PC QA**, 2026-11-15
Mod **0.17.0, protocol 28** (28: loot takes / registry chunks for every census namespace incl. MainScene -1000; a 0.16.x peer would misread them). Built on the untested, uncommitted v0.16.1 tree (backup of that diff kept outside the repo before editing). Manual QA: `docs/TESTING.md` §37 (run §36 first).

### A. Root cause / architecture
- **Root cause of the Madison-only limit:** the host validated a Player-2 take against `WorldCensus.Loot(ns)` — the census of a scene THIS host process had loaded. With Player 1 in Madison and Player 2 in Hillville the host had no Hillville catalog, so v0.16.1 had to refuse every non-Madison pickup.
- **Design (Stage A):** `src/Shared/SceneCatalog.cs` reads the host's OWN installed scene files (Unity SerializedFile v17-22, read-only) and rebuilds exactly what the in-game census builds at `sceneLoaded`: same hierarchy paths, sibling indices, `@k` occurrences, kinds incl. subclasses, ambiguity, identity digest and `LootCatalog` (name, `item_ID`, all loot flags, `add_money`, plus `parcel_pref` and cabinet slot data). MonoBehaviour layouts are derived by reflection from the game's script types (Unity 2020.3 serialization rules); every parsed behaviour must consume exactly its stored byte size, otherwise the scene is unusable (fail closed). Scene → `levelN` mapping comes from the game's own BuildSettings (`globalgamemanagers`, class 141).
- **Proof:** on the real 1.27c files the builder reproduces the real-game census logs bit for bit: MadisonSt `50D2F273` / 2511 objects (1591/879/33/8 categories), PlayerHideout `C14C64A1` / 74, MainScene `4A364B6F` / 217, and every `WORLD_LOOT_FLAGS` count (Madison 869 loot, 31 shared-name, 48 heavy, 13 contract, 10 parcel, 12 cabinet …; MainScene 39; hideout 2). All 14 census scenes parse exactly (3.8 s total in .NET on this PC). Runtime self-check: a Player-2 request carries the client's census digest; the host accepts only if it equals its file digest.
- **Host service:** `src/Plugin/HostLootCatalogs.cs` builds all catalogs once per process on a background thread (below-normal priority, file I/O + reflection only) as soon as the host session is attached in the main menu; until a namespace is ready its takes are `Busy`.
- **Occupancy seeding:** a region's book is seeded when an occupancy begins (either player present; MainScene after every region change = every original MainScene reload) from the host catalog + host keys with the original reload rule; `LootBook.IsSeeded` gates Player-2 takes (`Busy`). `WorldHost` clears a region's book when it empties (unchanged) and MainScene's at every region change (new). Same-name family members are then decided by the book alone (`LootRules.TakenByKeys`).
- **MainScene objects:** pickups use the object's own scene namespace; `WorldHost.LootTransaction` treats MainScene objects as "in region" for any player in the world; both instances observe their region + MainScene chunks.

### B. Verified original mechanics (IL, 1.27c)
| Topic | Evidence |
|---|---|
| Final pickup step | `<PickingItem>d__72` IL_0326-046f: specialAdd → `Item_Picked` special arg; money add IL_034d; `SetDayRespawn` IL_0353 **unconditional**; items `ItemID.Item_Picked` IL_037f, money `Item_<name>` IL_0386; `isDrone` → `DroneManager.DronePickedUp` IL_03bf; `isContractItem` → message `contract_item_found` only; `lock_parcel_after_pickup` → `GameManager.mission_strings_to_set.Add(parcel_pref)` + `parcel_strings_to_set.Remove(parcel_pref)`; `advance_story_if_picked` + matching `story_description` → `StoryManager.AdvanceStory`; Destroy IL_046f |
| Respawn | `SetDayRespawn` tiers by `item_value` (5/4/3/2, money 5), key only with XP; `<Start>d__68` removes while `daysInGame < ItemDay_<name>` unless `dontDestroyDays` / `never_destroy` |
| Random cabinets | `RandomFileCabinet.Start`: per slot `Random.Range(0,20) > 17` → hide `<slot>CabinetDisable`, activate one random element of `<slot>CabinetRandom` (UnityEngine.Random only). Real data: defaults hold no loot; each slot = 2 alternative elements with one loot object each (Madison 6 slots, Hillville 3, BankScene 81) |
| `ItemSpawner` | `Start`/`Update` only, fields `ItemSpawnUI itemObject`, `ItemID[] itemIDs`: a UI spawner, not world loot (no world identity needed) |
| Heavy | `Pickupable.PickUpHeavy` (only caller `PlayerScript.Update` IL_7cfb): carry state only (`PlayerScript.CarryItem/isCarrying`, tag `HeavyCarried`), no key, no reward; value / persistence via car trunk (`CarController.HeavyItemPlaced`, `VehiclesManager.SaveAllCarsTrunks`, `TrunkItem`), van (`VanHeavyItems.SaveItems`, `HeavyVan_`), hideout shed (`HeavyItemsShed`, `HeavyItemShed`), shop sale (`HeavyShopTrigger`, `Inventory.FindHeavyInShopAndDestroy`), drop `DropHeavy` (callers `StopCarryingItem`, `GetTazed`) |

### C. Region coverage (host catalog from the scene file; Player 1 and Player 2 independent)
| Scene (ns) | Loot | Status |
|---|---|---|
| MadisonSt (99) 869, Hillville (97) 598, PlayerHideout (0) 2, MainScene (-1000) 39, IntroHouse (-1) 16, Warehouse (91) 50, Jail (93) 168, BankScene (92) 241, Forestside Resort (94) 190, HauntedMansion (95) 72, Museum (96) 43, SwatRange (98) 23, DrugFarm (90) 84, Auto Shop (3) 0 | shared classes below | IMPLEMENTED BUT UNVERIFIED |
| PawnShop (2) | no scene in this build | n/a |

### D. Category coverage
| Category | Status |
|---|---|
| World money, ordinary valuables, unique valuables, same-name families | Shared everywhere (IMPLEMENTED BUT UNVERIFIED) |
| Keys (`destroy_if_was_picked`) | Shared as unique valuables (inventory unit; unlocking = W4.2B lock sync) |
| LiveOnly (no XP / no value / tools / `never_destroy` / `dontDestroyDays`) | Shared for the occupancy, no ItemDay_ written (vanilla re-creates them at reload) |
| Contract items | Shared; contract completion stays the host's original `ClaimReward` (Player 2 hands the item over via shared storage / drop) |
| Parcels | Shared; host applies the original `mission_strings_to_set` / `parcel_strings_to_set` change once for the accepted take |
| `deleteIfPref`, `cant_pick_reason` | Shared (presence from campaign prefs / the original refuses before PickUp) |
| Random-cabinet loot | Shared: both instances seed the original roll (cabinet census id + campaign day, `Random.state` restored); host allows one outcome per slot and occupancy (`CabinetBook`). Rolls differ from vanilla's arbitrary RNG state (same cabinet + same day = same roll) — DESIGN COMPROMISE (necessary for one shared roll) |
| Heavy loot | **BLOCKED** (Player 2 refused, no duplicate): needs its own transaction family — ownership at `PickUpHeavy`, carried-object presentation, `DropHeavy` relocation replication, trunk / van / shed deposits as host storage transactions on the original car (CarBoxSync analogue), sale counted once. Minimum prerequisite: heavy ownership + drop replication |
| Story pickups (`advance_story_if_picked`, `advance_story_if_placed_car`, `story_name`) | **BLOCKED**: `StoryManager.AdvanceStory` needs host-authoritative story sync (none exists). Prerequisite: host-side story-advance transaction + client story state application |
| Drone items | **BLOCKED**: `DroneManager.DronePickedUp` equips the picker's drone; drone equipment / upgrades are campaign state without Player-2 sync |
| Special items (`is_special`, `specialAdd`) / mission items (`isMissionItem`) / car items | **BLOCKED**: special-skill reward and mission item effects not traced/synced |

### E. Changed files
New: `src/Shared/SceneCatalog.cs`, `src/Plugin/HostLootCatalogs.cs`, `tests/W42DTests.cs` (suite 30, reads the real game files). Changed: `src/Shared/WorldLoot.cs` (`LootClass.LiveOnly`, `Neutral`/`Blocking`, new `Classify`, `TakeDay`, `TakenByKeys`, `LootEntry.Pref/Group/Outcome`, `LootBook` seeded marks + `CabinetBook`, `SupportedNamespace` = every census namespace), `src/Plugin/WorldLootSync.cs` (object-scene namespaces, host catalog decision, occupancy seeding, observer for region + MainScene, cabinet seed patch, parcel side effect, stats), `src/Plugin/WorldCensus.cs` (cabinet id map), `src/Shared/WorldTime.cs` (`RegionOf`, MainScene in-region rule + reset on region change), `src/Shared/Protocol.cs` (0.17.0 / 28), `tools/build.ps1` (suite 30 + Managed argument); tests updated for the new rules: `WorldLootTests` 16, `WalletTests` 11/19, `W42CTests` 09, `V161Tests` A3/A7/A8/A9, version pins.

### F. Evidence
`tools\build.ps1 -Test`: **ALL 30 SUITES PASSED** (29 previous + W42DTests 17/17 on the real installed game files). Release `build\release\TS2-Multiplayer-0.17.0.zip` (971 389 B), SHA-256 `1b9d65a4c97efc673f09cd64a125ae6a51424d71d78f66eaaa69370e9a70ad88`; not deployed. Offline proves: scene-file catalogs equal the real in-game census (digests/counts from real logs), rules and transactions in simulation, source wiring. NOT proven: in-game catalog build time under Mono, cabinet seeding producing identical rolls on two PCs, any two-PC pickup.

### G. Performance
Host: one background catalog build per process (offline .NET 3.8 s for 14 scenes, ~35k transforms max per scene; transient allocations; Mono time logged as `LOOT_CATALOG ready … ms`); seeding once per occupancy (one model read + one pass ≤ 869 entries, logged); per pickup unchanged (dictionary lookups). Client: one extra registry read set (MainScene chunks) on head-revision changes; cabinet prefix once per cabinet Start. Network: no new message types; MainScene / other-region chunks are the existing `wloot0..3` keys. GC: catalog build garbage on the worker thread may cause a GC pause on the host during the main menu. FPS: not measured.

### H. Risks / open
- Mono build time and GC pauses of the background catalog build are unmeasured (main menu, before joins).
- Cabinet seed uses the campaign day at each instance's scene load; if the two loads straddle a day change, views differ — the host slot rule still prevents a second reward.
- A Player-1 cabinet pickup before the host catalog is ready (main-menu build normally finishes first) is not slot-checked.
- MainScene family members / LiveOnly objects: after the OTHER player's region change the MainScene book is re-seeded from keys — a still-present family member can disappear early for the player who did not reload (no duplicate).

## v0.16.1 — Two-PC QA fixes: loot duplicates, original join loading screen, Player-2 spawn semantics — **BUILT — PENDING MANUAL TWO-PC QA**, 2026-11-15
Mod **0.16.1, protocol 27 (unchanged)**: no wire format changed (spawn plans reuse the protocol-23 mode/reason values; `tests/V161Tests.cs` C5 round-trips every plan the host can produce). Baseline `5dda089` (0.16.0). Manual QA: `docs/TESTING.md` §36.

### 0. Confirmed on 0.16.0 (user, two PCs) — preserved, not touched
Shared host-authoritative wallet, doors/drawers/furniture, connectivity and ordinary travel: PASS. `VehicleSync`, Player2Sync inventory persistence, the wallet architecture and door/window/furniture sync were not edited.

### A. World loot duplicates
**Root cause (DEFECTIVE in 0.16.0, `WorldLootSync.AllowPick`):** every pickup outside the shared subset ran the ORIGINAL local pickup on both PCs (`NotShared(...)` → `return true`), so both players could collect the same object. Evidence: host log `WLOOT 'Pot' … not shared: SharedName`, `'Wine1' … not shared: SharedName`, while the shared path worked (`WLOOT removed '15$_sq$ycno' … (taken by Player 2)`, `p2Decided 1 p2Refused 0 moneyTakes 1`). Census (this PC's log): MadisonSt 869 loot objects, `SharedName=31` (12 names), `Heavy=48`, `Contract=13`, `RandomCabinet=12`, `Parcel=10`, `NoDays=3`, `NeverDestroy=1`, story 5; MainScene 39 (present in every region, never shared); Hillville 598 and the hideout 2 (region not shared). The client log segment with `requests 0` is a later session (no Player-2 pickup in it) and is not correlated.
**Verified original (IL):** `PlayerScript.Update` IL_7c5a `Pickupable.PickUp` (only caller), IL_7cfb `Pickupable.PickUpHeavy(float)` (only caller, right after the switch sound, no PlayerScript state set before it); `SetDayRespawn` writes `ItemDay_<name>` per NAME; `<Start>d__68` destroys while `daysInGame < ItemDay_<name>` → a shared-name family shares one key and the next load removes every member, while the others stay pickable until that reload.
**Fix:**
- Shared-name families are shared by census id (`LootRules.Classify` ignores `SharedName`); keys keep the vanilla per-name meaning (`LootKeys.Apply`, max day). Host decision: `PersistentlyTaken(cls, sharedName, hostSceneLive, hostObjectAlive, …)` — while the host has the scene loaded, the host's own object decides (a sibling's key does not make this member taken); otherwise the original reload rule.
- Player 2 (`LootRules.ClientPolicy`): Shared → host transaction; everything else (excluded classes, unsupported region, MainScene/runtime object) → **refused**, nothing happens, logged once per name; only Player 2's own unshared local drops (not in the census) are picked back locally. Heavy items: client prefix on `Pickupable.PickUpHeavy(float)` → refused.
- Player 1: original pickup for everything (never refused for excluded objects); excluded census objects get a non-blocking shadow claim, committed at `SetDayRespawn` → Player 2's copy disappears.
- Host seeding at every region load (`SeedPersisted`, replaces `SeedUnique`): every shared object the host save already removed (original reload rule on the host's keys: `ItemDay_` in the future / unique `Item_<name> = 1`) is listed taken; one FBPP model read, O(1) lookups, time logged.
- Diagnostics: `WLOOT Player-2 pickup #N of '…' (ns:hash, class[, shared-name family]) ACCEPTED by the host: item … +1 / $… credited once …; host copy removed`, `WLOOT Player 1 took '…' (…, class / not shared) -> …`, refusals with reason, `WLOOT <region> loaded: N … listed as taken (unique, family, day, ms)`; `WLOOT_STATS` + `familyTakes`, `seeded`, host `shadowClaims/shadowCommits`, client `p2Refused(local)`, `heavyRefused`, `ownDrops`.
**Status:** IMPLEMENTED BUT UNVERIFIED (PENDING MANUAL QA).
**Remaining unsupported loot (DESIGN COMPROMISE, necessary until W4.2D):** for Player 2 refused (no duplicate possible): Hillville, hideout, MainScene and every mission region; heavy items; story/mission/contract/parcel items; RandomFileCabinet contents; `never_destroy` / `dontDestroyDays` / no-XP objects; tools, special, drone, car items; keys with `destroy_if_was_picked`; numeric/ambiguous/long names. Player 1 picks them normally; in unsupported regions Player 2 still SEES an object Player 1 already took (visual only, cannot pick it). Extending regions/classes = W4.2D (PROJECT_PLAN), not started.

### B. Original loading screen during the Player-2 join
**Verified original (IL):** `MainMenu.Continue` IL_0010-002c `Deactivate[i].SetActive(false)`, IL_002e `ActivateLoad.SetActive(true)`, IL_003a `volumeDown`, IL_0041 `StartCoroutine(LoadNewSceneAsync("MainScene"))`; `StartNewGame` has the same tail; `<LoadNewSceneAsync>d__70` sets `funFactTimer = 6`, `showFunFacts = true`, then writes `loadText = GetText("loading") + " (N%)"` from `AsyncOperation.progress`; failures: no original failure path (load is a scene load). In-world checkpoint: `GameManager.LoadCheckpoint` uses `LoadPanel`/`loading_txt` (different screen, not involved).
**Root cause (DEFECTIVE):** during connect / authenticate / isolate / campaign verification (seconds to minutes when the host is not ready) the menu was fully interactive; only `Continue`/`New Game` were Harmony-gated after arming.
**Fix:** `src/Plugin/JoinLoadingScreen.cs` applies the visible part of the original loading state (Deactivate[] hidden, ActivateLoad shown, fun facts) with the original objects only, records and restores every object it touched, and disables the uGUI `EventSystem` (the F8 IMGUI window stays usable for "Abbrechen"). Rule `MenuRules.JoinLoadingScreen` (client join states, main menu, before Continue; never for the host). Hand-off right before `MainMenu.Continue()` (EventSystem back to its original state, as vanilla). `ContinueOriginal` failure now ends the join (`Fail` + `EndClient`) instead of asking for a manual Continue behind the screen. Not done: music fade (`volumeDown`, not reversible without re-implementing `MainMenu.Update`) and no progress text before the real load (no invented progress).
**Status:** IMPLEMENTED BUT UNVERIFIED (PENDING MANUAL QA).

### C. Player-2 save/load/spawn semantics
**Verified original (IL, written next to the code in `src/Shared/Campaign.cs`):**
| Topic | Method / key |
|---|---|
| Save with position | `SaveGame.SaveGameNewSystem(true, t)`: `SavePlayerPosition` (in a vehicle `SavePlayerPositionNearCar`), `SaveCarPosition`, `Saved_Pos = 1`; with `false`: `Saved_Pos = 0`; always ends in the FBPP disk write |
| Manual / quicksave / pause-menu save | `PlayerScript.Quicksave` (key `quicksave` IL_0d72, `CheckIfCanSave`, else `cant_save_now`); `GameManager.SaveToProfile` → `Quicksave(true)`; in 99/97/98 → `SaveGame.SaveGame1` → `SaveGameNewSystem(true)` (refused in a police chase / possession), elsewhere `SaveGameNewSystem(false)` |
| Autosave (optional) | `PlayerScript.tryToSave` set by `CarController.ExitRunningCar`, `Police_Manager.End_Chase`; after 1 s `CheckIfCanSave` + `Inventory.autoSaveToggle.isOn` (PlayerPrefs `AutoSave`, `Inventory.AutoSaveToggle`) → `Quicksave` |
| Travel | `GameManager.Select<Map>`: `Saved_Pos = 0`, `CurrentLocation = N`, `SaveGameNewSystem(false)` |
| Quit | `GameManager.LoadMenu` / `Inventory.QuitGame(false)` → `SaveGame.LoseGame` (empty): no save; `QuitGame(true)`/`QuitGameDesktop(true)` → `QuitGameIE` → `SaveOnTheRun` → `Quicksave(true)` |
| Load | `MainMenu.Continue` → MainScene → `GameManager.Start`: hideout 0 / pawn shop 2 / Auto Shop 3 / heists / jail / intro fixed spawns; Verwood 1 MainScene default; Madison (Story > 3) / Hillville: `Saved_Pos 0` → `CarController.IsStartingCar` at `leavePoints[MadisonPoint/HillvillePoint]` (`<ContinueButtonActivate>`, tag `LeavePoint`), else `SaveGame.LoadPlayerPosition`; 98 is saved with position but always loads its fixed heist spawn |
| Caught / checkpoint | `GameManager.LoadCheckpoint` (from `LoadProfile`) → `Application.LoadLevel("MainScene")` with the in-memory model (same checkpoint keys) |
| Position keys | `CurrentLocation`, `Saved_Pos`, `XPlayer..ZPlayer` are written only right before a disk save → the host's live model = its last checkpoint (exception: `MadisonPoint`/`HillvillePoint` are written when the travel menu opens, `GameManager.SetClosestPointSpawn`) |
**Root cause (DESIGN COMPROMISE → retired):** 0.16.0 kept an independent Player-2 save point (`p2spawn-<profile>.dat`, written every 5 s) and restored it after a full restart, and placed a first join near Player 1's live position.
**Fix:** `SpawnRules.Decide(live, historyId, HostCheckpoint)`. Contexts: (1) full restart, (3) host menu return + Continue, (6) first join → new host session → **host checkpoint** with the original rule (Madison/Hillville `Saved_Pos 1` → beside the saved XYZ; `Saved_Pos 0` → beside the host's own leave point; fixed-spawn regions → the original spawn, ring beside it; mission/scripted checkpoint → hideout, unchanged adaptation); (2) Player-2 disconnect/rejoin or Player-2 menu return while the host world keeps running → the **memory-only** live position of this host session (vehicle/hiding → beside it, unsafe story context → nearest leave point); (4) travel: unchanged (VehicleSync/joint travel); (5) host `LoadCheckpoint`: host-only scene reload, Player 2 keeps playing (no change). Nothing is written to disk; retired `p2spawn-*.dat` files are noticed but never read, renamed or deleted. Yaw is restored only for live positions.
**Smallest multiplayer adaptations (documented):** Player 2 never sits in Player 1's car for a travel checkpoint (beside the leave point instead); Player 2 is never loaded into a mission scene (hideout); a live rejoin in the same host session resumes the live position (the world never reverted to a checkpoint).
**Status:** IMPLEMENTED BUT UNVERIFIED (PENDING MANUAL QA).

### D. Changed files
`src/Shared/WorldLoot.cs` (Classify, Seal, PersistentlyTaken overload, `P2PickPolicy`/`ClientPolicy`), `src/Plugin/WorldLootSync.cs` (AllowPick split, RefuseP2, HeavyPrefix, ShadowClaim, SeedPersisted, diagnostics), `src/Plugin/JoinLoadingScreen.cs` (new), `src/Plugin/MultiplayerMenu.cs` (SyncLoading, hand-off, Continue failure), `src/Shared/MultiplayerLifecycle.cs` (`MenuRules.JoinLoadingScreen`, `Lifecycle.ContinueIssued`), `src/Shared/Campaign.cs` (verified save rules, `HostCheckpoint`, `SpawnRegions.LoadsSavedPosition`, new `Decide`/`Checkpoint`), `src/Plugin/CampaignBootstrap.cs` (memory-only live position, checkpoint + host leave point, no spawn files, yaw rule), `src/Shared/Protocol.cs` (0.16.1); tests: new `tests/V161Tests.cs` (suite 29), updated `W42Tests` 01-07, `W42BTests` (anchor + API), `WorldLootTests` 15, `WalletTests` (SharedName no longer excluded), version pins; `tools/build.ps1` (suite registered).

### E. Evidence
`tools\build.ps1 -Test`: **ALL 29 SUITES PASSED** (28 existing + V161Tests 19/19); plugin 0 warnings. Release `build\release\TS2-Multiplayer-0.16.1.zip` (960 407 B), SHA-256 `3f8d689e6d4a01f37a789284ec7635369b8200c3317e1997fe72724dd511ebe7`; not deployed. Wallet (WalletTests 23/23), inventory (Player2Tests 19/19, DurabilityTests 11/11, WorldLootTests 23/23), furniture/doors (W42BTests 26/26, W42CTests), vehicles (VehicleTests, HandoffTests, PassengerTests, JointTravelTests) unchanged and green. These prove the pure rules and source wiring only, not in-game behaviour.

### F. Performance
Hot paths: `AllowPick` (one census dictionary lookup + Classify per E press, unchanged order of cost); `SeedPersisted` once per region load on the host (one FBPP model read + one pass over ≤ 869 entries; time logged); `SyncLoading` per frame = one enum test (context probe only while joining); `JoinLoadingScreen.Show` at most one `FindObjectOfType` per second until found (normally once per join). Network: no new messages; Player-2 refusals send nothing; shadow commits are ordinary `wloot` chunk deltas. GC: one closure + model dictionary per region load; no per-frame allocation added. Expected FPS impact: none measurable (not measured in game).

### G. Risks / open
- Player 2 cannot loot in Hillville, the hideout, mission regions or heavy items until W4.2D (deliberate, no duplicates).
- `MadisonPoint`/`HillvillePoint` may differ from the saved checkpoint if Player 1 opened the travel menu after the last save (minor: a different leave point).
- If the `MainMenu`/`EventSystem` objects differ from the IL facts, `JOIN_LOADING` logs it and the join still works (menu possibly visible).

## W4.1B — Shared money & duplicate-free world loot (Madison Street) — **BUILT — PENDING MANUAL TWO-PC QA**, 2026-11-15
### 0. Integration onto the 0.15.0 baseline (2026-11-15)
The W4.1B wallet was developed in `D:\TS2-Multiplayer` on top of `84a7695` (0.14.3). It was ported into this tree (GitHub main `a79a861`, 0.15.0, W4.2C furniture + Hillville/hideout) as the diff `84a7695 -> wallet working tree`, applied with a 3-way merge: 15 files merged without conflict (no upstream change in WorldLoot / WorldLootSync / WorldCensus / Player2Sync / Player2Inventory / WorldTime / WorldState / Campaign / WorldMirror / CampaignBootstrap; upstream and wallet hunks in Plugin.cs and DevTestMode.cs are disjoint), 3 new files copied, versions / pins / suite list edited by hand (protocol 27, mod **0.16.0**; furniture itself did not change the wire, W4.1B does). Upstream features kept: test-campaign cancel (`DisableTestCampaign`, DevTestMode unpatch), furniture + Hillville/hideout objects (W42C 10/10). Interaction noted: object sync covers Madison / Hillville / hideout, loot sharing (`LootRules.Supported`) still only Madison -> Player 2's world money in Hillville / hideout is refused (no duplicate, but no pickup).

Mod **0.16.0, protocol 27** (integrated on the 0.15.0 furniture baseline, see §0) (registry key `wallet`, P2Inventory **v3** with `Wallet`/`Spend`, p2inv file **v5** with a wallet journal; v1–v4 still read). Design and verified IL: `src/Shared/Wallet.cs` header. Economy unchanged: no price, reward, penalty or value was touched; only the number of balances changed (two → one).

### A. Root causes
| Finding | Evidence | Verdict |
|---|---|---|
| Two independently spendable balances | `Player2Sync.Apply` wrote `rec.Money` (Player 2's own record) into the client's `PlayerScript.moneyAm`; the p2report carried the live client money back. The host's `moneyAm` was a separate balance. | DEFECTIVE vs. the requirement (by design before W4.1B) |
| World money picked up twice | `WorldCensus.FlagsOf` sets `LootFlags.Money` for `is_money`; `WorldLootSync.AllowPick` treated every flagged object as "not shared → original local pickup". Real logs: `WLOOT '15$_z$udqeo' (item 0) not shared: Money` (15×), `'15$_q$yreky'` (6×). | DEFECTIVE |
| Valuables picked up twice | Same exclusion for `destroy_if_was_picked`: logs `vase_102_2`, `alarm_102`, `uPhone Damaged_…`, `decor_102`, `Toaster`, `Lamp_table_shade102`, `D_Radio_…`, `camera103_loot` → `not shared: DestroyIfPicked`. | DEFECTIVE |
| Money cannot be "mirrored as a number" | Cecil scan: **55 `stfld PlayerScript::moneyAm` sites in 40 methods** (shops, sales, missions, jobs, contracts, payphone, pickpocket, bank, stocks, garage, car/hideout/drone upgrades, crashes, rent, fuel, drinks/food, hospital, fast travel, `GotCaught`, save clamp, load). Most purchases deduct **without** a balance check (`Shop_Manager.Buy_Item` IL_027c, `Inventory.BuyGarage` IL_001d, `Whiplist.Upgrade*` IL_0032): the UI decides affordability. | architecture input |

### B. Shared-balance ownership and persistence
- **Owner:** the host's `PlayerScript.moneyAm` is the shared balance (persisted by the host's original saves; an original checkpoint reload rolls it back together with Player 1's world).
- **Client mirror:** `moneyAm = Balance + (Local − P2Wallet)`; `Balance`/`P2Wallet` come from ONE host-committed registry entry `wallet` (16 B), `Local` is the client's cumulative counter of its own original money changes (record field `Wallet`, sent in the same p2report snapshot as the backpack → item and money are atomic). A client cannot write `wallet` (proposal → `NotAuthorized`).
- **Host apply:** `rep.Wallet − rec.Wallet` is decided with the report (`WalletRules.DecideReport`), journaled (`P2Book.WalletLog`, wallet sequence), written durably, then applied to `moneyAm`. Retransmitted / duplicate reports have delta 0 (`Unchanged`); older revisions are `Stale`.
- **Purchases:** client `Shop_Manager.Buy_Item` adds the price to `Spend` and reports at once. A report whose `Spend` grew is accepted only if `balance + net delta ≥ 0`; otherwise `Stale` → the client restores the host record (the bought item and the money return together). Host purchases are never refused (authority) → simultaneous purchases cannot overspend.
- **Persistence:** the host save gets `TS2MP_WalletTxn` exactly when the original writes `"Money"` (`SPrefs.SetInt` prefix → `Player2Sync.OnMoneyKeyWritten`; `SaveGameNewSystem` IL_0462). `BindWallet` (after `SaveGame.Start → LoadGame`, before any delta) replays journal entries above that watermark; `SavePostfix` compacts at the FBPP disk write. While the host scene loads, deltas are journaled only and applied by the next bind. Host restart: the p2inv file (v5) carries the journal.
- **Migration:** v2 records read with `Wallet = Spend = 0`; Player 2's legacy `Money` / `Bank` stay untouched in the record (dormant: never restored, never added, never spendable). The shared balance starts at the host's campaign money. The client campaign snapshot's `"Money"` = the live shared balance.

### C. Money-writer policy on the client (`WalletPolicy`, every entry with IL evidence)
- **Counted (Player 2's own action):** sales (`Sell_Item_NewSystem`, Blackbay), `Buy_Item` (checked purchase), `GotCaught`, crash/repair costs, travel damage (`SaveGameNewSystem` IL_035a, captured by an extra exit postfix), fuel refill, drinks/food/hospital/refuel in `PlayerScript.Update`, `CrowbarHit`, `SpawnAtCar`, `InviteThief`, `ResetRating`, phone services, host-validated world money.
- **Excluded (original runs, its money change reverted on the client, logged `WALLET … not credited`):** rent branch of `SaveGame.Update` (the host pays once), negative clamp of the client's `SaveGameNewSystem`, `Mission_Item.MissionComplete1`, `JobOffer.ClaimRewards`, `ContractUIObj.ClaimReward`, `Payphone.Success`, `Pickpocket_Manager.Success`, `PlayerScript.PickUpMoney`, HiddenItem +100 (one-shot exclusion armed by `HiddenItem.PickIt`). Reason: missions/jobs/NPCs/hidden items are not synchronized → repeatable / duplicated rewards.
- **Refused on the client (does nothing):** `BuyGarage`, `Whiplist.*` (4), `HouseRenovator.*` (3), `DroneUpgradePanel.BuyUpgrade`, `DroneTech.RestoreDrone`, `UpgradeIt.BuyUpgrade`, `StockManager.Buy/SellShares`, `Darkbank.Deposit/WithdrawMoney`, `Tutorial.BuyVan`, `BuyTip.BuyTipp`, `Inventory.EndCheatEdit` — they buy host/world-owned state the Player-2 record cannot hold, or would create a second balance (bank, shares). If any of these methods is missing at startup the client policy (and the mirror) is disabled, never half-installed.
- Host: every original path runs unchanged.

### D. World loot classes (Madison Street only)
| Class | Status |
|---|---|
| Ordinary world money (`is_money`, `add_money > 0`, unique name) | **Shared** (new): P2 → `lootTxn`; host `HostMoneyTake` = record `Wallet += add_money` + wallet entry + world take in ONE durable write, then keys + shared balance; client resumes the original coroutine, whose `add_money` the mirror counts into the same counter. Completion = object destroyed (same coroutine step as the money, IL_034d…IL_046f); never started / interrupted → credited once directly. A record restored before the coroutine finished arms a one-shot exclusion. |
| Ordinary valuables | Shared (W4.1, unchanged) + new host check: a take the host save already removed (`ItemDay_<name>` in the future) is `Stale` and listed as taken. |
| Unique valuables (`destroy_if_was_picked`) | **Shared** (new) with the same item rules; host refuses when `Item_<name> = 1`; at region load the host lists such already-picked objects as taken (the client sandbox has no `Item_<objectName>` keys). Keys with `destroy_if_was_picked` stay excluded (lock state). |
| Respawning loot | Original `ItemDay_` semantics (money 5 days, valuables 2–5); live taken list cleared when the region empties (W4.1). |
| Heavy, RandomFileCabinet contents, story/mission/contract/parcel, drones/special/tool/car items, shared-name families, numeric names, `deleteIfPref`, `never_destroy`/`dontDestroyDays`, `cant_pick_reason` | **Excluded** (unchanged, original local pickup, logged). World money among them, money in other regions or without a verified census entry: **refused for Player 2** (`WLOOT world money … refused`) — a local pickup would add to the shared balance a second time. |

### E. Changes
`src/Shared/Wallet.cs` (new: `WalletState`, `WalletRules`, `ClientWallet`, `WalletPolicy`), `src/Shared/Player2Inventory.cs` (record v3, wallet-aware `AcceptReport`, `MoneyTxn`, wallet journal/replay/compaction, Mark/Restore, p2inv v5), `src/Shared/WorldLoot.cs` (`LootClass`, `Classify`, `PersistentlyTaken`, `LootEntry.Money`, class-aware `DecideP2`, `ItemFacts.Key`), `src/Shared/WorldState.cs` (`WorldKeys.Wallet`), `src/Shared/WorldTime.cs` (`WorldHost.CommitWallet`), `src/Shared/Campaign.cs` (snapshot money = shared balance), `src/Shared/WorldMirror.cs` (notes), `src/Shared/Protocol.cs` (27 / 0.15.0), `src/Plugin/WalletSync.cs` (new), `src/Plugin/Player2Sync.cs` (host apply/journal/replay/publish/watermark/compaction, `HostMoneyTake`, client restore/capture, travel-damage exit postfix, `ReportNow`), `src/Plugin/WorldLootSync.cs` (classes, money path, unique seeding, money refusal), `src/Plugin/WorldCensus.cs` (`add_money`, class counts in `WORLD_LOOT_FLAGS`), `src/Plugin/CampaignBootstrap.cs`, `src/Plugin/Plugin.cs` (wiring), `src/Plugin/DevTestMode.cs` (money top-up host only), `tests/WalletTests.cs` (new, 23 cases), `tools/build.ps1` (suite), version pins in 6 tests + `package-test.ps1`, format pins in Durability/WorldLoot/Player2Lifecycle tests, W4.1 exclusion test (DestroyIfPicked is now supported).

### F. Evidence
`tools\build.ps1 -Test` (integrated tree): **ALL 28 SUITES PASSED** (incl. W42C 10/10) (plugin 0 warnings). WalletTests 23/23: Examples A/B/C, P1/P2 spend + earn, simultaneous purchases (host wins, client rolled back, never negative), simultaneous / duplicate / interrupted money pickups, duplicate results + retransmitted reports, failed durable write, reconnect (lost report, lost result), checkpoint rollback (P1 rolls back, P2 stays, idempotent), host save + restart (v5 replay + compaction), migration without resurrecting the old balance, insufficient funds, host scene loading, penalties/clamp/rent/hidden item, unsupported classes, codecs + fuzz, host-only registry key, source scan. Tests run the real `WorldHost`, registry, proposal gate, `StateMessages` codecs and `P2ClientSync` over an in-memory link; the host/client game steps are models of the plugin code. **Not covered offline:** Unity, Harmony patching, the original methods' real behaviour, the census in a real scene, real saves.

### G. Performance (offline .NET Framework, not Unity; no in-game FPS measured)
Per client frame: one `moneyAm` read + compare (`ClientWallet.Observe` + `Target` 0.009 µs, 0 GC in 1 M frames, excluding the Unity field accessors); registry parse only when the head revision changes. Host per frame: one compare (publish ≤ 10/s, only on change). `DecideReport` 0.005 µs. Network: `wallet` delta 16 B value per balance change (+ registry header), p2report +8 B. Durable write: +8 B per wallet entry (200 entries: 1.9 KB file, 0.012 ms serialize); writes happen only where a p2report/loot commit already wrote. Client Harmony: 28 patched methods (27 non-per-frame + `SaveGame.Update` prefix/postfix: one int read per frame); host: `SPrefs.SetInt` prefix (one ordinal string compare per call, ~260 call sites, save-time only).

Release: `build\release\TS2-Multiplayer-0.16.0.zip` (956,942 B), SHA-256 `a177d93a451748034004b7c237c9c4aa3dd9651a4bfcbd22d04db2c5973af51f`; plugin DLL SHA-256 `736468d93b3acf1bcff70fc69652dd50e09ae53be17a39a03399a70bce03f3c1`. Not deployed, game not launched, no save touched, nothing committed.

### H. Status / PENDING MANUAL QA / limitations
| Subsystem | Status |
|---|---|
| Shared balance (host owner, client mirror, journal, replay, purchase check) | IMPLEMENTED BUT UNVERIFIED — PENDING MANUAL QA |
| World money + unique valuables in Madison Street | IMPLEMENTED BUT UNVERIFIED — PENDING MANUAL QA |
| Client mission/job/contract/payphone/pickpocket money | DESIGN COMPROMISE (necessary until those systems are synchronized): reverted, not shared |
| Client garage / car / hideout / drone upgrades, bank, stocks, tips | INCOMPLETE: refused for Player 2 |
| Non-shop client costs (fuel, food, repairs, services) | DESIGN COMPROMISE: applied like the original penalties without a host balance check → a race can take the balance slightly below 0 (original semantics for penalties); only `Buy_Item` is a checked purchase |
| World money outside Madison / excluded money objects | INCOMPLETE: refused for Player 2 |
| Purchase while the host is loading after a P1 checkpoint load | DESIGN COMPROMISE: checked against the last bound balance + journaled deltas |
| Client minigame money (`MoneyMinigame`, PlayerPrefs) | not credited (the restore replaces the sandbox value) |
| Pre-existing item edge: report refused right before an item pickup (restore + coroutine) | unchanged W4.1 behaviour (fixed for money only) |

## W4.2C Phase B — Shared furniture interactions — **BUILT + DEPLOYED (local) — PENDING MANUAL TWO-PC QA**, 2026-11-14
Mod **0.15.0, protocol 26** (wire format unchanged; the mod version must match on both PCs). No game started by Claude. Not committed. The Phase A cancel hotfix is unchanged (its QA, TESTING §33, is still pending).

### A. Original-game facts used (IL, read-only Cecil; scene data, read-only UnityPy)
| Fact | Evidence |
|---|---|
| Furniture leaves are `Door` components; the type flags `isDrawer`, `isCupboard`, `isFridge`, `isFileCabinet`, `isGlassCabinet`, `isContainer` are read ONLY in `Door.Start` (clips `drawer open` / `dooropen2 quiet` / `drawer close`, `file cabinet open/slow/close`, `glass cabinet open/close`, `container door open/slow/close`; `disableCollisions` → layer 11 + `SetChildren`) | `Door.Start` IL_0119–IL_0302; refs scan: no other reader of the flags |
| `Door.Use`, `Door.Update` (slow branch + motion: `rotateOpen`/`useVectorRotation` via `RotateTowards`, `moveOpen` via `MoveTowards` to `OpenMove` / `SavePos`, then `Resett`), `SlowFailed`, `TimeAdd`, `OpenOnStartt` (sets `OpenMove` for `moveOpen`), `Resett` never branch on the furniture flags → the existing door replica (`WorldObjectBridge.Swing/Snap/FinishFast/Break`) is exact for furniture | `Door.Use` IL_0000–IL_017b, `Door.Update` IL_03ff–IL_05e0, `OpenOnStartt` IL_0085–IL_00be |
| Opening furniture grants nothing: `Door.Use` touches only `isOpen/openedByPlayer/opening/canUse/openSpeed`, the local player's PCB/PMB/`MakeNoise`/`noNoise` and the `DoorSound` | `Door.Use` refs |
| Other readers of `Door.isOpen`: `HidingSpot.Update` (hide prompt / tag `HidingSpot` only while its door is open), `AI` (`openedByPlayer`), cars, police | refs scan |
| `RandomFileCabinet` (Madison 2: `DOMY/Villa/Interior_114/FileCabinetFull` + `(1)`; Hillville 1: `DOMY/House 207/VILLA2211/Interior207/FileCabinetFull`): its variants are ONLY loot `Pickupable`s (wallet, projector, $50, scanner, keyboard, tablet, hard drive), never `Door`s; the three drawers `SM_File_Cabinet_Drawer (1..3)` are fixed | UnityPy `level3` / `level8` |

### B. Implementation
- `src/Shared/RegionState.cs`: `DoorType` / `DoorTypes` (shared = not `isCarDoor`; `IsFurniture`; flag table = original field names in bit order); `ObjectStateRules.SupportedNamespace` = Madison 99 + Hillville 97 + hideout 0 (`SharedRegionNames`); `ObjectPageCache` (committed view per kind, parses only pages whose revision changed, owner-per-hash so a pruned object moving pages is never falsely removed).
- `src/Plugin/WorldObjectBridge.cs`: blanket `Ordinary` / `SpecialNames` exclusion replaced by `TypeOf` + `SharedDoor` (only car doors excluded; they keep M5.0 `vdoor`).
- `src/Plugin/WorldObjectSync.cs`: capture (`LocalDoor`), initial state (`LocalState`) and apply (`Apply`) use the same rule; committed view = `ObjectPageCache` (no per-change full rebuild); inactive leaves are snapped instead of animated (an inactive `Door` never runs `Update` → `opening` would stay set → endless SkipBusy retry); counters `furniture local/applied`, `inactiveSnaps`, `pagesParsed`; furniture count per scene instance in the ready line; log texts.
- `src/Plugin/Plugin.cs` / `WorldSync.cs` config texts; `src/Shared/Protocol.cs` 0.15.0.
- No new message, no new registry key, no new state bit, no new hook: furniture rides the W4.2B Door kind (`wobj2[.p]`, `objTxn`, `objInit`, region epochs, reservations, rate limit, catalog / digest checks).
- Classification: furniture leaves before **INCOMPLETE** (local only); now **IMPLEMENTED BUT UNVERIFIED**. Doors / locks / windows in Hillville and the hideout: newly enabled, **IMPLEMENTED BUT UNVERIFIED** (same code as Madison, which is IMPLEMENTED BUT UNVERIFIED in game for W4.2B.1+).

### C. Loot safety
Opening and taking stay separate: a furniture transition commits only the door page (tested: no loot / item / XP key written). Taking contents stays the W4.1 loot path (Madison subset only; not expanded). `RandomFileCabinet` contents are flagged `RandomCabinet` by the census and stay outside shared loot (no shared identity → no double grant); their visible contents can differ per PC (original per-load roll) — aligning them would need shared loot for those items (out of scope).

### D. Evidence
- `tools\build.ps1 -GamePath "C:\Users\Dima\Desktop\Thief Simulator 2" -Test` (from Bash with a Windows-PowerShell `PSModulePath`): 27 csc builds, 0 errors (pre-existing CS0414 in Launcher.cs); **ALL 27 SUITES PASSED** — new **W42CTests 10/10** (door types; drawer / cupboard / fridge transitions incl. slow + fast finish through real snapshot + delta wire round trips to client registries and the plugin's page cache + apply rule; same-drawer race / stale / reordered; locked cabinet ordering; Hillville + hideout epochs with P2 alone in Hillville and the host in the hideout, digest refusal, host joining later; reload / disconnect resets; capacity 1142 → 1200 + Busy, 804 B pages, 8/s rate limit per player; page cache incl. 400-round randomized equivalence with the old full rebuild; loot safety; wiring), W42BTests 26/26 (2 pins updated for the new rule + Bank as the unsupported-region example), LifecycleTests 25/25, package 14/14, N1 smoke 3/3. First run: 1 failure in my own new test (a pin searched comment-stripped source); fixed.
- Does NOT prove: swings / sounds / timing in Unity, census digest equality of Hillville / hideout on both PCs, NPC interplay.

### E. Build / deploy / performance
`build\release\TS2-Multiplayer-0.15.0.zip` (27 files, manifest verified, SHA-256 `7dfdb7fd2006a8111fa71efa3ff4511f0f658db76327c6dd9b6bae4d46175c20`), plugin `TS2MP.Plugin.dll` `dc0646d0479efe70de57fb186696e7c2cfb9b62cdaa53f2db4e078c728c96f50` — **deployed** into `C:\Users\Dima\Desktop\Thief Simulator 2\BepInEx\plugins\TS2MP` (hash verified); 0.14.4 DLLs backed up in `%LOCALAPPDATA%\TS2MP\backups\pre-0.15.0-20261114-223639`. The other PC needs the 0.15.0 ZIP.
Hot paths: no new per-frame work (capture = existing `assignDoor` watch ≤ 4; `TypeOf` = 7 bool getters only on a transition / apply / once per scene instance). Committed-state refresh now parses only the changed page (before: all ≤ 12 pages + a new dictionary of ≤ 1200 entries per change). Network per furniture transition: one 19 B `objTxn` up, one page delta (≤ 804 B value) down; bounded by 8 transitions / s / player. New work in Hillville / hideout: one scene report + initial-state chunk(s) per region visit. GC: page parse ≈ 1 list of ≤ 100 structs per change. FPS impact: none expected — unmeasured (TESTING §34 item 14).

### F. Remaining unsupported / open
Breakables (`DestroyObject`, House 102 planks) local; `RandomFileCabinet` contents per PC; NPC-opened doors/furniture local (unchanged W4.2B rule); `HidingSpot` while another player opens the wardrobe [Q]; loot outside Madison not shared; garage / cat / drone untouched. Other regions (Bank, Warehouse, Museum, …) not enabled.

## W4.2C Phase A — Main-menu cancel hotfix + original world-interaction audit — **HOTFIX BUILT + DEPLOYED (local) — PENDING MANUAL QA; investigation complete (no gameplay sync implemented)**, 2026-11-14
Mod **0.14.4, protocol 26** (no wire change). No game started by Claude. Not committed.

### A. Cancelled hosting hides "Spiel beitreten" — root cause and fix
| Item | Evidence |
|---|---|
| Root cause | "Hosten abbrechen" called `StopSession` only: socket closed, systems disposed, `Lifecycle` → Offline (correct). But "Testkampagne hosten" had first run `PrepareTestCampaign` (`SaveGuard.PrepareTestHostSave` armed the test-copy redirect, `NetRunner.EnableTestCampaign` switched the records folder + DevTestMode, menu flag `_testHost = true`), and nothing undid it. `MenuRules.Join(…, testHostPrepared: true)` then refuses with `TestHostJoinText` (Join fields replaced by the restart hint), the Test section is hidden (`if (_testHost …) return`) and the Host button reads "Testkampagne hosten" (`_runner.TestCampaignActive`). A normal (non-test) host → cancel already returned to the full menu. |
| Fix | `MultiplayerMenu.CancelHost` → `StopSession` → `ReleaseTestIfDue`: only when `Lifecycle.TestReleaseDue(_worldLoadedOnce)` (prepared, offline, no world loaded in this process, not a Player-2 process, not launcher mode) → `SaveGuard.ReleaseTestHostSave` (F8 test copy only: `Armed = false`, `DevHost = false`, sandbox back to the precheck default, original `InitializePrefs.Reinitialize`, then `SaveIsolation.ReleaseError` on the active and a fresh `FBPPConfig` target: must be in the real folder and outside the copy; any failure re-arms the copy, a failed re-arm quits — fail closed) → `NetRunner.DisableTestCampaign` (records folder restored, DevTestMode disposed + its Harmony postfix removed) → `Lifecycle.TestCampaignReleased` → `MainMenu.LoadContinueTxt` refresh. The same release runs when a host start fails after the test preparation (request refused / port busy / systems failed). The prepared flag moved into the Unity-free `Lifecycle` (`TestPrepared`) so it is tested. |
| Unchanged on purpose | After a world was loaded from the test copy, the copy stays process-sticky (restart, W4.2B.2 rule). Player-2 isolation stays armed for the rest of the process (restart before solo / hosting). Join code / HMAC auth untouched. The test copy is never deleted. |
| Classification | `MultiplayerMenu` test-campaign lifecycle before: **DEFECTIVE**; now **IMPLEMENTED BUT UNVERIFIED** (PENDING MANUAL QA, TESTING §33). |

Files: `src/Plugin/MultiplayerMenu.cs`, `src/Plugin/SaveGuard.cs`, `src/Plugin/Plugin.cs` (`DisableTestCampaign`), `src/Plugin/DevTestMode.cs` (unpatch on Dispose), `src/Shared/MultiplayerLifecycle.cs`, `src/Shared/SaveIsolation.cs` (`ReleaseError`), `src/Shared/Protocol.cs` (0.14.4); tests `tests/LifecycleTests.cs` 23–25 (new), `W42BTests.cs` (2 source pins), version pins in 5 suites + `package-test.ps1`; `README.md`, `release/TS2-Multiplayer-LIESMICH.txt`, TESTING §33.

### B. Evidence
- `tools\build.ps1 -GamePath "C:\Users\Dima\Desktop\Thief Simulator 2" -Test` (run from Bash with a Windows-PowerShell `PSModulePath`; from pwsh 7 the PS 5.1 package test cannot load `Get-FileHash` — environment, not code): 26 csc builds, 0 errors (pre-existing CS0414 in Launcher.cs); **ALL 26 SUITES PASSED**; LifecycleTests **25/25** (new 23: real Lifecycle + MenuRules + LiteNetLib UDP: Host→Cancel→Join, Host→Cancel→Host on the same port, Host→Cancel→Join→Disconnect, Test Host→Cancel→Normal Host / Test Host / Join→Disconnect, world-loaded copy stays, failed test-host start; 24: release gate + target rules; 25: call order source scan), W42BTests 26/26, package 14/14, N1 smoke 3/3. Intermediate runs failed only on my own test window (25) and one W42B source pin; both fixed.
- IL: `InitializePrefs.Reinitialize`, `FBPP.Start/GetSaveFile/CheckSaveFileExists` (re-initialising on the real folder = the game's own startup step).
- Proves the state machine, gate and cancel ordering offline. Does NOT prove SaveGuard's release against the real FBPP in game.

### C. Build / deploy
`build\release\TS2-Multiplayer-0.14.4.zip` (27 files, manifest verified, SHA-256 `64718c492b362d20c5cdf389665039bcbd0a6436b8c968b02e5fe413bad26183`), plugin `TS2MP.Plugin.dll` `779df2b9de0181a119b77b6f28b20ffea427a7843eb6d0d36248218cd6c1178b` — **deployed** into `C:\Users\Dima\Desktop\Thief Simulator 2\BepInEx\plugins\TS2MP` (hash verified); previous DLLs backed up in `%LOCALAPPDATA%\TS2MP\backups\pre-0.14.4-20261114-203125`. The other PC needs the 0.14.4 ZIP.
Performance: no per-frame code added. Cancel (menu only, once): one FBPP re-initialisation (one save-file read) + one `FindObjectOfType` for `LoadContinueTxt`. Network: none. GC: negligible. FPS impact: none expected in the world (unmeasured).

### D. W4.2C investigation (read-only; IL + UnityPy scene reads) — see `docs/research/`
| System | Key verified facts | Current MP status |
|---|---|---|
| Furniture (`FURNITURE_SYSTEM.md`) | Drawers/cupboards/fridges/cabinets/containers are `Door` (same flow, no save key); breakables `DestroyObject` (crowbar, one-shot, no save key except `Mission_Complete` objects); `RandomFileCabinet` rolls per load | furniture leaves excluded by `WorldObjectBridge.Ordinary` → **INCOMPLETE**; breakables local; loot inside shared (W4.1) |
| House 102 fence (`DESTRUCTIBLES_SYSTEM.md`) | 2 stages: `PLANK DESTROYABLE/plywood_001a`, `DESTROYABLE PLANKS/Destroy` (+ blocking `Collider` in `normal_objects`); passage after stage 2; reset on reload | local only → **INCOMPLETE** |
| Hideout / garage (`HIDEOUT_SYSTEM.md`) | `Inventory.BuyGarage` −8000, `Garage.BoughtSeq` swap, `garage = 2` committed at save; gates stolen-car delivery, a story step, skill nodes; hideout `Door` 43 | Player-2 purchase loses money and the flag → **DEFECTIVE** (outcome); hideout doors local |
| Cat (`CAT_SYSTEM.md`) | `CatAI.TouchCat`: once per in-game week (`catty1` = week + 1) + once per scene instance; 25 XP (100 with `CatStuff`) | Player 2's reward repeatable per join and its XP discarded (XP keys are `World`) → **DEFECTIVE** (low impact) |
| Drone (`DRONE_SYSTEM.md`) | inventory item with `ItemID.droneObject`; deploy only in 6 regions; upgrades write prefs + may advance the story | drone never sent → remote player sees nothing (**INCOMPLETE**); drone items excluded from shared drops/loot by design; P2 upgrades reset at rejoin (**DEFECTIVE** outcome) |
| Other regions (DRONE_SYSTEM §7) | only two namespace whitelists are Madison-specific; Hillville counts fit `MaxPerRegion` | enabling = census digest check + whitelist + QA, no architecture copy |

Architecture recommendation (not implemented): (1) furniture → reuse `WorldObjectSync` Door kind (lift the filter per type); (2) breakables → new census kind + RegionLife bit + replica bridge in a small `WorldBreakableBridge` used by `WorldObjectSync` (no new sync system); (3) garage / cat / drone upgrades → a separate host-authoritative **campaign transaction** component (`CampaignTxnSync`: txn id, idempotent replies, debit-once) — not in `VehicleSync`, `WorldSync` or `Plugin`; (4) drone visibility → a presenter next to `RemoteAvatar` fed by an optional player-snapshot extension. Recommended order: furniture → House 102 / breakables → Hillville + hideout namespaces → campaign transactions (garage, cat, drone upgrades; needs the economy decision) → drone presentation.

### E. PENDING MANUAL QA / open
TESTING §33 (cancel cycles, real-save integrity after release). Open decisions: cat reward per player vs shared; who pays for the garage before shared cash exists (interim: refuse Player-2 purchase); whether Player-2 XP becomes persistent. Unknowns: writer of `CatStuff`; furniture share of Madison's 1142 doors; whether NPCs use furniture; plank stage reachable through the plywood.

## W4.2B.3 — Main-menu multiplayer lifecycle & focused stability hardening — **BUILT — PENDING MANUAL TWO-PC QA**, 2026-11-14
Mod **0.14.3, protocol 26** (no wire change; the mod version still has to match on both PCs). Input: the W4.2B.3 prompt, the user's report (crash / corruption when hosting from inside a car; host sees a floating car while Player 2 drives), the newest local logs (`20261114-005258_game_21976` = Player 2 only; no F8-host log exists on this PC). No game started by Claude. Not committed.

### A. Root causes
| Finding | Evidence | Verdict |
|---|---|---|
| Hosting from inside a car corrupts the session | (1) **Late attach order**: the in-world F8 host built the session systems inside a running world. `WorldSync.Update` runs before `VehicleSync.Update`; in that first frame `ProbeRegion` succeeds at once and `WorldHost.SetPlayerRegion` → `AfterFleetChange` runs with an EMPTY fleet; then `VehicleSync.Bind` → `EnsureHostFleet` → `FleetBook.Place` sets `Holder = 0` and no later fleet change re-assigns it (`ReassignHolders` only runs from `AfterFleetChange`). `Reconcile` then treats the host's own car as another player's: Madison → `Hidden` → seated host gets the original `CarController.ExitCarImmidiately` mid-drive ("must be released … leaving it first"), on foot the car is `SetActive(false)`; hideout → `ParkedOther` (kinematic, EVP paused, no snapshots). The launcher host never hit this: its log `20261113-235825_host_a19f6fbb` shows `FLEET_LOAD`/`VEHICLE_BIND` at 23:00:53 and `REGION local none -> MadisonSt` 11 s later → holder P1 → `Real`. (2) **In-world input lock**: IL `CarController.EnterVehicle` sets `PMB.canMove = false` / `is_in_vehicle`, never `PMB.enabled = false`, so `MultiplayerMenu.LockPlayer`'s "free movement" precondition passed while seated and toggled `PMB.enabled`, `PCB.enabled`, `cursorLock` and Rewired `isPlaying` on a driving player. | Established from code + the launcher-host log order; **not confirmed by a host log of the failing run** (only Player-2 logs were submitted). (1) is reproduced offline by LifecycleTests 22. Both paths are removed. |
| Host sees a floating car while Player 2 drives | Body pose path identical for both directions (holder sends `lc.T.position`, observer `Rb.MovePosition` kinematic + interpolation). One verified deviation from the mirrored original: EVP brackets its visual wheel raycast with `DisableCollidersRaycast` / `EnableCollidersRaycast` (`VehicleController.Update` IL_00ca / IL_0117: own non-trigger, non-wheel colliders on layer 2, excluded by mask -5); the W4.2B.2 observer mirror cast the same ray with the car's body colliders enabled, so it could stop on the car itself (or keep a stale pose via the ignore-layer branch). Why only P2-driving shows it is **not established**. | Fidelity fix applied (own colliders skipped); **cause of the reported floating NOT established** → `VEHICLE_GROUND` diagnostics on driver and observer. No height offsets. |

### B. Architecture decision: listen in the main menu, before the world loads
The F8 host is prepared in the main menu: `SessionNode` listens (join code + HMAC challenge unchanged) and **all session systems are attached before the save loads** — exactly the developer launcher host's order, in use since M1. Joins are refused with the retryable `HostNotReady` (checked at the connection request AND again after authentication before `Welcome`, `SessionNode.SendWelcome`) until `HostReadiness` passes: InWorld, `loadedMap`, player, valid profile, 3 s settle, systems, region, Player-2 record, and new **vehicles bound + fleet registered** (`VehiclesPending`). Rejected alternative: listening only after the world loaded would keep the late attach into a running (possibly seated) world, i.e. the defect above. Port conflicts are reported in the menu where the port can still be changed.

### C. Changes
- `src/Shared/MultiplayerLifecycle.cs`: `MpState.HostArmed`; `MenuRules.MenuOpens` (main menu only); `MenuRules.Host` = main menu only (`HostFromWorldText`); `HostTick` keeps the armed session in the menu before any world and ends it in the menu after the world; client `EndSession` 1.5 s after a return to the main menu (grace for the `SaveGame.LoseGame` exit report); `HostFacts.VehiclesPending`.
- `src/Plugin/MultiplayerMenu.cs`: window opens only in the main menu (F8 elsewhere: ignored, logged ≤ 1/30 s); in-world input lock removed (no PMB/PCB/cursor/Rewired writes left); `StartHost(bool test)` (rule check → optional test-campaign isolation → listen → attach systems); "Testkampagne hosten" = isolation + host in one step; host readiness at 4 Hz with `HOST_READINESS` transitions for both host kinds; Player-2 menu return ends the session.
- `src/Shared/WorldTime.cs` `WorldHost.FleetInitialized` + `src/Plugin/VehicleSync.cs` `EnsureHostFleet`: holder invariant re-established right after fleet placement (no-op while the region is unknown); `HostFleetReady` for readiness.
- `src/Plugin/VehicleSync.cs`: `NearestForeignHit` (RaycastNonAlloc, mask -5, triggers ignored, skips `IsChildOf(car)`) used by `SuspensionPose`; `ReadWheels`; `GroundFrame` / `LogGround` (`VEHICLE_GROUND`, config `Vehicles.GroundDiagnostics`, default on).
- Bounded logging instead of silent `catch { }`: `Plugin.cs` `DisposeSystems` → `Release<T>` (`SESSION_CLEANUP <system> dispose failed`), menu dispose; `Player2Sync` final record write + exit capture + quarantine; `CampaignBootstrap` quarantine; `CarBoxSync` shutdown release; `VehicleSync` shutdown passenger exit.
- `src/Plugin/Plugin.cs` config texts, `NetRunner.Vehicles`; `src/Shared/Protocol.cs` 0.14.3.
- Tests: LifecycleTests 01/02/06/07/12/14 rewritten for the new rules, 18–22 new (menu-only matrix, Player-2 menu return incl. travel / flicker, armed host over real UDP through menu → loading → world with facts arriving one by one, source rules, fleet holder order); W42BTests 25/26 updated; version pins; package test (README wording).
- Docs: `README.md` (stale 0.12.0 status replaced), `release/TS2-Multiplayer-LIESMICH.txt`, `docs/DIRECT_CONNECT_SETUP_DE.md`, TESTING §32, CODEBASE_MAP.

### D. Trust limitations when host object metadata is unavailable (documented, unchanged)
The host only has a census (object catalog / story flags) of regions it loaded itself in this session. Without it: door / lock / window ids from Player 2 are accepted **UNVERIFIED** (only the scene digest of the first accepted report is pinned) and pruned once the host censuses that region (`RegionStateBook.PruneUnknown`); the host cannot apply `Restricted` (story locks / mission windows), so Player 2's own fail-closed prefixes are the only story guard there; minigame success is always trusted. Pre-placed loot fails closed instead (Player 2 cannot take loot in a region without a live host catalog). These are client-trust boundaries, acceptable for a two-friend co-op session, not anti-cheat.

### E. VehicleSync extraction boundaries (identified, NOT performed)
3289 lines, one shared state (`_local` cars, `_ride`, `_take`, `_jStage`). Safe seams in order of risk: (1) observed wheels + ground diagnostics (`BindWheels`…`LogGround`, ~1283–1648; presentation only, reads `LocalCar` fields); (2) host fleet persistence (`EnsureHostFleet`…`FlushFleet`, ~611–725; host-only, FleetStore/Writer); (3) player placement / fall guard (`TryPlace`…`Teleport`, ~2915–3178; also used by CampaignBootstrap); (4) car doors (`DoorFrame`…`SlowDoorFrame`, ~1649–1820). High-risk, keep in place until their QA is done: passenger ride (`SendRide`…`ForceExitRide`, `SeatInteraction`, ~2010–2600) and joint travel (`JointFrame`…`JointRecover`, ~1868–2005), both entangled with `Reconcile`.

### F. Evidence
- `tools\build.ps1 -Test`: 26 csc builds, 0 errors (pre-existing CS0414 in Launcher.cs only); **ALL 26 SUITES PASSED** (LifecycleTests 22/22, W42BTests 26/26, package test 14/14, N1 two-process smoke 3/3). First full run also passed; the second run followed the README / package-test wording change.
- IL (read-only Cecil): `CarController.EnterVehicle`, `PlayerScript.ActivateControls`, `PlayerMotorBehavior` lifecycle, `EVP.VehicleController.Update / UpdateTransform / DisableCollidersRaycast / FindColliders`.
- Proves: rules, state machine, UDP gating and the fleet-holder order behave as designed offline. Does NOT prove anything in game.

### G. Release / performance
`build\release\TS2-Multiplayer-0.14.3.zip` (27 files, manifest verified inside the ZIP, SHA-256 `c4f0a708004c785ef99fe3f13d13e225cfd8dab9ba41a4bcc03152587505b895`), plugin `TS2MP.Plugin.dll` `a0dd2543cc4807b3ccca586469c9e4ae68960d3cde1c990379ba69fc756a8a06`. NOT deployed into the local game folder by Claude (install the ZIP on both PCs).
Hot paths: observed-wheel ray now `RaycastNonAlloc` (≤ 8 hits, no allocation) instead of `Raycast`, same count (≤ 4 per observed car per frame); `GroundFrame` = one bool + per-car time compare per frame, ≤ 1 log line (≈ 6 rays + one StringBuilder) per moving car per 5 s, 240 lines cap; host readiness 4 Hz instead of every frame while hosting; menu: no per-frame work in the world besides one key check. In the main menu an armed host runs the session systems (as the launcher host always did). Network: unchanged. FPS impact expected negligible — unmeasured.

### H. PENDING MANUAL QA / open
Everything in TESTING §32. Open: real cause of the floating car (needs both `VEHICLE_GROUND` logs); whether a TS2 save can restore the player seated in a car (§32 6); drawers, Hideout garage, cat, drone, police, missions remain documented for later research.

## W4.2B.2 — Broken doors, passenger legs, observed car height, F8 multiplayer test campaign — **BUILT — PENDING MANUAL TWO-PC QA**, 2026-11-13
Mod **0.14.2, protocol 26** (Welcome carries the host's test-campaign flag). Input: user findings + the two-PC internet log `20261113-192322_game_20044` (0.14.1, this PC = Player 2). No game started by Claude. Not committed.

### A. Root causes
| Finding | Evidence | Verdict |
|---|---|---|
| Broken door cannot be closed | IL: `Door.brokeHinge` is written only by `Door.OpenDestroyed` (stfld) and never cleared; its only reader is `PlayerScript.Update` IL_4852, which skips the whole door branch (`brtrue IL_4980`: no prompt, no Use / slow use / relock). | **Vanilla behaviour, not a multiplayer regression** - kept. Shared rules already match (host refuses closing, replica `Diverged`); the region reload restores the door as in vanilla. |
| Own legs visible as passenger (first person) | IL: `LegsController.Update` IL_0001..IL_0053 deactivates `legsObj` only while `PS.is_in_vehicle`, drone, `isHiding` or `!PMB.enabled`, else re-activates it every frame. The driver's `CarController.EnterVehicle` IL_00d4 sets `is_in_vehicle`; the passenger adapter never does (it would enable the driver's exit / storage / input paths). | Multiplayer gap since M4.3 (0.6.0). |
| Car slightly above the ground on the passenger's PC | The observed car has the EVP `VehicleController` paused; EVP places `wheelTransform` in `UpdateTransform` (IL_0127..IL_024a). Paused, the wheels kept the pose from this instance's last simulation / the prefab while the body follows the driver's physics pose (`lc.T.position`, unchanged since M5.0) - wheels off the road. | Inferred from code (not visible in logs); since M5.0 (0.5.0). |

### B. Changes
- `src/Plugin/VehicleSync.cs`: postfix on `LegsController.Update` hides `legsObj` while the local player is seated as passenger (the original in-vehicle outcome; nothing else, `is_in_vehicle` still never set, cleared on Dispose). `SuspensionPose`: observed wheels placed exactly like EVP's visual mode (ray from `collider.transform.TransformPoint(center)` along -up, `suspensionDistance + radius`, mask -5, triggers ignored; hit → `distance - 0.95 r`, none → `suspensionDistance + 0.05 r`; position = collider position - up x d); only for cars observed here.
- F8 multiplayer test campaign: `src/Shared/SaveIsolation.cs` (`TestCampaignDataDir` → `<data>\testcampaign`), `src/Shared/MultiplayerLifecycle.cs` (`MenuRules.PrepareTest`: main menu, before any world was loaded in the process, not a Player-2 process, once; `Join` refused in a test-host process), `src/Shared/Protocol.cs` (Welcome flag byte, 26 / 0.14.2), `src/Shared/SessionNode.cs` (`TestCampaign` / `HostTestCampaign`), `src/Plugin/SaveGuard.cs` (`PrepareTestHostSave`: same redirect + guards + one-time copy as the developer host, in `<testcampaign>\host-save`; `SelectClientSandbox`: test or normal sandbox before arming, fixed per process), `src/Plugin/Plugin.cs` (`EnableTestCampaign`: all TS2MP records of the process in `<testcampaign>`, test conveniences), `src/Plugin/MultiplayerMenu.cs` (section "Mehrspieler-Testkampagne", banner "TESTKAMPAGNE AKTIV", host flag, client sandbox selection + mismatch refusal), `src/Plugin/DevTestMode.cs` (second entry point; money floor 1,000,000 → top-up 2,000,000).
- Tests: W42BTests 23-26; version pins 26 / 0.14.2. README (test campaign section). TESTING §31.

### C. Test campaign lifecycle and protection
Host: F8 in the main menu (no world loaded yet in this process) → `SaveGuard.PrepareTestHostSave` arms the redirect to `<testcampaign>\host-save` (copied once from the real folder while it has no save; real folder only read) and re-initialises FBPP there - the same late-arming path proven for Player 2 since N1.2 → the original Continue loads the copy → F8 Host (unchanged readiness: a fully loaded world). Every TS2MP file of the process (Player-2 record with a NEW history id - the test folder has no record, `Player2Sync.LoadBook` creates one and writes it only into the test save -, spawn, fleet) lives in `<testcampaign>`. Player 2: normal join from the main menu; the Welcome flag selects `<testcampaign>\client-sandbox` before arming and the test records before the systems are built; a later join with another campaign type in the same process is refused (restart). Skills: original `Learn_Skill` + max upgrades on both instances (the host's `Skill_*` keys also reach Player 2 in the campaign snapshot); points are not needed because the skills are learned directly. Money: local `moneyAm` top-up on each instance while isolated; Player 2's balance reaches its test record through the normal p2report path (single value, no extra network transaction). Steam achievements and PlayerPrefs writes are blocked on both while isolated. Solo / normal multiplayer after a test session: restart the game.

### D. Evidence
- `tools\build.ps1 -Test -Deploy`: 26 csc builds, 0 errors (pre-existing CS0414); **ALL 26 SUITES PASSED**; W42BTests **26/26** (new: vanilla broken hinge, passenger legs source scan, EVP wheel mirror, Welcome flag codec / folders / menu matrix / isolation order / money). One intermediate run failed W42Tests 08 (the F8 menu may not contain the words "Neues Spiel" - host hint reworded) and LifecycleTests 12 (method name collision with the `Arm` scan - renamed); both pass now.
- IL (read-only Cecil): `PlayerScript.Update` door branch, `Door.brokeHinge` writers/readers, `CarController.EnterVehicle`, `LegsController.Update`, `EVP.VehicleController.UpdateTransform/UpdateSuspension`.
- Release `build\release\TS2-Multiplayer-0.14.2.zip` (see §E). NOT verified in game.

### E. Release / performance
`build\release\TS2-Multiplayer-0.14.2.zip` (27 files, manifest verified inside the ZIP, SHA-256 `48800fe0a994fde46271c7c845a247a79dc532a9121f6002d92057c2a772a76e`), plugin `TS2MP.Plugin.dll` `02801e0e4ba2d981604ebc57a8e6fa6f1977888ce0fcdb078ae26d1d1750fabe` (also deployed in the local game folder); package-test 14/14. Both PCs need 0.14.2 (protocol 26). The 0.14.0 plugin backup from W4.2B.1 stays in `%LOCALAPPDATA%\TS2MP\backups\pre-0.14.1-20261113-184428`; the 0.14.1 build is in `build\release\TS2-Multiplayer-0.14.1\`.
Per frame: legs postfix = one static/null check (+ one `SetActive(false)` while seated); observed cars ≤ 4 raycasts each (≤ 8 total). Test mode: one time compare per frame, work every 2 s. Network: +1 byte in Welcome. FPS impact expected negligible - unmeasured.

## W4.2B.1 — Gameplay regression fixes + developer test mode — **BUILT — PENDING MANUAL GAMEPLAY QA**, 2026-11-13
Mod **0.14.1, protocol 25** (the host commits a door / window-sash "slow mark dropped" transition). Input: the user's two-instance run 2026-11-13 17:34 with 0.14.0 (TESTING §30 header). No game instance was started by Claude. Not committed.

### A. Root causes (code / IL / log evidence)
| Regression | Root cause | Since |
|---|---|---|
| Driver stays in first person (Player 2 drove; Player 1 as passenger followed) | `CarController.RunCar` IL_021b reads `SPrefs.GetBool("TPP")` = `FBPP.GetBool(key, false)`; vanilla writes `TPP = true` in `MainMenu.StartNewGame` IL_003c / `StartFreeMode` IL_002f. Since W4.2 the client sandbox holds only the host snapshot, which drops `TPP` (LocalPreference, correctly not Player 1's value); `SaveGuard.CaptureLocalPreferences` returns silently while FBPP is not initialised - always the case in launcher mode (armed at startup), and in F8 mode whenever the client's own save has no `TPP` → key absent → first person. The passenger follows the driver's mode (`VehicleFlags.Tpp`, unchanged). The `VehicleSync` camera code is unchanged since v0.12.0 (`git diff 773292e` only adds the spawn helper). | **0.13.0** (predates 0.14.0); v0.12.0 seeded the sandbox with the client's own save incl. `TPP` |
| Early client accepted in the host's main menu (`CAMPAIGN snapshot NOT sent … not bound`) | `SessionNode.HostGate` was only installed by the F8 host (`MultiplayerMenu.StartHost`); the launcher's fixed-role host listens from startup without a gate. The client connected 4 s after the host process started, received Welcome + registry, never a campaign. | 0.13.0 |
| Relock → unlock: door stuck open | `Reconcile` applies kinds in the order Lockpick, LockedWindow, Door. A relock (`Door.ResetLock`: close + `Lockpick.RelockDoor`) commits lock 0 + door closed together; the replica relocked first (tag `Lock1`), then `WorldDoorRules.Decide` returned `SkipLocked` for the CLOSE ("not usable → wait"), so the door stayed open until somebody unlocked it again. In the user's run the door also diverged because its crowbar break was never shared (next row). | 0.14.0 |
| Crowbar door: lock open remotely, leaf not swinging | User log: crowbar on lock `43FDDB54` (0.86 s = the crowbar's 0.2 + 0.6 s waits) produced `Set Lockpick -> 1` but **no** door proposal; the only silent exit of `WorldObjectSync.LocalDoor` is the type filter `Ordinary` (gates were excluded together with furniture). The leaf's exact type cannot be recovered from these logs (it is logged now). Also: `Break` on a disabled `Door` (lock-gated leaf) set the fields without a swing until the lock replica enabled it. | 0.14.0 |
| Hold-E doors not visible / wrong | No door proposal at all in either log (same silent filter for the doors used); in addition the replica swing ran at a constant 45 x mult (original: ramp to 17, later 70) and could not follow an early release (`Door.SlowFailed` → 150 x mult; the host answered such a change `Unchanged`). | 0.14.0 |

### B. Changes
- `src/Shared/Campaign.cs`: `CampaignPolicy.LocalBoolDefaults` (`TPP = true`, the original new-campaign value); `ApplyLocalPreferences` fills a missing local preference with it (never the host's value).
- `src/Plugin/SaveGuard.cs`: `RefreshLocalPreferencesFromSandbox` (the in-session camera choice survives a menu-return snapshot); `InstallDevHost` + `SeedDevHostSave` (developer host plays a copy of the real save in `<data>\devtest\host-save` with the same redirect + guards; copied only while the copy has no save; the real folder is only read).
- `src/Plugin/CampaignBootstrap.cs`: refresh before apply; a snapshot that cannot be built (record not bound) is deferred and sent once the record is bound (defense in depth).
- `src/Plugin/MultiplayerMenu.cs`: the launcher host installs `HostGate` = `HostReadiness.Check` (4 Hz, transitions logged as `HOST_READINESS`); intentional waiting for a loading host unchanged (client retries `HostNotReady` every 5 s).
- `src/Shared/RegionState.cs`: `Decide` - closing never waits for the lock tag (opening still does); `ObjectStateRules.SlowFinish` (host commits slow → fast for doors and window sashes); `WorldDoorRules.FastFinish` (replica rule).
- `src/Plugin/WorldObjectBridge.cs`: gates shared (car doors + furniture stay local); `Break` enables the Door behaviour first (as `Lockpick.DoorUnlock` IL_006d does before `OpenDestroyed` in `CrowbarBreakin`); slow replica = the original `Door.Update` speed profile driven through `openSpeed` (`SlowTick`; `openingSlowly` stays false on the replica so the local HUD fill / mouse / movement are never touched), original squeak; `FinishFast` mirrors `SlowFailed` IL_0065..IL_016a minus the actor's effects.
- `src/Plugin/WorldObjectSync.cs`: the actor's watch tracks the slow phase and proposes the fast finish; the replica applies it; non-shared door types are logged once; `WOBJ_STATS` written every 30 s when changed (it was never logged).
- `src/Plugin/DevTestMode.cs` (new), `src/Plugin/Plugin.cs` (`-ts2mp-devtest 1`, loopback + no join code only, data folder forced to `<data>\devtest`, host save redirected), `src/Launcher/Launcher.cs` (command `devtest`, menu entry 4).
- `src/Shared/SaveIsolation.cs`: `DevTestDataDir`. `src/Shared/Protocol.cs`: 25 / 0.14.1. Tests + version pins; `release/TS2-Multiplayer-LIESMICH.txt` (gates / hold-E wording).

### C. Developer test mode (manual QA only)
Launcher `devtest` / menu 4 → `-ts2mp-devtest 1`. The plugin accepts it only in launcher mode with loopback bind/connect and no join code; F8 mode never parses it and the player release contains no launcher. Isolation: every TS2MP file lives in `%LOCALAPPDATA%\TS2MP\devtest\` (Player-2 record, spawn, fleet, client sandbox, logs, session state); host save = copy in `devtest\host-save` (redirect + FBPP / File / PlayerPrefs / achievement guards, runtime check every 2 s → quit on failure). Conveniences run only while the save target is verified isolated: all skills via the original `Skill_Manager.Learn_Skill` (`Skill_Manager.Start` postfix + a once-per-load fallback), extra skills at `maxUpgrades`; money topped up to 1,000,000 whenever below 250,000 (Player 2's money reaches its isolated record through the normal report path). No story, mission, XP, level or item is touched; tools are bought by the tester.

### D. Evidence
- `tools\build.ps1 -Test`: 26 csc builds, 0 errors (pre-existing CS0414 in Launcher.cs); **ALL 26 SUITES PASSED**; W42BTests **22/22** (17 previous + 5 new: relock → unlock replica sequence, crowbar + gates, hold-E slow / fast finish incl. window sash, driving-camera default, launcher readiness + deferred snapshot + developer isolation / source scans); version pins 25 / 0.14.1 in CarBox / Handoff / Passenger / W42 / W42B / package tests.
- IL (Cecil, read-only): `RunCar`, `SPrefs.GetBool`, `MainMenu.StartNewGame/StartFreeMode`, `Door.Update/Use/SlowFailed/OpenDestroyed/OpenOnStartt/Resett/ResetLock/Start`, `Lockpick.DoorUnlock/RelockDoor`, `PlayerScript.CrowbarBreakin` coroutine, `LockedWindow.UnlockWindow`, `Skill_Manager.*`, `SkillPage.LearnSkill*`, `FBPP.SetInt/SaveSaveFile`.
- Release: `build\release\TS2-Multiplayer-0.14.1.zip` (hashes in §F). NOT verified: anything in game.

### E. Performance (no in-game measurement)
Added per frame, Madison only: one `SlowCount` compare (+ ≤ 8 `openSpeed` writes while a replica hold-E swing runs), one `openingSlowly` read per watched slow door, one time compare for the 30 s stats. Launcher host: readiness check at 4 Hz. Developer mode: one time compare per frame, work every 2 s. Network: + one 19 B transaction (+ ≤ 804 B page delta) per hold-E swing released early. GC: nothing per frame (stats string every 30 s only when changed). FPS impact expected negligible - unmeasured.

### F. Release / deployment
`build\release\TS2-Multiplayer-0.14.1.zip` (27 files, manifest verified inside the ZIP, SHA-256 `6f4b8f155f39d07c6b9d15e4731fc6005a16c7eb3f1d6d2531c7f29b7b17be21`), plugin `TS2MP.Plugin.dll` `ee292be788477d87632cec88aed181b13ca7c1b74e4150a298bdbbd6413803cf`; package-test 14/14. The same plugin is deployed in the local game folder (`tools\build.ps1 -Test -Deploy`); the previous 0.14.0 plugin (`117b7e11…`) + LiteNetLib + manifest are backed up in `%LOCALAPPDATA%\TS2MP\backups\pre-0.14.1-20261113-184428`. Developer launcher rebuilt: `build\TS2-Multiplayer-Launcher.exe` (command `devtest` / menu 4). No game instance was started; the real save folder was not touched by this work.

## W4.2B — Shared doors, locks (lockpicking) and windows in Madison Street — **BUILT — PENDING TWO-PC MANUAL QA**, 2026-11-13
Mod **0.14.0, protocol 24** (`objTxn` v2 19 B with op + region epoch; new proposals `objScene`, `objInit`; registry `wrgn` + paged `wobj<kind>[.<page>]`). Research: `docs/research/*_SYSTEM.md`. Not committed.

### A. Architecture (src/Shared/RegionState.cs, src/Plugin/WorldObjectSync.cs, WorldObjectBridge.cs, WorldCensus.cs)
- **Region epochs + ownership:** a player's loaded scene instance (Unity scene handle) is reported once its Start ran (`objScene`, with the census object digest). The first reporter starts the epoch and is the **initializer**; members that change region keep membership for 4 s (brief probe gaps / reordered notifications do not reset); a member reporting a new scene instance while alone starts a new epoch (= vanilla reload); disconnect removes at once; no member left = every state cleared (vanilla reset). Simulation owner = lowest present member (host when present). Phase A's immediate `Objects.ClearRegion` on region change is replaced.
- **Canonical initial state:** the initializer sends every supported object not in its default state (open doors incl. the per-load `randomlyOpen` roll, broken hinges, unlocked locks, opened windows) in `objInit` chunks (160 entries, ≤ 20 chunks); the host commits them into paged lists (12 pages x 100 = 1200 per kind; Madison has 1142 doors) and marks the epoch initialized; every other scene reconciles silently: committed state, absent = default. Transitions are Busy until then; local changes made meanwhile are queued.
- **Transitions:** versioned per object (first committed wins), per-kind state/transition rules (broken hinge, padlock and opened window are terminal), rate 8/s, capacity 1200. **Reservations** (locks, windows): the original minigame start (`Lockpick.StartLockpicking`, `PlayerScript.BreakinCrowbar`, `LockedWindow.BeginCut`) is held in a prefix until the host reserves the object (host in place, client by proposal; refused → the press does nothing); the original then runs locally; the result hook commits (reservation consumed); the minigame ending without a result (`PlayerScript.isLockpicking` falls) releases; 120 s expiry; region change / disconnect release. Instant original actions (key, padlock, break glass, unlock from inside) are never blocked and cancel another player's reservation. Repeated `DoorUnlock` callbacks (advanced lockpick calls it once per door) are deduplicated locally and Unchanged on the host.
- **Windows:** one logical id per physical window = the census id of its `LockedWindow`; its sash `Door` (same GameObject; all 184 in Madison) maps to that id; the id is captured in the `UnlockWindow`/`BrokeWindow` prefix before the original destroys the component; sash open/slow/broken live in bits 2-4 of the window state.
- **Replica side effects:** the bridge only writes state/presentation (Door fields + `OpenOnStartt`/`Resett`/`OpenDestroyed`, lock tags / `was_locked` / colliders / `RelockDoor`, window glass objects / layer / tag / `Destroy(LockedWindow)`); `hasAlarm` is cleared before any retag (else `Lockpick.Update` would start a police chase on the replica). No DoorUnlock/BreakPadlock/UnlockWindow/BrokeWindow/CheckAlarm/noise/NPC alert/story/mission/stats/tool wear on a replica (source-scanned). The actor's original consequences (alarm, noise, stats, tool wear via the existing Player-2 inventory) run exactly once on the actor.
- **Player 2 story/mission rule:** prefixes on every progression entry (`StartLockpicking`, `BreakinCrowbar`, `DoorUnlock`, `DoorUnlockKey`, `BreakPadlock`, `BeginCut`, `UnlockWindowNoAlarm`, `UnlockWindow`, `BrokeWindow`) skip the original for Player 2 when the object is a story lock (`on_unlock_advance_story`, non-empty `story_name`, tutorial) or a mission window (`complete_mission`, tutorial, `Mission_Item`) — fail closed when unreadable, in every region; the host also refuses such ids from Player 2 when it has a census (`Restricted`). Player 1 unchanged. Postfixes run only when the original really ran (Harmony runs postfixes after a skipped original).
- **NPCs:** `Door.ResetLock` from `AI.OnTriggerEnter` (the only NPC caller) is published as `NpcSet` by the region owner and suppressed on the non-owner instance; other NPC door use (`OpenDoorNPC`, `CloseAfter`, `NPCUse`) stays local (unsupported until NPC sync).
- **Validation:** identity (census id; host catalog strict when it censused the region, else accepted as unverified and pruned when the host censuses it later), scene digest pinned per region (late census = no pin), epoch, present membership, kind/op/state/transition, reservation, initializer rules, duplicates/stale (proposal gate + versions), rate, capacity. Minigame success is trusted (stated boundary).
- **Phase 1 fix (host already in a region at F8):** `WorldCensus.CensusLoadedScenes` censuses the loaded scene once for the three object kinds only (no loot catalog, digest 0); the host initializes the epoch from its current scene, including doors opened / locks picked before hosting (read from `isOpen` / `brokeHinge` / `was_locked` / fallen padlock).

### B. Evidence
- `tools\build.ps1 -Test`: 26 csc builds, 0 errors (pre-existing CS0414 in Launcher.cs); **ALL 26 SUITES PASSED**: previous suites unchanged in count except W42Tests 13/13 (Phase A door cases 10-13 moved), version pins 24 / 0.14.0, **W42BTests 17/17 (new)** — host already in Madison, canonical random doors, 487-object initial state in 4 chunks / 5 door pages + 1200-door init, doors incl. broken, three lockpicking modes + key/padlock/crowbar/relock, single commit + duplicate auto-lockpick, rejection/cancel/expiry, same lock, windows (one id, inside/cut/broken/sash), side-effect source scans, P2 alone, host enters later, ownership transfer + NPC relock, lifetime (gap / grace / alone reload), reconnect during a reservation + initializer hand-over, validation, codecs/fuzz/scans.
- **Real game, one PC, developer Local Test (2026-11-13, plugin from the final source except a README change):** host auto-continued its save at the hideout; Player 2 restored into MadisonSt (seeded rejoin record from the previous Local Test). Client census `MadisonSt shared=1402 digest=FF97911A windowSashes=184 storyOrMission=4`; `scene report → Accepted`; host `epoch 1 started (initializer P2)`; client `initializer … 11 non-default object(s) (doors 11)` (previous load: 9 → per-load roll confirmed); host `chunk 1/1: 11 state(s), 11 unverified -> initialized`; client `ready: epoch 1 … owner=P2`. Dev hook `TS2MP_DEV_WOBJ` drove the ORIGINAL methods: `Door.Use` → `proposed Set Door … -> 1` → host Accepted; `Lockpick.DoorUnlock` (lock on `Door_0_Mesh`) → `Set Lockpick -> 1` → Accepted; `LockedWindow.UnlockWindowNoAlarm` (`O-Window-2_L`) → `Set LockedWindow -> 5` → Accepted; reservation through the real gate → host `reserved for P2` → client released it (target out of reach) → host `released`. No ERROR in either log. A first run found a dev-hook defect (it picked an inactive cabinet lock whose `Start` never ran → NRE inside the original `DoorUnlock`; hook now picks only active objects).
- NOT exercised in game: keyboard interaction, both players in Madison (replica swings/glass/locks visually), host entering an active region, late census in game, NPC relock, reconnect, two PCs.
- Saves: real `saveData.thief` / `saveInfo0.txt` byte-identical after the runs; the host instance's original load rotated its own `backups/saveData_backup3*` files and Unity analytics (vanilla, as in Phase A); the client wrote only its sandbox. Backup before deployment: `%LOCALAPPDATA%\TS2MP\backups\pre-0.14.0-20261113-170216` (99 files, save hashes verified). The Local Test's temporary `p2spawn-0.dat` was removed again (none existed before).
- Release: `build\release\TS2-Multiplayer-0.14.0.zip` (27 files, SHA-256 `73a58485d564db8182c950c979725ae00b2d6dd77f6e39c0e6743cad18d82156`), plugin `TS2MP.Plugin.dll` `117b7e11c8e0951bbf161c789f96b76ccae7d2267a1fa22f15708bba907a7dc6` (same file deployed in the local game folder); package-test 14/14.

### C. Performance (no in-game FPS measured; `Debug.PerfStats` was off)
Per frame outside Madison: one region compare. In Madison: one `HeadRev` compare, `assignDoor` read + ≤ 4 watched doors, one scene-handle check per second, `isLockpicking` read only while a reservation exists. On a registry change: ≤ 36 page lookups + dictionary diff (allocates; registry changes are event-driven). Once per region visit: one pass over the 1402 census objects for the initial state and one silent full reconcile. Hooks: static field checks; `AI.OnTriggerEnter` prefix/finalizer = one int increment/decrement per NPC trigger. Network: scene report 14 B, init 10 + 6 B per non-default object once per epoch (Madison test: 76 B), transitions 19 B + one ≤ 804 B page delta, reservation 2 x 19 B.

### D. Status
| Subsystem | Status |
|---|---|
| Doors (quick / slow / broken hinge / relock close), canonical random doors | IMPLEMENTED; Local Test commit PASS in logs — replica visuals PENDING TWO-PC MANUAL QA |
| Locks: reservation, three minigames, key, padlock, crowbar, relock, duplicates | IMPLEMENTED; unlock + reservation round trip PASS in logs; minigames by keyboard NOT TESTED |
| Windows: inside / cut / broken, sash, one logical id | IMPLEMENTED; unlock-from-inside commit PASS in logs; replica NOT TESTED |
| Region epochs, grace, ownership, init hand-over, reconnect | IMPLEMENTED (offline tests); in game only P2-alone initialization PASS |
| Host F8 inside an already-loaded region (late census) | IMPLEMENTED BUT UNVERIFIED in game; DESIGN COMPROMISE: windows unlocked before hosting are not in the host's late census (component destroyed) and stay local; late-census ids could differ from fresh ones if destroyed loot shifted sibling indices (fail closed: host refuses unknown ids) |
| Player-2 story locks / mission windows | blocked (fail closed) — intended until shared missions |
| NPC relock | owner-replicated / non-owner suppressed — IMPLEMENTED BUT UNVERIFIED; other NPC door use local (unsupported) |
| Alarms triggered by the actor | actor only; police/NPC alarm sync is a future dependency (W8/W9) |
| Drawers, cabinets, cupboards, gates, electric locks, safes, other regions | not in scope (W4.2C / later) |
| Cabinet/container locks (`Lockpick` on furniture) | lock state shared; the furniture door itself stays local (W4.2C) |

## W4.2B — Technical investigation: doors, lockpicking, windows — **INVESTIGATION DONE, NO CODE CHANGED**, 2026-11-13
Read-only Cecil IL inspection of `Door`, `Lockpick`, MadGoat/Medium/Auto lockpick minigames, `LockedWindow`, `WindowOpenMaster`, `WindowUse`, `PlayerScript.Update` tag branches (`Door`, `Lock1`, `Window`, `WindowEnter`), `CrowbarHit`/`CrowbarBreakin`, `AI.OnTriggerEnter`. Results: `docs/research/DOOR_SYSTEM.md`, `docs/research/LOCKPICKING_SYSTEM.md`, `docs/research/WINDOW_SYSTEM.md`.
Key facts: none of the three systems writes a save key (all RegionLife; the roadmap's "durable broken windows" does not exist in vanilla); every lock outcome converges on `Lockpick.DoorUnlock` (story advance for story locks, `openedLocks` stat, tags/`was_locked`); replicas must not run the originals (alarm → police chase on the replica, story, mission, noise). Open decisions: story/mission locks and windows until W6, NPC relock ownership, `randomlyOpen` alignment vs. the 100-per-region capacity.

## W4.2 Phase A — Host-owned campaign bootstrap, persistent Player-2 spawn, region-object registry, door slice — **BUILT — PENDING TWO-PC MANUAL QA**, 2026-11-13
Mod **0.13.0, protocol 23** (new messages `CampaignSnapshot` 16 host→client, `CampaignRequest` 17 client→host; proposals `objTxn`, `p2pos`; registry key `wobj<kind>`). Baseline v0.12.0 (the rolled-back attempt in `stash@{0}` / `backup-codex-*` was not used). Not committed.

### A. Root cause (code-verified)
`SaveGuard.SeedSandbox` copied the client's own real save folder into the sandbox and the client loaded it with the original `MainMenu.Continue` → Player 2 entered with its solo position, story and world. The P2 record (inventory) was already host-owned; everything else was the client's own data.

### B. Bootstrap architecture (`src/Shared/Campaign.cs`, `src/Plugin/CampaignBootstrap.cs`, `SaveGuard.cs`)
- Verified IL (FileBasedPrefs.dll): `FBPP._latestData` = live model (`StringItem[]/IntItem[]/FloatItem[]/BoolItem[]`, each only ctor `(string, value)`); `GetSaveFileAsJson` = `JsonUtility.ToJson(GetSaveFile())`; `OverwriteLocalSaveFile(json)` = `WriteToSaveFile` + `_latestData = null` + reload. `GetSaveFile` creates an empty file when none exists.
- **Arm (client, main menu):** local preference `TPP` read from the real in-memory save (read-only) → old sandbox save files **moved** to `%LOCALAPPDATA%\TS2MP\client-sandbox-retired\<stamp>\` (never deleted) → seed copies only non-save files (`SaveIsolation.IsSaveData`: `saveData*`, `saveInfo*`, `backups\`) → armed → FBPP re-initialised (empty sandbox) → verified (unchanged N1.2 checks).
- **Host, per connection (after ClientReady):** live FBPP model → `CampaignSnapshot.Build` with `CampaignPolicy`: World keys copied; Player 1's personal keys (`Item_<id>`, `Money`, `BankBalance`, `BankIncrease`, `BatonLife`, `CrowbarLife`) replaced by the host-owned P2 record; host-executed storage/physical cargo (`Storage_Item_`, `Locker_Item_`, `HeavyVan_`, `HeavyItemShed`, `Pos*/Rot*_item`, `TrunkItem`) never copied (a local copy would duplicate real items); `TS2MP_*` never sent; position keys from the spawn plan (`CurrentLocation`, `Saved_Pos = 1`, `XPlayer..ZPlayer` for the original `SaveGame.LoadPlayerPosition`). Raw body (no 64 KB length prefix), reliable ordered, LiteNetLib fragments it.
- **Client:** applied only in the main menu, only while armed **and** `RuntimeCheck` passes → `FBPP.OverwriteLocalSaveFile` into the sandbox → verified (`CurrentLocation`, `Story`, target still inside the sandbox) → only then the original Continue may run. Harmony prefixes (client only): `MainMenu.Continue` blocked until a campaign was written in this connection; `StartNewGame/StartFreeMode/ClickedNewGame` always blocked for Player 2 (no second campaign). F8 flow continues automatically (Lifecycle `worldSynced` now = registry synced **and** campaign applied); back in the main menu while connected the client requests a fresh snapshot (host rate limit 1/5 s, served 0.5 s later so the exit position report is applied first).
- Separation: host world = host save (sent per join); Player-2 personal data = host files `p2inv-<profile>.dat` (existing) + `p2spawn-<profile>.dat` (new); local settings = PlayerPrefs/registry (blocked writes, unchanged) + `TPP`.

### C. Player-2 spawn (`SpawnRules`, host store, client placement)
- Campaign identity = host save profile + the P2 record's save-history id (`P2Book.HistoryId`); Player-2 identity = the campaign's Player-2 slot (same as the existing p2inv record — any authenticated join-code holder is Player 2; per-person identity is an open decision).
- Record `P2SpawnRecord` (46 B: history, region, feet, yaw, context flags, host story, seq, time) in `%LOCALAPPDATA%\TS2MP\p2spawn-<profile>.dat` (atomic replace + .bak, background writer). Updated from `p2pos` reports (client, every ≥ 3 s on a real change while grounded / in a vehicle, not lockpicking; plus one at `SaveGame.LoseGame` = exit to the menu); written ≤ every 5 s, at disconnect and at shutdown. Host validates slot 2, own registry region, ranges. Unusable file → quarantined (`.invalid-<stamp>`), other save history → `.stale-<stamp>`; never deleted.
- Decision: no/stale/invalid record → **NearHost** in the host's free-roam region (ring around Player 1's live feet), host in a mission scene / not placed → **OriginalSpawn** hideout; valid record → **Restore** (exact, yaw) or **RestoreNear** (last report in a vehicle / hiding spot); record in a mission scene (heists 90–98, jail, intro) → hideout original spawn; record with an unsafe story context → **SafePoint**.
- Placement after the original load (0.6 s after the region is confirmed): candidates (exact / VehicleSync ring 2–4.5 m / nearest original `GameManager.leavePoints` / original spawn) checked with VehicleSync's arrival test (ground normal ≥ 0.7, not on a car, ±4 m height, free capsule, ≥ 1.2 m from the other player, no traffic within 6 m); none → original position kept (fall guard active).

### D. Story-mission safety
Context flags come from original data at the time of the report: `StoryManager.currentStoryScript.block_saving` (the original forbids saving), `.block_all_buttons` (scripted step, travel blocked), `PlayerScript.isPoliceChase`, `caughtUp`; mission-only scenes by region. Any of them → never the exact spot: nearest original leave point of that region (Madison/Hillville) or its original spawn (hideout/Auto Shop), mission scenes → hideout. **Limitation:** the game has no per-mission "safe area" metadata; a story step without these flags (e.g. inside a mission house during a normal step) restores exactly. Not every mission was checked.

### E. Region-object registry (`src/Shared/RegionState.cs`, `WorldHost.Objects`)
Per (kind, region) list of `{id hash, state, version u16, committed-by}` in Region-scope registry entries `wobj<kind>` (≤ 100 per region, 804 B). Identity = W1 census id (namespace = region, FNV of scene + hierarchy path + kind; ambiguous never resolves). Host decides every transition: kind/region supported, requester in that region, valid state, **base version = current version** (first committed wins, stale/duplicate/reordered requests cannot reverse a newer state; ProposalGate dedups ids), rate ≤ 8/s per player, capacity; census catalog check when the host censused that region in this process (`WorldCensus.DoorKnown`), else accepted as **unverified** (logged; the host cannot simulate scenes it does not run — stated trust boundary). Lifetime per kind: RegionLife (cleared when the region empties = vanilla reload) / Campaign (serialiser for later kinds, not wired to a file yet — no Campaign kind exists).

### F. Door slice (`src/Plugin/WorldDoorSync.cs`)
Verified IL: player use only through `PlayerScript.assignDoor` (tag `Door`, `canUse`, `!brokeHinge`), `Door.Update` slow toggle / `SlowFailed`→`Use` quick toggle; Door has no save key, `randomlyOpen` = `Random.Range` per load; locked doors carry other tags. Only doors the local player touches are watched (≤ 4); a change → host commits / client proposes with the expected version; committed lists are applied on registry change and silently at region load (0.5 s after load) to ordinary doors (not car/drawer/window/gate/cupboard/fridge/cabinet/container) that are idle, not held locally, not pending, and unlocked here. Apply = `Door.Use` minus its local-player effects (as M5.0 car doors). Scope: Madison Street only.

### G. Evidence
- `tools\build.ps1 -Test`: 25 csc builds, 0 errors (1 pre-existing warning CS0414 in `src/Launcher/Launcher.cs`, untouched); **ALL 25 SUITES PASSED**: all previous suites unchanged in count (version pins 23 / 0.13.0 in CarBox/Handoff/Passenger/package tests) + **W42Tests 17/17 (new)**: first join, rejoin, other campaign/history, different region than P1, story contexts, fallback, invalid/stale records + fuzz, solo-save rules + source scans of the sandbox gate, P2 inventory base, door decisions with the host elsewhere, duplicate/out-of-order/conflict/rate/capacity, reload/reset/late-join/snapshot, replica rules, codecs, a ~70 KB snapshot over real LiteNetLib UDP, dispatch regressions, perf/UI scans.
- **Real game, one PC, developer Local Test (2026-11-13; plugin from the identical source, before the last non-code rebuild):** run 1 found a real defect (FBPP item types have no default constructor) — the client refused safely (nothing written, Continue blocked, stayed in the menu); fixed. Run 2: host `CAMPAIGN snapshot … keys 69/96 … 1249 B, 4.9 ms`; client `SEED retired … / 51 save file(s) NOT copied`, `written to the sandbox … 71 ms and verified`, original Continue loaded the host's Hideout, `P2SPAWN NearHost … placed … near Player 1` (2 m away); host `P2SPAWN report #1`, `p2spawn-0.dat` written (46 B), written again at disconnect. Run 3 (client restarted): plan `Restore/Rejoin`, placed exactly at the last position. Run 4 (record seeded: Madison + `block_saving`, host at the hideout): client alone loaded MadisonSt (census 2511 objects, 1142 doors, 0 ambiguous), `SafePoint … placed at nearest original leave point`, host `REGION_OWNERS Hideout:P1,MadisonSt:P2`, report #3 accepted. 0 ERROR lines. Real save folder: `saveData.thief` byte-identical; only the host's own original writes changed (`saveInfo0.txt`, the game's rotating `backups\`, timestamps = host Continue/map load); the client's loads produced no real-folder write. The test record was set aside as `p2spawn-0.localtest-20261113-042512.dat`.
- NOT exercised in game: doors (needs player input), F8 UI path (dev hooks used), two PCs, story saves, menu-return rejoin.
- Backup before deployment: `%LOCALAPPDATA%\TS2MP\backups\pre-0.13.0-20261113-041118` (96 files hash-verified: saves, p2inv/fleet/sandbox, previous plugin).
- Release: `build\release\TS2-Multiplayer-0.13.0.zip` (27 files, SHA-256 `139efe2ebf8b7694fdb0d535bde5d185f97f17433047942c93379f5f11be68cc`, plugin `8c0ca889c06a636dc69ec2a6e9854a11146a995abd72ecf4cd1286af207353c1`, package-test 14/14); the same plugin is deployed in the local game folder. German README updated (host world, spawn, door scope).
- Observation (not caused by this milestone): the real `saveData.thief` on this PC was already a 568-byte Free Mode save at 03:22 before this session (the 59 KB `saveDataBackup.thief` from 02:43 holds the previous full save).

### H. Performance (hot paths; no in-game FPS measured)
Per frame: bootstrap = 1 bool + scene checks (`GetSceneByName` ×2) while in the menu, otherwise one region/time compare (reports ≤ 1 check/s, one 24 B proposal per ≥ 3 s on movement); doors = one region compare outside Madison, in Madison one field read (`assignDoor`) + ≤ 4 watched doors + a `HeadRev` compare; reconcile only on registry change (≤ 100 entries, census dictionary lookups). Once per join: host snapshot build 0.4–4.9 ms (96-key save; a 1,763-key save ≈ 38 KB / 2,500 extra keys ≈ 70 KB offline), client write ≈ 70 ms (main menu). Network: snapshot once per join; door change 16 B proposal + ≤ 804 B delta. No per-frame allocation in the new frame code paths except the rare reconcile.

### Status
| Subsystem | Status |
|---|---|
| Host campaign → client sandbox, Continue gate, no new game for P2 | IMPLEMENTED; one-PC Local Test PASS in logs — PENDING TWO-PC MANUAL QA |
| P2 first join near host / rejoin restore / region-independent load | IMPLEMENTED; one-PC Local Test PASS in logs — PENDING TWO-PC MANUAL QA |
| Story-safe fallback | IMPLEMENTED; seeded-record Local Test PASS; real story cases NOT TESTED; DESIGN COMPROMISE (necessary): only original flags/scene types, no per-mission safe areas |
| Menu-return rejoin (CampaignRequest) | IMPLEMENTED BUT UNVERIFIED |
| Exit report at `LoseGame` | menu exit IMPLEMENTED BUT UNVERIFIED; window close: not sent (runner disposed first) — periodic report covers it |
| Region-object registry | IMPLEMENTED (offline tests); unverified host ids accepted by design (trust boundary) |
| Door slice (Madison ordinary doors) | IMPLEMENTED BUT UNVERIFIED in game — PENDING MANUAL QA |
| Randomly-open doors (`randomlyOpen`) differ per instance until someone uses them | INCOMPLETE (known) |
| Host's doors in the region where it pressed Host (no census of the starting scene, existing N1.2 compromise) | stay local until the host re-enters that region — DESIGN COMPROMISE (documented, as W4.1 loot) |
| Locked doors, windows, drawers, NPC door use | not in scope (W4.2B/C, AI1) |
| XP/skills/survival stats of P2 | host's values at join (no P2 record fields) — DESIGN COMPROMISE until E1/M1 |
| P2 identity = campaign slot, not a person | open decision |
| Developer hook `TS2MP_DEV_AUTOCONTINUE` (launcher mode, host loads its save once) | test-only, like `TS2MP_DEV_AUTOJOIN` |

## N1.2 — Native F8 multiplayer menu + drag-and-drop release — **N1.2 BUILT — PENDING TWO-PC MANUAL QA**, 2026-11-12
Mod **0.12.0, protocol 22** (wire change: `ClientReady` message after Welcome, reject code `HostNotReady` = 13; `ConnState.Preparing`). Supersedes the N1 end-user launcher/installer: players copy the ZIP into the game folder, start the game normally (Steam) and use F8. The launcher stays as a **developer tool** (Local Test, fixed-role host/join); its N1 installer and the N1 launcher package were removed. Gameplay sync code unchanged (systems are now constructed/disposed at runtime; their code paths are the same). **No two-PC connection, no F8 gameplay flow and no save isolation on a second PC was tested** — see D.

### A. Investigation (save lifecycle, verified)
- Main menu scene `MainMenuNew`; gameplay `MainScene` (+ additive region scene). `GameManager.LoadMenu` = `SaveGame.LoseGame` (empty) + `LoadScene("MainMenuNew")` → returning to the menu saves nothing. `MainMenu.Continue` = `SPrefs.Save` (FBPP disk write) + `LoadNewSceneAsync("MainScene")`.
- FBPP is initialised by `InitializePrefs.Awake` → `Reinitialize()` (IL above): profile from PlayerPrefs `Profile` → file name; `FBPPConfig.SaveFilePath = Application.persistentDataPath` (**cached**), then `FBPP.Start(config)` (`_config`, `_latestData = GetSaveFile()`). `FBPPConfig.GetSaveFilePath()` returns the cached `SaveFilePath` when set (IL_0000–0013). `Reinitialize` never reads `this` (IL). Consequence: in the main menu FBPP already points at the **real** folder with the real profile in memory; switching a flag would not redirect it → the arming must re-run the original `Reinitialize` after the redirect is active, and verify.
- Player-input API used by the menu (IL): `PlayerScript.PMB` (`PlayerMotorBehavior`), `PCB` (`PlayerCameraBehavior`), `cursorLock` (read by `PlayerScript.Update` IL_0568 to set `Cursor.lockState/visible`), `rewiredPlayer` (`Rewired.Player.isPlaying`, public setter), `isLockpicking`; the original minigame locks (`Lock_Player_Minigame_Not_Illegal` / `Unlock_Player`) toggle exactly PMB/PCB/cursorLock (plus blur/controls, not used). `GameManager.loadedMap`, `GameManager.PS` = readiness facts. 174 game methods read legacy `UnityEngine.Input` directly → no text input in the world.

### B. Lifecycle (`src/Shared/MultiplayerLifecycle.cs`, glue `src/Plugin/MultiplayerMenu.cs`)
- States: Offline, HostStarting, HostReady, HostWaiting (joins paused), ClientConnecting, ClientPreparing, ClientSynchronizing, Connected, Disconnecting, Error. Context from real scenes: MainMenu (`MainMenuNew` loaded, no `MainScene`), InWorld (`MainScene` + `GameManager.loadedMap` + live `PS`), else Loading.
- **Host:** F8 → Host only `InWorld` (menu: "Hosten ist erst möglich, wenn dein Einzelspieler-Spielstand vollständig geladen ist."). Start: `SessionNode(Host, 0.0.0.0:<port>, new 25-char code)` + all sync systems built on the running world. **Readiness gate** (`HostReadiness.Check`, evaluated every frame, used by `SessionNode.HostGate` at the connection request and again right before Welcome): InWorld, loadedMap, PS alive, valid profile (PlayerPrefs `Profile` 0–4 and FBPP initialised), ≥ 3 s since the last scene load, systems constructed, region resolved (`WorldSync.RegionKnown`), Player-2 book bound (`Player2Sync.HostBookReady`). Not ready → `HostNotReady` (client retries every 5 s, up to 180 s). A connected client stays connected through the host's region transitions (existing systems). Host back in the main menu → session ends (`DetachSession`: systems' Dispose does the final fleet / p2inv writes, network stops). Listening socket or a successful authentication is never treated as readiness.
- **Client:** F8 → Join only in the main menu; in a loaded world the option is disabled with "Um einem Multiplayer-Spiel beizutreten, musst du zuerst zum Hauptmenü zurückkehren." No live migration, no automatic save/discard, no restart to switch roles. Flow: connect + join-code auth (unchanged N1 HMAC) → host gate → Welcome → `ConnState.Preparing` (no gameplay message accepted on either side) → **SaveGuard.Arm** (main menu only) → client systems built → `ClientReady` → host raises RemoteConnected → host world snapshot (`WorldSync.Synced`) → the original `MainMenu.Continue()` loads the sandboxed save (no sandbox save → the menu asks to start a new game from the original main menu, which writes only the sandbox) → Connected. Auth failure / timeout / host not ready: nothing armed, no scene change, client stays in the menu with a German error.
- **Sticky client mode:** once armed, the isolation stays armed for the process; Host is disabled ("…bitte das Spiel neu starten"); joining again is allowed. DESIGN COMPROMISE (necessary): returning the same process to solo play would require reverting FBPP/PlayerPrefs state mid-process; a restart is the safe path.
- Launcher developer mode (`-ts2mp-role`): unchanged fixed roles; F8 shows status only; HostGate off; the client sends ClientReady automatically.

### C. Save isolation (`src/Plugin/SaveGuard.cs`, rules `src/Shared/SaveIsolation.cs`)
- Normal start (F8 mode): **no patch is applied** (only a read-only precheck of folder layout + original API). Solo and host keep the original persistence untouched.
- `Arm()` (client only, main menu, after Welcome): install the 13 `persistentDataPath` redirects + guards → seed the sandbox (read-only copy of the real folder) → `Armed = true` (redirect → sandbox, guards active) → re-run the original `InitializePrefs.Reinitialize` (FBPP reloads from the sandbox) → verify `new FBPPConfig().GetSaveFilePath()` and the active `FBPP._config` resolve inside the sandbox; RuntimeCheck every 2 s afterwards. Failure before arming → join aborted, nothing changed; failure after arming → game quits (fail closed, as in M1).
- Guards while armed (unchanged rules): FBPP writes outside the sandbox, `File.*` writes into the real save folder or the game folder (except `BepInEx\`), PlayerPrefs Set*, graphics ini, achievements blocked. Host never needs the client's files and vice versa.

### D. Evidence
- Build: 23 csc builds, 0 errors / 0 warnings. **All 24 suites pass** on the deployed/packaged binary (no recompilation after the in-game runs): ProtocolTests 19/19, SyncTests 18/18, WorldTests 51/51, VehicleTests 14/14, TravelTests 34/34, HandoffTests 37/37, PassengerTests 19/19, InteractionTests 16/16 (case 15 now also restricts own IMGUI drawing to `MultiplayerMenu.cs` + the opt-in overlay), CarBoxTests 12/12, Player2Tests 19/19, Player2LifecycleTests 18/18, JointTravelTests 33/33, WorldIdentityTests 16/16, WorldMirrorTests 26/26, W3Tests 35/35, DurabilityTests 11/11, WorldLootTests 23/23, NetAuthTests 16/16, **LifecycleTests 17/17 (new)**, RedirectTest 3/3, launcher-test 21/21, **launcher-dev-test 18/18** (N1 host/join cases kept), **package-test 14/14 (new)**, n1-smoke 3/3. Version pins: protocol 22 / mod 0.12.0.
- LifecycleTests cover the 12 required cases (host from menu denied; host from a loaded world accepted, readiness only with every fact; join from the menu accepted; join from a solo world denied with the exact German text; join before host readiness → `HostNotReady`, retried, no preparation until ready (UDP); host region change while connected (UDP); host to menu ends the session; reconnect = one ClientReady per connection, automatic after the first preparation (UDP); auth failure → no preparation / no isolation request (UDP); timeout → error in the menu, nothing armed; host crash → retry, fatal ends the session; solo: no session and a source scan proving the F8 startup path applies no patch and opens no network) plus the ClientReady protocol (no gameplay before ready, ready timeout, abort = fatal), the full client flow, isolation failure, path rules, menu matrix and a scan that no log line contains a join-code variable.
- **Real game, this PC (2026-11-12):**
  - Normal start (F8 mode, no arguments): `PLUGIN_INIT mode=F8 … (no patch, no network until F8 Host/Join)`, `SAVE_GUARD precheck ok`, `MENU ready key=F8 isolationAvailable=True`; no errors in plugin.log or BepInEx `LogOutput.log`.
  - Developer Local Test (launcher, two instances): host `WELCOME sent … waiting for ClientReady` → `HANDSHAKE_OK host side`; client (launcher mode) `REDIRECT patched 13/13`, `SAVE_GUARD_ACTIVE … verified`, `HANDSHAKE_OK client side: ClientReady sent`.
  - **End-to-end F8 client path without UI input** (developer hook `TS2MP_DEV_AUTOJOIN` in the process environment of a normally started game; host = launcher fixed-role host on 127.0.0.1 with a join code, in its main menu): auth → `WELCOME … (host proved the join code)` → `Preparing` → redirect 13/13 + guards installed → `SEED copied 50 file(s)` → `SAVE_GUARD_ARMED` → `SAVE_GUARD FBPP re-initialised from the sandbox (InitializePrefs.Reinitialize)` → `VERIFY … (inside sandbox)` → `SAVE_GUARD_ACTIVE` → systems → `HANDSHAKE_OK client side: ClientReady sent` (host `HANDSHAKE_OK host side … is ready`) → `STATE_SNAPSHOT` + `MIRROR_SNAPSHOT` → `JOIN host world synchronized: loading the save through the original MainMenu.Continue()` → `SCENE local=MainScene`, census, arrival on-foot placement in MadisonSt; 0 ERROR lines; PlayerPrefs writes blocked (`BLOCKED_WRITE PlayerPrefs.SetInt …`). Both closed through the window.
  - **Real save folder hashed before/after that run: all 61 save/backup files byte-identical**; the only differences are Unity engine files the engine writes on every start (`Player.log`, `Player-prev.log`, `Unity\…\Analytics\…`; not game saves, not redirectable — same as documented since M1).
  - NOT exercised in game: the F8 window itself (drawing, cursor/input lock + restore), Host Game from a loaded world (needs a loaded save), the readiness gate in game, two PCs.
- Performance: per frame in F8 mode only `Input.GetKeyDown` + one bool check (no session). While hosting: readiness facts each frame (field reads, one `PlayerPrefs.GetInt`, no allocation; `FindObjectOfType` at most 2×/s and only while loading). Arming (once, main menu): IL scan of the game assemblies + 30 patches, ~1–3 s inside the "Speicherschutz wird aktiviert" step. Network: +1 B `ClientReady` per connection. No in-game FPS measured.

### E. Release (`tools/package.ps1`)
`build\release\TS2-Multiplayer-0.12.0.zip`, SHA-256 `d63dc894330d2cce9ca876a167fcfc7b95e5bfa351731db4c76f295757f7beb7` (27 files, no wrapping folder): `winhttp.dll`, `doorstop_config.ini`, `.doorstop_version`, `BepInEx\core\*.dll` (19, unmodified BepInEx 5.4.23.5), `BepInEx\plugins\TS2MP\` (`TS2MP.Plugin.dll` SHA-256 `50209c25fbee6d841bac885ee0b44b6fea43e6d5fd33987bb3b0f6a9213ee48f`, `LiteNetLib.dll`, `manifest.sha256`, `THIRD-PARTY-NOTICES.txt`, `DIRECT_CONNECT_SETUP_DE.md`, `licenses\` ×6), `TS2-Multiplayer-LIESMICH.txt` (German). No launcher, scripts, configs, saves, logs or secrets. Verified by `package.ps1` (manifest inside the ZIP, required layout, plugin = build) and `package-test.ps1` (extraction into a game folder with another mod + a BepInEx config: only additions, nothing overwritten; reproducible ZIP bytes). **Deployed locally**: game folder binaries = release (bootstrap, core, plugin `50209c25…`), stale N1 `install-record.txt` removed; backup before deployment `%LOCALAPPDATA%\TS2MP\backups\pre-0.12.0-20261112-204926` (128 files incl. the previous plugin, hash-verified). The N1 0.11.1 launcher ZIP in `build\release\` is obsolete.

### Status
| Subsystem | Status |
|---|---|
| F8 menu (open/close, cursor/input lock + restore, German texts) | IMPLEMENTED BUT UNVERIFIED in game — PENDING MANUAL QA |
| Host from a loaded world, readiness gate, menu → session end | IMPLEMENTED BUT UNVERIFIED in game (offline lifecycle + UDP gate tests pass) |
| Client join from the main menu, late-armed save isolation, auto Continue | late arming + FBPP re-init + verify + ClientReady + Continue VERIFIED on one PC via the developer auto-join hook (real saves byte-identical); the F8 UI path and two PCs PENDING MANUAL QA — HIGH-RISK until then |
| Systems started mid-world on the host (census of the starting region missing → W4.1 loot there inactive until re-entry; vehicle arrival hooks for the starting scene skipped, cars bound by the existing poll) | IMPLEMENTED BUT UNVERIFIED — DESIGN COMPROMISE (documented) |
| Sticky client mode (restart for solo/host after being Player 2) | DESIGN COMPROMISE (necessary) |
| Drag-and-drop ZIP | BUILT, contents + hashes verified |
| Developer hook `TS2MP_DEV_AUTOJOIN` (env var, one join from the main menu, code never logged) | test-only; not documented for players |
| Two-PC internet play | NOT TESTED |

Unchanged known limits: W4.1 loot not QA'd; a P2 pickup in a region the host never loaded this process is refused; shared XP and story not done (the client's world base is a copy of its own save); some unsaved P1 acquisitions keep the W3.4 durability limitation; the W3.4 unsaved-exit case is untested; transport not encrypted.

## N1 — Direct-IP internet multiplayer, finished launcher, release ZIP — **N1 BUILT — PENDING EXTERNAL TWO-PC MANUAL QA**, 2026-11-12 (end-user launcher, installer and launcher ZIP superseded by N1.2 the same day; networking/auth kept)
Mod **0.11.1, protocol 21** (wire change: Hello client nonce, `AuthChallenge`/`AuthResponse`, Welcome host proof, reject codes 9–12). Gameplay sync code is unchanged from 0.11.0 (only `SessionNode`, `Protocol`, `Plugin.Awake`/`LaunchArgs` touched). Backup before deployment: `%LOCALAPPDATA%\TS2MP\backups\pre-0.11.1-20261112-195532` (125 files, SHA-256 verified: saves, p2inv/fleet/.bak/.stale, session.state, client sandbox). **WAN connectivity between two PCs was NOT tested** — everything below ran on one PC (loopback / 0.0.0.0).

### A. Networking (`src/Shared/SessionNode.cs`, `src/Shared/JoinAuth.cs`, `src/Shared/Protocol.cs`)
- Host listens on UDP **27960** (configurable 1024–65535) on a configurable IPv4 bind address (Host Game default `0.0.0.0`). Client target = IPv4 literal or DNS name + port; names are resolved **asynchronously** (`Dns.BeginGetHostAddresses`, IPv4 only, 5 min cache, retried on failure) so the Unity main thread never blocks. Exactly one remote Player 2 (`MaxClients = 1`); a peer still in the challenge occupies the slot (others get `SessionFull`, retryable). LiteNetLib architecture, channels and all gameplay messages unchanged.
- **Join code:** 25 Crockford-base32 chars (23 random from the OS CSPRNG = 115 bits, 2 typo-check chars), shown as `XXXXX-XXXXX-XXXXX-XXXXX-XXXXX`, new per Host Game. Key = SHA-256("TS2MP-N1-join-key:" + code) (high-entropy input, no stretching needed).
- **Handshake:** client nonce (16 B) in Hello → host accepts the transport, sends a fresh single-use server nonce → client answers `HMAC-SHA256(key, "client" ‖ protocol ‖ game version ‖ client id ‖ client nonce ‖ server nonce)` → host verifies (constant-time) and only then sends Welcome with `HMAC(key, "host" ‖ … ‖ host id ‖ …)`; the client verifies the host proof before `Connected` (mutual). Before authentication any other message disconnects the peer and no gameplay message is delivered; the host relay never reaches a pending peer.
- **Replay / binding:** the challenge is stored per `NetPeer` (endpoint) and consumed by the first message; a captured proof fails against any new challenge; a reused client nonce (512-entry cache) is refused before the challenge (`AuthFailed`, logged `REPLAY`).
- **Limits (`AuthLimiter`):** ≤ 20 connection requests / 10 s per IP; 5 failed proofs (wrong code, timeout, replay, oversized request) within 60 s block that IP for 120 s (`RateLimited`, the client retries after 30 s); 30 failures from all IPs within 10 min lock new attempts for 60 s; tracked IPs bounded (1024). Connection request > 256 B → `Oversized` before parsing. Auth timeout 5 s.
- **Fail-closed:** a host bound beyond loopback refuses to start without a join code (`NET_START_REFUSED`); Local Test (127.0.0.1) runs without code (unreachable from the network). Fatal client outcomes (no retry): `AuthFailed`, `AUTH_REQUIRED` (host wants a code, client has none), `HOST_NOT_AUTHENTICATED` (client has a code, host proof missing/wrong), version mismatches. Host loss stays retryable; a restarted host has a new code, so the old client stops with `AuthFailed`.
- **Secrets:** the code reaches the game only via the child-process environment variable `TS2MP_JOIN_CODE` (set by the launcher, read and cleared in `Plugin.Awake` before anything else, only the derived key kept). Never on the command line, never in `launcher.log`, `plugin.log`, `session.state` or the ini (tests scan all of them). Per-process environment → host and client on one PC never share a file.
- **Transport is NOT encrypted** (documented in the launcher, quick start and setup guide): the code keeps strangers out; a packet observer can read gameplay state.
- Session id: a remote client cannot know the host's random session id; with a join code the host skips the session-id check (`Validation.Check(..., checkSession: false)`) and the client adopts `Welcome.SessionId`. Local Test keeps the session-id check.

### B. Launcher (`src/Launcher/Launcher.cs`, `src/Launcher/Installer.cs`)
- No arguments → console menu: Host Game, Join Game, Install/Update, Repair, Uninstall, Settings, Local Test (developer). CLI: `host [--port --bind]`, `join [--host --port --code-stdin]`, `local` (and the legacy no-command form used by `launcher-test.ps1`), `install|update|repair|uninstall [--yes]`, `status`.
- **Host Game:** checks the installed plugin equals the package plugin, no other managed/unmanaged instance, the UDP port is free on the bind address (exit 11 otherwise), verified save backup, starts the game, shows port, join code (`C` copies it via `clip.exe` stdin), this PC's LAN IPv4s, forwarding hint and the unencrypted-transport note. It does not query any external service for the public IP.
- **Join Game:** address (IPv4/DNS, validated, name resolved with 5 s timeout), port, code (typo check, up to 5 tries interactively). Separate PC: own saves backed up first; the client always runs with `SaveGuard` (role client → sandbox in `<DataDir>\client-sandbox`), so the joiner's real saves are never written. Same PC as a Host Game is allowed (local smoke). Remembers address/port in the ini, never the code.
- **Local Test:** the M1 auto-role two-instance flow, loopback only, no code; refused while a Host/Join session runs and vice versa. The M2 `Role/HostAddress/SessionKey` LAN keys are refused with a pointer to Host/Join (the unauthenticated SessionKey LAN mode is removed).
- **Settings:** game folder (auto-detect: exe folder, its parent, Steam libraries; or manual), host port, bind address, last host address/port; ini rewritten atomically.
- **Installer:** verifies every package file against `manifest.sha256` (and refuses unlisted payload files) **before** touching the game; plans, backs up every file it replaces (`<DataDir>\backups\install-<stamp>\game\…`, hash-checked), copies via temp file + hash check + atomic replace; records ownership in `BepInEx\plugins\TS2MP\install-record.txt`. A different BepInEx build is never overwritten (exit 12); an identical pre-existing BepInEx is recorded as pre-existing and kept on uninstall. Uninstall removes only owned files whose hash still matches (user-edited ones are kept and listed), plus the plugin config and — only for a launcher-installed BepInEx — its runtime log/cache/config, all backed up first; never game files or saves. Install/uninstall refuse while the game runs.

### C. Release (`tools/package.ps1`, called by `build.ps1 -Package` and `-Test`)
`build\release\TS2-Multiplayer-0.11.1-Windows.zip` (+ `.zip.sha256`): launcher, `payload\plugin\` (plugin, LiteNetLib), `payload\bepinex\` (unmodified BepInEx 5.4.23.5 win x64 files), `licenses\` (BepInEx/HarmonyX/MonoMod/Mono.Cecil MIT, UnityDoorstop LGPL-2.1, LiteNetLib MIT), `THIRD-PARTY-NOTICES.txt`, `SCHNELLSTART.txt` (German quick start), `DIRECT_CONNECT_SETUP_DE.md`, `manifest.sha256` (sha256sum format). Sorted entries, fixed timestamps: the same build always yields the same ZIP bytes (tested). Limitation: the .NET Framework csc (C# 5) has no `/deterministic`, so recompiling changes the hashes of our two binaries; third-party files are byte-identical in every build.

### D. Evidence (this PC only)
- `tools\build.ps1 -Test`: 23 csc builds, **0 errors / 0 warnings**; **ALL 22 SUITES PASSED** — ProtocolTests 19/19, SyncTests 18/18, WorldTests 51/51, VehicleTests 14/14, TravelTests 34/34, HandoffTests 37/37, PassengerTests 19/19, InteractionTests 16/16, CarBoxTests 12/12, Player2Tests 19/19, Player2LifecycleTests 18/18, JointTravelTests 33/33, WorldIdentityTests 16/16, WorldMirrorTests 26/26, W3Tests 35/35, DurabilityTests 11/11, WorldLootTests 23/23, **NetAuthTests 16/16 (new)**, RedirectTest 3/3, launcher-test 21/21 (M2 LAN cases replaced by Local-Test/legacy-key cases), **installer-test 49/49 (new)**, **n1-smoke 3/3 (new)**. Version pins updated to protocol 21 / mod 0.11.1 (CarBox/Handoff/Passenger tests, package + installer tests).
- NetAuthTests cover: config validation (ports, bind, IPv4/DNS targets), join codes (2000 unique, typo detection, key/proof binding), limiter (window, block, expiry, global lock, bounded table), binding (network bind without code refused; 0.0.0.0 reachable), loopback auth success with mutual proof and no code in logs, wrong code (fatal, no retry, host keeps listening), no-code client, unauthenticated host, replay (captured proof, reused nonce), bounded attempts (`RateLimited` after 5), oversized request, version mismatch with auth, full session (pending peer holds the slot, pre-auth message refused and never delivered, third peer refused, silent peer times out), port conflict on 0.0.0.0, reconnect (client restart; host restart with new code refuses the old one), DNS `localhost` + unresolvable name retried.
- installer-test covers: ZIP = manifest (34 files + manifest, hashes), required files, payload = fresh plugin + official BepInEx, version pins, German quick start content, **reproducible ZIP bytes**, install/status/no-op reinstall, repair (missing + damaged, backup), update (backup), tampered package and unlisted payload file refused with the game folder unchanged, foreign BepInEx refused, identical pre-existing BepInEx kept, install refused while the game runs, Host Game (args, code only in child env — verified via SHA-256 recorded by FakeGame — not in argv/launcher.log/session.state/ini, backup), second host / Local Test during host refused, Join (invalid code/address/unresolvable name refused, same-PC join, env code equals host code, ini keeps address not code), port conflict (exit 11), separate-PC join backs up own saves, test saves byte-identical, uninstall (cancel without `--yes`, removes only owned files, keeps other mods + user-edited file + game files, backs everything up).
- n1-smoke: two separate processes (host + client, code via process environment) authenticate and exchange a message; a client process with a wrong code is refused; no code in either log.
- **Release:** `build\release\TS2-Multiplayer-0.11.1-Windows.zip`, SHA-256 `0217badc5a567dd29f4a5009c1ef66dec7fc59d87a81da157f906c22a24b6d74`, 35 files, verified against its manifest inside the ZIP by `package.ps1` and independently by installer-test.
- **Deployed locally through the package's own installer** (`launcher install`): plugin SHA-256 `0fbe1c5faacae22dcb54bc214e6c16d17ae036e07c25c8dcb4af1f49b38266e4` = package payload; previous plugin (eb58ceaf…6db333) backed up in `backups\install-20261112-195812`; BepInEx recognised as identical pre-existing 5.4.23.5 (left untouched); `status` → all 24 files verified. Any later `build.ps1` run recompiles and changes this hash (see C).
- **Real-game smoke on this PC (no gameplay):** `launcher host --bind 127.0.0.1 --port 27960` + `launcher join --host 127.0.0.1 --code-stdin` with the real game: host `JOIN_CODE received … NET_STARTED … auth=join-code` → `ACCEPT … challenge pending` → `AUTH_CHALLENGE` → `AUTH_OK` → `HANDSHAKE_OK host side … join code verified`; client `SAVE_GUARD_ACTIVE` → `AUTH_RESPONSE sent` → `HANDSHAKE_OK client side … (host proved the join code)`; both closed via the window (`PLUGIN_SHUTDOWN`), no ERROR lines; the code was in none of plugin.log/unity.log (both), launcher.log, session.state, ini, BepInEx LogOutput.log, nor in either game's command line. Host bound to 127.0.0.1 deliberately (no firewall prompt); 0.0.0.0 binding is covered by the offline tests only.

### E. Performance
Per frame: unchanged (auth state is only touched in LiteNetLib callbacks and one `_pending.Count` check per `Tick`). Per connection: two extra reliable messages (17 B challenge, 33 B response) and +34 B in Hello/Welcome; 3 HMAC-SHA256 + 1 SHA-256 per attempt (µs range). DNS resolution off the main thread. No new allocations in `Update` paths. No in-game FPS measured.

### Status
| Subsystem | Status |
|---|---|
| Join-code auth, replay protection, limits, version checks (offline UDP tests) | IMPLEMENTED BUT UNVERIFIED in game — offline tests pass |
| Authenticated handshake inside the real game (one PC, 127.0.0.1) | VERIFIED by a local game smoke (handshake only, no gameplay) |
| Direct connection between two PCs over the internet (port forwarding, NAT, firewall) | NOT TESTED — PENDING EXTERNAL TWO-PC MANUAL QA |
| Launcher Host/Join/Local/Settings | IMPLEMENTED BUT UNVERIFIED by the user (fake-game tests pass) |
| Installer Install/Update/Repair/Uninstall | IMPLEMENTED BUT UNVERIFIED on a second PC (fake-game tests pass) |
| Release ZIP + manifest | BUILT, contents and hashes verified |
| Transport encryption | not provided (DESIGN COMPROMISE, documented; necessary for this milestone's scope) |
| IPv6 / CGNAT / DS-Lite hosting | not supported (documented); no UPnP/DMZ/VPN/relay by design |

Unchanged known limits: W4.1 loot not QA'd; a P2 pickup in a region the host never loaded this process is refused; shared XP and story not done; some unsaved P1 acquisitions keep the W3.4 durability limitation; the W3.4 unsaved-exit case is untested.

## M5 W4.1 Phase B — Shared pre-placed world loot (Madison Street subset) — **PENDING MANUAL QA**, 2026-11-12
Mod **0.11.0, protocol 20** (new proposal `lootTxn`, registry keys `wloot0..3`), p2inv file **v4** (written on the next host write; v1–v3 read; the real `p2inv-0.dat` + `.bak` (v3, record rev 35, txn 23, host seq 12, journal 1) were checked read-only on copies: v3 → v4 round trip identical). Backup before deployment: `%LOCALAPPDATA%\TS2MP\backups\pre-0.11.0-20261112-174224` (saves, p2inv/.bak/.stale, fleet, session, client sandbox; p2inv hashes identical to the live files). Deployed DLL SHA-256 `eb58ceaf480a11f70de6fb6f88561a237fdc6930135de9c355cf2df1e46db333` (build = game folder). Gate: W3.4 development gate **waived by the user** (positive partial QA, see W3.4 below); Phase A investigation reused, not repeated.

### A. Supported / excluded
- **Supported:** census Pickupable objects of **MadisonSt** (namespace 99; census 869 loot objects, digest `50D2F273` identical on host and client in every logged run) with no exclusion flag and an ordinary item type: positive `item_value`, `add_XP` rounding to ≥ 1 (so the original `SetDayRespawn` always writes `ItemDay_<name>`), not heavy/car/drone/story/mission/tool/special. The in-game count of eligible objects is logged at scene load (`WORLD_LOOT_FLAGS MadisonSt … flagFree=N`) — **not measured yet**.
- **Excluded (original local pickup, unsynchronized as before, logged `WLOOT '<name>' not shared: <reason>` once per item type):** heavy (W4.2), money (economy), `destroy_if_was_picked` (unique items), `deleteIfPref`, parcel, story (`advance_story_if_*`, `story_name`), contract, `never_destroy`/`dontDestroyDays`, `add_any_XP` false, `cant_pick_reason`, dropped items (W3 path), **RandomFileCabinet contents** (random per instance), **shared-name families** (12 names / ~31 objects in Madison, `Coffee_Machine_Drop` ×2 in MainScene), numeric names (`Item_<name>` would hit a backpack-count key), ambiguous ids, MainScene loot and every other region. Excluded objects keep the pre-W4 DESIGN COMPROMISE (P2's pick is local + reported; both players can take them).

### B. Original methods reused (no new assets/UI/animation)
`PlayerScript.Update` pickup branch and checks (unchanged), `Pickupable.PickUp` → `<PickingItem>d__72` (presentation, sound, popup, XP, `SetDayRespawn`, `ItemID.Item_Picked`, `Destroy`), `Pickupable.DestroyMarker` + `Object.Destroy` for observer removal (= the original's own end), original keys `ItemDay_<name>` / `Item_<name>`, original `Pickupable.<Start>` key-based removal on scene load, W2 mirror for `ItemDay_`.

### C. Transaction paths
- **Identity:** W1 census id (namespace + FNV-1a of scene/path/kind), bound at `sceneLoaded` into a `LootCatalog` (object instance id → id, serialized flags, name, item id). Never the name. Catalog metadata is kept after unload (host validation in a region it visited in this process); live references released.
- **Player 1 (host):** `WorldItemSync.PickPrefix` (the single existing `Pickupable.PickUp` prefix) → `WorldLootSync.AllowPick`: taken → refused + object removed; else `LootBook.Claim` (**pending**) and the original runs unchanged. New postfix `Pickupable.SetDayRespawn` (the coroutine's irreversible step, IL_0353, for that very instance) → commit **taken** → registry. A pending claim whose object disappears (scene unload) or stays deactivated > 2 s before that step is **released** (nothing was granted). No timeout ever commits. P1's own pickup stays non-durable (original rollback of P1 + world together).
- **Player 2 (client):** `AllowPick` refuses the original, sends `lootTxn {txn = AppliedTxn+1, ns, hash, item, census digest}` (20 B). Host `LootDecision.DecideP2` in this order: retransmission → `Unchanged`; out of order → `Stale`; requester not in that region / host has no catalog of it / unsupported region → `NotAuthorized`; digest mismatch, unknown id, excluded flags, item mismatch, excluded item type → `Invalid`; taken → `Stale`; P1 pickup pending → `Busy`; registry chunk full → `Busy`; `max_amount` → `Invalid`. Accepted → `Player2Sync.HostLootTake`: record +1 (existing exactly-once txn) + world take in **one atomic p2inv write**, then `ItemDay_<name>` (never moved backwards) / `Item_<name>` / `TS2MP_HostTxn` in the save memory (+ mirror delta), then the registry commit. Only after the result does the client resume the **original** coroutine; the txn stays pending until the original counted the item; if the object vanished in the same scene the original `Item_Picked` is called directly; after a scene change the record restore carries it (never counted twice). Weight is checked by the client's original pickup branch (the host does not know P2's capacity).
- **Simultaneous:** first committed wins. P1 pending → P2 `Busy`; committed → P2 `Stale`; P2 committed first → P1 refused, object removed on the host. A pending P1 claim reserves its registry slot, so its commit can never be refused.
- **Region / reconnect:** taken set = Region-scope registry (arg = region, 4 hash chunks, ≤ 250 each, 1000 per region) → late joiners/reconnects get it with the snapshot; observers remove listed objects when the registry head changes (no scan). Region empties → set cleared (the original scene reload re-creates the objects; `ItemDay_` keeps them gone until their respawn day; original respawn untouched). **Host absent (P2 alone in a region the host never loaded in this process): P2 pickups of supported loot are refused (`NotAuthorized`, nothing happens) — INCOMPLETE; no client metadata is trusted.**

### D. Durability (host save + p2inv v4)
- P2 pickup + unsaved host exit: `HostBind` replays world takes above `TS2MP_HostTxn` (`ItemDay_` = max, `Item_<name>` = 1) → P2 keeps the item and the loot stays taken; idempotent; normal save → watermark covers it, compacted.
- **P1 → P2 unsaved-acquisition exploit (closed):** `LootProvenance` (host memory) tracks P1's unsaved world pickups (from `SetDayRespawn`, any loot that wrote a key) and P1's **recoverable** count per item type (saved key captured lazily before the mod changes it + journaled host deltas). On every durable P1 loss — P2 picks up P1's drop (`HostP2ItemTxn`, only when the drop is newer than the last saved host watermark) or withdraws P1's unsaved storage deposit (W3.4 prerequisite) — saved stock is attributed first; only if the recoverable count cannot cover the unit is the latest unsaved world pickup of that type journaled as a world take **in the same atomic write**. Reset at every original save disk write and at load. Unattributed unsaved units (shop purchase, pickpocket, money) keep the documented W3.4 limitation and are logged `P2INV … not a tracked world pickup`.
- Failed write → book + provenance restored, `Busy`, nothing changed. Profile/history isolation unchanged (`SameHistory`, profile in the file).

### E. Shared-name families (strategy for Phase C, not implemented)
Instance identity stays per object. The original's own semantic for a shared key is "one `ItemDay_<name>` for the whole family": in single player, taking one hides all of them after a reload. Phase C proposal: support them with per-object live state (as now) and keep the original key semantic for persistence (writing the family key on a take, exactly as the original does), documented as original behaviour; never merge their live state, never rename objects or invent new keys. Needs a user decision because it makes untouched family members vanish after a reload, as in single player.

### F. Performance (offline, .NET Framework, not Unity; **no in-game FPS measured**)
Catalog seal for 869 objects 0.87 ms (inside the existing census, scene load only; census itself was 180–200 ms MainScene / per-load before — unchanged work plus one flag read per Pickupable). Registry commit 10.8 µs per taken object; observer parse of 4 full chunks 11.7 µs, only when the registry head changes; `DecideP2` 0.049 µs, 0 gen-0 GCs over 100 k calls. Network per P2 pickup: proposal entry 40 B + result + chunk delta (25 B for the first object, ≤ ~1 KB when a chunk is full) + p2inv record delta; per P1 pickup: one chunk delta. Per frame: a few comparisons; pending claims checked 2×/s; no `Find*`, no scene scan (source-scan test). One extra synchronous p2inv write per P2 pickup (same as a CarBox transfer). In game: `WLOOT_STATS` (pickMax / decideMax / observeMax ms) every 30 s when active.

### Status
| Subsystem | Status |
|---|---|
| Census loot flags + catalog, RandomFileCabinet marking | IMPLEMENTED BUT UNVERIFIED (count not seen in game yet) |
| P1 pickup claim/commit/release, observer removal | IMPLEMENTED BUT UNVERIFIED — PENDING MANUAL QA |
| P2 pickup transaction, original coroutine resume, exactly-once count | IMPLEMENTED BUT UNVERIFIED — PENDING MANUAL QA |
| Durable world takes + replay, P1 → P2 provenance | IMPLEMENTED BUT UNVERIFIED (offline model incl. reproduction of the old duplicate) |
| P2 pickup in a region the host never loaded this process | INCOMPLETE (refused, nothing happens) |
| Excluded loot classes, shared-name families, other regions | INCOMPLETE (original local behaviour, unsynchronized as before) — Phase C |
| P2 XP from loot (client sandbox only, not host-owned) | INCOMPLETE (shared XP milestone) |
| Unattributed unsaved P1 units given to P2 before an unsaved host exit | DESIGN COMPROMISE (documented W3.4 limitation, logged) |

### Evidence
Build 0 errors / 0 warnings. All suites pass: Protocol 19, Sync 18, World 51, Vehicle 14, Travel 34, Handoff 37, Passenger 19, Interaction 16, CarBox 12, Player2 19, Player2Lifecycle 18, JointTravel 33, WorldIdentity 16, WorldMirror 26, W3 35, Durability 11, **WorldLoot 23 (new: P1/P2 pickup, simultaneous, duplicates, inventory full, interrupted pickup, late join, region return + respawn, normal save, unsaved exit, P1→P2 via drop (incl. reproduction) and via CarBox, saved-vs-unsaved quantities, same item type in different objects, shared names, exclusions, v3→v4 migration, history isolation, codecs + fuzz, failed write, WorldHost dispatch, dropped-item regression, source scan)**, launcher 21, redirect test. Version pins moved to 20 / 0.11.0; W3 pin relaxed to ≥ 19; Durability migration now expects v4. Offline tests do not exercise Unity, the census in a real scene, the original coroutine or the real save file. No Codex review.

## M5 W3.4 — CarBox & locker durability (unsaved host deposits) — **PARTIAL MANUAL QA (development gate waived by the user)**, 2026-11-12
**QA status (user report 2026-11-12, before W4.1):** positive in-game evidence for shared storage, real CarBox access, Player-2 transactions and journal recovery after a host restart. **Not conclusively tested end-to-end:** P1 deposit → P2 withdrawal → host exit WITHOUT saving (TESTING §24 step 5) — this recovery edge case stays **IMPLEMENTED BUT UNVERIFIED**. The user authorized W4.1 Phase B despite this gap.

Mod **0.10.4, protocol 19 (wire unchanged)**, p2inv file **v3** (written on the next host write; v1/v2 read). Backup before deployment: `%LOCALAPPDATA%\TS2MP\backups\pre-0.10.4-20261112-041838` (saves, p2inv/.bak/.stale, fleet, client sandbox; p2inv + .bak hashes identical to the live files). Deployed DLL SHA-256 `5bb807c769d2eb6c31cf0c4a5757fc3938b391d54730e1ef7db47e8cc9b7e6fa` (build = game folder).

### A. Cause (code-verified)
P1's deposit exists only in live fields; P2's withdrawal is durable (record +1, journal Car −1, `Storage_Item_` key = live − 1, watermark). After a host quit without the original save the disk still has P1's unit in `Item_` and no unit in `Storage_Item_`; `HostBind` replayed Car −1 with `Math.Max(0, …)` (`ApplyStorageDeltas`) → absorbed → P1 and P2 both own the item. Same for the locker. Two further defects found: (1) Player-2 entries were replayed before all host entries (a host-side prerequisite could never precede the withdrawal it supports); (2) the transfer wrote the storage key from the LIVE count (may contain unsaved P1 deposits), so a stray FBPP write could persist inconsistent counts.

### B. Verified original save lifecycle (Cecil IL)
`Inventory.MoveItemToStorage` → `ItemID.Move_To_Storage(int)` / `Move_Out_Of_Storage(int)`: fields only (`item_amount`, `item_amount_storage`/`item_amount_locker`, weight, capacity). Keys `Item_`/`Storage_Item_`/`Locker_Item_` are written only by `ItemID.Save_Item_Amount`, whose only caller is `SaveGame.SaveGameNewSystem` IL_04a7 (all items), always followed by `FBPP.Save` IL_058a / `FBPP.SaveToMainProfile` IL_0590 → `FBPP.SaveSaveFile(true)` (`WriteToSaveFile` + `BackupSaves`). `ItemID.Start` reads the keys. Other live storage writers: `ItemID.Remove_Item_Blackbay` (removes), `ItemID.MoveToStorageOnDrop` (Hillville conversion inside `SaveGameNewSystem`, saved at once), `CMS_Part.AddPartToLocker` (adds, not from the backpack).

### C. Invariant
Between original saves a storage key = disk value + journaled multiplayer deltas = the count a reload recovers (the mod now writes storage keys only with a journal entry, as recoverable values). A confirmed P2 withdrawal never makes that recoverable count negative: if it would, the missing unit must be a tracked unsaved P1 deposit, whose effect (P1 backpack −1, storage +1) is journaled immediately before the withdrawal entry in the same atomic p2inv write; otherwise the withdrawal is refused (nothing changes) until the host saves. Saved stock is consumed first; unconsumed P1 deposits keep the original rollback.

### D–E. Implementation
- `HostDepositLedger` (host memory, per storage kind + item type, cap 1024): `Move_To_Storage` postfix +1, `Move_Out_Of_Storage` postfix −1 (floor 0); cleared by the FBPP write inside `SaveGameNewSystem` (prefix + finalizer depth flag; a postfix = write returned) and on every `HostBind` (new GameManager). A stray FBPP write (no `Save_Item_Amount`) does not clear it.
- `P2Book.HostTransfer` (pure): duplicate/order/capacity checks first (a retransmission never adds a prerequisite) → `StorageDurability.Decide(withdraw, recoverable = key, ledger)` → `Transfer` → prerequisite pair inserted before the withdrawal entry: `HostItem −1` + `HostCar +1` (new kind 4) / `HostLocker +1` (existing kind 3), one host sequence. Plan: storage key = recoverable ± (prereq) − 1, `Item_` key = key − 1 (only the prerequisite effect, never unrelated live changes), `TS2MP_HostTxn` = seq, `TS2MP_StorageTxn` = txn.
- Durability: one `FleetStore.WriteAtomic` contains record + prerequisite + withdrawal; the result is sent after it. Write failure → `P2Book.Restore(mark)` + keys, live field, ledger, watermarks restored → `Busy`, nothing changed.
- `ReplayAll`: one pass in journal (= commit) order, P2 entries above `TS2MP_StorageTxn`, host entries above `TS2MP_HostTxn`; both watermarks advanced to the replayed maxima. `SaveCompleted` compaction unchanged.
- `HostJournal(HostLocker)` (client-requested Hillville conversion) now writes the locker key as recoverable + 1 instead of the live count.

### F–I. Recovery behaviour
Unsaved quit: P1 −1 (clamped at the disk value), storage +1 −1, P2 keeps the item → exactly one unit. Normal save: `Save_Item_Amount` writes the live counts, watermarks cover every entry, journal compacted, no replay. CarBox → `Storage_Item_` (Car/HostCar), locker → `Locker_Item_` (Locker/HostLocker): never cross-replayed; leases unchanged. Migration: v1/v2 files load unchanged (record, money, bank, tools, history id/confirmed, watermarks, host sequence, journal order); written as v3; a v2-labelled file carrying kind 4 is rejected as corrupt (fallback `.bak`, existing behaviour). **Real records checked read-only** (copies of `p2inv-0.dat` and `.bak`, v2: record rev 27, txn 15, 2 item types, host seq 10, journal 13) → v3 round trip identical. Rollback to ≤ 0.10.3 needs the backup (an old reader rejects v3 and would start Player 2 fresh).

### K–M. Conservation, crash, performance
Never deletes an item to resolve a conflict; never more P1 deductions than confirmed withdrawals needed. Crash before the write = original rollback; during = old or new file (atomic replace); after the write before the ack = the grant is reproduced and the client resolves it from the record; retransmission = `Unchanged`. Performance: two O(1) dictionary updates per P1 storage move (UI action), one dictionary lookup per P2 transfer, ≤ 2 extra 13-byte journal entries per dependent withdrawal (same single write as before), ledger clear per save. No per-frame work, no scans, no extra disk writes. **No FPS measured** (not expected to change).

### Status
| Subsystem | Status |
|---|---|
| CarBox/locker duplication after unsaved host quit | IMPLEMENTED BUT UNVERIFIED — PENDING MANUAL QA (offline model reproduces the old duplicate and passes A–J) |
| Unattributed unsaved unit (e.g. `CMS_Part.AddPartToLocker`) withdrawn by P2 | refused until the host saves — DESIGN COMPROMISE (necessary: otherwise unrecoverable) |
| P1 unit acquired after the last save, deposited, withdrawn by P2, unsaved quit | P2 keeps it, P1's acquisition rolls back (money of an unsaved purchase returns) — one item exists, documented limitation |
| A P1 deposit consumed by P2 becomes durable even if P2 later returns the unit | by design (the dependent transfer was confirmed) |

### Evidence
Build 0 errors / 0 warnings. All suites pass: Protocol 19, Sync 18, World 51, Vehicle 14, Travel 34, Handoff 37, Passenger 19, Interaction 16, CarBox 12, Player2 19, Player2Lifecycle 18, JointTravel 33, WorldIdentity 16, WorldMirror 26, W3 35, **Durability 11 (new: reproduction + A–J)**, launcher 21, redirect test. The model mirrors `HostTransfer`/`HostBind`/save hooks on the same pure classes; Unity, Harmony and the real save file are not exercised. No Codex review.

## M5 W3.3 — Remote flashlight visuals removed — **PENDING MANUAL QA**, 2026-11-12
Mod **0.10.3, protocol 19 (unchanged wire format)**. Backup before deployment: `%LOCALAPPDATA%\TS2MP\backups\pre-0.10.3-20261112-035156` (p2inv hash identical to the live file). Deployed DLL SHA-256 `0fa074c6a140797ab75b5e44305ef14e86fdfe3033f0f993f8492950e5c82bc1` (build = game folder).

**User QA of 0.10.2:** P1↔P2 drops, cross pickups, settling on the ground, pickup while the dropper's inventory is open, shared locker and Player-2 restart: working (user-confirmed). Remote chest lamp: **DEFECTIVE** — a bright magenta triangle (W3.1: white triangle). Product decision: no remote flashlight visual at all; no replacement.

**Removed (`src/Plugin/RemoteGear.cs`):** `ShowLamp`, `BuildLamp`, `SetLit`, `PoliceLamp` (+ the once-per-process `Resources.FindObjectsOfTypeAll(PolicemanAI)` search), `FlashlightItemId`, `FindChild`, fields `_lamp/_lens/_lampLit/_lampShown/_lampFailed/_nextLampTry/_nextLampSearch/_policeLampCache/_policeSearched`, `_policeT/_policeLight`, `LampToggles`, the per-sample lamp call in `Apply` and in `Seated`. `GearRules.Lamp/LampLength/IsLensMaterial` removed (`PlayerState.cs`), replaced by `GearRules.RemoteFlashlightVisual = false` (documentation constant). No remote flashlight GameObject, material instance, Light or shadow is created any more; nothing flashlight-related runs per frame on the observer. Remote spotlight code was already gone since W3.1.

**Kept:** the `Torch`/`HasLight` bits in the existing gear byte (protocol 19 unchanged, zero extra bytes; the sender still reads `PlayerScript.torch` and `item_IDs2[3]` once per snapshot, 20 Hz, compiled getters). Local flashlight: untouched — the mod never writes `torch`/`LightObj` except the pre-existing passenger-seat switch-off in `VehicleSync` (mirrors `CarController.EnterVehicle`), unchanged. Crowbar grip/swing, carry, dropped items, locker: unchanged code.

**Status:** remote flashlight visual removed — IMPLEMENTED BUT UNVERIFIED (PENDING MANUAL QA). Remote flashlight indication — INCOMPLETE by product decision (none shown).

**Evidence:** build 0 errors / 0 warnings; all suites pass (Protocol 19, Sync 18, World 51, Vehicle 14, Travel 34, Handoff 37, Passenger 19, Interaction 16, CarBox 12, Player2 19, Player2Lifecycle 18, JointTravel 33, WorldIdentity 16, WorldMirror 26, **W3Tests 35** — new case 35: flashlight bits round-trip without affecting the presentation, source scan of `RemoteGear.cs` for any lamp/material/light path, no plugin file creates a Light or writes the local torch outside `VehicleSync`; cases 26/34 lamp assertions replaced), launcher 21, redirect test. Offline tests do not show the rendered avatar.

### CarBox duplication (read-only review for the next milestone; NOT implemented)
- **Mechanism (code-verified):** P1 deposit lives only in the host save memory (`Item_<id>` −1, `Storage_Item_<id>` +1). P2's withdraw is durable (p2inv record +1, Car journal −1 above `TS2MP_StorageTxn`). Host quits without the original save → disk has the pre-deposit counts. On reload `Player2Sync.ApplyStorageDeltas` replays Car −1 with `Math.Max(0, …)`: the disk storage never contained that unit, so the decrement is absorbed (or eats an older unit), while P1's disk backpack still holds the item → duplicate. Same shape for the locker (`Locker_Item_`).
- **Recommendation (host-authoritative, no change to the original save schedule):** when the host commits a P2 withdrawal of item X, check a host-memory counter `unsavedHostDeposits[kind][X]` (incremented by the host's own `ItemID.Move_To_Storage(kind)` while P2 is connected, reset when the original save writes `TS2MP_HostTxn`/`TS2MP_StorageTxn`, i.e. the existing watermark hook). If > 0, write in the same durable p2inv write, before acknowledging P2, a host-journal pair with one host sequence: `HostItem X −1` (P1 backpack) and a new kind `HostStorage(kind) X +1` (the deposit), and decrement the counter. Replay rule unchanged: above `TS2MP_HostTxn` only → after a no-save quit the deposit is reconstructed (P1 −1, storage +1, then Car −1 = net: P1 lost it, P2 has it); after a normal save the watermark covers it and nothing replays. Never journal host moves P2 did not consume (single-player rollback semantics stay original). Needs: one new `JournalKind`, p2inv file v3 (or a reserved kind value), tests for save/no-save × car/locker × repeated withdraws, and a check that replay ordering applies the deposit pair before the Car −1 (ascending host sequence before Player-2 txn, or a clamp-free combined apply).

## M5 W3.2 — Dropped-item settling, inventory-open drops, police chest lamp, crowbar grip — **PENDING MANUAL QA**, 2026-11-12
Mod **0.10.2, protocol 19** (both instances; one install folder). Backup before deployment: `%LOCALAPPDATA%\TS2MP\backups\pre-0.10.2-20261112-031056` (saves + p2inv/fleet records + client sandbox; p2inv hash identical to the live file). Deployed DLL SHA-256 `dfd5b8f74d49fbb845bc184b2cee530f58e7b6647230d022f2bb508ba4026ff6` (build = game folder).

### A. Evidence (user QA of 0.10.1, logs `20261112-023722_host_9c7e43af`, `…023730_client_10cda049`)
Transfers both ways committed exactly once (`WITEM host dropped item 0 as #1`, `P2INV item txn #2/#3/#4/#5`, `WITEM host picked up #3`). Host item #1 was dropped at 01:39:31 and picked up by P2 at 01:39:47 while the host's `WITEM_STATS` still showed `settles=0`: P2 saw it at the registry pose = the drop point. Client drops #3/#5 produced one settle between them.

### B. Root cause of floating remote items (verified IL)
- Every backpack drop happens inside the pause menu: `Inventory.DropItemNewSystem` is reached only from the inventory UI and `PlayerScript.EnableInventory` IL_00b0 sets `Time.timeScale = 0` (`DisableInventory` sets 1). The original object is instantiated at once at `Inventory.dropPos` (in front of the player, in the air) with a dynamic Rigidbody (IL_0082–IL_0139) but cannot fall until the menu closes.
- The registry recorded that drop point; observers spawned the copy there, kinematic, with its original solid colliders → a solid object in the air until a settle arrived.
- W3.1 settle detection (`velocity < 0.02 || IsSleeping || isKinematic`, then "moved ≥ 3 cm") could only fire after the dropper closed the menu and the object moved; a pickup or a long menu stay before that left observers with the floating copy. Nothing marked an item as "not settled yet", so a joiner also got the airborne pose.
- Original rigidbody lifecycle (new finding): `Pickupable.<Start>d__68` sets `thisRigid` + `deleteRigidInTime` (non-heavy); `Pickupable.Update` IL_0181–IL_01be **destroys the Rigidbody** once `IsSleeping()` or `isKinematic`. Every resting dropped item is therefore a static collider object; the observer's kinematic copy loses its Rigidbody the same way (no competing simulation).

### C. Fix (authoritative settle + observer presentation)
- Registry lifecycle bit `WorldItem.Settled` (bit 7 of the Sim byte; record stays 34 B, 30 items still fit): drop = Falling, first settle report = Settled. Protocol 18 → 19 (wire semantics changed).
- Owner (the dropper's instance, P1 or P2; the host never simulates P2's item): `SettleRules.OwnerShouldReport` — never while paused; first report when the original removed the Rigidbody, or it is asleep/slow after ≥ 0.2 s of running physics; always sent once (marks Settled), afterwards only after ≥ 3 cm / 5° movement. Checks 5×/s while unreported, 1×/s after; no streaming.
- Observer: a Falling item is shown on the surface straight below the drop point (one `RaycastNonAlloc` per registry event against the layers the item's own layer collides with per the original physics matrix; skips itself, triggers, players/avatars, moving bodies; lift capped at 0.25 m, no hit → reported pose). A Settled item is placed exactly at the reported rest pose (tables, shelves, slopes). Joiners use the same rule from the current registry value. Original colliders are kept (solid on the surface, like an original resting item).
- Stale settles after pickup / region clear / from the non-simulating player stay refused (`Stale` / `NotAuthorized`), unchanged ownership/transaction code.
- Diagnostics `WITEM_DIAG` for the first 8 items of a session: drop (id, item, dropper, region, position, menu state/timeScale, rigidbody, colliders), owner settle (pose, reason, fall height, seconds after drop / unpaused, result), observer show/update (reported vs. shown pose, surface hit, rigidbody, colliders). `WITEM_STATS` adds `settleApplied`, `surfaceShown`, `surfaceMiss`.

### D. Drop while the inventory stays open
Cause: original-game mechanic, not the multiplayer transaction. The original drop runs immediately (inventory −1, object instantiated) on both roles (host: at once; client: after the host commit, ~25–40 ms in the logs); the object cannot fall because the inventory is the pause menu (timeScale 0). No deferred/queued action on close exists in `DropItemNewSystem`. **Result:** the observing player now sees the item promptly on the surface below the drop point even while the dropper keeps the menu open; the dropper's own object keeps the original behaviour (falls when the menu closes). Not changed on purpose: `Time.timeScale` and the pause (a manual `Physics.Simulate` would step the whole scene, cars included). Whether the world behind the menu is visible at all is NOT verified (QA C).

### E. Chest lamp (verified asset hierarchy, UnityPy read of level1 / level3 / sharedassets1)
- All five police instances (MainScene `NPCs/116/NPC (3)/(4)`, `MANAGERS/POLICE MANAGER/POLICE/Policeman`, `…/Policewoman/femalePolice1`, `SIDEWALK NPCs/Sidewalk_Police`, `Policeman Ragdoll2`) carry `PolicemanAI.flashlight` = `flashlight_clean` **in `mixamorig:RightHand`** (local scale 0.7, inactive by default): `flashlight_body` (mesh extents 0.034×0.034×0.144, materials `flashlight_glass_clean` + `flashlight_clean 1`, Standard) with child `GameObject` (spot `Light`, 72°, range 10, intensity 2.5) + `flashlight_focus_ring` (z +0.092, material `flashlight_clean`). **No police model has a chest-mounted lamp**; the requested "original chest equipment" does not exist — the chest placement remains the agreed DESIGN COMPROMISE using the original hand flashlight assembly.
- Triangle root cause: W3.1 copied the right object but made **all 4 material slots** HDR-white emissive (×1.6, material instances) → the whole torch rendered as one glowing white shape (with bloom), regardless of view angle.
- Now: whole assembly copied (Light/scripts stripped, original shared materials untouched), verified by its `flashlight_body` child, uniformly scaled to 0.14 m (proportions kept), left chest, back end on the shirt, lens forward ~10° down (lens end = focus-ring end). Only the lens slot gets one material instance (copy of `flashlight_glass_clean`), emission on/off on change; off = no emission. No Light, no shadows, no AI interaction. Lens instance destroyed on avatar rebind; copies die with the avatar (disconnect / scene unload); hidden when seated.

### F. Crowbar
Simple attachment per user decision: long axis across the palm (pinky → index knuckle), mesh's second axis along the fingers, **shaft middle at the palm centre** (half-way wrist → middle knuckle), parented to `mixamorig:RightHand`. W3.1's grip 15 % from the end (85 % hanging below, 60° down) and the −12° upper-arm lift are removed. Swing (`GearRules.SwingCurve`, Attack() counter) unchanged. DESIGN COMPROMISE (open hand), PENDING visual QA. Log `AVATAR_GEAR held tool … shaft-to-palm <m>`.

### G. Status
| Subsystem | Status |
|---|---|
| Item ownership / transactions / locker | unchanged code, user-confirmed in 0.10.1 |
| Falling/settled lifecycle + observer surface placement | IMPLEMENTED BUT UNVERIFIED — PENDING MANUAL QA |
| Drop with inventory open | observer: IMPLEMENTED BUT UNVERIFIED; dropper: original pause behaviour (limitation, documented) |
| Chest lamp (police assembly, lens-only glow) | IMPLEMENTED BUT UNVERIFIED; chest mount = DESIGN COMPROMISE (no original chest lamp exists) |
| Crowbar grip | DESIGN COMPROMISE, PENDING visual QA |
| Crowbar swing | unchanged (user-accepted in 0.10.1) |
| CarBox P1-deposit → P2-withdraw → host quit without save | **HIGH-RISK, open, blocker before W4** (plan in W3.1 B, not implemented here) |

### H. Performance
Added: per frame one loop over this region's bound items (≤ 30, owner items only accumulate unpaused time); owner checks 5×/s until reported, then 1×/s; per registry event and item: one `Physics.SyncTransforms` + one non-allocating raycast (observer, falling items only) — no per-frame searches, no streams. Network: unchanged message sizes (bit in the existing byte); settle = one 37 B proposal per item (plus one per real later movement). Lamp: one material instance instead of four. **No FPS measured** (enable `Debug.PerfStats` for QA G).

### Evidence
Build 0 errors / 0 warnings. All suites pass: Protocol 19, Sync 18, World 51, Vehicle 14, Travel 34, Handoff 37, Passenger 19, Interaction 16, CarBox 12, Player2 19, Player2Lifecycle 18, JointTravel 33, WorldIdentity 16, WorldMirror 26, **W3Tests 34 (8 new W3.2 cases)**, launcher 21, redirect test. Offline tests cover registry lifecycle, settle rules, surface-offset rule, codec, gear constants — not Unity physics, raycasts, rendering or poses. No Codex review.

## M5 W3.1 — Dropped-item repair, remote crowbar grip/swing, chest lamp — **PENDING MANUAL QA**, 2026-11-12
Mod **0.10.1, protocol 18** (both instances). Backup before deployment: `%LOCALAPPDATA%\TS2MP\backups\pre-0.10.1-20261112-023459`. Deployed DLL SHA-256 `ff97006b…a017e53a` (build = game folder).

### User QA of 0.10.0 (logs `20261112-020657_host_1d1ee760`, `…020706_client_50a156f8`)
Locker deposit/withdraw (both players), held-tool visibility and flashlight on/off: working. Drops: host log `WITEM dropped object of item 0 not found after the original drop: not bound` ×2; Player 2 had an empty backpack after its locker deposit (record `items 0`), so only host drops were attempted. The two host drops stayed as local objects on the host (inventory −1 by the original, item on the ground, not lost).

### A. Root cause (verified IL)
`Inventory.DropItemNewSystem` instantiates `ItemID.drop_object` untagged (Pickupable on the root, `GetComponent<Pickupable>` IL_0089…). The `"Pickupable"` tag is assigned only by `Pickupable.<Start>d__68` (IL_00b9 `set_tag`), which `Pickupable.OnEnable` starts and which first waits `WaitForSecondsRealtime(0.05)` (IL_002a). W3's postfix searched `GameObject.FindGameObjectsWithTag("Pickupable")` immediately after the original returned → the new object was never in the result. Same code path on host and client (the client runs it after the host's commit), so client drops would have failed identically. Item 0 is a real item id.

### B. Repair
- **Capture:** a narrow transpiler on `Inventory.DropItemNewSystem` passes the result of its only `Object.Instantiate<GameObject>` call through `WorldItemSync.OnDropInstantiated` (same object returned). `DropCapture` (pure) is armed in the prefix, records the first instantiation, and the postfix binds it after the original set `item_ID`/`wasDropped`. No tag, no scene search. If the transpiler does not find exactly one call site, shared drops are switched off (original drops, logged) instead of half-working.
- **Refusal before mutation (`DropGate`, pure):** region unknown, region limit (30) reached, another Player-2 transaction in flight, Player-2 inventory not synchronized → the prefix returns false: the original never runs, the inventory is unchanged, no untracked object (log `WITEM drop refused before the original ran`, rate-limited). Host checks the book before its original drop; the client checks its registry copy and the host refuses again (`Busy`). Special items (heavy/car/drone/story/mission) keep the original local drop, logged.
- **Ownership chain (unchanged from W3, now reachable):** P1: original drop (backpack −1, host sequence + watermark in save memory) → registry item → claimer. P2: host record −1 written durably → registry item → original drop runs locally. Pickup: host claim (one winner) → claimer's record/backpack +1 (P2 durable; P1 journaled when the item came from P2) → registry removal. A capture failure after the host original (should not happen) leaves a local object on the host, never a loss.
- **Still open (not changed, HIGH-RISK, blocker candidate for W4):** P1 deposits into the CarBox → P2 withdraws (durable) → host returns to the menu / quits without saving → P1's save still has the item: one duplicate. Narrow repair plan: journal the host's own storage moves while P2 is connected (HostItem −1 with a host sequence written next to `Storage_Item_`/`Locker_Item_`, replayed only for items later withdrawn by P2), same pattern as the W3 drop journal.

### C. Remote crowbar grip and swing
- Investigation: the associate model has only Idle/Walk/Run/Sneaking/Kneel/Sitting/CarryRun; no NPC melee strike clip exists in code (`AI` has only an `armedAnimation` threat pose + `armed_weapon`, residence scenes only, `AI.Update` IL_2984–IL_29af; police/guards/mob: shoot clips). No reusable original third-person tool pose.
- Grip (DESIGN COMPROMISE, needs visual QA): the tool copy is placed once from the avatar's own pose, convention-free: long mesh axis pointing forward-down (~60°) from the palm (between `mixamorig:RightHand` and `RightHandMiddle1`), gripped 15 % from the upper end, then parented to the hand (follows walk/run/crouch); while held the right upper arm is lifted 12° forward in LateUpdate.
- Swing: `PlayerScript.Attack()` postfix (one call per original attack, `PlayerScript.Update` IL_3994) → 4-bit counter in the snapshot gear byte → one 0.55 s procedural right-arm swing (raise −150°, strike −40°, recover) for crowbar/baton in LateUpdate after the legacy Animation (one bone rotation per frame; locomotion untouched; no replay on reconnect; duplicates ignored; presentation only, no damage).

### D. Chest lamp (replaces the remote spotlight)
Mesh source: the police NPC's own `PolicemanAI.flashlight` object (switched on by `PolicemanAI.OnEnable` IL_0118 at night), found once per process in the loaded police assets; fallback: the flashlight item's `drop_object` (`item_IDs2[3]`). Meshes only (Light/scripts stripped, cone/glow meshes dropped), ≤ 16 cm, on the left chest of `mixamorig:Spine2`, lens forward. Shown while the remote player owns a flashlight (new gear bit), emissive (one material-instance set per lamp, emission keyword/colour toggled only on change) while on, dark when off, hidden when seated. No light source, no shadows → the old remote spotlight and its cost are gone; `Avatar.RemoteFlashlightShadows` removed.

### E. Status
| Subsystem | Status |
|---|---|
| Drop capture + binding (original Instantiate) | IMPLEMENTED BUT UNVERIFIED — PENDING MANUAL QA |
| Refusal before inventory change (gate) | IMPLEMENTED BUT UNVERIFIED (W3Tests 22, 24) |
| Locker (W3A) | user-confirmed working in 0.10.0, code unchanged |
| Crowbar grip | DESIGN COMPROMISE, PENDING visual QA |
| Crowbar/baton swing | IMPLEMENTED BUT UNVERIFIED (procedural, no original clip exists) |
| Chest lamp | IMPLEMENTED BUT UNVERIFIED (asset source logged as `AVATAR_GEAR chest lamp from …`) |
| CarBox P1-deposit → P2-withdraw → host quit without save | HIGH-RISK, open (plan in B) |

### F. Performance
Removed: one remote spot light per visible avatar. Added: one bone rotation per frame while a remote tool is held/swung; one ownership read per snapshot (20 Hz, compiled accessor); lamp built once per avatar (police search once per process, retry ≤ 1/5 s only while no source is loaded). Drops: one extra static call per original drop, the tag scan is gone. Network: unchanged size (34 B snapshot; gear byte now carries owns-light + swing counter). **No FPS measured yet.**

### Evidence
Build 0 errors / 0 warnings. All suites pass: Protocol 19, Sync 18, World 51, Vehicle 14, Travel 34, Handoff 37, Passenger 19, Interaction 16, CarBox 12, Player2 19, Player2Lifecycle 18, JointTravel 33, WorldIdentity 16, WorldMirror 26, **W3Tests 26 (5 new W3.1 cases)**, RedirectTest pass, launcher 21. Offline tests cover the gate, capture ordering, registry and gear rules — not Unity instantiation, rendering, poses or FPS. No Codex review.

## M5 W3 — Shared hideout locker, shared dropped items, held/carried objects, flashlight — **PENDING MANUAL QA**, 2026-11-12
Mod **0.10.0, protocol 17** (both instances must run 0.10.0; one install folder serves both). Pre-deployment backup: `%LOCALAPPDATA%\TS2MP\backups\pre-0.10.0-20261112-002336` (saves, p2inv/fleet records, client sandbox, PlayerPrefs). The p2inv file is now format v2 (0.9.x cannot read it; restore the backup to roll back).

### A. Verified original mechanics (Cecil IL, Assembly-CSharp 1.27c, read-only, this milestone)
- **Locker:** the hideout locker = `CarBox` with `storage_type 1` → `PlayerScript.OpenStorage(1)` → `Inventory.OpenStorage` (`storage_Type`, `isStorage`); moves only via `Inventory.MoveItemToStorage` → `ItemID.Move_To_Storage(1)` / `Move_Out_Of_Storage(1)` (`item_amount_locker`, capacity `current_locker_capacity` / `max_locker_capacity`, same weight/max_amount/story checks as the car storage); saved by `ItemID.Save_Item_Amount` as `Locker_Item_<id>`. One per-type counter, no per-item metadata.
- **Drop:** `Inventory.DropItemNewSystem` (UI only, no code callers): `Instantiate(ItemID.drop_object, dropPos.position, drop_object.rotation)`, `Pickupable.item_ID`, `wasDropped = true`, `x10XP` if `x10xp_amount_of > 0` else `add_any_XP = false` + name `"dropped"`, `destroy_if_was_picked = false`, `SetActive(true)`, dynamic Rigidbody (continuous), then `ItemID.Drop_Item` (−1, weight; drone unassign / stolen-car sale side effects).
- **Pickup:** `PlayerScript.Update` IL_7bcd–IL_7c6c (weight / max_amount / `cant_pick_reason` checks) → `Pickupable.PickUp` → `<PickingItem>d__72` → `ItemID.Item_Picked(name, xp, wasDropped, special)` (no XP for dropped items) → `Destroy`. Only caller of `Pickupable.PickUp` is that branch.
- **Dropped items are never saved**; a MainScene reload destroys them. **Correction of earlier docs** (PROGRESS M4.3.3 A, CODEBASE_MAP): the dropped-item → locker conversion `GameManager.TryToMoveDroppedItemsToStorage` (every `Pickupable`-tagged `wasDropped && !is_heavy_item` → `ItemID.MoveToStorageOnDrop`: locker +1 unless `max_amount > 0`; the object stays) runs from `SaveGame.SaveGameNewSystem` IL_042a–IL_0448 only when `GameManager.current_location == 1` — which `GameManager.Start` sets for **Hillville** (IL_0494; Madison 0, hideout/pawn/garage/heists −1). It is not a hideout mechanism.
- **Flashlight:** owned = `item_IDs2[3].item_amount > 0`; on = `PlayerScript.torch`, toggled by Rewired `flashlight` (IL_379c–IL_3883, blocked while hacking / in a vehicle / on a call / lockpicking / on PC / hiding), visual = `PlayerScript.LightObj` (SetActive); forced off when `Inventory.hasFlashlight` is false, by `HidePlayer` and `CarController.EnterVehicle`. `AI.Update` reads the local `torch`. Lit-player detection = `ShadowDetector` (`FindObjectsOfType<Light>` filtered by `lightLayers`) → `isHitByLight`.
- **Held tools:** `PlayerScript.currentItem` (Select*: 0 hand, 1 crowbar, 2 binoculars, 3 PDA, 4 hacking laptop, 5 baton, 6 blowtorch, 7 gas tank, 8 key fob, 9 meat, 10 tranquilizer, 11 radio, 12 cloak, 99 phone, 102 brick) → `ActivateWep` activates first-person objects (`CrowbarObject`, `batonObj`, …) on the FP arm rig (legacy `L_Hand`/`R_Hand` clips). **No third-person tool attachment or holding animation exists in the game.**
- **Heavy carry:** `Pickupable.PickUpHeavy/DropHeavy`, `PlayerScript.isCarrying` + `CarryItem` (a world object moved to `carryPos`), heavy `ItemID`s never enter `item_amount`. The associate model has the original `CarryRun` clip.

### B. W3A shared locker (`CarBoxSync`, `Player2Sync`, `WorldHost.StorageRequest`)
The existing CarBox architecture serves both storages: lease `carbox` / contents `carboxItems` / request `carboxReq` with registry arg = storage kind (0 car, 1 locker); a second `CarBoxLease` (`WorldHost.Locker`), same exclusivity, session ids, renew/expiry (20 s), release on close / region change / disconnect. Client may open the locker only in the hideout region. Client moves = `storageTxn` with a kind byte (14 B; 13 B = car, M4.3.3 format kept): host validates stock, original locker capacity and backpack `max_amount`, applies record + journal (kind Locker) + host `item_amount_locker` + `Locker_Item_` key + watermark, writes p2inv **before** acknowledging; client runs the original move afterwards. Locker and car journals share the Player-2 watermark `TS2MP_StorageTxn` (both counts live in the same save memory) but replay into their own key families. Blackbay host guard extended (no host sale from the locker while P2 holds it). `Locker_Item_*` reclassified `MultiplayerOwned` in `KeyPolicy` (never mirrored).

### C. W3B shared dropped items (`src/Shared/WorldItems.cs`, `src/Plugin/WorldItemSync.cs`)
- Identity: host-assigned id per registry epoch; registry key `witems` (Region scope, arg = region) = all items of that region {id, item type, origin player, origin txn, rest pose (pos + 16-bit quaternion), simulating player} — 34 B/item, ≤ 30 items/region (1 KB value). Tracked by the host without a loaded scene.
- **Drop:** host: original `DropItemNewSystem` runs, its instantiated object is found (one `Pickupable` tag lookup per drop) and registered in place (host sequence D + watermark `TS2MP_HostTxn` + `Item_<id>` written into the save memory). Client: the original is refused, `itemTxn Drop {txn = AppliedTxn+1, item, region, pose}`; host: book check (region, limit) → Player-2 record −1 → p2inv durable → registry; on Accepted the original drop runs (same item selected) or `ItemID.Drop_Item` (counters only, object presented from the registry).
- **Pickup:** host-authoritative claim, exactly one winner (the first committed; host clicks are applied in place). Client: `itemTxn Pickup` → record +1 durable → registry removal → the original pickup coroutine runs on the client; the transaction stays pending (reports suspended) until `Item_Picked` actually counted it (fallback: original `Item_Picked` called directly after 4 s). Loser: Stale, nothing gained, object removed by the registry.
- **Cross-player crash safety (host journal kinds HostItem / HostLocker, p2inv v2):** P2 picks up P1's drop → journal "P1 backpack −1 at host seq D"; P1 picks up P2's drop → journal "+1" with the watermark written after the original counted it; P2 items converted into the host locker → "locker +1". Replayed after a host load only when the save predates them (save watermark < seq) → a host reload / quit without saving neither duplicates nor loses a transferred item.
- **Presentation:** each instance shows the items of its own region with the original `drop_object` prefab configured like `DropItemNewSystem` (kinematic rigidbody). The dropper's original object keeps its physics; its rest pose is reported once settled (checked 2×/s, own items only, re-reported only after ≥ 3 cm / 5°), committed by the host. No transform streaming.
- **Lifetime (original semantics):** items stay while anyone is in the region; when the region empties (both left, reload, disconnect with the host elsewhere) they are cleared — the original scene reload destroys drops. A committed Player-2 drop that is cleared this way is lost with the world, never duplicated (as in single player).
- **Hillville conversion:** host save in Hillville → registry items of that region converted on the host locker with the original `ItemID.MoveToStorageOnDrop` (max_amount items stay), removed from the registry exactly once; unregistered local drops keep the original loop. Client save in Hillville → `itemTxn Convert` → the host does the same; the client's sandbox locker is never used → the M4.3.3 data-loss path (P2 drop converted into the throw-away client locker) is closed.
- Not shared (original local behaviour, logged `WITEM … not shared`): heavy items, stolen cars, drones, story/mission items, items without `drop_object`.

### D. W3C held / carried objects, W3D flashlight (`PlayerState.cs`, `PlayerSync`, `RemoteGear.cs`, `RemoteAvatar`)
- Player snapshot 29 → **34 B**: camera pitch, gear flags (torch, carrying), `currentItem`, carried item id+1. State rides the existing 20 Hz sequenced stream → correct after loss, reconnect, scene reload; no separate event protocol (+5 B × 20 Hz = 100 B/s per direction).
- Held tool: the observer's own original first-person tool object (MeshRenderers only, FP arms dropped) on the avatar's `mixamorig:RightHand`, pooled per tool (no allocation on re-equip), hidden while seated. **DESIGN COMPROMISE (necessary):** the game has no third-person tool attachment/animation — placement is bounds-centred in the hand, the avatar keeps its walk/idle clips; logged as `AVATAR_GEAR held tool …` for visual QA.
- Heavy carry: original `CarryRun` clip (paused = holding pose when standing) + the carried item's original `drop_object` mesh in front of the chest. **DESIGN COMPROMISE:** the carried world object itself still stands at its original place in the observer's world (shared heavy-loot ownership = W4). Placing heavy loot in the van/trunk is not synchronized (W4).
- Flashlight: copy of the observer's original `LightObj` (light + beam mesh) on a head pivot oriented by remote yaw + pitch; off = disabled, one copy per avatar (no duplicates on repeated states), destroyed with the avatar (disconnect / other region). Remote shadows off by default (`Avatar.RemoteFlashlightShadows`, original setting logged). The copy's GameObject layer is outside every `ShadowDetector.lightLayers` → the remote beam can never make the local player "lit" for NPC AI. NPCs still detect only the local player (W8).

### E. Status
| Subsystem | Status |
|---|---|
| W3A locker lease, transfers, journal, isolation (pure) | IMPLEMENTED BUT UNVERIFIED (W3Tests 01–06) |
| W3A original locker UI on the client, contents, moves | IMPLEMENTED BUT UNVERIFIED — PENDING MANUAL QA |
| W3B registry, claims, exactly-once record, host journal, lifetime, conversion (pure) | IMPLEMENTED BUT UNVERIFIED (W3Tests 07–19) |
| W3B original drop/pickup hooks, object capture, presentation, settle | IMPLEMENTED BUT UNVERIFIED — PENDING MANUAL QA |
| W3C held tools | IMPLEMENTED BUT UNVERIFIED; placement DESIGN COMPROMISE |
| W3C heavy carry | IMPLEMENTED BUT UNVERIFIED (animation + visual only); world object/trunk = INCOMPLETE (W4) |
| W3D flashlight | IMPLEMENTED BUT UNVERIFIED; GPU cost not measured |
| Item limit 30 per region (31st drop does nothing) | DESIGN COMPROMISE (registry value size) |
| Host returns to the menu without saving after giving P1's item to P2 via CarBox (pre-existing M4.3.3 path, not the new drop path) | HIGH-RISK, unchanged: CarBox deposits of P1 are not host-journaled |
| Shared cash/bank | not started (W7, user decision recorded) |

### F. Performance (design + offline; **no in-game measurement yet**)
- Per frame: `WorldItemSync.Update` a few comparisons; the registry is read only when its head revision / region / scene changed; settle check 2×/s for own dropped items; no allocation in steady state (timestamps instead of Stopwatch objects). `RemoteGear` per visible frame: early-outs, one pivot pose while the light is on. Snapshot capture: 4 compiled field reads at the send rate; carried item resolved once per carried object.
- Events only: drop = 1 proposal (37 B) + region list delta (≤ 1 KB) + record delta + result; pickup the same; settle once per drop; locker = same messages as the CarBox. Object spawn = one `Instantiate` per remote item (per region entry), one tag lookup per own drop.
- GPU: one extra spot light per visible remote flashlight, shadows off by default. **Not measured.** Use `Debug.PerfStats = true` (PERF lines) on both instances for TESTING §20 H.

### Evidence
- Build 0 errors / 0 warnings. ProtocolTests 19/19, SyncTests 18/18, WorldTests 51/51, VehicleTests 14/14, TravelTests 34/34, HandoffTests 37/37, PassengerTests 19/19, InteractionTests 16/16, CarBoxTests 12/12, Player2Tests 19/19, Player2LifecycleTests 18/18, JointTravelTests 33/33, WorldIdentityTests 16/16, WorldMirrorTests 26/26, **W3Tests 21/21 (new)**, RedirectTest pass, launcher 21/21. Version-pin assertions moved to 17 / 0.10.0; `KeyPolicy` locker assertion updated.
- Deployed 2026-11-12; `TS2MP.Plugin.dll` SHA-256 `30c1708d…5c01b93` identical in `build\plugin` and the game's `BepInEx\plugins\TS2MP`.
- Offline tests prove host logic only, not Unity behaviour, original UI, physics, rendering or FPS.
- Codex review: **not performed** (last attempt failed with HTTP 401; not retried, per instructions).

## M5 hotfix 0.9.1 — Player 2 below the map after the caught-screen Load — **PENDING MANUAL QA**, 2026-11-11
Mod **0.9.1**, protocol 16 unchanged. Partial hotfix: the arrest/load spawn defect only (the hotfix prompt was received truncated at "7. Player 2 money"; money and performance sections not yet addressed).
- **Evidence (logs 2026-11-11 19:20–19:36 UTC, client `20261111-201955_client_d77c5b44`):** P2 drove the Ranger in Madison, then a MainScene reload without any travel request; `ARRIVAL MadisonSt: activating Ranger (registry)` + `ARRIVAL driver seating skipped (no travel grant)`; nothing placed the player. Menu → Continue repeated it (`activating no car (registry)`). Host: `SNAPSHOT invalid values pos=-10,01,-50026,28,145,58` (x/z = MainScene's default player position, not a Madison spawn; first invalid snapshot logged only once y passed −50 000).
- **Original mechanics (Cecil IL):** `GameManager.GotCaught(int)` (non-hardcore) shows the caught screen; its Load button = `GameManager.LoadCheckpoint` → `LoadCheckpointIE` (0.5 s) → `Application.LoadLevel("MainScene")` — **no save**; `InitializePrefs.Awake` → `FBPP.Start` re-reads the instance's save file (client: sandbox; host world untouched). `GameManager.Start` Madison IL_03f4–043a / Hillville IL_049b–04d1: with `Story > 3`, `Saved_Pos == 0` → `CarController.IsStartingCar()` is the **only** placement of the player, else `SaveGame.LoadPlayerPosition()`. `SaveGameNewSystem` writes `Saved_Pos = 1` only at save points (IL_00dc) and 0 on travel (IL_0156) → after any travel save, Load/Continue in Madison/Hillville always goes through `IsStartingCar`.
- **Root cause (mod, since M4.2):** `VehicleSync.AllowStartingCar` refuses the seating without a Carry travel grant (correct: the car may be the other player's), but `TryPlace` treated "no travel context" as "original position kept" → the player stayed at MainScene's default position, with no ground there in these maps → endless fall. Not a W1/W2 regression; latent in 0.8.0 for any load/continue into Madison/Hillville without one's own car seating.
- **Fix:** when the seating is refused without a travel grant, a recovery arrival context (Join placement) is created → the existing checked on-foot placement (near the other player / the region car / the original leave point `GameManager.leavePoints[MadisonPoint|HillvillePoint]`, ground-ray verified, not on a car) runs once the region is confirmed. Fall speed (`PlayerMotorBehavior.velocityY`) reset after every placement. `ARRIVAL_DIAG` logs reason (caught Load / menu Continue / restart), `Saved_Pos`, `Story`, player position, CharacterController state, car. Log-only postfix/prefix on `GotCaught`, `LoadCheckpoint`, `LoadMenu` label the reason.
- **Fall guard (both roles, on foot, fleet regions):** checked every 0.5 s (no per-frame work beyond a time compare); last grounded position per region; lost = airborne ≥ 3 s and > 60 m below the last ground (or below −500 without one) (`FallRules`); recovery to the last grounded position, else the original leave point, else the other player — max 3 per region visit, ≥ 10 s apart, then `FALL_RECOVERY gave up` (no loop). Never moves a player in a car or a seated passenger; never touches the other instance.
- **Load semantics in co-op (unchanged, documented):** P2's Load reloads only its sandbox checkpoint (host save and host world untouched); P2 inventory/money are re-applied from the host record in the new scene (log: `P2INV … restored`); world keys re-mirrored at the MainScene load; the driving lease was released at scene exit (`driver release sent`), region change ends any passenger ride / handoff.
- Status: IMPLEMENTED BUT UNVERIFIED. Tests: TravelTests 34/34 (new case 34 fall rule), all other suites unchanged and passing; build 0 warnings; deployed (hash verified).

## M5 W1 + W2 — World identity census & host-authoritative world-key mirror — **PENDING MANUAL QA**, 2026-11-11
Mod **0.9.0, protocol 16** (both instances must run 0.9.0; one install folder serves both). Design evidence: `docs/WORLD_SYNC_AUDIT.md` (§R addendum for what this milestone verified/corrected).

### A. W1 — world object identity (`src/Shared/WorldIdentity.cs`, `src/Plugin/WorldCensus.cs`)
- Identity of a fixed scene object = FNV-1a 32 over `<scene>/<hierarchy path>#<kind byte>`, namespaced by region (`IdentityNamespace`: region scenes → region id, `MainScene` → own namespace −1000, menu/puzzle → no census). Path segment = GameObject name, plus `[siblingIndex]` only where siblings share the name; `@k` for the k-th component of the same kind on one object. Wire id `WorldObjectId` = namespace i32 + hash u32 (8 B) — designed for W3+, **no W1 network traffic**.
- Census point: `SceneManager.sceneLoaded` (after Awake/OnEnable, **before any Start()** of that scene) → the hierarchy is the serialized asset on every instance; nothing has been destroyed yet (`Pickupable.<Start>d__68` destroys picked loot only after a 0.05 s realtime wait, VO). One run per loaded scene instance (`CensusGate`), never per frame; read-only (no enable/move/rename/destroy).
- Kinds (25, all verified type names): Pickupable, Door, Lockpick, LockedWindow, SafeMaster, SecurityCamera, SecurityPanel, LightSwitch, FuseBoxSwitch, Alarm, SelectResidence, AI, GuardAI, DogAI, PolicemanAI, SidewalkAI, StoryObject, ActivateObjectStory, Medkit, HiddenItem, MailBox, ParcelLocker, ItemSpawner, RandomFileCabinet, CopCar. Categories: Static (doors, locks, windows, safes, cameras, panels, switches, alarms, mailboxes), Persistent (loot keyed by name, residences, medkit, hidden item), Dynamic (dropped loot `"dropped"`/`wasDropped`, police, cop cars), TimeDependent (residents/guards/dogs, story objects), Unsupported (pedestrian pool, random spawners/cabinets, every ambiguous id).
- Registry: per namespace a list of (hash, kind, category, component ref) + hash index; duplicate paths and hash collisions are detected, diagnosed (≤ 32 lines) and marked ambiguous — **an ambiguous id never resolves**. Paths exist only during the census (and in the optional export) → steady state ≈ 24–50 B per object. Tables dropped on single scene load / scene unload; destroyed objects are released on lookup. Digest (order-independent) per namespace logged; `stable=yes/NO` compares with the previous load in the same process; compare host vs client logs for cross-instance stability.
- Loot names: the census counts loot objects whose names are shared (= one shared `ItemDay_<name>` key in the original) — answers audit question P1 in game.
- `DynamicIdAllocator` (owner slot << 24 | counter) defined for future runtime entities; not used for sync.

### B. W2 — ownership matrix (`KeyPolicy` in `src/Shared/WorldMirror.cs`; evidence = Cecil scan of all 801 `SPrefs`/`FBPP` call sites)
| Owner | Families (first match wins) | W2 |
|---|---|---|
| Host world, **mirrored** | `ItemDay_<objectName>` (loot respawn day; only writer `Pickupable.SetDayRespawn`; reader `Pickupable.<Start>`), `DailyEvent<0-999>`, `EventDay`, `GeneratedEvents` (`DailyEventManager`), `CurrentHotItem`, `CurrentDayHotItem` (`HotItemManager`) | snapshot + delta |
| Host world, live value | `Inventory.daysInGame` (key `DaysInGame` only written by `SaveStats`) | in every snapshot/delta header; client field + key aligned |
| Host world, deferred | `Story`, `StoryBackup` (W6: `InitiateStory` side effects), `Debt`, `RentTimer` (W7) | not mirrored |
| Player own | `Item_<numeric id>`, `Money`, `BankBalance`, `BankIncrease`, `BatonLife`, `CrowbarLife`, `Item_Discovered_*`, `Item_Value_*`, `TotalHoursPassed` | never touched (P2 via `Player2Sync`) |
| Multiplayer-owned | `Storage_Item_*` (CarBox), `CurrentCar`, `GasTankLeftCar`, `VanBought`, `TrunkItem` (fleet), `GameTime`, `Day`, `Week` (clocks/calendar) | never touched |
| Reserved | `Locker_Item_*` (storage milestone), `Item_<objectName>` (=1 on **every** pick, same prefix as backpack counts → W3) | never touched |
| Instance-local | `CurrentLocation`, `Saved_Pos`, `MadisonPoint`, `HillvillePoint`, `RandomVan`, `NewDay`, `Medkit` | never touched |
| Unknown | everything else | never mirrored (both sides validate every key) |

### C. W2 — protocol and rules (`WorldKeyMirror` plugin, `HostMirror`/`ClientMirror` pure)
- Messages on channel 0 ReliableOrdered: `WorldKeySnapshot` (10), `WorldKeyDelta` (11), `WorldKeyResync` (12, client → host, 14 B). Header: version 1, epoch u32 (random per host process), profile i32 (PlayerPrefs `Profile`), generation u32 (host save load counter), rev u32, days i32. Entry: family u8 + suffix string + i32 (delta: + op set/delete). Limits 8192 entries, 256 KiB, suffix ≤ 120 chars; any non-allowlisted, duplicate or malformed entry rejects the whole message; decoders never throw (fuzz-tested).
- Host: `HostMirror` = live SPrefs memory of the allowlist (unsaved values included). Changes via postfixes on the verified writers (`Pickupable.SetDayRespawn`, `DailyEventManager.SetNextDay/GenerateMonthEvents/SetTodayAsBurglarDay`, `HotItemManager.NewRandomItem`), coalesced into **one delta per frame at most**; a 60 s audit rescan (one pass over `FBPPFileModel.IntData`) catches unhooked writers (logged `MIRROR_AUDIT`). `FBPP._latestData` replaced (only `FBPP.Start` = `InitializePrefs.Awake`, `DeleteAll`, `OverwriteLocalSaveFile`, lazy load — VO) → new generation + full snapshot. Snapshot on connect / resync request. Expired loot markers (`value <= daysInGame`) are pruned on both sides with the same day count (no traffic).
- Client: incremental writes for deltas into its **sandbox** SPrefs memory; full reconcile at every `MainScene` single load (`sceneLoaded`, before the original objects read keys in `Start`), after a snapshot and right after its own game rewrote a daily/hot family (client rollover → host values re-asserted). Rule per key: host has it → host value; else the client's own loot pick (`SetDayRespawn` on the client marks it local, ≤ 4096) is kept; else (seed/old mirror value) deleted. Gap / other history → `WorldKeyResync` (≤ 1 per 2 s); duplicate → ignored; stale snapshot → ignored.
- Save semantics: the host save is never written by the mirror; the client sandbox is never copied to the host (SaveGuard) and is re-seeded at client start → a mirrored but unsaved host change cannot become durable through the client. Host returns to the menu without saving → FBPP reload → new generation → client follows the rolled-back state. Player-2 inventory keeps its own (non-rollback) host record.

### D. Hourly / daily effects (`HourlyEffects` table)
Day count → host live value; daily NPC events + hot item → host-authoritative keys (client values re-asserted); weekday/week/hour → existing M3.1 calendar/region clocks. **Unchanged, W7:** rent timer + rent charge (still runs on both instances, client charges Player 2's money), bank interest (per player, possible double tick), fuel refill charge. Ability cooldowns / total hours = per player.

### E. Status
| Subsystem | Status |
|---|---|
| W1 identity rules, registry, collision/ambiguity handling, gate (pure) | IMPLEMENTED BUT UNVERIFIED (16/16 offline tests) |
| W1 census in Unity (cost, counts, cross-instance/reload stability) | IMPLEMENTED BUT UNVERIFIED — **no in-game census measured yet** |
| W2 ownership policy + codec + host/client logic (pure) | IMPLEMENTED BUT UNVERIFIED (26/26 offline tests incl. 20 000-message fuzz) |
| W2 FBPP access, writer hooks, scene-load reconcile in Unity | IMPLEMENTED BUT UNVERIFIED |
| Live refresh of already-started objects (current NPC daily event, hot-item shop flag, loot already destroyed/spawned in the open scene) | INCOMPLETE by design: values take effect at the next scene load; live object sync = W3/W5/W8 |
| Client loot picks never reach the host (host world unchanged; client keeps its own marker) | DESIGN COMPROMISE (necessary until W3 shared loot) |
| `Item_<objectName>` unique-loot flags not mirrored | DESIGN COMPROMISE (necessary: written on every pick, prefix shared with backpack counts → W3) |
| Rent / bank interest / fuel charge on the client | HIGH-RISK, unchanged (W7) |
| Whether `InitializePrefs` also exists in MainScene (would make every travel a host reload → full snapshot instead of no traffic) | UNKNOWN — visible as `MIRROR_BASE … (poll)` per travel in the host log; correct either way |
| Debug.PerfStats frame statistics | IMPLEMENTED BUT UNVERIFIED |

### F. Performance design and measurements
- Hot paths added: `NetRunner.Update` (one null check when PerfStats is off), `WorldKeyMirror.Update` (a few comparisons + 1 Hz field poll; no allocation, no reflection in steady state; host scan only on writer events and every 60 s), writer postfixes (loot pick / day rollover only), census (scene load only). Network: nothing in steady state; one snapshot per connect/host save load; one small delta per loot pick or day rollover.
- Offline (.NET Framework, not Unity): 100 k identity lookups 3.0 ms, 0 GC; client reconcile plan for 1 530 world keys 0.10 ms; host audit 0.16 ms; key classification 0.03 µs/key; snapshot of 2 000 loot markers 48.5 KB (24 B/key); gen-0 GCs in the steady-state loops: 0.
- In game: `WORLD_CENSUS … time=… heapDelta~… gc0+…`, `MIRROR_APPLY … time=…`, `MIRROR_STATS … frame/scan/apply avg/max us`, and with `Debug.PerfStats = true`: `PERF frames= avgFps= p50/p95/p99 low1% low0.1% max | mod cost | gc | heap | net B/s | focus vsync targetFps res`. **No in-game FPS measured; no v0.8.0 baseline exists** (0.8.0 had no frame statistics) → A/B via `World.IdentityCensus=false` + `World.KeyMirror=false` on 0.9.0 (≈ 0.8.0 behaviour for these features).

### Evidence
- Build 0 errors / 0 warnings. ProtocolTests 19/19, SyncTests 18/18, WorldTests 51/51, VehicleTests 14/14, TravelTests 33/33, HandoffTests 37/37, PassengerTests 19/19, InteractionTests 16/16 (no-UI-text scan passes), CarBoxTests 12/12, Player2Tests 19/19, Player2LifecycleTests 18/18, JointTravelTests 33/33, **WorldIdentityTests 16/16 (new)**, **WorldMirrorTests 26/26 (new)**, RedirectTest pass, launcher 21/21. The fuzz test found that LiteNetLib throws `DecoderFallbackException` on invalid UTF-8 → mirror decoders made exception-safe. Deployed 2026-11-11, plugin hash verified. Backup before deployment: `%LOCALAPPDATA%\TS2MP\backups\pre-0.9.0-20261111-200632` (saves + records).
- Offline tests do not prove Unity scene reconstruction, census stability or FPS.
- Codex read-only review: attempted once, failed (HTTP 401 `workspace routing discovery unauthorized`, Codex read no files); not retried. Claude self-review only (not independent).

## M4.3 Phase B — Joint two-player vehicle travel (driver + passenger) — **PENDING MANUAL QA**, 2026-11-11
Mod **0.8.0, protocol 15** (both instances must run 0.8.0; one install folder serves both instances). Replaces the Phase A refusal "passenger aboard: joint travel comes in the next stage".

### A. Verified original travel path (Cecil IL, read-only, this milestone)
- Menu openers: `MapBorder.OnTriggerEnter` IL_0000–IL_003c calls `PlayerScript.OpenTownSelectionNoDelay()` for any collider tagged `Player` or `PlayerMapTrigger` (unless a drone is active); `OpenTownSelectionNoDelay` with `current_vehicle == null` starts `ShowTownSelection(0)` (IL_0100) → a seated mod passenger's own `Trigger Map` child could open the menu on the passenger's instance.
- `GameManager.SelectTestMap` (Madison) / `SelectHideout`: `timeScale 1`, `TownSelectObj` off, `RandomVan`, `Saved_Pos 0`, `CurrentLocation`, `SaveGame.SaveGameNewSystem(false,-1)`, `StartCoroutine(LoadWait())` — no dependency on the menu being open. `LoadWait` (`<LoadWait>d__331.MoveNext`): `PauseCar` only if `PS.is_in_vehicle`, `PCB` off, `LoadPanel.Play("ShowLoad")`, random tip, `WaitForSecondsRealtime(0.35)`, `timeScale 0`, `LoadMain()` → `LoadYourAsyncScene`.
- Arrival (unchanged, CODEBASE_MAP M4.1A audit): `GameManager.Start` → `InitiateMainCar` → Madison/Hillville `IsStartingCar` seats the driver; Hideout/Auto Shop/Verwood spawn the driver on foot at the garage.

### B. Root cause of the previous restriction
Phase A deliberately refused (`WorldHost.SeatTravelBlock`, plugin `SeatTravelBlock`): the M4.2 travel desk reserves the car for the driver only; the passenger's instance never left its scene, `SetPlayerRegion(None)` → `FleetBook.ReleaseAll` dropped its seat, and the car record moving to the destination made the passenger's car "not presented" → forced exit. Nothing carried the passenger.

### C. Design (host-coordinated logical transaction, `src/Shared/Travel.cs`)
- `JointTrip` registry entry `jointTrip` (Session, arg 0, 18 B, host-committed only): trip id (host counter per registry epoch), car, driver, passenger, origin, destination, phase, progress bits. Phases `Authorized → Travelling → Arrived → Committed`; terminal `Cancelled` (before the passenger departed) / `Failed` (after). Terminal phases never reopen; ids only grow.
- Decision: the driver's normal travel click (client proposal `travel` / host in place). `WorldHost.TravelCheck`: a passenger never chooses a destination; a driver with a **confirmed** passenger travels jointly only when the TravelDesk would `Carry` that car (`TravelDesk.WouldCarry` mirrors `Decide`), the passenger is in the car's region and neither has the CarBox open; otherwise `Busy`, nothing committed, the original menu stays open (no message). The trip entry is committed **before** the car record moves (a split delivery never shows a moved car without its trip). The driver's own path is the unchanged M4.2 `Carry` (grant, resume, `IsStartingCar`, lease claim).
- Passenger participation: the host marks `DriverLeft` when the driver's region becomes None/destination → `Travelling`; only then does the passenger's instance run **its own original `GameManager.Select<Dest>()`** (once per trip id, via the patched method and the existing one-shot continuation guard) → original save, loading screen and MainScene reload. A driver travel cancelled before departure therefore never moves the passenger.
- Seat retention: `FleetBook.ReleaseAll(slot, outbox, keepPassengerOf)` keeps the trip car's passenger seat while that passenger loads (region None); at the destination the car region already matches. Every terminal path except a seated commit releases the seat (`JointTravel.End`).
- Arrival readiness (`JointRules.ReadyToSeat`, independent per participant, no fixed delays): destination scene, car record at the destination, not reserved, holder = driver = trip driver (driver arrived, seated by the original `IsStartingCar`, lease claimed), passenger seat still this player, local original car object observed with its seat anchor, and a driver snapshot received after this instance arrived. Then the established `EnterSeat` path runs (seat anchor, first-person seat camera, `RideFrame` switches to the driver's current camera mode from the record, confirm `vehicleRide` op 2 → host `Unchanged` → `PassengerSeated` → `Committed`).
- Host failure handling: passenger disconnect → `Failed`/`Cancelled`, seat released, driver continues alone; driver disconnect → TravelDesk rollback (car back in the origin if not yet committed, no driver, holder by the normal rule — nobody is promoted to driver) → trip ends; reservation rollback/cancel → trip ends (bound to the driver's request id); wrong region of either → `Failed`; passenger quits before the driver left → `Cancelled`; timeouts `TripTimeout` 150 s, `ArrivedTimeout` 30 s. Passenger side (`JointRules.Passenger`): `Hold` / `Depart` / `Wait` / `Seat` / `Recover`; local timeouts 40 s after arrival, 20 s if the scene never changed; disconnect → forward recovery on foot (checked placement near the car, `TryPlace` Join context).
- Freeze during the trip: passenger exit input ignored while held, CarBox `Open` refused for both participants (host), no new travel/second trip (`Busy`), car `Reserved` refuses seat requests and handoffs, new narrow `PlayerScript.OpenTownSelection*` prefix blocks the menu on a seated passenger's instance (the original companion seat never travels by itself).
- Inventory/save: unchanged paths. The passenger's `Select` runs `SaveGameNewSystem` (client: sandbox; host passenger: its own save, as when it travels alone) → existing Player-2 exit capture + restore in the next scene; the trip never writes `p2inv`/CarBox records; no extra saves or snapshots.
- Latent fix: the host's own travel decision now uses the WorldSync clock (`_world.Clock`), the clock `WorldHost.Tick` expires reservations/trips with (it used VehicleSync's separate stopwatch).

### D. Status
| Subsystem | Status |
|---|---|
| Host trip state machine, validation, seat retention, recovery (`JointTravel`, `WorldHost`) | IMPLEMENTED BUT UNVERIFIED (offline tests pass) |
| Passenger departure through its own original `Select<Dest>` | IMPLEMENTED BUT UNVERIFIED (IL shows no menu dependency; not run in Unity) |
| Passenger re-seat at the destination (both cars, both roles) | IMPLEMENTED BUT UNVERIFIED |
| Menu guard for a seated passenger | IMPLEMENTED BUT UNVERIFIED (whether `MapBorder` fires for the passenger's `Trigger Map` is unknown; the guard is harmless either way) |
| Arrival at Hideout / Auto Shop / Verwood: both on foot | DESIGN COMPROMISE (necessary): the original arrival puts the driver on foot there; the passenger follows the same rule |
| Passenger sees its frozen on-foot spawn until the car is live (≤ the driver's remaining load time) | DESIGN COMPROMISE (necessary): the original scene load always creates an on-foot player; it is frozen (no movement/interaction) and shown to the other player as seated |
| Refused joint travel (occupied destination, special destination, storage open, seat still entering) | the click does nothing, like other refused travel (no mod text) — HIGH-RISK for confusion, logged |
| Driver avatar disappears on the passenger's screen during the ≤ 1 s hold (car record already names the destination) | known cosmetic effect |

### Evidence
- Build 0 errors / 0 warnings. ProtocolTests 19/19, SyncTests 18/18, WorldTests 51/51, VehicleTests 14/14, TravelTests 33/33, HandoffTests 37/37, PassengerTests 19/19 (case 15 rewritten to the Phase B rule), InteractionTests 16/16 (no-UI-text source scan passes), CarBoxTests 12/12, Player2Tests 19/19, Player2LifecycleTests 18/18, **JointTravelTests 33/33 (new)**, RedirectTest pass, launcher 21/21. Deployed 2026-11-11 (plugin hash verified in `BepInEx\plugins\TS2MP`). Offline tests do not prove Unity scene transitions.
- Cost (offline, .NET Framework, not Unity): per-frame passenger decision ≈ 5.6 ns, 0 GC; `JointFrame` returns after one field check when this player is not the passenger of an active trip. Network: 6 `jointTrip` entries × 18 B = 108 B per trip; no change to driving traffic or snapshot size. No scene searches and no per-frame reflection (the Select `MethodInfo` is resolved once at hook install). **No in-game FPS measured.**
- Diagnostics: host `TRAVEL JOINT …` phase lines with durations; passenger `JOINT …` lines (hold, departure, load time, readiness time, re-seat, recovery); `VEHICLE_STATS … joint holds/departures/departFailed/seated/onFoot/recovered/menuBlocked loadMax readyMax` and host `trips started/committed/cancelled/failed/refused lastTrip`.
- Codex read-only review: attempted once, failed (HTTP 401 `token_revoked`); not retried. Claude self-review found and fixed: (1) trip entry committed after the car record (a split delivery could force the passenger out) → trip first; (2) a superseded older reservation could end a new trip → trip bound to the driver's request id; (3) the menu guard also blocked on-foot players with a seat request in flight → seated passengers only. Not an independent review.

## M4.3.3 hotfix — Player-2 inventory restoration, reliable host persistence, CarBox recovery — **PENDING MANUAL QA**, 2026-11-11
Mod **0.7.1, protocol 14** (both instances must run 0.7.1). Trigger: 0.7.0 **FAILED manual QA** (logs `LogOutput.log` host / `LogOutput.log.1` client, plugin logs `20261111-052947_host_e459b88f` / `…052954_client_59752907`). No new features; Phase B not started; the M4.3.3 sleep presentation is unchanged and still **unverified**.

### A. Root cause of `restored False` (verified)
- Host: created the record (`P2INV new Player-2 inventory for profile 0`), committed it to the registry; the client received the snapshot and every delta (`WORLD_STATS … entries=10 … gaps=0`), so transport, registration, identity and ordering were fine.
- `P2Inventory.TryRead` required `AvailableBytes >= 31`, but the v1 encoding of a record with an **empty backpack** is exactly 27 bytes (1 version + 6×4 fields + 2 count). Every new Player 2 (empty backpack by design) was rejected by `TryParse` → `Player2Sync.TryRecord` returned false every frame → `Restore` never ran → silent (no log). The offline tests only round-tripped records with items.
- Same defect on the host: after a host restart its own `p2inv-<profile>.dat` would have been "unusable" → Player 2 reset to a new game at every host start.
### B. Why the host received zero reports
Reports were gated on `_restored` (client) — never true, so `ReportIfChanged` never sent anything. A report with an empty backpack would also have been refused by the host (`Invalid`, same parser).
### C. Why the flashlight disappeared (verified IL + code)
1. The client was never restored, so it played on the sandbox copy of Player 1's save; the purchase was never reported → the host record stayed `money 200 items 0`.
2. Original semantics: `Shop_Manager.Buy_Item` only changes fields (`ItemID.item_amount`, `PlayerScript.moneyAm`; no SPrefs, no disk); `GameManager.LoadMenu` IL_0011 calls `SaveGame.LoseGame` (empty body) and loads `MainMenuNew` — nothing is saved. In single-player a purchase without a later save/travel is lost on "main menu"; the rejoin re-read the sandbox prefs (without the flashlight).
3. Latent second defect (would have hit even with the parser fixed): 0.7.0 restored **once per process**. After a menu return the scene re-reads the older prefs; the client would then have reported that older state back and the host would have accepted it → rollback. A report was also fire-and-forget (only in `Dispose`), and nothing ran on a menu exit.
### D. Persistence behaviour chosen (user decision: the host saves the session)
- Host world save: unchanged original checkpoints (FBPP writes by the host's own save/travel actions); never forced by Player-2 activity.
- Player 2's record: host-owned file `p2inv-<profile>.dat`. A client report is now **written durably (atomic replace) before the host acknowledges it** (failed write → record undone, `Busy`). An acknowledgment therefore means "persisted on the host"; Player 2 never needs its own save action.
- Deliberate difference to single-player: Player 2's legitimate changes persist without a checkpoint (the user requires that Player 2 never saves). Player 1 keeps the original checkpoint semantics.
### E. Synchronization lifecycle (`src/Shared/Player2Client.cs`, plugin `Player2Sync`)
- States logged on transition: `Offline → WaitingRecord → WaitingLocal → Acknowledging → Ready` (`Failed` = visible error `P2INV_FAIL`). CarBox and reports only in `Ready`.
- **Restore in every scene** (new GameManager: first join, travel, main menu → continue, reconnect), then an acknowledgment report; the host logs `P2INV client synchronized`.
- Records carry an **id** (= host save history id) and a revision; a report names the record it is based on. The host accepts only a report based on exactly its current record (same id, revision, transfer id); equal content = `Unchanged`; anything older = `Stale` (never overwrites). One report in flight at a time.
- **Exit synchronization:** Harmony prefix on `SaveGame.LoseGame` (main menu, quit button, application quit — verified callers `GameManager.LoadMenu` IL_0011, `Inventory.QuitGame` IL_001f, `SaveGame.OnApplicationQuit` IL_000b) and `SaveGame.SaveGameNewSystem(bool,float)` (travel, quicksave): the live Player-2 state is captured while the scene exists, sent, and kept as **pending** (memory + `%LOCALAPPDATA%\TS2MP\p2pending-client.dat`, atomic) until committed. Before the next scene is restored, a pending state is committed first — only if the host record is still the one it is based on (or the one its in-flight predecessor produces); otherwise the newer host state wins and the pending is discarded (`superseded`, logged). The main thread never waits.
- Recovery: missing record → at most 3 resync requests (8 s apart) per connection; unanswered report → retry after 5 s; `Busy` → retry after 2 s; at most 5 attempts, then `Failed` until the next scene/reconnect. No infinite loop.
### F. CarBox
Guard kept (`Restored` = state `Ready`). Refusal log rate-limited (one line per 10 s with a counter). A transfer first sends the newest Player-2 state on the same ordered channel and waits if a report is still out; `Rebase()` removed (the client's comparison base is now always the host record from the registry, so an unreported change can no longer be hidden by a transfer).
### G. Save/profile isolation
Unchanged: client sandbox redirect (SaveGuard), host-only p2inv files per profile, history id / watermark checks, journal replay. New client file `p2pending-client.dat` lives in the mod data dir, never in a game save; it is applied only to a record with the same id (a host new game discards it).
### Status
| Subsystem | Status |
|---|---|
| Empty-record codec, v2 record id, report base revision | IMPLEMENTED BUT UNVERIFIED (offline tests pass) |
| Restore per scene + acknowledgment, state machine, bounded recovery | IMPLEMENTED BUT UNVERIFIED |
| Durable host write before report acknowledgment | IMPLEMENTED BUT UNVERIFIED |
| Exit synchronization (LoseGame / SaveGameNewSystem) + pending file | IMPLEMENTED BUT UNVERIFIED |
| CarBox access/transfers for Player 2 | IMPLEMENTED BUT UNVERIFIED (blocked in 0.7.0 by A) |
| Sleep presentation (M4.3.3) | unchanged, IMPLEMENTED BUT UNVERIFIED |
| Actions before the first restore of a scene (normally < 1 frame after `loadedMap`) | DESIGN COMPROMISE (necessary): overwritten by the restore — never duplicated, possibly lost |
| Client crash (not a normal exit) | changes of the last ≤ 2 s before the periodic report can be lost, never duplicated |
### Evidence
- Build 0 errors / 0 warnings. ProtocolTests 19/19, SyncTests 18/18, WorldTests 51/51, VehicleTests 14/14, TravelTests 33/33, HandoffTests 37/37, PassengerTests 19/19, InteractionTests 16/16, CarBoxTests 12/12, Player2Tests 19/19, **Player2LifecycleTests 18/18 (new: real message sequencing through WorldHost + client registry + state machine + simulated original game)**, RedirectTest pass, launcher 21/21. Mutation check: restoring the old 31-byte minimum makes test 01 fail. Deployed 2026-11-11. Offline tests do not prove Unity scene timing.
- Cost: one purchase = report + record delta + result = 3 reliable messages, 133 B; no traffic while unchanged; `P2ClientSync.Tick` 0.003 µs/frame offline, 0 GC; registry record parsed once per registry revision (cached); capture only every 2 s / at exits (max time in `P2INV_STATS captureMax`); host = one synchronous p2inv write per committed report (`syncWrites … max …ms`); client file write only at exits with unconfirmed state (`pendingWrites … max`). **No in-game FPS measured.**

## M4.3.3 — Durable Player-2 inventory, client CarBox transfers, Blackbay/locker guards, co-op native sleep presentation — **0.7.0 FAILED MANUAL QA 2026-11-11 (Player 2 never restored, purchases lost) → corrected in the hotfix above**, 2026-11-11
Mod **0.7.0, protocol 13** (both instances must run 0.7.0). 0.6.3 confirmed by the user (vehicles, passengers, prompt, shared CarBox view/lock). Phase B (joint travel) not started.

### A. Verified ownership (Cecil IL, read-only)
- Player-owned save data: SPrefs `Item_<id>` (backpack, `ItemID.item_amount`, read in `ItemID.Start`, written by `Save_Item_Amount` for `PlayerScript.item_IDs` in `SaveGame.SaveGameNewSystem`), `Money` (`moneyAm`, `SaveGame.LoadGame`), `BankBalance` (SPrefs only: Darkbank deposit/withdraw, daily interest in `DayNightTime.Update`), tool wear `BatonLife` / `CrowbarLife`. Items have no other metadata.
- World-owned: `Storage_Item_<id>` (shared CarBox), `Locker_Item_<id>` (hideout locker; dropped items are moved there by `GameManager.TryToMoveDroppedItemsToStorage` → `ItemID.MoveToStorageOnDrop`), `Debt` (story debt, new game 500000), rent timer, missions, world objects.
- Disk writes: `FBPP.Save` (via `SPrefs.Save`, `GameManager.SaveAll`, `InitializePrefs.RestoreSaveData`, `SaveGameNewSystem`, credits) and `FBPP.SaveToMainProfile`.
- Before 0.7.0 the client's Player 2 started every session as a copy of Player 1 (`SaveGuard.SeedSandbox` overwrites the sandbox) → items/money of Player 1 duplicated, Player 2's own progress lost at every restart.
- Blackbay (`BlackBay_Object.SellIt`) pays first, then removes each required item from backpack → locker → car storage (`ItemID.Remove_Item_Blackbay`): on the client the local car-storage/locker copies could be sold (bypass of the shared CarBox).
- About 40 game methods write `moneyAm` (shops, Blackbay, missions, payphone, contracts, Darkbank, car upgrades, renovations, rent in `SaveGame.Update`, …).

### B. Architecture (chosen) and rejected alternatives
- **Player 2 = a host-owned record per host save profile** (`%LOCALAPPDATA%\TS2MP\p2inv-<profile>.dat`, atomic temp+replace+`.bak`, FNV checksum): backpack counts, Money, BankBalance, BatonLife, CrowbarLife, `AppliedTxn`. Registry `p2inv` delivers it to the client. The client keeps playing with the original game code; after its save is loaded it **restores** the record into its sandbox (SPrefs + live `ItemID`/`PlayerScript` fields, once per process) and **reports** its Player-2 state when it changed (2 s check + before every transfer). The host refuses any report whose `AppliedTxn` differs from the record (a report can never overwrite a transfer).
- **CarBox transfers of Player 2 are host transactions** (`storageTxn`, inside the client's own lease session, next transfer id only): the host validates against its real counters (stock, original car capacity), applies record + journal + host storage, writes the p2inv file **synchronously before the acknowledgment** (a failed write undoes everything). The client moves nothing locally before the acknowledgment; then the original `Inventory.MoveItemToStorage` runs (same item still selected → original move, UI refresh, sound) or the original unit move `ItemID.Move_To_Storage(0)` / `Move_Out_Of_Storage(0)`.
- **Crash consistency across the two host files:** the host save carries a watermark `TS2MP_StorageTxn` (last Player-2 transfer contained in its `Storage_Item_` counts; written in memory together with the counts, so the original FBPP write stores both atomically). After any load the journal entries **above** the loaded watermark are replayed; after an FBPP write the entries up to it are dropped. A save history id `TS2MP_P2History` (written into the host save, confirmed after the first FBPP write) plus the watermark detect another history (new game / free mode in the slot, older backup) → the old record is quarantined, Player 2 starts fresh. (Two extra SPrefs keys in the host save; the save format itself is unchanged.)
- Rejected: the client persisting its own inventory (no atomic transfer across two processes; the host could not verify anything); hooking every mutation path (≈ 40 money writers + many item paths – any miss = loss/duplicate); synchronizing the whole save (most of it is world state).
- **Initial state** (first join for a profile, or other history): original new-game player state — empty backpack (the game's own `debug_setToOne` items still appear), tool wear 100, money 500 (`MainMenu.StartNewGame`) / 200 (`StartFreeMode`). Never a copy of Player 1. Existing temporary client sandboxes are **not** merged (they were copies of Player 1).

### C/D. Supported Player-2 operations
| Operation | Path | Status |
|---|---|---|
| Pickup, use/consume, drop (out of the backpack), shop purchase, shop/Blackbay sale, Darkbank deposit/withdraw, tool wear | original game code on the client → report (2 s / before a transfer / at shutdown) → host record | IMPLEMENTED BUT UNVERIFIED |
| CarBox deposit / withdrawal | host transaction (above) | IMPLEMENTED BUT UNVERIFIED |
| Blackbay sale | allowed only from Player 2's own backpack (client); refused while the CarBox is open on the client; host sales that would take car-storage items while Player 2 uses the CarBox are refused | IMPLEMENTED BUT UNVERIFIED |
| Hideout locker (type 1) | host world storage, not present in the client (client copy cleared, client locker moves refused) | **INCOMPLETE** — shared locker = future milestone |
| Dropped items moved to the locker by the game (`TryToMoveDroppedItemsToStorage`) on the client | land in the client's local locker copy → gone at the next start | **INCOMPLETE** (world-object / shared locker dependency) |
| World loot authority | the same world object exists in both instances' worlds (pre-existing) | dependency: world-object authority milestone |
| Economy paths acting on Player 2's money in the client's world (rent in `SaveGame.Update`, car upgrades, renovations, Shadowhawk purchase, mission/contract rewards) | run on the client's world copy and now persist in Player 2's money | **HIGH-RISK / dependency**: shared economy milestone (e.g. rent may be charged to both players) |

### E/F. CarBox (kept from 0.6.3, extended)
Exclusive host lease unchanged (sessions, stale/duplicate rejection, release on close/disconnect/region change/expiry). A client transfer counts as a lease renewal (a working session is never revoked). Client opens only after its Player-2 inventory was restored. The host's contents written into the client for a session are cleared again when the session ends.

### H. Duplication/loss guarantees (and limits)
- Retransmission / duplicate transfer → answered `Unchanged`, never applied twice; out-of-order id → refused. Lost acknowledgment → the host record (`AppliedTxn`) decides after reconnect (committed → applied locally; not committed → dropped).
- Host crash after a transfer's p2inv write, before the game save → replay restores the storage; record already has the item → conserved. Host crash before the write → no acknowledgment, nothing changed anywhere (client resyncs if needed).
- Client crash after an acknowledgment → the next restore brings the committed state. Client changes not yet reported (≤ 2 s, or offline play without the host) are lost like unsaved single-player progress, never duplicated.

### I/J. Sleep — root cause and implementation
- **Root cause (logs + code):** M3.1.2 never showed the original sleep presentation on the non-sleeping player; it only sped up the day cycle (`GameTime.cycleLengthInMinutes`). That substitute refused unless the day length was exactly the nominal 28 min and the time mode 1/2 — it ran in Madison (ids 26/28) and refused in Hillville (ids 54/56: "time-lapse unavailable: catch-up after completion"). Hosts that sleep themselves were never shown on the client at all.
- **Fix (`src/Plugin/SleepPresenter.cs`, `WorldSync` "co-op sleep presentation event"):** the host commits `sleepShow` per region (event id, sleeper, target hour, active) for its own sleep and for the client's accepted sleep. Every other player in that region runs the **original PassTime presentation** (`Begin` with the sleep camera at the camera the player was looking through, `SetSleepValue` = target, `PassStart`; `PassTime.Update` runs the original fast-forward and filters to the target; early end → original `StopIt`; restore = `QuitIt`'s steps without its bed/car-driver dereference). Host observer: its PassTime fast-forward is the region clock (watched, no second advance; stops at the sleeper's end when the sleeper aborted). Client observer: follower paused while presenting, `DayNightTime` hourly tick suppressed (prefix), clock re-adopted afterwards. Driver observer: EVP input disabled during the presentation (no driving under the sleep camera), seats/camera mode untouched; passenger: interaction stays off, camera switches deferred; on foot: movement frozen. Not possible (paused/UI, own sleep, moving car it drives, survival rule) → logged, previous behaviour kept (day-speed time-lapse / catch-up). `SleepHooks.Observer` keeps the presentation from being treated as a local sleep (no extra sleep proposal).

### L/M. Evidence
- Build 0 errors / 0 warnings. ProtocolTests 19/19, SyncTests 18/18, WorldTests 51/51, VehicleTests 14/14, TravelTests 33/33, HandoffTests 37/37, PassengerTests 19/19, InteractionTests 16/16, CarBoxTests 12/12, **Player2Tests 19/19 (new)**, RedirectTest pass, launcher 21/21. Deployed 2026-11-11. Offline only — no Unity UI, FBPP, PassTime or physics.
- Offline cost: transfer decision 0.12 µs (one record clone), p2inv parse ~20 µs (1000-entry journal, worst case). Runtime: client dirty check every 2 s (one pass over `item_IDs`, one small allocation), report ≤ 931 B only on change; transfer = 13 B proposal + ≤ 931 B record delta; host transfer = one synchronous p2inv write (measured in `P2INV_STATS syncWrites … max …ms`), reports written in the background (≤ 1/s). Sleep: one 7 B event per sleep start/end, no per-frame traffic. **No in-game FPS measured.**
- Codex review: **not performed** (the token refresh was revoked at the last attempt; not retried per instructions).

## M4.3.2b — Native passenger entry prompt, shared CarBox lease with host-authoritative contents — **verified by the user 2026-11-11 (prompt, lock, contents); client moves completed in M4.3.3**, 2026-11-11
Mod **0.6.3, protocol 12** (both instances must run 0.6.3). 0.6.2 confirmed by the user: reliable E entry, E exit, Ranger left-rear exit, no front-door animation, driving/handoff/occupancy, doors.

### A. Missing entry prompt — root cause (verified)
0.6.2 client log: every proximity entry `ray None`. When the original interaction ray hits nothing, `PlayerScript.Update` IL_7f5a fades the whole prompt canvas `alphaInteractPrompts` to 0, so the `CarEnterInfo` object the mod activated was invisible (it only showed when the ray happened to hit some non-interactive collider).
**Fix:** while passenger entry is valid, LateUpdate keeps `alphaInteractPrompts` at 1 and switches off the original target prompts that only the ray-hit branch resets (IL_479b–IL_7f5a: `universalInteractPrompt`, `UsePC`, `InteractInfo`, `DoorOpenInfo`, lockpick/keyfob/weld/… prompts — no original target is focused, otherwise the passenger hint is false), and shows the original `CarEnterInfo` object (the game's own text and binding display, no new UI). The prompt = `FootAction.RequestPassenger` of the same probe the E press uses (prompt and action cannot disagree), re-evaluated every frame while shown (10 Hz otherwise), 0.1 m hysteresis used by both prompt and E, cleared whenever the foot probe does not run (seated, request pending, scene load, travel, other region, disconnect). Original door/tailgate/CarBox/medkit targets keep priority (their own prompts).

### C. CarBox data model (verified IL)
`CarBox` (tag `CarBox`, `storage_type` 0) → `PlayerScript.OpenStorage(0)` → `Inventory.OpenStorage` (pause, `isStorage`) → UI built by `Inventory.LoadInventory` → `ItemID.Load_Item` from the in-memory counters of `PlayerScript.item_IDs2`. Storage = per item TYPE counter `ItemID.item_amount_storage` (global per save, both cars; locker = `item_amount_locker`, type 1). **No per-item metadata/condition exists.** A move = `Inventory.MoveItemToStorage` (checks car capacity `max_storage_capacity`, backpack `maxWeight + 5`, `max_amount`, story items) → `ItemID.Move_To_Storage(0)` / `Move_Out_Of_Storage(0)` = exactly ±1 unit of one type on `item_amount` and `item_amount_storage` + weights; the only other storage writer is `ItemID.Remove_Item_Blackbay` (Blackbay sale) and `ItemID.Start` (load from SPrefs `Storage_Item_<id>`). Persistence: `ItemID.Save_Item_Amount` in the original save lifecycle (`SaveGameNewSystem`).

### Blocker for client item moves (hard limitation, evidence)
The client's save is a sandbox that `SaveGuard.SeedSandbox` overwrites from the host's real save at **every client start** (`File.Copy(..., true)`). The client's backpack (`item_amount`) therefore has no durable owner: it starts each session as a copy of the HOST's backpack and every client change is discarded at the next start. Consequences for a client transfer, whatever the network protocol: **client withdrawal** = the item leaves the host's real storage (persistent) and lands in a backpack that is wiped at the next session → item lost; **client insert** = adds a copy of a host-owned item (the client's backpack items are copies of the host's) to the real storage → item duplicated. A correct client transfer needs a durable, host-owned Player-2 inventory (all client inventory changes — pickups, sales, drops, purchases — recorded by the host and restored at client start), which is a separate milestone (shared inventory/economy). Per the milestone rule, client moves are therefore **blocked** (no item can be duplicated or lost); this gate is not complete.

### Changes
- **Host-owned exclusive lease** (`src/Shared/CarBox.cs` `CarBoxLease`, `WorldHost.CarBoxRequest`, keys `carbox` / `carboxItems` / proposal `carboxReq`): owner none/P1/P2, session id per grant, generation by session id; open → Accepted / Busy (other owner) / Unchanged (own); close/renew must name the current session (older or duplicated packets → Stale, never end a newer session); release on client disconnect and on any region change (both players); a client owner renews every 5 s and expires after 20 s of silence (crash without disconnect); the host owner is released by its own UI watchdog, never by time. One lease for the single global storage (Ranger and Shadowhawk). Client open needs a player car in its region.
- **Host-authoritative contents:** a client grant commits the host's real counters (`carboxItems`, ≤ 160 types, 6 B each) **before** the lease; the client writes them into its own `item_amount_storage` and only then opens the original UI (continuation of the hooked `PlayerScript.OpenStorage(0)`), so both players see the same, real storage in the original interface. Missing/oversized/ambiguous contents → no lease, nothing opens.
- **Plugin `CarBoxSync`** (Harmony prefix `PlayerScript.OpenStorage(int)` type 0 only, prefix/postfix `Inventory.MoveItemToStorage`): every car-storage opening — original CarBox branch on foot, driver, or the passenger-seat bridge — needs the lease while both players are connected; a refused/pending open does nothing (no text). Watchdog per frame only while a session is held (`isStorage` read): closing by any path releases it. Host moves only inside its current lease session (re-checked against the host lease); **client moves blocked** (logged, rate-limited). Locker (type 1) untouched. Solo host: original behaviour.
- **Access from every role:** the CarBox collider stays enabled on observed cars (the car is physically there; van door / heavy cargo stay blocked; hideout travel proxies keep the CarBox off), so the client reaches it on foot at the host-driven car and vice versa; the passenger-seat bridge is allowed for both roles (`SeatStorageAllowed(isHost, sharedLease)`).

### Status
| Item | Status |
|---|---|
| Native entry prompt | IMPLEMENTED BUT UNVERIFIED |
| Exclusive host lease (open/close/stale/disconnect/region/expiry) | IMPLEMENTED BUT UNVERIFIED (offline tested) |
| Same contents shown on both instances, original UI | IMPLEMENTED BUT UNVERIFIED |
| Storage reachable: host/client × driver/passenger/on foot | IMPLEMENTED BUT UNVERIFIED |
| Host item insert/withdraw (real storage + real backpack, original code) | VERIFIED original behaviour, now lease-gated, UNVERIFIED in MP |
| **Client item insert/withdraw** | **BLOCKED** — needs durable host-owned Player-2 inventory (separate milestone) |
| Blackbay sale of storage items on the client (`Remove_Item_Blackbay`) | HIGH-RISK pre-existing: client economy is sandbox-only; not changed |
| Codex review | NOT DONE: Codex CLI reported "logged in" but token refresh was revoked (401); not retried |

### Evidence
- Build 0 errors / 0 warnings. ProtocolTests 19/19, SyncTests 18/18, WorldTests 51/51, VehicleTests 14/14, TravelTests 33/33, HandoffTests 37/37, PassengerTests 19/19, InteractionTests 16/16 (new: prompt/action consistency + hysteresis), **CarBoxTests 12/12 (new)**, RedirectTest pass, launcher 21/21. Deployed 2026-11-11. Offline only.
- Cost: lease decisions are event-driven (per open/close/renew), no polling of inventories; client renew 1 × 10 B proposal per 5 s only while its UI is open; contents snapshot once per client open (6 + 6·n B, typically < 200 B); per frame only one bool read while a session is held. Prompt: per-frame probe (1 raycast + 1 multi-hit line) only while the prompt is shown, else 10 Hz near a driven car. No in-game FPS measured; `CARBOX_STATS` (every 30 s when used) and `VEHICLE_STATS … entryPromptShown` added.

## M4.3.2a — Passenger UX: no mod text in game, reliable E entry, exit beside the seat, seated interaction lock — **verified by the user 2026-11-11 (entry, exit side, no door animation); prompt fixed in M4.3.2b**, 2026-11-11
Mod **0.6.2, protocol 11** (wire format unchanged from 0.6.1; both instances must still run the same mod version). Next mandatory gates: **M4.3.2b shared CarBox**, then **M4.3 Phase B joint travel** (PROJECT_PLAN "M4.3.2 gates").

### User QA of 0.6.1 + log review (`LogOutput.log` host, `LogOutput.log.1` client, plugin logs `20261111-032552_host` / `…032601_client`)
- Confirmed by the user: slow car-door sync, repeated entry/exit, driving together, handoff, cameras, collision, wheels. Rejected: entry needs particular angles, exit through the front-right door, medkit usable from the seat, client cannot use the CarBox, on-screen mod messages.
- Host: 7 seat requests accepted/entered, 7 exits, 6 proximity entries (`ray None` ×4, `ray CarBody` ×2), 1 storage opened from the seat. Client log: `TRAVEL … refused locally: passenger aboard` = the Phase A travel guard (expected; joint travel is the Phase B gate, not a regression).
- **Entry root cause 1 (verified in the logs):** every successful entry logged `feet -0.56…-0.60 m` against the limit -0.6 m: the height was measured from the bottom of the car's collider box, which sits ~0.58 m above the ground (ground clearance) → slightly lower ground or a kerb failed. **Root cause 2 (code):** 0.6.1 additionally required the camera ray to hit the car body or the camera to face the car, and treated any other hit (ground, a wall behind the player) as an obstacle. **Root cause 3:** the car box was the world AABB of each collider converted to car space, which grows with the car's yaw (up to ~1 m at 45°).
- **Medkit root cause (verified IL):** `PlayerScript.DisableInventory` (closing the inventory, storage or pause UI) calls `InteractDelayed` → its coroutine sets `canInteract = true` while the passenger still sits in the car → the original E branch (medkit, doors via the slow-door path, pickups) worked from the seat after any UI had been opened, on whichever instance did that (the host log only counted refusals of the mod's own seat bridge, which is why it looked correct there).
- **Performance:** host `VEHICLE_STATS update avg` rose from ~60 to 150–190 µs while the host rode as passenger (client ~50 µs): the 0.6.1 seat/foot probes cast rays every frame.

### Changes
- **No mod text in game (permanent rule, AGENTS.md rule 4 / CLAUDE.md):** all 25 `ShowText("Multiplayer: …")` calls removed → `Quiet()` writes `FEEDBACK (log only …)` to the BepInEx log (de-duplicated 2 s); the free-text spawner accessor is gone; the phone block while seated uses the game's own `cant_fast_travel` warning; the OnGUI status lines and the name tag above the other player are drawn only with the new config `Debug.ShowOverlay` (default **off**). Enforced by a source-scan test.
- **Entry** (`PassengerInteraction.OnFoot`, `VehicleSync.FootFrame/ClearLineToCar`): the camera ray decides only whether an ORIGINAL interaction owns the press (door, tailgate, CarBox, medkit, SitCar, any original tag → the game handles it); otherwise E next to a car the other player drives requests the seat when the feet are ≤ 1.2 m from the car's exact collider box, between -0.5 and +0.6 m of the car's own ground level (lowest wheel contact from its WheelColliders), and a straight line from the eyes to the nearest point of the car hits nothing but the car (walls/fences/objects block; triggers ignored). No aiming, no facing test, no trigger volume, no global range change. Car must be stopped and the seat free (host reservation unchanged).
- **No forced door animation:** a proximity entry opens no door (the original game has no human rear-passenger entry animation; the companion simply takes `associateSitPos`); the original seat lerp is the transition. Entry through a door the player opened (SitCar trigger) still closes that door after 0.25 s like `L_/R_Door_Close_Delay`.
- **Exit** (`PassengerInteraction.ExitSpots`, `VehicleSync.TryExitRide/FindExitSpot`): beside the passenger seat at the seat's z, 0.45 m outside the car's collider box, from the car's current transform: Ranger rear bench (x ≈ 0) → driver side (sign of `car_door_L`), i.e. left, behind the driver door; Shadowhawk front passenger seat (x = +0.44) → right side. Mirrored side at the same z only if blocked; ground required at the car's ground level ±0.5/0.6 m; free 0.35 m capsule (walls, car body, other cars, traffic). Car moving or no free spot → stays seated (log only). **No door is opened or closed by the exit**; doors set by the other player are untouched. Camera clip `GetOutCar`, controls/collision back as before.
- **Seated interaction lock:** `canInteract` is kept off for the whole ride (LateUpdate, after coroutines), so no original interaction runs from the passenger seat on either instance; E is resolved only by the seat logic: storage box (host only until M4.3.2b) → original `OpenStorage`; medkit → nothing; anything else → exit. UI open/just closed (0.35 s) → nothing.
- **Probe cost:** foot/seat probes at 10 Hz for the prompt/highlight, fresh evaluation on the frame E goes down; `VEHICLE_STATS` now logs `seat+foot avg`, `exitBlocked`, `canInteractKept`, `logOnlyFeedback`.

### Status
| Item | Status |
|---|---|
| Slow car-door sync | VERIFIED by the user (0.6.1) |
| No mod text in game | IMPLEMENTED BUT UNVERIFIED |
| Entry from any accessible side | IMPLEMENTED BUT UNVERIFIED |
| Exit beside the seat, no door animation | IMPLEMENTED BUT UNVERIFIED |
| Medkit / original interactions from the seat blocked (both instances) | IMPLEMENTED BUT UNVERIFIED |
| Own body in third person | IMPLEMENTED BUT UNVERIFIED (not yet checked by the user; lifecycle reviewed: shown only Seated + third person, hidden on every exit path, destroyed at shutdown) |
| Client CarBox / shared storage | **INCOMPLETE** — gate M4.3.2b (client presses E on the box: nothing happens) |
| Joint travel | **INCOMPLETE** — gate Phase B (travel with a passenger aboard is refused silently) |
| Remote engine audio, fleet persistence weaknesses | tracked follow-ups |

### Evidence
- Build 0 errors / 0 warnings; ProtocolTests 19/19, SyncTests 18/18, WorldTests 51/51, VehicleTests 14/14, TravelTests 33/33, HandoffTests 37/37, PassengerTests 19/19, **InteractionTests 15/15** (entry from every ray outcome with a clear line, ground-relative height window incl. the 0.6.1 failure values, roof/floors/walls rejected, exit spots Ranger/Shadowhawk, source scan for UI text), RedirectTest pass, launcher 21/21. Deployed 2026-11-11. Offline only — no Unity physics/rendering.
- Performance: offline decision cost unchanged (0.021 µs/frame, 0 GC). In-game cost not measured yet; compare `seat+foot avg` / `update avg` with the 0.6.1 host values (150–190 µs). No FPS measured.
- Codex review: not run in this gate (no high-risk data path changed; it is planned for M4.3.2b/Phase B).

### Risks
- Wheel-collider ground level is an estimate (centre − radius − half suspension travel); the window ±0.5/0.6 m covers it, the logged `feet … above the car's ground` values will confirm.
- The line-of-sight test uses all default raycast layers: an invisible solid blocker between player and car blocks entry (as it would block walking there).
- Exit beside the rear bench places the player next to a closed rear door of the Ranger (not openable in the original asset): requested behaviour, no animation exists.

## M4.3.1 — Passenger interaction refinement, own body in third person, storage from the seat, slow-door sync — **user-tested 2026-11-11: slow doors OK; entry/exit/medkit/notices reworked in M4.3.2a**, 2026-11-11
Mod **0.6.1, protocol 11** (both instances must run 0.6.1). Builds on M4.3 Phase A (user-tested in game 2026-11-11: both roles drive/ride, camera modes, doors, collision, wheels, seat authority, handoff, travel guard — all kept). Phase B (joint travel) **not started**.

### Verified findings (Cecil IL, read-only; details CODEBASE_MAP §3.7 "M4.3.1 verified IL")
- **Interaction pipeline:** one ray per frame (cam, forward, 2.25 m, `PlayerScript.mask`), ~15 gates incl. `canInteract` and `PCB.enabled`; the hit transform's tag picks the branch. The Phase A adapter sets `canInteract = false` while seated (like the driver) → **root cause** that the passenger could not use anything from the seat.
- **Shoe-box storage = `CarBox`** (tag `CarBox`, front-passenger area of the Ranger, behind the seats in the Shadowhawk): `PlayerScript.OpenStorage(storage_type)` → `Inventory.OpenStorage` (pauses the game, `Time.timeScale = 0`). Contents = per item type `ItemID.item_amount_storage` in the instance's **own save** (`Storage_Item_*`): one global car storage per save, shared by both cars, **not a per-vehicle container and not networked**. The client plays on a sandbox copy seeded at start → only the host's storage is real. M5.0 deliberately disables the CarBox collider on observed cars ("no storage on a car simulated elsewhere") → **second root cause** for the passenger (always on an observed car).
- **Medkit:** single-use heal object (tag `Medkit` only while `car_door_R` is open or the local driver sits with the engine off; use = `Heal`, destroy, `SPrefs Medkit = 1`); never networked.
- **Slow doors:** hold-E toggles `isOpen` at the start and swings at ≤ 17°/s with a quiet squeak, finishing at 70°/s; releasing early (`SlowFailed`) finishes the same movement at 150°/s with the loud clip. No partial resting angle. Phase A `vdoor` carried open/closed only → **a slow open was replayed as a normal fast, loud swing (DEFECTIVE)**.
- **Own body in third person:** the local player has only first-person arms/legs; the driver's third-person body is the car's own `tpp_character` (driver seat only, shown by `Set_TPP`). No passenger body exists in the car prefab → nothing could be shown (**root cause**).
- **Passenger exit by E** already worked in the 0.6.0 logs (host `getting out of Ranger` 3×); kept, now with priorities.

### Changes
- **Interaction resolver** (`PassengerInteraction` in `Vehicles.cs`, pure; `VehicleSync.FootFrame/SeatInteraction`): per E press exactly one action in the order (1) original target (door, tailgate `VanDoor`, `CarBox`, `Medkit`, `SitCar`, any of the ~80 original tags, or the medkit/storage components) → the original code runs, the mod steps back; (2) seated passenger input; (3) passenger request; (4) nothing. **Entry:** standing next to a car the other player drives (feet ≤ 1.2 m from its box at ground level — not on the roof, not below), the original ray hits the car's body anywhere, or passes through glass while the camera faces the car with a clear line of sight → E requests the seat through the existing host reservation. A wall/other object in front, out of reach, original gates closed, UI open → nothing. The original `CarEnterInfo` prompt is shown in that case (LateUpdate). No trigger volume, no global range change; ray only while such a car is ≤ 5 m.
- **Entry door:** entering without opening a door first opens the passenger-side door through the original `Door` (synchronized like any door change), the player gets in once it has swung open (≤ 0.8 s), the existing 0.25 s close follows. Opening the door manually + SitCar trigger still works as before.
- **Exit / seated E:** E without a special target exits (unchanged exit code: safe spot, door, camera clip, controls); E on the CarBox opens the original storage instead (first person, like the original driver; never both in one press — 0.35 s guard after any storage/pause UI closes, camera-mode switches deferred while the UI is open); E on the medkit → "out of reach from the passenger seat" (neither heal nor exit).
- **Storage from the seat:** seat-specific bridge that aims the original ray plus the recorded CarBox box (collider stays disabled on observed cars) and calls the original `PlayerScript.OpenStorage(storage_type)` with the original `!isShop` condition, with the original highlight. **Allowed only on the host** (`SeatStorageAllowed`): the host's save holds the real car storage. **Client passenger: refused with a message** — its storage is an unshared sandbox copy; opening it would show stale contents and let items exist twice. **Shared car storage is INCOMPLETE** (see below).
- **Own body in third person:** local-only clone of the original associate model (`RemoteAvatar`: Transform/Animation/renderers only, no scripts/colliders/tags) at the same anchor the other player sees (`associateSitPos`, Codename root, original `Sitting` clip), shown only while seated in third person, hidden in first person and on every exit path (exit, forced exit, region change, shutdown destroys it). DESIGN COMPROMISE (necessary): the original game has no passenger body; the clone is the same model the other player sees for this passenger.
- **Slow door sync (protocol 11):** proposal {door, open, mode}; the committed byte keeps a per-door slow mark; observers replay the slow movement (squeak at 0.3, ≤ 17°/s ramp, 70°/s after the original 0.8 threshold) without setting `openingSlowly` (would drive the observer's HUD fill and restore its `canMove`); an early release commits FastFinish → observers finish fast with the loud clip. Late join / new scene objects swing quickly to the committed state. One proposal per change, no per-frame door packets.

### Status per subsystem
| Subsystem | Status |
|---|---|
| Phase A seat registry, camera mode, handoff, travel guard | VERIFIED CORRECT (user 2026-11-11), unchanged |
| E entry resolver / prompt / entry door | IMPLEMENTED BUT UNVERIFIED (PENDING MANUAL QA) |
| E exit priorities, medkit out of reach | IMPLEMENTED BUT UNVERIFIED |
| Storage from the seat (host) | IMPLEMENTED BUT UNVERIFIED |
| Storage for the client passenger / shared car storage | **INCOMPLETE** — needs a host-authoritative storage transaction layer (separate milestone with its own QA boundary) |
| Client storage access as driver / on foot on its own car (pre-existing) | **HIGH-RISK (pre-existing)**: the client can open its sandbox copy of the car storage when the car is simulated on the client → items can exist on both instances. Not changed in this milestone (decision for the user) |
| Own body in third person | IMPLEMENTED BUT UNVERIFIED; DESIGN COMPROMISE (necessary) |
| Slow car-door sync | IMPLEMENTED BUT UNVERIFIED (was DEFECTIVE) |
| Building/world doors | not synchronized at all (pre-existing, out of scope) |
| Ranger tailgate (`VanDoor`) | original interaction kept; its state is **not** synchronized (pre-existing) |
| Medkit consumption | not synchronized (pre-existing; per-save single use) |

### Evidence
- Build 0 errors / 0 warnings. ProtocolTests 19/19, SyncTests 18/18, WorldTests 51/51, VehicleTests 14/14, TravelTests 33/33, HandoffTests 37/37 (door tests moved to the 3-byte proposal, codec accepts slow bits, protocol-10 proposal rejected), PassengerTests 19/19, **InteractionTests 13/13 (new)**, RedirectTest pass, launcher 21/21. Deployed 2026-11-11.
- Offline decision cost (foot + seat + door rules): 0.021 µs/frame, 0 GCs / 1 M frames (.NET Framework, not Unity). New Unity work: one `Physics.Raycast` per frame only while on foot within 5 m of a car the other player drives, or while seated in first person (+ one linecast when the ray misses); one transform update for the own body while seated in third person; slow-door replay touches only doors being replayed. Network: door proposal 3 B (was 2 B), one extra door delta only for a slow open released early. **No in-game FPS measured** — the existing `VEHICLE_STATS … update avg/max us` line now also logs `footEntries`, `storage open/refused`, `medkitRefused`, `selfBodyShown`, `slowDoors rep/applied/fastFinish` for the user's run.
- Codex review: not run (Phase A attempt failed with authentication 401; not retried per instructions).

### Remaining risks (PENDING MANUAL QA)
- The car-body hit depends on the car's colliders being on `PlayerScript.mask`; if they are not, entry falls back to the facing + line-of-sight path (still bounded by the 1.2 m box reach).
- CarBox targeting from the rear bench uses the recorded box geometry; whether the rear eye position reaches it within 2.25 m and whether front-seat geometry should block it is an in-game check.
- The own-body clone is the associate model, not the main character's own third-person model (none exists for a passenger seat).
- Slow replay acceleration differs from the original by at most one frame (Door.Update's own acceleration follows the mod's speed cap); a fast-finish that arrives after the observer's replay already reached its state is ignored (moot).
- Ranger passenger still uses the front-right door for the rear bench (rear side doors are not openable in the original asset).

## M4.3 Phase A — Two-player vehicle occupancy (passenger seat, passenger camera mode) — **tested in game by the user 2026-11-11 (substantially working; refinements in M4.3.1)**, 2026-11-11
Mod **0.6.0, protocol 10** (both instances must run 0.6.0). 0.5.0 was confirmed by the user in game (doors, entry, solid remote cars, wheels, handoff, travel). Phase B (joint travel) and remote engine audio are **not implemented** (mandatory follow-ups).

### Verified original behaviour (Cecil IL / scene data, read-only)
- **Companion seat:** `CodenameAI.Update`: while `isInCar` the Codename **root** is set to `PS.current_vehicle.associateSitPos` position + rotation and `thisAnim.CrossFade(sitAnim, 0.2)`; `EnterCar()`/`ExitCar()` only toggle `isInCar`, following, tag, `richAI` (entered when the player sits in the car with no heavy item and `associateSitPos != null`). No door or entry animation is involved. Seats: Ranger `Female Sit Position` (-0.01, -0.40, -0.23) = rear bench centre; Shadowhawk `Associate Sit` (0.44, -0.78, 0.09) = front passenger (car-local, `SEAT_PROBE`).
- **Driver seat:** `CarController.Update` lerps the player root to `sit_transform` (dt × 3) while `is_sitting_inside`; the `RunCar` coroutine parents the player to `sit_transform` (mouse look then car-relative). `EnterVehicle` = unparent car, `current_vehicle`, door close coroutines, tutorial/icon, `ActivateControls(6)` (= HUD hint panel `ControlsObjects[6]`), crouch off + default height, `PMB.canMove = false`, `is_in_vehicle`, `HideWeapons`, CC + CapsuleCollider off, `is_sitting_inside`, torch off.
- **Camera:** `Set_TPP(true)`: `main_camera` off, `PCB` + `HandCamera` off, `tpp_camera.SetNewCar(car)` (`TPP_Camera_Controller` only needs the car transform, `CarController.TPP_distance/TPP_height` and its Rigidbody), `tpp_character` on, minimap → TPP camera; `Set_TPP(false)` the reverse + `DisableTPP`. Toggle: `change_view` while `engine_running` (`is_TPP`, SPrefs `TPP`).
- **Doors:** Ranger `Door` components: front L, front R, tailgate; rear side doors are meshes without Door/collider (not openable). Shadowhawk: `Door` only on the **left** door; the right door is decorative. → Ranger passengers use the front-right door, Shadowhawk passengers the left door.
- `PlayerScript.Update` interaction branches are gated by `canInteract` (also used by `ExitCar`).

### 0.5.0 log review (`20261111-013550_host`, `…013559_client`)
- `vdoor -> Busy` (7×): all while the host sat in the driver seat (lease 00:37:29, refusals 00:37:37–44). Cause: the door rule used `VehicleMotion.Settled` (no movement **and** no driver). Correct for the handoff, too strict for doors → **fixed**: doors use the new `Stopped` (no movement) — needed for passenger entry.
- `pushOuts=10` on the client: right after the host started driving while the client stood at the car → expected collision recovery, no defect.

### Changes
- **Host seat registry** (`FleetBook.ReservePassenger/ConfirmPassenger/ReleasePassenger/ExpirePassengers/ReleasePassengerOutside`, `WorldHost.Ride`, key `vehicleRide` 1 = reserve, 2 = seated, 0 = leave): reservation sets `Passenger` + `PassengerPending` (10 s entry timeout); conditions: unlocked, same fleet region, not travelling, the other player is the seated driver, seat free, requester has no seat, requester is not the holder, no handoff lock, car stopped. Disconnect, region change of the passenger, timeout free the seat. Passenger can never claim/take the car (existing `Claim`/`TakeOver` passenger checks). Driver exit leaves the passenger seated; holder unchanged.
- **Camera mode** `VehicleFlags.Tpp` in the record (host commits from its own car or the client's snapshot flag `VehicleStateFlags.Tpp`); a new passenger reads the current mode from the record (initial state); changes go out in the next 50 ms snapshot slot, nothing per frame.
- **Passenger adapter** (`VehicleSync` "M4.3 passenger seat"): E on the original door → SitCar prompt → E → seat request (`EnterAction.RequestPassenger` when the other player drives and the car stands). Entry mirrors the non-driver part of `EnterVehicle` (weapons hidden, crouch off, `canMove` off, CC + capsule off, `canInteract` off, torch off) and parents the player to a seat anchor (child of the car) like `RunCar`, with the original dt × 3 seat lerp; the used door closes after 0.25 s (close-delay semantics). Never set: `current_vehicle`, `is_in_vehicle`, `is_sitting_inside`, controls, engine, lease, holder. Passenger camera follows the driver's mode with the camera part of `Set_TPP` (original TPP vehicle camera on the same car / own first-person seat view). Exit with the original `interact` action: free exit spot from `leave_car_transform` (door side, other side, behind; ground + free capsule) else "no room", passenger-side door opens, unparent, `CarExitRot`, `GetOutCar` camera clip, controls back after 0.6 s + `InteractDelayed(0.8)`. Forced exit (car becomes simulated here / disappears, seat cleared, region change, disconnect, shutdown) restores a complete on-foot player first, before any presentation change.
- **Remote occupants:** passenger avatar at the original `associateSitPos` (Codename root, original `Sitting` clip) on both observed and simulated cars; `SeatRules.Occupant` seats driver and passenger. `PlayerSync.LocalSeated` reports `InVehicle` for the passenger.
- **Phase A travel guard:** a seated passenger or a driver with a passenger aboard cannot travel (local refusal with message + host `SeatTravelBlock` → `Busy`); phone fast travel blocked while seated.

### Evidence
- Build 0 errors / 0 warnings. ProtocolTests 19/19, SyncTests 18/18, WorldTests 51/51, VehicleTests 14/14, TravelTests 33/33, HandoffTests 37/37 (3 assertions updated to the new behaviour), **PassengerTests 19/19 (new)**, RedirectTest 3/3, launcher 21/21. Deployed 2026-11-11 02:07 (243 712 B).
- Offline decision cost: seat + camera-mode 0.035 µs/frame, 0 GCs / 1 M frames (.NET Framework, not Unity). New Unity per-frame work only while seated: one transform lerp, one record lookup, one input read. Network: ~20 B proposal + ~20 B record delta per request/confirm/leave and per camera-mode change. **No in-game FPS measured.**
- Codex read-only review of the seat state machine attempted once: failed (Codex authentication 401). No independent review took place; Claude re-traced the invariants locally (forced exit before any presentation change, seat release on every exit path, no parenting in Requested/Granted).

### Not verified / risks (PENDING MANUAL QA)
- Local first-person passenger root is **derived** (associate seat raised by the learned 0.52 m) — Ranger rear-bench eye height / roof clearance needs calibration (`Vehicles.PassengerSeatAdjust`). Remote passenger anchor is the original companion seat (verified semantics, visual check pending).
- TPP camera on an observed (kinematic) car, PlayerMotorBehavior with CC disabled while parented to a kinematic body, `GetOutCar` clip, exit-spot quality in tight streets: in-game only.
- The Ranger passenger enters through the front-right door although the seat is the rear bench (rear side doors are not openable in the original asset); the Shadowhawk passenger uses the only openable (driver-side) door.
- Remote engine audio still paused on observers (tracked, not started).

## M5.0 — Engineering audit, verified vanilla vehicle pipeline, original-object remote vehicles — **verified in game by the user (2026-11-11)**, 2026-11-11
Mod **0.5.0, protocol 9** (both instances must run 0.5.0). Passenger occupancy (driver + passenger, cameras, joint travel) is **mandatory and NOT implemented yet**: it builds on this foundation after the user's QA (testing boundary).

### Verified vanilla vehicle entry/exit (Cecil IL of Assembly-CSharp 1.27c, read-only)
1. Car doors are ordinary `Door` components (`isCarDoor`), tagged `Door`, referenced by `CarController.car_door_L` / `car_door_R`. **Opening is a separate action**: E (`interact`) on the door in `PlayerScript.Update` (tag `Door`, `canUse`, not `brokeHinge`) starts the original slow/quick door interaction (`assignDoor`, `Door.load_slow` → `Door.Update`: after 0.15 s held `openingSlowly`, else quick); while in a vehicle the same E on a door calls `CarController.ExitVehicle`. The door swing is `Door.Update` rotating `localRotation` towards `OpenRot`/`openRotation`/`SaveRot` (no Animator); `Door.Resett` ends it.
2. `CarController.Update` (IL 0x0f7f–0x0fe2) activates `enter_car_object` (the `SitCar` trigger, `EnterCar`) **only while a front door is open and `!is_sitting_inside`** → the "Enter car" prompt exists only with an open door.
3. E on the trigger → `EnterCar.EnterVehicle` → `CarController.EnterVehicle`: unparents the car, `PS.current_vehicle`, starts `L_/R_Door_Close_Delay` (door untagged, `Resett` if animating, wait 0.25 s, `Use()` if open → **the door closes by itself**, tag `Door` again), `ActivateControls(6)`, CC + `CapsuleCollider` off, `is_in_vehicle`, `is_sitting_inside`; `CarController.Update` lerps the player to `sit_transform`. No lock check. Engine/TPP: `RunCar` → `Set_TPP(true)` (CODEBASE_MAP §3.7).
4. Exit: `ExitCar` coroutine calls `car_door_L.Use()` (**toggle** → opens the closed driver door), `GetOutCar` camera clip, re-enables CC/capsule after 0.5 + 0.6 s; the door stays open until someone closes it.
5. `CarController.OnCollisionEnter` returns immediately unless `is_sitting_inside` → a car nobody sits in locally never charges damage/repair nor knocks NPCs. `LoadTrunkItem` (from `Update` after enable) instantiates the instance's global `TrunkItem` into the car.
6. Same code for the Ranger and the Shadowhawk (one `CarController`/`Door` class); per-car differences are only data (doors, seats). **In-game confirmation per car is still a user baseline test** (TESTING §10, test 0).

### Audit of the implemented mod (classification per AGENTS rule 3)
| # | Subsystem (file · method) | Class | Evidence / finding | Action |
|---|---|---|---|---|
| 1 | Launcher + isolation (`Launcher.cs`, `SaveGuard`, `PathRedirect`) | VERIFIED CORRECT | M1 accepted; client sandbox verified in game; RedirectTest 3/3 | kept |
| 2 | Transport/protocol (`SessionNode`, `Protocol.cs`, `StateRegistry`) | VERIFIED CORRECT | M1–M3 in game; reliable ordered state, sequenced snapshots | kept (protocol 9 for new key/field) |
| 3 | Remote player movement/animation (`PlayerSync`, `RemoteAvatar`) | VERIFIED CORRECT (walk/run/crouch); DESIGN COMPROMISE (necessary): associate model, no carry/tool/jump clips exist on it | M2 accepted | kept |
| 4 | Region authority + scene transitions (`WorldSync`, `Regions`) | VERIFIED CORRECT | M3/M4.2.3 in game | kept |
| 5 | Region clocks + sleep (`WorldTime.cs`) | VERIFIED CORRECT (M3.1.1/M3.1.2 accepted); client-side hour ticks on corrections run against the sandbox (documented, shared economy later) | | kept |
| 6 | Vehicle identity/fleet (`FleetBook`, `VehicleRecord`) | VERIFIED CORRECT | one record per car through all tests/logs | kept |
| 7 | Driver lease + holder handoff (`FleetBook.TakeOver`, `RequestTake`, `EnterFrame`) | VERIFIED CORRECT (M4.2.2/4.2.3 in game both ways) | | kept; now reached through the original door + trigger everywhere |
| 8 | Travel authorization (`TravelDesk`, `TravelHooks`) | VERIFIED CORRECT (M4.2.3) | | kept |
| 9 | Hideout travel proxy (`AwayProxy`) | VERIFIED CORRECT, intentional design | separate from the real car | kept |
| 10 | Remote vehicle visual outside the hideout (stripped clone, `CreateProxy/Strip`) | **INCOMPLETE / DESIGN COMPROMISE (unacceptable)** | no `Door`/`CarController`: doors never opened, prompt appeared without door (M4.2.4 removed door colliders to make the ray reach the trigger), no wheel visuals, no passenger seats possible | **replaced** by the original object (observed mode) |
| 11 | Remote car collision (ghost while driven/moving) | **DESIGN COMPROMISE (unacceptable)** | `PresentationRules.Collision` returned Ghost; players walked through moving cars | **replaced**: solid in every state |
| 12 | Remote wheels | INCOMPLETE | clone had no wheel logic | **added** visual wheels (no physics) |
| 13 | Hideout ParkedOther copy | IMPLEMENTED (worked in game) but HIGH-RISK detail: FreezeAll dynamic body with EVP + wheel colliders still running, transform-teleported each frame | | **unified** into observed mode (kinematic, EVP paused) |
| 14 | Persistence/fuel (`FleetStore`, `FuelFrame`) | IMPLEMENTED BUT UNVERIFIED in game across restarts; see finding below | | not changed this stage (testing boundary) |
| 15 | Safe spawn (`TryPlace`) | VERIFIED CORRECT in observed runs; cost one-time (≤ 0.2 ms after the M4.2.2 lookup fix) | | kept; observed bodies excluded as ground |
| 16 | Disconnect/reconnect | IMPLEMENTED BUT UNVERIFIED in game for vehicles | registry resync + holder reassignment tested offline | kept |
| 17 | Remote seated driver (`SeatFrame`, `SeatRules`) | IMPLEMENTED, Ranger height still hypothesis (`TppCalibrated`) | | kept, now anchored to the original object everywhere |
| 18 | Passenger seat / camera / joint travel | **INCOMPLETE (mandatory)** | not implemented | next stage (M5.1) |

### Fleet persistence finding (`FLEET record ... save story 0 < recorded 80`)
- Evidence (read-only decode of the host save `saveData.thief`, FBPP XOR secret from `InitializePrefs.Reinitialize`): the save has **`FreeMode = 1`**. `MainMenu.StartFreeMode` (IL) does `SPrefs.DeleteAll`, writes `CurrentLocation = 0`, `GasTankLeftCar = 60` and **no `Story`**; `StoryManager.InitiateStory` sets `story = 80` in memory for free mode; `SaveGame.SaveGameNewSystem` writes `Story` on the next travel save. Every logged rejection shows exactly the fresh-free-mode values at load (story 0, location 0, fuel 60) and the host arrived in the hideout → **those sessions were genuinely new free-mode playthroughs; the rejection was correct**.
- Latent defect (DEFECTIVE, medium, not fixed in this stage): the fleet file is written from in-memory state between game save points, while the game persists only at `SaveGameNewSystem` (travel) / quit. After quitting without a save point (e.g. free mode before its first travel, or story advanced in memory), *Continue* can reject a legitimate fleet record or keep car positions newer than the save. Recommended fix (next persistence stage): commit the fleet file from a postfix on `SaveGame.SaveGameNewSystem` (same moment as the game's own car position), keep the background writer, and compare a save fingerprint (Story, Day/Week, Playtime) instead of story alone. No user save was modified.

### Changes (M5.0)
- **Observed presentation on the original object** (`VehicleSync.EnterObserved/ExitObserved/FixedStep`): the car simulated by the other instance is the local original scene object, `Rigidbody` kinematic (Interpolate, ContinuousSpeculative) moved with `MovePosition/MoveRotation` in `FixedUpdate` (teleport for > 5 m jumps); every enabled `EVP.*` component (controller, input, audio, tire effects) and all `WheelCollider`s paused; storage/cargo colliders off (as before); `load_trunk_items` off while observed (no duplicate trunk item); body + door colliders stay → **solid while parked, occupied, starting and driving**. Used for `ParkedOther` (hideout) and `RemoteVisual` (elsewhere). The stripped-clone code (`CreateProxy`, `Template`, `Strip`, `ShellRules`) was removed.
- **Original door interaction for both players**: doors are the original `Door` components; E on the door, the prompt after the door opens, `EnterCar` → `CarController.EnterVehicle` prefix → host handoff → resumed original entry (closes the door itself). Door state is host-committed (`vdoor`, `WorldHost.SetDoor`): holder always; others while the car is settled; driver door not toggled by others while a driver sits (`ExitCar` toggles it); reset when the car changes region. Clients use `DoorReplica` (no echo, no stale re-open). Remote changes are applied by writing `Door` fields exactly like `Door.Use()` without its local-player side effects (`canMove`, mouse sensitivity, noise); `Door.Update` animates, door sounds play.
- **Player push-out guard** (`PushOutFrame`): CharacterControllers are not pushed by kinematic bodies; only while the local player is inside an observed car's bounds, `Physics.ComputePenetration` (player `CapsuleCollider`, else CC) and a horizontal `CharacterController.Move` (respects walls, ≤ 2 m/frame).
- **Remote wheels** (`BindWheels/WheelFrame`): original `EVP.Wheel.wheelTransform`s, spin from the car's own motion / rolling radius, steer from the holder's `EVP.VehicleController.steerAngle` (new snapshot byte, 39 B).
- `PresentationRules.Collision` → Solid for all presentations (appearing around the player: solid once they step out).

### Evidence
- Build 0 errors / 0 warnings. ProtocolTests 19/19, SyncTests 18/18, WorldTests 51/51, VehicleTests 14/14 (39 B snapshot, steer round trip/clamp), TravelTests 33/33, HandoffTests 37/37 (new 36 door sync, 37 door rules; collision cases updated), RedirectTest 3/3, launcher 21/21. Deployed to `BepInEx\plugins\TS2MP` (225 280 B, 2026-11-11 01:25).
- Offline per-frame decision cost 0.032 µs, 0 GCs / 1 M frames (.NET Framework, not Unity). New per-frame Unity work: 2 door bool reads per present car, ≤ 4 quaternion updates per observed wheel set, one bounds test per observed car; overlap/penetration queries only while the player is inside a car's bounds; no allocations in these paths. Network: +1 B per vehicle snapshot; door changes ~20 B proposal + ~20 B delta per human door action. **No in-game FPS measured.**
- Codex read-only review was attempted once and did not run (Codex authentication 401); Claude performed the review questions itself (restore paths for every presentation transition, teleport vs. MovePosition, door races on reconnect/scene reload, hot-path allocations) — no defect found, not independent.

### Not verified / risks (PENDING MANUAL QA)
- Unity behaviour that offline tests cannot cover: CharacterController vs. moving kinematic car (blocking, push-out quality, trapping between car and wall), high speed (tunnelling is prevented for dynamic bodies by ContinuousSpeculative; the push-out is minimal-translation and could put a player on the far side at very high speed), wheel axes/orientation on both models, EVP restart after handoff (re-enabled components), door sound volume.
- The observed car is silent (EVP audio paused) except door sounds — DESIGN COMPROMISE (avoidable, later: drive `VehicleAudio` from snapshots).
- Traffic/NPC cars hitting an observed car bounce off an immovable kinematic body on the observer (each instance has its own traffic).
- `LoadTrunkItem` on a car that was already active before it became observed (hideout start) can still have run — pre-existing.

## M4.2.4 — Vanilla door interaction on remote cars — **PENDING MANUAL QA**, 2026-11-10
Mod 0.4.6, protocol 8. M4.2.3 user test: car travel/ownership, remote handoff both ways and the original entry work; E on a remote car outside the hideout appeared only from odd angles (jumping, walking around). Logs `20261110-232652_host_22d751f5` / `…232701_client_b178387e`: `INTERACT_PROBE … mask=0x1E00A811 original enter trigger layer=0 ownBody=True inMask=True shell layers=0(in mask),13(in mask),21`, `shell colliders=10 enterTriggers=1`.

### Root cause (verified IL + proxy code)
- `CarController.Update` (IL 0x0f7f–0x0fe2): `enter_car_object` (the `SitCar` trigger) is `SetActive(true)` only while `car_door_L` or `car_door_R` (`Door`, `isCarDoor`) `isOpen` and `!is_sitting_inside`; otherwise inactive. So the original trigger is only ever reachable with the door swung open.
- The proxy has no `CarController` or `Door` script: its trigger was always active, while the M4.2.2 shell kept the **closed car-door colliders** (non-trigger; layers in `PlayerScript.mask`) right in front of it. The E ray (`Physics.Raycast(cam, forward, 2.25 m, mask)`, first hit) hit the door collider, which resolves to the untagged proxy root, from every normal standing position; only rays slipping past the closed door (from above/odd angles) reached the trigger. The hideout copy is the real object with working `Door`s, so it behaves normally.
- Which shell collider exactly blocked the ray is an inference from geometry (the door sits between the player and the driver-side trigger); the new template log line `car-door colliders dropped=N` and the optional `INTERACT_RAY` probe make it checkable.

### Fix (smallest)
- Shell (`ShellRules.KeepCollider`): colliders of car `Door` objects are no longer cloned into the shell; body colliders stay (parked car stays solid), the original trigger stays unchanged (size, place, layer 0, own kinematic body).
- Trigger gating (`ShellRules.EnterTriggerActive`, mirrors `CarController.Update`): proxy trigger active only while the driver seat is empty, the car is unlocked and not travelling → no prompt while the remote drives, the original prompt (`CarEnterInfo`) as soon as the seat is free.
- Optional `Vehicles.InteractDebug` (default off): on an E press near a proxy (≤ 1/s) `INTERACT_RAY` logs all hits of the original ray in order with the transform the game reads.
- Unchanged: original input (`interact`), prompt, `EnterCar.EnterVehicle` → `CarController.EnterVehicle` prefix → host handoff → one resumed original entry. No new key handler, range, collider size or teleport.

### Limitations
- The proxy's doors don't open and their area is not solid (walking into the door plane is possible; body colliders still block). Vanilla shows door opening before entry; on a remote car the prompt appears directly.
- Unity raycast/prompt behaviour is not covered by offline tests.

## M4.2.3 — Vehicle travel ownership, remote-region entry, seat calibration — **verified in game except odd-angle E (→ M4.2.4)**, 2026-11-10
Mod 0.4.5, protocol 8 (wire format unchanged; host decision rules changed, so both must run 0.4.5). M4.2.2 user test (logs `20261110-225231_host_c9259146`, `20261110-225237_client_3fea319d`): hideout handoff both ways, travel + follow + spawn, remote movement, seated driver, parked solidity PASS; bugs below FAIL. Not accepted.

### Root causes (proven)
- **A — car left behind:** host log 21:56:26.990 `driver lease P1 -> Accepted`, no release before the 21:56:35.100 travel click → P1 **was driving**. `TravelDesk.Carriable` returned false for every car in a one-car region while the other player was there ("the region car stays with the player who stays", M4.2), so the outcome was `None` and `HandOverStaying` gave the car to P2. Intent was not the problem; the rule was.
- **B — E on a proxy did nothing:** `PlayerScript.Update` (IL) casts one `Physics.Raycast(cam, forward, 2.25 m, PlayerScript.mask)` and checks the tag `SitCar` / `EnterCar` of `RaycastHit.transform`, which Unity resolves to the **attached rigidbody's** transform. The proxy stripped every Rigidbody and added one kinematic body at its root, so a hit on the enter trigger resolved to the untagged proxy root. (The original trigger therefore needs its own body; the frozen hideout copy keeps it, which is why the hideout worked.) The log line `enterTriggers=1` showed the trigger existed, but nothing about how the hit resolved.
- **C — head through the roof:** the Ranger anchor came from `TPP Character` (y −0.15), a model reference, not a Codename seat. The verified Codename seat (Shadowhawk `Associate Sit`) sits 0.52 m below `Sit Position`.

### Fix
- Rule A–E (PROJECT_PLAN "M4.2.3 travel ownership rules"): `Carriable` accepts the confirmed driver (`Driver == traveller`) regardless of who stays; reservation moves the record to the destination at decision time, so the old region refuses leases (`Claim` region check) and handoffs (`TakeOver`: reserved/region), and drops late snapshots (`SenderSimulates` region check) at once; rollback (cancel, disconnect, load elsewhere, timeout) restores the origin and the holder is reassigned to whoever is there. Decision notes now show `(driving)` / `(on foot)`.
- Proxy enter trigger gets its own kinematic Rigidbody (moves nothing); shell colliders keep their original layers (same raycast blocking as the real car); `INTERACT_PROBE` logs `PlayerScript.mask`, the original trigger's layer/body and the shell layers once per car. The existing handoff path (same request/grant/resume code as the hideout) is now reachable outside the hideout.
- Seat: `SeatSource.TppCalibrated` = (tpp.x, sit.y − 0.52, tpp.z), Codename-root semantics (Ranger −0.15 → −0.33 m); manual per-car `Vehicles.DriverSeatAdjust`. Still a hypothesis until seen in game.

### Measurements (0.4.4 logs, real game)
- `VEHICLE_STATS` max frame 8.5 ms (host) / 13.2 ms (client), no `VEHICLE_SLOW_FRAME` (> 20 ms) logged; 0.4.3 had 117.7 / 114.1 ms → the startup type lookup fix removed the spikes (measured). Averages 19–27 µs (vehicle), 41–48 µs (world). Vehicle traffic over the session: host sent 445 snapshots / 16.9 KB, client 656 / 24.9 KB. Handoff 1/1/0/1 each way; solid switches 17 (host) / 6 (client). No FPS measured.

### Limitations
- Moving remote cars are still ghosts (interim policy); no car-to-car physics.
- Driving into a one-car region that already holds the other car leaves your car behind (region rule).
- Proxy E and seat height need in-game confirmation; offline tests cannot exercise the raycast or animation.

## M4.2.2 — Driver handoff, seated remote driver, remote car collision, travel visuals — **partly verified in game, superseded by M4.2.3**, 2026-11-10
Mod 0.4.4, **protocol 8** (both instances must run 0.4.4). M4.2.1 was tested in game (logs `20261110-215833_host_f4988fa9`, `20261110-215841_client_a7c2379d`): travel proxy, following into a region, safe arrival, return and remote movement worked; four bugs below failed. M4.1, M4.2, M4.2.1 are **not** accepted.

### Root causes (proven from logs + code)
- **Free car not takeable:** host log `driver lease P1 -> Accepted` / `driver released -> Accepted` while the client logged `ParkedOther (… holder=P1)` and `TRAVEL menu opened from the hideout travel proxy of Ranger (ParkedOther)` repeatedly. Release only cleared `Driver`; the simulation `Holder` stayed P1 (`FleetBook.ReassignHolders` keeps a present holder), `FleetBook.Claim` required `Holder == slot` ("no driver handoff in M4.2"), and `PresentationRules`/`AllowEnterVehicle` sent every E on `ParkedOther` to the travel menu. Outside the hideout the other player's car was a stripped visual without any enter trigger. The vehicle id was never lost.
- **Driver invisible:** `RemoteVisibility.Decide` → `InVehicle` hid the avatar (`REMOTE_VIEW Visible -> InVehicle`) by M2 design.
- **No physical presence:** the M4.1 visual proxy strips all colliders (`Strip` kept only meshes).
- **Floating car at map exits:** when the holder travelled and the car stayed (other player present → outcome `None`), the holder only changed after the traveller's scene unloaded (host log: grant 21:05:22.9, takeover 21:05:25.3); meanwhile the observer's visual held the last streamed pose (possibly mid-motion at the exit) and then the real car appeared at an older (≤ 2 s throttled) parking pose.

### Fix
- **Seat ≠ authority:** `FleetBook.TakeOver` + `WorldHost.TakeOver` + proposal `vehicleTake`; host-side `VehicleMotion` settle check (1 s), 5 s handoff lock, freshest pose/fuel committed before the holder change (`LivePark`: host physics or last client snapshot). The requester's E is intercepted in the existing `CarController.EnterVehicle` prefix, one request at a time (6 s timeout), and the original `EnterVehicle` is resumed exactly once (3 s window, player on foot within 6 m) after the car became Real locally; the lease is then claimed by the normal `StreamFrame` path. Denials show a short in-game text. Symmetric for host and client; the host gets no extra rights. The old holder stops streaming in the same frame its view changes (receivers drop its packets by holder check).
- **E priority:** `PresentationRules.Enter`: Real → original; AwayProxy → travel menu; ParkedOther/RemoteVisual → request (free + settled) / "seat taken" (occupied; future passenger) / "wait until stopped" / unavailable (travelling). F7 unchanged. No global key hook.
- **Seated driver:** `SeatRules` + `VehicleSync.SeatFrame` pose the existing Codename avatar with the original `Sitting` clip at a car-specific anchor from the car's own transforms, every frame after the car moved; walking resumes on exit. `PlayerSync` keeps the avatar visible in `InVehicle` only while posed.
- **Collision:** hideout copy (original object, FreezeAll) toggles its non-trigger, non-wheel body colliders; visual proxy keeps cloned body colliders on one kinematic, gravity-free rigidbody (untagged, default layer) plus the original `EnterCar` trigger re-pointed at the original `CarController`. Solid only when parked + settled; ghost otherwise; never closed around the local player. Arrival placement never stands on a proxy shell.
- **Travel visuals:** `TravelDesk.HandOverStaying` hands a staying car to the other player present at decision time; the new holder activates at the proxy's last streamed pose (else the reported parking pose) and removes the proxy; holder changes reset send/park/motion history.
- **Performance:** all `AccessTools.TypeByName` lookups moved to startup (CarBox/VanDoorTrigger/Place_Heavy_Trigger, AITrafficCar, AstarPath types); the AstarPath instance is re-read per scene (was cached forever). New `VEHICLE_SLOW_FRAME` log (> 20 ms, ≤ 1/5 s) with a measured phase breakdown.

### Measurements
- Logs (M4.2.1, real game): `VEHICLE_STATS` max 117.7 ms (host) / 114.1 ms (client) in the windows of the first arrival placements (`placed … after 1 candidate(s) in 115,01 ms` and `17 candidate(s) in 112,77 ms`); a later hideout placement took 0.22 ms → one-time cost, not candidate count. Client 45.0 ms in the window of the first hideout proxy (lazy `TypeByName` in `EnterProxy`). Typical avg 13–47 µs/frame. Attribution of the 113–115 ms to `TypeByName` is an **inference** (the lookups were the only one-time work inside the measured block); the next logs (`VEHICLE_SLOW_FRAME`) will confirm or refute it. 38.9 ms host / 12–14 ms windows not attributed (possibly first-call JIT, activation `StartVoid`).
- Offline (.NET Framework, not Unity): seat + collision + motion-latch decisions 0.031 µs/frame, 0 gen-0 GCs over 1 M frames. Network: one `vehicleTake` proposal (~21 B payload) + its result per handoff; record/park deltas as before; `Moving` flag changes are hysteresis-limited. No FPS claims.

### Not implemented / limitations
- Moving remote cars are ghosts (player and NPCs pass through); full car-to-car / car-to-player collision physics is **not** solved. Traffic hitting a solid parked shell bounces off an immovable body (each instance has its own traffic anyway).
- Seat anchors are **hypotheses until seen in game** (`SEAT_PROBE` logs the source per car). Passenger seating, passenger camera, travelling together, per-car storage: not implemented.
- Handoff only for settled cars (≈ 1–1.5 s after the driver exits). A race where the holder enters at the same moment the other player's request is granted kicks the holder out again (original exit) — rare, logged.
- The frozen hideout copy keeps its EVP/wheel components enabled under FreezeAll (unchanged from M4.2.1); outside the hideout no original physics runs on the observer.
- Offline tests do not exercise Unity physics, animation or rendering.

## M4.2.1 — Hideout vehicle availability, travel proxy, state restoration — **tested in game: partly working, superseded by M4.2.2**, 2026-11-10
Mod 0.4.3 (protocol 7 unchanged; both instances must run 0.4.3). M4.2 **failed** the user's manual QA (bugs A–C below) and is not accepted; M4.1 is not accepted.

### Root causes (from the M4.2 code + verified IL)
- **Bug A (Ranger vanishes from the client's hideout):** with both players home the host was the holder of both garage cars, so the client's original car objects were switched off (`SetActive(false)`) and replaced by stripped visuals. When the host left with the Ranger the record changed to "away"; the M4.2 "frozen travel access point" branch only froze a copy that was still *active*, so the already-inactive copy stayed off and the stripped visual was removed (car no longer in the region) → nothing left to interact with.
- **Bug B (returned car not visible):** each scene load re-created the sender's per-car state, so its snapshot sequence restarted at 1, while the client's filter still held the high sequence of the earlier trip (it records sequences even for cars in other regions). Every snapshot of the returned car was dropped as `Stale` → no visual until a restart.
- **Bug C (client walks through the car, cannot enter):** confirmed: the client saw the M4.1 visual-only proxy (scripts, physics, colliders, interactions stripped by design) because the host simulated the car; the client's own original object was disabled.

### Fix
- **Presentation state machine** (`PresentationRules`, derived only from the host's records + local region, never from the local `CurrentCar`): `Real` (this instance simulates it) / `ParkedOther` (hideout, car home, other player simulates it) / `AwayProxy` (hideout, car in another region) / `RemoteVisual` (other regions) / `Hidden` (elsewhere, or not bought on the host — an unbought GT is never shown as owned, even if the client's sandbox has `VanBought`).
- **Hideout travel proxy = the original scene object** (no new models): activated if the original left it off (`StartVoid` as the original), `Rigidbody.constraints = FreezeAll` (no movement, no impact costs), colliders of its `CarBox`, `VanDoorTrigger` and `Place_Heavy_Trigger` disabled (no storage, van doors or heavy cargo), and the original E interaction is redirected: Harmony prefix on `CarController.EnterVehicle` (only caller `EnterCar.EnterVehicle` from `PlayerScript.Update`, tag `SitCar`) skips entering and opens the original travel menu like `OpenTownSelectionNoDelay` (`openedTownSelection`/`caughtUp` guards, `StartCoroutine(ShowTownSelection(0))`: story buttons, carrying and police restrictions unchanged; the stolen-car delivery branch is not used). The selection goes through the M4.2 host-authorized travel; a proxy car is never carried (it is not simulated by the traveller / not in its region). Engine, fuel and driving are unreachable because the player never sits in a proxy.
- `ParkedOther` copies follow the holder's pose (parking record, then interpolated snapshots, no physics); `AwayProxy` copies keep their hideout spot, moved to the free original spot (`GameManager.SpawnHideoutCar` / `VehiclesManager.secondCarHideoutPos`) only if they would overlap another car. No stripped proxies in the hideout (no overlapping geometry). Becoming `Real` restores constraints and colliders exactly.
- **Return/handoff (Bug B):** snapshot sequences are kept per vehicle id across scene reloads; receivers forget a vehicle's sequence and follow buffer whenever its region/holder changes (`FleetChangeTracker`).
- **Fail-safe hooks:** an exception while handling a *menu* travel click now holds the click (message, retry possible) instead of running an unauthorized original travel; seating on arrival fails to "on foot"; scripted transitions keep the original behaviour. F7 stays as recovery.
- Symmetric: whoever is present first simulates the garage cars; the other instance gets `ParkedOther` proxies; a car taken away by either player leaves an `AwayProxy` on the other's hideout; a returning car becomes `ParkedOther`/`Real` on both.

### Limitations (not implemented, not to be reported as working)
- **Client cannot drive or enter a car the host simulates** (and vice versa): no driver handoff yet; while both are home the first present player simulates both garage cars, the other uses E for travel. Passenger seats, passenger camera, travelling together: not implemented.
- **No storage on proxies**; the real car's CarBox works only for its holder (global, unsynchronized original storage — shared per-car inventory is a later milestone).
- The original "enter car" prompt still appears when looking at a proxy (E opens the travel menu instead).
- Outside the hideout the other player's car is still a collider-less visual (M4.1 proxy).

### Verified offline
- Build 0 errors / 0 warnings. ProtocolTests 19/19, SyncTests 18/18, WorldTests 51/51, VehicleTests 14/14, TravelTests **33/33** (9 new: hideout leave/return, proxy travel without carry both directions, fresh hideout, two away proxies, proxy restrictions, sequence restart, many transitions + reconnect, invalid/refused state), RedirectTest 3/3, launcher 21/21. Deployed `TS2MP.Plugin.dll` only. Offline tests do not show that the E redirect, colliders, freezing or the menu work inside Unity.

### Performance
- Event-driven: presentation changes only on registry changes; proxy interaction colliders cached per car object once; follow of `ParkedOther` = one buffer sample per frame per followed car (same cost as the M4.1 proxy, no extra renderer — the stripped clone is no longer created in the hideout). No new network messages. No FPS measured.

## M4.2 — Host-authoritative vehicle travel, region assignment, safe spawning — **FAILED manual QA (hideout bugs A–C) → fixed in M4.2.1, re-test pending**, 2026-11-10
Mod 0.4.2, protocol 7 (0.4.0 instances are refused). M4.1 stays PENDING MANUAL QA (not accepted by this milestone).

### Integration points (verified IL, CODEBASE_MAP §3.9 "M4.2 verified")
- Harmony prefix on the 14 menu `GameManager.Select*()` methods (`SelectJail` untouched). Only clicks while the travel menu (`PlayerScript.TownSelection` / `GameManager.TownSelectObj`) is open are coordinated; code-driven calls (arrest, heists, stolen-car delivery, hideout repairs, cheat) run unchanged and never carry a car.
- Prefix + postfix on `VehiclesManager.InitiateMainCar` (sets SPrefs `CurrentCar` to the car this instance may simulate, deactivates the other original car outside the hideout), prefix on `CarController.IsStartingCar` (seats only a traveller who brought that car), prefix on `PlayerScript.SpawnAtCar` (phone guard). No other game method patched; no game file changed.

### Host-authoritative travel (B, C)
- Client click → `travel` proposal {dest, candidate car, its final pose+fuel}; the original `Select*` is **held** (returns false; menu stays open, nothing saved or loaded). The host queues client proposals and applies them in `LateUpdate` (one serialized path); the decision commits the vehicle records + a `travelGrant` entry before the proposal result. On the result the client checks the grant id, the same `GameManager` and the open menu, arms a one-shot guard and invokes the same `Select*` once (the prefix lets exactly that call through). Denied → menu stays open, retry possible. Menu closed / scene changed / disconnect / 15 s failsafe → click abandoned, a late grant is cancelled (`travelCancel` → rollback).
- Host click → decided in place (no wait), the original continues.
- Rules (`TravelDesk`): existing destination car wins (Join if held/reserved by the other player, Parked if nobody is there → reserved for the traveller); empty destination → Carry if the traveller's car is carriable (in its region, unlocked, not reserved, not held/driven by the other, and the other player is not staying in that one-car region), else None (on foot). Hideout garage may store both cars. Heist/mission destinations → Special (original behaviour, fleet untouched).
- Simultaneous requests: host click and client request in the same frame → the host's is decided first; any committed reservation (client or host) is final — a later request only joins. A newer request from the same player supersedes (rolls back) its unfinished one.
- Reservation = Reserved flag + holder = traveller; committed when the traveller's region becomes the destination; rolled back on cancel, disconnect, arrival elsewhere after departure (scene load failure), superseding request, or the 180 s safety timeout. Duplicate/retransmitted requests get the cached result (ProposalGate); older ids are Stale.

### Duplicates and driving (D, E)
- Each car has one region and one holder (the instance with the original car active). `ReassignHolders` after every membership/reservation change: present holder kept, else lowest present slot (host first), else 0 (parked, logical only). Only the holder's local original car is active; the other instance deactivates its copy (forcing `ExitCarImmidiately` first if its player sits inside) and renders a stripped proxy from the holder's snapshots. Original car objects are only activated/deactivated, never destroyed or spawned.
- Both roles stream their held cars (20 Hz moving / 2 s parked, 38 B incl. fuel). The host validates sender = holder and snapshot region = record region = sender's region, and stores pose/fuel of client-held cars in `vpark` even when it is elsewhere. The client sends `vehicleClaim` when it sits in its held car; claims require holder = sender (no driver handoff yet).
- Hideout: copies of cars parked elsewhere stay as **frozen travel access points** (`Rigidbody.constraints = FreezeAll`, restored when held/shut down): entering + engine start opens the original menu, the car itself is not carried. A player without a car of its own in the hideout/Auto Shop/Verwood can open the original menu on foot with **F7** (`[Vehicles] TravelMenuKey`, calls `PlayerScript.OpenTownSelectionNoDelay`; not offered when the last vehicle was a stolen car).

### Spawning (F)
- After `loadedMap` (same coroutine step as the leave-point move), once per menu travel: Carry into Madison/Hillville → original seating kept. Parked → the car is put back to its parking pose (the original moved it to the leave point). Otherwise the player is placed near (1) the other player if on foot and < 3 m/s, (2) the region car, (3) the original spawn (hideout/Auto Shop/Verwood, kept if clear) / the leave point. Candidates: exact spawn/leave point + rings 2/3/4.5 m × 8, snapped to a walkable node of the game's A* graph when within 1.5 m. Checks: downward ray from +3 m finds ground (normal ≥ 0.7, not a vehicle body, within ±4 m of the anchor), capsule 0.35×1.8 m overlaps nothing but the player, ≥ 1.2 m from the other player, ≥ 3.2 m from a proxy car, no traffic car (`AITrafficCar`) within 6 m. Fallback: leave point with ground check, else original position (logged). The other player is never moved; no repeated corrections.

### Persistence and fuel (G)
- Host file `%LOCALAPPDATA%\TS2MP\fleet-<profile>.dat` (profile = PlayerPrefs `Profile`, verified mapping to `saveData*.thief`): version, profile, Story, day index, per car {id, kind, unlocked, committed region, pose, fuel}, FNV-1a checksum. Written on a worker thread (temp + flush + `File.Replace` keeping `.bak`), ≤ 1 s after a car record change, ≤ 10 s after parking-pose changes, synchronously at shutdown. Reserved cars are stored with their pre-reservation region (no partial transaction persisted). Load: corrupt main file → `.bak`; unusable or stale (save Story or day counter lower than recorded, i.e. another history in that slot) → renamed `fleet-<p>.<tag>-<utc>.dat`, start from the save (current car in the save's region, other car in the hideout, fuel = `GasTankLeftCar`). The client never writes it; client sandbox unchanged; the original save format is not modified (the game itself still writes its single `CurrentCar`/`XCar`/`GasTankLeftCar`, which the mod overrides on arrival).
- Fuel: the game's single `SaveGame.gasTankLeft` always belongs to the car this instance drives/holds; when that car changes the old value is kept per car and the new car's value loaded. Host parking records hold per-car fuel (from the host's own car and validated client snapshots/requests). Original consumption and the empty-tank refill are unchanged.
- Crash recovery: at most ~10 s of parking movement or ~1 s of assignment changes can be lost; a crash between the original save and the fleet write can leave them one travel apart (the fleet file wins for car regions). **Not tested.**

### Phone (§10)
- `SpawnAtCar` prefix: in fleet regions (Hideout, Verwood, Auto Shop, Hillville, Madison) the original runs only if `GameManager.Car` is the active car this player simulates; otherwise the original `cant_fast_travel` warning is shown and **no money is charged**. Heist/mission regions keep the original behaviour.

### Special transitions (§11, limitations)
- Arrest/jail, heist start, delivery, repairs: original behaviour; no car is carried; on arrival in a fleet region the registry decides activation (no unsynchronized second copy outside mission regions). Jail itself deactivates the car (original).
- Heist/mission regions: the original activates the current car at `Heist.carSpawn` locally; it is **not** registered, streamed or persisted (mission transport exempt). Two players in the same heist can each see their own local copy. Leaving a heist by menu goes through the normal gate (the heist copy is never carried: its car is assigned elsewhere).

### Known limitations
- No driver handoff: only the holder can drive. While both players are in one region the first present player (host first) keeps simulating its car; in the hideout the host simulates both garage cars while it is there, so the client drives a garage car only after the host left (F7 menu for travel meanwhile).
- While the client is disconnected its local held car stays active and unsynchronized; the host may take over the same car in a shared region → two copies until the client reconnects (then the client's copy is released).
- A placement after skipped seating starts from the MainScene default player position for ~0.5 s of the loading screen (Madison/Hillville), then the checked placement runs once.

### Not implemented (deferred, still mandatory)
Driver handoff between players, passenger seats/camera, travelling together, per-car storage/inventory, purchase/unlock synchronization (the host's `VanBought` decides), car-to-car collisions, damage economy, jail co-op, heist car synchronization, NPC/police.

### Verified offline
- Build 0 errors / 0 warnings. ProtocolTests 19/19, SyncTests 18/18, WorldTests 51/51, VehicleTests 14/14 (updated to holders/9 B records/38 B snapshots), **TravelTests 24/24 (new)**, RedirectTest 3/3, launcher 21/21. Deployed `TS2MP.Plugin.dll` only (LiteNetLib unchanged). These tests do not run Unity: no proof of seating, activation, placement, physics or file behaviour inside the game.

### Performance (offline probe, .NET Framework, not Unity)
- Host travel decision 5.5 µs; decision + arrival incl. setup 26 µs per trip. Per-frame held-car park + send policy 0.025 µs, 0 GCs per 1M frames. Fleet file 109 B, serialize 0.5 µs on the main thread, written on a worker thread.
- Network per trip: request 35 B + result 10 B + 2–4 deltas (record 9 B / park 29 B / grant 11 B, each ~+20 B framing); driving: snapshots 38 B at 20 Hz (≈ 0.76 KB/s payload) plus ≤ 0.5 park deltas/s from the host; parked: 1 snapshot / 2 s.
- Placement: one-off per arrival (≤ 76 candidates, each 1 ray + 1 capsule + 1 sphere query), duration logged (`ARRIVAL … in x ms`). In-game cost logged every 30 s in `VEHICLE_STATS … update avg/max us`. **No FPS measured.**

## M4.1A — Vehicle travel, region reservation & spawn audit — **completed (analysis only, no code)**, 2026-11-10
M4.1 (mod 0.4.0, protocol 6) stays **PENDING MANUAL QA**. New requirement recorded: at most one permanent player car per region (PROJECT_PLAN "Region vehicle rule"); the multi-car-per-region fleet rule is SUPERSEDED. Verified facts: CODEBASE_MAP §3.7, §3.9.

### Findings (V = verified in game code, I = inferred, R = requires manual test)
- V: travel needs no car — the menu opens on foot at any `MapBorder` (player child `Trigger Map`), via `ExitMapDoor` interactables, after bail, or by engine start where enabled; heists/jail/hideout repairs travel by code.
- V: on arrival in Madison/Hillville after travel the current car is moved to the nearest `LeavePoint` and the player is seated in it with the engine running (`IsStartingCar`), even after walking. Hideout/pawn shop/Auto Shop use fixed spawns; heists use `Heist` spawns (some without a car).
- V: the car is a scene object re-activated per load (`InitiateMainCar`); the save keeps one `CurrentCar`, one car position (`XCar…`), one gas value, global car storage.
- V: `SpawnAtCar` (phone) charges money before checking that the car is active → must be guarded when a player has no car in the region. I/R: otherwise money is lost without a teleport.
- V: `Select*` prefix runs before save and reload → a travel request can be issued before the original reload. R: whether deferring the button is acceptable in UX terms (not needed by the design below).

### Proposed design (P = proposed, not implemented)
- **State (host registry, existing epochs/revisions):** per car `{region, state Stored|Parked|Active|Reserved(dest, player, requestId)}`; per region the assigned car = the car whose record names it (derived, no second source of truth). Reservations live only in the host's memory + registry; a reservation that is not confirmed by arrival within 60 s, by disconnect or by a failed load rolls back to the car's previous region.
- **Travel request (P):** Harmony prefix on `GameManager.Select<Map>` sends one reliable proposal `travel {requestId, destRegion, carry = local current car id or 0}` and lets the original travel continue at once (no waiting). The host is single-threaded: proposals are applied in arrival order; within one host step the host's own pending request is applied before network proposals (tie rule). Decision per request: destination already has a car (Active/Parked/Reserved) → traveller gets that car, carry ignored; destination empty and carried car is free to move (not Active in a region where the other player stays) → Reserved(dest) for that car; otherwise no car. Results come back as an ordered proposal result + registry deltas (deduplicated by the existing ProposalGate; stale ids are refused).
- **Car leaves with its player only if nobody else stays in its region** (else it stays, Example B). Forced travel (jail, caught, hideout repair) never carries a car.
- **Arrival gating (P):** postfix on `VehiclesManager.InitiateMainCar` deactivates the local car unless the registry says it is this region's car (pending decision = keep it inactive, the player arrives on foot); prefix on `CarController.IsStartingCar` skips seating when the car is not ours; `GameManager.Car` is left untouched for save compatibility. Arrival confirmation = the existing `region` proposal (Reserved → Active). If the decision arrives after the scene is loaded and grants the car, the car is activated at the leave point it was moved to.
- **Joining an occupied region (P):** the region car is shown as the M4.1 proxy (driving handoff M4.3); the joining player is placed once, after `GameManager.loadedMap` becomes true: candidates on a ring 2–4 m around the other player (if on foot), else around the region car's `leave_car_transform`, else the original `LeavePoint`/spawn; each candidate snapped to the A* walkable graph (`AstarPath.active.GetNearest`, used by the game's NPCs) and accepted only if a downward raycast finds ground and `Physics.CheckCapsule` (non-trigger colliders) is clear and it is outside any car bounds. The other player is never moved.
- **Two-phase commit is not required:** one atomic host decision + an arrival confirmation with timeout rollback is enough (two players, one authority, ordered reliable channel).
- **Both cars elsewhere / hideout:** no car is created; the player travels and arrives on foot (legitimate: the menu works on foot), can rejoin a car's region, or travel with the other player later (passenger milestone). Hideout car objects for cars not stored at the hideout: kept visible as travel access points (menu via engine start) but never carry or relocate the real car; they are made non-drivable (P, R).
- **Persistence (P):** one small host-owned file per host save profile (`%LOCALAPPDATA%\TS2MP\fleet-<profile>.dat`: per car region, position/rotation, later inventory), written atomically (temp + rename) only on commit events and at most every 10 s; the host's original save keys stay untouched apart from what the game itself writes; client sandbox unchanged.
- **Performance (estimate):** event-driven; one reliable proposal (~20 B) + 1–3 registry deltas (~30 B each) per trip; one placement search per arrival (≤ 24 candidates, a few raycasts/overlaps, < 1 ms estimated); no per-frame work beyond the existing M4.1 snapshot path; no simulation of unloaded regions.

### Open questions for the user
1. Hideout objects of a car parked in another (empty) region: travel access only (proposed), or may they recall the car to the destination?
2. Heist trips that spawn a car (`Heist.carSpawn`): same region rule (proposed), or always on foot?
3. Fuel: keep the game's single `GasAmount` for whichever car is driven, or per-car fuel?
4. Jail/caught: the car stays where it was (proposed) — the original resets the car position to the hideout.


## M4.1 — Vehicle audit + shared-fleet foundation + host car replication — **PENDING MANUAL QA**, 2026-11-10
M1–M3.1.2 accepted in-game by the user.

### Audit results (V, read-only; details CODEBASE_MAP §3.7)
- **Two** persistent player cars: Ranger (`PLAYER CAR`, `carNr` 0, always owned) and Shadowhawk GT (`MUSTANG`, `carNr` 1, bought for $25,000 in the hideout purchase UI). No third owned car; no player van (the field `VehiclesManager.van` holds the Shadowhawk). Seven stealable region cars and hideout trophies are not fleet vehicles.
- Garage/travel: scene objects re-activated by `VehiclesManager.InitiateMainCar`; only the current car (`CurrentCar`) is spawned per region, the other only at the hideout; switching = entering the other car at the hideout before travelling (`SaveCurrentCar`). One saved car position and gas value.
- Inventory: one global car storage (`ItemID.item_amount_storage`, 20/30 kg) shared by both cars; heavy items via global `TrunkItem` and Ranger's `VanHeavyItems` (`HeavyVan_*`).
- Damage: repair cost charged immediately in `CarController.OnCollisionEnter` (≤ $250, ×2 vs traffic), only with the driver inside.
- Seats/camera: Ranger rear bench (`Female Sit Position` candidate centre-rear), Shadowhawk front passenger `Associate Sit`; enter = first person, engine start = shared `TPP_Camera_Controller` + driver model (`Set_TPP`).

### Implemented
- `Shared/Vehicles.cs`: stable ids (`carNr`+1), `VehicleRecord`, `FleetBook` (host registry in the existing StateRegistry: register/identity conflict/bounded, placement, driving leases, release-all), `FleetView`, `VehicleSnapshot` (36 B), `VehicleSnapshotFilter`, `VehiclePoseBuffer`, `VehicleSendPolicy`. `WorldHost`: `vehicleClaim` proposals, leases released on disconnect. Protocol 6 / mod 0.4.0, channel 2 for vehicle snapshots.
- `Plugin/VehicleSync.cs`: host binds the cars of its `VehiclesManager` on every scene load, registers them (Shadowhawk unlocked only with `VanBought`), tracks spawned/stored placement, engine and its own driver lease, streams movement of each spawned car in its region. Client shows each host car in its own region as a visual-only proxy cloned from its own copy of the original car (scripts, physics, colliders, audio, lights stripped), interpolated; proxies removed on region change, timeout (10 s), record change or disconnect; no change to the client's own cars, saves or inputs.

### Not implemented (deferred, still mandatory)
Client driving/leases from the client, driver handoff, client car registration and duplicate resolution, multiple fleet cars per region beyond what the host spawns, car-to-car collisions, damage economy changes, per-vehicle storage, passengers, passenger camera, shared travel, fleet persistence, safe spawning, unlock/purchase sync, police/missions.

### Verified offline
- Build 0 errors / 0 warnings. `ProtocolTests` 19/19, `SyncTests` 18/18, `WorldTests` 51/51, `VehicleTests` 14/14 (new), `RedirectTest` passed, `launcher-test.ps1` 21/21. Deployed `TS2MP.Plugin.dll` only.

### Performance
- Offline probe (.NET Framework, not Unity): owner send decision + encode + receiver filter/buffer/sample 0.042 µs per frame, 0 GCs per 1M frames. In-game cost logged every 30 s (`VEHICLE_STATS … update avg/max us`). Traffic per streamed car: ≈ 720 B/s payload (≈ 1.36 KB/s with UDP headers) while moving, ≈ 34 B/s parked; 28 B per fleet record change. One-time template clone per car kind on the client (time logged). No FPS measured.

### Known limitations / risks
- The client still has its **own** active car (from its sandbox save); if it is the same car as the host's (e.g. both Ranger) both copies are visible in the same region (logged `WARNING … unsynchronized duplicate`). Resolution needs client fleet reporting (next vehicle milestone).
- Proxies have no colliders: the client can drive/walk through the host's car (deliberate Option C, no economy effects).
- Host's driver avatar is not shown inside the proxy (the M2 avatar is hidden in vehicles).
- `Female Sit Position` / `Associate Sit` usability as passenger seats is unverified in game.

## M3.1.2 — Shared sleep time-lapse + shared vehicle fleet requirement — **PENDING MANUAL QA**, 2026-11-10
User-confirmed (M3.1.1 run): client sleep transaction, no rollback, region clocks, host sleep with client time-lapse, travel, movement. Remaining: a client sleeping in the host's region gave the host only the final time (jump), no sky fast-forward.

### Root cause (V: code + game IL)
- The host learned of a client sleep only from the completion request (sent after the client's fast-forward ended) and then caught up with `Step`: one write past each hour boundary per frame → a few frames, i.e. a jump. No signal existed at sleep start.
- Original visual mechanism (IL): the sky time-lapse is only Enviro's `GameTime.cycleLengthInMinutes = 0.2` (set by `PassTime.Update` while `passingTime`; `EnviroCore.UpdateTime` advances by `deltaTime / cycle`; no `timeScale` change). Hourly/daily effects come from `DayNightTime.Update` crossing hours (one per hour); `DayNightTime` only speeds its light lerp while cycle < 5. `PassStart` additionally sets local-only state (`PS.canInteract = false`, mixer pitch, parking camera, blur, cloud wind, UI) → **not** callable on the observer.

### Fix
- Protocol 5 / mod 0.3.3: new client proposal `sleepStart` {from, target hour = `PassTime.currentHr`} (5 B, reliable, deduplicated by the existing proposal gate) sent at `PassStart`; new `ProposalCode.Busy`.
- Host (`WorldHost`): validates the start (sender in region, from within 1 h of the region clock), allows **one** remote sleep at a time, refuses (`Busy`) while another runs or while the host itself sleeps in that region. A completion (`sleep`) is accepted only for the accepted start (same slot, region, start time); without it → `Invalid` (never advances).
- Host in the same region: `WorldSync.StartLapse` sets its own Enviro day length to 0.2 min (the game's own time-lapse, no UI, no input change) until the game's rule (hour index == target hour). The host clock is the region clock (host owner), published by its sampler as during the host's own sleep. On completion the host does **not** apply from+advance: it settles **forward only** to the sleeper's end time (Esc → elapsed time), then restores the day length (only if still 0.2) and republishes at normal rate. The client (non-owner) follows the host afterwards with tick-suppressed corrections.
- Host elsewhere / time-lapse unavailable / host left mid-sleep: completion commits from+advance (existing path, now always normal rate) and the host catches up hour by hour only if it is in that region.
- Stops: sleeper disconnect or travel (transaction dropped, region rate normalized), host travel, host's own sleep start (PassTime takes over), game changing the day length (slowdown/ending), 40 s expiry, shutdown.
- Client: completion only after an accepted (or still pending) start; rejected/unsent start or disconnect → no request, re-adopt the region clock.

### Duplicate / side-effect protection
- Host advances only forward through Enviro → exactly one natural `DayNightTime` tick per crossed hour (same as its own sleep); no backward write, no second advance at completion. Duplicate start/end ids → cached answer; reordered end before start → `Invalid`, then stale. Client corrections stay tick-suppressed.

### Verified offline
- Build 0 errors / 0 warnings. `ProtocolTests` 18/18 (+ v4 client rejected; UDP world test now start + end), `SyncTests` 18/18, `WorldTests` 51/51 (+10 time-lapse/transaction tests), `RedirectTest` passed, `launcher-test.ps1` 21/21. Deployed `TS2MP.Plugin.dll` only. Offline tests do **not** verify Enviro rendering.

### Performance
- Idle cost per frame: one bool, one null check, one static read. While a time-lapse runs: two compiled field reads + comparisons per frame on the host. No allocations, no per-frame logging, no per-frame network messages (one 5 B start + one 8 B end per sleep; host clock deltas as during host sleep). Estimate, not measured in-game; no FPS claim.

### Vehicle requirement (documentation only)
- `PROJECT_PLAN.md`: "one shared car per region" marked SUPERSEDED; replaced by the session-wide shared player fleet (unique vehicle ids, no duplicates, several cars per region, inventory owned by the vehicle, unlocks respected, fleet size unverified), shared driver/passenger usage, travel/spawn rules and open questions; M5 row updated. Nothing implemented.

### Remaining limitations
- Global calendar/economy unchanged: day/week, rent, bank and daily events advance only from the host's clock; a client sleep in a region without the host advances only that region's time.
- Host and client time-lapses start ≈ one network delay apart; the end settles on the host's clock (client follows within the blend/snap rules).
- If the host is already running its own sleep/slowdown when the client's start arrives, no time-lapse is shown (start refused or catch-up path).

## M3.1.1 — Client sleep synchronization fix + permanent rules — **PENDING MANUAL QA**, 2026-11-10
User-confirmed in-game before this fix: region clocks, independent travel, host sleep, movement/animations. Client sleep broken (time rolled back after sleeping).

### Root cause (V: game IL + client log pattern)
- `PassTime.Update` finishes a sleep that reaches its target hour **without calling `StopIt`** (CODEBASE_MAP §3.12). The mod detected the sleep end only through a `StopIt` postfix → for a normally completed sleep no `SLEEP end` and **no sleep request** was sent.
- After the player closed the sleep UI (`QuitIt` clears `passingTimeOn`), the client resumed as region owner and published its post-sleep clock as an ordinary report. The host model still had the pre-sleep time → report rejected `Invalid` (> 0.1 h off) → client re-adopted the old region time = rollback.
- Matches the log: `SLEEP start Hillville at 04:27` with no `SLEEP end`, then `PROPOSAL rejected by host id=152 Invalid` and `TIME adopt Hillville clock 06:02 -> 04:27` (06:02 = sleep target reached). The working case (`SLEEP end 23:52 -> 04:25`, ack id=151) ended off the hour boundary, consistent with an Esc abort, which does call `StopIt`.
- Not provable with the unpaired logs: which proposal id=152 was (a clock report is the only proposal type that logged no "sent" line). The new logs label it.

### Fix
- `SleepHooks`: remembers the running `PassTime` instance; `Poll()` (called once per frame, field read only while a sleep runs) fires the end on the `passingTime` edge; `StopIt` fires it on abort; once per sleep; repeated `PassStart` ignored.
- `SleepTransaction` (pure, tested): start/end/region check, pending id, result matching, 15 s timeout, cancel on region change, resolve on disconnect.
- `WorldSync`: client sync paused while sleeping or the sleep UI is open; sampler restarted after the pause; sleep end logs `completed`/`stopped`; request log includes from/advance/rev; rejected proposals logged with detail (host: request/report vs. model; client: clock report label). Host sleep path unchanged (it now also logs `SLEEP end` for completed sleeps).
- Mod version 0.3.2 (wire format unchanged; 0.3.1 builds are refused by the handshake).

### Verified offline
- Build 0 errors / 0 warnings. `ProtocolTests` 17/17, `SyncTests` 18/18, `WorldTests` 41/41 (+11 sleep-transaction tests), `RedirectTest` passed, `launcher-test.ps1` 21/21. Deployed `TS2MP.Plugin.dll` only.

### Performance
- New per-frame work: one static null check (`SleepHooks.Poll`), plus one Unity null check + compiled field read only during a running sleep; no allocations, no logging per frame. Not measured in-game; `WORLD_STATS update avg/max us` still reports it. Network: unchanged (one 31 B sleep proposal per client sleep). No FPS claim.

### Remaining limitations
- Global calendar/economy unchanged: day/week, rent, bank interest and daily events advance only from the host's clock; a client sleep in a region without the host advances only that region's time. The client's own hourly ticks during sleep still run on its sandbox copy (not shared). Global calendar is **not** complete.
- A sleep of exactly 24 h would measure 0 h and not be sent (not observed; slider limits unverified).

## M3.1 — Region-based time, performance, binding requirements — **PENDING MANUAL QA** (implemented; in-game NOT TESTED), 2026-11-10

### Verified findings (IL; CODEBASE_MAP §3.12, §7)
- Sleep is `PassTime`: `PassStart` (sets `passingTime`), cycle 0.2 min/day while sleeping, `StopIt` restores 28 min/day; hourly ticks run naturally during sleep. `passingTimeOn` = sleep UI open.
- Hourly/daily side effects (rent countdown, hours passed, abilities, day/week, ATM reset, bank interest, daily events) all hang off `DayNightTime.Update`'s hour-index comparison → the mod can neutralize its own writes by aligning `GameManager.currentHour`/`DayNightTime.prevHour`, and can produce exactly one legitimate tick per hour by stepping hour boundaries.

### Decisions
- Binding long-term requirements (shared progression, one shared vehicle per region [superseded in M3.1.2 by the shared fleet], spawn rules, passengers, police, connectivity, performance) recorded in `PROJECT_PLAN.md`; none implemented here.
- Global `world.time` replaced by one host-owned `clock` per region (+ `calendar`); rules in CODEBASE_MAP §7. Protocol 4 / mod 0.3.1 (M3 builds are refused).
- Client sleep is a validated request (`sleep` proposal, deduplicated by id); host catch-up with natural hourly ticks when it shares the region.
- Performance: compiled accessors, event-driven sleep hooks, cached lookups, throttled overlay, configurable `World.ClockRefreshSeconds` (default 10 s), in-game cost/bandwidth counters in `WORLD_STATS`.

### Verified offline
- Build 0 errors / 0 warnings. `ProtocolTests` 17/17, `SyncTests` 18/18, `WorldTests` 30/30, `RedirectTest` 3/3, `launcher-test.ps1` 21/21.
- Offline probe (not Unity): clock math 0.064 µs/frame, 0 GCs; 33 B per clock delta, one per 10 s per occupied region.

### Not verified (TESTING §7)
- Everything in-game: region detection, adopt on arrival, client sleep request + host catch-up, isolation between regions, reconnect restore, logged update cost.

### Known limitations / blockers
- **Global calendar vs. regional clocks (design decision needed):** day/week, rent, bank interest and daily events advance only from the **host's** clock (its own region's hours, its own sleep, or a client sleep in the host's region). Hours that pass or are slept in a region the host is not in do not advance shared progression. Changing this needs an explicit rule (e.g. which region's midnight advances the shared calendar) and touches unverified economy code → not forced in M3.1.
- The client's own hourly ticks still run locally on its sandbox copy (not persisted, not shared).
- A region with time locked by the game (`ProgressTime=None`, e.g. Haunted Mansion) publishes rate 0; entering players still adopt its hour.
- Catch-up needs `DayNightTime` to tick; otherwise fallback direct write (ticks suppressed, `stepFallbacks` counted).
- Registry (all region clocks) lives in memory for the host session; host quit → region times restart from the host's save time.

## M3 — Shared world foundation & independent regions — **tested in-game by the user (networking + global time OK); superseded by M3.1 for time**, 2026-11-10

### Verified findings (IL, read-only Cecil inspection; details CODEBASE_MAP §3.9, §3.12)
- Travel = `GameManager.Select<Map>` → `CurrentLocation` + full save → reload `MainScene` (Single) → `GameManager.Start` loads the region scene additively and spawns the player. The local player is destroyed and recreated each trip; no original travel code was changed.
- `CurrentLocation`/`GameManager.currentLoc` is a reliable gameplay region id when cross-checked with the loaded additive scene (0 Hideout/`PlayerHideout`, 3 AutoShop/`Auto Shop`, 99 MadisonSt/`MadisonSt`, …). The M2 scene key stays the avatar-visibility rule.
- Time of day lives in Enviro (`internalHour`); the game itself restores it with `SetInternalTimeOfDay` on load. Hour changes drive per-hour/per-day gameplay ticks in `DayNightTime` → backward corrections must suppress one tick.

### Decisions
- Design requirements recorded in `PROJECT_PLAN.md` ("Confirmed multiplayer design").
- Minimal state layer (CODEBASE_MAP §7): host-only commits with revisions and an epoch per host start, snapshot on (re)connect, ordered deltas, gap/epoch → resync, client proposals validated + acknowledged by the host with per-instance duplicate protection. Player-specific (`region`), region-specific (`lastVisit`, retained while empty) and session (`world.time`) scopes.
- First real property: **time of day** (+ day/week). Host authoritative; client follows through the game's own `SetInternalTimeOfDay`, blending small offsets, snapping large ones, never applying while the host clock is unavailable/locked or while the client sleeps.
- No new persistence: the registry is in memory; the host's normal game save stays the only persistent owner (time already saved by the game). Client sandbox unchanged.
- Region simulation ownership model defined (host if present, else first client present, else frozen) and logged; not used for simulation yet.

### Verified offline
- Build 0 errors / 0 warnings (plugin, launcher, 5 test programs).
- `ProtocolTests` 16/16 (incl. M2 client rejected, world state over real UDP: join snapshot, proposal ack, duplicate, rejection, reconnect resync); `SyncTests` 18/18; `WorldTests` 18/18; `RedirectTest` 3/3; `launcher-test.ps1` 21/21.

### Not verified (needs the user's in-game run, TESTING §6)
- Region detection and proposals in the real game; independent travel with the connection kept; time sync smoothness, day rollover and sleep behaviour; reconnect restore.

### Known limitations / risks
- Client sleeping does not advance shared time (client clock returns to the host's). Host sleep is followed.
- While the client's clock is corrected, its own `DayNightTime` hour ticks (rent timer, daily events) still run locally against its sandbox state; they are not shared yet (shared money/progress is a later milestone).
- A large forward snap counts as one hour tick on the client (same as the game's own load). Haunted Mansion and other `ProgressTime=None` states keep a local clock.
- The registry is lost when the host quits (no session file by design in M3).

### Next (recommended)
User runs TESTING §6. Do not start M4 without approval.

## M2 — Remote player rendering & movement sync — **accepted by user (in-game, 2026-11-10)**

### M1 in-game evidence (user run 2026-11-09, logs `20261110-001135_host_ffb81b59`, `20261110-001200_client_6fe338e5`)
Both instances connected (`HANDSHAKE_OK` both sides), client `REDIRECT patched 13/13`, `VERIFY … (inside sandbox)`, `SAVE_GUARD_ACTIVE`, 100+ `BLOCKED_WRITE PlayerPrefs.*` (settings keys), clean `RemoteConnectionClose` on exit, no exceptions in client `unity.log`. M1 accepted by the user.

### Decisions
- **Model:** the game's associate thief `MainScene:Codename/anim` (legacy `Animation`: Idle/Walk/Run/Sneaking; 7 skinned meshes, Mixamo rig fully inside the subtree). Verified offline with UnityPy (read-only, scratchpad venv; no assets copied). Found at runtime via `Resources.FindObjectsOfTypeAll<Animation>()` by clip set; cloned under an inactive holder (no `Awake`/`OnEnable`), stripped to Transform/Animation/renderers, untagged, `DontDestroyOnLoad`. Fallback (only if no model found for 15 s): Unity built-in capsule without collider, logged as `AVATAR_FALLBACK`.
- **No second PlayerScript.** Local player read-only via reflection.
- **Protocol 2** (see CODEBASE_MAP §6): 29-byte `PlayerState` on a Sequenced channel at 20 Hz; reliable `SceneInfo`; M1 handshake unchanged except version numbers (0.2.0 / 2), so M1 and M2 builds refuse each other.
- **Scene gating:** scene key = sorted names of loaded scenes; avatar shown only when both keys match; otherwise `REMOTE_VIEW OtherScene` in log/overlay.
- **Animation:** Idle (< 0.2 m/s), Walk, Run (running flag or speed between walk/run reference), Sneaking (crouch; frozen pose when not moving); clip speed scaled by speed / the game's own `moveSpeed/runSpeed/crouchSpeed`. Avatar hidden while the remote is in a vehicle or hiding spot (vehicle sync is M5).
- **LAN (opt-in, untested):** ini `Role`, `BindAddress`, `HostAddress`, `SessionKey`; non-loopback addresses refused without a key. Default remains loopback-only. No NAT traversal/relay/public server.

### Verified offline
- Build 0 errors / 0 warnings (plugin, launcher, 4 test programs).
- `TS2MP.ProtocolTests` 14/14 (12 M1 regression + PlayerState/SceneInfo exchange over real UDP + v1 client rejected).
- `TS2MP.SyncTests` 18/18 (codec, yaw quantization, validation, stale/duplicate/wrap, interpolation midpoint, shortest yaw, hold, bounded extrapolation, teleport/gap snap, sender restart, frame-rate independence, jitter monotonicity, visibility matrix).
- `TS2MP.RedirectTest` 3/3, `launcher-test.ps1` 21/21 (15 M1 + 6 LAN-config cases).

### Not verified (needs the user's in-game run)
- Template is found at runtime and renders correctly (materials, scale, facing — `Avatar.YawOffsetDegrees` config exists in case the model faces backwards).
- Feet-position offset (avatar may float/sink if `CC.bounds` differs from the visual ground contact).
- Scene key equality when both players are in the same map; behaviour across map changes.
- Actual traffic (logged every 30 s in `LATENCY … traffic out/in`), smoothness, CPU cost. LAN on two PCs.

### Known limitations
- Remote player invisible while driving or hiding (no vehicle/hiding replication yet). No carry/tool/hand animations; no jump/climb/lean animation (no matching clips on the model).
- The associate model is the accomplice character, not the protagonist (protagonist model only exists in menu/intro scenes without run/crouch clips).
- If the remote is in another scene, nothing is shown (by design for M2).

### Next (recommended)
User runs `docs/TESTING.md` §5 (M2 checklist) and sends logs + screenshots. Then M3 (first world-interaction slice). Do not start M3 without approval.

## M1 — Launcher, BepInEx bootstrap, local handshake, save protection — **accepted by user (in-game run 2026-11-09)**, 2026-11-09

### Decisions
- Separate repo `D:\TS2-Multiplayer`. Docs moved out of the game folder; `PROJECT_PLAN.md` now at `docs/PROJECT_PLAN.md` (matches AGENTS/CLAUDE references). Game folder keeps a pointer `CLAUDE.md`.
- Toolchain: Windows' built-in .NET Framework `csc` (C# 5). No .NET SDK, no ILSpy installed (not needed for M1).
- Loader: BepInEx **5.4.23.5** win x64 (Unity Mono), pinned + SHA-256 in `tools/common.ps1`. Installed into the game folder.
- Transport: **LiteNetLib 1.3.1 `net471`** (2.x only ships netstandard2.1/net8, unusable on Unity 2020.3 Mono). UDP bound to `127.0.0.1` only.
- Role assignment: launcher-side, under a named mutex `Local\TS2MP.Launcher`, using `session.state` (PID + process start time to defeat PID reuse). The game receives its role via command-line arguments; the plugin is inert without them (normal single-player unaffected apart from BepInEx loading).
- Save ownership: **host** = real save folder, unchanged behaviour. **Client** = all 13 `persistentDataPath` callers transpiled to `<data>\client-sandbox` (seeded read-only from the real folder at client start) + guards. Fail-closed: client quits if the redirect cannot be verified.
- Handshake: client sends `Hello` (magic, protocol, mod version, game version = `Application.version`, session, instance) as connection data; host validates and replies `Welcome` (ReliableOrdered). Mismatches are fatal (no retry); `SessionFull` and transport failures retry every 3 s.

### Verified (offline, no game started)
- Build: plugin, launcher, tests compile with 0 warnings / 0 errors.
- `TS2MP.ProtocolTests.exe`: 12/12 PASS (handshake, 6 reject codes, session full, client-before-host, host restart + auto-reconnect, client restart, port in use).
- `TS2MP.RedirectTest.exe`: 3/3 PASS on the real game IL (13/13 callers found; rewrite removes every `persistentDataPath` call; critical methods covered).
- `tests/launcher-test.ps1` (fake game exe): 15/15 PASS (host/client/full, restart rules, unmanaged instance refused, simultaneous launches → one host + one client, config errors, verified backup, test saves untouched).

### Not verified (needs the user's in-game run)
- BepInEx 5.4.23.5 actually loads in this build; plugin `Awake` runs before the game's first `InitializePrefs.Reinitialize` (runtime check covers the opposite case by quitting).
- Harmony applies the transpilers and File/PlayerPrefs prefixes under Unity Mono (cannot be tested outside Unity: .NET Framework refuses to JIT methods calling Unity internal calls).
- Two real processes connect and handshake; Steam emulator tolerates two processes; BepInEx `LogOutput.log` sharing between two instances.

### Remaining risks
- Client PlayerPrefs `DeleteKey/DeleteAll/Save` and Unity's native screen-setting writes are internal calls → cannot be blocked; client may still change shared registry settings (resolution/window mode). Not save data.
- Client settings changes (graphics/keybinds/profile choice) are not persisted and not visible to the client itself (Set* is blocked, Get*(key,default) not shadowed).
- If the game ever relaunches itself through Steam, the arguments are lost; launcher reports "exited within 5 s".

### Next (recommended)
User runs `docs/TESTING.md` §4 (M1 manual checklist). If PASS → M2 (remote player presence). Do not start M2 without approval.

## M0 — Reconnaissance & codebase mapping — **completed (research only)**, 2026-11-09
M0 blockers 1–4 were resolved by the M1 authorization (use existing install; separate repo; doc path fixed; tools as needed).

No game files, saves, or settings were modified. Nothing was installed. No mod code was written.

### Verified
- Unity **2020.3.33f1**, **Mono** runtime, .NET 4.x API (`mscorlib 4.0`) → BepInEx **5.x (x64, Mono)** + HarmonyX fits this runtime class (compatibility not yet proven *in game*).
- No mod loader installed. No mod source code present. The repository root is the game folder; not a git repo.
- Game logic is in `Assembly-CSharp.dll`, global namespace. Main nodes: `PlayerScript`, `GameManager`, `Inventory`, `StoryManager`, `SaveGame`, `CarController`, `AI`/`PolicemanAI`/`Police_Manager` (see `CODEBASE_MAP.md`).
- Choke points that fit host authority: `StoryManager.AdvanceStory()`, `PlayerScript.StartPoliceChase(int,AI)`/`StopPoliceChase()`, `CarController.EnterVehicle()/ExitVehicle()`, `Door.Use()`, `Pickupable.PickUp()`, `SaveGame.SaveGameNewSystem(bool,float)`, `FBPP.Save()`.
- Strong single-player assumptions: one `PlayerScript PS` cached per NPC/door/car/pickup; 326 `Find*` call sites; money is a raw field (`PlayerScript.moneyAm`) written from ~40 methods.
- NPCs use A* `RichAI` + legacy `Animation`; vehicles use `Rigidbody` + 4 `WheelCollider`s.
- Saves: FileBasedPrefs under `persistentDataPath`, 5 profile files, automatic backup copies, `AutoSaveData=false`. Profile index is stored in PlayerPrefs (registry).
- No game save folder, Player.log, or PlayerPrefs registry key exists for this Windows user yet → **the game has not been run under this account**, or it writes elsewhere (U).

### Hypotheses (to validate in M1/M2)
- BepInEx 5 loads and Harmony patches apply on this build.
- Two Unity processes run concurrently (user-reported; not observed by me).
- Player 2 can be shown with the driver model in `CarController.tpp_character_anim` or an NPC model with legacy clips.
- Hooking `AdvanceStory` on the client and forwarding it to the host can replicate story progress without duplicate rewards (needs per-call idempotency IDs).

### Unknowns
- Exact meaning of `1.27c` (likely bundleVersion).
- Whether `Force Single Instance` is set (the user's report suggests not).
- Whether a full third-person player mesh exists; what `MainMenu.ActivateCharacterSelect` selects.
- How unique world objects can be identified: scene objects have no persistent id component (`Door_ID` is empty; `ItemID.item_ID` is a type id). Candidate: scene name + hierarchy path + spawn position.
- Exact SPrefs key layout (needs decompilation of `SaveGame`/`StoryManager`).

### Blockers / decisions for the user
1. **Install provenance (blocks M1 per AGENTS.md).** The folder is an AnkerGames repack with a Steam emulator (`steam_emu.ini`, `steam_api64.rne`). AGENTS.md requires that the launcher "invoke the legitimate installed game normally" with "no DRM/Steam bypasses". I did not touch the emulator. Development and testing should move to a legitimate Steam install of App 1332720 before M1. Paths, save locations, and `SteamAPI.RestartAppIfNecessary` behavior (it relaunches through Steam when the exe is started directly) will then need re-verification.
2. `PROJECT_PLAN.md` sits in the repo root, while `AGENTS.md`/`CLAUDE.md` reference `docs/PROJECT_PLAN.md`. Approve moving it, or fixing the references.
3. Tooling: full decompilation needs ILSpy/`ilspycmd` (requires a .NET SDK). Approval needed before installing.
4. The repo root is the game folder. Recommend a separate source repo (e.g. `D:\TS2MP\`) so mod code is never mixed with game binaries, with git initialized there.

### Next (recommended)
M1 — minimal launcher plus a BepInEx bootstrap plugin (host/client role via a lock file or named mutex, local UDP handshake, per-instance logs), after blocker 1 is resolved and saves are backed up per `TESTING.md`.
