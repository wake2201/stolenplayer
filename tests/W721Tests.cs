// W7.2.1 hotfix tests: host listen lifecycle + client connection diagnostics over real LiteNetLib UDP on this PC
// (127.0.0.1 / 0.0.0.0, nothing leaves the machine). Exit code 0 = all passed.
// Covers: host bind on the default port 27960 with the local receive probe (HOST_SOCKET_BOUND -> HOST_RECEIVE_LOOP_STARTED ->
// HOST_LISTENING), bind failure (HOST_LISTEN_FAILED with the socket error), client NoResponse vs transport success vs
// rejections, late host start, HostNotReady retry, wrong code, protocol / mod mismatch, F8 code + F10 developer key,
// cancellation, socket release + restart in the same process, disconnect / reconnect, menu texts.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using LiteNetLib;
using LiteNetLib.Utils;
using TS2MP.Shared;

static class W721Tests
{
    static string _logDir;
    static int _failed, _passed, _port = 38400;
    const string Game = "1.27c";
    const int DefaultPort = 27960;

    static int Main()
    {
        _logDir = Path.Combine(Path.GetTempPath(), "ts2mp-w721-tests-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(_logDir);
        Run("01 host binds UDP 27960 on 0.0.0.0: HOST_START_REQUESTED, HOST_SOCKET_BOUND, HOST_RECEIVE_LOOP_STARTED, HOST_LISTENING in order", HostBindsDefaultPort);
        Run("02 host bind failure (port held by another socket): Start false, HOST_LISTEN_FAILED names AddressAlreadyInUse", HostBindFailure);
        Run("03 client connects to a listening host: HOST_CONNECT_REQUEST, TRANSPORT_CONNECTED, handshake, LastFailure None", ClientConnects);
        Run("04 non-listening host: CONNECT_NO_RESPONSE, LastFailure NoResponse, retried (not fatal), no transport connect", NoResponse);
        Run("05 connect timeout: menu text by failure (NoResponse / DNS / handshake / unknown), HostNotReady wait text unchanged", TimeoutTexts);
        Run("06 client started before the host: connects once the host listens", LateHost);
        Run("07 host preparing (HostGate): HostNotReady rejection retried, no Welcome, connects when ready", HostNotReadyRetry);
        Run("08 wrong join code: AuthFailed fatal, CONNECT_REJECTED + menu text, host keeps listening", WrongCode);
        Run("09 protocol / mod mismatch rejected with explicit codes and texts naming this PC's version", VersionMismatch);
        Run("10 security unchanged: no-key client refused, unconnected packets after the probe ignored, proof required", Security);
        Run("11 F8 join code and F10 developer key handshakes; F10 join at an F8 host is refused (AuthFailed)", F8AndF10);
        Run("12 cancellation: disposing a connecting client stops retries; lifecycle returns to Offline", Cancel);
        Run("13 host shutdown releases the socket (HOST_SESSION_STOPPED socketReleased=True); restart in the same process", ReleaseAndRestart);
        Run("14 disconnect / reconnect: host back to Listening, client re-authenticates", Reconnect);
        Run("15 case 3 host listening, nothing / only foreign packets arrive: status verdict NOTHING_ARRIVES / PACKETS_ARRIVE_BUT_NO_VALID_REQUEST", ListeningNoRequests);
        Run("16 case 4 host receives requests, replies dropped on the way back (one-way relay): host REQUESTS_ARRIVE + AUTH/accept, client NoResponse socketPacketsIn=0", RepliesLost);
        Run("17 timing: host main thread stalled 4 s while the client tries: HOST_POLL_STALL + late request, client NoResponse first, joins afterwards", HostStall);
        Run("18 case 5 + verdict table: transport connected then auth failure is never NoResponse; verdict strings for every case", Verdicts);
        Console.WriteLine();
        Console.WriteLine("RESULT: " + _passed + " passed, " + _failed + " failed. Logs: " + _logDir);
        return _failed == 0 ? 0 : 1;
    }

    static void Run(string name, Action test)
    {
        try { test(); _passed++; Console.WriteLine("PASS  " + name); }
        catch (Exception ex) { _failed++; Console.WriteLine("FAIL  " + name + " :: " + ex.Message); }
    }

    static void Expect(bool cond, string msg) { if (!cond) throw new Exception(msg); }

    static string ReadLog(string name)
    {
        var path = Path.Combine(_logDir, name + ".log");
        if (!File.Exists(path)) return "";
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var r = new StreamReader(fs)) return r.ReadToEnd();
    }

    static InstanceLog Log(string name, string role, string inst) { return new InstanceLog(Path.Combine(_logDir, name + ".log"), role, inst, "s1"); }

    static SessionNode Host(string tag, int port, byte[] key, string bind = "0.0.0.0")
    {
        var n = new SessionNode(Role.Host, "hs" + tag, "host01", Game, port, Log(tag + "-host", "HOST", "host01"));
        n.BindAddress = bind;
        n.JoinKey = key;
        n.AuthTimeoutMs = 1500;
        return n;
    }

    static SessionNode Client(string tag, int port, string inst, byte[] key)
    {
        var n = new SessionNode(Role.Client, "join", inst, Game, port, Log(tag + "-" + inst, "CLIENT", inst));
        n.ConnectAddress = "127.0.0.1";
        n.JoinKey = key;
        n.ReconnectDelayMs = 200;
        n.DisconnectTimeoutMs = 2000;
        return n;
    }

    static byte[] Code(string code) { return JoinAuth.DeriveKey(JoinAuth.Normalize(code)); }

    static void Pump(Func<bool> until, int timeoutMs, string what, params SessionNode[] nodes)
    {
        var end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < end)
        {
            foreach (var n in nodes) n.Tick();
            if (until()) return;
            Thread.Sleep(5);
        }
        throw new Exception("timeout waiting for: " + what + " | states: " + string.Join(", ", Array.ConvertAll(nodes, n => n.Role + "=" + n.State + "/" + n.LastFailure + (n.LastReject.HasValue ? "/" + n.LastReject : ""))));
    }

    static void PumpFor(int ms, params SessionNode[] nodes)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < end) { foreach (var n in nodes) n.Tick(); Thread.Sleep(5); }
    }

    static int Index(string log, string marker) { int i = log.IndexOf(marker, StringComparison.Ordinal); if (i < 0) throw new Exception("log lacks " + marker); return i; }

    static bool PortFree(int port)
    {
        try { using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp)) { s.ExclusiveAddressUse = true; s.Bind(new IPEndPoint(IPAddress.Any, port)); } return true; }
        catch (SocketException) { return false; }
    }

    // ---- 01 ----
    static void HostBindsDefaultPort()
    {
        Expect(PortFree(DefaultPort), "UDP " + DefaultPort + " is already in use on this PC (close the game / other program first)");
        using (var h = Host("default", DefaultPort, Code(JoinAuth.NewCode())))
        {
            Expect(h.Start() && h.State == ConnState.Listening && h.SocketBound, "host started and bound");
            Expect(h.LocalPort == DefaultPort, "bound to " + DefaultPort + ", got " + h.LocalPort);
            Pump(() => h.ListenVerified, 3000, "local receive probe returned", h);
            string log = ReadLog("default-host");
            int a = Index(log, "HOST_START_REQUESTED role=Host bind=0.0.0.0 port=27960 transport=UDP");
            int b = Index(log, "HOST_SOCKET_BOUND role=Host address=0.0.0.0 port=27960");
            int c = Index(log, "HOST_RECEIVE_LOOP_STARTED role=Host port=27960");
            int d = Index(log, "HOST_LISTENING role=Host address=0.0.0.0 port=27960 transport=UDP");
            Expect(a < b && b < c && c < d, "diagnostics in lifecycle order");
            Expect(!log.Contains("HOST_LISTEN_FAILED"), "no failure logged");
            // the status line is periodic; force one by shortening the interval
            h.ListenStatusIntervalMs = 0;
            PumpFor(50, h);
            Expect(ReadLog("default-host").Contains("HOST_LISTEN_STATUS port=27960 verified=True connectionRequests=0 (no connection request has reached this host yet)"), "listen status line");
        }
    }

    // ---- 02 ----
    static void HostBindFailure()
    {
        int port = _port++;
        using (var blocker = new UdpClient(new IPEndPoint(IPAddress.Any, port)))
        using (var h = Host("bindfail", port, Code(JoinAuth.NewCode())))
        {
            Expect(!h.Start() && h.State == ConnState.Failed && !h.SocketBound && !h.ListenVerified, "bind failure reported as Failed");
            h.Tick();
            string log = ReadLog("bindfail-host");
            Expect(log.Contains("HOST_LISTEN_FAILED role=Host bind=0.0.0.0 port=" + port) && log.Contains("AddressAlreadyInUse"), "HOST_LISTEN_FAILED with the socket error");
            Expect(!log.Contains("HOST_LISTENING") && !log.Contains("HOST_SOCKET_BOUND"), "no false success lines");
        }
        using (var h = Host("bindfail2", port, Code(JoinAuth.NewCode())))
        {
            Expect(h.Start(), "port usable once the blocker is gone");
            Pump(() => h.ListenVerified, 3000, "verified after the conflict", h);
        }
    }

    // ---- 03 ----
    static void ClientConnects()
    {
        int port = _port++;
        string code = JoinAuth.NewCode();
        using (var h = Host("conn", port, Code(code))) using (var c = Client("conn", port, "cli01", Code(code)))
        {
            Expect(h.Start(), "host start");
            Pump(() => h.ListenVerified, 3000, "host listening", h);
            Expect(c.Start(), "client start");
            Pump(() => h.IsConnected && c.IsConnected, 5000, "connected", h, c);
            Expect(c.LastFailure == ConnectFailure.None && c.TransportConnects == 1 && c.NoResponseCount == 0, "client diagnostics clean");
            Expect(h.ConnectionRequests == 1, "host counted one connection request");
            Expect(ReadLog("conn-host").Contains("HOST_CONNECT_REQUEST #1 from 127.0.0.1:"), "host logs the arriving request");
            Expect(ReadLog("conn-cli01").Contains("TRANSPORT_CONNECTED -> 127.0.0.1:" + port), "client logs transport success");
        }
    }

    // ---- 04 ----
    static void NoResponse()
    {
        int port = _port++;
        Expect(PortFree(port), "test port free");
        using (var c = Client("silent", port, "cli01", Code(JoinAuth.NewCode())))
        {
            Expect(c.Start(), "client start");
            Pump(() => c.NoResponseCount >= 1, 8000, "first attempt ends without a reply", c);
            Expect(c.LastFailure == ConnectFailure.NoResponse && c.LastDisconnect == DisconnectReason.ConnectionFailed, "classified NoResponse");
            Expect(c.FatalReason == null && c.State != ConnState.Failed && c.TransportConnects == 0 && !c.LastReject.HasValue, "retryable, never connected, no rejection");
            Pump(() => c.ConnectAttempts >= 2, 3000, "retried", c);
            string log = ReadLog("silent-cli01");
            Expect(log.Contains("CONNECT_NO_RESPONSE attempt 1 -> 127.0.0.1:" + port + ": no UDP reply at all"), "explicit no-response line");
            Expect(!log.Contains("CONNECT_REJECTED") && !log.Contains("TRANSPORT_CONNECTED"), "no misleading lines");
        }
    }

    // ---- 05 ----
    static void TimeoutTexts()
    {
        Expect(Lifecycle.TimeoutText(ConnectFailure.NoResponse).StartsWith("Host antwortet nicht"), "NoResponse text");
        Expect(Lifecycle.TimeoutText(ConnectFailure.DnsFailed).Contains("aufgelÃ¶st"), "DNS text");
        Expect(Lifecycle.TimeoutText(ConnectFailure.HandshakeTimeout).Contains("Anmeldung"), "handshake text");
        Expect(Lifecycle.TimeoutText(ConnectFailure.None).StartsWith("ZeitÃ¼berschreitung"), "unknown cause keeps the neutral text");
        foreach (var f in new[] { ConnectFailure.NoResponse, ConnectFailure.None })
        {
            var lc = new Lifecycle();
            JoinRequest req;
            Expect(lc.RequestJoin(GameContext.MainMenu, true, "127.0.0.1", "27960", JoinAuth.Format(JoinAuth.NewCode()), out req, 0) == null, "join request accepted");
            Expect(lc.ClientTick(GameContext.MainMenu, ConnState.WaitingRetry, null, null, null, false, f, 10) == ClientAction.None, "still trying at 10 s");
            Expect(lc.ClientTick(GameContext.MainMenu, ConnState.Connecting, null, null, null, false, f, 31) == ClientAction.GiveUp, "gives up after 30 s");
            Expect(lc.Error == Lifecycle.TimeoutText(f), "error text by failure " + f + ": " + lc.Error);
        }
        var w = new Lifecycle();
        JoinRequest r2;
        w.RequestJoin(GameContext.MainMenu, true, "127.0.0.1", "27960", JoinAuth.Format(JoinAuth.NewCode()), out r2, 0);
        w.ClientTick(GameContext.MainMenu, ConnState.WaitingRetry, RejectCode.HostNotReady, null, "host not gameplay-ready", false, ConnectFailure.Rejected, 5);
        Expect(w.ClientTick(GameContext.MainMenu, ConnState.WaitingRetry, RejectCode.HostNotReady, null, "host not gameplay-ready", false, ConnectFailure.Rejected, 60) == ClientAction.None, "host wait keeps trying beyond 30 s");
        Expect(w.ClientTick(GameContext.MainMenu, ConnState.WaitingRetry, RejectCode.HostNotReady, null, "host not gameplay-ready", false, ConnectFailure.Rejected, 200) == ClientAction.GiveUp && w.Error == "Host wurde nicht rechtzeitig bereit", "host wait timeout text");
    }

    // ---- 06 ----
    static void LateHost()
    {
        int port = _port++;
        string code = JoinAuth.NewCode();
        using (var c = Client("late", port, "cli01", Code(code)))
        {
            Expect(c.Start(), "client start");
            Pump(() => c.NoResponseCount >= 1, 8000, "no host yet", c);
            using (var h = Host("late", port, Code(code)))
            {
                Expect(h.Start(), "host starts later");
                Pump(() => h.IsConnected && c.IsConnected, 10000, "client connects after the host started listening", h, c);
                Expect(c.LastFailure == ConnectFailure.None, "failure cleared after the Welcome");
            }
        }
    }

    // ---- 07 ----
    static void HostNotReadyRetry()
    {
        int port = _port++;
        string code = JoinAuth.NewCode();
        string gate = "Host lÃ¤dt";
        using (var h = Host("gate", port, Code(code))) using (var c = Client("gate", port, "cli01", Code(code)))
        {
            h.HostGate = () => gate;
            c.HostNotReadyDelayMs = 300;
            Expect(h.Start() && c.Start(), "start");
            Pump(() => c.LastReject == RejectCode.HostNotReady, 5000, "HostNotReady while preparing", h, c);
            Expect(c.LastFailure == ConnectFailure.Rejected && c.FatalReason == null && c.HostWaitReason != null && !h.IsConnected, "retryable wait, nobody welcomed");
            Expect(ReadLog("gate-host").Contains("JOIN_DEFERRED") && !ReadLog("gate-host").Contains("WELCOME sent"), "gate refused before any Welcome");
            Expect(ReadLog("gate-cli01").Contains("CONNECT_REJECTED by the host: HostNotReady"), "client names the reason");
            gate = null;
            Pump(() => h.IsConnected && c.IsConnected, 8000, "connects once ready", h, c);
        }
    }

    // ---- 08 ----
    static void WrongCode()
    {
        int port = _port++;
        using (var h = Host("wrong", port, Code(JoinAuth.NewCode()))) using (var c = Client("wrong", port, "cli01", Code(JoinAuth.NewCode())))
        {
            Expect(h.Start() && c.Start(), "start");
            Pump(() => c.State == ConnState.Failed, 5000, "wrong code fails", h, c);
            Expect(c.LastReject == RejectCode.AuthFailed && c.LastFailure == ConnectFailure.Rejected && c.TransportConnects == 1, "AuthFailed after a transport connect");
            Expect(Lifecycle.Explain(c.FatalReason, c.LastReject).StartsWith("Beitrittscode falsch"), "menu text");
            Expect(ReadLog("wrong-cli01").Contains("CONNECT_REJECTED by the host: AuthFailed"), "client log");
            Pump(() => h.State == ConnState.Listening, 3000, "host listening again", h);
        }
    }

    // ---- 09 ----
    static void VersionMismatch()
    {
        Mismatch("proto", hl => hl.ProtocolVersion = ProtocolInfo.ProtocolVersion - 1, RejectCode.ProtocolMismatch);
        Mismatch("mod", hl => hl.ModVersion = "0.33.0", RejectCode.ModVersionMismatch);
        string t1 = Lifecycle.Explain(null, RejectCode.ProtocolMismatch), t2 = Lifecycle.Explain(null, RejectCode.ModVersionMismatch);
        Expect(t1.Contains("Mod-Version") && t1.Contains(ProtocolInfo.ModVersion) && t2.Contains("Mod-Version") && t2.Contains(ProtocolInfo.ModVersion), "texts name this PC's version");
        Expect(ProtocolInfo.ModVersion == "0.37.3" && ProtocolInfo.ProtocolVersion == 54, "current mod 0.34.0 / protocol 44 (W7.2.1 itself: no wire change)");
    }

    static void Mismatch(string tag, Action<Hello> tamper, RejectCode expected)
    {
        int port = _port++;
        string code = JoinAuth.NewCode();
        using (var h = Host("mm" + tag, port, Code(code))) using (var c = Client("mm" + tag, port, "cli01", Code(code)))
        {
            var hello = new Hello { GameVersion = Game, SessionId = "join", InstanceId = "cli01" };
            tamper(hello);
            c.HelloOverride = hello;
            Expect(h.Start() && c.Start(), "start");
            Pump(() => c.State == ConnState.Failed, 5000, "mismatch " + expected, h, c);
            Expect(c.LastReject == expected && c.LastFailure == ConnectFailure.Rejected && c.TransportConnects == 0, expected + " rejected before any connection, got " + c.LastReject);
            Expect(ReadLog("mm" + tag + "-host").Contains("code=" + expected), "host logs the client's versions with the code");
        }
    }

    // ---- 10 ----
    static void Security()
    {
        int port = _port++;
        string code = JoinAuth.NewCode();
        using (var h = Host("sec", port, Code(code))) using (var c = Client("sec", port, "cli01", null))
        {
            Expect(h.Start(), "host start");
            Pump(() => h.ListenVerified, 3000, "verified", h);
            // a foreign unconnected packet after the probe: ignored, nothing accepted, host unchanged
            var raw = new NetManager(new EventBasedNetListener());
            raw.Start();
            try
            {
                raw.SendUnconnectedMessage(new byte[16], new IPEndPoint(IPAddress.Loopback, port));
                PumpFor(300, h);
                Expect(h.State == ConnState.Listening && h.ConnectionRequests == 0 && !h.IsConnected, "unconnected packet ignored");
            }
            finally { raw.Stop(); }
            Expect(c.Start(), "no-key client start");
            Pump(() => c.State == ConnState.Failed, 5000, "client without key refused", h, c);
            Expect(c.FatalReason != null && c.FatalReason.StartsWith("AUTH_REQUIRED") && !h.IsConnected && h.AuthSuccesses == 0, "join key still required");
        }
    }

    // ---- 11 ----
    static void F8AndF10()
    {
        int port = _port++;
        string code = JoinAuth.NewCode();
        using (var h = Host("f8", port, MenuRouting.SessionKey(false, JoinAuth.Normalize(code)) ?? Code(code))) using (var c = Client("f8", port, "cli01", Code(code)))
        {
            Expect(h.Start() && c.Start(), "start F8");
            Pump(() => h.IsConnected && c.IsConnected, 5000, "F8 code join", h, c);
        }
        port = _port++;
        using (var h = Host("f10", port, MenuRouting.SessionKey(true, null))) using (var c = Client("f10", port, "cli01", MenuRouting.SessionKey(true, null)))
        {
            Expect(h.Start() && c.Start(), "start F10");
            Pump(() => h.IsConnected && c.IsConnected, 5000, "F10 developer join", h, c);
        }
        port = _port++;
        using (var h = Host("f8f10", port, Code(code))) using (var c = Client("f8f10", port, "cli01", MenuRouting.SessionKey(true, null)))
        {
            Expect(h.Start() && c.Start(), "start mixed");
            Pump(() => c.State == ConnState.Failed, 5000, "F10 join at an F8 host refused", h, c);
            Expect(c.LastReject == RejectCode.AuthFailed && !h.IsConnected, "AuthFailed, no bypass");
        }
    }

    // ---- 12 ----
    static void Cancel()
    {
        int port = _port++;
        var c = Client("cancel", port, "cli01", Code(JoinAuth.NewCode()));
        Expect(c.Start(), "client start");
        PumpFor(300, c);
        int attempts = c.ConnectAttempts;
        c.Dispose();
        PumpFor(1500, c);
        Expect(c.State == ConnState.Stopped && c.ConnectAttempts == attempts, "no retries after cancel");
        var lc = new Lifecycle();
        JoinRequest req;
        lc.RequestJoin(GameContext.MainMenu, true, "127.0.0.1", port.ToString(), JoinAuth.Format(JoinAuth.NewCode()), out req, 0);
        Expect(lc.State == MpState.ClientConnecting, "connecting");
        lc.BeginStop(1); lc.Stopped(1);
        Expect(lc.State == MpState.Offline, "lifecycle back to Offline (menu usable again)");
    }

    // ---- 13 ----
    static void ReleaseAndRestart()
    {
        int port = _port++;
        var h = Host("rel-a", port, Code(JoinAuth.NewCode()));
        Expect(h.Start(), "first host");
        Pump(() => h.ListenVerified, 3000, "first verified", h);
        h.Dispose();
        Expect(h.SocketReleased, "socket released");
        Expect(ReadLog("rel-a-host").Contains("HOST_SESSION_STOPPED role=Host address=0.0.0.0 port=" + port) && ReadLog("rel-a-host").Contains("socketReleased=True"), "stop line");
        Expect(PortFree(port), "port bindable by anyone after the stop");
        string code = JoinAuth.NewCode();
        using (var h2 = Host("rel-b", port, Code(code))) using (var c = Client("rel-b", port, "cli01", Code(code)))
        {
            Expect(h2.Start(), "second host in the same process on the same port");
            Pump(() => h2.ListenVerified, 3000, "second verified", h2);
            Expect(c.Start(), "client");
            Pump(() => h2.IsConnected && c.IsConnected, 5000, "client joins the restarted host", h2, c);
        }
    }

    // ---- 14 ----
    static void Reconnect()
    {
        int port = _port++;
        string code = JoinAuth.NewCode();
        using (var h = Host("recon", port, Code(code)))
        {
            Expect(h.Start(), "host");
            using (var c = Client("recon", port, "cli01", Code(code)))
            {
                Expect(c.Start(), "client 1");
                Pump(() => h.IsConnected && c.IsConnected, 5000, "first connect", h, c);
            }
            Pump(() => h.State == ConnState.Listening, 5000, "host listening after the client left", h);
            using (var c = Client("recon", port, "cli02", Code(code)))
            {
                Expect(c.Start(), "client 2");
                Pump(() => h.IsConnected && c.IsConnected, 5000, "reconnect", h, c);
                Expect(h.AuthSuccesses == 2 && h.ConnectionRequests == 2, "two authenticated joins counted");
            }
        }
    }

    static string LastStatus(string log)
    {
        int i = log.LastIndexOf("HOST_LISTEN_STATUS", StringComparison.Ordinal);
        if (i < 0) throw new Exception("no HOST_LISTEN_STATUS");
        int e = log.IndexOf('\n', i);
        return e < 0 ? log.Substring(i) : log.Substring(i, e - i);
    }

    // ---- 15 ----
    static void ListeningNoRequests()
    {
        int port = _port++;
        using (var h = Host("quiet", port, Code(JoinAuth.NewCode())))
        {
            Expect(h.Start(), "host");
            Pump(() => h.ListenVerified, 3000, "verified", h);
            h.ListenStatusIntervalMs = 0;
            PumpFor(30, h);
            string s = LastStatus(ReadLog("quiet-host"));
            Expect(s.Contains("connectionRequests=0") && s.Contains("socketPacketsIn=0") && s.Contains("=> NOTHING_ARRIVES"), "nothing arrives: " + s);
            using (var u = new UdpClient()) u.Send(new byte[] { 0xEE, 1, 2, 3 }, 4, new IPEndPoint(IPAddress.Loopback, port));
            PumpFor(200, h);
            s = LastStatus(ReadLog("quiet-host"));
            Expect(s.Contains("connectionRequests=0") && s.Contains("socketPacketsIn=1") && s.Contains("=> PACKETS_ARRIVE_BUT_NO_VALID_REQUEST"), "foreign packet counted: " + s);
        }
    }

    // One-way UDP relay: client -> relay -> host is forwarded, host -> client is counted and dropped.
    sealed class OneWayRelay : IDisposable
    {
        readonly UdpClient _front, _back; readonly Thread _t1, _t2; volatile bool _stop; IPEndPoint _client;
        public int Forwarded, Dropped;
        public OneWayRelay(int listenPort, int hostPort)
        {
            _front = new UdpClient(new IPEndPoint(IPAddress.Loopback, listenPort));
            _back = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            _back.Connect(IPAddress.Loopback, hostPort);
            _front.Client.ReceiveTimeout = 100; _back.Client.ReceiveTimeout = 100;
            _t1 = new Thread(() => { while (!_stop) { try { var from = new IPEndPoint(IPAddress.Any, 0); var d = _front.Receive(ref from); _client = from; _back.Send(d, d.Length); Forwarded++; } catch (SocketException) { } catch (ObjectDisposedException) { return; } } });
            _t2 = new Thread(() => { while (!_stop) { try { var from = new IPEndPoint(IPAddress.Any, 0); _back.Receive(ref from); Dropped++; } catch (SocketException) { } catch (ObjectDisposedException) { return; } } });
            _t1.IsBackground = _t2.IsBackground = true; _t1.Start(); _t2.Start();
        }
        public void Dispose() { _stop = true; _t1.Join(500); _t2.Join(500); _front.Close(); _back.Close(); }
    }

    // ---- 16 ----
    static void RepliesLost()
    {
        int hostPort = _port++, relayPort = _port++;
        string code = JoinAuth.NewCode();
        using (var h = Host("lost", hostPort, Code(code))) using (var relay = new OneWayRelay(relayPort, hostPort)) using (var c = Client("lost", relayPort, "cli01", Code(code)))
        {
            Expect(h.Start(), "host");
            Pump(() => h.ListenVerified, 3000, "verified", h);
            Expect(c.Start(), "client");
            Pump(() => c.NoResponseCount >= 1, 8000, "client sees no reply", h, c);
            Expect(c.LastFailure == ConnectFailure.NoResponse && c.LastAttemptPacketsIn == 0 && c.TransportConnects == 0, "client: nothing came back");
            Expect(h.ConnectionRequests >= 1 && relay.Forwarded > 0 && relay.Dropped > 0, "host got requests and answered (dropped by the relay): requests=" + h.ConnectionRequests + " dropped=" + relay.Dropped);
            string hl = ReadLog("lost-host");
            Expect(hl.Contains("HOST_CONNECT_REQUEST #1") && hl.Contains("ACCEPT "), "host log shows the request and its acceptance");
            h.ListenStatusIntervalMs = 0;
            PumpFor(6500, h, c);   // let the half-open peer time out so the host is Listening again
            Pump(() => h.State == ConnState.Listening, 8000, "host listening again", h, c);
            PumpFor(30, h);
            string s = LastStatus(ReadLog("lost-host"));
            Expect(s.Contains("=> REQUESTS_ARRIVE") && s.Contains("handshakes=0"), "verdict says replies do not reach the client: " + s);
            Expect(!h.IsConnected && h.AuthSuccesses == 0, "no session without the client's proof");
        }
    }

    // ---- 17 ----
    static void HostStall()
    {
        int port = _port++;
        string code = JoinAuth.NewCode();
        using (var h = Host("stall", port, Code(code))) using (var c = Client("stall", port, "cli01", Code(code)))
        {
            Expect(h.Start(), "host");
            Pump(() => h.ListenVerified, 3000, "verified", h);
            Expect(c.Start(), "client");
            // the host's main thread "loads a scene": no Tick for 4 s; the socket thread still receives
            Pump(() => c.NoResponseCount >= 1, 8000, "client attempt ends while the host does not poll", c);
            PumpFor(800, c);
            Pump(() => h.IsConnected && c.IsConnected, 15000, "joins once the host polls again", h, c);
            string hl = ReadLog("stall-host");
            Expect(hl.Contains("HOST_POLL_STALL main thread did not poll the network for") && hl.Contains("arrived meanwhile - queued by the socket thread"), "stall with queued packets logged");
            Expect(hl.Contains("delivered late after a"), "late request marked");
            Expect(h.PollStalls >= 1 && h.MaxPollGapMs >= 3000, "stall counted: " + h.MaxPollGapMs + " ms");
            Expect(ReadLog("stall-cli01").Contains("CONNECT_NO_RESPONSE attempt 1"), "client saw the first attempt fail without a reply");
        }
    }

    // ---- 18 ----
    static void Verdicts()
    {
        Expect(SessionNode.ListenVerdict(false, 0, 0, 0) == "LOCAL_RECEIVE_NOT_PROVEN", "not proven");
        Expect(SessionNode.ListenVerdict(true, 0, 0, 0).StartsWith("NOTHING_ARRIVES"), "nothing");
        Expect(SessionNode.ListenVerdict(true, 0, 3, 0).StartsWith("PACKETS_ARRIVE_BUT_NO_VALID_REQUEST"), "foreign");
        Expect(SessionNode.ListenVerdict(true, 2, 9, 0).StartsWith("REQUESTS_ARRIVE"), "requests");
        Expect(SessionNode.ListenVerdict(true, 2, 9, 1) == "PLAYER2_JOINED", "joined");
        int port = _port++;
        using (var h = Host("c5", port, Code(JoinAuth.NewCode()))) using (var c = Client("c5", port, "cli01", Code(JoinAuth.NewCode())))
        {
            Expect(h.Start() && c.Start(), "start");
            Pump(() => c.State == ConnState.Failed, 5000, "auth fails", h, c);
            Expect(c.TransportConnects == 1 && c.NoResponseCount == 0 && c.LastFailure == ConnectFailure.Rejected, "transport ok, then rejected - never NoResponse");
            string cl = ReadLog("c5-cli01");
            Expect(Index(cl, "TRANSPORT_CONNECTED") < Index(cl, "AUTH_RESPONSE sent") && Index(cl, "AUTH_RESPONSE sent") < Index(cl, "CONNECT_REJECTED by the host: AuthFailed"), "client log order");
        }
    }
}
