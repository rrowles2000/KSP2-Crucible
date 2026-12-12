using System;
using System.Linq;
using System.Runtime.InteropServices;
using HarmonyLib;

namespace Crucible.Core
{
    // Harmony 2.3.6 fault (found 8 Dec 2026): when a patch's code lands more than 2 GB from the method, the method is started with
    // "jmp [rip + 32-bit distance]" to a cell holding the address; when the cell itself is further than 2 GB its distance is cut to 32 bits, so the jump reads a
    // meaningless address: NullReferenceException at the method's first instruction, on every call (dead mouse, SaveLoadManager.Update; probably the old
    // PanelEventHandler / AkGameObj / script-timing ones). Which methods: whichever are patched after the near memory is used up, so it varies by start.
    // Cure: find the real cell (its low 32 bits are still right) and put the address it holds straight after the jump (distance 0).
    // A repair needs exactly one match; otherwise nothing is touched and it is logged.
    //
    // Only methods Crucible itself patched (Harmony owner "crucible") are checked - 5 s after start
    // and 2 s after each patch batch (Patcher calls Soon()). Switch: core.detour_guard. Runs under Proton (kernel32 VirtualQuery).
    public static class DetourGuard
    {
        [DllImport("kernel32.dll")] static extern UIntPtr VirtualQuery(IntPtr p, IntPtr info, UIntPtr size);
        static double due = -1;

        internal static void Init() { due = Clock.Now + 5; }

        // Check again 2 s after the last patch (patches come in batches).
        public static void Soon() { due = Clock.Now + 2; }

        internal static void Tick()
        {
            if (due < 0 || Clock.Now < due) return;
            due = -1;
            if (Cfg.Bool("core.detour_guard", true)) Safe.Run("Core", "detour_guard", Check);
        }

        // committed, readable (and, for code, writable) memory
        static bool Ok(long p, IntPtr buf, bool write)
        {
            if (p < 0x10000 || VirtualQuery((IntPtr)p, buf, (UIntPtr)48) == UIntPtr.Zero) return false;
            int state = Marshal.ReadInt32(buf, 32), prot = Marshal.ReadInt32(buf, 36);
            return state == 0x1000 && (prot & 0x101) == 0 && (!write || prot == 0x40);
        }

        static bool Good(long cell, IntPtr buf)
        {
            if (!Ok(cell, buf, false)) return false;
            return Ok(Marshal.ReadInt64((IntPtr)cell), buf, true);   // the cell must point to RWX (JIT) code
        }

        public static void Check()
        {
            if (IntPtr.Size != 8) return;
            IntPtr buf = Marshal.AllocHGlobal(64); int seen = 0, mended = 0; string bad = "", done = "";
            try
            {
                foreach (var m in Harmony.GetAllPatchedMethods().ToArray())
                {
                    try
                    {
                        var info = Harmony.GetPatchInfo(m);
                        if (info == null || !info.Owners.Contains(Patcher.Id)) continue;   // not ours
                        seen++;
                        IntPtr p = m.MethodHandle.GetFunctionPointer(); long at = p.ToInt64();
                        if (!Ok(at, buf, false) || Marshal.ReadInt16(p) != 0x25FF) continue;         // not this kind of jump
                        int d = Marshal.ReadInt32(p, 2);
                        if (Good(at + 6 + d, buf)) continue;                                          // a good one
                        // Redux 0.2.9 (12 Dec): a cut-down address can land in mapped memory; "mapped" alone passed broken jumps.
                        string name = m.DeclaringType.Name + "." + m.Name;
                        // the cell is a fresh 64 KB block's start; only the low 32 bits of its address are left, so try every upper half
                        long low = (uint)(at + 6 + d), target = 0; int found = 0;
                        for (long hi = 0; hi < 0x8000; hi++)
                        {
                            long cell = hi << 32 | low;
                            if (!Ok(cell, buf, false) || Marshal.ReadInt64(buf, 24) == 0) continue;
                            long t = Marshal.ReadInt64((IntPtr)cell);
                            if ((t & 7) != 0 || !Ok(t, buf, true) || Marshal.ReadInt32((IntPtr)t) != unchecked((int)0xEC8B4855)) continue;     // must be code that starts as Mono's methods do
                            found++; target = t;
                        }
                        if (found != 1 || !Ok(at, buf, true)) { bad += $" {name} ({found} places)"; continue; }
                        Marshal.WriteInt64(p, 6, target);       // past the jump: the method's old code, which no longer runs
                        Marshal.WriteInt32(p, 2, 0);
                        mended++; done += " " + name;
                    }
                    catch (Exception e) { bad += " " + m.Name + " (" + e.Message + ")"; }
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
            if (mended > 0) Log.Info("Core", $"detour guard: {seen} patched methods, mended {mended} broken jumps:{done}");
            if (bad != "") Log.Error("Core", "detour guard: broken jumps that could not be mended:" + bad);
        }
    }
}
