using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace KeyFraps
{
    // Farbanimation: Modus + Parameter (persistiert, pro Profil).
    public enum ColorAnimMode
    {
        Off = 0,
        RainbowWave = 1,   // Regenbogen zieht als Welle ueber das ganze Overlay
        PaletteWave = 2,   // wie Regenbogen, aber mit eigener Palette
        Cycle = 3,         // alle Elemente wechseln gemeinsam durch die Palette
        Breathe = 4,       // Helligkeit/Deckkraft pulsiert
        Reactive = 5,      // jeder Tastendruck nimmt die naechste Palettenfarbe
    }

    public sealed class ColorAnimSettings
    {
        public const int MaxPalette = 5;

        public ColorAnimMode Mode { get; set; } = ColorAnimMode.Off;
        public float Speed { get; set; } = 1f;          // 1.0 = 90 Grad/s (ein Durchlauf in 4 s)
        public float AngleDeg { get; set; } = 20f;      // Laufrichtung der Welle (0 = nach rechts, 90 = nach unten)
        public float WaveWidth { get; set; } = 160f;    // Basis-Einheiten pro vollem Farbdurchlauf
        public float Saturation { get; set; } = 0.65f;  // Regenbogen
        public float Brightness { get; set; } = 0.95f;  // Regenbogen
        public float Depth { get; set; } = 0.6f;        // Atmen: Tiefe der Pulsation
        public int[] Palette { get; set; } = DefaultPalette();
        public int PaletteCount { get; set; } = 3;

        // Welche Farben animiert werden
        public bool AnimIdle { get; set; }
        public bool AnimActive { get; set; } = true;
        public bool AnimBorder { get; set; }
        public bool AnimAccent { get; set; } = true;
        public bool AnimPanel { get; set; }
        // (Textanimation nutzt eine eigene ColorAnimSettings-Instanz, AppSettings.TextAnim; die Rollen-Schalter gelten dort nicht.)

        public static int[] DefaultPalette() => new[]
        {
            Color.FromArgb(255, 255, 70, 150).ToArgb(),
            Color.FromArgb(255, 90, 120, 255).ToArgb(),
            Color.FromArgb(255, 60, 235, 200).ToArgb(),
            Color.FromArgb(255, 255, 210, 70).ToArgb(),
            Color.FromArgb(255, 170, 90, 255).ToArgb(),
        };

        public void Normalize()
        {
            if (Palette == null || Palette.Length == 0) Palette = DefaultPalette();
            if (Palette.Length < MaxPalette)
            {
                // fehlende Eintraege mit den Standardfarben auffuellen, damit die UI immer 5 Zeilen hat
                int[] full = DefaultPalette();
                Array.Copy(Palette, full, Palette.Length);
                Palette = full;
            }
            PaletteCount = Math.Clamp(PaletteCount, 2, MaxPalette);
            Speed = Math.Clamp(Speed, 0.05f, 10f);
            WaveWidth = Math.Clamp(WaveWidth, 20f, 2000f);
            Saturation = Math.Clamp(Saturation, 0f, 1f);
            Brightness = Math.Clamp(Brightness, 0f, 1f);
            Depth = Math.Clamp(Depth, 0f, 1f);
        }
    }

    // Optionale Farb-Ueberschreibung pro Controller-Teil (null = globale Farbe).
    public sealed class PartColorSetting
    {
        public int? IdleArgb { get; set; }
        public int? ActiveArgb { get; set; }
    }

    internal enum ColorRole { Idle, Active, Border, Accent, Panel, Text }

    // Ergebnis der Farbberechnung fuer ein Element: einfarbig oder Verlauf entlang A->B (Basis-Koordinaten).
    internal readonly struct Fill
    {
        public readonly Color Solid;       // einfarbig bzw. Farbe in der Mitte
        public readonly PointF A, B;
        public readonly Color[] Colors;    // null = einfarbig
        public readonly float[] Pos;       // 0..1, aufsteigend, Colors.Length Eintraege

        public Fill(Color solid) { Solid = solid; A = B = default; Colors = null; Pos = null; }

        public Fill(PointF a, PointF b, Color[] colors, float[] pos)
        {
            A = a; B = b; Colors = colors; Pos = pos;
            Solid = colors[colors.Length / 2];
        }

        public bool IsGradient => Colors != null;

        public static Fill Of(Color c) => new(c);

        // Farbe bei Parameter s (0..1) entlang des Verlaufs
        public Color At(float s)
        {
            if (Colors == null) return Solid;
            if (s <= Pos[0]) return Colors[0];
            for (int i = 1; i < Pos.Length; i++)
            {
                if (s <= Pos[i])
                {
                    float d = Pos[i] - Pos[i - 1];
                    return ColorEngine.Lerp(Colors[i - 1], Colors[i], d <= 1e-6f ? 1f : (s - Pos[i - 1]) / d);
                }
            }
            return Colors[^1];
        }

        public static Fill Lerp(Fill a, Fill b, float t)
        {
            if (t <= 0.0005f) return a;
            if (t >= 0.9995f) return b;
            if (!a.IsGradient && !b.IsGradient) return new Fill(ColorEngine.Lerp(a.Solid, b.Solid, t));
            Fill g = a.IsGradient ? a : b; // Geometrie/Stuetzstellen stammen vom Verlauf (beide teilen sie, wenn beide Verlaeufe sind)
            var cols = new Color[g.Colors.Length];
            for (int i = 0; i < cols.Length; i++)
            {
                cols[i] = ColorEngine.Lerp(a.At(g.Pos[i]), b.At(g.Pos[i]), t);
            }
            return new Fill(g.A, g.B, cols, g.Pos);
        }

        public Fill WithAlphaAdd(int add)
        {
            if (Colors == null) return new Fill(Color.FromArgb(Math.Clamp(Solid.A + add, 0, 255), Solid));
            var cols = new Color[Colors.Length];
            for (int i = 0; i < cols.Length; i++) cols[i] = Color.FromArgb(Math.Clamp(Colors[i].A + add, 0, 255), Colors[i]);
            return new Fill(A, B, cols, Pos);
        }

        // Alpha aller Farben fest setzen
        public Fill WithAlpha(int alpha)
        {
            if (Colors == null) return new Fill(Color.FromArgb(alpha, Solid));
            var cols = new Color[Colors.Length];
            for (int i = 0; i < cols.Length; i++) cols[i] = Color.FromArgb(alpha, Colors[i]);
            return new Fill(A, B, cols, Pos);
        }

        // Farbe an einem Punkt (Basis-Koordinaten), projiziert auf die Verlaufsachse
        public Color AtPoint(PointF p)
        {
            if (Colors == null) return Solid;
            float dx = B.X - A.X, dy = B.Y - A.Y;
            float len2 = dx * dx + dy * dy;
            return len2 < 1e-6f ? Solid : At(((p.X - A.X) * dx + (p.Y - A.Y) * dy) / len2);
        }

        public Fill WithAlphaMul(float f)
        {
            if (f >= 0.999f) return this;
            if (Colors == null) return new Fill(Color.FromArgb((int)(Solid.A * f), Solid));
            var cols = new Color[Colors.Length];
            for (int i = 0; i < cols.Length; i++) cols[i] = Color.FromArgb((int)(Colors[i].A * f), Colors[i]);
            return new Fill(A, B, cols, Pos);
        }

        // Pinsel zum Fuellen/Zeichnen; der Aufrufer gibt ihn frei.
        public Brush CreateBrush()
        {
            if (Colors == null) return new SolidBrush(Solid);
            var br = new LinearGradientBrush(A, B, Colors[0], Colors[^1]);
            br.InterpolationColors = new ColorBlend(Colors.Length) { Colors = Colors, Positions = Pos };
            return br;
        }
    }

    // Zentrale Farbberechnung eines Frames. Gehoert dem Overlay-Thread (BeginFrame/Resolve nur dort aufrufen).
    // Eingaben: Basisfarbe aus den Einstellungen, Rolle, Bereich des Elements (Basis-Koordinaten 330x290), Zeit,
    // Druckstaerke und ein Seed (Tastendruck-Zaehler bzw. Teil-ID). Ausgabe: Fill (einfarbig oder Verlauf).
    internal sealed class ColorEngine
    {
        private readonly AppSettings _settings;
        private ColorAnimSettings _a;
        private double _t;
        private float _dirX, _dirY;
        private Color[] _pal = new Color[ColorAnimSettings.MaxPalette];
        private int _palN = 3;
        private bool _active;
        private readonly bool _isText;        // true: Kanal der Textanimation (liest AppSettings.TextAnim, loest nur ColorRole.Text auf)
        private readonly ColorEngine _text;   // Textkanal des Haupt-Engines (null im Textkanal selbst)

        public ColorEngine(AppSettings settings) : this(settings, false) { }

        private ColorEngine(AppSettings settings, bool isText)
        {
            _settings = settings;
            _isText = isText;
            if (!isText) _text = new ColorEngine(settings, true);
            BeginFrame(0);
        }

        // true, wenn sich Farben allein durch Zeitablauf aendern (Overlay muss dann jeden Frame neu zeichnen).
        public bool Animating => _isText
            ? _active && _a.Mode != ColorAnimMode.Reactive
            : (_active && _a.Mode != ColorAnimMode.Reactive
                && (_a.AnimIdle || _a.AnimActive || _a.AnimBorder || _a.AnimAccent || _a.AnimPanel))
              || (_text != null && _text.Animating);

        public void BeginFrame(double seconds)
        {
            ColorAnimSettings a = (_isText ? _settings.TextAnim : _settings.ColorAnim) ?? new ColorAnimSettings();
            _a = a;
            _t = seconds;
            _text?.BeginFrame(seconds);
            _active = a.Mode != ColorAnimMode.Off;
            double rad = a.AngleDeg * Math.PI / 180.0;
            _dirX = (float)Math.Cos(rad);
            _dirY = (float)Math.Sin(rad);
            int[] pal = a.Palette;
            _palN = Math.Clamp(a.PaletteCount, 2, ColorAnimSettings.MaxPalette);
            for (int i = 0; i < _palN; i++)
            {
                _pal[i] = Color.FromArgb(255, Color.FromArgb(pal != null && i < pal.Length ? pal[i] : 0));
            }
        }

        private bool Animated(ColorRole r) => r switch
        {
            ColorRole.Idle => _a.AnimIdle,
            ColorRole.Active => _a.AnimActive,
            ColorRole.Border => _a.AnimBorder,
            ColorRole.Accent => _a.AnimAccent,
            ColorRole.Text => true,   // Textkanal: Modus Aus/an entscheidet allein
            _ => _a.AnimPanel,
        };

        // fixedColor: feste Farbe (z. B. Ueberschreibung pro Taste/Teil) -> nie animiert.
        public Fill Resolve(ColorRole role, Color baseColor, RectangleF area, float intensity = 0f, int seed = 0, bool fixedColor = false)
        {
            if (role == ColorRole.Text && !_isText) return _text.Resolve(role, baseColor, area, intensity, seed, fixedColor);
            if (fixedColor || !_active || (role == ColorRole.Text) != _isText || !Animated(role)) return new Fill(baseColor);
            switch (_a.Mode)
            {
                case ColorAnimMode.RainbowWave:
                case ColorAnimMode.PaletteWave:
                    return Wave(baseColor, area);
                case ColorAnimMode.Cycle:
                    return new Fill(Color.FromArgb(baseColor.A, PaletteAt(_t * 0.25 * _a.Speed)));
                case ColorAnimMode.Breathe:
                {
                    // 0..1 Sinus; bei Tiefe 1 geht die Farbe bis auf 0 zurueck (Deckkraft) und wird leicht dunkler
                    float s = (float)(0.5 - 0.5 * Math.Cos(_t * 0.25 * _a.Speed * 2.0 * Math.PI));
                    float f = 1f - _a.Depth * (1f - s);
                    float v = 1f - 0.35f * _a.Depth * (1f - s);
                    return new Fill(Color.FromArgb((int)(baseColor.A * f), (int)(baseColor.R * v), (int)(baseColor.G * v), (int)(baseColor.B * v)));
                }
                case ColorAnimMode.Reactive:
                {
                    Color p = Color.FromArgb(baseColor.A, _pal[((seed % _palN) + _palN) % _palN]);
                    return new Fill(role == ColorRole.Active || role == ColorRole.Text ? p : Lerp(baseColor, p, Math.Clamp(intensity, 0f, 1f)));
                }
            }
            return new Fill(baseColor);
        }

        // Verlauf ueber den Bereich: Stuetzstellen entlang der Wellenrichtung, Farbe je Stuetzstelle aus der Wellenphase.
        private Fill Wave(Color baseColor, RectangleF r)
        {
            float lo = float.MaxValue, hi = float.MinValue;
            Span<float> xs = stackalloc float[2] { r.Left, r.Right };
            Span<float> ys = stackalloc float[2] { r.Top, r.Bottom };
            for (int i = 0; i < 2; i++)
            {
                for (int j = 0; j < 2; j++)
                {
                    float p = xs[i] * _dirX + ys[j] * _dirY;
                    lo = Math.Min(lo, p);
                    hi = Math.Max(hi, p);
                }
            }
            float span = hi - lo;
            float width = Math.Max(10f, _a.WaveWidth);
            double rate = _t * 0.25 * _a.Speed;
            if (span < 0.05f)
            {
                return new Fill(Color.FromArgb(baseColor.A, WaveColor(rate - lo / width)));
            }

            bool rainbow = _a.Mode == ColorAnimMode.RainbowWave;
            float perCycle = rainbow ? 12f : 6f * _palN;
            int n = Math.Clamp((int)Math.Ceiling(span / width * perCycle) + 1, 2, 48);
            var cols = new Color[n];
            var pos = new float[n];
            for (int i = 0; i < n; i++)
            {
                float s = i / (float)(n - 1);
                pos[i] = s;
                cols[i] = Color.FromArgb(baseColor.A, WaveColor(rate - (lo + span * s) / width));
            }
            var a = new PointF(_dirX * lo, _dirY * lo);
            var b = new PointF(_dirX * hi, _dirY * hi);
            return new Fill(a, b, cols, pos);
        }

        private Color WaveColor(double phase)
        {
            return _a.Mode == ColorAnimMode.RainbowWave ? FromHsv(Frac(phase) * 360.0, _a.Saturation, _a.Brightness) : PaletteAt(phase);
        }

        // Palette zyklisch, linear interpoliert (phase in Durchlaeufen)
        private Color PaletteAt(double phase)
        {
            double f = Frac(phase) * _palN;
            int i = (int)f;
            if (i >= _palN) i = _palN - 1;
            return Lerp(_pal[i], _pal[(i + 1) % _palN], (float)(f - i));
        }

        private static double Frac(double v) => v - Math.Floor(v);

        public static Color FromHsv(double h, double s, double v)
        {
            double c = v * s;
            double x = c * (1 - Math.Abs(h / 60.0 % 2 - 1));
            double m = v - c;
            double r, g, b;
            if (h < 60) { r = c; g = x; b = 0; }
            else if (h < 120) { r = x; g = c; b = 0; }
            else if (h < 180) { r = 0; g = c; b = x; }
            else if (h < 240) { r = 0; g = x; b = c; }
            else if (h < 300) { r = x; g = 0; b = c; }
            else { r = c; g = 0; b = x; }
            return Color.FromArgb(255, (int)((r + m) * 255), (int)((g + m) * 255), (int)((b + m) * 255));
        }

        public static Color Lerp(Color a, Color b, float t)
        {
            t = Math.Clamp(t, 0f, 1f);
            return Color.FromArgb(
                (int)(a.A + (b.A - a.A) * t),
                (int)(a.R + (b.R - a.R) * t),
                (int)(a.G + (b.G - a.G) * t),
                (int)(a.B + (b.B - a.B) * t));
        }
    }
}
