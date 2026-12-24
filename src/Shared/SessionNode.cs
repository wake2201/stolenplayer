// Host/client session over LiteNetLib. Main-thread driven: call Tick() regularly (PollEvents).
// LiteNetLib's own logic thread keeps the connection alive during main-thread stalls (scene loads).
// N1: optional join-code authentication (JoinAuth). A host bound beyond loopback refuses to start without a join key;
// with a key every client must pass the HMAC challenge-response before any gameplay message is accepted, and the
// client verifies the host's proof before it treats the session as connected.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using LiteNetLib;
using LiteNetLib.Utils;

namespace TS2MP.Shared
{
    public sealed class SessionNode : IDisposable
    {
        public readonly Role Role;
        public readonly string SessionId, InstanceId, GameVersion;
        public readonly int Port;
        readonly InstanceLog _log;

        public int ReconnectDelayMs = 3000;
        public int RateLimitedDelayMs = 30000;
        public int HandshakeTimeoutMs = 10000;
        public int AuthTimeoutMs = 5000;        // host: an accepted peer must answer the challenge within this time
        public int ReadyTimeoutMs = 90000;      // host (N1.2): a welcomed client must send ClientReady within this time
        public int HostNotReadyDelayMs = 5000;  // client (N1.2): retry delay after HostNotReady
        public int DisconnectTimeoutMs = 15000;
        public int LatencyLogIntervalMs = 30000;

        public ConnState State { get; private set; }
        public RejectCode? LastReject { get; private set; }
        public DisconnectReason? LastDisconnect { get; private set; }
        public string RemoteInstanceId { get; private set; }
        public string RemoteSessionId { get; private set; }   // client: the host's session id from Welcome
        public string FatalReason { get; private set; }       // client: why retries stopped
        public int ConnectAttempts { get; private set; }
        public int HandshakesCompleted { get; private set; }
        public int AuthFailures { get; private set; }          // host: rejected / missing join-code proofs
        public int AuthSuccesses { get; private set; }

        // W7.2.1 connection diagnostics (log only; no wire change).
        // Client: classification of the last failure + counters. Host: socket bound, local receive loop verified by a
        // loopback probe through the real socket + PollEvents, connection requests that actually reached this host.
        public ConnectFailure LastFailure { get; private set; }
        public int NoResponseCount { get; private set; }       // client: attempts that got no UDP reply at all
        public int TransportConnects { get; private set; }     // client: attempts where the host answered at transport level
        public bool SocketBound { get; private set; }          // host: UDP socket bound to BindAddress:Port
        public bool ListenVerified { get; private set; }       // host: own probe came back through the socket and PollEvents
        public int ConnectionRequests { get; private set; }    // host: connection requests received since Start
        public bool SocketReleased { get; private set; }       // host: after Dispose the port could be bound again
        public int ListenProbeTimeoutMs = 3000;
        public int ListenStatusIntervalMs = 60000;
        public int PollStallLogMs = 2000;      // host: a main-thread gap longer than this between two Tick()s is logged (HOST_POLL_STALL)
        // Socket-level counters (LiteNetLib receive thread; every datagram, valid or not, independent of PollEvents).
        public long PacketsIn { get { return _net != null && _net.Statistics != null ? _net.Statistics.PacketsReceived : 0; } }
        public long PacketsOut { get { return _net != null && _net.Statistics != null ? _net.Statistics.PacketsSent : 0; } }
        public long MaxPollGapMs { get; private set; }
        public int PollStalls { get; private set; }
        long _lastTickAt = -1, _pollGap, _packetsAtLastTick, _attemptPacketsIn;
        public long LastAttemptPacketsIn { get; private set; }   // client: datagrams received on this socket during the last failed attempt
        byte[] _probe; long _probeSentAt, _lastListenStatus; bool _probeFailed; int _unconnectedIgnored;
        string _lastRequestFrom; long _lastRequestAt = -1;

        // Test hooks: a deliberately wrong hello, and observation/replacement of the proof a client sends.
        public Hello HelloOverride;
        public Func<byte[], byte[]> AuthResponseHook;

        // Addressing (M2/N1): host bind address (IPv4 literal) and client target (IPv4 literal or DNS name).
        public string BindAddress = "127.0.0.1";
        public string ConnectAddress = "127.0.0.1";

        // N1: HMAC key derived from the join code (JoinAuth.DeriveKey). Null = no authentication (loopback-only host).
        public byte[] JoinKey;
        public readonly AuthLimiter Limiter;

        // N1.2 host: null = gameplay-ready; otherwise the reason new joins are refused (RejectCode.HostNotReady, retryable).
        // Checked at the connection request, before Welcome and on ClientReady. Null delegate = always ready (launcher dev mode).
        public Func<string> HostGate;
        public Func<bool> HostGateFatal;   // W6A.5: true = the HostGate refusal is permanent (RejectCode.ScenarioInvalid, client stops)
        // W4.2B.2: host = this session plays the isolated multiplayer test campaign (sent in Welcome); client = the host said so.
        public bool TestCampaign;
        public bool HostTestCampaign { get; private set; }
        // W9.3.1: host = the developer test options it decided (sent with Welcome when TestCampaign); client = what the host sent
        // (null = an older host / no test campaign). The host is the only authority: Player 2 never chooses its own.
        public DevTestOptions TestOptions;
        public DevTestOptions HostTestOptions { get; private set; }
        // N1.2 client: true = send ClientReady right after a valid Welcome (launcher dev mode, reconnects). False = stop in
        // ConnState.Preparing and raise Welcomed; the owner arms save isolation and then calls ConfirmReady() or AbortPreparation().
        public bool AutoReady = true;
        public event Action Welcomed;
        public string HostWaitReason { get; private set; }   // client: last HostNotReady (host still loading); null otherwise

        // Channels: 0 = reliable lifecycle (Welcome, SceneInfo), 1 = sequenced movement snapshots.
        public const byte ChannelReliable = 0, ChannelState = 1, ChannelVehicle = 2, ChannelEntity = 3;   // 2 = M4.1 vehicle snapshots (own sequence); 3 = W11 NER lease / baseline / events / actions (ReliableOrdered: a baseline and the events after it stay in order, large baselines never block channel 0)

        // Post-handshake messages other than Welcome. Raised on the thread calling Tick() (Unity main thread in game).
        // W10.4: every subscriber gets the reader at the payload start. Before 0.37.4 ONE reader was passed to the whole
        // multicast delegate: the first subscriber that read a message type consumed it and a second subscriber of the same
        // type (NpcResync 30: NpcSync + TrafficSync) failed its TryRead silently -> the traffic full set was never resent
        // (0.37.3 "TrafficCar 4/0" for the whole session). Invocation list cached on subscribe / unsubscribe (no per-message
        // allocation).
        Action<NetPeer, byte, NetPacketReader>[] _handlers = new Action<NetPeer, byte, NetPacketReader>[0];
        readonly object _handlerLock = new object();
        public event Action<NetPeer, byte, NetPacketReader> MessageReceived
        {
            add { if (value == null) return; lock (_handlerLock) { var a = new Action<NetPeer, byte, NetPacketReader>[_handlers.Length + 1]; Array.Copy(_handlers, a, _handlers.Length); a[_handlers.Length] = value; _handlers = a; } }
            remove
            {
                if (value == null) return;
                lock (_handlerLock)
                {
                    int i = Array.LastIndexOf(_handlers, value); if (i < 0) return;
                    var a = new Action<NetPeer, byte, NetPacketReader>[_handlers.Length - 1];
                    Array.Copy(_handlers, 0, a, 0, i); Array.Copy(_handlers, i + 1, a, i, _handlers.Length - i - 1); _handlers = a;
                }
            }
        }
        public int MessageHandlerCount { get { return _handlers.Length; } }

        // Each handler starts at the same payload position (type byte already read). An exception in one handler is logged
        // and does not stop the others.
        void Dispatch(NetPeer peer, byte type, NetPacketReader reader)
        {
            var hs = _handlers; int start = reader.Position;
            for (int i = 0; i < hs.Length; i++)
            {
                if (i > 0) reader.SetPosition(start);
                try { hs[i](peer, type, reader); }
                catch (Exception ex) { if (_log != null) _log.Error("message handler failed for type " + type, ex); }
            }
        }
        public event Action<string> RemoteConnected;    // remote instance id
        public event Action<string> RemoteDisconnected; // reason

        public long BytesSent { get { return _net != null && _net.Statistics != null ? _net.Statistics.BytesSent : 0; } }
        public long BytesReceived { get { return _net != null && _net.Statistics != null ? _net.Statistics.BytesReceived : 0; } }
        public int LocalPort { get { return _net != null ? _net.LocalPort : 0; } }
        long _lastBytesSent, _lastBytesRecv;

        NetManager _net;
        internal NetManager Net { get { return _net; } }   // W10.1.2 transport test: LiteNetLib loss / latency simulation switches
        internal NetPeer Peer { get { return _peer; } }
        EventBasedNetListener _listener;
        NetPeer _peer;
        readonly Stopwatch _clock = Stopwatch.StartNew();
        long _stateSince, _retryAt, _lastLatencyLog;
        int _lastLatency = -1;
        bool _disposed;

        // host: accepted peers that have not proven the join code yet (at most one, see OnConnectionRequest)
        sealed class Pending { public NetPeer Peer; public string Ip, ClientInstance; public byte[] ClientNonce, ServerNonce; public long Since; }
        readonly Dictionary<NetPeer, Pending> _pending = new Dictionary<NetPeer, Pending>();
        readonly NonceCache _seenClientNonces = new NonceCache(512);
        // host: authenticated + welcomed peer that has not sent ClientReady yet (occupies the only slot)
        NetPeer _joining; string _joiningInstance; long _joiningSince;
        // client: per-attempt handshake state
        byte[] _clientNonce, _serverNonce;
        bool _challenged;
        // client: asynchronous DNS resolution of a host name (never blocks the main thread)
        IAsyncResult _dns;
        IPEndPoint _target;
        long _dnsResolvedAt;
        const long DnsCacheMs = 300000;

        public SessionNode(Role role, string sessionId, string instanceId, string gameVersion, int port, InstanceLog log)
        {
            Role = role; SessionId = sessionId; InstanceId = instanceId; GameVersion = gameVersion ?? ""; Port = port; _log = log;
            State = ConnState.Stopped;
            Limiter = new AuthLimiter(() => _clock.ElapsedMilliseconds);
        }

        long Now { get { return _clock.ElapsedMilliseconds; } }

        void SetState(ConnState s, string why)
        {
            if (State == s) return;
            var old = State;
            State = s;
            _stateSince = Now;
            _log.Info("STATE " + old + " -> " + s + (why != null ? " (" + why + ")" : ""));
        }

        public string StateText { get { return "state " + State; } }
        public bool AuthEnabled { get { return JoinKey != null; } }

        // Transcript of the client proof. The client learns the host instance id only from Welcome, so the client proof
        // binds the two fresh nonces and the client id; the host proof (sent in Welcome) additionally binds the host id.
        byte[] ClientProof(string clientInstance, byte[] clientNonce, byte[] serverNonce)
        {
            return JoinAuth.Proof(JoinKey, false, ProtocolInfo.ProtocolVersion, GameVersion, "", clientInstance, clientNonce, serverNonce);
        }

        byte[] HostProof(string hostInstance, string clientInstance, byte[] clientNonce, byte[] serverNonce)
        {
            return JoinAuth.Proof(JoinKey, true, ProtocolInfo.ProtocolVersion, GameVersion, hostInstance, clientInstance, clientNonce, serverNonce);
        }

        public bool Start()
        {
            IPAddress bind;
            if (Role == Role.Host)
            {
                _log.Info("HOST_START_REQUESTED role=Host bind=" + BindAddress + " port=" + Port + " transport=UDP auth=" + (JoinKey != null ? "key" : "none")
                    + " protocol=" + ProtocolInfo.ProtocolVersion + " mod=" + ProtocolInfo.ModVersion + " game=" + GameVersion);
                if (!NetConfig.ValidBindAddress(BindAddress) || !IPAddress.TryParse(BindAddress, out bind))
                {
                    _log.Error("HOST_LISTEN_FAILED role=Host bind=" + BindAddress + " port=" + Port + " error=invalid bind address");
                    _log.Error("NET_START_REFUSED: invalid bind address '" + BindAddress + "' (IPv4 literal required)");
                    SetState(ConnState.Failed, "invalid bind address");
                    return false;
                }
                if (!IPAddress.IsLoopback(bind) && JoinKey == null)
                {
                    _log.Error("HOST_LISTEN_FAILED role=Host bind=" + BindAddress + " port=" + Port + " error=no join key for a network bind");
                    _log.Error("NET_START_REFUSED: bind " + BindAddress + " is reachable from the network but no join code was supplied. Start Host Game from the launcher.");
                    SetState(ConnState.Failed, "no join code for a network bind");
                    return false;
                }
            }
            else
            {
                if (!NetConfig.ValidConnectAddress(ConnectAddress))
                {
                    _log.Error("NET_START_REFUSED: invalid host address '" + ConnectAddress + "'");
                    SetState(ConnState.Failed, "invalid host address");
                    return false;
                }
                // Client socket: loopback when the host is local, any-interface when connecting to another PC.
                bind = NetConfig.IsLoopback(ConnectAddress) ? IPAddress.Loopback : IPAddress.Any;
            }

            _listener = new EventBasedNetListener();
            _listener.ConnectionRequestEvent += OnConnectionRequest;
            _listener.PeerConnectedEvent += OnPeerConnected;
            _listener.PeerDisconnectedEvent += OnPeerDisconnected;
            _listener.NetworkReceiveEvent += OnReceive;
            _listener.NetworkErrorEvent += OnNetworkError;
            _listener.NetworkLatencyUpdateEvent += delegate(NetPeer p, int latency) { if (p == _peer) _lastLatency = latency; };

            _net = new NetManager(_listener);
            _net.IPv6Enabled = false;
            _net.DisconnectTimeout = DisconnectTimeoutMs;
            _net.AutoRecycle = true;
            _net.UnconnectedMessagesEnabled = false;
            _net.MaxConnectAttempts = 5;
            _net.ChannelsCount = 4;   // W11: + ChannelEntity
            _net.EnableStatistics = true;

            bool ok;
            string startError = null;
            try { ok = _net.Start(bind, IPAddress.IPv6None, Role == Role.Host ? Port : 0); }
            catch (Exception ex) { _log.Error("NetManager.Start threw", ex); ok = false; startError = ex.GetType().Name + ": " + ex.Message; }
            // W7.2.1: a host socket must be bound to exactly the requested port (LiteNetLib reports the real one).
            if (ok && Role == Role.Host && _net.LocalPort != Port) { startError = "bound to port " + _net.LocalPort + " instead of " + Port; ok = false; }

            if (!ok)
            {
                try { _net.Stop(); } catch { }   // first: the probe below must not see our own half-started socket
                _net = null;
                if (Role == Role.Host)
                    _log.Error("HOST_LISTEN_FAILED role=Host bind=" + bind + " port=" + Port + " error=" + (startError ?? ProbeBindError(bind, Port)));
                else LastFailure = ConnectFailure.SocketFailed;
                _log.Error("NET_START_FAILED: could not bind UDP " + (Role == Role.Host ? bind + ":" + Port : "client socket") + " (port in use or blocked)");
                SetState(ConnState.Failed, "bind failed");
                return false;
            }
            _log.Info("NET_STARTED role=" + Role + " bind=" + bind + " localPort=" + _net.LocalPort + (Role == Role.Client ? " target=" + ConnectAddress + ":" + Port : "")
                + " auth=" + (JoinKey != null ? "join-code" : "none (loopback)") + " protocol=" + ProtocolInfo.ProtocolVersion + " mod=" + ProtocolInfo.ModVersion + " game=" + GameVersion);
            if (Role == Role.Host)
            {
                SocketBound = true;
                _log.Info("HOST_SOCKET_BOUND role=Host address=" + bind + " port=" + _net.LocalPort + " transport=UDP running=" + _net.IsRunning);
                SetState(ConnState.Listening, "waiting for Player 2");
                StartListenProbe(bind);
            }
            else BeginConnect();
            return true;
        }

        // W7.2.1: why a host bind failed (LiteNetLib only returns false). One plain bind attempt on the same endpoint to read the
        // socket error (AddressAlreadyInUse = another program / game instance holds the port, AccessDenied = reserved / blocked).
        static string ProbeBindError(IPAddress bind, int port)
        {
            try
            {
                using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    s.ExclusiveAddressUse = true;
                    s.Bind(new IPEndPoint(bind, port));
                }
                return "unknown (the port is bindable again now)";
            }
            catch (SocketException ex) { return "socketError=" + ex.SocketErrorCode + " (" + (int)ex.SocketErrorCode + ")" + (ex.SocketErrorCode == SocketError.AddressAlreadyInUse ? " - UDP port already in use (another game instance or program)" : ""); }
            catch (Exception ex) { return ex.GetType().Name + ": " + ex.Message; }
        }

        // W7.2.1 host: prove that the bound socket's receive thread AND the main-thread PollEvents deliver packets. The host sends
        // one random 16-byte unconnected message to its own port over loopback (or its bind address); HOST_LISTENING is logged only
        // when it arrives through NetworkReceiveUnconnectedEvent. Unconnected messages are accepted only until the probe returned
        // or timed out; every other unconnected packet is ignored (counted, never parsed). This proves the local socket only: it
        // does not prove that the router / firewall lets packets from the internet reach this PC.
        void StartListenProbe(IPAddress bind)
        {
            _probe = JoinAuth.NewNonce();
            _probeFailed = false;
            _listener.NetworkReceiveUnconnectedEvent += OnUnconnected;
            _net.UnconnectedMessagesEnabled = true;
            var target = new IPEndPoint(bind.Equals(IPAddress.Any) ? IPAddress.Loopback : bind, _net.LocalPort);
            bool sent;
            try { sent = _net.SendUnconnectedMessage(_probe, target); }
            catch (Exception ex) { _log.Error("HOST_LISTEN_PROBE send threw", ex); sent = false; }
            _probeSentAt = Now;
            if (!sent) ProbeFailed("local probe could not be sent to " + target);
        }

        void OnUnconnected(IPEndPoint from, NetPacketReader reader, UnconnectedMessageType type)
        {
            if (_probe == null || type != UnconnectedMessageType.BasicMessage || reader.AvailableBytes != _probe.Length) { _unconnectedIgnored++; return; }
            var got = new byte[_probe.Length];
            reader.GetBytes(got, got.Length);
            if (!JoinAuth.FixedTimeEquals(got, _probe)) { _unconnectedIgnored++; return; }
            _probe = null;
            if (_net != null) _net.UnconnectedMessagesEnabled = false;
            ListenVerified = true;
            _log.Info("HOST_RECEIVE_LOOP_STARTED role=Host port=" + LocalPort + " probe from " + from + " returned in " + (Now - _probeSentAt) + " ms (socket receive thread + PollEvents operational)");
            _log.Info("HOST_LISTENING role=Host address=" + BindAddress + " port=" + LocalPort + " transport=UDP auth=" + (JoinKey != null ? "key" : "none")
                + " - local socket verified; Player 2 over the internet additionally needs UDP " + LocalPort + " forwarded to this PC and allowed by its firewall");
        }

        void ProbeFailed(string why)
        {
            _probe = null; _probeFailed = true;
            if (_net != null) _net.UnconnectedMessagesEnabled = false;
            _log.Error("HOST_LISTEN_FAILED role=Host address=" + BindAddress + " port=" + LocalPort + " error=" + why + " (socket bound, but local receive not proven; joins may fail)");
        }

        void BeginConnect()
        {
            ConnectAttempts++;
            if (ConnectAttempts <= 5 || ConnectAttempts % 20 == 0)
                _log.Info("CONNECT attempt " + ConnectAttempts + " -> " + ConnectAddress + ":" + Port);
            SetState(ConnState.Connecting, null);

            IPAddress ip;
            if (NetConfig.IsIPv4Literal(ConnectAddress) && IPAddress.TryParse(ConnectAddress, out ip)) { ConnectTo(new IPEndPoint(ip, Port)); return; }
            if (_target != null && Now - _dnsResolvedAt < DnsCacheMs) { ConnectTo(_target); return; }
            try { _dns = Dns.BeginGetHostAddresses(ConnectAddress, null, null); }
            catch (Exception ex) { DnsFailed(ex.Message); }
        }

        void PollDns()
        {
            if (_dns == null || !_dns.IsCompleted) return;
            var ar = _dns; _dns = null;
            IPAddress[] all;
            try { all = Dns.EndGetHostAddresses(ar); }
            catch (Exception ex) { DnsFailed(ex.Message); return; }
            IPAddress v4 = null;
            if (all != null) foreach (var a in all) if (a.AddressFamily == AddressFamily.InterNetwork) { v4 = a; break; }
            if (v4 == null) { DnsFailed("no IPv4 address"); return; }
            if (_target == null || !_target.Address.Equals(v4)) _log.Info("DNS " + ConnectAddress + " -> " + v4);
            _target = new IPEndPoint(v4, Port);
            _dnsResolvedAt = Now;
            if (State == ConnState.Connecting) ConnectTo(_target);
        }

        void DnsFailed(string why)
        {
            _target = null;
            LastFailure = ConnectFailure.DnsFailed;
            if (ConnectAttempts <= 5 || ConnectAttempts % 20 == 0) _log.Warn("DNS_FAILED " + ConnectAddress + ": " + why);
            _retryAt = Now + ReconnectDelayMs;
            SetState(ConnState.WaitingRetry, "name not resolved, retry in " + ReconnectDelayMs + " ms");
        }

        void ConnectTo(IPEndPoint ep)
        {
            var w = new NetDataWriter();
            var hello = HelloOverride ?? new Hello { GameVersion = GameVersion, SessionId = SessionId, InstanceId = InstanceId };
            if (HelloOverride != null && HelloOverride.ClientNonce != null && !IsZero(HelloOverride.ClientNonce)) _clientNonce = HelloOverride.ClientNonce;
            else { _clientNonce = JoinAuth.NewNonce(); hello.ClientNonce = _clientNonce; }
            _challenged = false; _serverNonce = null;
            hello.Write(w);
            _attemptPacketsIn = PacketsIn;
            _peer = _net.Connect(ep, w);
        }

        static bool IsZero(byte[] b) { foreach (var x in b) if (x != 0) return false; return true; }

        public void Tick()
        {
            if (_net == null || _disposed) return;
            // W7.2.1: connection requests are delivered only here (main thread). A long gap (scene activation, hitch) means
            // requests that arrived meanwhile are answered late - a client attempt gives up after ~3 s (5 x 500 ms).
            long t0 = Now;
            _pollGap = _lastTickAt >= 0 ? t0 - _lastTickAt : 0;
            _lastTickAt = t0;
            if (_pollGap > MaxPollGapMs) MaxPollGapMs = _pollGap;
            if (Role == Role.Host && SocketBound && _pollGap > PollStallLogMs)
            {
                PollStalls++;
                long arrived = PacketsIn - _packetsAtLastTick;
                if (PollStalls <= 20 || PollStalls % 100 == 0)
                    _log.Warn("HOST_POLL_STALL main thread did not poll the network for " + _pollGap + " ms (state " + State + "); " + arrived + " UDP packet(s) arrived meanwhile"
                        + (arrived > 0 ? " - queued by the socket thread and handled only now; a joining client may already have given up this attempt" : ""));
            }
            try { _net.PollEvents(); }
            catch (Exception ex) { _log.Error("PollEvents threw", ex); }
            if (_net == null) return;
            _packetsAtLastTick = PacketsIn;

            long now = Now;
            if (Role == Role.Client)
            {
                PollDns();
                if (State == ConnState.WaitingRetry && now >= _retryAt) BeginConnect();
                if (State == ConnState.Handshaking && now - _stateSince > HandshakeTimeoutMs)
                {
                    LastFailure = ConnectFailure.HandshakeTimeout;
                    _log.Error("HANDSHAKE_TIMEOUT: connected but no Welcome within " + HandshakeTimeoutMs + " ms");
                    if (_peer != null) _peer.Disconnect();
                }
            }
            else if (_pending.Count > 0)
            {
                Pending late = null;
                foreach (var p in _pending.Values) if (now - p.Since > AuthTimeoutMs) { late = p; break; }
                if (late != null)
                {
                    _pending.Remove(late.Peer);
                    Limiter.Failure(late.Ip);
                    AuthFailures++;
                    _log.Warn("AUTH_TIMEOUT " + late.Peer + " instance=" + late.ClientInstance + ": no answer to the challenge within " + AuthTimeoutMs + " ms (the challenge was sent; if the client log shows CONNECT_NO_RESPONSE for this time, this host's replies do not reach the client)");
                    late.Peer.Disconnect(new[] { (byte)RejectCode.AuthFailed });
                }
            }
            if (Role == Role.Host) HostListenTick(now);
            if (Role == Role.Host && _joining != null && now - _joiningSince > ReadyTimeoutMs)
            {
                var j = _joining; _joining = null;
                _log.Warn("READY_TIMEOUT " + j + " instance=" + _joiningInstance + ": no ClientReady within " + ReadyTimeoutMs + " ms");
                j.Disconnect();
            }
            if (State == ConnState.Connected && _lastLatency >= 0 && now - _lastLatencyLog >= LatencyLogIntervalMs)
            {
                double secs = _lastBytesSent == 0 && _lastBytesRecv == 0 ? (now - _stateSince) / 1000.0 : LatencyLogIntervalMs / 1000.0;
                long sent = BytesSent, recv = BytesReceived;
                if (secs < 1) secs = 1;
                _log.Info("LATENCY " + _lastLatency + " ms remote=" + RemoteInstanceId + " traffic out=" + (long)((sent - _lastBytesSent) / secs) + " B/s in=" + (long)((recv - _lastBytesRecv) / secs) + " B/s");
                _lastLatencyLog = now; _lastBytesSent = sent; _lastBytesRecv = recv;
            }
        }

        // W7.2.1 host: local probe deadline, then one status line per ListenStatusIntervalMs while nobody is connected. The line
        // answers the two-PC question "did the client's packets reach this host?" (connectionRequests counts every request
        // LiteNetLib delivered, accepted or rejected). Cost: two comparisons per frame, one log line per minute.
        void HostListenTick(long now)
        {
            if (_probe != null && now - _probeSentAt > ListenProbeTimeoutMs) ProbeFailed("local probe not received within " + ListenProbeTimeoutMs + " ms");
            if (State != ConnState.Listening || now - _lastListenStatus < ListenStatusIntervalMs) return;
            _lastListenStatus = now;
            long probeIn = ListenVerified ? 1 : 0;   // the local probe is one of the received datagrams
            _log.Info("HOST_LISTEN_STATUS port=" + LocalPort + " verified=" + ListenVerified + (_probeFailed ? " (probe failed)" : "") + " connectionRequests=" + ConnectionRequests
                + (_lastRequestFrom != null ? " last=" + _lastRequestFrom + " " + ((now - _lastRequestAt) / 1000) + " s ago" : " (no connection request has reached this host yet)")
                + " handshakes=" + HandshakesCompleted + " authFailures=" + AuthFailures + " socketPacketsIn=" + (PacketsIn - probeIn) + " socketPacketsOut=" + PacketsOut
                + " maxPollGap=" + MaxPollGapMs + "ms pollStalls=" + PollStalls + (_unconnectedIgnored > 0 ? " ignoredUnconnected=" + _unconnectedIgnored : "")
                + " => " + ListenVerdict(ListenVerified, ConnectionRequests, PacketsIn - probeIn, HandshakesCompleted));
        }

        // W7.2.1: one-word reading of the host counters for the two-PC checklist (internal QA checklist §62).
        public static string ListenVerdict(bool verified, int requests, long packetsIn, int handshakes)
        {
            if (!verified) return "LOCAL_RECEIVE_NOT_PROVEN";
            if (handshakes > 0) return "PLAYER2_JOINED";
            if (requests > 0) return "REQUESTS_ARRIVE (answered by this host; if the client still reports no response, the replies do not reach it)";
            if (packetsIn > 0) return "PACKETS_ARRIVE_BUT_NO_VALID_REQUEST (other program / other LiteNetLib version / scanner)";
            return "NOTHING_ARRIVES (firewall, router port forwarding, CGNAT or the client uses another address / port)";
        }

        public bool IsConnected { get { return State == ConnState.Connected && _peer != null; } }
        // W11.2: the transport latency LiteNetLib measured (its ping = half the round trip), 0 before the first measurement
        public int LatencyMs { get { return _lastLatency < 0 ? 0 : _lastLatency; } }

        // 0.1.10: LiteNetLib only queues in Send; its own thread sends at its next 15 ms cycle. Plugin.LateUpdate calls Flush once per frame:
        // a frame that queued something wakes that thread at once (AutoResetEvent.Set, any thread), so the same NetPeer.Update merges, orders,
        // acknowledges and resends as before. Without a call the 15 ms cycle still sends everything. Main thread only, like Tick.
        bool _queued;
        public long Flushes { get; private set; }
        public void Flush()
        {
            if (!_queued) return;
            _queued = false;
            var net = _net; if (net == null || !net.IsRunning) return;   // stopped or never started: nothing to wake
            net.TriggerUpdate(); Flushes++;
        }
        void SendHandshake(NetPeer peer, NetDataWriter w) { peer.Send(w, ChannelReliable, DeliveryMethod.ReliableOrdered); _queued = true; }

        // Sends to the connected remote (client: the host; host: the authenticated client).
        public void Send(NetDataWriter w, DeliveryMethod method, byte channel) { TrySend(w, method, channel); }

        // W10.1.2 (0.37.1 QA: NpcSync sent 1165 B MsgType 25 datagrams, LiteNetLib threw TooBigPacketException at 1023 B and
        // the exception switched the whole NPC sync off): Unreliable / Sequenced / ReliableSequenced are never fragmented by
        // LiteNetLib 1.3.1, their limit is NetPeer.GetMaxSinglePacketSize(method) of THIS connection (MTU 1024 at connect,
        // MTU discovery may raise it later). An oversized datagram is refused here - logged with its MsgType, size, limit and
        // delivery method - instead of throwing into the caller; the caller splits by MaxSinglePacket (SnapshotParts).
        public bool TrySend(NetDataWriter w, DeliveryMethod method, byte channel)
        {
            if (!IsConnected) return false;
            int max = MaxSinglePacket(method);
            if (!Fragmentable(method) && w.Length > max) { Oversize(w, method, channel, max, null); return false; }
            try { _peer.Send(w, channel, method); _queued = true; return true; }
            catch (TooBigPacketException ex) { Oversize(w, method, channel, max, ex.Message); return false; }
        }

        public static bool Fragmentable(DeliveryMethod m) { return m == DeliveryMethod.ReliableOrdered || m == DeliveryMethod.ReliableUnordered; }

        // Largest datagram (bytes incl. our MsgType byte) one Send may carry with `method` on the current connection.
        // Without a connection: the LiteNetLib minimum (initial MTU 1024 minus the method's header).
        public int MaxSinglePacket(DeliveryMethod method)
        {
            var p = _peer;
            if (p != null) { try { return p.GetMaxSinglePacketSize(method); } catch { } }
            return MinSinglePacket(method);
        }
        public static int MinSinglePacket(DeliveryMethod method) { return NetConstants.InitialMtu - (method == DeliveryMethod.Unreliable ? NetConstants.HeaderSize : NetConstants.ChanneledHeaderSize); }

        public long OversizeRefused;
        readonly Dictionary<byte, long> _oversizeByType = new Dictionary<byte, long>();
        void Oversize(NetDataWriter w, DeliveryMethod method, byte channel, int max, string ex)
        {
            OversizeRefused++;
            byte t = w.Length > 0 ? w.Data[0] : (byte)0; long k; _oversizeByType.TryGetValue(t, out k); _oversizeByType[t] = ++k;
            if (k <= 5 || k % 100 == 0)
                _log.Error("NET_OVERSIZE MsgType " + t + " (" + (Enum.IsDefined(typeof(MsgType), t) ? ((MsgType)t).ToString() : "?") + ") " + w.Length + " B > " + max + " B allowed for " + method + " on channel " + channel
                    + " (mtu " + (_peer != null ? _peer.Mtu : 0) + "): datagram NOT sent (#" + k + " of this type)" + (ex != null ? " | " + ex : ""));
        }
        public string OversizeStats { get { var s = "oversizeRefused " + OversizeRefused; foreach (var kv in _oversizeByType) s += " t" + kv.Key + "=" + kv.Value; return s; } }

        // Host relay: send to the authenticated client unless it is `except` (MaxClients = 1). Never reaches a peer that
        // is still in the join-code challenge.
        public void SendToOthers(NetDataWriter w, DeliveryMethod method, byte channel, NetPeer except)
        {
            if (_net == null || Role != Role.Host || !IsConnected || _peer == except) return;
            TrySend(w, method, channel);
        }

        // ---- host side ----
        void OnConnectionRequest(ConnectionRequest req)
        {
            string ip = req.RemoteEndPoint.Address.ToString();
            ConnectionRequests++; _lastRequestFrom = req.RemoteEndPoint.ToString(); _lastRequestAt = Now;
            if (ConnectionRequests <= 20 || ConnectionRequests % 100 == 0)
                _log.Info("HOST_CONNECT_REQUEST #" + ConnectionRequests + " from " + req.RemoteEndPoint + " (" + req.Data.AvailableBytes + " B): the client's packets reach this host"
                    + (_pollGap > PollStallLogMs ? "; delivered late after a " + _pollGap + " ms main-thread gap (the client may have given up this attempt)" : ""));
            string why;
            if (!Limiter.AllowRequest(ip, out why))
            {
                _log.Warn("REJECT " + req.RemoteEndPoint + " code=" + RejectCode.RateLimited + " (" + why + ")");
                req.Reject(new[] { (byte)RejectCode.RateLimited });
                return;
            }
            if (req.Data.AvailableBytes > Hello.MaxBytes)
            {
                _log.Warn("REJECT " + req.RemoteEndPoint + " code=" + RejectCode.Oversized + " (" + req.Data.AvailableBytes + " bytes)");
                Limiter.Failure(ip);
                req.Reject(new[] { (byte)RejectCode.Oversized });
                return;
            }
            Hello hello;
            RejectCode? rej = Hello.TryRead(req.Data, out hello)
                ? Validation.Check(hello, SessionId, GameVersion, InstanceId, JoinKey == null)
                : RejectCode.Malformed;
            // W9.3.4: only CHECK here; the nonce is consumed below when the request is accepted into the challenge. A request
            // refused before that (HostNotReady while the host loads, SessionFull, RateLimited) never issued a challenge, so its
            // retransmission (LiteNetLib re-sends the same connect request while the attempt is open) is not a replay.
            if (rej == null && JoinKey != null && _seenClientNonces.Contains(hello.ClientNonce))
            {
                _log.Warn("REPLAY " + req.RemoteEndPoint + ": client nonce already used");
                Limiter.Failure(ip);
                rej = RejectCode.AuthFailed;
            }
            // One remote player: an authenticated client, a welcomed client preparing, or a peer in the challenge occupies the only slot.
            if (rej == null && (_net.ConnectedPeersCount >= ProtocolInfo.MaxClients || _peer != null || _joining != null || _pending.Count > 0)) rej = RejectCode.SessionFull;
            string notReady = rej == null ? GateReason() : null;
            if (notReady != null)
            {
                rej = JoinGate.Reject(notReady, GateFatal());
                _log.Info((rej == RejectCode.HostNotReady ? "JOIN_DEFERRED " : "JOIN_REFUSED ") + req.RemoteEndPoint + ": " + (rej == RejectCode.ScenarioInvalid ? "permanent" : rej == RejectCode.HostInPrologue ? "host in the prologue (host-only)" : "host not gameplay-ready") + " (" + notReady + ")");
            }

            if (rej != null)
            {
                _log.Warn("REJECT " + req.RemoteEndPoint + " code=" + rej.Value + " (" + (byte)rej.Value + ")"
                    + (hello != null ? " client protocol=" + hello.ProtocolVersion + " mod=" + Trim(hello.ModVersion) + " game=" + Trim(hello.GameVersion) + " instance=" + Trim(hello.InstanceId) : ""));
                req.Reject(RejectInfo.Payload(rej.Value, hello != null ? hello.ProtocolVersion : 0));   // W10.1: + host versions for a version rejection
                return;
            }
            if (JoinKey != null) _seenClientNonces.Add(hello.ClientNonce);   // single use from here: one challenge per client nonce
            var peer = req.Accept();
            peer.Tag = hello.InstanceId;
            if (JoinKey != null)
                _pending[peer] = new Pending { Peer = peer, Ip = ip, ClientInstance = hello.InstanceId, ClientNonce = hello.ClientNonce, ServerNonce = JoinAuth.NewNonce(), Since = Now };
            _log.Info("ACCEPT " + req.RemoteEndPoint + " client instance=" + hello.InstanceId + " peerId=" + peer.Id + (JoinKey != null ? " (join-code challenge pending)" : ""));
        }

        static string Trim(string s) { return s == null ? "" : s.Length > 40 ? s.Substring(0, 40) + "..." : s; }

        string GateReason()
        {
            if (HostGate == null) return null;
            try { return HostGate(); } catch (Exception ex) { _log.Error("HostGate threw (treated as not ready)", ex); return "gate error"; }
        }

        bool GateFatal()
        {
            if (HostGateFatal == null) return false;
            try { return HostGateFatal(); } catch (Exception ex) { _log.Error("HostGateFatal threw (treated as retryable)", ex); return false; }
        }

        // A scene change can close the same gate during authentication or while the client prepares.
        bool RefuseIfNotReady(NetPeer peer, string clientInstance)
        {
            string notReady = GateReason();
            if (notReady == null) return false;
            _log.Info("JOIN_DEFERRED " + peer + " instance=" + clientInstance + ": host not gameplay-ready (" + notReady + ")");
            peer.Disconnect(new[] { (byte)JoinGate.Reject(notReady, GateFatal()).Value });
            return true;
        }

        void SendWelcome(NetPeer peer, string clientInstance, byte[] hostProof)
        {
            if (RefuseIfNotReady(peer, clientInstance)) return;
            _joining = peer; _joiningInstance = clientInstance; _joiningSince = Now;
            var w = new NetDataWriter();
            new Welcome { SessionId = SessionId, HostInstanceId = InstanceId, GameVersion = GameVersion, PlayerSlot = 2, HostProof = hostProof ?? new byte[0], TestCampaign = TestCampaign, DevOptions = TestCampaign ? TestOptions : null }.Write(w);
            SendHandshake(peer, w);
            _log.Info("WELCOME sent to " + clientInstance + " (slot 2" + (hostProof != null ? ", join code verified" : "") + "), waiting for ClientReady");
        }

        void CompleteHostHandshake(NetPeer peer)
        {
            string clientInstance = _joiningInstance;
            _joining = null;
            if (RefuseIfNotReady(peer, clientInstance)) return;
            _peer = peer;
            RemoteInstanceId = clientInstance;
            HandshakesCompleted++;
            SetState(ConnState.Connected, "client " + RemoteInstanceId);
            _log.Info("HANDSHAKE_OK host side: " + RemoteInstanceId + " is ready (slot 2)");
            if (RemoteConnected != null) RemoteConnected(RemoteInstanceId);
        }

        // ---- both ----
        void OnPeerConnected(NetPeer peer)
        {
            if (Role == Role.Host)
            {
                Pending p;
                if (_pending.TryGetValue(peer, out p))
                {
                    var w = new NetDataWriter();
                    AuthMessages.WriteChallenge(w, p.ServerNonce);
                    SendHandshake(peer, w);
                    p.Since = Now;
                    _log.Info("AUTH_CHALLENGE sent to " + peer + " instance=" + p.ClientInstance);
                    return;
                }
                if (JoinKey != null) { _log.Warn("Unexpected connected peer " + peer + " without challenge state; disconnecting"); peer.Disconnect(); return; }
                SendWelcome(peer, peer.Tag as string, null);
            }
            else
            {
                TransportConnects++;
                _log.Info("TRANSPORT_CONNECTED -> " + peer + " attempt " + ConnectAttempts + ": the host answered over UDP (" + (JoinKey != null ? "join-code / key handshake" : "Welcome") + " next)");
                SetState(ConnState.Handshaking, JoinKey != null ? "transport connected, awaiting join-code challenge" : "transport connected, awaiting Welcome");
            }
        }

        void OnReceive(NetPeer peer, NetPacketReader reader, byte channel, DeliveryMethod method)
        {
            byte type;
            if (!reader.TryGetByte(out type)) { _log.Warn("Empty packet from " + peer); return; }

            if (Role == Role.Host)
            {
                Pending p;
                if (_pending.TryGetValue(peer, out p))
                {
                    // Single use: the challenge is consumed by the first message, right or wrong.
                    _pending.Remove(peer);
                    byte[] proof;
                    bool ok = type == (byte)MsgType.AuthResponse && AuthMessages.TryReadResponse(reader, out proof)
                        && JoinAuth.FixedTimeEquals(proof, ClientProof(p.ClientInstance, p.ClientNonce, p.ServerNonce));
                    if (!ok)
                    {
                        AuthFailures++;
                        Limiter.Failure(p.Ip);
                        _log.Warn("AUTH_FAILED " + peer + " instance=" + p.ClientInstance + (type == (byte)MsgType.AuthResponse ? ": wrong join code" : ": message type " + type + " before authentication"));
                        peer.Disconnect(new[] { (byte)RejectCode.AuthFailed });
                        return;
                    }
                    AuthSuccesses++;
                    Limiter.Success(p.Ip);
                    _log.Info("AUTH_OK " + peer + " instance=" + p.ClientInstance);
                    SendWelcome(peer, p.ClientInstance, HostProof(InstanceId, p.ClientInstance, p.ClientNonce, p.ServerNonce));
                    return;
                }
                if (peer == _joining)
                {
                    if (type == (byte)MsgType.ClientReady && reader.AvailableBytes == 0) { CompleteHostHandshake(peer); return; }
                    _log.Warn("Message type " + type + " from " + peer + " before ClientReady; disconnecting");
                    _joining = null;
                    peer.Disconnect();
                    return;
                }
                if (peer != _peer) { _log.Warn("Message type " + type + " from unknown peer " + peer + "; disconnecting"); peer.Disconnect(); return; }
            }
            else
            {
                if (type == (byte)MsgType.AuthChallenge) { OnChallenge(peer, reader); return; }
                if (type == (byte)MsgType.Welcome) { OnWelcome(peer, reader); return; }
            }

            if (State == ConnState.Connected && peer == _peer && _handlers.Length != 0 && type != (byte)MsgType.Welcome
                && type != (byte)MsgType.AuthChallenge && type != (byte)MsgType.AuthResponse && type != (byte)MsgType.ClientReady)
            {
                Dispatch(peer, type, reader);
                return;
            }
            _log.Warn("Unexpected message type " + type + " from " + peer + " in state " + State);
        }

        void OnChallenge(NetPeer peer, NetPacketReader reader)
        {
            byte[] serverNonce;
            if (State != ConnState.Handshaking || _challenged || !AuthMessages.TryReadChallenge(reader, out serverNonce))
            {
                _log.Error("AUTH_PROTOCOL_ERROR: unexpected or malformed challenge in state " + State);
                peer.Disconnect();
                return;
            }
            _challenged = true;
            if (JoinKey == null)
            {
                Fatal("AUTH_REQUIRED: the host requires a join code; use Join Game (F8 menu) with the code shown on the host PC");
                peer.Disconnect();
                return;
            }
            _serverNonce = serverNonce;
            var proof = ClientProof(InstanceId, _clientNonce, serverNonce);
            if (AuthResponseHook != null) proof = AuthResponseHook(proof);
            var w = new NetDataWriter();
            AuthMessages.WriteResponse(w, proof);
            SendHandshake(peer, w);
            _log.Info("AUTH_RESPONSE sent");
        }

        void OnWelcome(NetPeer peer, NetPacketReader reader)
        {
            Welcome wel;
            if (State != ConnState.Handshaking || !Welcome.TryRead(reader, out wel)) { _log.Error("Malformed or unexpected Welcome in state " + State); peer.Disconnect(); return; }
            if (wel.GameVersion != GameVersion || wel.HostModVersion != ProtocolInfo.ModVersion || (JoinKey == null && wel.SessionId != SessionId))
            {
                _log.Error("WELCOME_MISMATCH host game=" + Trim(wel.GameVersion) + " mod=" + Trim(wel.HostModVersion) + (JoinKey == null ? " session=" + Trim(wel.SessionId) : ""));
                Fatal("host version or session differs");
                peer.Disconnect();
                return;
            }
            if (JoinKey != null)
            {
                bool ok = _challenged && _serverNonce != null && wel.HostProof.Length == JoinAuth.ProofBytes
                    && JoinAuth.FixedTimeEquals(wel.HostProof, HostProof(wel.HostInstanceId, InstanceId, _clientNonce, _serverNonce));
                if (!ok)
                {
                    LastFailure = ConnectFailure.HostNotAuthenticated;
                    Fatal("HOST_NOT_AUTHENTICATED: the host did not prove the join code (wrong host address, or a host started without this code)");
                    peer.Disconnect();
                    return;
                }
            }
            _serverNonce = null;
            RemoteInstanceId = wel.HostInstanceId;
            RemoteSessionId = wel.SessionId;
            HostTestCampaign = wel.TestCampaign;
            HostTestOptions = wel.TestCampaign ? wel.DevOptions : null;
            HostWaitReason = null;
            ConnectAttempts = 0;
            LastFailure = ConnectFailure.None;
            _log.Info("WELCOME client side: host=" + wel.HostInstanceId + " slot=" + wel.PlayerSlot + " mod=" + wel.HostModVersion + " game=" + wel.GameVersion + (wel.TestCampaign && wel.DevOptions != null ? " (host test options: " + wel.DevOptions.LogText + ")" : "") + (wel.TestCampaign ? " MULTIPLAYER TEST CAMPAIGN" : "") + (JoinKey != null ? " (host proved the join code)" : ""));
            if (AutoReady) { SendReady(); return; }
            SetState(ConnState.Preparing, "host " + wel.HostInstanceId + " welcomed us; preparing before ClientReady");
            if (Welcomed != null) Welcomed();
        }

        void SendReady()
        {
            var w = new NetDataWriter();
            w.Put((byte)MsgType.ClientReady);
            SendHandshake(_peer, w);
            HandshakesCompleted++;
            SetState(ConnState.Connected, "host " + RemoteInstanceId);
            _log.Info("HANDSHAKE_OK client side: ClientReady sent to host=" + RemoteInstanceId);
            if (RemoteConnected != null) RemoteConnected(RemoteInstanceId);
        }

        // N1.2: the owner finished its preparation (save isolation armed and verified, client systems built).
        // Later reconnects of this node send ClientReady automatically.
        public bool ConfirmReady()
        {
            if (Role != Role.Client || State != ConnState.Preparing || _peer == null) return false;
            AutoReady = true;
            SendReady();
            return true;
        }

        // N1.2: preparation failed (e.g. save isolation not verifiable): disconnect without retry.
        public void AbortPreparation(string why)
        {
            if (Role != Role.Client) return;
            Fatal("PREPARATION_FAILED: " + why);
            if (_peer != null) _peer.Disconnect(); else SetState(ConnState.Failed, why);
        }

        void Fatal(string why)
        {
            FatalReason = why;
            _log.Error("CONNECT_FAILED_FATAL: " + why + "; not retrying.");
        }

        int _rejHostProtocol = -1; string _rejHostMod;
        void OnPeerDisconnected(NetPeer peer, DisconnectInfo info)
        {
            string extra = ""; _rejHostProtocol = -1; _rejHostMod = null;
            RejectCode? code = null;
            if ((info.Reason == DisconnectReason.ConnectionRejected || info.Reason == DisconnectReason.RemoteConnectionClose)
                && info.AdditionalData != null && info.AdditionalData.AvailableBytes >= 1)
            {
                RejectCode rc; RejectInfo.TryRead(info.AdditionalData, out rc, out _rejHostProtocol, out _rejHostMod); code = rc;
                extra = " rejectCode=" + code.Value + " (" + (byte)code.Value + ")";
            }
            if (info.SocketErrorCode != SocketError.Success) extra += " socketError=" + info.SocketErrorCode + " (" + (int)info.SocketErrorCode + ")";

            if (Role == Role.Host)
            {
                _pending.Remove(peer);
                if (peer == _joining) _joining = null;
                _log.Warn("DISCONNECT peer=" + peer + " reason=" + info.Reason + extra);
                if (peer == _peer)
                {
                    if (State == ConnState.Connected && RemoteDisconnected != null) RemoteDisconnected(info.Reason.ToString());
                    _peer = null; RemoteInstanceId = null;
                }
                if (_net != null && _peer == null) SetState(ConnState.Listening, "waiting for Player 2");
                return;
            }

            LastDisconnect = info.Reason;
            if (code.HasValue) LastReject = code;
            bool wasConnected = State == ConnState.Connected, wasHandshaking = State == ConnState.Handshaking || State == ConnState.Preparing;
            bool quietRetry = info.Reason == DisconnectReason.ConnectionFailed && ConnectAttempts > 5 && ConnectAttempts % 20 != 0;
            if (!quietRetry) _log.Warn("DISCONNECT peer=" + peer + " reason=" + info.Reason + extra);
            // W7.2.1: classify instead of a bare ConnectionFailed (see ConnectFailure).
            if (code.HasValue)
            {
                LastFailure = ConnectFailure.Rejected;
                _log.Warn("CONNECT_REJECTED by the host: " + code.Value + " (" + (byte)code.Value + ") - " + RejectMeaning(code.Value)
                    + " [this PC: protocol=" + ProtocolInfo.ProtocolVersion + " mod=" + ProtocolInfo.ModVersion + " game=" + GameVersion + "]"
                    + (RejectInfo.Extended(code.Value) ? " " + RejectInfo.Explain(code.Value, _rejHostProtocol, _rejHostMod) : ""));
            }
            else if (info.Reason == DisconnectReason.ConnectionFailed)
            {
                LastFailure = ConnectFailure.NoResponse;
                NoResponseCount++;
                LastAttemptPacketsIn = PacketsIn - _attemptPacketsIn;
                if (!quietRetry)
                    _log.Warn("CONNECT_NO_RESPONSE attempt " + ConnectAttempts + " -> " + ConnectAddress + ":" + Port + ": "
                        + (LastAttemptPacketsIn == 0
                            ? "no UDP reply at all, socketPacketsIn=0 (host not started / not listening on this port, blocked by a firewall, router port forwarding missing, or wrong address - this PC cannot tell which; the host log's HOST_LISTEN_STATUS / HOST_CONNECT_REQUEST lines can)"
                            : "no connection accepted, but socketPacketsIn=" + LastAttemptPacketsIn + " datagram(s) arrived during the attempt (late or foreign replies - compare with HOST_POLL_STALL / HOST_CONNECT_REQUEST in the host log)"));
            }
            else if (wasConnected) LastFailure = ConnectFailure.ConnectionLost;
            else if (wasHandshaking && LastFailure != ConnectFailure.HandshakeTimeout && LastFailure != ConnectFailure.HostNotAuthenticated) LastFailure = ConnectFailure.ConnectionLost;
            if (State == ConnState.Connected && peer == _peer && RemoteDisconnected != null) RemoteDisconnected(info.Reason.ToString());

            _peer = null;
            _serverNonce = null;
            if (_disposed) return;
            if (FatalReason != null) { SetState(ConnState.Failed, FatalReason); return; }
            if (code.HasValue && Validation.IsFatal(code.Value))
            {
                FatalReason = "host rejected the connection with " + code.Value;
                _log.Error("CONNECT_FAILED_FATAL: " + FatalReason + "; not retrying." + (code.Value == RejectCode.AuthFailed
                    ? " Check the join code (a new code is generated each time the host starts)."
                    : code.Value == RejectCode.HostInPrologue ? " Join again once the host has finished the intro."
                    : RejectInfo.Extended(code.Value) ? " " + RejectInfo.Explain(code.Value, _rejHostProtocol, _rejHostMod) + "." : " Restart both instances via the launcher."));
                SetState(ConnState.Failed, "rejected " + code.Value);
                return;
            }
            HostWaitReason = code == RejectCode.HostNotReady ? "host not gameplay-ready" : null;
            int delay = code == RejectCode.RateLimited ? RateLimitedDelayMs : code == RejectCode.HostNotReady ? HostNotReadyDelayMs : ReconnectDelayMs;
            _retryAt = Now + delay;
            SetState(ConnState.WaitingRetry, "retry in " + delay + " ms");
        }

        public static string RejectMeaning(RejectCode c)
        {
            switch (c)
            {
                case RejectCode.ProtocolMismatch: return "different network protocol version (both PCs need the same release)";
                case RejectCode.ModVersionMismatch: return "different mod version (both PCs need the same release)";
                case RejectCode.GameVersionMismatch: return "different game version";
                case RejectCode.AuthFailed: return "join code / key not accepted (wrong or old code, or an F10 developer join at an F8 host)";
                case RejectCode.AuthRequired: return "host requires a join code";
                case RejectCode.HostNotReady: return "host is still preparing the session (retrying)";
                case RejectCode.SessionFull: return "another Player 2 is connected or joining";
                case RejectCode.RateLimited: return "too many failed attempts from this address (retrying later)";
                case RejectCode.ScenarioInvalid: return "host story test invalid (permanent)";
                case RejectCode.HostInPrologue: return "host is in the single-player prologue (story 0..2); join again after the intro";
                default: return "malformed or invalid request";
            }
        }

        void OnNetworkError(IPEndPoint ep, SocketError err)
        {
            _log.Error("NETWORK_ERROR endpoint=" + ep + " socketError=" + err + " (" + (int)err + ")");
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_net != null)
            {
                int port = _net.LocalPort;
                try
                {
                    _log.Info("SHUTDOWN: disconnecting " + _net.ConnectedPeersCount + " peer(s), stopping network");
                    _net.DisconnectAll();
                    _net.Stop(true);
                }
                catch (Exception ex) { _log.Error("Shutdown error", ex); }
                _net = null;
                if (Role == Role.Host && SocketBound)
                {
                    // W7.2.1: prove the UDP port is free again (a new session in the same game process must be able to bind it).
                    IPAddress bind;
                    if (!IPAddress.TryParse(BindAddress, out bind)) bind = IPAddress.Any;
                    string probe = ProbeBindError(bind, port);
                    bool released = probe.StartsWith("unknown");
                    _log.Info("HOST_SESSION_STOPPED role=Host address=" + BindAddress + " port=" + port + " connectionRequests=" + ConnectionRequests + " handshakes=" + HandshakesCompleted
                        + " socketReleased=" + released + (released ? "" : " (" + probe + ")"));
                    SocketReleased = released;
                }
            }
            _pending.Clear();
            _joining = null;
            State = ConnState.Stopped;
            _log.Info("STATE -> Stopped (disposed)");
        }
    }
}
