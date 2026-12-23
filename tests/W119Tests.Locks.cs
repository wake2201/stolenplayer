// 0.1.9 B: keypad locks (ElectricLock) and weld locks (WeldDoor) as shared interactables.
using System;
using System.Collections.Generic;
using System.Linq;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static partial class W119Tests
{
    static partial void RegisterLocks()
    {
        Run("B.01 rules: either player's unlock commits once, repeated = Unchanged, never locked again, other epoch / region refused", LockRules);
        Run("B.02 host book: another lock stays locked, a new region epoch starts locked, page round trip for a late joiner", LockBook);
        Run("B.03 IL: every keypad path ends in DisableLock; nothing sets ElectricLock.locked back; Start re-tags its doors", LockIl);
        Run("B.04 IL: WeldDoor opens its doors and destroys itself at 100 % in Update", WeldIl);
        Run("B.05 source: capture, late Start, shared door tag, unaccepted unlocks offered again, no foreign lock statistic", LockSource);
        Run("B.06 real scenes: keypad and weld locks are identified without ambiguity", LockScenes);
    }
    static InteractRequest Lock(ObjectKind k, uint hash, byte state = 1, ushort epoch = 3) { return new InteractRequest { Ns = 99, Epoch = epoch, Kind = k, Hash = hash, Op = InteractOp.Set, State = state }; }

    static void LockRules()
    {
        foreach (var k in new[] { ObjectKind.ElectricLock, ObjectKind.WeldDoor })
        {
            string why; var none = new InteractEntry { Kind = k, Hash = 7 };
            for (byte who = 1; who <= 2; who++) Expect(InteractRules.Decide(Lock(k, 7), none, true, who, 3, 999, out why) == ProposalCode.Accepted, k + " by P" + who + ": " + why);
            var open = InteractRules.Apply(none, Lock(k, 7), 2);
            Expect(open.State == InteractRules.Unlocked && open.Holder == 0, "unlocked, no reservation");
            Expect(InteractRules.Decide(Lock(k, 7), open, true, 1, 3, 0, out why) == ProposalCode.Unchanged, "second hack changes nothing");
            Expect(InteractRules.Decide(Lock(k, 7, 0), open, true, 1, 3, 0, out why) == ProposalCode.Stale, "never locked again: " + why);
            Expect(InteractRules.Decide(Lock(k, 7, 1, 2), none, true, 2, 3, 0, out why) == ProposalCode.Stale, "other epoch");
            Expect(InteractRules.Decide(Lock(k, 7), none, false, 2, 3, 0, out why) == ProposalCode.NotAuthorized, "other region");
            var res = Lock(k, 7); res.Op = InteractOp.Reserve; Expect(InteractRules.Decide(res, none, true, 2, 3, 0, out why) == ProposalCode.Invalid, "no reservation");
            InteractRequest back; Expect(InteractRequest.TryParse(Lock(k, 7).ToBytes(), out back) && back.Kind == k && back.State == 1, "wire");
            Expect(InteractRules.PageKey(k, 5).Length <= 16, "page key");
        }
    }
    static void LockBook()
    {
        var b = new InteractBook(); b.SetEpoch(99, 3); string why; var l = new List<InteractEntry>();
        Expect(b.Handle(2, Lock(ObjectKind.ElectricLock, 7), true, 0, out why) == ProposalCode.Accepted, "client hack");
        Expect(b.Handle(1, Lock(ObjectKind.ElectricLock, 7), true, 0, out why) == ProposalCode.Unchanged, "duplicate");
        Expect(b.Get(99, ObjectKind.ElectricLock, 8).State == 0 && b.Get(99, ObjectKind.WeldDoor, 7).State == 0, "unrelated locks untouched");
        b.Entries(99, ObjectKind.ElectricLock, l); ushort ep; var got = new List<InteractEntry>();
        Expect(InteractPage.TryRead(InteractPage.Write(3, l, 0, l.Count), out ep, got) && ep == 3 && got.Count == 1 && got[0].Hash == 7 && got[0].State == 1, "late joiner page");
        b.SetEpoch(99, 4); Expect(b.Get(99, ObjectKind.ElectricLock, 7).State == 0, "reloaded region starts locked like the original scene");
    }
    static void LockIl()
    {
        var s = Stores("ElectricLock", "locked"); // the field initializer and DisableLock
        Expect(string.Join(",", s.ToArray()) == "ElectricLock..ctor,ElectricLock.DisableLock", "locked stores: " + string.Join(",", s.ToArray()));
        var callers = AllMethods().Where(m => Count(m, "DisableLock") > 0).Select(m => m.DeclaringType.Name + "." + m.Name).OrderBy(x => x).ToArray();
        Expect(callers.Length == 3 && callers.Contains("PlayerScript.Hacking_Complete") && callers.Contains("SecurityPanel.PanelDeactivate"), "callers: " + string.Join(",", callers));
        Expect(HasText(M("ElectricLock", "Start"), "ElectricDoor") && HasText(M("ElectricLock", "DisableLock"), "Door"), "door tags");
        Expect(Stores("SecurityPanel", "working").Contains("SecurityPanel.Start"), "a late panel Start re-arms");
    }
    static void WeldIl()
    {
        var u = M("WeldDoor", "Update");
        Expect(HasFloat(u, 100f) && HasText(u, "Door") && Count(u, "Destroy") == 1 && Count(u, "openedLocks") == 2, "Update facts");
        Expect(!T("WeldDoor").Methods.Any(m => m.HasBody && m.Name != "Update" && Count(m, "Destroy") > 0), "only Update opens it");
    }
    static void LockSource()
    {
        var src = Source("src/Plugin/InteractSync.cs");
        foreach (var hook in new[] { "_disableLock, null, \"LockPost\"", "(_elockT, \"Start\"), null, \"LockStarted\"", "(_panelT, \"Start\"), null, \"PanelStarted\"", "(_weldT, \"Update\"), \"WeldPre\"" }) Expect(src.Contains(hook), "hook " + hook);
        Expect(src.Contains("_elocked(c) || TaggedElectric(_elockDoors(c))"), "a door shared by two keypads follows its tag");
        Expect(Body(src, "void Unlocked(Component c, ObjectKind k)").Contains("_owed[key] = r"), "kept until the committed state shows it");
        Expect(Body(src, "public void Update()").Contains("OfferOwed();") && Body(src, "void OfferOwed()").Contains("_owedTries > 20"), "bounded repeat");
        string weld = src.Substring(src.IndexOf("case ObjectKind.WeldDoor:"), 900);
        Expect(weld.Contains("d.tag = \"Door\"") && !weld.Contains("_openedLocks"), "replica without the statistic");
    }
    static void LockScenes()
    {
        string data = System.IO.Path.GetDirectoryName(_managed.TrimEnd('\\', '/')); int locks = 0, welds = 0;
        foreach (var scene in SceneCatalogs(data))
        {
            Expect(scene.Error == null, scene.Scene + ": " + scene.Error);
            int a = scene.Table.CountOf(ObjectKind.ElectricLock), w = scene.Table.CountOf(ObjectKind.WeldDoor); locks += a; welds += w;
            Console.WriteLine("      " + scene.Scene + ": keypad locks " + a + ", weld locks " + w);
        }
        Expect(locks >= 13 && welds >= 22, "Madison + Hillville: " + locks + " keypads, " + welds + " weld locks");
    }
}
