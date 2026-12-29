# Builds launcher, plugin and tests with the .NET Framework C# compiler (no .NET SDK needed).
#   tools\build.ps1 [-GamePath <folder>] [-Deploy] [-Test] [-Package] [-Release]
#   -Deploy   copies plugin + LiteNetLib into <game>\BepInEx\plugins\TS2MP\ (requires BepInEx installed)
#   -Package  stages build\test-release\StolenPlayer-v<ver>\ and writes a verified TEST ZIP there (tools\package.ps1)
#   -Test     runs all offline suites (implies -Package: the installer / package tests use the staged test package)
#   -Release  (W9.3.2) after everything else (with -Test: only after all suites passed) writes the published
#             build\release\StolenPlayer-v<ver>.zip + .sha256; refuses if that version was already released
#   -Label    with -Release: StolenPlayer-v<ver>-<Label>.zip (e.g. QA = intermediate QA release of an unfinished milestone)
param([string]$GamePath, [switch]$Deploy, [switch]$Test, [switch]$Package, [switch]$Release, [string]$Label)
. "$PSScriptRoot\common.ps1"

$game    = Resolve-GamePath $GamePath
$managed = Join-Path $game 'Thief Simulator 2_Data\Managed'
$bep     = (Get-BepInExZip).Dir
$core    = Join-Path $bep 'BepInEx\core'
$csc     = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$lnl     = Join-Path $RepoRoot 'lib\LiteNetLib.dll'
$src     = Join-Path $RepoRoot 'src'
$shared  = @(Get-ChildItem "$src\Shared\*.cs" | ForEach-Object FullName)

$outPlugin = Join-Path $BuildDir 'plugin'
$outTests  = Join-Path $BuildDir 'tests'
New-Item -ItemType Directory -Force $outPlugin, $outTests | Out-Null

function Invoke-Csc([string]$name, [string[]]$cscArgs) {
    Write-Host "== csc $name"
    $out = & $csc /nologo /optimize+ /warn:4 /nowarn:1701,1702 @cscArgs 2>&1
    $out | ForEach-Object { Write-Host "   $_" }
    if ($LASTEXITCODE -ne 0) { throw "$name build failed (exit $LASTEXITCODE)" }
    $warn = @($out | Where-Object { $_ -match 'warning CS' }).Count
    Write-Host "   OK ($warn warning(s))"
}

# Plugin: compiled against the game's own Mono class libraries (Unity 2020.3, .NET 4.x profile).
# Embedded: the changelog (What's New screen) and Discord's unmodified white symbol (assets\discord\SOURCE.txt).
$symbol = Join-Path $RepoRoot 'assets\discord\discord-symbol-white.png'
$discordSymbol = if (Test-Path $symbol) { @("/resource:$symbol,TS2MP.discord-symbol.png") } else { Write-Warning 'Discord symbol missing: the buttons show text only'; @() }
Invoke-Csc 'TS2MP.Plugin.dll' (@('/target:library', '/noconfig', '/nostdlib+', "/out:$outPlugin\TS2MP.Plugin.dll",
    "/r:$managed\mscorlib.dll", "/r:$managed\System.dll", "/r:$managed\System.Core.dll",
    "/r:$managed\UnityEngine.dll", "/r:$managed\UnityEngine.CoreModule.dll", "/r:$managed\UnityEngine.IMGUIModule.dll",
    "/r:$managed\UnityEngine.AnimationModule.dll", "/r:$managed\UnityEngine.PhysicsModule.dll", "/r:$managed\UnityEngine.VehiclesModule.dll", "/r:$managed\UnityEngine.InputLegacyModule.dll", "/r:$managed\UnityEngine.TextRenderingModule.dll", "/r:$managed\UnityEngine.UIModule.dll", "/r:$managed\UnityEngine.UnityWebRequestModule.dll", "/r:$managed\UnityEngine.AudioModule.dll", "/r:$managed\UnityEngine.ImageConversionModule.dll",
    "/resource:$RepoRoot\CHANGELOG.md,TS2MP.CHANGELOG.md") + $discordSymbol + @(
    "/r:$core\BepInEx.dll", "/r:$core\0Harmony.dll", "/r:$lnl") + $shared + @(Get-ChildItem "$src\Plugin\*.cs" | ForEach-Object FullName))
Copy-Item $lnl $outPlugin -Force

# 0.1.4 preloader patcher: installs an approved update at the next start. A loaded file is never replaced, so an automatic update needs the
# same updater bytes in both releases: module id and timestamp of the legacy csc are normalized (same sources = same file). A changed
# updater is still safe: that one release is offered as a manual download.
Invoke-Csc 'TS2MP.Updater.dll' @('/target:library', '/noconfig', '/nostdlib+', "/out:$outPlugin\TS2MP.Updater.dll",
    "/r:$managed\mscorlib.dll", "/r:$managed\System.dll", "/r:$managed\System.Core.dll", "/r:$core\BepInEx.dll", "/r:$core\Mono.Cecil.dll",
    "$src\Updater\Updater.cs", "$src\Shared\UpdateInstall.cs")
Add-Type -Path "$core\Mono.Cecil.dll"
$updBytes = New-Object IO.MemoryStream(,[IO.File]::ReadAllBytes("$outPlugin\TS2MP.Updater.dll"))
$updAsm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($updBytes)
$updAsm.MainModule.Mvid = [Guid]'7d1f3a50-5c0b-4e55-9d5e-0b1a4e2f0140'
$updOut = New-Object Mono.Cecil.WriterParameters; $updOut.Timestamp = [uint32]1767225600
$updAsm.Write("$outPlugin\TS2MP.Updater.dll", $updOut); $updAsm.Dispose()

# Developer launcher (local two-instance tests; not part of the player release): plain .NET Framework 4.x console exe,
# shares join-code / address validation with the plugin (src\Shared\JoinAuth.cs has no LiteNetLib dependency).
Invoke-Csc 'TS2-Multiplayer-Launcher.exe' @('/target:exe', '/platform:anycpu', "/out:$BuildDir\TS2-Multiplayer-Launcher.exe",
    "$src\Launcher\Launcher.cs", "$src\Shared\JoinAuth.cs", "$src\Shared\ReleaseVersion.cs")

# Tests (offline). Each entry: exe name, test source.
$suites = @(
    @('TS2MP.ProtocolTests', 'ProtocolTests.cs', 'protocol tests'),
    @('TS2MP.SyncTests', 'SyncTests.cs', 'sync tests'),
    @('TS2MP.WorldTests', 'WorldTests.cs', 'world tests'),
    @('TS2MP.VehicleTests', 'VehicleTests.cs', 'vehicle tests'),
    @('TS2MP.TravelTests', 'TravelTests.cs', 'travel tests'),
    @('TS2MP.HandoffTests', 'HandoffTests.cs', 'handoff tests (M4.2.2)'),
    @('TS2MP.PassengerTests', 'PassengerTests.cs', 'passenger tests (M4.3)'),
    @('TS2MP.InteractionTests', 'InteractionTests.cs', 'interaction tests (M4.3.1)'),
    @('TS2MP.CarBoxTests', 'CarBoxTests.cs', 'carbox tests (M4.3.2b)'),
    @('TS2MP.Player2Tests', 'Player2Tests.cs', 'player2 tests (M4.3.3)'),
    @('TS2MP.Player2LifecycleTests', 'Player2LifecycleTests.cs', 'player2 lifecycle integration tests (M4.3.3 hotfix, message sequencing)'),
    @('TS2MP.JointTravelTests', 'JointTravelTests.cs', 'joint travel tests (M4.3 Phase B)'),
    @('TS2MP.WorldIdentityTests', 'WorldIdentityTests.cs', 'world identity tests (M5 W1)'),
    @('TS2MP.WorldMirrorTests', 'WorldMirrorTests.cs', 'world-key mirror tests (M5 W2)'),
    @('TS2MP.W3Tests', 'W3Tests.cs', 'shared locker / dropped items / gear tests (M5 W3)'),
    @('TS2MP.DurabilityTests', 'DurabilityTests.cs', 'storage durability tests (M5 W3.4)'),
    @('TS2MP.WorldLootTests', 'WorldLootTests.cs', 'shared world loot tests (M5 W4.1)'),
    @('TS2MP.NetAuthTests', 'NetAuthTests.cs', 'direct connect / join-code auth tests (N1)'),
    @('TS2MP.LifecycleTests', 'LifecycleTests.cs', 'F8 session lifecycle / host gate / ClientReady / save isolation rules (N1.2)'),
    @('TS2MP.W42Tests', 'W42Tests.cs', 'host campaign bootstrap / Player-2 spawn (W4.2 Phase A)'),
    @('TS2MP.W42BTests', 'W42BTests.cs', 'shared doors / locks / windows, region epochs, initialization, reservations (W4.2B)'),
    @('TS2MP.W42CTests', 'W42CTests.cs', 'shared furniture, Hillville + hideout regions, incremental page cache (W4.2C Phase B)'),
    @('TS2MP.WalletTests', 'WalletTests.cs', 'shared money balance + world money / unique valuables (W4.1B)'),
    @('TS2MP.V161Tests', 'V161Tests.cs', 'v0.16.1 two-PC QA fixes: no duplicate loot, original join loading screen, host-checkpoint spawn'),
    @('TS2MP.W42DTests', 'W42DTests.cs', 'W4.2D cross-region loot: host scene-file catalogs (real game files), cabinets, keys, parcels'),
    @('TS2MP.H1Tests', 'H1Tests.cs', 'H1 heavy objects: host lease, simultaneous pickup, drop relocation, disconnect, region transitions'),
    @('TS2MP.H2Tests', 'H2Tests.cs', 'H2 shared heavy vehicle cargo: load / unload by both players, capacity, travel, persistence, isolation'),
    @('TS2MP.V12Tests', 'V12Tests.cs', 'V1.2 shared Shadowhawk purchase / unlock, hideout presentation, Auto Shop travel-only proxy'),
    @('TS2MP.W1Tests', 'W1Tests.cs', 'W1 shared hideout: garage / additions / repairs / wallpapers purchases, coordinated original rebuild, persistence'),
    @('TS2MP.V14Tests', 'V14Tests.cs', 'V1.4 hideout parking layout: both cars separated and identical on both PCs, proxies, arrival orders, persistence'),
    @('TS2MP.S1Tests', 'S1Tests.cs', 'S1 shared sleep control: both sleeper roles, cancellation ownership, completion, regions, simultaneous, busy retry, reconnect'),
    @('TS2MP.H3Tests', 'H3Tests.cs', 'H3 heavy sale integrity (double / concurrent / stale / replayed sales, Player 1/2, cargo, undo, reconnect) + Ranger rear hatch door sync'),
    @('TS2MP.W2ATests', 'W2ATests.cs', 'W2A shared destructibles: House 102 barrier stages, furniture, exactly-once, concurrent / stale hits, late join, reload, mission objects'),
    @('TS2MP.W2BTests', 'W2BTests.cs', 'W2B shared parcel codes / story clues / parcel lockers: both players, first story note, maps + reloads, duplicates, hack, loot once'),
    @('TS2MP.W6ATests', 'W6ATests.cs', 'W6A shared story foundation: note_103 / story14 by both players, exactly once, concurrent / replayed, prerequisites, host-only start effects, save / reload / reconnect, note visibility'),
    @('TS2MP.W6A1Tests', 'W6A1Tests.cs', 'W6A.1 public F8 menu vs developer F10 menu: hotkeys, join routing, developer gating, test-copy isolation + reset, story catalog 0..80, step application, regressions'),
    @('TS2MP.W6A2Tests', 'W6A2Tests.cs', 'W6A.2 developer join without a code (real loopback handshakes, no bypass of F8 hosts), own menu pointer + cursor restore, story list rows'),
    @('TS2MP.W6A3Tests', 'W6A3Tests.cs', 'W6A.3 isolated story-test startup: free-mode genuine save / copy, fresh story seed via the original new game, invalid seeds, story14 + note_103, failure / retry, host readiness, no genuine writes, F8 unchanged'),
    @('TS2MP.W6A4Tests', 'W6A4Tests.cs', 'W6A.4 story-test prerequisites (drone, camera module, Player-2 copy), test-session Player-2 spawn beside the host, scenario check ordering + gate, rejoin, reset'),
    @('TS2MP.W6A5Tests', 'W6A5Tests.cs', 'W6A.5 story-test join deadlock: real-log reproduction (note_103 holder inactive in the original asset), story actions as diagnostics, one readiness state, join before / after host ready, permanent ScenarioInvalid, drone grant once, regressions'),
    @('TS2MP.W6BTests', 'W6BTests.cs', 'W6B drone flight presentation (body stays, drone separate), shared permanent camera disables + Player-2 story14 via the host original, cooperative story call'),
    @('TS2MP.W6B2Tests', 'W6B2Tests.cs', 'W6B.2 mission-box unpacking exactly once: host consumes the box record, host original SpawnItem creates the contents once, P2 never spawns, replays / races / reloads / validation'),
    @('TS2MP.W6B3Tests', 'W6B3Tests.cs', 'W6B.3 shared mission-box contents (one host world item, either player claims once) + cooperative story tasks 110 plant / 105 photo + story16 Blackbay sale: exactly once, refusals, checkpoint rollback'),
    @('TS2MP.W6B4Tests', 'W6B4Tests.cs', 'W6B.4 shared original story calls (stable identity, one answer, finish, no replay, reused call objects) + mission minimap blips'),
    @('TS2MP.W6C1Tests', 'W6C1Tests.cs', 'W6C.1 multiplayer death / arrest: caught-screen Respawn via the original hideout transition (no checkpoint reload), Go to Jail saves first, in-session loads refused, idempotent choices, no story / box / contents rollback, host story hold after its scene load'),
    @('TS2MP.W7Tests', 'W7Tests.cs', 'W7 cooperative in-place respawn (teammate / own region checkpoints / original spawn, bounded validated search), life state + lean on the 36 B player snapshot, respawn snap, jail-slot ownership'),
    @('TS2MP.W72Tests', 'W72Tests.cs', 'W7.2 personal save rollback (checkpoint / XP codecs, rollback plan: own net change undone, shared moves kept), Player-2 book v6 exactly-once rollback, death menu + pause rules, cargo scale, respawn repair glue'),
    @('TS2MP.W721Tests', 'W721Tests.cs', 'W7.2.1 connection hotfix: host bind 27960 + local receive probe + listen status, bind failure, client NoResponse / rejection classification, late host, HostNotReady, wrong code, version mismatch, F8 / F10, cancel, socket release + restart, reconnect, five-case diagnosis (one-way relay, host poll stall, verdicts)'),
    @('TS2MP.W93Tests', 'W93Tests.cs', 'W9.3 complete vehicle state: snapshot audio block + lights, revving sends, observer mirror on original EVP sources, one-shot events (codec, dedup, expiry, limiter, capture + replay glue), ImpactDeformable deformation book with genuine-reset generations'),
    @('TS2MP.W111Tests', 'W111Tests.cs', 'W11.1 NER stabilization: observed-resident navigation gate + original visibility (LOD / at work), simulator LOD for both players, fleet identity, baseline binding, vehicle presentation error, native police star writers (0.38.0 failures as negative controls, original IL via Mono.Cecil)'),
    @('TS2MP.W112Tests', 'W112Tests.cs', 'W11.2 dynamic NPC targeting, instant events: routines UI refresh / join replay / latency, shared NPC marking (0.38.1 failures as negative controls, original IL via Mono.Cecil)'),
    @('TS2MP.W114Tests', 'W114Tests*.cs', 'W11.4 complete gameplay replication + vehicle stability: adapter lifecycle / readiness (0.38.3 police init NRE as negative control), vehicle authority + physics, vehicle categories, world-object adapters, sleep gas / NPC equipment, encounter sources, gamertag, shop transactions (original IL via Mono.Cecil)'),
    @('TS2MP.W117Tests', 'W117Tests*.cs', 'W11.7 (0.1.4) cooperative Jail attempts, penalty-free Jail deaths (five logged transactions), update check, package verification, installation and rollback'),
    @('TS2MP.W118Tests', 'W118Tests*.cs', 'W11.8 (0.1.8) crouched carry, menus without a pause, vehicle theft, workshop, jewelry'),
    @('TS2MP.W119Tests', 'W119Tests*.cs', '0.1.9 shop refresh, keypad and weld locks, mailbox cameras, gas between players, caught camera, parked vans'),
    @('TS2MP.WhatsNewTests', 'WhatsNewTests.cs', 'What''s New screen: release notes, once per version, opening rule, embedded files; Discord link; F8 controls'),
    @('TS2MP.V0115Tests', 'V0115Tests.cs', '0.1.15 shared heist plans (either player acquires, one charge, repair, reconnect; seven heists from the scene files) + creature adapter constructed in the game Mono runtime (original IL via Mono.Cecil)'),
    @('TS2MP.V0111Tests', 'V0111Tests*.cs', '0.1.11 skill purchase transaction, cooperative heists, region-entry stars, arrival position, NPC recovery, log audit; 0.1.12 shared getaway cars'),
    @('TS2MP.V0110Tests', 'V0110Tests*.cs', '0.1.10 performance: transport flush, single-pass census, mission catalogue, menu layout, send schedule, allocations'),
    @('TS2MP.W116Tests', 'W116Tests*.cs', 'W11.6 (0.1.3) full campaign mission parity and gameplay integrity: stage coverage table, host-validated Player-2 triggers, jail life-cycle, shop transactions, practice locks, excavation, HellNeighbour availability, stolen vehicles (original IL via Mono.Cecil)'),
    @('TS2MP.W115Tests', 'W115Tests*.cs', 'W11.5 (0.1.2) campaign progression + multiplayer integrity: prologue starter car / Player-2 starter items, first hideout journey, shared mission items, heavy cargo sale integrity, wanted-poster recognition, cooperative jail mission, jail recapture, hearts audit (original IL via Mono.Cecil)'),
    @('TS2MP.W113Tests', 'W113Tests.cs', 'W11.3 wanted state, independent police + respawn integrity: encounter / pursuit generations, consequence stamps, remote police isolation, NPC encounter owners, escalation memory (0.38.2 failures as negative controls, original IL via Mono.Cecil)'),
    @('TS2MP.W11Tests', 'W11Tests.cs', 'W11 native entity replication over REAL LiteNetLib: region lease (0.37.6 flapping reproduced), revoke / release / grant handshake without dual simulators, engagement across takeover, late-join baseline + buffered ordered events, MTU-bounded state stream, gaps / overflow -> resync, interpolation, rates, codecs, cost (original IL via Mono.Cecil)'),
    @('TS2MP.W106Tests', 'W106Tests.cs', 'W10.6 kept parts after the W11 rewrite: police call gate, versions'),
    @('TS2MP.W105Tests', 'W105Tests.cs', 'W10.5 kept parts after the W11 rewrite: personal wanted status on the wire, versions'),
    @('TS2MP.W104Tests', 'W104Tests.cs', 'W10.4 kept parts after the W11 rewrite: independent pursuit records, retired message ids, versions'),
    @('TS2MP.W10Tests', 'W10Tests*.cs', 'W10 kept parts after the W11 rewrite: minimap arrow, mark diagnostics + personal planning, police IL, dogs, cameras, associates, respawn while pursued, police car IL, marking gate'),
    @('TS2MP.W935Tests', 'W935Tests.cs', 'W9.3.5 F8 connection hotfix: address / adapter classification (Cloudflare WARP exit, VPN, LAN, same PC), invitation codec + manual override, no-reply diagnosis, prologue gate (HostInPrologue), real UDP joins over 127.0.0.1 and this PC''s LAN address, F10 regression, unreachable / wrong code / reconnect'),
    @('TS2MP.W934Tests', 'W934Tests.cs', 'W9.3.4 mission completion, shared notifications, knowledge and F8 connection hotfix: join-code UI (fit, copy read-back, paste, validation), nonce lifecycle, mission-object authorization, mission completion on both PCs, original notifications, shared hint markers / discoveries (original IL via Mono.Cecil)'),
    @('TS2MP.W933Tests', 'W933Tests.cs', 'W9.3.3 shared missions, police cleanup and UI hotfix: thrown Dog Meat as a shared world item (place / dog claim), shared HellNeighbour missions + original mission stars, shared routines + RobTips, ended-pursuit officer retirement, name tag camera + minimap arrow, death penalty audit (original IL via Mono.Cecil)'),
    @('TS2MP.W932Tests', 'W932Tests.cs', 'W9.3.2 gameplay sync hotfix: passenger entry, personal wanted state, orphan loot diamonds, world-item motion + shared drone drops, Dog Meat throw, security-camera sweep, jail placement, load episodes, death region, release packaging (original IL via Mono.Cecil)'),
    @('TS2MP.W931Tests', 'W931Tests.cs', 'W9.3.1 client crash fix + developer menu: load lifecycle gate + markers + breadcrumbs, ImpactDeformable apply rules, host developer test options (codec, presets, seed / refill, Welcome trailer), story selector glue'),
    @('TS2MP.W92Tests', 'W92Tests.cs', 'W9.2 core gameplay finalization: one shared progression (XP / level / points / skills / upgrades, host transactions, mirror, migration), economy, hearts / HUD, drone, vehicles, jail, wanted'),
    @('TS2MP.W91Tests', 'W91Tests.cs', 'W9.1 critical repair: penalty sequence + economy QA, shared cooperative XP (ledger, keys, delivery, codecs, glue), Continue label, spray / gas snap, stale officers, passenger drone block, drone recovery, jail cell identities, heart HUD, versions'),
    @('TS2MP.W9Tests', 'W9Tests.cs', 'W9 hearts + shared bank: exactly-once death penalty (5 % / 10 %), sequential regeneration on eligible time, hideout refill, durable ledger + bank journal replay, bank host transactions, exactly-once XP, progression record, stale police rule, heart HUD, glue')
)
foreach ($s in $suites) {
    $cecil = if ($s[0] -eq 'TS2MP.WhatsNewTests' -or $s[0] -eq 'TS2MP.V0115Tests' -or $s[0] -eq 'TS2MP.V0111Tests' -or $s[0] -eq 'TS2MP.V0110Tests' -or $s[0] -eq 'TS2MP.W119Tests' -or $s[0] -eq 'TS2MP.W118Tests' -or $s[0] -eq 'TS2MP.W932Tests' -or $s[0] -eq 'TS2MP.W933Tests' -or $s[0] -eq 'TS2MP.W934Tests' -or $s[0] -eq 'TS2MP.W10Tests' -or $s[0] -eq 'TS2MP.W104Tests' -or $s[0] -eq 'TS2MP.W105Tests' -or $s[0] -eq 'TS2MP.W106Tests' -or $s[0] -eq 'TS2MP.W11Tests' -or $s[0] -eq 'TS2MP.W111Tests' -or $s[0] -eq 'TS2MP.W112Tests' -or $s[0] -eq 'TS2MP.W113Tests' -or $s[0] -eq 'TS2MP.W114Tests' -or $s[0] -eq 'TS2MP.W115Tests' -or $s[0] -eq 'TS2MP.W116Tests' -or $s[0] -eq 'TS2MP.W117Tests') { @("/r:$core\Mono.Cecil.dll") } else { @() }   # W9.3.2: original IL facts
    Invoke-Csc "$($s[0]).exe" (@('/target:exe', "/out:$outTests\$($s[0]).exe", "/r:$lnl") + $cecil + $shared + @("$RepoRoot\tests\$($s[1])"))
}
Copy-Item $lnl $outTests -Force
Invoke-Csc 'TS2MP.NetSmoke.exe' (@('/target:exe', "/out:$outTests\TS2MP.NetSmoke.exe", "/r:$lnl") + $shared + @("$RepoRoot\tests\NetSmoke.cs"))
Invoke-Csc 'TS2MP.PerfBench.exe' (@('/target:exe', "/out:$outTests\TS2MP.PerfBench.exe", "/r:$lnl") + $shared + @("$RepoRoot\tests\PerfBench.cs"))   # 0.1.4: run by hand, measurements only
Invoke-Csc 'TS2MP.MonoHost.exe' @('/target:exe', '/platform:x64', "/out:$outTests\TS2MP.MonoHost.exe", "$RepoRoot\tests\MonoHost.cs")   # 0.1.15: game Mono runtime for V0115Tests
Invoke-Csc 'TS2MP.MonoProbe.exe' @('/target:exe', "/out:$outTests\TS2MP.MonoProbe.exe", "$RepoRoot\tests\MonoProbe.cs")
Invoke-Csc 'FakeGame.exe' @('/target:exe', "/out:$outTests\FakeGame.exe", "$RepoRoot\tests\FakeGame.cs")
Invoke-Csc 'TS2MP.RedirectTest.exe' (@('/target:exe', '/platform:x64', "/out:$outTests\TS2MP.RedirectTest.exe", "/r:$core\0Harmony.dll", "/r:$lnl") + $shared + @("$src\Plugin\PathRedirect.cs", "$src\Plugin\MedkitIL.cs", "$src\Plugin\SleepControlIL.cs", "$RepoRoot\tests\RedirectTest.cs"))
Copy-Item "$core\*.dll" $outTests -Force

$ini = Join-Path $BuildDir 'TS2-Multiplayer-Launcher.ini'
if (-not (Test-Path $ini)) {
    Set-Content -Encoding ASCII $ini "; TS2 Multiplayer launcher settings`r`n; Folder that contains 'Thief Simulator 2.exe'`r`nGamePath=$game`r`n; Logs, backups, session state, client save sandbox`r`nDataDir=%LOCALAPPDATA%\TS2MP`r`n; First UDP port tried on 127.0.0.1`r`nBasePort=27960"
    Write-Host "Created $ini"
}

if ($Package -or $Test) {
    & "$PSScriptRoot\package.ps1"
    if ($LASTEXITCODE -ne 0) { throw "release packaging failed" }
}

if ($Deploy) {
    if (-not (Test-Path (Join-Path $game 'BepInEx\core\BepInEx.dll'))) { throw "BepInEx not installed in $game. Run tools\bepinex.ps1 -Install first." }
    $dest = Join-Path $game 'BepInEx\plugins\TS2MP'
    New-Item -ItemType Directory -Force $dest | Out-Null
    Copy-Item "$outPlugin\TS2MP.Plugin.dll", "$outPlugin\LiteNetLib.dll" $dest -Force
    Write-Host "Deployed plugin to $dest"
}

if ($Test) {
    $ran = 0
    foreach ($s in $suites) {
        Write-Host "== $($s[2])"
        & "$outTests\$($s[0]).exe" $managed   # suites without arguments ignore it; W42DTests reads the real scene files
        if ($LASTEXITCODE -ne 0) { throw "$($s[2]) failed" }
        $ran++
    }
    Write-Host "== save redirect test (real game IL, outside Unity)"
    & "$outTests\TS2MP.RedirectTest.exe" $managed
    if ($LASTEXITCODE -ne 0) { throw "redirect test failed" }
    $ran++
    foreach ($t in @(@('launcher-test.ps1', 'launcher tests'), @('launcher-dev-test.ps1', 'developer launcher host/join tests (N1)'), @('package-test.ps1', 'drag-and-drop release package tests (N1.2)'), @('updater-test.ps1', 'update installation inside the real BepInEx preloader (0.1.4)'), @('n1-smoke.ps1', 'two-process join-code smoke test (N1)'), @('discord-test.ps1', 'Discord notifications against a local stand-in'))) {
        Write-Host "== $($t[1])"
        & powershell -NoProfile -ExecutionPolicy Bypass -File "$RepoRoot\tests\$($t[0])"
        if ($LASTEXITCODE -ne 0) { throw "$($t[1]) failed" }
        $ran++
    }
    Write-Host "ALL $ran SUITES PASSED"
}

if ($Release) {
    if ($Label) { & "$PSScriptRoot\package.ps1" -Release -Label $Label } else { & "$PSScriptRoot\package.ps1" -Release }
    if ($LASTEXITCODE -ne 0) { throw "release packaging refused or failed (exit $LASTEXITCODE)" }
}
