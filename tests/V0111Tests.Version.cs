// 0.1.11 to 0.1.15: version order for the updater; the wire additions of 0.1.11, the travel rules of 0.1.12, the menus of 0.1.13 and the new project address of 0.1.14 need no protocol number because unequal mod versions never connect.
using System;
using TS2MP.Shared;

static partial class V0111Tests
{
    static partial void RegisterVersion()
    {
        Run("V1 protocol 74 / mod 0.1.15 sorts above 0.1.14, 0.1.13, 0.1.12, 0.1.11 and 0.1.10", VersionOrder);
        Run("V2 v0.1.10 to v0.1.14 are refused at join (unequal mod versions never connect)", OldPeer);
    }
    static SemVer Ver(string s) { SemVer v; Expect(SemVer.TryParse(s, out v), "parse " + s); return v; }
    static void VersionOrder()
    {
        Expect(ProtocolInfo.ProtocolVersion == 74 && ProtocolInfo.ModVersion == "0.1.15", "protocol " + ProtocolInfo.ProtocolVersion + " mod " + ProtocolInfo.ModVersion);
        Expect(Ver("v0.1.15").CompareTo(Ver("0.1.14")) > 0 && Ver("v0.1.14").CompareTo(Ver("0.1.13")) > 0 && Ver("v0.1.13").CompareTo(Ver("0.1.12")) > 0 && Ver("v0.1.12").CompareTo(Ver("0.1.11")) > 0 && Ver("0.1.11").CompareTo(Ver("0.1.10")) > 0 && Ver("0.1.15").CompareTo(Ver("0.2.0")) < 0 && new Version(ReleaseVersion.Numeric) > new Version("0.1.13.0"), "order");
    }
    static void OldPeer()
    {
        foreach (var old in new[] { "0.1.10", "0.1.11", "0.1.12", "0.1.13", "0.1.14" })
        {
        var h = new Hello { Magic = ProtocolInfo.Magic, ProtocolVersion = 74, ModVersion = old, GameVersion = "g", SessionId = "s", ClientNonce = new byte[JoinAuth.NonceBytes] };
        Expect(Validation.Check(h, "s", "g", "host", true) == RejectCode.ModVersionMismatch, old + " refused");
        }
    }
}
