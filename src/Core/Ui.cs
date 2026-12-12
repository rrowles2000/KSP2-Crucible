using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Crucible.Core
{
    // Core's one IMGUI window (no assets, survives game UI changes). Parts add tabs with Ui.Tab; Core's own is "Status".
    // core.hotkey (ctrl+alt+c) shows / hides it, core.mark_key (ctrl+alt+m) adds a mark. Position / size saved in ui.*.
    public static class Ui
    {
        sealed class TabInfo { public string Title; public int Order; public Action Draw; public Vector2 Scroll; }
        sealed class Hotkey { public Key Key = Key.None; public bool Ctrl, Alt, Shift; public string Text = ""; }

        static readonly List<TabInfo> tabs = new List<TabInfo>();
        static readonly List<KeyValuePair<string, double>> toasts = new List<KeyValuePair<string, double>>();
        static int current;
        static bool visible;
        static Rect rect;
        static double rectSaveDue = -1;
        static Hotkey show = new Hotkey(), mark = new Hotkey();
        static string markLabel = "";
        static GUIStyle toastStyle;
        static Texture2D bg;
        const int WindowId = 0x435255;

        public static bool Visible => visible;

        // Show the window on a tab (by title, case ignored), or hide it (tab null). For flights / screenshots.
        public static void Show(string tab)
        {
            if (tab == null) { visible = false; return; }
            int i = tabs.FindIndex(t => string.Equals(t.Title, tab, StringComparison.OrdinalIgnoreCase));
            if (i >= 0) current = i;
            visible = true;
        }

        public static void Tab(string title, int order, Action draw)
        {
            tabs.RemoveAll(t => t.Title == title);
            tabs.Add(new TabInfo { Title = title, Order = order, Draw = draw });
            tabs.Sort((a, b) => a.Order != b.Order ? a.Order.CompareTo(b.Order) : string.CompareOrdinal(a.Title, b.Title));
        }

        // Small box top-centre for a few seconds; also logged and noted in events.csv. Any thread.
        public static void Toast(string text, float seconds = 3)
        {
            lock (toasts) { if (toasts.Count < 20) toasts.Add(new KeyValuePair<string, double>(text, Clock.Now + seconds)); }
            Log.Info("Core", "toast: " + text);
            Events.Note("toast", text);
        }

        internal static void Init()
        {
            rect = new Rect((float)Cfg.Num("ui.x", 60), (float)Cfg.Num("ui.y", 60), (float)Cfg.Num("ui.w", 760), (float)Cfg.Num("ui.h", 640));
            ReadKeys();
            Cfg.Changed += ReadKeys;
            Tab("Status", 0, StatusTab);
        }

        static void ReadKeys()
        {
            show = ParseKey(Cfg.Str("core.hotkey", "ctrl+alt+c"));
            mark = ParseKey(Cfg.Str("core.mark_key", "ctrl+alt+m"));
        }

        // "ctrl+alt+c", "shift+f5", "ctrl+1" -> key + modifiers.
        static Hotkey ParseKey(string s)
        {
            var h = new Hotkey { Text = s };
            foreach (string raw in (s ?? "").ToLowerInvariant().Split('+'))
            {
                string p = raw.Trim();
                if (p == "ctrl" || p == "control") h.Ctrl = true;
                else if (p == "alt") h.Alt = true;
                else if (p == "shift") h.Shift = true;
                else if (p.Length == 1 && char.IsDigit(p[0])) h.Key = (Key)Enum.Parse(typeof(Key), "Digit" + p);
                else if (p != "" && Enum.TryParse(p, true, out Key k)) h.Key = k;
                else Log.Warn("Core", "hotkey '" + s + "': unknown key '" + p + "'");
            }
            return h;
        }

        static bool Pressed(Keyboard kb, Hotkey h)
        {
            if (h.Key == Key.None || !kb[h.Key].wasPressedThisFrame) return false;
            return h.Ctrl == kb.ctrlKey.isPressed && h.Alt == kb.altKey.isPressed && h.Shift == kb.shiftKey.isPressed;
        }

        // Host Update: hotkeys, saving the window rect.
        internal static void Tick()
        {
            var kb = Keyboard.current;
            if (kb != null)
            {
                if (Pressed(kb, show)) { visible = !visible; if (!visible) GUIUtility.keyboardControl = 0; }
                if (Pressed(kb, mark)) { Events.Mark(markLabel.Trim()); markLabel = ""; }
            }
            if (rectSaveDue >= 0 && Clock.Now > rectSaveDue)
            {
                rectSaveDue = -1;
                Cfg.Set("ui.x", ((int)rect.x).ToString(CultureInfo.InvariantCulture));
                Cfg.Set("ui.y", ((int)rect.y).ToString(CultureInfo.InvariantCulture));
                Cfg.Set("ui.w", ((int)rect.width).ToString(CultureInfo.InvariantCulture));
                Cfg.Set("ui.h", ((int)rect.height).ToString(CultureInfo.InvariantCulture));
            }
        }

        // Host OnGUI.
        internal static void Gui()
        {
            DrawToasts();
            if (!visible) return;
            var before = rect;
            if (bg == null) { bg = new Texture2D(1, 1); bg.SetPixel(0, 0, new Color(0.08f, 0.09f, 0.11f, 0.94f)); bg.Apply(); }
            GUI.DrawTexture(rect, bg);      // opaque backing: the default window is see-through and unreadable over a bright scene
            rect = GUILayout.Window(WindowId, rect, DrawWindow, "Crucible " + Plugin.Version + "   (" + show.Text + " to hide)",
                GUILayout.MinWidth(420), GUILayout.MinHeight(300));
            rect.x = Mathf.Clamp(rect.x, 0, Mathf.Max(0, Screen.width - 80));
            rect.y = Mathf.Clamp(rect.y, 0, Mathf.Max(0, Screen.height - 40));
            if (rect != before) rectSaveDue = Clock.Now + 2;
        }

        static void DrawWindow(int id)
        {
            try
            {
                if (tabs.Count > 0)
                {
                    var titles = new string[tabs.Count];
                    for (int i = 0; i < tabs.Count; i++) titles[i] = tabs[i].Title;
                    current = Mathf.Clamp(GUILayout.Toolbar(current, titles), 0, tabs.Count - 1);
                    var t = tabs[current];
                    t.Scroll = GUILayout.BeginScrollView(t.Scroll, false, false);
                    bool wrap = GUI.skin.label.wordWrap; GUI.skin.label.wordWrap = true;     // long lines wrap instead of scrolling sideways
                    GUILayout.BeginVertical(GUILayout.Width(Mathf.Max(200, rect.width - 40)));
                    try { Safe.Run(Parts.PartOf(t.Draw), "tab " + t.Title, t.Draw); }
                    finally { GUILayout.EndVertical(); GUI.skin.label.wordWrap = wrap; }
                    GUILayout.EndScrollView();
                }
            }
            catch (Exception e) { Safe.Fault("Core", "ui.window", e); }
            GUI.DragWindow(new Rect(0, 0, 10000, 22));
        }

        static void DrawToasts()
        {
            if (!Cfg.Bool("core.toasts", true)) return;
            double now = Clock.Now;
            lock (toasts)
            {
                toasts.RemoveAll(t => t.Value < now);
                if (toasts.Count == 0) return;
                if (toastStyle == null)
                    toastStyle = new GUIStyle(GUI.skin.box) { fontSize = 14, alignment = TextAnchor.MiddleCenter, wordWrap = true };
                float y = 40;
                foreach (var t in toasts)
                {
                    float w = Mathf.Min(700, Screen.width - 40);
                    float h = toastStyle.CalcHeight(new GUIContent(t.Key), w) + 8;
                    GUI.Box(new Rect((Screen.width - w) / 2, y, w, h), t.Key, toastStyle);
                    y += h + 4;
                }
            }
        }

        static void StatusTab()
        {
            var v = Session.Versions;
            GUILayout.Label($"Session {Session.Id}   build {Session.BuildId}");
            GUILayout.Label($"Redux {v.ReduxVersion} ({v.Channel})   Unity {v.Unity}   Crucible {v.CrucibleVersion}   {v.Mods.Count} mods");
            GUILayout.Label($"State {(Events.GameState == "" ? "-" : Events.GameState)}{(Events.Loading ? " (loading)" : "")}   loads {Events.LoadNumber}");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Open log folder", GUILayout.Width(140))) Application.OpenURL("file:///" + Session.Dir.Replace('\\', '/'));
            GUILayout.Label("Mark label:", GUILayout.Width(80));
            markLabel = GUILayout.TextField(markLabel, 40, GUILayout.Width(160));
            if (GUILayout.Button("Mark (" + mark.Text + ")", GUILayout.Width(150))) { Events.Mark(markLabel.Trim()); markLabel = ""; }
            GUILayout.EndHorizontal();

            GUILayout.Space(6);
            GUILayout.Label("Recorders");
            if (Recorders.All.Count == 0) GUILayout.Label("  (none in this build)");
            foreach (var r in Recorders.All)
            {
                bool on = r.On;
                bool now = GUILayout.Toggle(on, $" {r.Name} - {r.What} [{r.Cost}]");
                if (now != on) Recorders.Set(r.Name, now);
            }

            GUILayout.Space(6);
            int nOk = Bindings.Count(Bindings.State.OK), nMoved = Bindings.Count(Bindings.State.MOVED), nMissing = Bindings.Count(Bindings.State.MISSING);
            var old = GUI.color;
            GUI.color = nMissing > 0 ? new Color(1f, 0.35f, 0.3f) : nMoved > 0 ? new Color(1f, 0.75f, 0.2f) : new Color(0.4f, 0.9f, 0.4f);
            GUILayout.Label($"Hook check: {nOk} OK, {nMoved} moved, {nMissing} missing" + (nMissing > 0 ? "  - some features are off" : nMoved > 0 ? "  - found under another name" : "  - all hooks found"));
            foreach (string line in Bindings.Report())
            {
                if (line.StartsWith("OK")) break;
                GUI.color = line.StartsWith("MISSING") ? new Color(1f, 0.35f, 0.3f) : new Color(1f, 0.75f, 0.2f);
                GUILayout.Label("  " + line);
            }
            GUI.color = old;

            GUILayout.Space(6);
            GUILayout.Label("Parts");
            var caught = Safe.Counts(); var logged = Log.ErrorCounts();
            caught.TryGetValue("Core", out int cc); logged.TryGetValue("Core", out int cl);
            GUILayout.Label($"  Core: on, errors caught {cc}, logged {cl}");
            foreach (var p in Parts.All)
            {
                caught.TryGetValue(p.Name, out int c); logged.TryGetValue(p.Name, out int l);
                GUILayout.Label($"  {p.Name}: {(p.On ? "on" : "OFF (" + p.OffReason + ")")}, errors caught {c}, logged {l}");
            }
        }
    }
}
