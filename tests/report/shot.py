#!/usr/bin/env python3
"""Screenshot a report.html with GTK WebKit2 (no chromium needed): shot.py report.html out.png [width]"""
import sys, gi
gi.require_version('Gtk', '3.0')
try: gi.require_version('WebKit2', '4.1')
except ValueError: gi.require_version('WebKit2', '4.0')
from gi.repository import Gtk, WebKit2, GLib
src, out = sys.argv[1], sys.argv[2]; w = int(sys.argv[3]) if len(sys.argv) > 3 else 1300
win = Gtk.OffscreenWindow(); win.set_default_size(w, 800)
wv = WebKit2.WebView(); win.add(wv); win.show_all()
def snap(*_):
    def got(view, res):
        surf = view.get_snapshot_finish(res)
        surf.write_to_png(out); Gtk.main_quit()
    wv.get_snapshot(WebKit2.SnapshotRegion.FULL_DOCUMENT, WebKit2.SnapshotOptions.NONE, None, got)
def changed(v, ev):
    if ev == WebKit2.LoadEvent.FINISHED: GLib.timeout_add(500, snap)
wv.connect('load-changed', changed)
wv.load_uri('file://' + __import__('os').path.abspath(src))
GLib.timeout_add(30000, Gtk.main_quit)
Gtk.main()
