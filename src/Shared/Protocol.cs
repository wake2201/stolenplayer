// Shared between plugin and offline tests. No UnityEngine references. C# 5 (built with .NET Framework csc).
using System;
using LiteNetLib.Utils;

namespace TS2MP.Shared
{
    public static class ProtocolInfo
    {
        public const string Magic = "TS2MP";
        public const int ProtocolVersion = 74;  // 74 = 0.1.8: vehicle ids 512..519 (stealable cars) in every vehicle message, "w93theft" / "w93thq", "w93lift" / "w93lfq"; 73 = 0.1.4: cooperative Jail attempt ("jatt", "jattEnd", "jattRdy"), attempt stamp in NerAction / NerConsequence; 72 = W11.6 (0.1.3): campaign story trigger kinds, associate record + state, "w93dig", "w93cars" / "w93carq", "w93cnt" / "w93cntq", WorldItem loot bit; 71 = W11.5 (0.1.2): Session proposal "w115alert" (Player 2's original Location_Manager.SetAlert / RemoveAlert run on the host) + mirrored world keys "madison" / "hillville" (KeyPolicy families 7 / 8), StoryTriggerKind 3 AssociateJail (a 70 host refuses kind 3), PlayerSnapshot NoiseBits bit 4 NoiseInJailCell (jail guards judge each player's own cell flag), Session record "p2grants" + P2Inventory record v7 (starter items, mission grants), Jail associate cell objects shared (census digest differs from 70); 70 = NPCVIS (0.1.0-alpha.5): NerAction.Arg of a Seen carries the perceiving PC's original playerAbove / playerBelow (NerSight, Player_Is_Seen IL_0047..IL_0055; a 69 peer sends 0 and never aims the observed ray at its player, so mixed sessions would keep the unequal sight); 69 = NPCPAR (0.1.0-alpha.4): NerActionKind 10 Gate (the perceiving PC's live possession gates of an NPC) / 11 Alert (original AlertNPCs_Landing / AlertNPCs_DistanceBased decrement; a 68 peer refuses kinds above 9), PlayerSnapshot NoiseBits bit 2 NoiseShoes; 68 = NPCQA2 (0.1.0-alpha.3): PlayerState noise block (39 B: MakeNoise, extraNoiseWeight, footstep bit for the remote NPC context), NerPerception bits PsOnPossession / PsInPossessionRange, traffic NerState Peace = driver peace + Aux bits 8..15 = steer angle, NerEventKind 11 Voice (original NPC voice one-shot); 67 = QA4WORLD (agent state and mailbox due hour); 66 = QA3SEAT seat reliability (tri-state occupants, StoppedForExit = the simulator's measured standstill while it holds the car, 10 Hz stop stream); skips 65 (the reverted QA4 / DEVQA packages used it, they must not join). 64 = QA3 independent police, no handover event, wanted seat interlock. 63 = W11.4 continued (0.38.4-QA2 and later; the 0.38.4-QA ZIP is 62 and is refused): proposal "wactTxn" + Region pages "wact<kind>" (shared panels / switches / garages / safes), MsgType 47 PlayerGas (teammate sleeping gas: tool state + fog clouds), NerResidentBits.Armed 0x8000, proposal "w114buy" + Session record "w114shop" (host shop transactions); 62 = W11.4 (0.38.4-QA): VehicleSnapshot v2 (55 B: authority generation u32 + quantized original velocity / angular velocity; a 61 peer would misparse it), host-committed WorldKeys.VehicleGen "vgen", MsgType 46 NpcAlarm (alarm owner + escalation memory of a regional NPC for the next simulator); 61 = W11.3: MsgType 45 Encounter (each player's own PC: life / pursuit generations, active pursuit, stars), NerConsequence + life / pursuit stamp (u16 + u16; the target PC validates before running the original player method); 60 = W11.2: NerConsequenceKind 9 CarCompromised / 10 CarUncompromised / 11 Sprayed (a 59 peer drops them), NerEventKind 11 Handover (police units of an arrested player simulated by the still pursued teammate's PC), NerPerception bits Illegal / Recognized / Inside, NerState.Engaged of police = the pursued player; 59 = W11.1: the reported wanted level is always the PERSONAL level (0.38.0 holder reported the vehicle level; UnifiedPursuit); 58 = W11: native entity replication - MsgType 37 NerLease, 38 NerBaseline, 39 NerEvent, 40 NerState, 41 NerAction, 42 NerConsequence, 43 NerResync, 44 NerRelease on the new ordered entity channel 3 (SessionNode.ChannelEntity; ChannelsCount 4); MsgTypes 24..36 retired, Session key w9npcA retired (region lease by message); 57 = W10.6: ActorEvent.F of a perception event (Seen / Lost / InHear / OutHear) carries the perceiving PC's original gate inputs (ActorRules.PackPerception: isOnPossesion, isOnPossesionRange, PlayerScript.isInvisible; a 56 peer sends 0 = never in possession, so a teammate sighting fails Player_Is_Seen), TrafficState NpcState.Peace = the driver's concern code (TrafficConcern 0..3); 56 = W10.5: EntityLife.Variant of a TrafficCar = 16-bit hash of the prefab name (TrafficVariants; 55 sent the index in AITrafficController.trafficPrefabs, unknown for every route-spawned car), fixed route fleets simulated by the region authority only; 55 = W10.4: MsgType 34 EntityHit (ragdoll / impulse consequences replayed with the original method), 35 TrafficDigest + 36 TrafficResync (per-owner traffic: each PC owns the cars its original controller activated, EntityLife sender = owner, generation = owner epoch), VehiclePursuit session record; 54 = W10.3: MsgType 31 EntityLife / 32 TrafficState / 33 EntityDigest, NpcResync reason Digest / Join, first-active regional authority; 53 = W10.1.2: MsgType 25 / 28 / 29 snapshot parts (15 B header: snapshot + part / parts, size-bounded by GetMaxSinglePacketSize), MsgType 30 NpcResync. 52 = W10.1: MsgType 29 NpcBehaviour (NPC decision state for an authority handover), version rejections carry the answering host's protocol / mod (RejectInfo). 51 = W10: MsgType 24 PoliceIncident, 25 NpcState, 26 ActorEvent, 27 ActorConsequence, 28 PoliceState + Session key w9npcA (regional NPC authority). 50 = W9.3.4: Session keys w93d0..7 (shared camera / stash / residence discoveries) + proposal w93dsc, MissionBook done entries carry their completing step id (same layout; a 49 peer would miss completions), join nonce consumed only on acceptance. 49 = W9.3.3: Session keys w93mis (shared residence missions), w93h0..7 (routines), w93t (RobTips), proposals w93acc / w93step / w93hab / w93tip, ItemOp Place 5 / Consume 6 (thrown Dog Meat as a shared item). 48 = W9.3.2: MsgType ItemMotion 21 (39 B: falling shared items / thrown projectiles, original Rigidbody pose of the owner), ThrowEvent 22 (31 B: Dog Meat spawn / landing sound / gone), CameraSweep 23 (10 B + 15 B per camera: original sweep state of the region owner); a 47 peer would ignore these messages silently, so the version is raised; 47 = W9.3: complete vehicle state - VehicleState flags HasAudio (0x10, optional audio block: role mask + per playing original EVP source u16 pitch + u8 volume) and LightsOn (0x20), MsgType VehicleEvent 19 (21 B original one-shots) and VehicleDeform 20 (ImpactDeformable sparse vertex offsets, host book with generations), "w9dmg" / "w9dmgLog" retired (EVP.VehicleDamage exists on no car); 46 = W9.2: one shared progression (host-committed session state "w9prog" = rev + PersonalXp "TSPG"; client proposal "w9skill" 7 B = nonce + kind + skill index, host-validated original skill gates), "w9xpQ" / "w9xpAck" queue and "p2xpRep" retired, XpSource.Cat, P2Inventory record v4 (Player 2 hardcore jail confiscation, only when non-empty); 45 = W9.1: shared cooperative XP (client proposals "w9xp" 17 B, "w9xpAck" 4 B; host-committed session state "w9xpQ" <= 324 B), resident reactions (client proposal "w9hear" 26 B; host-committed "w9hearLog" <= 426 B), wanted stars in player snapshot life byte bits 5-6 (size unchanged), crashed drone as an ItemTxn Drop; 44 = W9: hearts + shared bank (client proposals "w9death" 10 B, "w9bankOp" 9 B, "w9home" 4 B; host-committed session state "w9life" 12 B per slot, "w9bank" 8 B), player snapshot life byte carries LifeBits (Down / Paused / Pursuit / Busy), "pcp" refused (no personal rollback); 43 = W7.2: personal checkpoints / rollback (client proposal "pcp" 12 B, Player-2 XP report "p2xpRep" + host-committed session state "p2xp"); 42 = W7: player snapshot 36 B (LifeFlags byte: caught / dead on the sender; Lean sbyte: measured original head lean); 41 = W6B.4: storyCall / storyCallAnswer record v2 (stage key + scene-path hash identity, answered / finished phase); 40 = W6B.3: "missionAct" proposal + "missions" state (cooperative story tasks), storyAdvance kind 2 BlackbaySale; 39 = W6B.2: heavyTxn op 9 Unpack (mission-box unpacking, host consumes the box record once); 38 = W6B: player snapshot drone block (MoveFlags.Drone + 18 B drone pose), region object kind SecurityCamera (permanent disable), story call answer (proposal "storyCallAnswer", state "storyCall"); 37 = W6A: shared story progression (client proposal "storyAdvance" = from index + stage key + listed trigger, host-committed session state "story" = the host StoryManager index + stage key); 36 = W2B: shared parcel codes (client proposal "parcelCode" = source + pref, host-committed session state "parcels" = the host campaign's discovered code prefs) + region-object kind ParcelLocker = 22 (registry "wobj22[.page]", state 0 closed / 1 open); 35 = W2A: shared destructible world objects (original DestroyObject: House 102 barrier stages, breakable furniture, toilets) - new region-object kind Breakable = 26 (registry "wobj26[.page]", state 0 intact / 1 destroyed, terminal for the region epoch) in "objTxn" / "objInit"; 34 = H3: "heavyTxn" ops Sell = 7 / Unsell = 8 (host-consumed heavy shop sale), "vdoor" mask v2: 3 doors (L, R, Ranger rear hatch), open bits 0-2, slow bits 3-5; 33 = V1.4.1: shared single-use car medkit (client proposal "medkitUse" 1 B, arg = car id; host-committed state "medkit" 4 B); 32 = W1: shared hideout purchases (client proposal "hbuy" 3 B, host-committed state "hideout" 8 B); 31 = V1.2: client vehicle purchase proposal "vbuy" (Shadowhawk, host-charged once), Auto Shop travel proxy; 30 = H2: shared heavy vehicle cargo (registry "hcargo" per car, "heavyTxn" op Load = 6, synthetic cargo ids in "wheavy"); 29 = H1: heavy-object leases ("heavyTxn" proposal, registry "wheavy" per region); 28 = W4.2D: loot takes ("lootTxn" / registry "wloot0..3") for every census namespace incl. MainScene (-1000) and regions the host never loaded (host scene-file catalogs); 27 = W4.1B: shared money (registry "wallet" 16 B, P2Inventory v3 with Wallet/Spend, lootTxn for world money + unique valuables); 26 = W4.2B.2: Welcome carries the host's multiplayer-test-campaign flag (1 byte); 25 = W4.2B.1: the host commits a door / window-sash "slow mark dropped" transition (actor finished a hold-E swing fast; same physical state, new version) instead of answering Unchanged; 24 = W4.2B: "objTxn" v2 (19 B: op set/reserve/release/NPC set + region epoch), proposals "objScene" (scene instance of a region) and "objInit" (initializer chunks), registry "wrgn" (region epoch record) + paged "wobj<kind>[.<page>]" for doors / locks / windows; 23 = W4.2 Phase A: CampaignSnapshot message (host campaign base for the client sandbox + Player-2 spawn plan), proposals "objTxn" (world-object transition) and "p2pos" (Player-2 last valid position), registry keys "wobj<kind>" (per-region object states); 22 = N1.2 F8 menu: ClientReady step after Welcome (client prepares save isolation before gameplay messages), reject code HostNotReady (host not gameplay-ready, retryable); 21 = N1 direct connect: Hello carries a client nonce, AuthChallenge/AuthResponse (HMAC join-code challenge-response), Welcome carries the host proof, reject codes AuthRequired/AuthFailed/RateLimited/Oversized; 20 = M5 W4.1 shared world loot: client proposal "lootTxn", registry keys "wloot0".."wloot3" (taken pre-placed loot per region); 19 = M5 W3.2 dropped-item lifecycle bit (falling / settled) in the "witems" record; 18 = M5 W3.1 gear byte: owns-flashlight bit + 4-bit attack counter (remote swing), drop capture fix; 17 = M5 W3 shared hideout locker (storage kind 1), dropped-item registry "witems" + "itemTxn", 34 B player snapshot with gear (pitch, flashlight, held tool, heavy carry); 16 = M5 W2 world-key mirror messages (WorldKeySnapshot/Delta/Resync); 15 = M4.3 Phase B "jointTrip" (host-coordinated driver + passenger travel); 14 = M4.3.3 hotfix: P2Inventory v2 (record id), report base revision; 13 = M4.3.3 "p2inv"/"p2report"/"storageTxn"/"sleepShow"; 12 = M4.3.2b shared CarBox lease "carbox"/"carboxItems"/"carboxReq"; 11 = M4.3.1 "vdoor" slow/fast-finish door modes (3-byte proposal, slow bits in the state); 10 = M4.3 "vehicleRide" passenger seat, VehicleRecord PassengerPending/Tpp flags, VehicleState Tpp flag; 9 = M5.0 "vdoor" car door state, 39 B vehicle snapshots with steer angle; 8 = M4.2.2 "vehicleTake" driver handoff, VehicleState Moving flag; 7 = M4.2 travel grants/reservations, VehicleRecord v2 (holder), "vpark", 38 B vehicle snapshots with fuel; 6 = M4.1 vehicle fleet (key "vehicle"/"vehicleClaim", VehicleState on channel 2); 5 = M3.1.2 sleepStart + ProposalCode.Busy; 4 = M3.1 region clocks + sleep requests; 3 = M3 state messages; 2 = M2 PlayerState + SceneInfo
        public const string ModVersion = ReleaseVersion.Public;  // Version history: 0.38.4 = W11.4 (development build, PARTIAL - see internal W11.4 plan): police adapter lifecycle + readiness, vehicle authority generations / momentum / velocity-aware observers / passenger recovery / drive diagnostics, source-aware taser validation + NPC alarm handover, single gamertag on the gameplay camera, money catalog audit; 0.38.3 = W11.3: wanted state, police targeting & respawn integrity - encounter / pursuit generations, police pursue only pursued players (unit binding, disengage), NPC alarms owned by the offender, per-player / per-life NPC escalation memory, validated consequences and replicated calls, WANTED diagnostics; 0.38.2 = W11.2: dynamic multi-player NPC targeting for every category (per-player perception, stable selection, remote context), instant routine discoveries + shared NPC marking, delayed call attribution, police pursuit continuity on a partial arrest (unit handover), fleet model identity, pepper spray per player; 0.38.1 = W11.1: NER stabilization (observed residents never navigate, original visibility, simulator LOD for both players, unique fleet ids, scan before bind, adaptive interpolation delay + measured error, speed / approach-aware rate) and unified police pursuits; 0.38.0 = W11: native entity synchronization rewrite - one replication system (region lease with revoke / release / grant, complete baselines, ordered events, timestamped interpolation, owner actions / consequences) for residents, dogs, pedestrians, traffic and police on the ORIGINAL entities of both PCs (no copies); 0.37.6 = W10.6: multiplayer architecture repair - police copies activated like the original spawns (visible) + verified SELFTEST, merged-pursuit star attribution (no EndBorrowed wipe of an earned pursuit), one police call per NPC per 2 s unless escalating, delayed NPC police calls routed to the engaged player, observer PCs pulse the original sensors (NPCs perceive both players) with the perceiving PC's possession gates, original alert icon / colour / minimap colour and frozen knockdown pose on observed NPCs, traffic driver concern marker, teammate routine discoveries play the original notice; 0.37.5 = W10.5: critical sync repair - civilian traffic copies of route-spawned cars (name-hash variant + catalog of every original source), one fixed fleet per region (authority PC, takeover from the copies), physical-replica audit (digest against visible copies), passenger HUD shows the merged vehicle pursuit level on the original star UI, in-game SELFTEST (30 s + F10); 0.37.4 = W10.4: message dispatch repair (every subscriber reads from the payload start), per-owner civilian traffic around both players, physical copies, routed NPC / vehicle consequences (ragdolls, impulses), one pursuit simulation per pursued vehicle; 0.37.3 = W10.3: pedestrians + civilian traffic in the regional simulation, first-active-player authority, registry digest; 0.37.2 = W10.1.2: NPC stream bugfix - snapshot parts bounded by the connection's GetMaxSinglePacketSize (0.37.1 sent 1165 B / 1037 B datagrams, LiteNetLib refused > 1023 B and the NPC sync switched itself off), per-NPC snapshot model, resync request, controlled recovery, oversize guard for every unfragmented send. 0.37.1 = W10.1: critical sync repair - minimap arrow hidden while the teammate sits in a vehicle, NPC sync covers MainScene residents, FallAsleep(float,bool) perception layer, NPC takeover state, every police car recorded at CopCar.Awake + late officers / cars removed, police copies verified script-free, always-on SYNC_DIAG, versioned rejections. 0.37.0 = W10: NPC / police / world AI sync (regional authority, observer mode, actor perception, incidents, immediate arrest cleanup, police copies, minimap arrow). 0.36.6 = W9.3.5: F8 connection hotfix - this PC's real addresses (same PC / LAN / virtual LAN) + invitation "TS2MP address:port code", manual address override, VPN (Cloudflare WARP) detection, no-reply diagnosis by destination, prologue host-only gate (RejectCode.HostInPrologue 15; protocol 50 kept: a 0.36.5 peer is refused by ModVersionMismatch first). 0.36.5 = W9.3.4: F8 join code copy / paste / validation + HostNotReady retry fix, residence-mission targets for Player 2, mission completion + original popup on both PCs, shared original notifications (new task, new tip, level-up), hint bulbs + shared discoveries. 0.36.4 = W9.3.3: shared missions + stars, shared routines + RobTips, Dog Meat pickup, ended-pursuit officer retirement, name tag camera, minimap arrow. 0.36.2 = W9.3.2: entry during a pursuit, shared vehicle wanted dispatch, orphaned loot diamonds, shared drone drops + falling motion, Dog Meat throw, security-camera sweep, symmetric jail placement, per-episode load timing, P2 death region, release packaging safety; 0.36.1 = W9.3.1: Player-2 load gate (gameplay subsystems paused while the original async scene load runs, W9.3 mesh / audio state only in the ready world), lifecycle markers, host developer test options (optional Welcome trailer, protocol unchanged), F10 story launch plans; 0.36.0 = W9.3: complete vehicle state synchronization on the original systems - mirrored original engine / turbo / transmission / tire / drag audio incl. revving while parked, original one-shots (engine on / off, handbrake, crash effect, EVP clips), headlights, ImpactDeformable damage as complete sparse state with genuine-reset generations; 0.35.0 = W9.2: core gameplay finalization - one shared XP / level / skill points / skills / upgrades (host-validated skill purchases, Player-2 migration backup), economy / heart / drone / wanted audits, regeneration bar edge, jail re-imprisonment keeps a teammate's escape, Player-2 hardcore confiscation survives a rejoin; 0.34.1 = W9.1: critical gameplay repair - Continue label on the first death, instant pepper-spray / gas screen cleanup, stale pursuit officers cannot tase the respawned player, economy QA scenario, shared cooperative XP, passenger drone block, crashed drone as a shared world item, observer engine audio object, vehicle damage diagnostics, shared player jail cell + re-imprisonment + Player-2 cell placement, heart HUD above the minimap, shared vehicle wanted level, resident reaction bridge (NPC positions / police still per PC), version-stamped release ZIP
        public const int MaxClients = 1;
    }

    public enum Role { None, Host, Client }

    // W7.2.1 client: why the last join attempt did not get further (diagnostics + menu text; never sent on the wire).
    // NoResponse = not a single UDP packet came back: host not started / not listening on that port, firewall, missing router
    // port forwarding or a wrong address - the client cannot tell these apart (LiteNetLib ignores ICMP port-unreachable).
    public enum ConnectFailure { None, SocketFailed, DnsFailed, NoResponse, HandshakeTimeout, Rejected, HostNotAuthenticated, ConnectionLost }
    public enum ConnState { Stopped, Listening, Connecting, Handshaking, Connected, WaitingRetry, Failed, Preparing }   // Preparing (N1.2): client authenticated + welcomed, preparing save isolation before ClientReady

    public enum MsgType : byte { Welcome = 1, PlayerState = 2, SceneInfo = 3, StateSnapshot = 4, StateDelta = 5, StateResyncRequest = 6, StateProposal = 7, ProposalResult = 8, VehicleState = 9, WorldKeySnapshot = 10, WorldKeyDelta = 11, WorldKeyResync = 12, AuthChallenge = 13, AuthResponse = 14, ClientReady = 15, CampaignSnapshot = 16, CampaignRequest = 17, HeavyMotion = 18, VehicleEvent = 19, VehicleDeform = 20, ItemMotion = 21, ThrowEvent = 22, CameraSweep = 23, NerLease = 37, NerBaseline = 38, NerEvent = 39, NerState = 40, NerAction = 41, NerConsequence = 42, NerResync = 43, NerRelease = 44, Encounter = 45, NpcAlarm = 46, PlayerGas = 47, Associate = 48 }   // 37..44: W11 native entity replication (src/Shared/Ner.cs): lease, baseline, events, actions, consequences, resync, release on the ordered entity channel; states unreliable. 24..36 (W10.x NPC / police / traffic messages) are RETIRED with the 0.37.x architecture and never reused; 18: H1.1 heavy-object movement snapshots (unreliable); 19 / 20: W9.3 vehicle one-shot events + ImpactDeformable state (reliable)

    // Sent by the host as reject payload. Values are part of the protocol; do not renumber.
    public enum RejectCode : byte
    {
        Malformed = 1,
        BadMagic = 2,
        ProtocolMismatch = 3,
        ModVersionMismatch = 4,
        GameVersionMismatch = 5,
        SessionMismatch = 6,
        SessionFull = 7,
        DuplicateInstance = 8,
        AuthRequired = 9,   // N1: the host requires a join code and the client has none
        AuthFailed = 10,    // N1: wrong join code (or a replayed / unbound response)
        RateLimited = 11,   // N1: too many attempts from this address; retry later
        Oversized = 12,     // N1: connection request larger than Hello.MaxBytes
        HostNotReady = 13,  // N1.2: host is not gameplay-ready (loading, menu, persistence not bound); retry later
        ScenarioInvalid = 14, // W6A.5: developer story test failed its scenario check on the host; permanent, do not retry
        HostInPrologue = 15  // W9.3.5: host plays the single-player intro (story 0..2); no automatic retry, join again later
    }

    // Client -> host, carried as LiteNetLib connection-request data.
    public sealed class Hello
    {
        public string Magic = ProtocolInfo.Magic;
        public int ProtocolVersion = ProtocolInfo.ProtocolVersion;
        public string ModVersion = ProtocolInfo.ModVersion;
        public string GameVersion = "";
        public string SessionId = "";
        public string InstanceId = "";
        public byte[] ClientNonce = new byte[JoinAuth.NonceBytes]; // protocol >= 21; fresh random per connection attempt

        public const int MaxBytes = 256;  // host refuses larger connection requests before parsing

        public void Write(NetDataWriter w)
        {
            w.Put(Magic ?? "");
            w.Put(ProtocolVersion);
            w.Put(ModVersion ?? "");
            w.Put(GameVersion ?? "");
            w.Put(SessionId ?? "");
            w.Put(InstanceId ?? "");
            w.PutBytesWithLength(ClientNonce ?? new byte[0]);
        }

        public static bool TryRead(NetDataReader r, out Hello hello)
        {
            hello = null;
            try
            {
                string magic;
                if (!r.TryGetString(out magic)) return false;
                var h = new Hello();
                h.Magic = magic;
                if (magic != ProtocolInfo.Magic) { hello = h; return true; } // caller rejects BadMagic
                if (!r.TryGetInt(out h.ProtocolVersion)) return false;
                if (!r.TryGetString(out h.ModVersion)) return false;
                if (!r.TryGetString(out h.GameVersion)) return false;
                if (!r.TryGetString(out h.SessionId)) return false;
                if (!r.TryGetString(out h.InstanceId)) return false;
                if (h.ProtocolVersion != ProtocolInfo.ProtocolVersion) { h.ClientNonce = null; hello = h; return true; } // caller rejects ProtocolMismatch
                if (!r.TryGetBytesWithLength(out h.ClientNonce)) return false;
                if (h.ClientNonce == null || h.ClientNonce.Length != JoinAuth.NonceBytes || r.AvailableBytes != 0) return false;
                hello = h;
                return true;
            }
            catch (Exception) { return false; }
        }
    }

    // Host -> client after accept, ReliableOrdered.
    public sealed class Welcome
    {
        public string SessionId = "";
        public string HostInstanceId = "";
        public string HostModVersion = ProtocolInfo.ModVersion;
        public string GameVersion = "";
        public byte PlayerSlot = 2;
        public byte[] HostProof = new byte[0];  // N1: HMAC proof of the join code (empty when the host runs without a code: loopback only)
        public bool TestCampaign;               // W4.2B.2: the host plays the isolated multiplayer TEST campaign (client uses its test sandbox + test conveniences)
        public DevTestOptions DevOptions;       // W9.3.1: host-decided developer test options, optional trailer (older readers ignore it)

        public void Write(NetDataWriter w)
        {
            w.Put((byte)MsgType.Welcome);
            w.Put(SessionId ?? "");
            w.Put(HostInstanceId ?? "");
            w.Put(HostModVersion ?? "");
            w.Put(GameVersion ?? "");
            w.Put(PlayerSlot);
            w.PutBytesWithLength(HostProof ?? new byte[0]);
            w.Put((byte)(TestCampaign ? 1 : 0));
            if (TestCampaign && DevOptions != null) DevOptions.Write(w);
        }

        // Reader positioned after the MsgType byte.
        public static bool TryRead(NetDataReader r, out Welcome welcome)
        {
            welcome = null;
            var x = new Welcome();
            if (!r.TryGetString(out x.SessionId)) return false;
            if (!r.TryGetString(out x.HostInstanceId)) return false;
            if (!r.TryGetString(out x.HostModVersion)) return false;
            if (!r.TryGetString(out x.GameVersion)) return false;
            if (!r.TryGetByte(out x.PlayerSlot)) return false;
            if (!r.TryGetBytesWithLength(out x.HostProof)) return false;
            if (x.HostProof == null || (x.HostProof.Length != 0 && x.HostProof.Length != JoinAuth.ProofBytes)) return false;
            byte flags; if (!r.TryGetByte(out flags) || flags > 1) return false;
            x.TestCampaign = flags == 1;
            if (x.TestCampaign && r.AvailableBytes > 0) { DevTestOptions o; if (!DevTestOptions.TryRead(r, out o)) return false; x.DevOptions = o; }
            welcome = x;
            return true;
        }
    }

    public static class Validation
    {
        // Host-side check of a client hello. Returns null if accepted.
        public static RejectCode? Check(Hello h, string sessionId, string gameVersion, string hostInstanceId)
        {
            return Check(h, sessionId, gameVersion, hostInstanceId, true);
        }

        // checkSession = false when the host authenticates with a join code: a remote client cannot know the random
        // session id, the join code replaces it.
        public static RejectCode? Check(Hello h, string sessionId, string gameVersion, string hostInstanceId, bool checkSession)
        {
            if (h == null) return RejectCode.Malformed;
            if (h.Magic != ProtocolInfo.Magic) return RejectCode.BadMagic;
            if (h.ProtocolVersion != ProtocolInfo.ProtocolVersion) return RejectCode.ProtocolMismatch;
            if (h.ModVersion != ProtocolInfo.ModVersion) return RejectCode.ModVersionMismatch;
            if (h.GameVersion != gameVersion) return RejectCode.GameVersionMismatch;
            if (h.ClientNonce == null || h.ClientNonce.Length != JoinAuth.NonceBytes) return RejectCode.Malformed;
            if (checkSession && h.SessionId != sessionId) return RejectCode.SessionMismatch;
            if (h.InstanceId == hostInstanceId || string.IsNullOrEmpty(h.InstanceId)) return RejectCode.DuplicateInstance;
            return null;
        }

        // Rejections the client should not retry (configuration problems).
        public static bool IsFatal(RejectCode c)
        {
            return c != RejectCode.SessionFull && c != RejectCode.RateLimited && c != RejectCode.HostNotReady;
        }
    }

    // N1 auth messages (reader positioned after the MsgType byte). Exact sizes; anything else is malformed.
    public static class AuthMessages
    {
        public static void WriteChallenge(NetDataWriter w, byte[] serverNonce)
        {
            w.Put((byte)MsgType.AuthChallenge);
            w.Put(serverNonce, 0, JoinAuth.NonceBytes);
        }

        public static bool TryReadChallenge(NetDataReader r, out byte[] serverNonce)
        {
            serverNonce = null;
            if (r.AvailableBytes != JoinAuth.NonceBytes) return false;
            serverNonce = new byte[JoinAuth.NonceBytes];
            r.GetBytes(serverNonce, JoinAuth.NonceBytes);
            return true;
        }

        public static void WriteResponse(NetDataWriter w, byte[] proof)
        {
            w.Put((byte)MsgType.AuthResponse);
            w.Put(proof, 0, JoinAuth.ProofBytes);
        }

        public static bool TryReadResponse(NetDataReader r, out byte[] proof)
        {
            proof = null;
            if (r.AvailableBytes != JoinAuth.ProofBytes) return false;
            proof = new byte[JoinAuth.ProofBytes];
            r.GetBytes(proof, JoinAuth.ProofBytes);
            return true;
        }
    }
}

namespace TS2MP.Shared
{
    // W10.1 (0.37.0 QA: a ProtocolMismatch came from a host that logged no request for that attempt): a version rejection
    // names the ANSWERING host's protocol / mod, so the client log shows which program answered. Sent only to clients that
    // parse it (protocol >= 52); older clients keep the 1-byte payload they classify.
    public static class RejectInfo
    {
        public const int FirstExtendedProtocol = 52;
        public static bool Extended(RejectCode c) { return c == RejectCode.ProtocolMismatch || c == RejectCode.ModVersionMismatch || c == RejectCode.GameVersionMismatch; }

        public static byte[] Payload(RejectCode c, int clientProtocol)
        {
            if (!Extended(c) || clientProtocol < FirstExtendedProtocol) return new[] { (byte)c };
            var w = new NetDataWriter(); w.Put((byte)c); w.Put(ProtocolInfo.ProtocolVersion); w.Put(Clip(ProtocolInfo.ModVersion));
            return w.CopyData();
        }

        public static bool TryRead(NetDataReader r, out RejectCode code, out int hostProtocol, out string hostMod)
        {
            code = RejectCode.Malformed; hostProtocol = -1; hostMod = null;
            if (r == null || r.AvailableBytes < 1) return false;
            try
            {
                code = (RejectCode)r.GetByte();
                if (r.AvailableBytes >= 4) { hostProtocol = r.GetInt(); if (r.AvailableBytes >= 2) hostMod = Clip(r.GetString(32)); }
                return true;
            }
            catch { hostProtocol = -1; hostMod = null; return true; }
        }

        static string Clip(string s) { return s == null ? "" : s.Length > 32 ? s.Substring(0, 32) : s; }

        public static string Explain(RejectCode c, int hostProtocol, string hostMod)
        {
            if (hostProtocol < 0)
                return c == RejectCode.ProtocolMismatch
                    ? "the answering host names no version (it runs a release older than 0.37.1). If the host's log shows no HOST_CONNECT_REQUEST for this attempt, a different program answered on that address / port (an older TS2 Multiplayer host still running there): close it and connect again"
                    : "";
            return "the answering host runs protocol " + hostProtocol + " / mod " + (hostMod ?? "?") + ", this PC protocol " + ProtocolInfo.ProtocolVersion + " / mod " + ProtocolInfo.ModVersion
                + (hostProtocol == ProtocolInfo.ProtocolVersion && hostMod == ProtocolInfo.ModVersion ? "" : ": install the same release on both PCs, or close the other TS2 Multiplayer host answering on that address / port");
        }
    }
}
