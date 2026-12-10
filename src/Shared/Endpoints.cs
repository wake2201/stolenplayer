// W9.3.5: which address Player 2 should use, and why a join got no reply (Unity-free; the F8 menu calls it).
// Root cause of the 0.36.5 report: the address typed by Player 2 was the exit address of the host's Cloudflare WARP VPN
// (104.28.249.174), copied from a "what is my IP" page. Nothing listens there for this PC, and both games even ran on the
// same PC. The mod has no address of its own: these helpers list the addresses this PC really has (same PC / LAN / virtual
// LAN), name VPN adapters, and turn a "no reply at all" failure into a hint by the class of the destination.
// No web lookup on purpose: it would report the VPN exit again. The router's public address stays a manual entry.
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace TS2MP.Shared
{
    public enum AddressClass { Invalid, Loopback, Lan, LinkLocal, Cgnat, Cloudflare, Public, Name }
    public enum AdapterKind { Physical, Vpn, VirtualLan, VirtualMachine }
    public enum EndpointScope { SamePc, Lan, VirtualLan, Manual }

    public sealed class AdapterInfo
    {
        public string Name = "", Description = "", Type = "";
        public string[] Addresses = new string[0];
        public bool HasGateway;
        public AdapterKind Kind { get { return Endpoints.KindOf(Name, Description, Type); } }
    }

    public sealed class EndpointCandidate
    {
        public EndpointScope Scope; public string Address, Adapter;
        public string Label
        {
            get
            {
                switch (Scope)
                {
                    case EndpointScope.SamePc: return "Gleicher PC";
                    case EndpointScope.Lan: return "Heimnetz (LAN)";
                    case EndpointScope.VirtualLan: return "Virtuelles Netz (" + Adapter + ")";
                    default: return "Eigene Adresse";
                }
            }
        }
    }

    public static class Endpoints
    {
        public const string Loopback = "127.0.0.1";

        // Cloudflare's IPv4 blocks (published proxy ranges + its whole 104.16.0.0/12 allocation, which holds the WARP exit
        // addresses such as 104.28.x). A join to one of these never reaches a home PC.
        static readonly string[] CloudflareNets =
        {
            "104.16.0.0/12", "172.64.0.0/13", "173.245.48.0/20", "103.21.244.0/22", "103.22.200.0/22", "103.31.4.0/22", "141.101.64.0/18",
            "108.162.192.0/18", "190.93.240.0/20", "188.114.96.0/20", "197.234.240.0/22", "198.41.128.0/17", "162.158.0.0/15", "131.0.72.0/22"
        };

        static bool TryV4(string s, out uint v)
        {
            v = 0; IPAddress ip;
            if (!NetConfig.IsIPv4Literal(s) || !IPAddress.TryParse(s, out ip) || ip.AddressFamily != AddressFamily.InterNetwork) return false;
            var b = ip.GetAddressBytes();
            v = ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
            return true;
        }

        static bool In(uint v, string cidr)
        {
            int slash = cidr.IndexOf('/'); uint net; TryV4(cidr.Substring(0, slash), out net);
            int bits = int.Parse(cidr.Substring(slash + 1), System.Globalization.CultureInfo.InvariantCulture);
            uint mask = bits == 0 ? 0u : 0xFFFFFFFFu << (32 - bits);
            return (v & mask) == (net & mask);
        }

        public static AddressClass Classify(string host)
        {
            host = (host ?? "").Trim();
            if (!NetConfig.ValidConnectAddress(host)) return AddressClass.Invalid;
            uint v;
            if (!TryV4(host, out v)) return AddressClass.Name;
            if (In(v, "127.0.0.0/8")) return AddressClass.Loopback;
            if (In(v, "10.0.0.0/8") || In(v, "172.16.0.0/12") || In(v, "192.168.0.0/16")) return AddressClass.Lan;
            if (In(v, "169.254.0.0/16")) return AddressClass.LinkLocal;
            if (In(v, "100.64.0.0/10")) return AddressClass.Cgnat;
            foreach (var n in CloudflareNets) if (In(v, n)) return AddressClass.Cloudflare;
            if (In(v, "0.0.0.0/8") || In(v, "224.0.0.0/3")) return AddressClass.Invalid;
            return AddressClass.Public;
        }

        static readonly string[] VirtualLanWords = { "tailscale", "zerotier", "hamachi", "radmin", "netbird" };
        static readonly string[] VmWords = { "virtualbox", "vmware", "hyper-v", "vethernet", "wsl", "docker" };
        static readonly string[] VpnWords = { "warp", "cloudflare", "vpn", "wireguard", "tap-windows", "nordlynx", "proton", "mullvad", "surfshark", "anyconnect", "globalprotect", "pangp", "fortinet", "wintun" };

        // Classification by name / description / NetworkInterfaceType name. Only used for order and warnings, never to block.
        public static AdapterKind KindOf(string name, string description, string type)
        {
            string s = ((name ?? "") + " | " + (description ?? "")).ToLowerInvariant();
            foreach (var w in VirtualLanWords) if (s.Contains(w)) return AdapterKind.VirtualLan;
            foreach (var w in VmWords) if (s.Contains(w)) return AdapterKind.VirtualMachine;
            foreach (var w in VpnWords) if (s.Contains(w)) return AdapterKind.Vpn;
            if (type == "Tunnel" || type == "Ppp") return AdapterKind.Vpn;
            return AdapterKind.Physical;
        }

        // Same PC first, then LAN addresses of real adapters (the one with a default gateway first), then virtual LANs.
        // VPN and virtual-machine adapters are never offered (a WARP adapter even carries a 172.16.x "LAN" address).
        public static List<EndpointCandidate> Candidates(IList<AdapterInfo> adapters)
        {
            var r = new List<EndpointCandidate> { new EndpointCandidate { Scope = EndpointScope.SamePc, Address = Loopback, Adapter = "Loopback" } };
            var seen = new HashSet<string> { Loopback };
            for (int pass = 0; pass < 3; pass++)
                foreach (var a in adapters ?? new AdapterInfo[0])
                {
                    var k = a.Kind;
                    bool want = pass == 0 ? k == AdapterKind.Physical && a.HasGateway : pass == 1 ? k == AdapterKind.Physical && !a.HasGateway : k == AdapterKind.VirtualLan;
                    if (!want) continue;
                    foreach (var ip in a.Addresses ?? new string[0])
                    {
                        var c = Classify(ip);
                        bool ok = k == AdapterKind.VirtualLan ? (c == AddressClass.Lan || c == AddressClass.Cgnat || c == AddressClass.Public) : c == AddressClass.Lan;
                        if (!ok || !seen.Add(ip)) continue;
                        r.Add(new EndpointCandidate { Scope = k == AdapterKind.VirtualLan ? EndpointScope.VirtualLan : EndpointScope.Lan, Address = ip, Adapter = a.Name });
                    }
                }
            return r;
        }

        public static List<string> VpnAdapters(IList<AdapterInfo> adapters)
        {
            var r = new List<string>();
            foreach (var a in adapters ?? new AdapterInfo[0]) if (a.Kind == AdapterKind.Vpn) r.Add(string.IsNullOrEmpty(a.Description) ? a.Name : a.Description);
            return r;
        }

        public static bool IsOwnAddress(string host, IList<AdapterInfo> adapters)
        {
            if (Classify(host) == AddressClass.Loopback) return true;
            foreach (var a in adapters ?? new AdapterInfo[0]) foreach (var ip in a.Addresses ?? new string[0]) if (ip == host) return true;
            return false;
        }

        // The invitation address: a valid manual entry wins (e.g. the router's public address or a DNS name), else the first
        // LAN address, else the same-PC address.
        public static EndpointCandidate Invite(IList<EndpointCandidate> candidates, string manual)
        {
            manual = (manual ?? "").Trim();
            if (manual.Length > 0 && NetConfig.ValidConnectAddress(manual))
            {
                foreach (var c in candidates ?? new EndpointCandidate[0]) if (c.Address == manual) return c;
                return new EndpointCandidate { Scope = EndpointScope.Manual, Address = manual, Adapter = "manual" };
            }
            foreach (var c in candidates ?? new EndpointCandidate[0]) if (c.Scope == EndpointScope.Lan) return c;
            return new EndpointCandidate { Scope = EndpointScope.SamePc, Address = Loopback, Adapter = "Loopback" };
        }

        // Real adapters of this PC (Up, not loopback, IPv4 only). Never throws; empty on any failure.
        public static List<AdapterInfo> Scan()
        {
            var r = new List<AdapterInfo>();
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    try
                    {
                        if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                        var p = ni.GetIPProperties(); var ips = new List<string>(); bool gw = false;
                        foreach (var ua in p.UnicastAddresses) if (ua.Address.AddressFamily == AddressFamily.InterNetwork) ips.Add(ua.Address.ToString());
                        try { foreach (var g in p.GatewayAddresses) if (g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)) gw = true; } catch { }
                        if (ips.Count == 0) continue;
                        r.Add(new AdapterInfo { Name = ni.Name ?? "", Description = ni.Description ?? "", Type = ni.NetworkInterfaceType.ToString(), Addresses = ips.ToArray(), HasGateway = gw });
                    }
                    catch { }
                }
            }
            catch { }
            return r;
        }

        // True when a UDP socket on this PC already holds `port` (all interfaces), i.e. a host very likely runs on this PC.
        // An exclusive bind probe, closed at once; any other error = unknown = false.
        public static bool PortInUseLocally(int port)
        {
            Socket s = null;
            try
            {
                s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                s.ExclusiveAddressUse = true;
                s.Bind(new IPEndPoint(IPAddress.Any, port));
                return false;
            }
            catch (SocketException ex) { return ex.SocketErrorCode == SocketError.AddressAlreadyInUse; }
            catch { return false; }
            finally { if (s != null) try { s.Close(); } catch { } }
        }

        public static string ClassName(AddressClass c)
        {
            switch (c)
            {
                case AddressClass.Loopback: return "same-PC loopback";
                case AddressClass.Lan: return "private LAN";
                case AddressClass.LinkLocal: return "link-local (no network)";
                case AddressClass.Cgnat: return "CGNAT / virtual network 100.64/10";
                case AddressClass.Cloudflare: return "Cloudflare (VPN exit / proxy, not a home PC)";
                case AddressClass.Public: return "public internet";
                case AddressClass.Name: return "DNS name";
                default: return "invalid";
            }
        }

        // Before the first attempt: a warning for a destination that cannot be a host (null = nothing to say).
        public static string DestinationWarning(string host, int port, bool hostPortLocal)
        {
            var c = Classify(host);
            if (c == AddressClass.Cloudflare) return CloudflareText(host);
            if (hostPortLocal && c != AddressClass.Loopback) return "Auf diesem PC ist UDP " + port + " bereits belegt (Host auf diesem PC?) – für zwei Spiele auf einem PC die Adresse 127.0.0.1 verwenden.";
            return null;
        }

        static string CloudflareText(string host)
        {
            return "Die Adresse " + host + " gehört Cloudflare (z. B. WARP / 1.1.1.1-VPN) – das ist nicht der PC des Hosts. Der Host soll das VPN beenden und die Adresse aus seinem F8-Menü weitergeben.";
        }

        // After a give-up with not a single reply: the most likely cause for this destination (German, shown in the menu).
        public static string NoResponseHint(string host, int port, bool hostPortLocal, bool ownAddress)
        {
            var c = Classify(host);
            switch (c)
            {
                case AddressClass.Cloudflare: return CloudflareText(host);
                case AddressClass.Loopback:
                    return hostPortLocal ? "Auf diesem PC ist UDP " + port + " belegt, aber der Host antwortet nicht – läuft dort wirklich das Host-Spiel (F8 → Sitzung vorbereiten)?"
                        : "127.0.0.1 erreicht nur ein Host-Spiel auf diesem PC – hier läuft keins auf UDP " + port + ". Für einen anderen PC dessen Adresse aus seinem F8-Menü verwenden.";
            }
            if (hostPortLocal && !ownAddress) return "Der Host läuft auf diesem PC (UDP " + port + " ist hier belegt) – als Adresse 127.0.0.1 verwenden.";
            switch (c)
            {
                case AddressClass.Lan: return "Heimnetz-Adresse: beide PCs müssen im selben Netz sein, und die Windows-Firewall des Hosts muss UDP " + port + " für das Spiel erlauben.";
                case AddressClass.LinkLocal: return "169.254.x ist eine Notfall-Adresse ohne Netzwerk – Netzwerkverbindung des Hosts prüfen.";
                case AddressClass.Cgnat: return "100.64.x ist eine Provider-NAT- oder Tailscale-Adresse – nur erreichbar, wenn beide im selben virtuellen Netz sind.";
                default: return "Internet: Der Host braucht eine UDP-Portweiterleitung " + port + " im Router auf seinen PC, eine Firewall-Freigabe und darf kein VPN nutzen. Im selben Heimnetz die LAN-Adresse aus dem F8-Menü des Hosts verwenden.";
            }
        }
    }

    // W9.3.5 invitation: "TS2MP <address>:<port> <CODE>" - one text for Player 2 (address, port and the unchanged join code;
    // the code still only derives the HMAC key, it carries no address).
    public static class Invitation
    {
        public const string Tag = "TS2MP";

        public static string Format(string host, int port, string code)
        {
            return Tag + " " + host + ":" + port.ToString(System.Globalization.CultureInfo.InvariantCulture) + " " + code;
        }

        public static bool TryParse(string text, out string host, out int port, out string code)
        {
            host = null; port = 0; code = null;
            if (string.IsNullOrEmpty(text) || text.Length > 4096) return false;
            var tok = text.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i + 1 < tok.Length; i++)
            {
                if (!string.Equals(tok[i], Tag, StringComparison.OrdinalIgnoreCase)) continue;
                string hp = tok[i + 1]; int colon = hp.LastIndexOf(':');
                if (colon <= 0) return false;
                string h = hp.Substring(0, colon); int p;
                if (!NetConfig.ValidConnectAddress(h) || !NetConfig.TryParsePort(hp.Substring(colon + 1), out p)) return false;
                string rest = string.Join(" ", tok, i + 2, tok.Length - i - 2);
                string n = JoinAuth.Normalize(MenuRules.ExtractCode(rest));
                if (n == null) return false;
                host = h; port = p; code = n;
                return true;
            }
            return false;
        }
    }
}
