// W11.2 (P1 / D5) pursuit continuity on a partial arrest.
// 0.38.1: GotCaught of one occupant -> NerPolice.OnCaught -> EndLocal(remove) destroyed that PC's officers / cars / helicopter at
// once (the single-player cleanup) although the other occupant was still pursued in the same car; the survivor's own pursuit then
// ended through the original escape path and, after the split, UnifiedPursuit gave the survivor `Leave` (borrowed level).
// The arrested PC cannot keep simulating its units: the caught screen freezes it (GameManager.GotCaught IL_00b2 timeScale 0).
// Now, when the teammate is still pursued (snapshot LifeFlags.Pursuit, present, not down):
//   Arrested PC: its pursuit ends for ITS player only (original GotCaught path: its wanted state; epoch++ refuses its pending
//     SpawnDelayPolice / PolicemanKilledResponse steps; spawnedCopsAmount 0, spawnedHeli false). Its living officers / cars that
//     still take part (a car driving away already ran One_Police_Less) are HANDED: NER event Handover (original state bits, car
//     link, reachDist), dropped from its Police_Manager lists, released to the teammate's PC (NerWorld.ReleaseTo: shown here like
//     the other PC's units - gated, untagged, PoliceCarRaycast off). The helicopter is removed as before (the teammate's budget
//     spawns its own, UnifiedPursuit.HeliGate).
//   Survivor's PC: its copy of each unit becomes its own (NerWorld.Adopt): un-gated (RichAI back on, tags and PoliceCarRaycast
//     restored), the ORIGINAL initialisation that binds a unit to a player runs (CopCar.Awake IL_0000..IL_006f: agent, player, PS,
//     was_police_stealth, siren; PolicemanAI.OnEnable IL_0000..IL_016e incl. spawned_policemen.Add IL_0134), the car joins
//     spawned_cars and spawnedCopsAmount + 1 (= SpawnDelayPolice d__46 IL_011e..IL_0146: Policeman, spawned_cars.Add, amount + 1,
//     so the original budget spawns no extra wave and End_Chase waits for these cars too), the carried state bits are written
//     back (no check-out restart: CopCar.OnEnable -> StartCheckOut is not run), the officer -> car link (MyCar) restored, the
//     units join this PC's pursuit (its arrest / escape cleanup covers them). Identity (NER key), pose, clip, siren, lights and
//     minimap stay; the survivor's PC announces the units with a Spawn record, so the arrested PC follows the new owner.
//   Survivor's liability: UnifiedPursuit.TeammateArrested keeps the vehicle level as personal (no Leave / Shed at the split).
using System;
using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed partial class NerPolice
    {
        Func<object, bool>[] _carGet, _copGet; Action<object, bool>[] _carSet, _copSet;
        static readonly string[] CarBitFields = { "sirensWorking", "drivingToScene", "drivingAway", "driveAtPlayer", "policeManSpawn", "doorOpened", "sees_player", "enteredPossesion", "siren1" };
        static readonly string[] CopBitFields = { "chase", "sees_player", "caught", "backToCar", "idling", "checkOutLocation", "seesPlayerChase" };
        Func<object, float> _carReach; Action<object, float> _carSetReach; Action<object, GameObject> _carSetPoliceman, _copSetCar;
        System.Reflection.MethodInfo _carAwakeM, _copEnableM; Func<object, int> _pmAmount;
        bool _handOk;
        long _handOvers, _handedUnits, _adopted, _adoptFailed;

        void InstallHandover(Type pmT, Type carT)
        {
            var copT = _copT;
            _carGet = new Func<object, bool>[CarBitFields.Length]; _carSet = new Action<object, bool>[CarBitFields.Length];
            _copGet = new Func<object, bool>[CopBitFields.Length]; _copSet = new Action<object, bool>[CopBitFields.Length];
            bool ok = true;
            for (int i = 0; i < CarBitFields.Length; i++) { _carGet[i] = Fast.Getter<bool>(carT, CarBitFields[i]); _carSet[i] = Fast.Setter<bool>(carT, CarBitFields[i]); ok &= _carGet[i] != null && _carSet[i] != null; }
            for (int i = 0; i < CopBitFields.Length; i++) { _copGet[i] = Fast.Getter<bool>(copT, CopBitFields[i]); _copSet[i] = Fast.Setter<bool>(copT, CopBitFields[i]); ok &= _copGet[i] != null && _copSet[i] != null; }
            _carReach = Fast.Getter<float>(carT, "reachDist"); _carSetReach = Fast.Setter<float>(carT, "reachDist"); _carSetPoliceman = Fast.Setter<GameObject>(carT, "Policeman");
            _copSetCar = Fast.Setter<GameObject>(copT, "MyCar"); _pmAmount = Fast.Getter<int>(pmT, "spawnedCopsAmount");
            _carAwakeM = AccessTools.Method(carT, "Awake", Type.EmptyTypes); _copEnableM = AccessTools.Method(copT, "OnEnable", Type.EmptyTypes);
            _handOk = ok && _carReach != null && _carSetReach != null && _carSetPoliceman != null && _copSetCar != null && _pmAmount != null && _carAwakeM != null && _copEnableM != null;
            if (!_handOk) throw new Exception("original police handover members incomplete (CopCar / PolicemanAI state bits, reachDist, Policeman, MyCar, spawnedCopsAmount, Awake, OnEnable)");
        }

        static int Pack(Func<object, bool>[] get, object o) { int b = 0; for (int i = 0; i < get.Length; i++) if (get[i](o)) b |= 1 << i; return b; }
        static void Unpack(Action<object, bool>[] set, object o, int bits) { for (int i = 0; i < set.Length; i++) set[i](o, (bits & (1 << i)) != 0); }

        // OnCaught: the teammate the units are handed to, 0 = the original removal
        byte HandTarget()
        {
            if (W == null || !_handOk || !_repOk) return 0;
            var tv = W.Players.Teammate();
            int units = 0; var pm = _pm; var cars = pm != null ? _pmCars(pm) as IList : null; var cops = pm != null ? _pmCops(pm) as IList : null;
            if (cars != null) units += cars.Count; if (cops != null) units += cops.Count;
            return PursuitHandover.HandOver(W.TeammateHere, tv.Connected && tv.HasData, tv.Pursued, tv.Down, units) ? W.Other : (byte)0;
        }

        // ---- arrested PC ----
        void HandOver(object pm, byte to, out int officers, out int cars, out int helis)
        {
            officers = 0; cars = 0; helis = 0;
            var carList = _pmCars(pm) as IList;
            if (carList != null) foreach (var x in carList) { var cc = x as Component; if (cc != null) AddCar(cc.gameObject); }
            var handedCars = new HashSet<int>();
            foreach (var g in _cars)   // cars first: the officers' events refer to them
            {
                if (g == null) continue;
                Component car = g.GetComponent(_carT); var e = PoliceOf(car);
                bool away = car != null && _carAway != null && _carAway(car);
                if (e != null && PursuitHandover.Handable(e.Alive, e.Local, away))
                {
                    W.Emit(e, NerEventKind.Handover, Pack(_carGet, car), _carReach(car), e.T.position);
                    Release(e, to); handedCars.Add(g.GetInstanceID()); cars++;
                }
                else UnityEngine.Object.Destroy(g);
            }
            var cops = _pmCops(pm) as IList;
            if (cops != null)
                for (int k = cops.Count - 1; k >= 0; k--)
                {
                    var cop = cops[k] as Component;
                    if (cop == null) { cops.RemoveAt(k); continue; }
                    if (!Owned(cop)) continue;
                    cops.RemoveAt(k);
                    var e = PoliceOf(cop); var myCar = _copCar(cop); var carE = myCar != null ? PoliceOf(myCar.GetComponent(_carT)) : null;
                    if (e != null && PursuitHandover.Handable(e.Alive, e.Local, false))
                    {
                        uint carSerial = carE != null && myCar != null && handedCars.Contains(myCar.GetInstanceID()) ? NerKinds.IdOf(carE.Key) & 0xFFFFFFu : 0u;
                        W.Emit(e, NerEventKind.Handover, PursuitHandover.OfficerArg(Pack(_copGet, cop), carSerial), 0f, e.T.position);
                        Release(e, to); officers++;
                    }
                    else UnityEngine.Object.Destroy(cop.gameObject);
                }
            if (carList != null)
                for (int k = carList.Count - 1; k >= 0; k--) { var cc = carList[k] as Component; if (cc == null || _carIds.Contains(cc.gameObject.GetInstanceID())) carList.RemoveAt(k); }
            foreach (var g in _helis) if (g != null) { UnityEngine.Object.Destroy(g); helis++; }
            _pmSetAmount(pm, 0); _pmSetHeli(pm, false);
            _handOvers++; _handedUnits += officers + cars; _removedHelis += helis;
        }

        void Release(NerEntity e, byte to)
        {
            var a = ActorsOf(e.Kind); if (a != null) a.Forget(e);
            W.ReleaseTo(e, to);
            var p = Pof(e); if (p != null) ObserverOnly(e.Go, p);
            if (!_remote.Contains(e)) _remote.Add(e);
        }

        // the observer rules of Spawn (CodenameAI.CallOffPolice tags, PoliceCarRaycast) for a unit shown here; remembered for an adoption
        void ObserverOnly(GameObject go, P p)
        {
            if (go == null) return;
            foreach (var tr in go.GetComponentsInChildren<Transform>(true)) if (tr.CompareTag("Policeman") || tr.CompareTag("PoliceCar")) { p.Tags.Add(new KeyValuePair<Transform, string>(tr, tr.tag)); tr.tag = "Untagged"; _untagged++; }
            if (_raycastT != null) foreach (var rc in go.GetComponentsInChildren(_raycastT, true)) { var b = rc as Behaviour; if (b != null && b.enabled) { b.enabled = false; p.Raycasts.Add(b); _raycastOff++; } }
        }

        // ---- survivor's PC ----
        void Adopt(NerEntity e, NerEvent ev)
        {
            var p = Pof(e); var o = e.Native;
            if (!_handOk || p == null || !e.Remote || e.Owner != ev.Owner || !e.Alive) { _adoptFailed++; W.Log.Warn("POLICE handover of " + e + " from P" + ev.Owner + " not adoptable (no copy / owner mismatch)"); return; }
            var pm = LocalPm(); var ps = pm != null ? PsOf(pm) : null;
            if (ps == null) { _adoptFailed++; return; }
            if (_psChase(ps) && !(_active && ReferenceEquals(pm, _pm))) OnChase(pm);
            _remote.Remove(e);
            W.Adopt(e, e.Rx.Life);
            var acts = ActorsOf(e.Kind); if (acts != null) acts.Exclude(e.Iid, ev.Owner);   // W11.3 (G2): never re-acquires the arrested player (life ended)
            foreach (var kv in p.Tags) if (kv.Key != null) kv.Key.tag = kv.Value; p.Tags.Clear();
            foreach (var b in p.Raycasts) if (b != null) b.enabled = true; p.Raycasts.Clear();
            Spawning = true;   // no second registration by the Awake / OnEnable postfixes: the entity keeps its key
            try
            {
                if (e.Kind == NerKind.PoliceCar)
                {
                    _carAwakeM.Invoke(o, null);                       // CopCar.Awake: agent, player, GM, PS, was_police_stealth, siren
                    _carSetReach(o, ev.F); _carSetPoliceman(o, _pmWoman(pm) as GameObject);
                    Unpack(_carSet, o, ev.Arg);
                    var list = _pmCars(pm) as IList; if (list != null && !list.Contains(o)) list.Add(o);
                    _pmSetAmount(pm, _pmAmount(pm) + 1);
                    if (_active && ReferenceEquals(pm, _pm)) AddCar(e.Go);
                }
                else if (e.Kind == NerKind.Officer)
                {
                    uint serial = PursuitHandover.OfficerCar(ev.Arg); GameObject car = null;
                    if (serial != 0) { NerEntity ce; if (W.TryEntity(NerKinds.Key(NerKind.PoliceCar, NerKinds.DynamicId(ev.Owner, serial)), out ce) && ce.Alive) car = ce.Go; }
                    if (car != null) _copSetCar(o, car);
                    _copEnableM.Invoke(o, null);                      // PolicemanAI.OnEnable: agent, player, PS, chase_speed, maxCheck, spawned_policemen.Add
                    Unpack(_copSet, o, PursuitHandover.OfficerBits(ev.Arg));
                }
            }
            catch (Exception ex) { _adoptFailed++; W.Log.Warn("POLICE adoption of " + e + " incomplete (" + ex.Message + ")"); }
            finally { Spawning = false; }
            W.Emit(e, NerEventKind.Spawn, 0, 0f, e.T.position, W.RecordOf(e));   // the arrested PC's book follows the new owner
            _adopted++;
            W.Log.Info("POLICE " + e + " of P" + ev.Owner + "'s pursuit (P" + ev.Owner + " arrested) now pursues P" + W.Me + " from this PC (original " + (e.Kind == NerKind.PoliceCar ? "CopCar.Awake, spawned_cars + budget" : "PolicemanAI.OnEnable") + "; same entity, no respawn)");
        }

        string HandoverStats { get { return " | handover " + _handOvers + " units " + _handedUnits + " adopted " + _adopted + " failed " + _adoptFailed + (_handOk ? "" : " (members missing)"); } }
    }
}
