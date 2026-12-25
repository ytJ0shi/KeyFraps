using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace KeyFraps.Ui
{
    // Farben pro Geraet (wie die uebrigen Verlaeufe der Oberflaeche): Tastatur = Accent, Controller = Warm, Tablet = Ok.
    internal static class StatColors
    {
        public static (Color a, Color b) For(int dev) => dev switch
        {
            1 => Theme.Gradient(Theme.GradientKind.Warm),
            2 => Theme.Gradient(Theme.GradientKind.Ok),
            _ => Theme.Gradient(Theme.GradientKind.Accent),
        };

        public static readonly string[] Names = { "Tastatur & Maus", "Controller", "Tablet" };

        // Kurzform: 1 234 -> "1,2k"
        public static string Short(float v)
        {
            if (v >= 1_000_000f) return (v / 1_000_000f).ToString("0.#", CultureInfo.CurrentCulture) + " Mio";
            if (v >= 1000f) return (v / 1000f).ToString("0.#", CultureInfo.CurrentCulture) + "k";
            return ((long)Math.Round(v)).ToString(CultureInfo.CurrentCulture);
        }
    }

    // Gemeinsame Basis fuer Verlaufsdiagramme: Werte-Reihe mit weicher Ueberblendung, Raster, Achsenbeschriftung, Hover-Wert.
    internal abstract class SeriesChart : UiControl
    {
        private const float PadL = 40f, PadR = 6f, PadT = 10f, PadB = 24f;
        private readonly Tween _t;
        private float[] _from = Array.Empty<float>(), _to = Array.Empty<float>(), _disp = Array.Empty<float>();
        private bool _init;
        private int _hot = -1;

        public int Device { get; set; } = -1;               // -1 = Accent, sonst Geraetefarbe
        public string LeftLabel { get; set; } = "";
        public string RightLabel { get; set; } = "";
        public string EmptyText { get; set; } = "Noch keine Daten.";
        public float ChartHeight { get; set; } = 150f;
        public Func<int, string> HoverText { get; set; }     // Index -> Text im Kopf des Diagramms

        protected SeriesChart() { _t = NewTween(1f); }

        public override float LogicalHeight(float w) => ChartHeight;

        protected (Color a, Color b) Colors => StatColors.For(Math.Max(0, Device));

        // Neue Werte; gleiche Laenge laeuft als Animation, sonst springt das Bild. Unveraenderte Werte kosten nichts.
        public void Set(float[] v)
        {
            if (_init && v.Length == _to.Length && v.AsSpan().SequenceEqual(_to)) return;
            bool animate = _init && v.Length == _to.Length && !Theme.ReducedMotion;
            if (animate)
            {
                float[] cur = Current();
                if (_from.Length != cur.Length) _from = new float[cur.Length];
                Array.Copy(cur, _from, cur.Length);
            }
            else
            {
                _from = (float[])v.Clone();
                _disp = new float[v.Length];
            }
            if (_to.Length != v.Length) _to = new float[v.Length];
            Array.Copy(v, _to, v.Length);
            _init = true;
            if (animate)
            {
                _t.Set(0f);
                _t.Go(1f, Motion.Move, Ease.Smooth);
                Kick();
            }
            else
            {
                _t.Set(1f);
                Invalidate();
            }
        }

        private float[] Current()
        {
            if (!_t.Running && _t.Value >= 1f) return _to;
            float t = _t.Value;
            for (int i = 0; i < _to.Length; i++) _disp[i] = _from[i] + (_to[i] - _from[i]) * t;
            return _disp;
        }

        // 1/2/5-Schritte, mindestens 4
        private static float NiceMax(float m)
        {
            if (m <= 4f) return 4f;
            float p = MathF.Pow(10f, MathF.Floor(MathF.Log10(m)));
            foreach (float s in new[] { 1f, 2f, 5f, 10f })
            {
                if (s * p >= m) return s * p;
            }
            return 10f * p;
        }

        protected abstract void DrawSeries(Graphics g, RectangleF plot, float[] v, float max, int hot);

        protected override void Draw(Graphics g, float w, float h)
        {
            var plot = new RectangleF(PadL, PadT, Math.Max(10f, w - PadL - PadR), Math.Max(10f, h - PadT - PadB));
            float target = 0f;
            foreach (float x in _to) target = Math.Max(target, x);
            float max = NiceMax(target);

            // Raster: 0, 1/2, max
            for (int i = 0; i <= 2; i++)
            {
                float y = plot.Bottom - plot.Height * i / 2f;
                g.FillRectangle(Theme.Brush(i == 0 ? Theme.Off : Theme.Divider), plot.X, y - 0.5f, plot.Width, 1f);
                Theme.Text_(g, StatColors.Short(max * i / 2f), Theme.Mono(11f), Theme.TextFaint, new RectangleF(0, y - 9, PadL - 8, 18), Theme.Right);
            }
            Theme.Text_(g, LeftLabel, Theme.Ui(12f), Theme.TextDim, new RectangleF(plot.X, h - PadB + 4, w / 2, 18), Theme.Left);
            Theme.Text_(g, RightLabel, Theme.Ui(12f), Theme.TextDim, new RectangleF(w / 2, h - PadB + 4, w / 2 - PadR, 18), Theme.Right);

            if (_to.Length == 0 || target <= 0f)
            {
                Theme.Text_(g, EmptyText, Theme.Ui(13f), Theme.TextDim, plot, Theme.Center);
                return;
            }

            float[] v = Current();
            int hot = _hot >= 0 && _hot < v.Length ? _hot : -1;
            DrawSeries(g, plot, v, max, hot);

            if (hot >= 0 && HoverText != null)
            {
                string s = HoverText(hot);
                Theme.Text_(g, s, Theme.Ui(12f, FontStyle.Bold), Theme.Text, new RectangleF(plot.X, 0, plot.Width, PadT + 8), Theme.Right);
            }
        }

        // Index unter der Maus (Basisklasse kennt nur die Breite)
        protected abstract int HitIndex(float x, RectangleF plot, int n);

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            float w = Width / K, h = Height / K;
            var plot = new RectangleF(PadL, PadT, Math.Max(10f, w - PadL - PadR), Math.Max(10f, h - PadT - PadB));
            PointF p = L(e.Location);
            int idx = _to.Length > 0 && p.X >= plot.X - 4 && p.X <= plot.Right + 4 ? HitIndex(p.X, plot, _to.Length) : -1;
            if (idx != _hot) { _hot = idx; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hot != -1) { _hot = -1; Invalidate(); }
        }
    }

    // Flaechendiagramm (Linie + Verlauf), z. B. Aktivitaet der letzten Minuten/Sekunden.
    internal sealed class AreaChart : SeriesChart
    {
        private PointF[] _pts = Array.Empty<PointF>();

        protected override int HitIndex(float x, RectangleF plot, int n)
            => n <= 1 ? 0 : Math.Clamp((int)Math.Round((x - plot.X) / plot.Width * (n - 1)), 0, n - 1);

        protected override void DrawSeries(Graphics g, RectangleF plot, float[] v, float max, int hot)
        {
            int n = v.Length;
            if (n < 2) return;
            if (_pts.Length != n) _pts = new PointF[n];
            for (int i = 0; i < n; i++)
            {
                _pts[i] = new PointF(plot.X + plot.Width * i / (n - 1), plot.Bottom - plot.Height * Math.Min(1f, v[i] / max));
            }
            (Color ca, Color cb) = Colors;

            using (var path = new GraphicsPath())
            {
                path.AddCurve(_pts, 0.25f);
                // Kurve kann unter die Grundlinie schwingen -> auf das Diagramm begrenzen
                var clip = new RectangleF(plot.X, plot.Y - 2, plot.Width, plot.Height + 2);
                GraphicsState st = g.Save();
                g.SetClip(clip, CombineMode.Intersect);
                path.AddLine(_pts[n - 1].X, _pts[n - 1].Y, plot.Right, plot.Bottom);
                path.AddLine(plot.Right, plot.Bottom, plot.X, plot.Bottom);
                path.CloseFigure();
                using (var fill = new LinearGradientBrush(new RectangleF(plot.X, plot.Y, plot.Width, plot.Height + 1), Theme.WithAlpha(ca, 110), Theme.WithAlpha(ca, 0), LinearGradientMode.Vertical))
                {
                    g.FillPath(fill, path);
                }
                using (var line = new LinearGradientBrush(new RectangleF(plot.X, 0, plot.Width, 1), ca, cb, LinearGradientMode.Horizontal))
                using (var pen = new Pen(line, 2.5f) { LineJoin = LineJoin.Round })
                {
                    g.DrawCurve(pen, _pts, 0.25f);
                }
                g.Restore(st);
            }

            // Endpunkt bzw. Hover-Punkt
            int di = hot >= 0 ? hot : n - 1;
            if (hot >= 0) g.FillRectangle(Theme.Brush(Theme.WithAlpha(Theme.Text, 40)), _pts[di].X - 0.5f, plot.Y, 1f, plot.Height);
            Theme.FillRound(g, new RectangleF(_pts[di].X - 5.5f, _pts[di].Y - 5.5f, 11, 11), 5.5f, Theme.WithAlpha(cb, 70));
            Theme.FillRound(g, new RectangleF(_pts[di].X - 3.5f, _pts[di].Y - 3.5f, 7, 7), 3.5f, Theme.Text);
        }
    }

    // Saeulendiagramm, z. B. Eingaben pro Tag.
    internal sealed class ColumnChart : SeriesChart
    {
        protected override int HitIndex(float x, RectangleF plot, int n)
            => Math.Clamp((int)((x - plot.X) / plot.Width * n), 0, n - 1);

        protected override void DrawSeries(Graphics g, RectangleF plot, float[] v, float max, int hot)
        {
            int n = v.Length;
            float slot = plot.Width / n, bw = Math.Max(2f, slot - Math.Min(6f, slot * 0.3f));
            (Color ca, Color cb) = Colors;
            for (int i = 0; i < n; i++)
            {
                float bh = plot.Height * Math.Min(1f, v[i] / max);
                float x = plot.X + i * slot + (slot - bw) / 2f;
                if (bh < 1.5f)
                {
                    Theme.FillRound(g, new RectangleF(x, plot.Bottom - 2.5f, bw, 2.5f), 1f, Theme.Off);
                    continue;
                }
                var r = new RectangleF(x, plot.Bottom - bh, bw, bh);
                Color c = Theme.Lerp(ca, cb, n <= 1 ? 1f : i / (float)(n - 1));
                if (hot >= 0 && i != hot) c = Theme.WithAlpha(c, 110);
                float rad = Math.Min(4f, bw / 2f);
                using var p = Theme.Round(r, rad);
                g.FillPath(Theme.Brush(c), p);
            }
        }
    }

    // Anteil der Geraete an den Eingaben: gestapelter Balken plus Legende mit Zahl und Prozent.
    internal sealed class ShareBar : UiControl
    {
        private readonly Tween[] _v = new Tween[3];
        private readonly long[] _target = new long[3];
        private bool _init;

        public ShareBar() { for (int i = 0; i < 3; i++) { _v[i] = NewTween(0f); _v[i].Log = true; } }

        public override float LogicalHeight(float w) => 16f + 3 * 26f;

        public void Set(long[] counts)
        {
            if (_init && counts.AsSpan(0, 3).SequenceEqual(_target)) return;
            for (int i = 0; i < 3; i++)
            {
                _target[i] = counts[i];
                if (_init) _v[i].Go(counts[i], Motion.Move, Ease.Smooth);
                else _v[i].Set(counts[i]);
            }
            if (_init) Kick(); else Invalidate();
            _init = true;
        }

        protected override void Draw(Graphics g, float w, float h)
        {
            float sum = 0;
            for (int i = 0; i < 3; i++) sum += _v[i].Value;
            long tsum = _target[0] + _target[1] + _target[2];

            var bar = new RectangleF(0, 0, w, 12);
            using (var clip = Theme.Round(bar, 6f))
            {
                GraphicsState st = g.Save();
                g.SetClip(clip, CombineMode.Intersect);
                g.FillRectangle(Theme.Brush(Theme.Track), bar);
                if (sum > 0.5f)
                {
                    float x = 0;
                    for (int i = 0; i < 3; i++)
                    {
                        float sw = w * _v[i].Value / sum;
                        if (sw < 0.5f) continue;
                        (Color a, Color b) = StatColors.For(i);
                        using var br = new LinearGradientBrush(new RectangleF(x - 1, 0, sw + 2, 12), a, b, LinearGradientMode.Horizontal);
                        g.FillRectangle(br, x, 0, Math.Min(sw, w - x), 12);
                        x += sw;
                    }
                }
                g.Restore(st);
            }

            for (int i = 0; i < 3; i++)
            {
                float y = 16 + i * 26;
                (Color a, _) = StatColors.For(i);
                Theme.FillRound(g, new RectangleF(0, y + 9, 8, 8), 4f, a);
                Theme.Text_(g, StatColors.Names[i], Theme.Ui(13f), Theme.TextSecondary, new RectangleF(16, y, w - 120, 26), Theme.Left);
                string pct = tsum > 0 ? Math.Round(100.0 * _target[i] / tsum).ToString("0", CultureInfo.CurrentCulture) + " %" : "–";
                Theme.Text_(g, ((long)Math.Round(_v[i].Value)).ToString("N0", CultureInfo.CurrentCulture), Theme.Mono(13f, FontStyle.Bold), Theme.Text, new RectangleF(w - 150, y, 90, 26), Theme.Right);
                Theme.Text_(g, pct, Theme.Mono(12f), Theme.TextDim, new RectangleF(w - 56, y, 56, 26), Theme.Right);
            }
        }
    }

    // Kennzahlen-Kacheln in zwei Spalten.
    internal sealed class StatTiles : UiControl
    {
        private const float TileH = 64f, Gap = 8f;
        private (string label, string value)[] _items = Array.Empty<(string, string)>();

        public int Columns { get; set; } = 2;

        public override float LogicalHeight(float w)
        {
            int rows = (_items.Length + Columns - 1) / Columns;
            return Math.Max(1, rows) * TileH + Math.Max(0, rows - 1) * Gap;
        }

        // True, wenn sich etwas geaendert hat (dann wird neu gezeichnet).
        public bool Set(params (string label, string value)[] items)
        {
            if (items.Length == _items.Length && items.AsSpan().SequenceEqual(_items)) return false;
            bool relayout = items.Length != _items.Length;
            _items = items;
            Invalidate();
            return relayout;
        }

        protected override void Draw(Graphics g, float w, float h)
        {
            float tw = (w - Gap * (Columns - 1)) / Columns;
            for (int i = 0; i < _items.Length; i++)
            {
                var r = new RectangleF((i % Columns) * (tw + Gap), (i / Columns) * (TileH + Gap), tw, TileH);
                Theme.FillRound(g, r, 16f, Theme.Field);
                Theme.Text_(g, _items[i].label, Theme.Ui(12f), Theme.TextDim, new RectangleF(r.X + 14, r.Y + 8, r.Width - 28, 20), Theme.Left);
                Theme.Text_(g, _items[i].value, Theme.Mono(15f, FontStyle.Bold), Theme.Text, new RectangleF(r.X + 14, r.Y + 28, r.Width - 28, 28), Theme.Left);
            }
        }
    }

    // Saeulen fuer feste Kategorien (Stunden 0-23, Wochentage): Zaehlwerte laufen per Log-Tween, Hover zeigt den Wert,
    // Klick waehlt eine Saeule (Auswahl wird vom Besitzer gesetzt, Klick meldet nur den Index).
    internal sealed class BucketChart : UiControl
    {
        private const float PadT = 20f, PadB = 22f;
        private readonly Tween[] _v;
        private readonly long[] _target;
        private bool _init;
        private int _hot = -1, _sel = -1;

        public string[] Labels { get; set; } = Array.Empty<string>();
        public int LabelStride { get; set; } = 1;
        public int Device { get; set; } = -1;                 // -1 = Accent, sonst Geraetefarbe
        public float ChartHeight { get; set; } = 140f;
        public string EmptyText { get; set; } = "Noch keine Daten.";
        public Func<int, string> HoverText { get; set; }      // Index -> Text im Kopf des Diagramms
        public event Action<int> Picked;

        public BucketChart(int count)
        {
            _v = new Tween[count];
            _target = new long[count];
            for (int i = 0; i < count; i++) { _v[i] = NewTween(0f); _v[i].Log = true; }
            Cursor = Cursors.Hand;
        }

        public override float LogicalHeight(float w) => ChartHeight;

        // Hervorgehobene Saeule (-1 = keine).
        public int Selected
        {
            get => _sel;
            set { if (_sel != value) { _sel = value; Invalidate(); } }
        }

        public void Set(long[] vals)
        {
            if (_init && vals.AsSpan(0, _target.Length).SequenceEqual(_target)) return;
            for (int i = 0; i < _target.Length; i++)
            {
                _target[i] = vals[i];
                if (_init) _v[i].Go(vals[i], Motion.Move, Ease.Smooth);
                else _v[i].Set(vals[i]);
            }
            if (_init) Kick(); else Invalidate();
            _init = true;
        }

        private RectangleF Plot(float w, float h) => new(0, PadT, Math.Max(10f, w), Math.Max(10f, h - PadT - PadB));

        protected override void Draw(Graphics g, float w, float h)
        {
            RectangleF plot = Plot(w, h);
            int n = _target.Length;
            g.FillRectangle(Theme.Brush(Theme.Off), plot.X, plot.Bottom - 0.5f, plot.Width, 1f);
            for (int i = 0; i < n && i < Labels.Length; i++)
            {
                if (i % Math.Max(1, LabelStride) != 0) continue;
                float sx = plot.Width / n;
                Theme.Text_(g, Labels[i], Theme.Mono(11f), i == (_hot >= 0 ? _hot : _sel) ? Theme.Text : Theme.TextDim,
                    new RectangleF(plot.X + i * sx - 10f, h - PadB + 4, sx + 20f, 18), Theme.Center);
            }

            long tmax = 0;
            foreach (long x in _target) tmax = Math.Max(tmax, x);
            if (tmax <= 0)
            {
                Theme.Text_(g, EmptyText, Theme.Ui(13f), Theme.TextDim, plot, Theme.Center);
                return;
            }

            float max = 1f;
            for (int i = 0; i < n; i++) max = Math.Max(max, _v[i].Value);
            float slot = plot.Width / n, bw = Math.Max(3f, slot - Math.Min(6f, slot * 0.3f));
            (Color ca, Color cb) = StatColors.For(Math.Max(0, Device));
            int hi = _hot >= 0 ? _hot : _sel;
            for (int i = 0; i < n; i++)
            {
                float bh = plot.Height * Math.Min(1f, _v[i].Value / max);
                float x = plot.X + i * slot + (slot - bw) / 2f;
                if (bh < 1.5f)
                {
                    Theme.FillRound(g, new RectangleF(x, plot.Bottom - 2.5f, bw, 2.5f), 1f, Theme.Off);
                    continue;
                }
                Color c = Theme.Lerp(ca, cb, n <= 1 ? 1f : i / (float)(n - 1));
                if (hi >= 0 && i != hi) c = Theme.WithAlpha(c, 110);
                using var p = Theme.Round(new RectangleF(x, plot.Bottom - bh, bw, bh), Math.Min(4f, bw / 2f));
                g.FillPath(Theme.Brush(c), p);
            }

            if (_hot >= 0 && HoverText != null)
            {
                Theme.Text_(g, HoverText(_hot), Theme.Ui(12f, FontStyle.Bold), Theme.Text, new RectangleF(0, 0, plot.Width, PadT), Theme.Right);
            }
        }

        private int Hit(Point p)
        {
            RectangleF plot = Plot(Width / K, Height / K);
            PointF q = L(p);
            if (q.X < 0 || q.X >= plot.Right || q.Y < 0) return -1;
            return Math.Clamp((int)(q.X / plot.Width * _target.Length), 0, _target.Length - 1);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int idx = Hit(e.Location);
            if (idx != _hot) { _hot = idx; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hot != -1) { _hot = -1; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            int idx = Hit(e.Location);
            if (idx >= 0) Picked?.Invoke(idx);
        }
    }

    // Balken pro Taste/Knopf mit Geraetefarbe (breitere Namensspalte als BarRows).
    internal sealed class StatBars : UiControl
    {
        private sealed class RowAnim
        {
            public Tween T;
            public long Target;
        }

        private const float NameW = 112f, ValW = 72f;
        private readonly Dictionary<string, RowAnim> _anim = new();

        public List<(StatDevice dev, string name, long count)> Rows { get; } = new();
        public string EmptyText { get; set; } = "Noch keine Eingaben.";

        // Farbpunkte vor dem Namen (Verknuepfung zum Ring); der Platz dafuer ist in allen Zeilen reserviert.
        private Dictionary<(StatDevice, string), Color> _dots = new();
        private const float DotW = 14f;

        public void SetDots(Dictionary<(StatDevice, string), Color> dots)
        {
            if (_dots.Count == dots.Count && !dots.Except(_dots).Any()) return;
            _dots = dots;
            Invalidate();
        }

        public override float LogicalHeight(float w) => Math.Max(1, Rows.Count) * 32f;

        // True, wenn sich die Zeilen geaendert haben (Hoehe kann sich dann geaendert haben).
        public bool SetRows(List<(StatDevice dev, string name, long count)> rows)
        {
            if (rows.Count == Rows.Count && rows.SequenceEqual(Rows)) return false;
            Rows.Clear();
            Rows.AddRange(rows);
            Invalidate();
            return true;
        }

        private float Shown(int i)
        {
            string key = (int)Rows[i].dev + "|" + Rows[i].name;
            long count = Rows[i].count;
            if (!_anim.TryGetValue(key, out RowAnim ra))
            {
                ra = new RowAnim { T = NewTween(count), Target = count };
                ra.T.Log = true;
                _anim[key] = ra;
            }
            else if (ra.Target != count)
            {
                ra.Target = count;
                ra.T.Go(count, Motion.Move, Ease.Smooth);
                Kick();
            }
            return ra.T.Value;
        }

        protected override void Draw(Graphics g, float w, float h)
        {
            if (Rows.Count == 0)
            {
                Theme.Text_(g, EmptyText, Theme.Ui(13f), Theme.TextDim, new RectangleF(0, 0, w, 28), Theme.Left);
                return;
            }
            float max = 1f;
            for (int i = 0; i < Rows.Count; i++) max = Math.Max(max, Shown(i));
            float bx = NameW + 8, bw = Math.Max(10, w - bx - ValW - 8);
            for (int i = 0; i < Rows.Count; i++)
            {
                float y = i * 32f, v = Shown(i);
                (Color a, Color b) = StatColors.For((int)Rows[i].dev);
                if (_dots.TryGetValue((Rows[i].dev, Rows[i].name), out Color dot)) Theme.FillRound(g, new RectangleF(0, y + 10, 8, 8), 4f, dot);
                Theme.Text_(g, Rows[i].name, Theme.Mono(13f, FontStyle.Bold), Theme.Text, new RectangleF(DotW, y, NameW - DotW, 28), Theme.Left);
                Theme.FillRound(g, new RectangleF(bx, y + 9, bw, 10), 5f, Theme.Track);
                float fw = v <= 0.5f ? 0 : Math.Max(10f, bw * v / max);
                if (fw > 0) Theme.FillRoundGradient(g, new RectangleF(bx, y + 9, fw, 10), 5f, a, b);
                Theme.Text_(g, ((long)Math.Round(v)).ToString("N0", CultureInfo.CurrentCulture), Theme.Mono(13f), Theme.TextSecondary, new RectangleF(w - ValW, y, ValW, 28), Theme.Right);
            }
        }
    }
}
