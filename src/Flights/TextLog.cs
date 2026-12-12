using System;
using System.Collections.Generic;
using System.Globalization;
using Crucible.Core;
using TMPro;
using UnityEngine;

namespace Crucible.Flights
{
    // `texts SECONDS`: every on-screen text, when it changes (looked at 20 times a second) -> flight-texts.csv in the session.
    // Holds only instance ids and strings, never the text objects between looks.
    internal sealed class TextLog
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        readonly CsvLog csv = Session.Csv("flight-texts.csv", "real_s,alt,speed,id,path,text");
        readonly Dictionary<int, string> shown = new Dictionary<int, string>();
        float nextText, nextFind; TMP_Text[] all = new TMP_Text[0]; readonly float t0 = Time.realtimeSinceStartup;

        internal void Tick(float now)
        {
            if (now < nextText) return;
            nextText = now + 0.05f;
            if (now >= nextFind) { nextFind = now + 2; all = UnityEngine.Object.FindObjectsByType<TMP_Text>(FindObjectsSortMode.None); }
            double alt = double.NaN, spd = double.NaN;
            bool haveAt = false;
            foreach (var t in all)
            {
                if (t == null || !t.isActiveAndEnabled) continue;
                int id = t.GetEntityId().ToInt(); string s = t.text ?? "";
                if (shown.TryGetValue(id, out var old) && old == s) continue;
                shown[id] = s;
                if (!haveAt) { haveAt = true; var v = G.Vessel; if (v != null) { try { alt = v.AltitudeFromSeaLevel; spd = v.SrfSpeedMagnitude; } catch { } } }
                string path = t.name; var p = t.transform.parent;
                for (int i = 0; i < 4 && p != null; i++, p = p.parent) path = p.name + "/" + path;
                csv.Row(now - t0, alt, spd, id, path, s);
            }
        }

        internal void Close() { shown.Clear(); all = new TMP_Text[0]; }
    }
}
