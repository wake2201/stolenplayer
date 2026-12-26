// 0.1.10: the first two-digit patch number must sort above 0.1.9 wherever versions are compared; protocol unchanged.
using System;
using TS2MP.Shared;

static partial class V0110Tests
{
    static partial void RegisterVersion()
    {
        Run("V.01 protocol 74 / mod 0.1.12; 0.1.10 sorts above 0.1.9 and below 0.1.11 and 0.2.0", VersionOrder);
    }
    static SemVer Ver(string s) { SemVer v; Expect(SemVer.TryParse(s, out v), "parse " + s); return v; }
    static void VersionOrder()
    {
        Expect(ProtocolInfo.ProtocolVersion == 74 && ProtocolInfo.ModVersion == "0.1.12", "protocol " + ProtocolInfo.ProtocolVersion + " mod " + ProtocolInfo.ModVersion);
        var v = Ver("v0.1.10"); Expect(v.CompareTo(Ver("0.1.9")) > 0 && Ver("0.1.9").CompareTo(v) < 0 && v.CompareTo(Ver("0.1.11")) < 0 && v.CompareTo(Ver("0.2.0")) < 0 && v.CompareTo(Ver("0.1.10")) == 0, "order");
        Expect(new Version("0.1.10.0") > new Version("0.1.9.0"), "assembly version");
    }
}
