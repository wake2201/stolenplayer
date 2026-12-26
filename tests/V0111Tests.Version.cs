// 0.1.11: version order for the updater; the wire additions need no protocol number because unequal mod versions never connect.
using System;
using TS2MP.Shared;

static partial class V0111Tests
{
    static partial void RegisterVersion()
    {
        Run("V1 protocol 74 / mod 0.1.11 sorts above 0.1.10", VersionOrder);
        Run("V2 v0.1.10 is refused at join (creature kind and alarm action are unknown there)", OldPeer);
    }
    static SemVer Ver(string s) { SemVer v; Expect(SemVer.TryParse(s, out v), "parse " + s); return v; }
    static void VersionOrder()
    {
        Expect(ProtocolInfo.ProtocolVersion == 74 && ProtocolInfo.ModVersion == "0.1.11", "protocol " + ProtocolInfo.ProtocolVersion + " mod " + ProtocolInfo.ModVersion);
        Expect(Ver("v0.1.11").CompareTo(Ver("0.1.10")) > 0 && Ver("0.1.11").CompareTo(Ver("0.2.0")) < 0 && new Version(ReleaseVersion.Numeric) > new Version("0.1.10.0"), "order");
    }
    static void OldPeer()
    {
        var h = new Hello { Magic = ProtocolInfo.Magic, ProtocolVersion = 74, ModVersion = "0.1.10", GameVersion = "g", SessionId = "s", ClientNonce = new byte[JoinAuth.NonceBytes] };
        Expect(Validation.Check(h, "s", "g", "host", true) == RejectCode.ModVersionMismatch, "0.1.10 refused");
    }
}
