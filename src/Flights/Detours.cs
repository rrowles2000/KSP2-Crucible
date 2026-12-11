using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Crucible.Core;
using HarmonyLib;

namespace Crucible.Flights
{
    // Why does a patched method sometimes throw a NullReferenceException at its very first instruction, on every call?
    // `detours` writes out how every Harmony-patched method's machine code starts (Windows / Proton game only).
    internal static class Detours
    {
        [DllImport("kernel32.dll")] static extern UIntPtr VirtualQuery(IntPtr p, IntPtr info, UIntPtr size);

        static string Page(ulong p)
        {
            IntPtr buf = Marshal.AllocHGlobal(48);
            try
            {
                if (VirtualQuery((IntPtr)(long)p, buf, (UIntPtr)48) == UIntPtr.Zero) return "?";
                uint state = (uint)Marshal.ReadInt32(buf, 32), prot = (uint)Marshal.ReadInt32(buf, 36);
                return "state " + state.ToString("x") + " protect " + prot.ToString("x");
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        static bool Readable(ulong p) { string s = Page(p); return s.StartsWith("state 1000") && !s.EndsWith("protect 1"); }
        static byte B(ulong p, int i) { return Marshal.ReadByte((IntPtr)(long)(p + (ulong)i)); }
        static int I32(ulong p) { return Marshal.ReadInt32((IntPtr)(long)p); }
        static ulong U64(ulong p) { return (ulong)Marshal.ReadInt64((IntPtr)(long)p); }

        internal static bool Nothing() { return true; }

        // `patch TYPE METHOD`: a Harmony prefix that does nothing (to test whether patching that method breaks it).
        internal static string Patch(string type, string method)
        {
            var t = AccessTools.TypeByName(type);
            if (t == null) return "no type " + type;
            var m = AccessTools.Method(t, method);
            if (m == null) return "no method " + type + "." + method;
            bool ok = Patcher.Prefix(Glue.Part, m, typeof(Detours).GetMethod(nameof(Nothing), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic));
            return ok ? null : "Core refused the patch on " + type + "." + method;
        }

        internal static void Dump(TextWriter w)
        {
            foreach (var m in Harmony.GetAllPatchedMethods().ToArray())
            {
                try
                {
                    var info = Harmony.GetPatchInfo(m); string name = m.DeclaringType + "." + m.Name + " [" + string.Join(" ", info.Owners) + "]";
                    ulong p = (ulong)(long)m.MethodHandle.GetFunctionPointer();
                    var b = new StringBuilder(); ulong t = 0;
                    if (Readable(p))
                    {
                        for (int i = 0; i < 24; i++) b.Append(B(p, i).ToString("x2")).Append(' ');
                        if (B(p, 0) == 0xE9) t = p + 5 + (ulong)(long)I32(p + 1);
                        else if (B(p, 0) == 0xFF && B(p, 1) == 0x25) { ulong at = p + 6 + (ulong)(long)I32(p + 2); if (Readable(at)) t = U64(at); }
                        else if (B(p, 0) == 0x48 && B(p, 1) == 0xB8) t = U64(p + 2);
                        else if (B(p, 0) == 0x49 && B(p, 1) == 0xBB) t = U64(p + 2);
                    }
                    var tb = new StringBuilder();
                    if (t != 0 && Readable(t)) for (int i = 0; i < 16; i++) tb.Append(B(t, i).ToString("x2")).Append(' ');
                    w.WriteLine(name + "\n   " + p.ToString("x") + " " + Page(p) + " : " + b + "\n   -> " + t.ToString("x") + " " + (t == 0 ? "" : Page(t)) + " : " + tb);
                }
                catch (Exception e) { w.WriteLine(m + ": " + e.Message); }
            }
            w.Flush();
        }
    }
}
