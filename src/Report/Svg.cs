using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Crucible.Report
{
    public sealed class Series { public string Name, Color; public double[] X, Y; public bool Max; /* downsample by max (else by mean) */ public bool Dash; }
    public sealed class VLine { public double X; public string Label, Tip, Color; }

    // Inline SVG line charts. Colors are fixed CSS-variable names so the page can restyle them.
    public static class Svg
    {
        static string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

        public static double Nice(double v)
        {
            if (v <= 0 || double.IsNaN(v)) return 1;
            double p = Math.Pow(10, Math.Floor(Math.Log10(v))), f = v / p;
            double n = f <= 1 ? 1 : f <= 2 ? 2 : f <= 2.5 ? 2.5 : f <= 5 ? 5 : 10;
            return n * p;
        }

        // yMax <= 0 means "auto". Points above yMax are clipped and drawn with a marker.
        public static string Chart(string title, string yUnit, IList<Series> series, IList<VLine> vlines, double yMax, double w = 1100, double h = 240, double? hline = null, string hlineLabel = null)
        {
            double ml = 54, mr = 14, mt = 22, mb = 28;
            var xs = series.SelectMany(s => s.X).Where(x => !double.IsNaN(x)).ToList();
            if (xs.Count == 0) return "";
            double x0 = xs.Min(), x1 = xs.Max(); if (x1 <= x0) x1 = x0 + 1;
            double ymax = yMax;
            if (ymax <= 0)
            {
                var ys = series.SelectMany(s => s.Y).Where(y => !double.IsNaN(y)).ToList();
                ymax = Nice(ys.Count == 0 ? 1 : ys.Max() * 1.05);
            }
            Func<double, double> px = x => ml + (x - x0) / (x1 - x0) * (w - ml - mr);
            Func<double, double> py = y => mt + (1 - Math.Min(y, ymax) / ymax) * (h - mt - mb);
            var b = new StringBuilder();
            b.Append($"<svg class=\"chart\" viewBox=\"0 0 {N(w)} {N(h)}\" role=\"img\" aria-label=\"{Html.Esc(title)}\"><title>{Html.Esc(title)}</title>");
            // grid + y axis
            for (int i = 0; i <= 4; i++)
            {
                double yv = ymax * i / 4, y = py(yv);
                b.Append($"<line x1=\"{N(ml)}\" x2=\"{N(w - mr)}\" y1=\"{N(y)}\" y2=\"{N(y)}\" class=\"grid\"/>");
                b.Append($"<text x=\"{N(ml - 6)}\" y=\"{N(y + 3.5)}\" class=\"ax\" text-anchor=\"end\">{N(yv)}</text>");
            }
            b.Append($"<text x=\"4\" y=\"12\" class=\"ax\">{Html.Esc(title)} ({Html.Esc(yUnit)})</text>");
            // x axis (seconds -> mm:ss)
            double span = x1 - x0, step = Nice(span / 8);
            for (double xv = Math.Ceiling(x0 / step) * step; xv <= x1; xv += step)
            {
                double x = px(xv);
                b.Append($"<line x1=\"{N(x)}\" x2=\"{N(x)}\" y1=\"{N(h - mb)}\" y2=\"{N(h - mb + 4)}\" class=\"grid\"/>");
                b.Append($"<text x=\"{N(x)}\" y=\"{N(h - 10)}\" class=\"ax\" text-anchor=\"middle\">{Html.Clock(xv)}</text>");
            }
            if (hline.HasValue && hline.Value < ymax)
            {
                double y = py(hline.Value);
                b.Append($"<line x1=\"{N(ml)}\" x2=\"{N(w - mr)}\" y1=\"{N(y)}\" y2=\"{N(y)}\" class=\"ref\"/>");
                if (hlineLabel != null) b.Append($"<text x=\"{N(w - mr - 2)}\" y=\"{N(y - 3)}\" class=\"ax\" text-anchor=\"end\">{Html.Esc(hlineLabel)}</text>");
            }
            // vertical lines
            if (vlines != null)
            {
                int k = 0;
                foreach (var vl in vlines)
                {
                    if (double.IsNaN(vl.X) || vl.X < x0 || vl.X > x1) continue;
                    double x = px(vl.X);
                    b.Append($"<line x1=\"{N(x)}\" x2=\"{N(x)}\" y1=\"{N(mt)}\" y2=\"{N(h - mb)}\" class=\"{vl.Color}\"/>");
                    double ly = mt + 9 + (k++ % 3) * 10;
                    b.Append($"<text x=\"{N(x + 2)}\" y=\"{N(ly)}\" class=\"vl {vl.Color}t\"><title>{Html.Esc(vl.Tip ?? vl.Label)}</title>{Html.Esc(vl.Label)}</text>");
                }
            }
            // series
            int si = 0;
            foreach (var s in series)
            {
                var pts = Down(s, 900);
                var path = new StringBuilder();
                var clipped = new StringBuilder();
                bool pen = false;
                double prevX = double.NaN, gap = Math.Max(2.1, 2.2 * (x1 - x0) / 900);    // rows are 1 s apart; a bigger hole (a load) breaks the line
                foreach (var p in pts)
                {
                    if (!double.IsNaN(prevX) && p.Item1 - prevX > gap) pen = false;
                    prevX = p.Item1;
                    if (double.IsNaN(p.Item2)) { pen = false; continue; }
                    path.Append(pen ? "L" : "M").Append(N(px(p.Item1))).Append(',').Append(N(py(p.Item2)));
                    pen = true;
                    if (p.Item2 > ymax) clipped.Append($"<path d=\"M{N(px(p.Item1) - 3)},{N(mt + 6)}l3,-6l3,6z\" class=\"clip\"><title>{N(p.Item2)} {Html.Esc(yUnit)}</title></path>");
                }
                if (path.Length > 0) b.Append($"<path d=\"{path}\" class=\"s s{si % 4}{(s.Dash ? " dash" : "")}\"/>");
                b.Append(clipped);
                si++;
            }
            // legend
            si = 0;
            foreach (var s in series)
            {
                b.Append($"<rect x=\"{N(w - mr - 6 - 120 * (series.Count - si))}\" y=\"4\" width=\"10\" height=\"4\" class=\"l{si % 4}\"/><text x=\"{N(w - mr - 6 - 120 * (series.Count - si) + 14)}\" y=\"10\" class=\"ax\">{Html.Esc(s.Name)}</text>");
                si++;
            }
            b.Append("</svg>");
            return b.ToString();
        }

        static List<Tuple<double, double>> Down(Series s, int maxPts)
        {
            var l = new List<Tuple<double, double>>();
            int n = Math.Min(s.X.Length, s.Y.Length);
            if (n <= maxPts) { for (int i = 0; i < n; i++) l.Add(Tuple.Create(s.X[i], s.Y[i])); return l; }
            double per = (double)n / maxPts;
            for (int b = 0; b < maxPts; b++)
            {
                int a = (int)(b * per), e = Math.Min(n, (int)((b + 1) * per));
                if (e <= a) continue;
                double x = s.X[a + (e - a) / 2], y = double.NaN;
                var vals = new List<double>();
                for (int i = a; i < e; i++) if (!double.IsNaN(s.Y[i])) vals.Add(s.Y[i]);
                if (vals.Count > 0) y = s.Max ? vals.Max() : vals.Average();
                l.Add(Tuple.Create(x, y));
            }
            return l;
        }
    }
}
