// Shared by the plugin and standalone launcher. BepInEx 5 expects a System.Version.
using System.Reflection;
using TS2MP.Shared;

[assembly: AssemblyVersion(ReleaseVersion.Numeric)]
[assembly: AssemblyFileVersion(ReleaseVersion.Numeric)]
[assembly: AssemblyInformationalVersion(ReleaseVersion.Public)]

namespace TS2MP.Shared
{
    internal static class ReleaseVersion
    {
        public const string Public = "0.1.13";
        public const string Numeric = "0.1.13.0";
        public const string Stage = "Public Alpha";   // shown to players next to the version (What's New, F8 menu)
        public const string Game = "1.27c";   // supported game version (manifest header, automatic update check)
    }
}
