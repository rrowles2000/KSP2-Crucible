using System;
using System.Collections.Generic;
using System.Globalization;
using KSP.Game;
using KSP.Sim.impl;
using UnityEngine;

namespace Crucible.Flights
{
    // Read-only look at the game for flights: scene state, the flown craft, and the values `until` / `expect` can test.
    // Every read is guarded: a value that cannot be read is NaN (the flight then times out or fails, it never throws).
    internal static class G
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        internal static GameInstance Game => GameManager.Instance == null ? null : GameManager.Instance.Game;
        internal static GameState State { get { try { return Game.GlobalGameState.GetGameState().GameState; } catch { return GameState.Invalid; } } }
        internal static VesselComponent Vessel { get { try { return Game.ViewController.TryGetActiveSimVessel(out var v) ? v : null; } catch { return null; } } }
        internal static double UT { get { try { return Game.UniverseModel.UniverseTime; } catch { return double.NaN; } } }

        // frame statistics, kept by FlightRunner.Tick (every frame a flight runs)
        internal static double Fps, FrameMs;
        static float lastT; static int frames; static float acc;
        internal static void Frame()
        {
            float now = Time.realtimeSinceStartup;
            if (lastT > 0) { acc += now - lastT; frames++; FrameMs = (now - lastT) * 1000.0; }
            lastT = now;
            if (acc >= 1f) { Fps = frames / acc; frames = 0; acc = 0; }
        }

        struct Col { public string name; public Func<VesselComponent, double> get; }
        static readonly List<Col> cols = new List<Col>();
        static readonly Dictionary<string, KSP.Sim.ResourceSystem.ResourceDefinitionID> ids = new Dictionary<string, KSP.Sim.ResourceSystem.ResourceDefinitionID>();
        static readonly string[] Fuels = { "Methane", "Oxidizer", "SolidFuel", "MonoPropellant", "Hydrogen", "XenonGas", "ElectricCharge" };
        static void C(string name, Func<VesselComponent, double> get) { cols.Add(new Col { name = name, get = get }); }

        static G()
        {
            C("alt", v => v.AltitudeFromSeaLevel); C("agl", v => v.AltitudeFromTerrain); C("speed", v => v.SrfSpeedMagnitude); C("vspeed", v => v.VerticalSrfSpeed);
            C("ospeed", v => v.OrbitalSpeed); C("mach", v => v.MachNumber); C("q", v => v.DynamicPressure_kPa);
            C("pitch", v => v.Pitch_HorizonRelative); C("heading", v => v.Heading); C("roll", v => v.Roll_HorizonRelative);
            C("turn", v => v.AngularVelocity.relativeAngularVelocity.magnitude * 57.29578);
            C("throttle", v => v.flightCtrlState.mainThrottle); C("stages", v => v.SimulationObject.Staging.StageCount); C("mass", v => v.totalMass);
            C("parts", v => v.SimulationObject.PartOwner.PartCount);
            C("ap", v => v.Orbit.ApoapsisArl); C("pe", v => v.Orbit.PeriapsisArl); C("inc", v => v.Orbit.inclination); C("ecc", v => v.Orbit.eccentricity);
            C("dv", v => v.VesselDeltaV.TotalDeltaVActual); C("dvvac", v => v.VesselDeltaV.TotalDeltaVVac); C("situation", v => (double)(int)v.Situation);
            foreach (var f in Fuels) { string n = f; C(n, v => Fuel(v, n)); }
        }

        static double Fuel(VesselComponent v, string name)
        {
            if (!ids.TryGetValue(name, out var id)) ids[name] = id = Game.ResourceDefinitionDatabase.GetResourceIDFromName(name);
            return v.SimulationObject.PartOwner.ContainerGroup.GetResourceStoredUnits(id);
        }

        internal static string Names
        {
            get { var l = new List<string> { "fps", "frame_ms", "mono_mb", "ut", "warp", "crafts", "load" }; foreach (var c in cols) l.Add(c.name); return string.Join(" ", l); }
        }

        /// <summary>Value of a variable for until / expect. NaN when it cannot be read now. Throws for an unknown name.</summary>
        internal static double Value(string name)
        {
            switch (name)
            {
                case "fps": return Fps;
                case "frame_ms": return FrameMs;
                case "mono_mb": return UnityEngine.Profiling.Profiler.GetMonoUsedSizeLong() / 1048576.0;
                case "ut": return UT;
                case "load": return Crucible.Core.Events.LoadNumber;
                case "warp": try { return Game.ViewController.TimeWarp.CurrentRateIndex; } catch { return double.NaN; }
                case "crafts": try { return Game.UniverseModel.GetAllVessels().Count; } catch { return double.NaN; }
            }
            foreach (var c in cols)
                if (c.name == name)
                {
                    try { var v = Vessel; return v == null ? double.NaN : c.get(v); } catch { return double.NaN; }
                }
            throw new Exception("no variable called " + name + " (known: " + Names + ")");
        }
    }
}
