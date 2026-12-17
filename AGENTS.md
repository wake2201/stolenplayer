# AGENTS.md — Thief Simulator 2 Multiplayer

## Purpose and precedence
This file defines the shared engineering rules for this repository. **Claude Code is the primary C# / Unity developer and project coordinator** under the user's direction; its additional instructions are in `CLAUDE.md`. **Codex is an optional secondary developer and reviewer** (see "Responsibility and editing discipline"). This assignment (user decision, 2026-12-17, handover at `c32b4e3` / 0.38.4-QA3) supersedes the Codex-primary assignment of `55cd87c`. Read `docs/PROJECT_PLAN.md` for scope, milestone gates, and open decisions.

If a task conflicts with these rules or lacks necessary evidence, stop and explain the conflict. Never invent game APIs, verified results, file paths, or successful tests.

## Project target
Build a **two-player cooperative mod for Thief Simulator 2** on Windows. Player 2 must eventually be able to perform genuine in-game actions and advance the original missions; the host and client must agree on mission progress and relevant world state. Vehicles, NPCs, police, items, economy, scenes, and persistence must be handled as validated milestones—not assumed to work.

Favor original game systems and animation/assets rather than recreations. Do not modify or distribute proprietary game binaries/assets. Verify licenses before copying third-party code.

## Permanent rules (every milestone)
**1. Preserve original game code.** Never modify the original game's source, binaries, assemblies, or assets unless a specific technical necessity is established **and** the user explicitly approves it. Prefer, in order: BepInEx plugins, narrowly scoped Harmony runtime patches (only when technically necessary), the game's own public/internal APIs, existing game assets loaded at runtime, small compatibility adapters inside the mod. Do not rewrite or replace original systems (movement, animation, physics, AI, missions), patch assemblies on disk, make destructive changes to the installation, or change game behaviour unrelated to the current milestone. If on-disk modification becomes unavoidable: explain why and **stop for user approval**.

**2. Mod performance.** Minimize the overhead *our* mod adds (CPU, frame time, allocations/GC, bandwidth, memory, main-thread work, Harmony patch cost, logging, scene transitions). Do not spend time optimizing or refactoring the original game's code.
- No `GameObject.Find`/`FindObjectOfType`/scene-wide searches in per-frame paths; cache Unity references and invalidate them on scene changes.
- No allocating LINQ, string formatting, or logging in `Update`/`FixedUpdate` hot paths; logging conditional and rate-limited.
- Cached accessors instead of repeated reflection; no expensive per-frame work without justification; bounded buffers/queues.
- Fixed send rates (not per rendered frame); never transmit unchanged shared state; interpolate frequently updated remote objects; no work for unloaded regions; no blocking file I/O or networking on the main thread.
- **Verification per milestone:** identify the performance-sensitive paths added/changed, measure them where practical, record network traffic and relevant memory/GC behaviour, compare with the previous mod version when meaningful, and report potential FPS impact. **Never claim FPS improvements without real in-game FPS measurements.**

**3. Correct implementation over shortcuts (permanent, 2026-11-11).** Enforceable rules:
- **Original systems first.** Reuse the game's own objects, components, colliders, animations, interaction paths and methods. A replacement (clone, substitute animation, custom key handler, teleport-into-seat) needs a written reason why the original cannot be used **and** user approval.
- **Original calculated state first (W9.3, 2026-12-08).** For synchronized state, transfer what the ORIGINAL code calculated on the simulating PC (e.g. the AudioSource playing / pitch / volume EVP computed, the light state `CarController` chose, the `ImpactDeformable` vertex state) and apply it to the same original objects / components on the other PC with the original methods. No mod-side re-simulation (speed→pitch curves, invented lights, impact replays). Verify which component is actually present and active (scene assets / IL) before hooking it: a Harmony patch that installs proves nothing about the method ever running.
- **No workaround presented as a feature.** An approximation (e.g. a non-solid remote car, a door that never opens, an instant seat teleport) is recorded as `DESIGN COMPROMISE` or `INCOMPLETE` in `docs/PROGRESS.md` and never marked done. A required feature is never removed or downgraded to make a test or milestone pass.
- **Verify, don't recall.** Original behaviour is established from IL/scene data (cite method + IL offsets or asset path) or a user baseline test in unmodified single-player. Unverifiable facts stay `unknown` with a proposed in-game test.
- **Multiplayer may differ internally** (authoritative simulation + local representation) as long as gameplay behaviour and the invariants hold: exactly one simulating instance per car, host-committed shared state, no duplicated rewards/costs/items.
- **Status vocabulary for every subsystem in reports:** `VERIFIED CORRECT` (in-game evidence + code review), `IMPLEMENTED BUT UNVERIFIED`, `INCOMPLETE`, `DEFECTIVE`, `DESIGN COMPROMISE` (state whether necessary/avoidable/unacceptable), `HIGH-RISK`. New code ships as `PENDING MANUAL QA` until the user confirms it in game.
- **Done means:** specified behaviour exists, offline tests pass **and** the user verified it in game. A compiling intermediate architecture is not a completed milestone.
- **Testing boundaries:** do not combine independently risky changes (e.g. collision rewrite + new passenger system + persistence changes) in one untested deployment; stop for user QA when a foundation changes.
- **No unnecessary rewrites:** keep working, verified systems; change them only with evidence of a defect or a requirement they cannot meet. Simple is preferred when it is genuinely correct; fewer lines is not a goal.
- **Never** modify installed game assemblies/assets, never delete or overwrite user saves. **Git:** a completed milestone (green automated tests) is committed LOCALLY without asking (only milestone files, no build artifacts / temp files / local config / secrets, descriptive message); a blocked or failing milestone is not committed as complete; **never** `git push` or any other remote push.

**4. No mod text in the gameplay UI (permanent, user preference 2026-11-11).** The game must feel unmodified. The mod never shows its own notices, toasts, popups, status overlays or debug labels in game (no "Multiplayer: ...", seat/handoff/travel/authority status, implementation-stage hints). Routine multiplayer feedback goes to the BepInEx log only. An invalid or refused interaction does nothing, like the original game; the game's own UI, its original prompts and its original warning texts (e.g. `cant_fast_travel` where the game itself would refuse) stay untouched. Never perform an unsafe operation to avoid an error. A critical unrecoverable failure is logged and handled safely (e.g. fail-closed quit for save protection), never by corrupting data. Diagnostics overlays exist only behind an explicit config switch that is off by default (`Debug.ShowOverlay`). **Exception (N1.2, requested by the user, 2026-11-12):** the multiplayer menu that the player opens with F8 (`src/Plugin/MultiplayerMenu.cs`; Host/Join, connection status and errors in German) — drawn only while the player has it open, never as an unsolicited notice. **Exception (W9 WP6, requested in the W9 milestone prompt, 2026-12-07):** the small heart HUD (`src/Plugin/HeartHud.cs`, config `UI.ShowHearts`, default on): two heart icons beside the original minimap, the next death's bank percentage (`-5%` / `-10%`), a thin regeneration bar and, only with `UI.ShowRegenTime`, the remaining time `mm:ss`; hidden whenever the original minimap is hidden (menus, loading, caught screen, pause). No other text. The W7.2 name tag above the other player (`UI.ShowPlayerNames`, drawn from `Plugin.cs`) stays as approved. Enforced by `tests/InteractionTests.cs` case 15 (source scan: own IMGUI drawing only in `MultiplayerMenu*.cs`, the opt-in overlay / name tag in `Plugin.cs` and the percentage / time labels of `HeartHud.cs`).

## Responsibility and editing discipline
- **Claude Code** owns investigation, design, implementation, verification, documentation and handoff within the approved scope. Start with the current prompt, local Git status, recent commits and the active execution plan. Preserve existing work.
- **Codex** is an optional secondary developer and reviewer. It works only when the user explicitly asks for it: a bounded read-only review (default), a diagnosis, or a specifically delegated implementation task with named files and acceptance criteria. Good review targets are high-risk changes (moving-vehicle collision, seat / handoff races, police replication, travel transactions, persistence, complex hooks). Claude evaluates Codex findings critically and implements accepted changes itself, sequentially, unless the user assigned the implementation to Codex.
- Only **one AI may edit project files at a time**. Never have Claude and Codex edit concurrently. Complete, report and hand off explicitly. No parallel development agents. Subagents, background jobs and external AI reviews require explicit user authorization. Wait for completion before overlapping work.
- For review requests, default to **read-only review**. Report concrete findings by severity with affected files/lines, evidence and minimal proposed fixes. Never rewrite code during review unless explicitly authorized. Scope independent reviews to named files, constraints and questions. The primary developer evaluates findings and implements accepted changes sequentially. No automatic reviews or review loops without new evidence.
- The user/architect approves each new milestone. **One milestone = one implementation prompt = one final report.** Do not start the next milestone without approval.
- **Consolidated milestones (since W7):** a prompt may authorize several work packages at once. Then implement them sequentially without stopping between packages, one descriptive local commit per package, one consolidated release and one final report with one consolidated two-PC QA checklist. Never push; status after offline success is READY FOR MANUAL QA.
- **Phased consolidated milestones (since W9.2):** first write `docs/milestones/<milestone>_EXECUTION_PLAN.md` (baseline audit, architecture, phases in dependency order with acceptance criteria, risks, blockers, phase log). Run every phase as Investigate → Design → Implement → Test → Review → local commit + plan update, then continue directly with the next phase (no pause, no QA request between phases). Finish with a separate integration phase (cross-system review, final full test run on the final tree), one release and one report. Status words: PLANNED / IN PROGRESS / IMPLEMENTED / AUTOMATED TESTS PASSED / RUNTIME VERIFIED / READY FOR TWO-PC QA / BLOCKED / INCOMPLETE; RUNTIME VERIFIED only with real game evidence. Stop early only for save-corruption or destructive-change risk.

## Evidence-first development
- Identify the **actual installed game build**, runtime (Mono/IL2CPP), assembly versions, mod loader, save paths, and compatibility before designing hooks. Earlier internet examples are not proof of compatibility.
- Use `docs/CODEBASE_MAP.md` to locate relevant files and methods. Check the current code and original signatures before editing. Bound searches and decompilation to the implicated systems unless there is a documented reason to broaden inspection.
- Before changing a working system, classify it using rule 3 and record the file, method, evidence and behaviour to preserve. Document the original IL each multiplayer bridge mirrors. If a design assumption fails, record the blocker and evidence and propose a justified alternative for approval.
- Distinguish **verified**, **hypothesis**, **unknown**, and **blocked** in technical notes.
- Do not hardcode game class or method names before verifying them.
- Use host-authoritative shared state, stable object/event identities, clear simulation ownership and reliable, replay-safe/idempotent gameplay events over LiteNetLib.
- Follow the M4.1A region vehicle rule in `docs/PROJECT_PLAN.md`. Two globally unique permanent player cars, at most one per region, inventory follows the car. First host-committed reservation wins, with host priority only on exact ties.
- Keep observed cars solid on the original kinematic objects with EVP paused, original colliders, triggers, doors and seats intact, and host-committed doors (`vdoor`). Preserve W9.3 damage offsets across handovers and reset their generation only on genuine travel resets.
- Keep implementation minimal: no speculative architecture, invented gameplay substitutes, unnecessary dependencies, or giant refactors.

## Safety, launch, and persistence
- Players host or join through F8 in the main menu. Keep `TS2-Multiplayer-Launcher.exe` for local two-instance development tests. Unresolved save loss or file contention risks block release.
- The launcher must invoke the legitimate installed game normally. No DRM/Steam bypasses, account impersonation, credential storage, or automated Steam sign-in.
- “Automatic login” means **automatic host/client connection to our own multiplayer session**, not login to a platform account.
- The user reports that two game instances can already be started manually. Preserve that mechanism until its behavior is verified.
- Do not alter real save files or run potentially destructive multi-instance tests until backup, save-path discovery, and collision risks are addressed. If save isolation is not proven, block risky in-game testing and document it.
- Preserve user files and changes; inspect before editing; do not delete or overwrite without authorization.

## Documentation discipline
- Read `docs/PROGRESS.md` and `docs/TESTING.md` by relevant heading. Update only affected entries and the active phase log. Add documents beyond required plans only for a concrete need.
- Change `docs/PROJECT_PLAN.md` only for approved roadmap or gate decisions. Correct stale `docs/CODEBASE_MAP.md` entries incrementally with verified paths, methods and evidence.
- Record concise status, evidence and blockers in `docs/PROGRESS.md`. Keep reproducible two-PC steps, expected logs and actual outcomes in `docs/TESTING.md`.

## Verification and reporting
- Builds, static checks, isolated unit tests, and log analysis are encouraged. **They do not replace manual in-game testing** by the user on two instances.
- Never mark an in-game test PASS without actual user results or corresponding game-session evidence. Keep untested cases as `NOT TESTED`.
- Prefer concise, structured, per-instance diagnostics; do not emit noisy per-frame logs by default.
- Run applicable builds and checks. Finish each milestone with a compact report covering status, changed files, commands and actual results, performance evidence, a two-PC checklist with PASS / FAIL / NOT TESTED outcomes, outstanding manual QA, risks or blockers and one proposed next step. Stop for user testing and approval.

## Task discipline
- Keep token use proportional. Summarize bounded command output and avoid duplicate reports or unsolicited refactors.
- Prefer direct inspection for gameplay and networking. Use additional skills or plugins only when clearly relevant and available.
- During read-only reviews, inspect only changed or implicated files and relevant integration points. Do not install tools, invoke other agents or modify code.

## Codex operating mode (secondary developer / reviewer)
Unless an explicitly approved task says otherwise:
1. Start from the requested scope, `git log` / `git status` and the active execution plan, not from a full repository reread.
2. Review **only changed or implicated files** and relevant game integration points.
3. Report actionable defects first, ordered by severity, with file / line, evidence and a minimal proposed fix; no generic praise, no unsolicited refactors.
4. Do not install tools, invoke other agents, or modify code as part of a read-only review.
5. For a delegated implementation task, follow every rule in this file (one local commit per package, never push), stay inside the named files and hand back to Claude Code with a compact report.
