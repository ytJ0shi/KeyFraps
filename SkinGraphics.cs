using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Text.Json;
using Svg;

namespace KeyFraps
{
    // Skin-Grafiken (Assets/Skins/default, eingebettet). Alle Grafiken sind Graustufen und werden beim
    // Zeichnen mit der Benutzerfarbe multipliziert (siehe docs/asset-spec.md). Gehoert dem Overlay-Thread:
    // Instanzen nicht zwischen Threads teilen.
    internal sealed class SkinGraphics : IDisposable
    {
        private const string Root = "Skins/default/";

        public KeycapSkin Keycaps { get; }
        public SvgSkin Controller { get; }
        public SvgSkin Tablet { get; }
        public SvgSkin PenCursor { get; }

        // Zwischenpuffer fuer Uebergaenge up -> down (siehe DrawLayer).
        private Bitmap _scratch;

        public SkinGraphics()
        {
            Keycaps = Try(() => KeycapSkin.Load(Root + "keycaps/"));
            Controller = Try(() => SvgSkin.Load(Root + "controller/ps5.svg"));
            Tablet = Try(() => SvgSkin.Load(Root + "tablet/tablet.svg"));
            PenCursor = Try(() => SvgSkin.Load(Root + "tablet/pen_cursor.svg"));
        }

        // Fehlende/defekte Grafiken -> null, der Aufrufer faellt dann auf die einfache Vektor-Darstellung zurueck.
        private static T Try<T>(Func<T> load) where T : class
        {
            try { return load(); }
            catch { return null; }
        }

        internal static Stream OpenResource(string name)
        {
            Assembly asm = typeof(SkinGraphics).Assembly;
            foreach (string res in asm.GetManifestResourceNames())
            {
                // %(RecursiveDir) liefert Backslashes -> vereinheitlichen.
                if (string.Equals(res.Replace('\\', '/'), name, StringComparison.OrdinalIgnoreCase))
                {
                    return asm.GetManifestResourceStream(res);
                }
            }
            throw new FileNotFoundException(name);
        }

        // Zeichnet eine Ebene (Bitmap in Endaufloesung) in dest (Basis-Einheiten), getoent mit tint:
        // RGB = Grauwert * tint, Alpha = Alpha * tint.A * alphaMul. Mit down != null wird um t von up nach down
        // ueberblendet: erst exakt im Zwischenpuffer gemischt, dann einmal getoent - so bleibt die Deckkraft
        // waehrend des Uebergangs konstant (zwei halbtransparente Ebenen uebereinander waeren zu dicht).
        public void DrawLayer(Graphics g, Bitmap up, Bitmap down, float t, RectangleF dest, Color tint, float alphaMul = 1f)
        {
            if (up == null) return;
            float a = tint.A / 255f * alphaMul;
            if (a <= 0.003f) return;

            Bitmap src = PickSource(up, down, t);

            var m = new ColorMatrix
            {
                Matrix00 = tint.R / 255f,
                Matrix11 = tint.G / 255f,
                Matrix22 = tint.B / 255f,
                Matrix33 = a,
            };
            using var attrs = new ImageAttributes();
            attrs.SetColorMatrix(m);
            attrs.SetWrapMode(WrapMode.TileFlipXY); // keine halbtransparenten Raender durch Randabtastung
            var pts = new[] { dest.Location, new PointF(dest.Right, dest.Y), new PointF(dest.X, dest.Bottom) };
            g.DrawImage(src, pts, new RectangleF(0, 0, up.Width, up.Height), GraphicsUnit.Pixel, attrs);
        }

        private Bitmap PickSource(Bitmap up, Bitmap down, float t)
        {
            if (down != null && t >= 0.995f) return down;
            if (down != null && t > 0.005f && down.Size == up.Size) return Blend(up, down, t);
            return up;
        }

        // Wie DrawLayer, aber mit Farbverlauf als Tint (Grauwert x Verlaufsfarbe je Pixel). Einfarbige Fills nehmen
        // den schnellen ColorMatrix-Weg. Verlaufs-Bereich (A->B) liegt in Basis-Koordinaten, dest = Ziel der Ebene.
        public void DrawLayerFill(Graphics g, Bitmap up, Bitmap down, float t, RectangleF dest, Fill fill, float alphaMul = 1f)
        {
            if (!fill.IsGradient)
            {
                DrawLayer(g, up, down, t, dest, fill.Solid, alphaMul);
                return;
            }
            if (up == null) return;

            Bitmap src = PickSource(up, down, t);
            int w = up.Width, h = up.Height;
            float dx = fill.B.X - fill.A.X, dy = fill.B.Y - fill.A.Y;
            float len2 = dx * dx + dy * dy;
            if (len2 < 1e-6f || dest.Width <= 0f || dest.Height <= 0f) return;

            // LUT: je Verlaufsposition die Faktoren (Alpha, vormultipliziertes R/G/B), 0..255
            const int N = 256;
            for (int i = 0; i < N; i++)
            {
                Color c = fill.At(i / (float)(N - 1));
                float a = Math.Min(255f, c.A * alphaMul);
                _lutA[i] = (int)(a + 0.5f);
                _lutR[i] = (int)(c.R * a / 255f + 0.5f);
                _lutG[i] = (int)(c.G * a / 255f + 0.5f);
                _lutB[i] = (int)(c.B * a / 255f + 0.5f);
            }

            if (_gradOut == null || _gradOut.Width < w || _gradOut.Height < h)
            {
                int nw = Math.Max(w, _gradOut?.Width ?? 0), nh = Math.Max(h, _gradOut?.Height ?? 0);
                _gradOut?.Dispose();
                _gradOut = new Bitmap(nw, nh, PixelFormat.Format32bppPArgb);
            }

            var rect = new Rectangle(0, 0, w, h);
            BitmapData sd = src.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            BitmapData od = _gradOut.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            try
            {
                int sStride = sd.Stride, oStride = od.Stride;
                int sBytes = sStride * h, oBytes = oStride * h;
                if (_bufIn == null || _bufIn.Length < sBytes) _bufIn = new byte[sBytes];
                if (_bufOut == null || _bufOut.Length < oBytes) _bufOut = new byte[oBytes];
                System.Runtime.InteropServices.Marshal.Copy(sd.Scan0, _bufIn, 0, sBytes);

                // Pixelmitte -> Basis-Koordinate -> Verlaufsparameter, inkrementell: s = s0 + x*sx + y*sy
                float sx = dest.Width / w * dx / len2, sy = dest.Height / h * dy / len2;
                float s0 = ((dest.X + 0.5f * dest.Width / w - fill.A.X) * dx + (dest.Y + 0.5f * dest.Height / h - fill.A.Y) * dy) / len2;
                byte[] bi = _bufIn, bo = _bufOut;
                for (int y = 0; y < h; y++)
                {
                    int si = y * sStride, oi = y * oStride;
                    float s = s0 + y * sy;
                    for (int x = 0; x < w; x++, si += 4, oi += 4, s += sx)
                    {
                        int a = bi[si + 3];
                        if (a == 0)
                        {
                            bo[oi] = bo[oi + 1] = bo[oi + 2] = bo[oi + 3] = 0;
                            continue;
                        }
                        int li = (int)(s * (N - 1) + 0.5f);
                        li = li < 0 ? 0 : li > N - 1 ? N - 1 : li;
                        // BGRA, vormultipliziert: Quelle * Faktor / 255
                        bo[oi] = (byte)((bi[si] * _lutB[li] * 257 + 32768) >> 16);
                        bo[oi + 1] = (byte)((bi[si + 1] * _lutG[li] * 257 + 32768) >> 16);
                        bo[oi + 2] = (byte)((bi[si + 2] * _lutR[li] * 257 + 32768) >> 16);
                        bo[oi + 3] = (byte)((a * _lutA[li] * 257 + 32768) >> 16);
                    }
                }
                System.Runtime.InteropServices.Marshal.Copy(_bufOut, 0, od.Scan0, oBytes);
            }
            finally
            {
                src.UnlockBits(sd);
                _gradOut.UnlockBits(od);
            }

            _plainAttrs ??= NewPlainAttrs();
            var pts = new[] { dest.Location, new PointF(dest.Right, dest.Y), new PointF(dest.X, dest.Bottom) };
            g.DrawImage(_gradOut, pts, new RectangleF(0, 0, w, h), GraphicsUnit.Pixel, _plainAttrs);
        }

        private static ImageAttributes NewPlainAttrs()
        {
            var attrs = new ImageAttributes();
            attrs.SetWrapMode(WrapMode.TileFlipXY);
            return attrs;
        }

        private Bitmap _gradOut;
        private byte[] _bufIn, _bufOut;
        private ImageAttributes _plainAttrs;
        private readonly int[] _lutA = new int[256], _lutR = new int[256], _lutG = new int[256], _lutB = new int[256];

        private Bitmap Blend(Bitmap up, Bitmap down, float t)
        {
            int w = up.Width, h = up.Height;
            if (_scratch == null || _scratch.Width < w || _scratch.Height < h)
            {
                int nw = Math.Max(w, _scratch?.Width ?? 0), nh = Math.Max(h, _scratch?.Height ?? 0);
                _scratch?.Dispose();
                _scratch = new Bitmap(nw, nh, PixelFormat.Format32bppPArgb);
            }
            using (Graphics sg = Graphics.FromImage(_scratch))
            {
                sg.Clear(Color.Transparent);
                sg.CompositingMode = CompositingMode.SourceCopy;
                sg.DrawImage(up, new Rectangle(0, 0, w, h), 0, 0, w, h, GraphicsUnit.Pixel);
                sg.CompositingMode = CompositingMode.SourceOver;
                using var attrs = new ImageAttributes();
                attrs.SetColorMatrix(new ColorMatrix { Matrix33 = t });
                sg.DrawImage(down, new Rectangle(0, 0, w, h), 0, 0, w, h, GraphicsUnit.Pixel, attrs);
            }
            // DrawLayer liest nur den Bereich 0..w/0..h (Quellrechteck = Groesse von up).
            return _scratch;
        }

        private readonly Dictionary<(SvgSkin, string, float, int, int), Bitmap> _sliced = new();

        // SVG-Ebene ueber die ganze ViewBox gerastert und per 9-Slice auf pw x ph Pixel gebracht (Ecken 1:1).
        // Raender in SVG-Einheiten; das Ergebnis deckt die ViewBox + Pad ab (siehe SlicePad).
        public Bitmap Sliced(SvgSkin svg, string id, float scale, RectangleF vb, int pw, int ph, float ml, float mt, float mr, float mb)
        {
            var key = (svg, id, scale, pw, ph);
            if (_sliced.TryGetValue(key, out Bitmap hit)) return hit;
            if (_sliced.Count > 24)
            {
                foreach (Bitmap b in _sliced.Values) b.Dispose();
                _sliced.Clear();
            }
            Bitmap src = svg.Get(id, scale, out _, RectangleF.Inflate(vb, SlicePad, SlicePad));
            float p = SlicePad;
            Bitmap dst = NineSlice(src, (ml + p) * scale, (mt + p) * scale, (mr + p) * scale, (mb + p) * scale, pw, ph, 1f);
            _sliced[key] = dst;
            return dst;
        }

        public const float SlicePad = 2f;

        // 9-Slice: Ecken unverzerrt (Faktor k), Kanten einachsig, Mitte zweiachsig gestreckt.
        // Ganzzahlige Zielkanten, damit zwischen den Teilen keine Naehte entstehen.
        public static Bitmap NineSlice(Bitmap src, float l, float t, float r, float b, int w, int h, float k)
        {
            var dst = new Bitmap(Math.Max(1, w), Math.Max(1, h), PixelFormat.Format32bppPArgb);
            using Graphics g = Graphics.FromImage(dst);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.CompositingMode = CompositingMode.SourceCopy;
            using var attrs = new ImageAttributes();
            attrs.SetWrapMode(WrapMode.TileFlipXY);

            float[] sx = { 0, l, src.Width - r, src.Width };
            float[] sy = { 0, t, src.Height - b, src.Height };
            int[] dx = { 0, (int)Math.Round(l * k), w - (int)Math.Round(r * k), w };
            int[] dy = { 0, (int)Math.Round(t * k), h - (int)Math.Round(b * k), h };
            for (int i = 0; i < 3; i++)
            {
                for (int j = 0; j < 3; j++)
                {
                    var d = new Rectangle(dx[i], dy[j], dx[i + 1] - dx[i], dy[j + 1] - dy[j]);
                    float sw = sx[i + 1] - sx[i], sh = sy[j + 1] - sy[j];
                    if (d.Width <= 0 || d.Height <= 0 || sw <= 0 || sh <= 0) continue;
                    g.DrawImage(src, d, sx[i], sy[j], sw, sh, GraphicsUnit.Pixel, attrs);
                }
            }
            return dst;
        }

        // Faktor fuer Ecken, so dass die Raender (l+r bzw. t+b) nie breiter als das Ziel werden.
        public static float CornerScale(float k, float l, float t, float r, float b, float w, float h)
        {
            if (l + r > 0) k = Math.Min(k, w / (l + r));
            if (t + b > 0) k = Math.Min(k, h / (t + b));
            return k;
        }

        // Bildet eine Quellkoordinate (0..size) auf das 9-Slice-Ziel (0..dest) ab.
        public static float MapSlice(float v, float size, float lo, float hi, float dest, float k)
        {
            if (v <= lo) return v * k;
            if (v >= size - hi) return dest - (size - v) * k;
            float mid = size - lo - hi;
            return mid <= 0 ? lo * k : lo * k + (v - lo) / mid * (dest - (lo + hi) * k);
        }

        public static Bitmap Scale(Bitmap src, int w, int h)
        {
            var dst = new Bitmap(Math.Max(1, w), Math.Max(1, h), PixelFormat.Format32bppPArgb);
            using Graphics g = Graphics.FromImage(dst);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.CompositingMode = CompositingMode.SourceCopy;
            using var attrs = new ImageAttributes();
            attrs.SetWrapMode(WrapMode.TileFlipXY);
            g.DrawImage(src, new Rectangle(0, 0, dst.Width, dst.Height), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, attrs);
            return dst;
        }

        public void Dispose()
        {
            Keycaps?.Dispose();
            Controller?.Dispose();
            Tablet?.Dispose();
            PenCursor?.Dispose();
            _scratch?.Dispose();
            _gradOut?.Dispose();
            _plainAttrs?.Dispose();
            foreach (Bitmap b in _sliced.Values) b.Dispose();
            _sliced.Clear();
        }
    }

    // --- 3D-Tasten (PNG + keycaps.json) ---
    internal sealed class KeycapSkin : IDisposable
    {
        public const int Up = 0, Down = 1;
        public const int Base = 0, Shine = 1, Edge = 2;
        private static readonly string[] LayerSuffix = { "", "_shine", "_edge" };

        public sealed class Shape
        {
            public Bitmap[,] Src = new Bitmap[2, 3]; // [Zustand, Ebene]; Shine/Edge optional
            public bool NineSlice;
            public float L, T, R, B;                 // Insets in Quellpixeln
            public RectangleF FaceUp, FaceDown;      // Oberseite in Quellpixeln
            public int Size;
        }

        // Fertig skalierte Ebenen fuer eine bestimmte Zielgroesse in Pixeln.
        public sealed class Sized
        {
            public Bitmap[,] Img = new Bitmap[2, 3];
            public float K;                          // Eckfaktor in Basis-Einheiten pro Quellpixel
        }

        private readonly Dictionary<KeyShape, Shape> _shapes = new();
        private readonly Dictionary<(KeyShape, int, int), Sized> _cache = new();

        public static KeycapSkin Load(string dir)
        {
            var skin = new KeycapSkin();
            using JsonDocument json = JsonDocument.Parse(SkinGraphics.OpenResource(dir + "keycaps.json"));
            JsonElement shapes = json.RootElement.GetProperty("shapes");
            foreach (var (shape, name) in new[] { (KeyShape.Rounded, "rounded"), (KeyShape.Rectangle, "rect"), (KeyShape.Circle, "circle") })
            {
                JsonElement def = shapes.GetProperty(name);
                var s = new Shape();
                for (int st = 0; st < 2; st++)
                {
                    for (int layer = 0; layer < 3; layer++)
                    {
                        string file = dir + name + (st == Up ? "_up" : "_down") + LayerSuffix[layer] + ".png";
                        try
                        {
                            using Stream stream = SkinGraphics.OpenResource(file);
                            using var raw = new Bitmap(stream);
                            s.Src[st, layer] = raw.Clone(new Rectangle(0, 0, raw.Width, raw.Height), PixelFormat.Format32bppPArgb);
                        }
                        catch (FileNotFoundException) when (layer != Base)
                        {
                            // Shine/Edge sind optional
                        }
                    }
                }
                s.Size = s.Src[Up, Base].Width;
                if (def.TryGetProperty("insets", out JsonElement ins) && ins.ValueKind == JsonValueKind.Object)
                {
                    s.NineSlice = true;
                    s.L = ins.GetProperty("left").GetSingle();
                    s.T = ins.GetProperty("top").GetSingle();
                    s.R = ins.GetProperty("right").GetSingle();
                    s.B = ins.GetProperty("bottom").GetSingle();
                }
                JsonElement face = def.GetProperty("topFace");
                s.FaceUp = ReadRect(face.GetProperty("up"));
                s.FaceDown = ReadRect(face.GetProperty("down"));
                skin._shapes[shape] = s;
            }
            return skin;
        }

        private static RectangleF ReadRect(JsonElement e) =>
            new(e.GetProperty("x").GetSingle(), e.GetProperty("y").GetSingle(), e.GetProperty("w").GetSingle(), e.GetProperty("h").GetSingle());

        public Shape Get(KeyShape shape) => _shapes.TryGetValue(shape, out Shape s) ? s : _shapes[KeyShape.Rounded];

        // Ebenen fuer eine Taste in Basis-Einheiten (w x h) bei gegebener Skalierung.
        public Sized GetSized(KeyShape shape, float w, float h, float scale)
        {
            int pw = Math.Max(1, (int)Math.Round(w * scale)), ph = Math.Max(1, (int)Math.Round(h * scale));
            if (_cache.TryGetValue((shape, pw, ph), out Sized sized)) return sized;

            if (_cache.Count > 48) ClearCache(); // z. B. nach vielen Groessen-/Skalierungswechseln

            Shape s = Get(shape);
            sized = new Sized();
            float kPx = s.NineSlice ? SkinGraphics.CornerScale(Math.Min(pw, ph) / (float)s.Size, s.L, s.T, s.R, s.B, pw, ph) : 0f;
            sized.K = s.NineSlice ? kPx / scale : 0f;
            for (int st = 0; st < 2; st++)
            {
                for (int layer = 0; layer < 3; layer++)
                {
                    Bitmap src = s.Src[st, layer];
                    if (src == null) continue;
                    sized.Img[st, layer] = s.NineSlice
                        ? SkinGraphics.NineSlice(src, s.L, s.T, s.R, s.B, pw, ph, kPx)
                        : SkinGraphics.Scale(src, pw, ph);
                }
            }
            _cache[(shape, pw, ph)] = sized;
            return sized;
        }

        // Oberseite (fuer Beschriftung) in Basis-Einheiten, zwischen up und down interpoliert.
        public RectangleF Face(KeyShape shape, Sized sized, RectangleF r, float t)
        {
            Shape s = Get(shape);
            RectangleF f = new(
                s.FaceUp.X + (s.FaceDown.X - s.FaceUp.X) * t,
                s.FaceUp.Y + (s.FaceDown.Y - s.FaceUp.Y) * t,
                s.FaceUp.Width + (s.FaceDown.Width - s.FaceUp.Width) * t,
                s.FaceUp.Height + (s.FaceDown.Height - s.FaceUp.Height) * t);
            if (!s.NineSlice)
            {
                float fx = r.Width / s.Size, fy = r.Height / s.Size;
                return new RectangleF(r.X + f.X * fx, r.Y + f.Y * fy, f.Width * fx, f.Height * fy);
            }
            float x0 = SkinGraphics.MapSlice(f.Left, s.Size, s.L, s.R, r.Width, sized.K);
            float x1 = SkinGraphics.MapSlice(f.Right, s.Size, s.L, s.R, r.Width, sized.K);
            float y0 = SkinGraphics.MapSlice(f.Top, s.Size, s.T, s.B, r.Height, sized.K);
            float y1 = SkinGraphics.MapSlice(f.Bottom, s.Size, s.T, s.B, r.Height, sized.K);
            return new RectangleF(r.X + x0, r.Y + y0, x1 - x0, y1 - y0);
        }

        public void ClearCache()
        {
            foreach (Sized s in _cache.Values)
            {
                foreach (Bitmap b in s.Img) b?.Dispose();
            }
            _cache.Clear();
        }

        public void Dispose()
        {
            ClearCache();
            foreach (Shape s in _shapes.Values)
            {
                foreach (Bitmap b in s.Src) b?.Dispose();
            }
        }
    }

    // --- SVG-Skins (Controller, Tablet, Stift-Cursor) ---
    // Jede Top-Level-Gruppe mit id ist eine Ebene; sie wird einzeln (zugeschnitten auf ihre Bounds) gerastert
    // und pro Skalierung zwischengespeichert. Rastern passiert erst beim ersten Zeichnen der Ebene.
    internal sealed class SvgSkin : IDisposable
    {
        private const float Pad = 2f; // Rand fuer Konturen/Antialiasing (Bounds enthalten keine Strichbreite)

        private readonly SvgDocument _doc;
        private readonly Dictionary<string, SvgVisualElement> _layers = new(StringComparer.Ordinal);
        private readonly Dictionary<string, (Bitmap bmp, RectangleF rect)> _raster = new(StringComparer.Ordinal);
        private float _rasterScale = -1f;

        public List<string> Order { get; } = new();
        public RectangleF ViewBox { get; }

        private SvgSkin(SvgDocument doc)
        {
            _doc = doc;
            ViewBox = new RectangleF(doc.ViewBox.MinX, doc.ViewBox.MinY, doc.ViewBox.Width, doc.ViewBox.Height);
            foreach (SvgElement child in doc.Children)
            {
                if (child is SvgVisualElement v && !string.IsNullOrEmpty(v.ID))
                {
                    _layers[v.ID] = v;
                    Order.Add(v.ID);
                }
            }
        }

        public static SvgSkin Load(string resource)
        {
            using Stream s = SkinGraphics.OpenResource(resource);
            return new SvgSkin(SvgDocument.Open<SvgDocument>(s));
        }

        public bool Has(string id) => _layers.ContainsKey(id);

        public RectangleF Bounds(string id) => _layers.TryGetValue(id, out SvgVisualElement e) ? e.Bounds : RectangleF.Empty;

        public SvgVisualElement Element(string id) => _layers.TryGetValue(id, out SvgVisualElement e) ? e : null;

        // Kontur der ersten <path> einer Ebene in SVG-Einheiten (Kopie, Aufrufer gibt frei); null, wenn keine vorhanden.
        public GraphicsPath Outline(string id)
        {
            if (!_layers.TryGetValue(id, out SvgVisualElement e)) return null;
            try
            {
                foreach (SvgElement d in e.Descendants())
                {
                    if (d is SvgPath p)
                    {
                        GraphicsPath gp = p.Path(null);
                        return gp != null ? (GraphicsPath)gp.Clone() : null;
                    }
                }
            }
            catch
            {
            }
            return null;
        }

        // Ebene gerastert mit scale Pixeln pro SVG-Einheit. rect = abgedeckter Bereich in SVG-Einheiten.
        // frame: optional fester Ausschnitt (z. B. ganze ViewBox fuer 9-Slice), sonst Bounds + Pad.
        public Bitmap Get(string id, float scale, out RectangleF rect, RectangleF? frame = null)
        {
            rect = RectangleF.Empty;
            if (!_layers.TryGetValue(id, out SvgVisualElement el)) return null;

            if (Math.Abs(scale - _rasterScale) > 0.0001f)
            {
                ClearRaster();
                _rasterScale = scale;
            }
            string key = frame.HasValue ? id + "#frame" : id;
            if (_raster.TryGetValue(key, out var hit))
            {
                rect = hit.rect;
                return hit.bmp;
            }

            RectangleF r = frame ?? RectangleF.Inflate(el.Bounds, Pad, Pad);
            int w = Math.Max(1, (int)Math.Ceiling(r.Width * scale)), h = Math.Max(1, (int)Math.Ceiling(r.Height * scale));
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.ScaleTransform(scale, scale);
                g.TranslateTransform(-r.X, -r.Y);
                using ISvgRenderer renderer = SvgRenderer.FromGraphics(g);
                el.RenderElement(renderer);
            }
            // Rechteck exakt auf die Pixelgroesse abstimmen, damit beim Zeichnen nichts verzerrt.
            rect = new RectangleF(r.X, r.Y, w / scale, h / scale);
            _raster[key] = (bmp, rect);
            return bmp;
        }

        private void ClearRaster()
        {
            foreach (var (bmp, _) in _raster.Values) bmp.Dispose();
            _raster.Clear();
        }

        public void Dispose() => ClearRaster();
    }
}
