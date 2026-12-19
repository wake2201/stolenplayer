// W9.3.5 offline tests: F8 connection hotfix. Real Shared code (address / adapter classification, invitation codec, join
// diagnostics, prologue gate) and real LiteNetLib sessions over this PC's sockets (host bound to 0.0.0.0 exactly like the F8
// host; clients over 127.0.0.1 and over this PC's own LAN address). Internet / two-PC / router paths cannot be tested here:
// PENDING MANUAL QA (TESTING.md section 72).
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using TS2MP.Shared;

static class W935Tests
{
    static int _passed, _failed, _port = 37850;
    static string _logDir;
    const string Game = "1.27c";

    static int Main()
    {
        _logDir = Path.Combine(Path.GetTempPath(), "ts2mp-w935-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(_logDir);
        Run("01 address classes: loopback / LAN / link-local / CGNAT / Cloudflare (WARP exit 104.28.249.174) / public / DNS name / invalid", Classes);
        Run("02 adapters: the reported PC (CloudflareWARP 172.16.0.2 + Ethernet 192.168.178.25) offers 127.0.0.1 + 192.168.178.25 only, VPN named; virtual LAN / VM / gateway order", Adapters);
        Run("03 invitation address: manual override (DNS / public), invalid entry falls back to LAN, no adapters -> same PC", InviteChoice);
        Run("04 invitation codec: round trip, surrounding text, DNS host, malformed / typo / oversized refused, code unchanged (same HMAC key)", InvitationCodec);
        Run("05 diagnostics texts: Cloudflare, same-PC host, loopback without host, LAN, internet; never a join-code complaint for no reply", DiagnosisTexts);
        Run("06 same-PC probe: a bound UDP port is detected, a free one is not (real sockets)", PortProbe);
        Run("07 prologue gate: IntroHouse / story 0..2 not ready, 3 ready; HostInPrologue = 15 final, explained; HostNotReady / ScenarioInvalid unchanged", PrologueRules);
        Run("07a one-shot host notices, client cancellation, retry and isolation", PrologueUi);
        Run("08 real UDP: F8 host on 0.0.0.0 + join-code client over 127.0.0.1 and over this PC's LAN address; F10 developer key regression", RealConnect);
        Run("09 real UDP: unreachable port = NoResponse (0 packets, no reject, no code complaint); wrong code = AuthFailed, no retry", RealFailures);
        Run("10 real UDP: prologue host refuses with HostInPrologue (no retry loop), joins open after the intro; reconnect with a fresh nonce", RealPrologueAndReconnect);
        Run("11 glue: endpoints scanned once per host start / join (never per frame), no web lookup, code never logged, diagnosis only for NoResponse, Paste reads invitations, prologue fact from region + story", Glue);
        Console.WriteLine(_failed == 0 ? "W9.3.5 TESTS PASSED (" + _passed + ")" : "W9.3.5 TESTS FAILED: " + _failed + " of " + (_passed + _failed));
        return _failed == 0 ? 0 : 1;
    }

    static void Run(string name, Action t)
    {
        try { t(); _passed++; Console.WriteLine("PASS  " + name); }
        catch (Exception ex) { _failed++; Console.WriteLine("FAIL  " + name + " :: " + ex.Message); }
    }
    static void Expect(bool c, string m) { if (!c) throw new Exception(m); }

    // ------------------------------------------------------------------ 01..05 rules
    static void Classes()
    {
        Expect(Endpoints.Classify("127.0.0.1") == AddressClass.Loopback && Endpoints.Classify("127.1.2.3") == AddressClass.Loopback, "loopback");
        foreach (var lan in new[] { "192.168.178.25", "10.0.0.7", "172.16.0.2", "172.31.255.1" }) Expect(Endpoints.Classify(lan) == AddressClass.Lan, "LAN " + lan);
        Expect(Endpoints.Classify("172.32.0.1") == AddressClass.Public, "172.32 is public");
        Expect(Endpoints.Classify("169.254.10.1") == AddressClass.LinkLocal, "link-local");
        Expect(Endpoints.Classify("100.64.0.1") == AddressClass.Cgnat && Endpoints.Classify("100.127.255.254") == AddressClass.Cgnat && Endpoints.Classify("100.128.0.1") == AddressClass.Public, "CGNAT 100.64/10");
        foreach (var cf in new[] { "104.28.249.174", "104.16.0.1", "104.31.255.255", "172.67.1.1", "162.159.1.1", "188.114.97.1" }) Expect(Endpoints.Classify(cf) == AddressClass.Cloudflare, "Cloudflare " + cf);
        foreach (var pub in new[] { "89.245.250.194", "195.52.61.42", "104.32.0.1", "8.8.8.8" }) Expect(Endpoints.Classify(pub) == AddressClass.Public, "public " + pub);
        Expect(Endpoints.Classify("myhost.dyndns.org") == AddressClass.Name, "DNS name");
        foreach (var bad in new[] { null, "", "  ", "0.0.0.0", "1.2.3", "host:27960", "224.0.0.1", "255.255.255.255", "0.1.2.3" }) Expect(Endpoints.Classify(bad) == AddressClass.Invalid, "invalid " + (bad ?? "null"));
        Expect(Endpoints.Classify(" 192.168.1.2 ") == AddressClass.Lan, "trimmed");
    }

    static AdapterInfo A(string name, string desc, string type, bool gw, params string[] ips) { return new AdapterInfo { Name = name, Description = desc, Type = type, HasGateway = gw, Addresses = ips }; }

    static void Adapters()
    {
        // the reporting PC (Get-NetAdapter, 2026-12-10)
        var reported = new List<AdapterInfo> { A("CloudflareWARP", "Cloudflare WARP Interface Tunnel", "Unknown", false, "172.16.0.2"), A("Ethernet", "Realtek PCIe GbE Family Controller", "Ethernet", true, "192.168.178.25") };
        Expect(reported[0].Kind == AdapterKind.Vpn && reported[1].Kind == AdapterKind.Physical, "WARP = VPN, Realtek = physical");
        var c = Endpoints.Candidates(reported);
        Expect(c.Count == 2 && c[0].Address == "127.0.0.1" && c[0].Scope == EndpointScope.SamePc && c[1].Address == "192.168.178.25" && c[1].Scope == EndpointScope.Lan, "127.0.0.1 then the Ethernet LAN address; WARP's 172.16.0.2 never offered");
        var vpn = Endpoints.VpnAdapters(reported);
        Expect(vpn.Count == 1 && vpn[0].Contains("WARP"), "VPN named for the warning");
        Expect(Endpoints.IsOwnAddress("192.168.178.25", reported) && Endpoints.IsOwnAddress("127.0.0.1", reported) && !Endpoints.IsOwnAddress("104.28.249.174", reported), "own addresses");

        Expect(Endpoints.KindOf("Tailscale", "Tailscale Tunnel", "Unknown") == AdapterKind.VirtualLan && Endpoints.KindOf("ZeroTier One [abc]", "ZeroTier Virtual Port", "Ethernet") == AdapterKind.VirtualLan
            && Endpoints.KindOf("Radmin VPN", "Famatech Radmin VPN Ethernet Adapter", "Ethernet") == AdapterKind.VirtualLan, "virtual LANs (checked before the generic VPN words)");
        Expect(Endpoints.KindOf("VirtualBox Host-Only Network", "VirtualBox Host-Only Ethernet Adapter", "Ethernet") == AdapterKind.VirtualMachine && Endpoints.KindOf("vEthernet (WSL)", "Hyper-V Virtual Ethernet Adapter", "Ethernet") == AdapterKind.VirtualMachine, "VM adapters");
        Expect(Endpoints.KindOf("NordLynx", "NordLynx Tunnel", "Unknown") == AdapterKind.Vpn && Endpoints.KindOf("x", "WireGuard Tunnel", "Unknown") == AdapterKind.Vpn && Endpoints.KindOf("PPP", "WAN Miniport", "Ppp") == AdapterKind.Vpn, "VPN adapters by name / type");
        Expect(Endpoints.KindOf("WLAN", "Intel(R) Wi-Fi 6 AX201 160MHz", "Wireless80211") == AdapterKind.Physical, "Wi-Fi is physical");

        var mixed = new List<AdapterInfo>
        {
            A("Ethernet 2", "USB LAN", "Ethernet", false, "10.0.0.5"),
            A("VirtualBox Host-Only Network", "VirtualBox Host-Only Ethernet Adapter", "Ethernet", false, "192.168.56.1"),
            A("WLAN", "Intel Wi-Fi", "Wireless80211", true, "192.168.1.20", "169.254.3.3"),
            A("Tailscale", "Tailscale Tunnel", "Unknown", false, "100.101.102.103"),
        };
        c = Endpoints.Candidates(mixed);
        var order = new List<string>(); foreach (var x in c) order.Add(x.Address);
        Expect(string.Join(",", order.ToArray()) == "127.0.0.1,192.168.1.20,10.0.0.5,100.101.102.103", "order: same PC, LAN with gateway, LAN without, virtual LAN; no VM / link-local: " + string.Join(",", order.ToArray()));
        Expect(c[3].Scope == EndpointScope.VirtualLan && c[3].Label.Contains("Tailscale"), "virtual LAN labelled");
        Expect(Endpoints.Candidates(null).Count == 1 && Endpoints.VpnAdapters(null).Count == 0, "no adapters = same PC only");
    }

    static void InviteChoice()
    {
        var c = Endpoints.Candidates(new List<AdapterInfo> { A("Ethernet", "Realtek", "Ethernet", true, "192.168.178.25") });
        Expect(Endpoints.Invite(c, "").Address == "192.168.178.25" && Endpoints.Invite(c, null).Scope == EndpointScope.Lan, "default = LAN address");
        Expect(Endpoints.Invite(c, " myhost.dyndns.org ").Address == "myhost.dyndns.org" && Endpoints.Invite(c, "myhost.dyndns.org").Scope == EndpointScope.Manual, "manual DNS name");
        Expect(Endpoints.Invite(c, "89.245.250.194").Scope == EndpointScope.Manual, "manual public address");
        Expect(Endpoints.Invite(c, "127.0.0.1").Scope == EndpointScope.SamePc, "manual entry equal to a candidate keeps its scope");
        Expect(Endpoints.Invite(c, "host:27960").Address == "192.168.178.25" && Endpoints.Invite(c, "999.1.1.1").Address == "192.168.178.25", "invalid manual entry falls back to the LAN address");
        Expect(Endpoints.Invite(Endpoints.Candidates(null), "").Address == "127.0.0.1", "no LAN: same PC");
    }

    static void InvitationCodec()
    {
        string code = JoinAuth.NewCode(), shown = JoinAuth.Format(code);
        string inv = Invitation.Format("192.168.178.25", 27960, shown);
        Expect(inv == "TS2MP 192.168.178.25:27960 " + shown, "format: " + inv);
        string h, c; int p;
        Expect(Invitation.TryParse(inv, out h, out p, out c) && h == "192.168.178.25" && p == 27960 && c == code, "round trip");
        Expect(Invitation.TryParse("Hi! Here is the invite:\r\n  ts2mp 127.0.0.1:28000   " + shown.Replace("-", " ") + " \nbye", out h, out p, out c) && h == "127.0.0.1" && p == 28000 && c == code, "surrounding text, lower-case tag, spaces in the code");
        Expect(Invitation.TryParse("TS2MP myhost.dyndns.org:27960 " + code.ToLowerInvariant(), out h, out p, out c) && h == "myhost.dyndns.org" && c == code, "DNS host, lower-case code");
        Expect(Same(JoinAuth.DeriveKey(c), JoinAuth.DeriveKey(code)), "same join key: authentication unchanged");
        char last = code[24]; string typo = code.Substring(0, 24) + (last == '0' ? '1' : '0');
        foreach (var bad in new[] { null, "", shown, "TS2MP", "TS2MP 1.2.3.4:27960", "TS2MP 1.2.3.4 " + shown, "TS2MP 1.2.3.4:80 " + shown, "TS2MP 1.2.3.4:99999 " + shown, "TS2MP 0.0.0.0:27960 " + shown,
            "TS2MP bad_host:27960 " + shown, "TS2MP 1.2.3.4:27960 " + typo, "TS2MP 1.2.3.4:27960 " + shown + new string(' ', 5000) })
            Expect(!Invitation.TryParse(bad, out h, out p, out c) && h == null && c == null, "refused: " + (bad == null ? "null" : bad.Length > 60 ? bad.Substring(0, 60) + "..." : bad));
        Expect(MenuRules.ExtractCode(inv) != null && JoinAuth.Normalize(MenuRules.ExtractCode(inv)) == code, "a code-only paste still finds the code inside an invitation");
    }

    static void DiagnosisTexts()
    {
        string cf = Endpoints.NoResponseHint("104.28.249.174", 27960, false, false);
        Expect(cf.Contains("Cloudflare") && cf.Contains("won't reach the host PC"), "WARP exit explained: " + cf);
        Expect(Endpoints.NoResponseHint("89.245.250.194", 27960, true, false).Contains("127.0.0.1"), "host on this PC: use 127.0.0.1");
        Expect(Endpoints.NoResponseHint("127.0.0.1", 27960, false, true).Contains("No host is listening"), "loopback without a host");
        Expect(Endpoints.NoResponseHint("192.168.178.25", 27960, false, false).Contains("Firewall"), "LAN: firewall / same network");
        Expect(Endpoints.NoResponseHint("192.168.178.25", 27960, true, true).Contains("Firewall"), "own LAN address with the host here: not told to switch");
        Expect(Endpoints.NoResponseHint("89.245.250.194", 27960, false, false).Contains("port forwarding"), "internet: port forwarding + no VPN");
        Expect(Endpoints.NoResponseHint("100.70.1.1", 27960, false, false).Contains("Tailscale"), "CGNAT");
        Expect(Endpoints.DestinationWarning("104.28.249.174", 27960, false) != null && Endpoints.DestinationWarning("89.245.250.194", 27960, true) != null, "pre-attempt warnings");
        Expect(Endpoints.DestinationWarning("89.245.250.194", 27960, false) == null && Endpoints.DestinationWarning("127.0.0.1", 27960, true) == null, "no warning for plausible targets");
        foreach (var t in new[] { cf, Endpoints.NoResponseHint("1.1.1.1", 1, false, false), Lifecycle.TimeoutText(ConnectFailure.NoResponse), Lifecycle.TimeoutText(ConnectFailure.DnsFailed) })
            Expect(t.IndexOf("code", StringComparison.OrdinalIgnoreCase) < 0, "no reply is never reported as a join-code problem: " + t);
        Expect(Lifecycle.Explain(null, RejectCode.AuthFailed).Contains("join code"), "only AuthFailed names the code");
        Expect(Lifecycle.Explain(null, RejectCode.ProtocolMismatch).Contains("protocol") && Lifecycle.Explain(null, RejectCode.HostNotReady).Contains("preparing"), "protocol / not-ready messages");
    }

    // ------------------------------------------------------------------ 06 real sockets
    static void PortProbe()
    {
        int port = FreeUdpPort();
        Expect(!Endpoints.PortInUseLocally(port), "free port: not in use");
        using (var u = new UdpClient(new IPEndPoint(IPAddress.Any, port)))
        {
            Expect(Endpoints.PortInUseLocally(port), "bound on 0.0.0.0: detected");
        }
        using (var u = new UdpClient(new IPEndPoint(IPAddress.Loopback, port)))
        {
            Expect(Endpoints.PortInUseLocally(port), "bound on 127.0.0.1 (exclusive probe on 0.0.0.0): detected");
        }
        Expect(!Endpoints.PortInUseLocally(port), "released again; the probe itself leaves nothing bound");
    }

    static int FreeUdpPort()
    {
        using (var u = new UdpClient(new IPEndPoint(IPAddress.Any, 0))) return ((IPEndPoint)u.Client.LocalEndPoint).Port;
    }

    // ------------------------------------------------------------------ 07 prologue rules
    static void PrologueRules()
    {
        Expect(HostReadiness.IsPrologue(-1, -1) && HostReadiness.IsPrologue(-1, 5), "IntroHouse region");
        for (int i = 0; i < 3; i++) Expect(HostReadiness.IsPrologue(99, i) && HostReadiness.IsPrologue(Regions.None, i), "story " + i + " (" + StoryCatalog.Steps[i].Key + ")");
        Expect(!HostReadiness.IsPrologue(99, 3) && !HostReadiness.IsPrologue(0, 40) && !HostReadiness.IsPrologue(Regions.None, -1), "story 3+ / unknown = no prologue");
        Expect(StoryCatalog.Steps[2].Support == StepSupport.Unsupported && StoryCatalog.Steps[3].Key == "story4_breakin" && HostReadiness.FirstCoopStoryIndex == 3, "first regular stage = catalog index 3");
        Expect(Regions.Name(HostReadiness.IntroRegion) == "IntroHouse", "IntroRegion = IntroHouse");
        var f = new HostFacts { Context = GameContext.InWorld, LoadedMap = true, PlayerPresent = true, ProfileValid = true, SystemsReady = true, RegionKnown = true, PersistenceReady = true, SecondsSinceSceneLoad = 10, Prologue = true };
        Expect(HostReadiness.Check(f) == HostReadiness.PrologueText, "prologue = not ready");
        foreach (int i in new[] { -1, StoryCatalog.Count, int.MaxValue })
        {
            f.SetStory(99, i, i);
            Expect(JoinGate.Reject(HostReadiness.Check(f), false) == RejectCode.HostNotReady, "unknown index must not open the gate");
        }
        foreach (int i in new[] { 0, 1, 2 })
        {
            f.SetStory(99, 3, i);
            Expect(HostReadiness.Check(f) == HostReadiness.PrologueText, "live intro overrides previous save");
            f.SetStory(99, i, 3);
            Expect(HostReadiness.Check(f) == HostReadiness.PrologueText, "wait for committed step");
        }
        f.SetStory(-1, 3, 3);
        Expect(HostReadiness.Check(f) == HostReadiness.PrologueText, "IntroHouse still loaded");
        f.SetStory(99, 3, -1); Expect(HostReadiness.Check(f) != null, "no live story");
        f.SetStory(99, -1, 3); Expect(HostReadiness.Check(f) != null, "no committed story");
        f.SetStory(99, 4, 3); Expect(HostReadiness.Check(f) != null, "transition between regular steps");
        f.SetStory(99, 3, 3);
        f.SecondsSinceSceneLoad = 0; Expect(HostReadiness.Check(f) != null, "scene settling");
        f.SecondsSinceSceneLoad = 10;
        f.VehiclesPending = true; Expect(HostReadiness.Check(f) != null, "remaining gates still apply");
        f.VehiclesPending = false;
        for (int i = 3; i < StoryCatalog.Count; i++)
        {
            f.SetStory(99, i, i);
            Expect(HostReadiness.Check(f) == null, "regular saves including free mode " + i);
        }
        f.Prologue = true; f.Context = GameContext.MainMenu; Expect(HostReadiness.Check(f) != HostReadiness.PrologueText, "main menu reason first");
        Expect(JoinGate.Reject(HostReadiness.PrologueText, false) == RejectCode.HostInPrologue && JoinGate.Reject("Ladevorgang läuft", false) == RejectCode.HostNotReady
            && JoinGate.Reject(HostReadiness.PrologueText, true) == RejectCode.ScenarioInvalid && JoinGate.Reject(null, false) == null, "gate -> reject code");
        Expect(JoinGate.Reason(HostReadiness.PrologueText, ScenarioState.None, null) == HostReadiness.PrologueText, "JoinGate passes the prologue reason through");
        Expect((byte)RejectCode.HostInPrologue == 15 && (byte)RejectCode.HostNotReady == 13 && (byte)RejectCode.ScenarioInvalid == 14 && (byte)RejectCode.AuthFailed == 10, "wire values (old ones unchanged)");
        Expect(Validation.IsFatal(RejectCode.HostInPrologue) && !Validation.IsFatal(RejectCode.HostNotReady), "prologue: no retry loop; loading: retry");
        Expect(Lifecycle.Explain(null, RejectCode.HostInPrologue) == Lifecycle.PrologueJoinText && Lifecycle.PrologueJoinText.Contains("prologue") && SessionNode.RejectMeaning(RejectCode.HostInPrologue).Contains("prologue"), "explained on both sides");
        Expect(ProtocolInfo.ProtocolVersion == 67 && ProtocolInfo.ModVersion == "0.1.0-alpha.1", "protocol 67 / mod 0.1.0-alpha.1");
    }

    static void PrologueUi()
    {
        const GameContext world = GameContext.InWorld, menu = GameContext.MainMenu;
        var notices = new HostNotices();
        Expect(notices.Next(menu, null, false) == HostNotice.None, "no toast during preparation");
        Expect(notices.Next(world, HostReadiness.PrologueText, false) == HostNotice.Locked, "locked once");
        Expect(notices.Next(GameContext.Loading, null, false) == HostNotice.None
            && notices.Next(world, HostReadiness.PrologueText, false) == HostNotice.None, "no repeats on scene change");
        Expect(notices.Next(world, "Assigning vehicles", false) == HostNotice.None, "not ready yet");
        Expect(notices.Next(world, null, false) == HostNotice.Unlocked, "ready once");
        Expect(notices.Next(world, "Loading", false) == HostNotice.None && notices.Next(world, null, false) == HostNotice.None, "no repeat after travel");
        Expect(new HostNotices().Next(world, null, false) == HostNotice.Unlocked, "new session with advanced save");
        var lc = new Lifecycle();
        string code = JoinAuth.NewCode();
        JoinRequest req;
        for (int i = 0; i < 2; i++)
        {
            Expect(lc.RequestJoin(menu, true, "127.0.0.1", "37850", code, out req, 0) == null && req.Code == code, "same invitation");
            Expect(lc.ClientTick(menu, ConnState.Failed, RejectCode.HostInPrologue, null, null, false, 1) == ClientAction.GiveUp, "end rejected attempt");
            Expect(lc.WaitingForPrologue && !lc.Busy() && !MenuRules.JoinLoadingScreen(lc.State, menu, lc.ContinueIssued), "waiting panel replaces loading");
            lc.ClearError();
            Expect(!lc.WaitingForPrologue && lc.State == MpState.Offline && !lc.ContinueIssued, "cancel returns to idle");
        }
        Expect(lc.RequestJoin(menu, true, "127.0.0.1", "37850", code, out req, 2) == null, "retry");
        Expect(lc.ClientTick(menu, ConnState.Preparing, null, null, null, false, 3) == ClientAction.ArmIsolation, "normal preparation after unlock");
        lc.IsolationArmed(4);
        Expect(lc.ClientTick(menu, ConnState.Failed, RejectCode.HostInPrologue, null, null, false, 5) == ClientAction.GiveUp
            && lc.WaitingForPrologue && lc.ClientModeSticky && !lc.ContinueIssued, "late refusal preserves isolation and stops loading");
        lc.ClearError();
        Expect(lc.RequestJoin(menu, true, "127.0.0.1", "37850", code, out req, 6) == null, "rejoin after late refusal");
        lc.ClientTick(menu, ConnState.Failed, RejectCode.AuthFailed, null, null, false, 7);
        Expect(!lc.WaitingForPrologue && lc.State == MpState.Error, "unrelated errors stay separate");
    }

    // ------------------------------------------------------------------ 08..10 real LiteNetLib sessions
    static InstanceLog Log(string name, string role, string inst) { return new InstanceLog(Path.Combine(_logDir, name + ".log"), role, inst, "s1"); }
    static SessionNode Host(string tag, int port, byte[] key, Func<string> gate)
    {
        var n = new SessionNode(Role.Host, "hs" + tag, "host01", Game, port, Log(tag + "-host", "HOST", "host01"));
        n.BindAddress = "0.0.0.0"; n.JoinKey = key; n.AuthTimeoutMs = 1500;   // exactly the F8 host bind
        n.HostGate = gate;
        return n;
    }
    static SessionNode Client(string tag, string address, int port, string inst, byte[] key)
    {
        var n = new SessionNode(Role.Client, "join", inst, Game, port, Log(tag + "-" + inst, "CLIENT", inst));
        n.ConnectAddress = address; n.JoinKey = key; n.ReconnectDelayMs = 200; n.DisconnectTimeoutMs = 1500;
        return n;
    }
    static void Pump(Func<bool> until, int ms, string what, params SessionNode[] nodes)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < end) { foreach (var n in nodes) n.Tick(); if (until()) return; Thread.Sleep(5); }
        throw new Exception("timeout: " + what + " | " + string.Join(", ", Array.ConvertAll(nodes, n => n.Role + "=" + n.State + (n.LastReject.HasValue ? "/" + n.LastReject : "") + " failure=" + n.LastFailure)));
    }
    static void PumpFor(int ms, params SessionNode[] nodes) { var end = DateTime.UtcNow.AddMilliseconds(ms); while (DateTime.UtcNow < end) { foreach (var n in nodes) n.Tick(); Thread.Sleep(5); } }

    static void RealConnect()
    {
        string code = JoinAuth.NewCode(); var key = JoinAuth.DeriveKey(code);
        int port = _port++;
        string ih, ic; int ip;
        Expect(Invitation.TryParse(Invitation.Format("127.0.0.1", port, JoinAuth.Format(code)), out ih, out ip, out ic), "invitation for the client");
        using (var h = Host("f8", port, key, () => null))
        {
            Expect(h.Start(), "F8 host binds 0.0.0.0:" + port);
            using (var c = Client("f8", ih, ip, "c1", JoinAuth.DeriveKey(ic)))
            {
                Expect(c.Start(), "client start");
                Pump(() => h.IsConnected && c.IsConnected, 8000, "F8 join over 127.0.0.1", h, c);
                Expect(c.TransportConnects >= 1 && c.LastFailure == ConnectFailure.None, "transport + handshake ok");
            }
            Pump(() => !h.IsConnected, 6000, "host sees the client leave", h);

            // this PC's own LAN address (the address the F8 panel now offers first for another PC in the same network)
            var lan = Endpoints.Invite(Endpoints.Candidates(Endpoints.Scan()), "");
            if (lan.Scope == EndpointScope.Lan)
            {
                using (var c = Client("f8lan", lan.Address, port, "c2", key))
                {
                    Expect(c.Start(), "client start (LAN)");
                    Pump(() => h.IsConnected && c.IsConnected, 8000, "F8 join over this PC's LAN address " + lan.Address, h, c);
                }
                Console.WriteLine("      LAN path verified on this PC: " + lan.Address + ":" + port);
            }
            else Console.WriteLine("      NOTE: no LAN adapter on this PC - LAN path not exercised (loopback only)");
        }
        // F10 regression: developer key, same SessionNode path
        port = _port++; var dev = MenuRouting.SessionKey(true, null);
        using (var h = Host("f10", port, dev, () => null))
        using (var c = Client("f10", "127.0.0.1", port, "c1", dev))
        {
            Expect(h.Start() && c.Start(), "start");
            Pump(() => h.IsConnected && c.IsConnected, 8000, "F10 developer join", h, c);
        }
    }

    static void RealFailures()
    {
        int dead = FreeUdpPort();
        using (var c = Client("dead", "127.0.0.1", dead, "c1", JoinAuth.DeriveKey(JoinAuth.NewCode())))
        {
            Expect(c.Start(), "start");
            Pump(() => c.NoResponseCount >= 1, 12000, "no reply classified", c);
            Expect(c.LastFailure == ConnectFailure.NoResponse && !c.LastReject.HasValue && c.TransportConnects == 0 && c.LastAttemptPacketsIn == 0, "NoResponse, no reject, 0 packets");
            Expect(Lifecycle.TimeoutText(c.LastFailure).IndexOf("code", StringComparison.OrdinalIgnoreCase) < 0 && Endpoints.NoResponseHint("127.0.0.1", dead, Endpoints.PortInUseLocally(dead), true).Contains("No host is listening"), "explained as 'no host', not as a code problem");
        }
        int port = _port++; string code = JoinAuth.NewCode();
        using (var h = Host("wrong", port, JoinAuth.DeriveKey(code), () => null))
        using (var c = Client("wrong", "127.0.0.1", port, "c1", JoinAuth.DeriveKey(JoinAuth.NewCode())))
        {
            Expect(h.Start() && c.Start(), "start");
            Pump(() => c.State == ConnState.Failed, 8000, "wrong code refused", h, c);
            Expect(c.LastReject == RejectCode.AuthFailed && c.TransportConnects >= 1, "AuthFailed after a transport connect (host reached)");
            int attempts = c.ConnectAttempts; PumpFor(700, h, c);
            Expect(c.ConnectAttempts == attempts && !h.IsConnected, "no retry, nothing connected");
        }
    }

    static void RealPrologueAndReconnect()
    {
        int port = _port++; string code = JoinAuth.NewCode(); var key = JoinAuth.DeriveKey(code);
        string gate = HostReadiness.PrologueText;
        using (var h = Host("pro", port, key, () => gate))
        {
            Expect(h.Start(), "start");
            using (var c = Client("pro", "127.0.0.1", port, "c1", key))
            {
                Expect(c.Start(), "client start");
                Pump(() => c.State == ConnState.Failed, 8000, "prologue refusal", h, c);
                Expect(c.LastReject == RejectCode.HostInPrologue && c.FatalReason != null, "HostInPrologue, final for this attempt");
                int attempts = c.ConnectAttempts; PumpFor(700, h, c);
                Expect(c.ConnectAttempts == attempts && h.HandshakesCompleted == 0, "no retry loop, no handshake");
                Expect(Lifecycle.Explain(c.FatalReason, c.LastReject) == Lifecycle.PrologueJoinText, "menu text explains the prologue");
            }
            gate = null;   // host reached story 3: joins open
            using (var c = Client("pro", "127.0.0.1", port, "c2", key))
            {
                Expect(c.Start(), "client start");
                Pump(() => h.IsConnected && c.IsConnected, 8000, "join after the intro", h, c);
            }
            Pump(() => !h.IsConnected, 6000, "client left", h);
            using (var c = Client("pro", "127.0.0.1", port, "c3", key))
            {
                Expect(c.Start(), "client start");
                Pump(() => h.IsConnected && c.IsConnected, 8000, "reconnect with a fresh nonce (same code, same host session)", h, c);
                Expect(h.HandshakesCompleted == 2, "two handshakes");
            }
        }
        string hostLog = ReadShared(Path.Combine(_logDir, "pro-host.log"));
        Expect(hostLog.Contains("JOIN_REFUSED") && hostLog.Contains("host in the prologue"), "host log names the prologue refusal");
        Expect(hostLog.IndexOf(JoinAuth.Format(code), StringComparison.Ordinal) < 0 && hostLog.IndexOf(code, StringComparison.Ordinal) < 0, "code never logged");
        port = _port++;
        using (var h = Host("late", port, key, () => gate))
        using (var c = Client("late", "127.0.0.1", port, "c1", key))
        {
            c.AutoReady = false;
            Expect(h.Start() && c.Start(), "start session before transition");
            Pump(() => c.State == ConnState.Preparing, 8000, "welcome", h, c);
            gate = HostReadiness.PrologueText;
            Expect(c.ConfirmReady(), "send ClientReady during transition");
            Pump(() => c.State == ConnState.Failed, 8000, "late refusal", h, c);
            Expect(c.LastReject == RejectCode.HostInPrologue && h.HandshakesCompleted == 0 && !h.IsConnected, "host rechecks before accepting ClientReady");
        }
    }

    // ------------------------------------------------------------------ 11 glue
    static void Glue()
    {
        var menu = Src("Plugin", "MultiplayerMenu.cs"); var ui = Src("Plugin", "MultiplayerMenu.Ui.cs"); var ep = Src("Shared", "Endpoints.cs");
        Expect(Count(menu + ui, "Endpoints.Scan()") == 2 && Between(menu, "void ScanHostEndpoints()", "EndpointCandidate InviteEndpoint").Contains("Endpoints.Scan()")
            && Between(menu, "void JoinDiagnostics(", "string warn").Contains("Endpoints.Scan()"), "scan only at host start + join start");
        Expect(Between(menu, "void StartHost(bool test)", "void ScanHostEndpoints()").Contains("else ScanHostEndpoints();"), "F8 host scans (not the F10 test host)");
        var join = Between(menu, "void StartJoin(JoinKind kind)", "bool TestActive");
        Expect(join.IndexOf("JoinDiagnostics(req)") >= 0 && join.IndexOf("JoinDiagnostics(req)") < join.IndexOf("node.Start()") && join.Contains("node.ConnectAddress = req.Host"), "diagnostics before the start, target unchanged (log only)");
        var give = Between(menu, "case ClientAction.GiveUp:", "case ClientAction.EndSession:");
        Expect(give.Contains("node.LastFailure == ConnectFailure.NoResponse && node.TransportConnects == 0") && give.Contains("node.LastReject != RejectCode.AuthFailed"), "diagnosis only without any reply; code refilled unless it was wrong");
        foreach (var bad in new[] { "WebClient", "HttpWebRequest", "UnityWebRequest", "http://", "https://", "ipify", "icanhazip" })
            Expect(ep.IndexOf(bad, StringComparison.Ordinal) < 0 && menu.IndexOf(bad, StringComparison.Ordinal) < 0, "no public-IP web lookup: " + bad);
        var copy = Between(ui, "void CopyCode()", "void PasteCode()");
        Expect(copy.Contains("Invitation.Format(inv.Address, _port, _hostCode)") && copy.Contains("code not logged") && !copy.Contains("\" + _hostCode") && !copy.Contains("+ code +"), "invitation copied, code not in the log line");
        var paste = Between(ui, "void PasteCode()", "void DisposeUi()");
        Expect(paste.IndexOf("Invitation.TryParse(clip") >= 0 && paste.IndexOf("Invitation.TryParse(clip") < paste.IndexOf("MenuRules.ExtractCode(clip)") && !paste.Contains("+ ic"), "Paste: invitation first, then code only; code not logged");
        var host = Between(ui, "void DrawHostingPublic(", "void DrawInviteAddress(");
        Expect(host.Contains("DrawInviteAddress(st)") && host.Contains("CopyInvite()") && host.Contains("Listening on UDP \" + _port") && !host.Contains("public IPv4 address"), "host panel: listening port, invitation address, no 'give your public IP' advice");
        var addr = Between(ui, "void DrawInviteAddress(", "void DrawClientPublic(");
        Expect(addr.Contains("_vpns.Count > 0") && addr.Contains("VPN active") && !addr.Contains("Endpoints.Scan"), "VPN warning drawn from the cached scan");
        var facts = Between(menu, "HostFacts Facts(GameContext ctx)", "return f;");
        Expect(facts.Contains("story.TryCurrent(out live") && facts.Contains("f.SetStory(_introSceneLoaded ? HostReadiness.IntroRegion : w.LocalRegion, StorySync.HostCommittedIndex, live)")
            && facts.Contains("LoadGate.Ready") && facts.Contains("ReferenceEquals(w.GameManagerObject, _gm)"), "live scene, region and story agree with committed index");
        var gate = Between(menu, "string ReadHostGate()", "void RefreshHostGate(");
        Expect(gate.Contains("_nextGate = 0;") && gate.Contains("RefreshHostGate(Context());") && gate.Contains("UpdateGate();") && gate.Contains("return _gateNow;"), "refresh combined gate at each network check");
        var notice = Between(ui, "void DrawNotice()", "public void OnGUI()");
        Expect(notice.Contains("_settings.MenuKey") && notice.Contains("EventType.Repaint") && !notice.Contains("Button(") && ui.Contains("_menuHint = false;"), "passive configured shortcut, hidden on open");
        var wait = Between(ui, "void DrawPrologueWait(", "void DrawPublic(");
        Expect(wait.Contains("Waiting for the host") && wait.Contains("Lifecycle.PrologueJoinText") && wait.Contains("Cancel") && wait.Contains("DismissPanel();") && wait.Contains("Try again") && wait.Contains("StartJoin("), "waiting panel actions");
        Expect(Src("Plugin", "StorySync.cs").Contains("internal static int HostCommittedIndex { get { var i = Instance; return i != null && i._host ? i.CommittedIndex() : -1; } }"), "host-only committed index");
        Expect(Src("Plugin", "Plugin.cs").Contains("Config.Bind(\"Network\", \"InviteAddress\", \"\""), "manual override persisted in the BepInEx config (default empty = LAN)");
        Expect(Between(ui, "void CopyInvite()", "void CopyText(").Contains("_settings.InviteAddress.Value = typed"), "override stored only on an explicit copy");
    }

    static string ReadShared(string p) { using (var fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) using (var r = new StreamReader(fs)) return r.ReadToEnd(); }
    static int Count(string s, string what) { int n = 0, i = 0; while ((i = s.IndexOf(what, i, StringComparison.Ordinal)) >= 0) { n++; i += what.Length; } return n; }
    static bool Same(byte[] a, byte[] b) { if (a == null || b == null || a.Length != b.Length) return false; for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false; return true; }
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
        if (Directory.Exists(Path.Combine(Directory.GetCurrentDirectory(), "src"))) return Directory.GetCurrentDirectory();
        throw new Exception("repository root not found");
    }
    static string Src(string dir, string f) { return File.ReadAllText(Path.Combine(Root(), "src", dir, f)).Replace("\r\n", "\n"); }
}
