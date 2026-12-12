# W11 — Native Entity Synchronization Rewrite (0.38.0) — execution plan

Status: **IN PROGRESS.** W10.3, W10.4, W10.5, W10.6 and W11 stay OPEN until the real two-PC acceptance (TESTING §80) passes.

## 1. Baseline audit (0.37.6, repository + logs)
Logs available on this PC: client 0.37.6 `%LOCALAPPDATA%\TS2MP\logs\20261212-165933_game_13920\plugin.log` (pid 13920, P2, Madison,
16:03-16:09). The host log of that run is NOT on this PC (only the client side is cited below).

| # | Evidence (client log) | Architectural root cause in 0.37.x (file / method) |
|---|---|---|
| A1 | `NPCAUTH ... owner P2 gen 2` 16:06:13 → `owner P1 gen 3` 16:06:21 → `owner P2 gen 4` 16:09:25: three simulation transfers in 3.5 min | `NpcAuthorityRules.Frozen` = Paused / Down / Busy and `!RemoteFresh` (snapshot older than 1 s) with a 1 s hold (`NpcAuthoritySync.HostDecide`). Every pause menu, caught screen or 1 s snapshot gap moves the whole region's simulation. A transfer is a host commit both PCs act on independently: no release by the old simulator, no final state. |
| A2 | 16:09:25 takeover → 16:09:26 `PURSUIT police call by 'NPC' (1 star): original StartPoliceChase` → `POLICE_INCIDENT open #1 P2` while P1 was being arrested | `NpcSync.SetMode` calls `ClearActors()` on every mode change: the NPC's engagement with P1 is dropped, the new simulator resumes `calling_cops` from the 1 Hz `NpcBehaviour` and the original call hits the NEW simulator's own player. Engagement is not part of the transferred state. |
| A3 | `first states of P1 applied to 4 NPC(s)` at observer start; resync only via unreliable 1 Hz full states | No complete baseline. Late join = "unreliable full state on the next heartbeat"; `NpcBehaviour` (decision state) separately at 1 Hz; events (knockouts, ragdolls, police) as per-message side channels with no common ordering. |
| A4 | (design) `ObserverRules.Release`: no state for 8 s → observed NPCs handed back to the observer's own original AI | Packet loss / a stalled sender silently creates a second authoritative simulation (forbidden by W11 §3). |
| A5 | `POLICECOPY car of P1's incident #1 shown (original prefab, scripts stripped)` | Police of the other player = stripped copies (`PoliceReplica`): no collider owner, no minimap, no interaction, no perception. Same for traffic (`TrafficSync` copies; own fleet parked with `MoveCarToPool`). |
| A6 | `SYNC_DIAG ENTITY Resident ... originals 32 registered 94` and SELFTEST PASS for the whole run | Self-tests compared registry entries and packets, not the state of the actual native entities (the W11 brief's §8 failure). |
| A7 | (design) `NpcAuthoritySync`, `NpcSync`, `TrafficSync`, `PoliceIncidents`, `PoliceReplica`, `HitRouter`, `EntityDiag`, `NpcHearSync` | Seven independent writers with their own ids (census hash, entity ledger, incident id, traffic owner epoch), their own resync paths and message types (24-36): no single entity identity / lifecycle / ordering. |

## 2. Original game architecture (reverse engineered, Assembly-CSharp 1.27c via Mono.Cecil IL dump in the session scratchpad;
decompiled code never enters the repository)
- **Residents** (`AI`, 100 in MainScene + region scenes): scene objects; A* `RichAI agent`; legacy `Animation NPCAnim`;
  `AI.Update` = sensor pulses (RangeSensor 0.25 s while `isOnPossesionRange` IL_0091..IL_00c8, RaySensor 0.05 s within
  `PlayerScript.detectDistance` IL_01a3..IL_0201), decisions, presentation block IL_257c..IL_278c (spotted / highlight / minimap
  Size / exclamation sprite), knockdown freeze IL_2f18..IL_2f8f. Callbacks `Player_Is_Seen / Player_Lost / Player_In/Out_Hear_Range`,
  `HeardSoundAction(Vector3,bool,float)`, `FallAsleep(float,bool)`, coroutine `Delayed_Police_Call` → `PlayerScript.StartPoliceChase(int, AI)`.
  One bound player: `AI.player` / `PS` (FindGameObjectWithTag "Player").
- **Pedestrians** (`SidewalkAI`, MadisonSt 6 / Hillville 4): scene objects placed by `SidewalkSpawner.<Start>d__3`; `OnEnable` IL_0012 binds
  one PS; `isCar` / `carScript` = the driver of a traffic car (same class).
- **Traffic** (TurnTheGameOn `AITrafficController.Instance`): fixed route fleets (`AITrafficWaypointRoute.Start` IL_0023 →
  `SpawnTrafficVehicles` instantiates `spawnTrafficVehicles[]` in array order and `RegisterCar`; MadisonSt 4 cars, `usePooling` false) or pooled
  (`SpawnTraffic` → `GetCarFromPool` → `EnableCar`, `MoveCarToPool`). Cars are driven by WheelColliders from native lists
  (`Set_IsDrivingArray` IL_0000..IL_02e9: motor / brake / steer), `AITrafficCar.StopDriving` / `DisableAIProcessing` (`Set_CanProcess`).
- **Police**: `Police_Manager` per scene bound to the local `PlayerScript`; `Activate_Chase(int, AI, bool)`, `AddNewStar`, `End_Chase`;
  prefabs stored inactive (`SpawnNewPoliceCar` Instantiate → `SetActive(true)` IL_00bb / IL_010f); `CopCar.Awake` binds PS / GM, sets
  `GM.was_police_stealth`, plays the siren; `CopCar.OnEnable` → `StartCheckOut`; `PolicemanAI.OnEnable` binds PS, starts
  `ShowIconColor` (0.5 s → `minimapItem.IconColor = minimapColor`) and adds itself to `PS.PoliceManager.spawned_policemen` (IL_0134);
  `PolicemanAI.Update` IL_0052..IL_00a0: minimap `Size` 8 while `highlight.highlighted` (not in hard mode) else 0; `HighlightMe` sets the
  highlight for 60 s. `HelicopterAI.Start` / `Update`.
- **Single-player assumptions** that multiplayer must bridge: one PS per NPC class; police per local player; `timeScale 0` on the pause
  menu / caught screen (`DeathSync`, `LifeBits.Paused / Down`) stops that PC's simulation; NPC state is never saved (reload = scene + hour).

## 3. New architecture: Native Entity Replication (NER)
One replication system for every NPC category, built on the ORIGINAL entities of both PCs (no copies, no stripped prefabs).
- **Identity**: `NerKey` = kind + 32-bit id. Scene entities: census path hash (residents, dogs, pedestrians), route path hash + spawn
  index (fixed-fleet traffic). Dynamic entities (police, pooled traffic): `owner slot << 24 | serial`. Every entity carries a
  **life generation** (u16, +1 per (re)spawn) - stale states / events of an older life are refused.
- **Simulation ownership**: per entity. Region entities (residents, dogs, pedestrians, traffic) belong to the **region lease** holder; pursuit
  entities (officers, police cars, helicopter) to the PC whose original `Police_Manager` spawned them (the pursuit target's PC - the only PC
  where the original police code can target that player, IL: `PolicemanAI.OnEnable` IL_0012 / IL_0134).
- **Region lease** (host coordinates, `NerLeaseBook`): first present player gets it and keeps it while present; a transfer happens only when
  the holder leaves / disconnects / is loading, or stays frozen (pause / caught) for `FrozenGraceSeconds`; a stale snapshot alone never
  transfers. Transfer = **Revoke → Release → Grant**: the holder switches its region entities to observed, sends a FINAL BASELINE and a
  release; only then the host grants the next epoch (timeout: holder gone). At no time do two PCs simulate the same entity.
- **Baseline**: complete, consistent snapshot of every entity a PC owns in a region (identity, life, kind, variant, pose, animation +
  normalized time, persistent flags, decision state, engagement), reliable ordered on the entity channel, tagged with the owner's event
  sequence. Sent on region entry of the other player, on request, after every grant / release.
- **Events** (reliable ordered, same channel, per-owner sequence): spawn, despawn, knockout, wake, ragdoll, alert, police call, engagement.
  The receiver buffers events until its baseline is applied, drops those already contained in it (seq ≤ baseline seq), applies the rest
  in order; a sequence gap = resync request (never local simulation).
- **State stream** (unreliable, MTU-bounded parts of the existing `SnapshotParts` planner): change-based, adaptive rate by distance to the
  other player (10 / 4 / 1 Hz), owner timestamps; receiver = timestamped interpolation 100 ms behind (`NerInterp`), snap on large error.
- **Actions** (non-owner → owner, reliable): perception (seen / lost / hear with the perceiving PC's gate inputs), heard sound, knockout,
  ragdoll hit, vehicle impulse. The owner runs the ORIGINAL method on its native entity; the outcome replicates as event + state.
- **Consequences** (owner → engaged player's PC, reliable): police call, taser, spotted, detection, seen flags - executed there with the
  original `PlayerScript` methods.
- **Observed mode** (non-owner, original object): decision code gated by one prefix per class, presentation driven by the stream
  (original Animation clips, original minimap / alert indicator rules, siren), colliders kept, rigidbodies kinematic.
- **Starvation** never releases an entity to local AI: it keeps the last state and asks for a baseline.
- **World-state integration**: doors / locks / windows / loot stay with `WorldObjectSync` / `WorldLootSync`; NER only provides the NPC
  owner to the host's region-object book (`Objects.NpcOwner`) and to `WorldObjectSync.AllowReset`; region entry waits for the WOBJ region
  to be ready (`WorldObjectSync` "region ready") before NPC interactions are enabled.

## 4. Phases (dependency order)
1. Investigate + plan (this document). **done**
2. Shared core `src/Shared/Ner*.cs` (keys, codecs, lease book, receiver stream, interpolation, rates, call gate) + `tests/W11Tests.cs`
   over real LiteNetLib (late join, loss / reorder, transfers, gaps, two owners, stale lives).
3. Plugin hub `NerWorld` (transport, lease client/host, baseline / events / state, actions, diagnostics, entity self-test on real objects)
   + residents / dogs adapter (observed mode, perception, consequences, engagement in the baseline).
4. Pedestrians + traffic (native fleet observed, pooled cars from the observer's own pool, drivers).
5. Police (pursuit lifecycle, native observed police entities, arrest cleanup, merged vehicle pursuit via the kept `PursuitTracker`).
6. Legacy removal (files, message types 24-36, tests) + integration fixes; protocol 58, mod 0.38.0.
7. Runtime validation attempt (two local instances) + docs + release.

## 5. Risks / blockers
- Gameplay can only be proven on two real game instances; automated suites prove codecs, ordering, transfer and rules, not Unity behaviour.
- `AI.Update` layout transpiler (IL_257c..IL_278c) is version-bound to 1.27c (refuses to install otherwise - logged).
- Police perceiving a non-target player: the original officer can only chase its own PC's player; a sighting of the other player
  starts THAT player's own pursuit on its PC (explicit pursuit targets), it does not retarget the officer.

## 6. Phase log
- Phase 1 (2026-12-12): baseline audit A1-A7 from the 0.37.6 client log + code; IL facts §2 (police spawn / marker, traffic drive /
  stop, sensor pulses) re-verified on a fresh Cecil dump.
- Phase 2 (2026-12-12): `src/Shared/Ner.cs` + `NerModel.cs`, protocol 58 / 0.38.0, `SessionNode.ChannelEntity` 3; legacy shared models
  removed (`NpcState`, `NpcAuthority`, `NpcHearing`, `ActorEvents`, `Police`, `Entities`, `TrafficFleet`, `WorldConsequences`;
  `WantedHudRules` + `PoliceCallGate` moved to `Wanted.cs`). `tests/W11Tests.cs` 12/12 over real LiteNetLib incl. 0.37.6 negative
  controls (lease flapping 6 transfers -> 0, engagement lost on takeover, starvation fallback). Commit bff4de2.
- Phase 3 (2026-12-12): plugin hub `NerWorld` (lease host + view, revoke / release / grant, baselines, ordered events derived from
  state transitions, adaptive stream, interpolation in LateUpdate, actions / consequences, recovery gate in `Plugin`, in-game
  SELFTEST on the real natives), `NerCore` (entity / adapter contract), `NerResidents` (0.37.6 mechanics on NER: transpiler,
  refused decision points -> actions, remote context -> consequences, engagement persisted in the state and restored at a
  takeover, observer sensor pulses / indicator / knockdown), `NerPolice` local pursuit lifecycle (ported from PoliceIncidents,
  wire part retired), `src/Shared/NerRules.cs`. Order change (stated): ALL legacy plugin entity writers were removed in this
  phase (NpcWorld, NpcSync*, NpcAuthoritySync, NpcHearSync, PoliceIncidents, PoliceReplica, TrafficSync, HitRouter, EntityDiag)
  so that every later phase compiles and no legacy writer runs next to NER; pedestrians / traffic / police entities stay per PC
  until phases 4-5. Integration: DeathSync / WantedShare -> NerPolice, PursuitGuard -> NerWorld.Replaying +
  NerResidents.RoutesCall, WorldItemSync dog meat -> NerWorld.IsObserved, WorldObjectSync relock -> lease holder, LifeSync
  "w9hear" refused (bridge retired), F10 self-test -> NerWorld. W11Tests 13/13 (112 original members + 8 IL facts incl. the
  AI.Update anchors IL_257c..IL_278c). Old suites that test removed code are removed in phase 6.
- Phase 4 (2026-12-12): `NerPedestrians` (original SidewalkAI observed: Update + decision points gated, RichAI off, stream pose +
  original clip, marker rules IL_00ae / IL_0e5f / IL_0b57 as `NerPedestrianRules`; ragdoll = original ActivateRagdoll on the hitter's
  PC + replay in the `NerHits` scope on the other PC, Ragdoll / Despawn events or a Ragdoll action to the simulator) and `NerTraffic`
  (route fleets by route path + rank, pooled cars from the observer's OWN pool the way GetCarFromPool takes one; observer stops the
  car through the controller - StopDriving would teleport it with goToStartOnStop - kinematic, MovePosition / MoveRotation with
  pitch / roll in the state; drivers gated; observer pooled spawning skipped, observed cars never pooled; takeover routes to the
  nearest waypoint ahead with the ChangeToRouteWaypoint setters; impacts of the driven car on an observed car -> Impulse action,
  finite-mass share on the original rigidbody + original PlayAngry). Hub: `Ensure` lets an adapter create a regional dynamic native
  (pooled traffic); `NerHits` replay scope (StartPoliceChase / Update_Last_Location skipped only inside a ragdoll replay). Driver
  concern marker (`SidewalkNPCDetect`) stays per PC by design (perceives / reports only that PC's own player). INCOMPLETE (IL
  evidence in NerPedestrians.cs): pedestrians perceive only the simulating PC's player. W11Tests 14/14 (180 members + 13 IL facts).
- Phase 5 (2026-12-12): `NerPolice.Replication` - pursuit entities owned by the spawning PC (PolicemanAI.OnEnable / CopCar.Awake /
  HelicopterAI.Start postfixes register + Spawn event with the complete record; original Destroy -> Despawn). Observer: the ORIGINAL
  prefab from its own Police_Manager (policeWoman, PoliceCar, helicopter, CopCar.Policeman) instantiated under an inactive holder,
  registered observed (RichAI off) before activation, so Awake / OnEnable / Start / Update and every decision entry point of
  PolicemanAI / CopCar / HelicopterAI are skipped for it (no local pursuit lists, no was_police_stealth); presentation: pose (+ tilt),
  original clip, siren + 0.35 s light alternation, minimap colour / size rules, rotor; cleared when the owner leaves the region.
  Officer ragdoll: own officer = original + Ragdoll event; observed officer = bridge mirroring IL_0000..IL_00a2 (the original
  dereferences the gated PS and MyCar without null checks) + this PC's PolicemanKilled for its own hit + Ragdoll action; owner replays
  the original in the NerHits scope (PolicemanKilled added to it). Fix: a pooled car taken over from the other PC is included in the
  new simulator's baselines. W11Tests 14/14 (229 members + 16 IL facts).
- Phase 6 (2026-12-12): legacy suites of the replaced 0.37.x writers removed (NpcTransportTests + Legacy0371, W103Tests + Legacy0372,
  W104Legacy0373, npc-transport / w103 / w104 negative scripts); W10 / W104 / W105 / W106 / W91 keep only the cases of systems that
  still exist (pursuit merge + attribution, call gate, wanted HUD, minimap, marking, dogs, cameras, associates, police IL) and their
  source facts now point at the NER files; the W10 reflection audit (every Fast.Getter / AccessTools.Method against the real
  assembly) runs over NerResidents / NerPedestrians / NerTraffic / NerPolice*. Version pins 58 / 0.38.0 everywhere. Found while
  porting the CallOffPolice fact: `CodenameAI.CallOffPolice` uses `FindGameObjectWithTag("Policeman" / "PoliceCar")` (IL_001c /
  IL_005d) - observed police copies are untagged so it always finds this PC's own officer; `PoliceCarRaycast` (catches the local
  player) is disabled on observed copies. W11Tests 14/14 (229 members + 17 IL facts); full `tools\build.ps1 -Test`: ALL 67 SUITES PASSED (904 cases).
- Phase 7 (2026-12-12): runtime validation on two game instances NOT run by Claude (needs interactive F8 / F10 hosting, saves and
  region travel in the real game; gameplay QA is manual by project rule) - TESTING §80 two-PC checklist written. Docs: PROGRESS,
  CODEBASE_MAP §49, README 0.38.0. `tools\build.ps1 -Test -Release`: ALL 67 SUITES PASSED, `TS2-Multiplayer-0.38.0.zip` sha256
  20637858d58277c1fc463ccc382abf77b9bcc3addf1ba998877019d3e6a8d309 (plugin 344fc488...); 0.37.6 release untouched.
