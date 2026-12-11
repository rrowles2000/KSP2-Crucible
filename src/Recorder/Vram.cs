using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace Crucible.Recorder
{
    // GPU memory in use, from DXGI (IDXGIAdapter3::QueryVideoMemoryInfo), the way Kaizen.Sensors and INCO's VramLog get it.
    // Unity texture -> ID3D11Device -> IDXGIDevice -> IDXGIAdapter -> IDXGIAdapter3; fallback: a new DXGI factory, adapter 0.
    // Needs Direct3D 11 (the game under Proton). Anything else: Read returns false and the column stays empty.
    internal static class Vram
    {
        [StructLayout(LayoutKind.Sequential)]
        struct VideoMemoryInfo { public ulong Budget, CurrentUsage, AvailableForReservation, CurrentReservation; }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int QueryInterfaceFn(IntPtr self, ref Guid iid, out IntPtr obj);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate uint ReleaseFn(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void GetDeviceFn(IntPtr self, out IntPtr device);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetAdapterFn(IntPtr self, out IntPtr adapter);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int QueryVideoMemoryInfoFn(IntPtr self, uint node, int group, out VideoMemoryInfo info);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int EnumAdaptersFn(IntPtr self, uint index, out IntPtr adapter);

        [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(ref Guid iid, out IntPtr factory);

        static Guid IID_IDXGIDevice = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
        static Guid IID_IDXGIAdapter3 = new Guid("645967a4-1392-4310-a798-8053ce3e93fd");
        static Guid IID_IDXGIFactory1 = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");

        static IntPtr adapter3;            // one reference, kept for the session (a COM pointer, not a game object)
        static QueryVideoMemoryInfoFn query;
        static bool tried, warned;

        static T Fn<T>(IntPtr com, int slot) where T : Delegate =>
            (T)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(com), slot * IntPtr.Size), typeof(T));
        static void Release(IntPtr com) { if (com != IntPtr.Zero) Fn<ReleaseFn>(com, 2)(com); }

        // usedMb: GPU memory the process uses now; budgetMb: what DXGI lets it use.
        internal static bool Read(out double usedMb, out double budgetMb)
        {
            usedMb = budgetMb = double.NaN;
            if (!tried) { tried = true; Open(); }
            if (query == null) return false;
            if (query(adapter3, 0, 0, out var info) != 0)
            {
                if (!warned) { warned = true; Crucible.Core.Log.Warn("Recorder", "QueryVideoMemoryInfo failed - vram_mb stays empty"); }
                return false;
            }
            usedMb = info.CurrentUsage / 1048576.0;
            budgetMb = info.Budget / 1048576.0;
            return true;
        }

        static void Open()
        {
            string how = null;
            try
            {
                if (SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Direct3D11)
                { Crucible.Core.Log.Info("Recorder", "vram: needs Direct3D 11 (game runs " + SystemInfo.graphicsDeviceType + ") - vram_mb stays empty"); return; }
                if (FromGameDevice()) how = "the game's own adapter";
            }
            catch (Exception e) { Crucible.Core.Log.Warn("Recorder", "vram via the game's device failed: " + e.Message); }
            if (how == null)
            {
                try { if (FromNewFactory()) how = "a new DXGI factory (adapter 0)"; }
                catch (Exception e) { Crucible.Core.Log.Warn("Recorder", "vram via a new DXGI factory failed: " + e.Message); }
            }
            if (how == null) { Crucible.Core.Log.Info("Recorder", "vram: no DXGI path worked - vram_mb stays empty"); return; }
            query = Fn<QueryVideoMemoryInfoFn>(adapter3, 14);
            Crucible.Core.Log.Info("Recorder", "vram from " + how);
        }

        static bool FromGameDevice()
        {
            IntPtr tex = Texture2D.whiteTexture.GetNativeTexturePtr();   // an ID3D11DeviceChild
            if (tex == IntPtr.Zero) return false;
            IntPtr device = IntPtr.Zero, dxgi = IntPtr.Zero, adapter = IntPtr.Zero;
            try
            {
                Fn<GetDeviceFn>(tex, 3)(tex, out device);
                if (device == IntPtr.Zero) return false;
                if (Fn<QueryInterfaceFn>(device, 0)(device, ref IID_IDXGIDevice, out dxgi) != 0) return false;
                if (Fn<GetAdapterFn>(dxgi, 7)(dxgi, out adapter) != 0) return false;
                return Fn<QueryInterfaceFn>(adapter, 0)(adapter, ref IID_IDXGIAdapter3, out adapter3) == 0 && adapter3 != IntPtr.Zero;
            }
            finally { Release(adapter); Release(dxgi); Release(device); }
        }

        static bool FromNewFactory()
        {
            if (CreateDXGIFactory1(ref IID_IDXGIFactory1, out IntPtr factory) != 0 || factory == IntPtr.Zero) return false;
            IntPtr adapter = IntPtr.Zero;
            try
            {
                if (Fn<EnumAdaptersFn>(factory, 12)(factory, 0, out adapter) != 0) return false;
                return Fn<QueryInterfaceFn>(adapter, 0)(adapter, ref IID_IDXGIAdapter3, out adapter3) == 0 && adapter3 != IntPtr.Zero;
            }
            finally { Release(adapter); Release(factory); }
        }
    }
}
