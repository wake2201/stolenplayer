// W9.3 offline tests: complete vehicle state on the original systems (audio block, lights bit, one-shot events, ImpactDeformable
// deformation book with generations) - real Shared code + source-glue scans of the Unity side. Pure checks prove rules /
// codecs / wiring only; audio, lights, crash effects and deformation in the game are PENDING MANUAL TWO-PC QA (TESTING.md §66).
using System;
using System.Collections.Generic;
using System.IO;
using LiteNetLib.Utils;
using TS2MP.Shared;

static class W93Tests
{
    static int _passed, _failed;
    static readonly ushort Ranger = VehicleIds.FromCarNr(0), Hawk = VehicleIds.FromCarNr(1);
    const int Verwood = 1, Hideout = 0, Madison = 99;

    static int Main()
    {
        // phase 1: snapshot audio block + lights, send policy, observer mirror glue
        Run("01 snapshot v47: base 55 B (W11.4: 39 B + generation / velocities) unchanged without audio; audio block 1 + 3 B per playing role; round trip exact", SnapshotAudio);
        Run("02 snapshot validation: truncated / padded / unknown flag bits / mask-length mismatch refused", SnapshotMalformed);
        Run("03 audio quantization: pitch 1/16384 (0 .. 3.99), volume 1/255, NaN / negative -> 0, clamped", Quantization);
        Run("04 send policy: revving while parked (pitch change, same pose) is sent; idle jitter below the step is not; heartbeat kept", RevvingSends);
        Run("05 audio roles: fixed order engine..wind, verified EVP field names bound per car, missing sources stay null", RoleGlue);
        Run("06 observer mirror glue: Play once when not playing, Stop when the holder's source stops, stale stream / pause / disconnect / ExitObserved silent", MirrorGlue);
        Run("07 lights: LightsOn = holder's main_light_object; observer postfix re-applies SetActive + _EmissionColor only on change", LightsGlue);
        // phase 2: one-shot events
        Run("08 VehicleEvent 21 B: round trip, kinds / roles validated, OneShot needs a clip role + pitch", EventCodec);
        Run("09 event filter: duplicates refused, out-of-order within 64 accepted once, u16 wrap, expiry 1 s behind the stream, nothing without a live stream", EventFilter);
        Run("10 event limiter: <= 10 per car per second (FixedUpdate bumps), per car, window resets", EventLimiter);
        Run("11 one-shot glue: engine on only if !startingcar, engine off on the true->false edge, handbrake rising edge, crash = canImpact edge, PlayOneTime clips by identity", OneShotGlue);
        Run("12 replay glue: original calls (PlayOneShot, handbrake Play, ImpactParticle + pitch 0.9..1.1, PlayOneTime) under a replay guard; holder-only capture", ReplayGlue);
        // phase 3: ImpactDeformable state
        Run("13 VehicleDeform codec: type 20, index deltas, <= 1024 B per 100 entries, bounds / part / length validation, mm quantization", DeformCodec);
        Run("14 host book: generation 1 on first sight, holder-only deltas both directions, sparse zero entries, travel = new clean generation, rollover", BookGenerations);
        Run("15 Examples A-D: reconnect reconstructs 250 dents (no window), driver change keeps damage, genuine reset clean on both PCs, delayed old damage refused", ExamplesAtoD);
        Run("16 client mirror: Full parts assemble in order, delta needs the same generation, own holder changes kept, disconnect clears", MirrorRules);
        Run("17 holder diff: only changed vertices, deepened dents, restored vertices as zero entries", HolderDiff);
        Run("18 damage glue: original fields / upload, observer collisions skipped, no generation from local recreation, host holder validation, no charges / persistence", DamageGlue);
        Console.WriteLine("RESULT: " + _passed + " passed, " + _failed + " failed");
        if (_failed > 0) Console.WriteLine("W9.3 TESTS FAILED: " + _failed + " of " + (_passed + _failed));
        else Console.WriteLine("W9.3 TESTS PASSED (" + _passed + ")");
        return _failed == 0 ? 0 : 1;
    }

    static void Run(string name, Action t)
    {
        try { t(); _passed++; Console.WriteLine("PASS  " + name); }
        catch (Exception ex) { _failed++; Console.WriteLine("FAIL  " + name + " :: " + ex.Message); }
    }
    static void Expect(bool c, string m) { if (!c) throw new Exception(m); }

    // ---------------------------------------------------------------- phase 1
    static VehicleSnapshot Snap(VehicleStateFlags f, VehicleAudioState a)
    {
        return new VehicleSnapshot { Id = Ranger, Seq = 7, TimeMs = 123456, Region = Verwood, Pos = new Vec3(10, 2, -30), Rot = new Quat(0, 0.3826834f, 0, 0.9238795f), Flags = f, Fuel = 42.5f, Steer = -12, Audio = a };
    }
    static byte[] Bytes(VehicleSnapshot s) { var w = new NetDataWriter(); s.Write(w); return w.CopyData(); }
    static bool Read(byte[] b, out VehicleSnapshot s) { var r = new NetDataReader(b); r.GetByte(); return VehicleSnapshot.TryRead(r, out s); }

    static VehicleAudioState Revving(float enginePitch)
    {
        var a = default(VehicleAudioState);
        a.Set(VehicleAudioRoles.Engine, true, enginePitch, 0.18f);
        a.Set(VehicleAudioRoles.Turbo, true, 0.9f, 0.03f);
        a.Set(VehicleAudioRoles.Skid, true, 1f, 0f);
        return a;
    }

    static void SnapshotAudio()
    {
        var plain = Snap(VehicleStateFlags.EngineOn | VehicleStateFlags.LightsOn, default(VehicleAudioState));
        var b = Bytes(plain);
        Expect(b.Length == VehicleSnapshot.WireSize && b.Length == 55 && plain.Size == 55, "base snapshot stays 55 B (" + b.Length + ")");
        VehicleSnapshot r;
        Expect(Read(b, out r) && (r.Flags & VehicleStateFlags.LightsOn) != 0 && r.Audio.Mask == 0, "lights bit survives, no audio");
        var a = Revving(1.234f);
        var s = Snap(VehicleStateFlags.EngineOn | VehicleStateFlags.HasAudio, a);
        b = Bytes(s);
        Expect(b.Length == 55 + 1 + 3 * 3 && s.Size == b.Length, "3 playing roles -> 65 B (" + b.Length + ")");
        Expect(Read(b, out r) && r.Audio.Mask == a.Mask && Math.Abs(r.Audio.Pitch(VehicleAudioRoles.Engine) - 1.234f) < 1e-4f && r.Audio.VolumeQ(VehicleAudioRoles.Engine) == VehicleAudioState.QVolume(0.18f)
            && r.Audio.Playing(VehicleAudioRoles.Skid) && r.Audio.Volume(VehicleAudioRoles.Skid) == 0f && !r.Audio.Playing(VehicleAudioRoles.Transmission), "round trip per role");
        var all = default(VehicleAudioState); for (int i = 0; i < VehicleAudioRoles.Count; i++) all.Set(i, true, 1f + i * 0.1f, 0.1f * i);
        b = Bytes(Snap(VehicleStateFlags.HasAudio, all));
        Expect(b.Length == VehicleSnapshot.MaxWireSize && b.Length == 80 && Read(b, out r) && Math.Abs(r.Audio.Pitch(7) - 1.7f) < 1e-4f, "all 8 roles -> 80 B maximum (W11.4: +16)");
    }

    static void SnapshotMalformed()
    {
        var b = Bytes(Snap(VehicleStateFlags.HasAudio, Revving(1f)));
        VehicleSnapshot r;
        var cut = new byte[b.Length - 1]; Array.Copy(b, cut, cut.Length);
        Expect(!Read(cut, out r), "truncated audio block refused");
        var pad = new byte[b.Length + 1]; Array.Copy(b, pad, b.Length);
        Expect(!Read(pad, out r), "trailing byte refused");
        var plain = Bytes(Snap(VehicleStateFlags.EngineOn, default(VehicleAudioState)));
        var padPlain = new byte[plain.Length + 1]; Array.Copy(plain, padPlain, plain.Length);
        Expect(!Read(padPlain, out r), "bytes after a snapshot without HasAudio refused");
        var bad = (byte[])plain.Clone(); bad[1 + 2 + 4 + 4 + 4 + 12 + 8] |= 0x40;
        Expect(Read(bad, out r) && (r.Flags & VehicleStateFlags.StoppedForExit) != 0, "QA3 simulator stop bit accepted");
        bad[1 + 2 + 4 + 4 + 4 + 12 + 8] |= 0x80;
        Expect(!Read(bad, out r), "unknown flag bit 0x80 refused");
        var lie = (byte[])b.Clone(); lie[VehicleSnapshot.WireSize] = 0xFF;   // mask claims 8 roles, 3 present (W11.4: the audio block follows the 55 B base)
        Expect(!Read(lie, out r), "mask / length mismatch refused");
        var ok = Bytes(Snap(VehicleStateFlags.HasAudio, default(VehicleAudioState)));
        Expect(ok.Length == VehicleSnapshot.WireSize + 1 && Read(ok, out r) && r.Audio.Mask == 0, "HasAudio with an empty mask = silent (56 B), accepted");
    }

    static void Quantization()
    {
        Expect(VehicleAudioState.QPitch(1f) == 16384 && VehicleAudioState.QPitch(float.NaN) == 0 && VehicleAudioState.QPitch(-1f) == 0 && VehicleAudioState.QPitch(9f) == 65535, "pitch");
        Expect(VehicleAudioState.QVolume(1f) == 255 && VehicleAudioState.QVolume(2f) == 255 && VehicleAudioState.QVolume(float.NaN) == 0 && VehicleAudioState.QVolume(0.5f) == 128, "volume");
        var a = default(VehicleAudioState); a.Set(3, true, 2f, 1f); a.Set(3, false, 2f, 1f);
        Expect(a.Mask == 0 && a.PitchQ(3) == 0, "stopping a role clears it");
        var b = default(VehicleAudioState); b.Set(0, true, 0.8f, 0.15f); b.Set(7, true, 1.3f, 0.2f);
        Expect(b.PitchQ(0) == VehicleAudioState.QPitch(0.8f) && b.PitchQ(7) == VehicleAudioState.QPitch(1.3f) && b.VolumeQ(7) == VehicleAudioState.QVolume(0.2f) && b.PitchQ(4) == 0, "packed lanes independent");
    }

    static void RevvingSends()
    {
        var p = new VehicleSendPolicy();
        var pos = new Vec3(1, 2, 3); var rot = new Quat(0, 0, 0, 1);
        var f = VehicleStateFlags.EngineOn | VehicleStateFlags.HasAudio;
        Expect(p.ShouldSend(0.0, pos, rot, f, Verwood, Revving(0.80f)), "first send");
        Expect(!p.ShouldSend(0.05, pos, rot, f, Verwood, Revving(0.805f)), "idle jitter below the pitch step: no send");
        Expect(p.ShouldSend(0.10, pos, rot, f, Verwood, Revving(1.10f)) && p.AudioSends == 1, "revving while parked: sent (audio-only)");
        Expect(!p.ShouldSend(0.11, pos, rot, f, Verwood, Revving(1.30f)), "still rate capped at 20 Hz");
        Expect(p.ShouldSend(0.16, pos, rot, f, Verwood, Revving(1.30f)), "next slot carries the new pitch");
        Expect(!p.ShouldSend(1.0, pos, rot, f, Verwood, Revving(1.30f)) && p.ShouldSend(2.2, pos, rot, f, Verwood, Revving(1.30f)), "steady sound: heartbeat only");
        var q = new VehicleSendPolicy(); q.ShouldSend(0, pos, rot, f, Verwood);
        Expect(!q.ShouldSend(0.5, pos, rot, f, Verwood), "old overload unchanged (no audio = no audio change)");
        double audioBytesPerSec = 20 * (39 + 1 + 3 * 3);
        Expect(audioBytesPerSec <= 1000, "worst case while revving: 20 Hz x 49 B = " + audioBytesPerSec + " B/s payload");
    }

    static void RoleGlue()
    {
        Expect(VehicleAudioRoles.Count == 8 && VehicleAudioRoles.Engine == 0 && VehicleAudioRoles.Wind == 7 && VehicleAudioRoles.Names[VehicleAudioRoles.Transmission] == "transmission", "fixed role order (no instance ids on the wire)");
        var st = Src("Plugin", "VehicleSync.State.cs");
        foreach (var f in new[] { "nf(\"Engine\", \"audioSource\")", "nf(\"EngineExtras\", \"turboAudioSource\")", "nf(\"EngineExtras\", \"transmissionAudioSource\")", "nf(\"Wheels\", \"skidAudioSource\")",
            "nf(\"Wheels\", \"offroadAudioSource\")", "nf(\"Drags\", \"hardDragAudioSource\")", "nf(\"Drags\", \"softDragAudioSource\")", "nf(\"Wind\", \"windAudioSource\")" })
            Expect(st.Contains(f), "verified field " + f);
        Expect(st.Contains("if (s != null && s.isPlaying && s.isActiveAndEnabled) st.Set(i, true, s.pitch, s.volume);"), "holder reads what the original computed (no re-simulation)");
        var v = Src("Plugin", "VehicleSync.cs");
        Expect(v.Contains("var audio = ReadAudio(lc);") && v.Contains("lc.Policy.ShouldSend(now, pos, rot, flags, region, audio)") && v.Contains("Steer = steer, Audio = audio, Gen = _view.AuthGen(lc.Id) };"), "holder stream carries the audio block");
    }

    static void MirrorGlue()
    {
        var st = Src("Plugin", "VehicleSync.State.cs");
        string body = Between(st, "void ObservedAudioFrame(double now)", "void StopMirroredAudio(");
        Expect(body.Contains("bool live = lc.HasSnap && now - lc.FollowRecv < 3.0 && Time.timeScale > 0f;"), "stale stream (> 3 s) / paused game -> silent");
        Expect(body.Contains("if (!s.isPlaying)") && body.Contains("if (s.isActiveAndEnabled && s.clip != null) { s.Play(); _audioPlays++; }") && body.IndexOf(".Play()", StringComparison.Ordinal) == body.LastIndexOf(".Play()", StringComparison.Ordinal), "Play only when not already playing (no repeated Play)");
        Expect(body.Contains("s.pitch = Mathf.Lerp(s.pitch, tp, k); s.volume = Mathf.Lerp(s.volume, tv, k);"), "pitch / volume eased between samples");
        Expect(!body.Contains("AudioListener") && !body.Contains("outputAudioMixerGroup"), "player volume settings untouched (source values only)");
        var v = Src("Plugin", "VehicleSync.cs");
        Expect(Between(v, "void OnRemoteDisconnected(string reason)", "_viewRev = uint.MaxValue;").Contains("if (lc.Observed) StopMirroredAudio(lc);"), "disconnect stops mirrored sources");
        Expect(Between(v, "void ExitObserved(LocalCar lc)", "lc.Observed = false;").Contains("StopMirroredAudio(lc);"), "ExitObserved (this PC simulates again) stops them");
        Expect(v.Contains("ObservedAudioFrame(now);   // W9.3") && !v.Contains("EngineAudioFrame("), "speed approximation removed");
    }

    static void LightsGlue()
    {
        var st = Src("Plugin", "VehicleSync.State.cs");
        Expect(st.Contains("return g != null && g.activeInHierarchy;"), "holder reads the original result (main_light_object)");
        string apply = Between(st, "void ApplyLights(LocalCar lc, bool on)", "string StateStats");
        Expect(apply.Contains("if (g == null || g.activeSelf == on) return;") && apply.Contains("g.SetActive(on);") && apply.Contains("Color.white * _ccEmissiveI(lc.Car) : Color.black"), "same SetActive + emissive as CarController.Update IL_0b4a..0c2b, only on change");
        Expect(Between(st, "static void CarUpdatePostfix(object __instance)", "void ApplyLights(").Contains("if (lc.Observed) o.ApplyLights(lc, lc.LightsTarget && lc.HasSnap && o.Now - lc.FollowRecv < 3.0);"), "observer only; stale stream -> off");
        var v = Src("Plugin", "VehicleSync.cs");
        Expect(v.Contains("(ReadLights(lc) ? VehicleStateFlags.LightsOn : VehicleStateFlags.None)") && v.Contains("lc.LightsTarget = (s.Flags & VehicleStateFlags.LightsOn) != 0;"), "LightsOn flag both ways");
        Expect(!st.Contains("brake") || st.Contains("handbrake"), "no invented brake / reverse / indicator lights");
    }

    // ---------------------------------------------------------------- phase 2
    static byte[] EvBytes(VehicleEvent e) { var w = new NetDataWriter(); e.Write(w); return w.CopyData(); }
    static bool EvRead(byte[] b, out VehicleEvent e) { var r = new NetDataReader(b); r.GetByte(); return VehicleEvent.TryRead(r, out e); }

    static void EventCodec()
    {
        var e = new VehicleEvent { Car = Hawk, Seq = 65535, TimeMs = 99999, Kind = VehicleEventKind.OneShot, Role = VehicleClipRole.HardImpact, Local = new Vec3(1.234f, -0.5f, 2.0f), Volume = 0.75f, Pitch = 0.6f };
        var b = EvBytes(e);
        Expect(b.Length == VehicleEvent.WireSize && b.Length == 21 && b[0] == (byte)MsgType.VehicleEvent && (byte)MsgType.VehicleEvent == 19, "21 B, type 19");
        VehicleEvent r;
        Expect(EvRead(b, out r) && r.Car == Hawk && r.Seq == 65535 && r.Kind == VehicleEventKind.OneShot && r.Role == VehicleClipRole.HardImpact && Math.Abs(r.Local.X - 1.23f) < 0.011f && Math.Abs(r.Volume - 0.75f) < 1e-3f && Math.Abs(r.Pitch - 0.6f) < 1e-3f, "round trip");
        Expect(EvRead(EvBytes(new VehicleEvent { Car = Ranger, Seq = 1, Kind = VehicleEventKind.EngineStart }), out r) && r.Kind == VehicleEventKind.EngineStart, "engine start");
        Expect(!EvRead(EvBytes(new VehicleEvent { Car = Ranger, Seq = 1, Kind = VehicleEventKind.EngineStart, Role = VehicleClipRole.Bump }), out r), "role only for OneShot");
        Expect(!EvRead(EvBytes(new VehicleEvent { Car = Ranger, Seq = 1, Kind = VehicleEventKind.OneShot, Role = VehicleClipRole.None, Pitch = 1 }), out r), "OneShot without a clip role refused");
        Expect(!EvRead(EvBytes(new VehicleEvent { Car = Ranger, Seq = 1, Kind = VehicleEventKind.OneShot, Role = VehicleClipRole.Bump, Pitch = 0 }), out r), "OneShot with pitch 0 refused");
        Expect(!EvRead(EvBytes(new VehicleEvent { Car = VehicleIds.None, Seq = 1, Kind = VehicleEventKind.Crash }), out r), "car 0 refused");
        var bad = EvBytes(new VehicleEvent { Car = Ranger, Seq = 1, Kind = VehicleEventKind.Crash }); bad[9] = 9;
        Expect(!EvRead(bad, out r), "unknown kind refused");
        var pad = new byte[22]; Array.Copy(EvBytes(new VehicleEvent { Car = Ranger, Seq = 1, Kind = VehicleEventKind.Crash }), pad, 21);
        Expect(!EvRead(pad, out r), "wrong size refused");
    }

    static VehicleEvent Ev(ushort seq, uint t) { return new VehicleEvent { Car = Ranger, Seq = seq, TimeMs = t, Kind = VehicleEventKind.Handbrake }; }

    static void EventFilter()
    {
        var f = new VehicleEventFilter();
        Expect(f.Check(Ev(1, 1000), false, 1000) == VehicleEventVerdict.NoStream, "no live stream (reconnect / before the first snapshot): nothing replayed");
        Expect(f.Check(Ev(5, 1000), true, 1000) == VehicleEventVerdict.Accept, "first");
        Expect(f.Check(Ev(5, 1000), true, 1000) == VehicleEventVerdict.Duplicate, "duplicate");
        Expect(f.Check(Ev(7, 1050), true, 1050) == VehicleEventVerdict.Accept && f.Check(Ev(6, 1040), true, 1050) == VehicleEventVerdict.Accept && f.Check(Ev(6, 1040), true, 1050) == VehicleEventVerdict.Duplicate, "late unordered event once");
        Expect(f.Check(Ev(8, 500), true, 1700) == VehicleEventVerdict.Expired, "more than 1 s behind the car's stream: expired");
        var g = new VehicleEventFilter();
        Expect(g.Check(Ev(65534, 10), true, 10) == VehicleEventVerdict.Accept && g.Check(Ev(65535, 11), true, 11) == VehicleEventVerdict.Accept && g.Check(Ev(0, 12), true, 12) == VehicleEventVerdict.Accept && g.Check(Ev(1, 13), true, 13) == VehicleEventVerdict.Accept, "u16 wrap");
        Expect(g.Check(Ev(65535, 11), true, 13) == VehicleEventVerdict.Duplicate, "duplicate across the wrap");
        Expect(g.Check(Ev(100, 14), true, 14) == VehicleEventVerdict.Accept && g.Check(Ev(1, 13), true, 14) == VehicleEventVerdict.Expired, "outside the 64 window");
        g.Clear();
        Expect(g.Check(Ev(1, 13), true, 14) == VehicleEventVerdict.Accept, "Clear (reconnect) starts a fresh window");
    }

    static void EventLimiter()
    {
        var l = new VehicleEventLimiter();
        int ok = 0; for (int i = 0; i < 25; i++) if (l.Allow(Ranger, 10.0 + i * 0.02)) ok++;
        Expect(ok == 10, "10 per second (" + ok + ")");
        Expect(l.Allow(Hawk, 10.3), "other car independent");
        Expect(l.Allow(Ranger, 11.01), "new window");
    }

    static void OneShotGlue()
    {
        var st = Src("Plugin", "VehicleSync.State.cs");
        string he = Between(st, "void HolderEvents(LocalCar lc, bool engine, double now)", "void Emit(");
        Expect(he.Contains("if (had && !starting) Emit(lc, VehicleEventKind.EngineStart") && he.Contains("else Emit(lc, VehicleEventKind.EngineStop"), "engine on only after RunCar(startingcar: false); engine off on the edge (ExitRunningCar plays it before engine_running = false)");
        Expect(he.Contains("if (engine != lc.LastEngine && lc.EngineSeen)"), "no event for the state found at binding (scene load / handoff)");
        Expect(Src("Plugin", "VehicleSync.cs").Contains("lc.EngineSeen = false; lc.HandbrakeWas = false; continue; }"), "edges restart whenever this PC stops simulating the car (handoff back and forth: no stale engine-off)");
        Expect(he.Contains("if (hbPlaying && !lc.HandbrakeWas) Emit(lc, VehicleEventKind.Handbrake"), "handbrake rising edge");
        Expect(st.Contains("static void CrashPrefix(object __instance, out bool __state) { __state = _ccCanImpact != null && __instance != null && _ccCanImpact(__instance); }")
            && st.Contains("if (o == null || !__state || __0 == null || _ccCanImpact(__instance)) return;"), "crash = the original's own canImpact true -> false in this call");
        Expect(st.Contains("ReferenceEquals(Clip(_fHardClip, _vaImpacts, va), c)) return VehicleClipRole.HardImpact;"), "EVP clips mapped by identity to stable roles");
        Expect(st.Contains("AccessTools.Method(_vaT, \"PlayOneTime\", new[] { typeof(AudioClip), typeof(Vector3), typeof(float), typeof(float) })"), "the 4-argument overload every caller ends in");
        var v = Src("Plugin", "VehicleSync.cs");
        Expect(v.IndexOf("HolderEvents(lc, engine, now);", StringComparison.Ordinal) < v.IndexOf("lc.LastEngine = engine;", StringComparison.Ordinal) && v.IndexOf("HolderEvents(lc, engine, now);", StringComparison.Ordinal) > 0, "edges read before LastEngine moves on");
    }

    static void ReplayGlue()
    {
        var st = Src("Plugin", "VehicleSync.State.cs");
        string rp = Between(st, "void Replay(LocalCar lc, VehicleEvent e)", "// ---------------------------------------------------------------- observer: continuous audio");
        Expect(rp.Contains("src.PlayOneShot(clip);") && rp.Contains("hb.Play();") && rp.Contains("UnityEngine.Object.Instantiate(pre, world, Quaternion.identity)") && rp.Contains("a.pitch = UnityEngine.Random.Range(0.9f, 1.1f); a.Play();")
            && rp.Contains("_playOneTime.Invoke(lc.Va, new object[] { clip, world, e.Volume, e.Pitch });"), "original calls");
        Expect(rp.Contains("_replayingEv = true;") && rp.Contains("finally { _replayingEv = false; }") && st.Contains("if (o == null || _replayingEv || __0 == null) return;"), "replay never re-captured");
        Expect(rp.Contains("if (src == null || clip == null) return;"), "missing original clip (Shadowhawk engine off) stays silent, no null PlayOneShot");
        string cap = Between(st, "static void OneShotPrefix(", "VehicleClipRole ClipRole(");
        Expect(cap.Contains("if (lc == null || !lc.Mine || lc.IsProxy || !lc.Active) return;"), "only the simulating holder captures");
        string ev = Between(st, "void OnVehicleEvent(NetPacketReader r)", "void Replay(");
        Expect(ev.Contains("FleetView.SenderSimulates(rec, _other, _region)") && ev.Contains("c.Observed && c.Active"), "only from the committed holder, only on an observed car");
        Expect(st.Contains("_node.Send(_ew, DeliveryMethod.ReliableUnordered, SessionNode.ChannelVehicle);"), "reliable, deduplicated by sequence");
        Expect(Src("Plugin", "VehicleSync.cs").Contains("if (type == (byte)MsgType.VehicleEvent) { OnVehicleEvent(r); return; }"), "dispatch");
    }

    // ---------------------------------------------------------------- phase 3: ImpactDeformable state
    static List<DeformEntry> Dents(params int[] idx)
    {
        var l = new List<DeformEntry>();
        foreach (var i in idx) l.Add(new DeformEntry { Index = i, X = (short)(-i % 300), Y = 12, Z = (short)(i % 7 == 0 ? 0 : -45) });
        return l;
    }
    static DeformMsg Delta(ushort car, ushort gen, int region, int n, List<DeformEntry> e) { return new DeformMsg { Kind = DeformKind.Delta, Car = car, Gen = gen, Region = region, VertexCount = n, Part = 0, Parts = 1, Entries = e }; }
    static byte[] DBytes(DeformMsg m, List<DeformEntry> src, int start, int count) { var w = new NetDataWriter(); m.Write(w, src, start, count); return w.CopyData(); }
    static bool DRead(byte[] b, out DeformMsg m) { var r = new NetDataReader(b); r.GetByte(); return DeformMsg.TryRead(r, out m); }

    static void DeformCodec()
    {
        var e = Dents(3, 4, 900, 20000, 20001);
        var m = Delta(Ranger, 7, Verwood, 30000, e);
        var b = DBytes(m, e, 0, e.Count);
        Expect(b[0] == (byte)MsgType.VehicleDeform && (byte)MsgType.VehicleDeform == 20 && b.Length == DeformMsg.Size(e, 0, e.Count), "type 20, size formula (" + b.Length + " B)");
        DeformMsg r;
        Expect(DRead(b, out r) && r.Kind == DeformKind.Delta && r.Gen == 7 && r.Region == Verwood && r.VertexCount == 30000 && r.Entries.Count == 5 && r.Entries[3].Index == 20000 && r.Entries[2].X == e[2].X && r.Entries[4].Z == e[4].Z, "round trip (index deltas)");
        var full = new List<DeformEntry>(); for (int i = 0; i < DeformMsg.MaxEntries; i++) full.Add(new DeformEntry { Index = i * 250, X = 32767, Y = -32768, Z = 1 });
        int worst = DeformMsg.Size(full, 0, full.Count);
        Expect(worst <= 1024, "100 entries <= 1024 B even with 2-byte gaps (" + worst + " B)");
        var bad = DBytes(Delta(Ranger, 7, Verwood, 900, e), e, 0, e.Count);
        Expect(!DRead(bad, out r), "index beyond the vertex count refused");
        var pad = new byte[b.Length + 1]; Array.Copy(b, pad, b.Length);
        Expect(!DRead(pad, out r), "trailing bytes refused");
        var req = DBytes(new DeformMsg { Kind = DeformKind.Request, Car = Hawk, Region = Regions.None, Part = 0, Parts = 1 }, new List<DeformEntry>(), 0, 0);
        Expect(DRead(req, out r) && r.Kind == DeformKind.Request && r.Entries.Count == 0 && req.Length == DeformMsg.HeaderSize, "request (" + req.Length + " B)");
        var fp = DBytes(new DeformMsg { Kind = DeformKind.Full, Car = Hawk, Gen = 2, Region = Madison, VertexCount = 30000, Part = 3, Parts = 3 }, e, 0, 1);
        Expect(!DRead(fp, out r), "part index outside the part count refused");
        Expect(DeformEntry.Q(0.0126f) == 13 && DeformEntry.Q(-40f) == short.MinValue && DeformEntry.Q(float.NaN) == 0, "mm quantization, clamped");
    }

    static void BookGenerations()
    {
        var book = new DeformBook();
        Expect(book.NoteRegion(Ranger, Verwood), "first sight: generation 1");
        DeformState s; book.TryGet(Ranger, out s);
        Expect(s.Gen == 1 && s.Region == Verwood && s.Offsets.Count == 0, "clean");
        Expect(book.ApplyDelta(1, 1, Delta(Ranger, 1, Verwood, 5000, Dents(10, 11, 12))) == DeformVerdict.Accepted && s.Offsets.Count == 3 && s.VertexCount == 5000, "holder P1 dents");
        Expect(book.ApplyDelta(2, 2, Delta(Ranger, 1, Verwood, 5000, Dents(13))) == DeformVerdict.Accepted && s.Offsets.Count == 4, "P2 -> P1 direction: holder P2 dents, host validates");
        Expect(!book.NoteRegion(Ranger, Verwood) && s.Offsets.Count == 4, "same region (local reload, handoff, reconnect): no reset");
        var zero = new List<DeformEntry> { new DeformEntry { Index = 10 } };
        Expect(book.ApplyDelta(1, 1, Delta(Ranger, 1, Verwood, 5000, zero)) == DeformVerdict.Accepted && !s.Offsets.ContainsKey(10), "zero offset = vertex back at its original (sparse)");
        Expect(book.ApplyDelta(2, 1, Delta(Ranger, 1, Verwood, 5000, Dents(20))) == DeformVerdict.NotHolder, "non-holder refused");
        Expect(book.ApplyDelta(1, 1, Delta(Ranger, 1, Verwood, 4999, Dents(20))) == DeformVerdict.VertexMismatch, "other mesh refused");
        Expect(book.ApplyDelta(1, 1, Delta(Hawk, 1, Verwood, 5000, Dents(20))) == DeformVerdict.NoBook, "unknown car refused");
        Expect(book.NoteRegion(Ranger, Madison) && s.Gen == 2 && s.Region == Madison && s.Offsets.Count == 0 && s.VertexCount == 0, "car travelled = genuine original reset: generation 2, clean");
        Expect(!book.NoteRegion(Ranger, Regions.None) && !book.NoteRegion(Ranger, 12345) && s.Gen == 2, "unplaced / unknown region ignored");
        var w = new DeformState(); w.Reset(ushort.MaxValue, Verwood);
        Expect(DeformState.NextGen(ushort.MaxValue) == 1 && DeformState.NextGen(1) == 2, "rollover skips 0 (= unknown)");
    }

    static void ExamplesAtoD()
    {
        // host book + client mirror wired like DamageSync (host -> client Full / Delta, client -> host Delta)
        var book = new DeformBook(); var mirror = new DeformMirror();
        Func<ushort, List<DeformMsg>> full = car =>
        {
            DeformState s; book.TryGet(car, out s); var l = s.List(); var res = new List<DeformMsg>();
            int parts = Math.Max(1, (l.Count + DeformMsg.MaxEntries - 1) / DeformMsg.MaxEntries);
            for (int p = 0; p < parts; p++)
            {
                int st = p * DeformMsg.MaxEntries, n = Math.Max(0, Math.Min(DeformMsg.MaxEntries, l.Count - st));
                var b = DBytes(new DeformMsg { Kind = DeformKind.Full, Car = car, Gen = s.Gen, Region = s.Region, VertexCount = s.VertexCount, Rev = s.Rev, Part = (ushort)p, Parts = (ushort)parts }, l, st, n);
                DeformMsg m; Expect(DRead(b, out m), "full part decodes"); res.Add(m);
            }
            return res;
        };
        book.NoteRegion(Ranger, Verwood);
        var many = new List<DeformEntry>(); for (int i = 0; i < 250; i++) many.Add(new DeformEntry { Index = i * 3, X = 5, Y = -7, Z = 9 });
        Expect(book.ApplyDelta(1, 1, Delta(Ranger, 1, Verwood, 9000, many)) == DeformVerdict.Accepted, "P1 drives: 250 deformed vertices (more than any impact window)");
        // Example A: P2 reconnects / reloads -> clean local object reconstructs the complete state, the host book is untouched
        mirror.Clear();
        var fparts = full(Ranger);
        Expect(fparts.Count == 3, "3 parts");
        DeformMirror.Result last = DeformMirror.Result.Ignored; foreach (var p in fparts) last = mirror.OnHost(p);
        DeformState c; mirror.TryGet(Ranger, out c); DeformState h; book.TryGet(Ranger, out h);
        Expect(last == DeformMirror.Result.Replaced && c.Offsets.Count == 250 && c.Gen == 1 && h.Offsets.Count == 250 && h.Gen == 1, "A: complete state reconstructed, P2's clean object did not repair P1's car");
        // Example C: driver change P1 -> P2 without a genuine reset -> damage stays, P2 continues the same generation
        Expect(!book.NoteRegion(Ranger, Verwood) && book.ApplyDelta(2, 2, Delta(Ranger, 1, Verwood, 9000, Dents(4000))) == DeformVerdict.Accepted && h.Offsets.Count == 251, "C: driver change keeps the damage; new holder adds to it");
        // Example B: genuine original reset (the car travels with its driver: MainScene recreation) -> both PCs clean
        Expect(book.NoteRegion(Ranger, Hideout), "B: new generation");
        foreach (var p in full(Ranger)) last = mirror.OnHost(p);
        mirror.TryGet(Ranger, out c);
        Expect(last == DeformMirror.Result.Replaced && c.Gen == 2 && c.Offsets.Count == 0 && c.Region == Hideout && h.Offsets.Count == 0, "B: repaired state on both PCs");
        // Example D: a delayed damage message of the old generation after the reset -> refused, no dent on the repaired car
        Expect(book.ApplyDelta(2, 2, Delta(Ranger, 1, Verwood, 9000, Dents(77))) == DeformVerdict.StaleGeneration && h.Offsets.Count == 0, "D: old generation refused");
        Expect(book.ApplyDelta(2, 2, Delta(Ranger, 2, Verwood, 9000, Dents(77))) == DeformVerdict.WrongRegion, "D: old region refused");
        Expect(mirror.OnHost(Delta(Ranger, 1, Verwood, 9000, Dents(77))) == DeformMirror.Result.NeedFull && c.Offsets.Count == 0, "D: client ignores an old-generation host delta, asks for the Full");
    }

    static void MirrorRules()
    {
        var m = new DeformMirror();
        Expect(m.OnHost(Delta(Hawk, 1, Madison, 100, Dents(1))) == DeformMirror.Result.NeedFull, "delta before any Full -> request");
        var f0 = new DeformMsg { Kind = DeformKind.Full, Car = Hawk, Gen = 4, Region = Madison, VertexCount = 100, Part = 0, Parts = 2, Entries = Dents(1, 2) };
        var f1 = new DeformMsg { Kind = DeformKind.Full, Car = Hawk, Gen = 4, Region = Madison, VertexCount = 100, Part = 1, Parts = 2, Entries = Dents(3) };
        Expect(m.OnHost(f0) == DeformMirror.Result.Partial, "partial");
        DeformState s; Expect(!m.TryGet(Hawk, out s), "nothing replaced before the last part");
        Expect(m.OnHost(f1) == DeformMirror.Result.Replaced && m.TryGet(Hawk, out s) && s.Offsets.Count == 3, "assembled");
        Expect(m.OnHost(new DeformMsg { Kind = DeformKind.Full, Car = Hawk, Gen = 4, Region = Madison, VertexCount = 100, Part = 1, Parts = 2, Entries = Dents(9) }) == DeformMirror.Result.NeedFull, "orphan part -> request");
        Expect(m.OnHost(Delta(Hawk, 4, Madison, 100, Dents(50))) == DeformMirror.Result.Applied && s.Offsets.Count == 4, "delta of the same generation");
        Expect(m.OnOwn(Hawk, 4, Madison, 100, Dents(60)) && s.Offsets.Count == 5, "own holder changes kept for a local reload");
        Expect(!m.OnOwn(Hawk, 3, Madison, 100, Dents(61)), "own change of another generation not kept");
        m.Clear(); Expect(!m.TryGet(Hawk, out s), "disconnect clears; the host's Full follows the reconnect");
    }

    static void HolderDiff()
    {
        int n = 6; var cur = new short[n * 3];
        var known = new SortedDictionary<int, DeformEntry>();
        Expect(DeformDiff.Changes(cur, n, known).Count == 0, "clean car: nothing to send");
        cur[3 * 2 + 1] = -30; cur[3 * 5] = 4;
        var ch = DeformDiff.Changes(cur, n, known);
        Expect(ch.Count == 2 && ch[0].Index == 2 && ch[0].Y == -30 && ch[1].Index == 5, "new dents only, sorted");
        foreach (var e in ch) known[e.Index] = e;
        Expect(DeformDiff.Changes(cur, n, known).Count == 0, "unchanged after commit");
        cur[3 * 2 + 1] = -31; cur[3 * 5] = 0;
        ch = DeformDiff.Changes(cur, n, known);
        Expect(ch.Count == 2 && ch[0].Y == -31 && ch[1].Zero, "deepened dent + vertex restored (zero entry)");
    }

    static void DamageGlue()
    {
        var d = Src("Plugin", "DamageSync.cs");
        Expect(d.Contains("AccessTools.Field(_idT, \"deformedVertices\")") && d.Contains("AccessTools.Field(mc, \"Vertices\")") && d.Contains("AccessTools.Method(_idT, \"ImmediateApplyChanges\", Type.EmptyTypes)"), "original fields / upload method");
        Expect(Between(d, "static bool CollisionPrefix(Component __instance)", "static void AppliedPostfix(").Contains("if (i.Simulated(cd.Id, out sim) && !sim) { i._blocked++; return false; }"), "observer collisions never deform (no independent observer damage)");
        Expect(Between(d, "static void AppliedPostfix(Component __instance)", "bool Simulated(").Contains("if (i == null || _applying || __instance == null) return;"), "replayed state never re-reported");
        string rec = Between(d, "void Reconstruct(CarDef cd, int region, double now)", "void ApplyFull(");
        Expect(rec.Contains("if (s.Region != region) return;") && !rec.Contains("NoteRegion") && !rec.Contains("Reset("), "a fresh local object never starts a generation (Example A)");
        string gens = Between(d, "void HostGenerations()", "void HostDelta(");
        Expect(gens.Contains("if (kv.Value.Reserved) continue;") && gens.Contains("_book.NoteRegion(kv.Key, kv.Value.Region)"), "generation only from the committed car region (genuine travel reset)");
        Expect(Between(d, "void HostDelta(DeformMsg m)", "void SendFull(").Contains("_book.ApplyDelta(_world.RemoteSlot, _veh.HolderOf(m.Car), m)"), "host validates the committed holder");
        Expect(d.Contains("foreach (var kv in _book.All) SendFull(kv.Key, kv.Value);"), "reconnect = Full state, nothing reset");
        Expect(!d.Contains("moneyAm") && !d.Contains("SpawnCostRepair") && !d.Contains("SPrefs") && !d.Contains("FBPP"), "no charges, no persistence (original non-persistent deformation)");
        Expect(d.Contains("_node.Send(_w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable);"), "reliable ordered (parts in order)");
        Expect(!Src("Plugin", "VehicleSync.cs").Contains("VehicleDamage"), "no EVP.VehicleDamage special case left");
    }

    // ---------------------------------------------------------------- helpers
    static string Between(string s, string a, string b)
    {
        int i = s.IndexOf(a, StringComparison.Ordinal); if (i < 0) throw new Exception("missing: " + a);
        int j = s.IndexOf(b, i + a.Length, StringComparison.Ordinal); if (j < 0) throw new Exception("missing end: " + b);
        return s.Substring(i, j - i);
    }
    static string Root()
    {
        var dir = AppDomain.CurrentDomain.BaseDirectory;
        for (int i = 0; i < 6 && dir != null; i++) { if (Directory.Exists(Path.Combine(dir, "src"))) return dir; dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar)); }
        throw new Exception("repository root not found");
    }
    static string Src(string dir, string f) { return File.ReadAllText(Path.Combine(Root(), "src", dir, f)).Replace("\r\n", "\n"); }
}
