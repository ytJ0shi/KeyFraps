using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;

namespace KeyFraps.Ui
{
    // Design-Tokens der Settings-Oberflaeche (Spec "Direction 1a"). Alle Masse sind logische Pixel bei 96 dpi.
    internal static class Theme
    {
        // Kompakte Zahl fuer grosse Zaehler: 9.999 / 12,3k / 125k / 1,25M / 12,5M / 125M / 1,25B ...
        public static string Compact(long v)
        {
            var ci = System.Globalization.CultureInfo.CurrentCulture;
            long a = Math.Abs(v);
            if (a < 10_000) return v.ToString("N0", ci);
            string[] units = { "k", "M", "B", "T" };
            double d = v;
            int u = -1;
            while (Math.Abs(d) >= 1000 && u < units.Length - 1) { d /= 1000; u++; }
            double ad = Math.Abs(d);
            double f = ad >= 100 ? 1 : ad >= 10 ? 10 : 100; // 3 signifikante Stellen, abgeschnitten statt gerundet
            return (Math.Truncate(d * f) / f).ToString("0.##", ci) + units[u];
        }

        public static readonly Color Window = ColorTranslator.FromHtml("#0C1322");
        public static readonly Color Card = ColorTranslator.FromHtml("#121B2E");
        public static readonly Color CardHover = ColorTranslator.FromHtml("#162038");
        public static readonly Color Field = ColorTranslator.FromHtml("#19243B");
        public static readonly Color Track = ColorTranslator.FromHtml("#1F2A42");
        public static readonly Color Off = ColorTranslator.FromHtml("#25304A");
        public static readonly Color Divider = Color.FromArgb(13, 255, 255, 255);

        public static readonly Color Text = ColorTranslator.FromHtml("#E8EBF3");
        public static readonly Color TextSecondary = ColorTranslator.FromHtml("#9AA6BF");
        public static readonly Color TextDim = ColorTranslator.FromHtml("#7D8AA5");
        public static readonly Color TextFaint = ColorTranslator.FromHtml("#4F5C77");
        public static readonly Color AccentText = ColorTranslator.FromHtml("#A99BFF");
        public static readonly Color AccentTextHi = ColorTranslator.FromHtml("#C9C0FF");

        public static readonly Color Accent1 = ColorTranslator.FromHtml("#6C5CF5");
        public static readonly Color Accent2 = ColorTranslator.FromHtml("#A66FF2");
        public static readonly Color AccentSolid = ColorTranslator.FromHtml("#8B67F4");
        public static readonly Color Warm1 = ColorTranslator.FromHtml("#FF7A3D");
        public static readonly Color Warm2 = ColorTranslator.FromHtml("#FFB531");
        public static readonly Color Ok1 = ColorTranslator.FromHtml("#1F9D6B");
        public static readonly Color Ok2 = ColorTranslator.FromHtml("#2CC98A");
        public static readonly Color Danger = ColorTranslator.FromHtml("#FF8A6A");
        public static readonly Color DangerOutline = Color.FromArgb(89, 255, 122, 61);
        public static readonly Color ScrollThumb = ColorTranslator.FromHtml("#25304A");

        public enum GradientKind { Accent, Warm, Ok }

        public static (Color a, Color b) Gradient(GradientKind k) => k switch
        {
            GradientKind.Warm => (Warm1, Warm2),
            GradientKind.Ok => (Ok1, Ok2),
            _ => (Accent1, Accent2),
        };

        // Windows "Animationseffekte" aus -> keine Animationen (SPI_GETCLIENTAREAANIMATION).
        public static bool ReducedMotion { get; private set; } = QueryReducedMotion();

        // Erneut abfragen, z.B. nachdem die Einstellung beim Start eingeschaltet wurde.
        public static void RefreshReducedMotion() => ReducedMotion = QueryReducedMotion();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SystemParametersInfo(uint action, uint param, ref bool value, uint winIni);

        private static bool QueryReducedMotion()
        {
            try
            {
                bool on = true;
                return SystemParametersInfo(0x1042, 0, ref on, 0) && !on;
            }
            catch
            {
                return false;
            }
        }

        #region Schriften
        private static readonly PrivateFontCollection Private = new();
        private static readonly string UiFamily = ResolveFamily("KeyFraps.Fonts.Outfit.ttf", "Outfit", "Segoe UI Variable Text", "Segoe UI");
        private static readonly string MonoFamily = ResolveFamily("KeyFraps.Fonts.JetBrainsMono.ttf", "JetBrains Mono", "Cascadia Mono", "Consolas");
        private static readonly Dictionary<(bool, int, FontStyle), Font> Fonts = new();

        // Reihenfolge: eingebettete TTF (falls im Projekt vorhanden) -> installierte Schrift -> Fallbacks.
        private static string ResolveFamily(string resource, string preferred, params string[] fallbacks)
        {
            try
            {
                using Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource);
                if (s != null)
                {
                    var data = new byte[s.Length];
                    s.ReadExactly(data);
                    IntPtr ptr = Marshal.AllocCoTaskMem(data.Length);
                    Marshal.Copy(data, 0, ptr, data.Length);
                    Private.AddMemoryFont(ptr, data.Length);
                    return Private.Families[^1].Name;
                }
            }
            catch
            {
            }

            using var installed = new InstalledFontCollection();
            var names = new HashSet<string>(installed.Families.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
            return new[] { preferred }.Concat(fallbacks).FirstOrDefault(names.Contains) ?? "Segoe UI";
        }

        // Groesse in logischen Pixeln (die Controls skalieren per Graphics.ScaleTransform).
        public static Font Ui(float px, FontStyle style = FontStyle.Regular) => Get(false, px, style);
        public static Font Mono(float px, FontStyle style = FontStyle.Regular) => Get(true, px, style);

        private static Font Get(bool mono, float px, FontStyle style)
        {
            var key = (mono, (int)(px * 10), style);
            if (!Fonts.TryGetValue(key, out Font f))
            {
                string family = mono ? MonoFamily : UiFamily;
                try { f = new Font(family, px, style, GraphicsUnit.Pixel); }
                catch { f = new Font("Segoe UI", px, FontStyle.Regular, GraphicsUnit.Pixel); }
                Fonts[key] = f;
            }
            return f;
        }
        #endregion

        #region Zeichenhilfen
        public static GraphicsPath Round(RectangleF r, float radius)
        {
            var p = new GraphicsPath();
            float d = Math.Min(radius * 2f, Math.Min(r.Width, r.Height));
            if (d <= 0.5f)
            {
                p.AddRectangle(r);
                return p;
            }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        // Zeichen-Caches (nur UI-Thread): Pinsel/Stifte/Pfade werden pro Farbe/Rechteck wiederverwendet statt pro Frame neu angelegt.
        // Bei Ueberlauf wird komplett geleert; die Objekte werden nur innerhalb eines einzelnen Hilfsaufrufs benutzt.
        private static readonly Dictionary<int, SolidBrush> BrushCache = new();
        private static readonly Dictionary<(int, float), Pen> PenCache = new();
        private static readonly Dictionary<(float, float, float, float, float), GraphicsPath> PathCache = new();

        public static SolidBrush Brush(Color c)
        {
            int key = c.ToArgb();
            if (!BrushCache.TryGetValue(key, out SolidBrush b))
            {
                if (BrushCache.Count >= 256)
                {
                    foreach (SolidBrush old in BrushCache.Values) old.Dispose();
                    BrushCache.Clear();
                }
                b = new SolidBrush(c);
                BrushCache[key] = b;
            }
            return b;
        }

        private static Pen PenFor(Color c, float width)
        {
            var key = (c.ToArgb(), width);
            if (!PenCache.TryGetValue(key, out Pen p))
            {
                if (PenCache.Count >= 128)
                {
                    foreach (Pen old in PenCache.Values) old.Dispose();
                    PenCache.Clear();
                }
                p = new Pen(c, width);
                PenCache[key] = p;
            }
            return p;
        }

        private static GraphicsPath RoundCached(RectangleF r, float radius)
        {
            var key = (r.X, r.Y, r.Width, r.Height, radius);
            if (!PathCache.TryGetValue(key, out GraphicsPath p))
            {
                if (PathCache.Count >= 512)
                {
                    foreach (GraphicsPath old in PathCache.Values) old.Dispose();
                    PathCache.Clear();
                }
                p = Round(r, radius);
                PathCache[key] = p;
            }
            return p;
        }

        public static void FillRound(Graphics g, RectangleF r, float radius, Color c)
        {
            if (c.A == 0) return;
            g.FillPath(Brush(c), RoundCached(r, radius));
        }

        public static void FillRoundGradient(Graphics g, RectangleF r, float radius, Color a, Color b)
        {
            if (r.Width < 1 || r.Height < 1) return;
            using var p = Round(r, radius);
            using var br = new LinearGradientBrush(r, a, b, LinearGradientMode.Horizontal);
            g.FillPath(br, p);
        }

        public static void StrokeRound(Graphics g, RectangleF r, float radius, Color c, float width)
        {
            if (c.A == 0) return;
            g.DrawPath(PenFor(c, width), RoundCached(r, radius));
        }

        public static Color Lerp(Color a, Color b, float t)
        {
            t = Math.Clamp(t, 0f, 1f);
            return Color.FromArgb((int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t),
                (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        public static Color WithAlpha(Color c, int a) => Color.FromArgb(Math.Clamp(a, 0, 255), c);

        public static readonly StringFormat Left = new(StringFormat.GenericTypographic)
        { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces };
        public static readonly StringFormat Right = new(StringFormat.GenericTypographic)
        { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        public static readonly StringFormat Center = new(StringFormat.GenericTypographic)
        { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };

        public static void Text_(Graphics g, string s, Font f, Color c, RectangleF r, StringFormat fmt)
        {
            if (c.A == 0 || string.IsNullOrEmpty(s)) return;
            g.DrawString(s, f, Brush(c), r, fmt);
        }

        // Mehrzeiliger Text ohne Kuerzung (statt pro Zeichnen ein neues StringFormat anzulegen)
        public static readonly StringFormat Wrap = new(StringFormat.GenericTypographic) { Trimming = StringTrimming.None };

        public static float Measure(Graphics g, string s, Font f) => g.MeasureString(s, f, 10000, StringFormat.GenericTypographic).Width;
        #endregion
    }

    internal static class Ease
    {
        public static float OutCubic(float t) => 1f - MathF.Pow(1f - t, 3f);

        // Naeherung an cubic-bezier(.2,.8,.2,1): schneller Start, weiches Auslaufen.
        public static float Smooth(float t) => 1f - MathF.Pow(1f - t, 4f);

        public static float InOutCubic(float t) => t < 0.5f ? 4f * t * t * t : 1f - MathF.Pow(-2f * t + 2f, 3f) / 2f;

        public static float OutQuint(float t) => 1f - MathF.Pow(1f - t, 5f);

        public static float OutBack(float t)
        {
            const float c1 = 1.2f, c3 = c1 + 1f;
            return 1f + c3 * MathF.Pow(t - 1f, 3f) + c1 * MathF.Pow(t - 1f, 2f);
        }
    }

    // Einheitliche Animationsdauern in ms.
    internal static class Motion
    {
        public const int Hover = 120;
        public const int Press = 90;
        public const int State = 180;
        public const int Move = 260;
        public const int Popup = 160;
        public const int Page = 280;
        public const int Scroll = 180;
    }

    // Farbe aus einem Tween (0 = off, 1 = on); der Tween wird weiter ueber NewTween/Kick getrieben.
    internal readonly struct ColorTween
    {
        private readonly Tween _t;
        private readonly Color _off, _on;

        public ColorTween(Tween t, Color off, Color on) { _t = t; _off = off; _on = on; }

        public Color Value => Theme.Lerp(_off, _on, _t.Value);
    }

    // Einfacher Wert-Tween (zeitbasiert).
    internal sealed class Tween
    {
        private float _from, _to;
        private int _ms;
        private Func<float, float> _ease = Ease.OutCubic;
        private readonly Stopwatch _sw = new();

        public float Value { get; private set; }
        public bool Running { get; private set; }

        // Zaehlwerte (>= 0): geometrisch statt linear interpolieren. Hoch- und Runterzaehlen ueber Groessenordnungen
        // (z. B. Session -> All-time und zurueck) laufen dann gleich schnell ab, statt dass die Zahl beim Hochzaehlen
        // sofort springt und beim Runterzaehlen lange gross bleibt.
        public bool Log { get; set; }

        public Tween(float value) { Value = _to = value; }

        public void Set(float v)
        {
            Value = _to = v;
            Running = false;
        }

        public void Go(float to, int ms, Func<float, float> ease = null)
        {
            if (Theme.ReducedMotion || ms <= 0)
            {
                Set(to);
                return;
            }
            if (Running ? _to == to : Value == to) return; // schon unterwegs / angekommen
            _from = Value;
            _to = to;
            _ms = ms;
            _ease = ease ?? Ease.OutCubic;
            _sw.Restart();
            Running = true;
        }

        public void Step()
        {
            if (!Running) return;
            float t = Math.Min(1f, _sw.ElapsedMilliseconds / (float)_ms);
            float e = _ease(t);
            Value = Log && _from >= 0f && _to >= 0f
                ? MathF.Exp(MathF.Log(1f + _from) + (MathF.Log(1f + _to) - MathF.Log(1f + _from)) * e) - 1f
                : _from + (_to - _from) * e;
            if (t >= 1f)
            {
                Value = _to;
                Running = false;
            }
        }
    }
}
