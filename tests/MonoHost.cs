// Runs a managed test program inside the game's OWN Mono runtime (MonoBleedingEdge\EmbedRuntime\mono-2.0-bdwgc.dll), without starting the
// game: .NET Framework refuses to JIT methods that call Unity engine functions, so Harmony patches on original methods can only be
// installed here. The game folder is only read. Engine functions are not available: a program that calls one gets an exception.
// Usage: TS2MP.MonoHost.exe <game Managed folder> <program.exe> <assembly folder> [more assembly folders]   exit code = the program's
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

static class MonoHost
{
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryW(string path);
    const string Lib = "mono-2.0-bdwgc.dll"; const CallingConvention C = CallingConvention.Cdecl;
    [DllImport(Lib, CallingConvention = C)] static extern void mono_set_dirs(byte[] lib, byte[] etc);
    [DllImport(Lib, CallingConvention = C)] static extern void mono_set_assemblies_path(byte[] path);
    [DllImport(Lib, CallingConvention = C)] static extern IntPtr mono_jit_init_version(byte[] name, byte[] version);
    [DllImport(Lib, CallingConvention = C)] static extern IntPtr mono_domain_assembly_open(IntPtr domain, byte[] file);
    [DllImport(Lib, CallingConvention = C)] static extern int mono_jit_exec(IntPtr domain, IntPtr assembly, int argc, IntPtr[] argv);
    static byte[] U(string s) { return Encoding.UTF8.GetBytes(s + "\0"); }

    static int Main(string[] a)
    {
        string managed = Path.GetFullPath(a[0]), program = Path.GetFullPath(a[1]);
        string mono = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(managed)), "MonoBleedingEdge");
        if (LoadLibraryW(Path.Combine(mono, "EmbedRuntime", Lib)) == IntPtr.Zero) { Console.WriteLine("game Mono runtime not loaded, error " + Marshal.GetLastWin32Error()); return 3; }
        mono_set_dirs(U(managed), U(Path.Combine(mono, "etc")));
        mono_set_assemblies_path(U(string.Join(";", new[] { managed }.Concat(a.Skip(2).Select(Path.GetFullPath)).ToArray())));
        IntPtr domain = mono_jit_init_version(U("TS2MP.MonoHost"), U("v4.0.30319")), asm = mono_domain_assembly_open(domain, U(program));
        if (asm == IntPtr.Zero) { Console.WriteLine("program not loaded: " + program); return 3; }
        var argv = new[] { program, managed }.Select(s => { var b = U(s); var p = Marshal.AllocHGlobal(b.Length); Marshal.Copy(b, 0, p, b.Length); return p; }).ToArray();
        int code = mono_jit_exec(domain, asm, argv.Length, argv);
        Console.Out.Flush();
        return code;
    }
}
