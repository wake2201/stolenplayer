# W10 — Full NPC, police and world AI synchronization (0.37.0, protocol 51)

Architect prompt 2026-12-10. Baseline 0.36.6 / protocol 50 (commit 9a9fcc9). Release target 0.37.0.
Execution: phased consolidated milestone (AGENTS.md). No pause between phases, no push, no install, no Codex / agents.

## 0. Baseline audit (evidence)

Supplied logs (`LogOutput(5)` / `(6)` were not found under these names; the 0.36.6 session of 2026-12-10 21:34 is
`C:\Users\wake\Downloads\LogOutput.log` = host P1 pid 17108, `D:\Thief Simulator 2\BepInEx\LogOutput.log` = client P2
pid 17852, both `mod=0.36.6 protocol=50`).

| Report | Evidence | Root cause (original IL, 1.27c) |
|---|---|---|
| Wrong minimap symbols ($, car, garage) | host + client: `LABELS minimap arrow ... created from the original NPC item on 'garage icon (no NPC item loaded)'` | `PlayerLabels.FindTemplate` fell back to ANY `bl_MiniMapItem` with an icon (garage, loot `$` = `GameManager.lootMarkerIcon`) when no resident item was loaded. |
| P2 icon missing on the host | `LABELS no original NPC minimap item in this scene to copy: no blip`; resident items copied while not spotted | `AI.Update` IL_274e..IL_277b writes `minimapItem.Size = 8` only while `AI.spotted`, else `0`: a copy of an unspotted resident item has size 0 (invisible); scenes without residents produced no blip at all. |
| Host icon oversized on P2 | template fields copied wholesale (Size / OffScreenSize of whatever item was found, e.g. garage `Size` 20+ = ctor default 20) | same fallback; the original resident arrow is `GameManager.newNPCicon` (AI.Start IL_00f6..IL_010c) at Size 8. |
| Police remain after arrest, tase respawned players | `PURSUIT 1 officer(s) ... marked stale ... until the original return-to-car removes them`, `all stale officers gone ... 16 s / 27 s after the respawn` | W9.3.3 retirement waits 6-30 s (out of sight) before the original arrival step; officers keep walking/re-engaging until then. |
| Discovery / marking of residents | no `KNOW ... routine` line in either log (no `AI.DiscoverHabit` ran in the session) | Not reproducible offline. Original gate (PlayerScript.Update IL_3dbe..IL_3fee): drone off, PMB enabled, no call, no keyfob, no EnterWindowInfo, radial menu closed, timeScale > 0, `alphaInteractPrompts.alpha < 0.2`, ray `SpotNPCMaskActual` within `noticeDist` hits tag `NPC` + `AI`, `markingSkill`, `!block_habit_learning`, `!feel_asleep`, `mark_npc` pressed. The mod writes `alphaInteractPrompts = 1` while its passenger hint is shown (VehicleSync.LateUpdate) - the only mod write found; the W10 NPC observer mode would additionally have broken `spotted` / highlight / arrow size on the observer (those are computed in `AI.Update`). A mark diagnostic (`MARK`) records which gate fails at the next QA. |
| Planning mode must be personal | no mod code touches `PlanningMode`; `spotted` / highlight / `PlanningMode` are computed per PC from the LOCAL player (AI.Update IL_257c..IL_2790, PlanningMode.Update IL_0000..IL_0103) | Shared today only through shared knowledge (routines). W10 keeps them local on both PCs, including NPCs simulated by the other PC (observer presentation shim). |

Original architecture discovered (all 1.27c IL, `Assembly-CSharp.dll`, read with Mono.Cecil):

- **Residents, dogs, jail guards are ONE class `AI`** (`isDog`, `isJailMan`); `DogAI` / `GuardAI` have no scene
  instance. Movement: `RichAI agent` (A*); animation: legacy `Animation NPCAnim` + clip-name fields; sight: SensorToolkit
  `RaySensor ray_sensor` aimed by `LookAt ray_look_at`, events `Player_Is_Seen` / `Player_Lost` (scene UnityEvents, no IL
  caller); hearing: `RangeSensor hearingSensor` + `HeardSoundAction(Vector3, bool, float)` (position based). `AI.Update`
  (5152 IL instructions) reads `AI.player` (11 sites) and 30 `PlayerScript` members; the actor-dependent ones are
  `isHiding, isMoving, is_in_vehicle, isInside, isOnPossesion, isInPossesionRange, isHitByLight, illegal, wasSeenIllegal,
  isPoliceChase, isSeenByNPC, closeUp, current_vehicle_running, makeFootsteps, extraNoiseWeight, detectDistance,
  shoes_itemID, torch`; player-side effects are the calls `StartPoliceChase`, `GetTazed`, `PlaySpotted`, `Detection`,
  `MakeNoise`, `AlertNPCsOnPossesion`.
- **Doors used by NPCs:** `AI.OnTriggerEnter` (tags Door / LockedDoorNPC / ...) -> `Door.OpenDoorNPC`,
  `Door.ResetLock`, `CloseAfterNPC` coroutine -> `CloseDoorNPC`.
- **Police:** one `Police_Manager` per scene bound to the local `PlayerScript`; `Activate_Chase` (only if
  `!PS.isPoliceChase`) -> `SpawnPoliceSimple` -> coroutine `SpawnDelayPolice` (its only coroutine) -> `Instantiate(PoliceCar)`
  at the closest `policeSpawns`, `CopCar.Policeman = policeWoman`, `spawned_cars.Add`; `AddNewStar` (cap 2) ->
  `SpawnNewPoliceCar`; 3 stars -> helicopter instance; `One_Police_Less` -> `End_Chase` at 0 stars. Officers:
  `PolicemanAI`, `spawned_policemen`; taser `PlayerScript.GetTazed` -> `GameManager.GotCaught`.
- **Associate:** `CodenameAI` (`PlayerScript.codenameAI`), hire `PlayerScript.InviteThief` (cost
  `GameManager.inviteAssociateCost`, maps MadisonSt / Warehouse / Hillville / BankScene / Forestside Resort / Museum, appears
  at a random `policeSpawns` point), commands `CodenameAI.EnableMode("lockpick" | "heavy" | "mark" | "police" | "sendOff")`
  from `AssociateButton.PointerClick`, `actionsLeft` + `CheckActionsLeft`, `CallOffPolice` (requires the caller's
  `isPoliceChase` and `!isSeenByNPC`), mark mode -> `CheckActiveAIs` / `AI.DiscoverHabit`.
- **Minimap:** `bl_MiniMapItem` (`Icon`, `Size`, `IconColor`, `OffScreen*`), `CreateIcon` instantiates the item prefab
  under `bl_MiniMap.IconsParent`; resident arrow sprite = `GameManager.newNPCicon`.

## 1. Architecture

**A. Regional NPC authority** (`src/Shared/NpcAuthority.cs`, `src/Plugin/NpcAuthoritySync.cs`). Host-committed region
record `w10auth` (Region scope, arg = region): authority slot + generation. Rule: P1 when present and not locally paused,
else P2 when present and not paused, else unchanged (never a paused-only handover); different regions = each its own.
Membership comes from the existing W4.2B region record (`wrgn` Members / Away), pause from the snapshot `LifeBits.Paused`.
Generation increments on every change; every NPC packet carries it; older generations are dropped.

**B. Stable identities** (`NpcIds`): scene AIs (residents, dogs, jail guards) = FNV hash of the scene path of the AI
GameObject (same scheme as the W1 census; duplicates in one scene are refused and logged). Dynamic police entities =
(incident id, member index) assigned by the PC that spawned them.

**C. Resident state** (`src/Shared/NpcState.cs` codec, `src/Plugin/NpcSync.cs`): the authority streams per NPC position
(16-bit quantized region-local), yaw, current dominant legacy clip (name hash), flags (active, renderers, zzz, exclamation,
armed weapon, pepper spray, sees player, escaping, alerted) and `peace_amount`, change-detected; 10 Hz while moving,
1 Hz heartbeat when still, unreliable sequenced, batched per region. Observer mode on the other PC: `AI.Update` skipped,
`RichAI` disabled, pose interpolated, clip cross-faded on the original `Animation`, original `OnTriggerEnter` door use
suppressed (the authority's door use is committed through WorldObjectSync as `NpcSet`). A local presentation shim keeps
the ORIGINAL per-player state of `AI.Update` IL_257c..IL_2790 (spotted / highlight / arrow size 8 or 0 / arrow colour from
`peace_amount`) for the local player, so marking and planning stay personal and working.

**D. Actor-specific perception** (`src/Plugin/NpcPerception.cs`). Each PC sends its local player's perception state (the
actor-dependent `PlayerScript` fields above, ~5 Hz + on change). On the authority every resident has an engaged actor
(local by default). A resident becomes engaged with the remote actor when the remote PC's ORIGINAL sensor (still running on
its observer copy) reports `Player_Is_Seen` / hearing for its own player, or the remote actor is the nearest present actor
while the resident is calm. While engaged with the remote actor, the authority runs the ORIGINAL `AI.Update` with
`AI.player` = remote avatar and the actor fields swapped to the remote values (restored in a finalizer); the player-side
calls made inside (`StartPoliceChase`, `GetTazed`, `PlaySpotted`, `Detection`, `MakeNoise`, `AlertNPCsOnPossesion`) are
routed to the engaged actor's PC, where the original method runs for that player. Engagement is sticky until the resident
is calm again. Noise: `HeardSoundAction(position)` events from either PC are applied by the authority (replaces the W9.1
host relay for regions with an authority).

**E. Police incidents** (`src/Shared/Police.cs`, `src/Plugin/PoliceIncidents.cs`). One incident per wanted player:
id (host-unique), target slot, region, generation, stars, state Active / Ending / Terminated. The original police AI of an
incident runs on the TARGET's PC (its `Police_Manager` is bound to that player by the original code: movement, chase,
taser and arrest are original and can only act on the right actor). The other PC shows the incident's officers and cars as
kinematic copies of the original prefabs (`Police_Manager.PoliceCar` / `policeWoman`) driven by unreliable snapshots,
without AI, sensors or arrest logic. Arrest = immediate termination on the target's PC: incident Terminated (generation
invalid), `StopAllCoroutines` on its `Police_Manager` (only `SpawnDelayPolice`), every officer / car / helicopter of the
incident destroyed and removed from `spawned_policemen` / `spawned_cars`, chase state cleared - before the caught screen
can be left; the despawn is replicated (reliable) and late packets of that incident are refused. Other incidents, jail
guards, residents and the scene templates are never touched. Shared vehicle: the W9.1 same-car rule stays (raise to the
highest level, never add); each player keeps its own incident.

**F. Pause.** Authority skips a locally paused PC (caught screen, pause menu, sleep presentation) when the other player
is present, so the living player's world keeps running; the original local `Time.timeScale = 0` is untouched.

## 2. Phases (dependency order)

| # | Phase | Acceptance | Status |
|---|---|---|---|
| 1 | Minimap player arrow repair | sprite only `GameManager.newNPCicon`, Size 8 (original NPC arrow), own item per marker, slot colours, never another icon, rebuilt per scene | AUTOMATED TESTS PASSED |
| 2 | Discovery diagnostics + planning isolation | `MARK` diagnostic of the original gates (the passenger hint already forces the prompt alpha only while shown - verified, unchanged); planning/spotted stay local (tests) | AUTOMATED TESTS PASSED |
| 3 | Police incident core + immediate arrest cleanup | incident book (host), generations, Terminated refuses late packets, arrest removes the incident's entities at once, no 6-30 s retirement | AUTOMATED TESTS PASSED |
| 4 | Regional NPC authority + identities | `w10auth` record, P1-first / pause-aware / generation, stale rejection, identity table with duplicate refusal | AUTOMATED TESTS PASSED |
| 5 | Resident / dog / jail guard state sync + observer mode | stream codec, observer apply, presentation shim, door use routed, authority transfer keeps pose | AUTOMATED TESTS PASSED |
| 6 | Actor perception + hearing + consequence routing | engaged actor, field swap, remote sightings / noise, routed police call / taser / spotted | AUTOMATED TESTS PASSED |
| 7 | Police entity replication | officer / car / helicopter copies on the other PC, despawn on Terminated, no AI on copies | AUTOMATED TESTS PASSED |
| 8 | Dogs + Dog Meat, associate, cameras | authority-only meat consumption, associate hire once + shared actions + routed commands, camera detection per actor audit | PARTIAL (associate sharing INCOMPLETE) |
| 9 | Respawn / pause integration, docs, release 0.37.0 | respawn avoids a pursued teammate, full test run, docs, release ZIP + SHA-256 | AUTOMATED TESTS PASSED |

## 3. Risks / limits (kept current)

- No in-game run is possible offline: every phase ends at AUTOMATED TESTS PASSED, never RUNTIME VERIFIED.
- `AI.Update` is one 5152-instruction method; the observer must skip it entirely (no partial execution).
- Sensor events are scene UnityEvents; whether they keep firing on an observer copy (whose `Update` is skipped) depends on
  SensorToolkit running its own pulse - verified at the next QA via `NPCPERC` counters.

## 4. Phase log

(appended per phase)
- **Phase 1 (minimap).** `PlayerLabels`: template search + fallback removed; sprite = `GameManager.newNPCicon`, Size and
  OffScreenSize 8, circle area / main point off, layout-only fields from a loaded resident item (remembered across
  scenes), no sprite -> no blip (logged). W933Tests 12 updated intentionally (it asserted the removed template search).
  W10Tests 01-02. Hot path unchanged (one transform write per frame while shown).
- **Phase 2 (discovery / planning).** `MarkDiag` (read-only): on the original `mark_npc` press it evaluates the original
  gates in IL order and logs the first failing one or the original discovery (`KnowledgeSync.DiscoverCalls`). Planning
  mode, spotted and highlight are verified per-PC original code (W10Tests 05 scans the mod: nothing drives PlanningMode,
  only the phase-5 observer shim may write `spotted`). `NpcWorld` hub wired in `Plugin.cs`. W10Tests 03-05.
  Root cause of the reported regression: NOT ESTABLISHED offline (no discovery attempt reached the original method in the
  supplied logs); the next QA log names the failing gate.
- **Phase 3 (police incidents).** `Shared/Police.cs` (IncidentBook: one active incident per player, generation per change,
  final idempotent termination, remote Apply refusing stale / after-termination / older-sequence packets, bounded memory;
  PoliceRules; codec MsgType 24, 17 B reliable). `Plugin/PoliceIncidents.cs`: Activate_Chase / AddNewStar / End_Chase /
  HelicopterAI.Start hooks, 1 Hz list scan while active; at the FIRST GotCaught of an episode (DeathSync prefix) the
  incident is terminated in the same frame: epoch++ (pending SpawnDelayPolice / PolicemanKilledResponse steps refused
  via MoveNext prefix), incident officers (MyCar = incident car or registered during the incident) / cars / helicopter
  unregistered + destroyed, spawnedCopsAmount 0, spawnedHeli false, termination sent; End_Chase refused while the arrest
  is pending (no escape credit). Intentional test changes: W933Tests 11 and W9Tests 21 (guard assertion) (they pinned
  the removed W9.3.3 6 s / 30 s retirement, `PursuitRules.Retire` deleted). Officers present before the incident opened,
  jail guards and the other player's incident are never removed. W10Tests 06-11.
- **Phase 4 (NPC authority).** `Shared/NpcAuthority.cs` (record owner + generation + WOBJ region epoch, 6 B; Choose:
  lowest present running member, frozen = Paused / Down / Busy skipped, all frozen keeps the owner; 1 s hysteresis;
  Accept = committed owner + committed generation). `Plugin/NpcAuthoritySync.cs`: the host decides per region every
  0.25 s from the WOBJ region record membership and both PCs' life bits, commits "w9npcA" (Session, arg = region) via
  CommitW9 on change; both PCs read their region's record (IsAuthority / Generation / Accept). Identities: reused from
  the WOBJ census (`WorldCensus.Npc(ns, hash)`, scene + path + occurrence hash, ambiguous duplicates refused). W10Tests 12-14.
- **Phase 5 (NPC state + observer).** `Shared/NpcState.cs` (24 B entries, 13 B header, MsgType 25 unreliable, change
  detection 2 cm / 0.5 deg / clip / flags / peace, 1 s heartbeat, FNV clip hash, frame-rate independent blend with 4 m
  snap, wrap-aware sequence filter per authority generation). `Plugin/NpcSync.cs`: authority streams census AIs
  (residents / dogs / jail guards); observer: AI.Update transpiled (verified anchors IL_257c / IL_278c, the only try/catch
  is at IL_029f..IL_02ee) - observed AIs run only the original per-player presentation block (spotted / highlight /
  PlaySpotted / minimap arrow 8 / 0 / exclamation sprite) and return; RichAI disabled, pose blended, same clip
  cross-faded, flags + peace written to the original fields; decision entry points (sensors, hearing, break-in, police
  calls, alerts, FallAsleep, DogSmellMeat, StartPoliceChase from an observed AI) refused; OnTriggerEnter kept (doors /
  lights), ResetLock only on the W10 authority (WorldObjectSync.AllowReset, host RegionStateBook.NpcOwner). Handover:
  RichAI re-enabled + original Teleport at the NPC's position. Intentional test change: W42BTests (AllowReset string).
  Limitations (documented, not hidden): one-shot NPC sounds (voices, footsteps, barks) and warning texts are not
  replicated to the observer; the observer-side event refusals become routed consequences in phase 6. W10Tests 15-18.
- **Phase 6 (actor perception).** `Shared/ActorEvents.cs` (MsgType 26 ActorEvent 29 B, 27 ActorConsequence 14 B, both
  reliable; first actor stays engaged, release after 5 s calm or actor gone). `Plugin/NpcSync.Actors.cs`: observer
  forwards refused sensor callbacks / HeardSoundAction / FallAsleep of observed AIs; authority applies the same original
  method (perception only for the engaged actor; noise / knock-out position-based, one reaction); an NPC engaged with the
  remote player runs its original AI.Update in the remote context (AI.player = remote avatar; is_in_vehicle / isHiding /
  isMoving from the snapshot; isSeenByNPC / wasSeenIllegal / was_seen_stealth captured + restored, finalizer); its
  StartPoliceChase / GetTazed / PlaySpotted / Detection and Police_Manager location / house calls are routed to the
  engaged player's PC and executed there with the original method. Local sensor callbacks are ignored while engaged with
  the remote player. The W9.1 NpcHearSync bridge stays (it replays only reactions that really happened; refused observer
  reactions are forwarded instead, so no duplicate). Limitations: other PlayerScript inputs of AI.Update (illegal, closeUp,
  torch, vehicle, inventory distances) use the simulating PC's values in the remote context; ThiefRating counters.
  W10Tests 19-21.
- **Phase 7 (police copies).** `Plugin/PoliceReplica.cs` + `PoliceReplicaRules` (Police.cs): the target's PC streams its
  incident's officers (pose + PolicemanAI.anim clip), cars (pose + siren) and helicopter (MsgType 28, NpcState layout,
  entity id = incident sequence + index). The other PC instantiates the SAME original prefabs of its own Police_Manager
  under an inactive holder, strips every game / pathfinding script (never acts, never registers, never perceives /
  tasers), makes rigidbodies kinematic, activates; copies follow the stream and are destroyed at once when the incident
  is terminated in the book, after 2.5 s unseen, on region change / disconnect. Only the sender's ACTIVE incident is
  accepted (late packets of a terminated incident never respawn copies). Limitations: officer / car one-shot sounds other
  than the siren are not replicated; copies have no minimap icon. W10Tests 22-23.
- **Phase 8 (dogs / meat / cameras / associate).** Dogs and jail guards are census AIs (same class `AI`, `isDog` /
  `isJailMan`): one simulation via phases 4-6. Dog Meat: `WorldItemSync.DogSmellPrefix` refuses the consume claim for an
  observed dog (only the authority's dog can claim; the W9.3.3 host consume transaction keeps dog vs pickup exclusive).
  Cameras: audit only - detection is per PC against its own player by construction (`SecurityCamera.Update` reads the
  local PlayerScript), sweep sync never writes disables. Police copies are untagged (original code finds police by tag,
  e.g. `CodenameAI.CallOffPolice`). **Associate: INCOMPLETE** - the original associate (CodenameAI) is a per-PC companion
  of its hirer (local PS, local action points, call-off on the hirer's own incident - verified by IL test); hire-once,
  shared action points and commands from both players need a replicated associate + command routing that was not built
  in this milestone (no partial / fake version shipped). W10Tests 24-26.
- **Phase 9 (integration).** Respawn never next to a pursued teammate (`TeammateState.Pursued` from the snapshot's
  Pursuit bit); pause / caught screen: the frozen PC hands the NPC simulation to the running player (authority rules), the
  caught player's pursuit ends at the arrest; W10 never changes `timeScale`. Versions 0.37.0 / protocol 51 (pins in all
  suites + package test). Docs: README, LIESMICH, PROGRESS, PROJECT_PLAN, CODEBASE_MAP §42, TESTING §73, game atlas 06 / 10.
  `.\tools\build.ps1 -Test -Release`: ALL 63 SUITES PASSED (1121 PASS lines, W10 29/29, package OK);
  `build/release/TS2-Multiplayer-0.37.0.zip` sha256 `7944ff82a760bccdafbc9428ffe392a89239ca102bbb119f1c789b9d6c59ad25`
  (27 files, plugin `e3fb9ed5…`), verified with sha256sum + certutil and the `.sha256` file; all 435 previously released
  files byte-identical. W10Tests 27-29.
- **Milestone status: PARTIAL** (associate sharing INCOMPLETE, discovery root cause pending the `MARK` log); everything
  else IMPLEMENTED BUT UNVERIFIED, pending two-PC QA (TESTING §73).
