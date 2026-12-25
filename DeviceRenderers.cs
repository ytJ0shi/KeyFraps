using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace KeyFraps
{
    internal readonly struct DrawColors
    {
        public readonly Color Idle, Active, Border, Accent, Text, Panel;
        public readonly ColorEngine Engine;      // Farbanimation (null = keine)
        public readonly float Shine;             // Glanz-Faktor (1 = 100 %)
        public readonly float OutlineK;          // Kontur-Faktor (1 = bisherige Breite, 0 = aus)
        public readonly System.Collections.Generic.Dictionary<string, PartColorSetting> Parts; // Farben pro Controller-Teil

        public DrawColors(Color idle, Color active, Color border, Color accent, Color text, Color panel,
            ColorEngine engine = null, float shine = 1f, float outlineK = 1f,
            System.Collections.Generic.Dictionary<string, PartColorSetting> parts = null)
        {
            Idle = idle; Active = active; Border = border; Accent = accent; Text = text; Panel = panel;
            Engine = engine; Shine = shine; OutlineK = outlineK; Parts = parts;
        }

        private Color BaseOf(ColorRole r) => r switch
        {
            ColorRole.Idle => Idle,
            ColorRole.Active => Active,
            ColorRole.Border => Border,
            ColorRole.Accent => Accent,
            ColorRole.Text => Text,
            _ => Panel,
        };

        // Farbe einer Rolle fuer ein Element im Bereich area (einfarbig oder Verlauf, je nach Farbanimation).
        public Fill Role(ColorRole role, RectangleF area, float intensity = 0f, int seed = 0)
        {
            Color b = BaseOf(role);
            return Engine == null ? new Fill(b) : Engine.Resolve(role, b, area, intensity, seed);
        }

        // Fuellfarbe eines Controller-/Tablet-Teils zwischen Ruhe- und Aktivfarbe (t = 0..1). Eigene Farben pro Teil
        // ueberschreiben die globalen und werden nicht animiert.
        public Fill Part(string part, float t, RectangleF area)
        {
            ColorRole ri = ColorRole.Idle, ra = ColorRole.Active;
            switch (part)
            {
                case "body": ri = ra = ColorRole.Panel; break;
                case "ls_base": case "rs_base": ra = ColorRole.Idle; break;
                case "ls_cap": case "rs_cap": ri = ColorRole.Accent; break;
            }
            Color bi = BaseOf(ri), ba = BaseOf(ra);
            bool fi = false, fa = false;
            if (Parts != null && Parts.TryGetValue(part, out PartColorSetting ov) && ov != null)
            {
                if (ov.IdleArgb.HasValue) { bi = Color.FromArgb(ov.IdleArgb.Value); fi = true; }
                if (ov.ActiveArgb.HasValue) { ba = Color.FromArgb(ov.ActiveArgb.Value); fa = true; }
            }
            int seed = 0;
            foreach (char ch in part) seed = seed * 31 + ch;
            seed &= 0x7FFFFFFF;
            t = Math.Clamp(t, 0f, 1f);
            Fill a = Engine == null ? new Fill(bi) : Engine.Resolve(ri, bi, area, t, seed, fi);
            if (t <= 0.0005f) return a;
            Fill b = Engine == null ? new Fill(ba) : Engine.Resolve(ra, ba, area, t, seed, fa);
            return Fill.Lerp(a, b, t);
        }

        // Konturstift in Rollenfarbe Rahmen (null, wenn Kontur aus ist). Aufrufer gibt ihn frei.
        public Pen BorderPen(float width, RectangleF area, float fade = 1f)
        {
            width *= OutlineK;
            if (width <= 0.02f) return null;
            using Brush br = Role(ColorRole.Border, area).WithAlphaMul(fade).CreateBrush();
            return new Pen(br, width);
        }

        // Pinsel fuer ein Controller-Teil
        public Brush PartBrush(string part, float t, RectangleF area, float fade = 1f) =>
            Part(part, t, area).WithAlphaMul(fade).CreateBrush();
    }

    // Einfache, austauschbare Platzhalter-Grafiken (reine Vektoren). Alle Koordinaten in der
    // Basis-Leinwand (OverlayForm.BaseFormWidth x BaseFormHeight); die Skalierung macht der Aufrufer.
    internal static class DeviceRenderers
    {
        private static readonly StringFormat Center = new() { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

        #region Touchpad-Zeichnen (PlayStation)
        // Einstellungen (vom Overlay vor dem Zeichnen gesetzt, siehe AppSettings.TouchpadDrawing / TouchpadDrawFadeSeconds).
        public static bool TouchDrawEnabled = true;
        public static float TouchFadeSeconds = 1.5f;

        private sealed class TouchStroke
        {
            public int Id;
            public bool Open; // Finger liegt noch auf
            public readonly System.Collections.Generic.List<(float X, float Y, double T)> Pts = new();
        }

        private const int TouchMaxPoints = 400;      // pro Finger
        private const float TouchMinStep = 0.004f;    // normalisierte Mindestbewegung fuer einen neuen Punkt
        private static readonly System.Diagnostics.Stopwatch TouchClock = System.Diagnostics.Stopwatch.StartNew();
        private static readonly System.Collections.Generic.List<TouchStroke>[] TouchStrokes =
            { new System.Collections.Generic.List<TouchStroke>(), new System.Collections.Generic.List<TouchStroke>() };
        private static readonly object TouchLock = new();

        private static double TouchNow() => TouchClock.ElapsedTicks / (double)System.Diagnostics.Stopwatch.Frequency;

        // True, solange noch Striche sichtbar sind oder ein Finger aufliegt -> Overlay muss weiter neu zeichnen.
        public static bool TouchStrokesActive
        {
            get
            {
                if (!TouchDrawEnabled) return false;
                lock (TouchLock)
                {
                    double now = TouchNow();
                    double fade = Math.Max(0.3f, TouchFadeSeconds);
                    foreach (var list in TouchStrokes)
                    {
                        foreach (TouchStroke s in list)
                        {
                            if (s.Open || (s.Pts.Count > 0 && now - s.Pts[^1].T < fade)) return true;
                        }
                    }
                    return false;
                }
            }
        }

        // Uebernimmt den aktuellen Fingerzustand in die Strichpuffer (wird von den Draw-Methoden pro Frame aufgerufen).
        private static void UpdateTouchStrokes(ControllerState c, bool ps)
        {
            lock (TouchLock)
            {
                if (!ps || !TouchDrawEnabled || !c.Connected)
                {
                    TouchStrokes[0].Clear();
                    TouchStrokes[1].Clear();
                    return;
                }
                double now = TouchNow();
                double fade = Math.Max(0.3f, TouchFadeSeconds);
                for (int f = 0; f < 2; f++)
                {
                    var list = TouchStrokes[f];
                    TouchPoint tp = c.Touch[f];
                    TouchStroke cur = list.Count > 0 && list[^1].Open ? list[^1] : null;
                    if (!tp.Active)
                    {
                        if (cur != null) cur.Open = false; // Finger abgehoben -> Strich beenden
                    }
                    else
                    {
                        if (cur != null && cur.Id != tp.Id) { cur.Open = false; cur = null; } // neue Beruehrung
                        if (cur == null)
                        {
                            cur = new TouchStroke { Id = tp.Id, Open = true };
                            list.Add(cur);
                        }
                        if (cur.Pts.Count > 0)
                        {
                            var last = cur.Pts[^1];
                            float dx = tp.X - last.X, dy = tp.Y - last.Y;
                            if (dx * dx + dy * dy < TouchMinStep * TouchMinStep)
                            {
                                cur.Pts[^1] = (last.X, last.Y, now); // Finger ruht -> Punkt bleibt sichtbar
                                goto expire;
                            }
                        }
                        cur.Pts.Add((tp.X, tp.Y, now));
                    }
                expire:
                    // Abgelaufene Punkte entfernen, Gesamtzahl begrenzen.
                    int total = 0;
                    for (int i = list.Count - 1; i >= 0; i--)
                    {
                        TouchStroke s = list[i];
                        s.Pts.RemoveAll(p => now - p.T >= fade);
                        if (s.Pts.Count == 0 && !s.Open) { list.RemoveAt(i); continue; }
                        total += s.Pts.Count;
                    }
                    while (total > TouchMaxPoints && list.Count > 0)
                    {
                        TouchStroke s = list[0];
                        int drop = Math.Min(s.Pts.Count, total - TouchMaxPoints);
                        s.Pts.RemoveRange(0, drop);
                        total -= drop;
                        if (s.Pts.Count == 0 && !s.Open) list.RemoveAt(0);
                        else if (s.Pts.Count == 0) break;
                    }
                }
            }
        }

        // Touchpad-Flaeche eines Skins: Kontur (Clip) und trapezfoermige Abbildung, damit Striche den schraegen
        // Seiten folgen statt im Begrenzungsrechteck zu liegen. Breiten werden einmal bei 20 % / 75 % Hoehe
        // gemessen (gerade Seiten) und linear fortgesetzt; abgerundete Ecken schneidet der Clip ab.
        private sealed class TouchArea
        {
            public RectangleF R;
            public GraphicsPath Clip;
            private float _l0, _r0, _l1, _r1;
            private const float Y0 = 0.20f, Y1 = 0.75f;

            public static TouchArea From(GraphicsPath path)
            {
                RectangleF r = path.GetBounds();
                if (r.Width <= 0f || r.Height <= 0f) return null;
                var a = new TouchArea { R = r, Clip = path };
                using var bmp = new Bitmap(1, 1);
                using var g = Graphics.FromImage(bmp);
                (float l, float rr) Row(float ny)
                {
                    float y = r.Y + r.Height * ny;
                    using var reg = new Region(path);
                    reg.Intersect(new RectangleF(r.X - 1f, y - 0.25f, r.Width + 2f, 0.5f));
                    RectangleF b = reg.GetBounds(g);
                    return b.Width > 0f ? (b.Left, b.Right) : (r.Left, r.Right);
                }
                (a._l0, a._r0) = Row(Y0);
                (a._l1, a._r1) = Row(Y1);
                return a;
            }

            public PointF Map(float nx, float ny)
            {
                float t = (ny - Y0) / (Y1 - Y0);
                float l = _l0 + (_l1 - _l0) * t, rr = _r0 + (_r1 - _r0) * t;
                return new PointF(l + nx * (rr - l), R.Y + ny * R.Height);
            }
        }

        private static SvgSkin _touchAreaSkin;
        private static TouchArea _touchArea;

        private static TouchArea SkinTouchArea(SvgSkin svg)
        {
            if (!ReferenceEquals(svg, _touchAreaSkin))
            {
                _touchAreaSkin = svg;
                GraphicsPath p = svg.Outline("touchpad_up") ?? svg.Outline("touchpad_down");
                _touchArea = p != null ? TouchArea.From(p) : null;
            }
            return _touchArea;
        }

        // Zeichnet die Striche in das Touchpad-Rechteck r (Basis-Koordinaten); Farbe = Akzent, Deckkraft nach Alter.
        // area (optional): echte Touchpad-Form fuer Clip und Abbildung, sonst Rechteck r.
        private static void DrawTouchStrokes(Graphics g, RectangleF r, DrawColors col, float width, TouchArea area = null, GraphicsPath clip = null)
        {
            if (!TouchDrawEnabled) return;
            lock (TouchLock)
            {
                double now = TouchNow();
                double fade = Math.Max(0.3f, TouchFadeSeconds);
                if (area != null) r = area.R;
                Color accent = col.Role(ColorRole.Accent, r).Solid;
                GraphicsState st = g.Save();
                GraphicsPath shape = area?.Clip ?? clip;
                if (shape != null) g.SetClip(shape, CombineMode.Intersect);
                else g.SetClip(r, CombineMode.Intersect);
                PointF P((float X, float Y, double T) q) => area != null ? area.Map(q.X, q.Y) : new PointF(r.X + q.X * r.Width, r.Y + q.Y * r.Height);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using var pen = new Pen(accent, width) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
                using var dot = new SolidBrush(accent);
                foreach (var list in TouchStrokes)
                {
                    foreach (TouchStroke s in list)
                    {
                        for (int i = 0; i < s.Pts.Count; i++)
                        {
                            var p = s.Pts[i];
                            float a = (float)Math.Clamp(1.0 - (now - p.T) / fade, 0.0, 1.0);
                            if (a <= 0.01f) continue;
                            int alpha = (int)(Math.Min(a, 1f) * accent.A * 0.95f);
                            PointF pp = P(p);
                            if (i == 0)
                            {
                                if (s.Pts.Count == 1)
                                {
                                    dot.Color = Color.FromArgb(alpha, accent);
                                    g.FillEllipse(dot, pp.X - width * 0.6f, pp.Y - width * 0.6f, width * 1.2f, width * 1.2f);
                                }
                                continue;
                            }
                            pen.Color = Color.FromArgb(alpha, accent);
                            g.DrawLine(pen, P(s.Pts[i - 1]), pp);
                        }
                    }
                }
                g.Restore(st);
            }
        }
        #endregion

        #region Controller
        public static void DrawController(Graphics g, ControllerState c, ControllerKind kind, DrawColors col, float stickScale = 1f)
        {
            bool ps = kind == ControllerKind.PlayStation;
            UpdateTouchStrokes(c, ps);
            const float cx = 165f, cy = 150f;
            float fade = c.Connected ? 1f : 0.35f;

            // Koerper: Mittelteil + zwei Griffe (Kontur nur dort zeichnen, wo kein anderer Teil liegt)
            using (var mid = RoundRect(new RectangleF(cx - 105, cy - 55, 210, 100), 38))
            using (var gl = new GraphicsPath())
            using (var gr = new GraphicsPath())
            {
                gl.AddEllipse(cx - 125, cy - 5, 80, 110);
                gr.AddEllipse(cx + 45, cy - 5, 80, 110);
                GraphicsPath[] parts = { mid, gl, gr };
                var bodyArea = new RectangleF(cx - 125, cy - 55, 250, 160);
                using var fill = col.PartBrush("body", 0f, bodyArea, fade);
                using Pen pen = col.BorderPen(1.6f, bodyArea, fade);
                using (var region = new Region(mid))
                {
                    region.Union(gl);
                    region.Union(gr);
                    g.FillRegion(fill, region); // Vereinigung, damit sich die Transparenz nicht doppelt addiert
                }
                for (int i = 0; i < parts.Length && pen != null; i++)
                {
                    GraphicsState st = g.Save();
                    for (int j = 0; j < parts.Length; j++)
                    {
                        if (j != i) g.SetClip(parts[j], CombineMode.Exclude);
                    }
                    g.DrawPath(pen, parts[i]);
                    g.Restore(st);
                }
            }

            // Schultertasten + analoge Trigger
            DrawTrigger(g, new RectangleF(cx - 118, cy - 100, 60, 22), c.LT, "l2", col, fade);
            DrawTrigger(g, new RectangleF(cx + 58, cy - 100, 60, 22), c.RT, "r2", col, fade);
            DrawBumper(g, new RectangleF(cx - 118, cy - 74, 60, 13), c.L1, "l1", col, fade);
            DrawBumper(g, new RectangleF(cx + 58, cy - 74, 60, 13), c.R1, "r1", col, fade);

            PointF ls, rs, dpad, face;
            if (ps)
            {
                dpad = new PointF(cx - 80, cy - 12);
                face = new PointF(cx + 80, cy - 12);
                ls = new PointF(cx - 40, cy + 38);
                rs = new PointF(cx + 40, cy + 38);

                var tp = new RectangleF(cx - 42, cy - 52, 84, 42);
                using var tpPath = RoundRect(tp, 8);
                using var tpBrush = col.PartBrush("touchpad", c.Touchpad ? 1f : 0f, tp, fade);
                using Pen tpPen = col.BorderPen(1.2f, tp, fade);
                g.FillPath(tpBrush, tpPath);
                if (tpPen != null) g.DrawPath(tpPen, tpPath);
                DrawTouchStrokes(g, tp, col, 2f, null, tpPath);
                DrawDot(g, new PointF(cx - 62, cy - 40), 5f, c.Select, "create", col, fade);   // Share/Create
                DrawDot(g, new PointF(cx + 62, cy - 40), 5f, c.Start, "options", col, fade);   // Options
                DrawDot(g, new PointF(cx, cy + 12), 7f, c.Home, "ps", col, fade);              // PS
            }
            else
            {
                ls = new PointF(cx - 80, cy - 18);
                dpad = new PointF(cx - 42, cy + 38);
                face = new PointF(cx + 80, cy - 12);
                rs = new PointF(cx + 42, cy + 38);
                DrawDot(g, new PointF(cx - 20, cy - 18), 6f, c.Select, "create", col, fade);   // View
                DrawDot(g, new PointF(cx + 20, cy - 18), 6f, c.Start, "options", col, fade);    // Menu
                DrawDot(g, new PointF(cx, cy - 44), 9f, c.Home, "ps", col, fade);               // Guide
            }

            DrawStick(g, ls, c.LX, c.LY, c.L3, "ls", col, fade, stickScale);
            DrawStick(g, rs, c.RX, c.RY, c.R3, "rs", col, fade, stickScale);
            DrawDpad(g, dpad, c, col, fade);

            // Face-Buttons (Position fest, Beschriftung je Typ)
            string north = ps ? "△" : "Y", south = ps ? "✕" : "A", west = ps ? "□" : "X", east = ps ? "○" : "B";
            using var font = new Font(ps ? "Segoe UI Symbol" : "Segoe UI", 8f, FontStyle.Bold);
            DrawFace(g, new PointF(face.X, face.Y - 22), 11f, north, c.North, "triangle", col, fade, font);
            DrawFace(g, new PointF(face.X, face.Y + 22), 11f, south, c.South, "cross", col, fade, font);
            DrawFace(g, new PointF(face.X - 22, face.Y), 11f, west, c.West, "square", col, fade, font);
            DrawFace(g, new PointF(face.X + 22, face.Y), 11f, east, c.East, "circle", col, fade, font);

            if (!c.Connected)
            {
                var msgArea = new RectangleF(0, cy + 112, 330, 18);
                using Brush tb = col.Role(ColorRole.Text, msgArea).CreateBrush();
                g.DrawString("Kein Controller verbunden", font, tb, msgArea, Center);
            }
        }

        private static void DrawTrigger(Graphics g, RectangleF r, float value, string part, DrawColors col, float fade)
        {
            using var path = RoundRect(r, 5);
            using var bg = col.PartBrush(part, 0f, r, fade);
            g.FillPath(bg, path);
            if (value > 0.01f)
            {
                var fillRect = new RectangleF(r.X, r.Bottom - r.Height * value, r.Width, r.Height * value);
                GraphicsState st = g.Save();
                g.SetClip(path);
                using var fb = col.PartBrush(part, 1f, r, fade);
                g.FillRectangle(fb, fillRect);
                g.Restore(st);
            }
            using Pen pen = col.BorderPen(1.3f, r, fade);
            if (pen != null) g.DrawPath(pen, path);
        }

        private static void DrawBumper(Graphics g, RectangleF r, bool pressed, string part, DrawColors col, float fade)
        {
            using var path = RoundRect(r, 5);
            using var b = col.PartBrush(part, pressed ? 1f : 0f, r, fade);
            using Pen pen = col.BorderPen(1.3f, r, fade);
            g.FillPath(b, path);
            if (pen != null) g.DrawPath(pen, path);
        }

        private static void DrawDot(Graphics g, PointF p, float r, bool pressed, string part, DrawColors col, float fade)
        {
            var area = new RectangleF(p.X - r, p.Y - r, r * 2, r * 2);
            using var b = col.PartBrush(part, pressed ? 1f : 0f, area, fade);
            using Pen pen = col.BorderPen(1.2f, area, fade);
            g.FillEllipse(b, area);
            if (pen != null) g.DrawEllipse(pen, area);
        }

        private static void DrawFace(Graphics g, PointF p, float r, string label, bool pressed, string part, DrawColors col, float fade, Font font)
        {
            DrawDot(g, p, r, pressed, part, col, fade);
            var lblArea = new RectangleF(p.X - r, p.Y - r, r * 2, r * 2);
            using Brush tb = col.Role(ColorRole.Text, lblArea).WithAlphaMul(fade).CreateBrush();
            g.DrawString(label, font, tb, lblArea, Center);
        }

        // prefix = "ls" / "rs": Teile prefix_base (Grundflaeche) und prefix_cap (Kappe)
        private static void DrawStick(Graphics g, PointF p, float x, float y, bool click, string prefix, DrawColors col, float fade, float stickScale = 1f)
        {
            const float r = 22f;
            var area = new RectangleF(p.X - r, p.Y - r, r * 2, r * 2);
            using var bg = col.PartBrush(prefix + "_base", 0f, area, fade);
            g.FillEllipse(bg, area);
            // Klick: Kontur in Aktivfarbe (staerker), sonst Rahmenfarbe
            if (click)
            {
                using var ab = col.PartBrush(prefix + "_cap", 1f, area, fade);
                using var apen = new Pen(ab, 2.4f);
                g.DrawEllipse(apen, area);
            }
            else
            {
                using Pen pen = col.BorderPen(1.3f, area, fade);
                if (pen != null) g.DrawEllipse(pen, area);
            }

            float len = MathF.Sqrt(x * x + y * y);
            if (len > 1f) { x /= len; y /= len; }
            float reach = Math.Min(r, r * 0.55f * stickScale); // Ausschlag begrenzen
            var k = new PointF(p.X + x * reach, p.Y + y * reach);
            using var kb = col.PartBrush(prefix + "_cap", click ? 1f : 0f, new RectangleF(k.X - 9, k.Y - 9, 18, 18), fade);
            g.FillEllipse(kb, k.X - 9, k.Y - 9, 18, 18);
        }

        private static void DrawDpad(Graphics g, PointF p, ControllerState c, DrawColors col, float fade)
        {
            const float a = 8f, l = 17f;
            void Arm(RectangleF r, bool on, string part)
            {
                using var b = col.PartBrush(part, on ? 1f : 0f, r, fade);
                using Pen pen = col.BorderPen(1.2f, r, fade);
                g.FillRectangle(b, r);
                if (pen != null) g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
            }
            Arm(new RectangleF(p.X - a, p.Y - l, a * 2, l - a + 1), c.Up, "dpad_up");
            Arm(new RectangleF(p.X - a, p.Y + a - 1, a * 2, l - a + 1), c.Down, "dpad_down");
            Arm(new RectangleF(p.X - l, p.Y - a, l - a + 1, a * 2), c.Left, "dpad_left");
            Arm(new RectangleF(p.X + a - 1, p.Y - a, l - a + 1, a * 2), c.Right, "dpad_right");
        }
        #endregion

        #region Tablet
        // Ersetzt den Mauskreis: Tablet-Flaeche mit dem Stift-Punkt an der Stiftposition (relativ zur Flaeche).
        public static void DrawTablet(Graphics g, TabletState t, PointF center, DrawColors col)
        {
            const float maxW = 150f, maxH = 105f;
            float aspect = t.Present ? t.Aspect : 1.5f;
            float w = maxW, h = w / aspect;
            if (h > maxH) { h = maxH; w = h * aspect; }
            var area = new RectangleF(center.X - w / 2f, center.Y - h / 2f, w, h);
            RectangleF bezel = RectangleF.Inflate(area, 9f, 9f);

            using (var bp = RoundRect(bezel, 10))
            {
                using Brush bb = col.Role(ColorRole.Panel, bezel).CreateBrush();
                using Pen pen = col.BorderPen(1.6f, bezel);
                g.FillPath(bb, bp);
                if (pen != null) g.DrawPath(pen, bp);
            }
            using (Brush ab = col.Role(ColorRole.Idle, area).WithAlphaAdd(40).CreateBrush())
            using (var pen = new Pen(Color.FromArgb((int)(120 * col.OutlineK), col.Border), 1f))
            {
                g.FillRectangle(ab, area);
                if (col.OutlineK > 0.02f) g.DrawRectangle(pen, area.X, area.Y, area.Width, area.Height);
            }

            // Stift-Tasten / Radierer unter der Flaeche
            float by = bezel.Bottom - 5f;
            DrawDot(g, new PointF(bezel.X + 14, by), 3.5f, t.Barrel, "btn_barrel", col, 1f);
            DrawDot(g, new PointF(bezel.X + 26, by), 3.5f, t.Barrel2, "btn_barrel2", col, 1f);
            DrawDot(g, new PointF(bezel.X + 38, by), 3.5f, t.Eraser, "btn_eraser", col, 1f);

            if (!t.Present)
            {
                using Brush tb = col.Role(ColorRole.Text, area).CreateBrush();
                using var font = new Font("Segoe UI", 8f);
                g.DrawString("Kein Tablet erkannt", font, tb, area, Center);
                return;
            }

            if (t.InRange)
            {
                float px = area.X + t.X * area.Width;
                float py = area.Y + t.Y * area.Height;
                Color accent = col.Role(ColorRole.Accent, new RectangleF(px - 10, py - 10, 20, 20)).Solid;
                if (t.Touching)
                {
                    float r = 3f + t.Pressure * 7f;
                    int alpha = (int)(110 + 145 * Math.Clamp(t.Pressure, 0f, 1f));
                    using var b = new SolidBrush(Color.FromArgb(alpha, accent));
                    g.FillEllipse(b, px - r, py - r, r * 2, r * 2);
                }
                else
                {
                    using var pen = new Pen(Color.FromArgb(200, accent), 1.6f);
                    g.DrawEllipse(pen, px - 5f, py - 5f, 10f, 10f);
                }
            }
        }
        #endregion

        #region Skins (SVG)
        private static readonly string[] LayerSuffixes = { "_up", "_down", "_fill", "_shine", "_edge", "_glyph" };

        // Teil-Name ohne Ebenen-Suffix ("cross_glyph" -> "cross"); "ls_travel" u. Ae. -> null (keine Ebene).
        private static string PartOf(string id)
        {
            foreach (string suf in LayerSuffixes)
            {
                if (id.EndsWith(suf, StringComparison.Ordinal)) return id[..^suf.Length];
            }
            return null;
        }

        // Zeichnet die Ebenen eines Teils: Grundform (up/down ueberblendet), Fuellstand, Glanz, Kontur, Symbol.
        // offset verschiebt das ganze Teil (Stick-Kappen), fill = Fuellstand 0..1 von unten (Trigger).
        // Die Farbe kommt aus col.Part (Ruhe/Aktiv/Eigenfarbe/Animation); tint ist nur noch die Standardfarbe des Aufrufers.
        private static void DrawPart(Graphics g, SkinGraphics skin, SvgSkin svg, string part, float scale, float t,
            Color tint, DrawColors col, float fade, PointF offset = default, float fill = 0f)
        {
            Bitmap up = svg.Get(part + "_up", scale, out RectangleF rUp);
            Bitmap down = svg.Get(part + "_down", scale, out RectangleF rDown);
            if (up == null && down != null)
            {
                up = down; rUp = rDown; down = null; t = 0f;
            }
            RectangleF area = Offset(rUp, offset);
            Fill tintFill = col.Part(part, t, area);
            if (up != null)
            {
                // up und down haben eigene Bounds; nur bei gleichem Ausschnitt kann ueberblendet werden.
                bool same = down != null && rDown == rUp;
                if (same)
                {
                    skin.DrawLayerFill(g, up, down, t, Offset(rUp, offset), tintFill, fade);
                }
                else if (down != null && t >= 0.5f)
                {
                    skin.DrawLayerFill(g, down, null, 0f, Offset(rDown, offset), tintFill, fade);
                }
                else
                {
                    skin.DrawLayerFill(g, up, null, 0f, Offset(rUp, offset), tintFill, fade);
                }
            }

            if (fill > 0.01f)
            {
                Bitmap fb = svg.Get(part + "_fill", scale, out RectangleF rFill);
                if (fb != null)
                {
                    RectangleF shape = svg.Bounds(part + "_fill");
                    float h = shape.Height * Math.Clamp(fill, 0f, 1f);
                    GraphicsState st = g.Save();
                    g.SetClip(new RectangleF(rFill.X, shape.Bottom - h, rFill.Width, rFill.Bottom - (shape.Bottom - h)), CombineMode.Intersect);
                    skin.DrawLayerFill(g, fb, null, 0f, Offset(rFill, offset), col.Part(part, 1f, area), fade);
                    g.Restore(st);
                }
            }

            // Glanz ist nicht eingefaerbt, folgt aber der Deckkraft des Teils (und der Glanz-Einstellung).
            Bitmap shine = svg.Get(part + "_shine", scale, out RectangleF rShine);
            if (shine != null)
            {
                skin.DrawLayer(g, shine, null, 0f, Offset(rShine, offset), Color.FromArgb(tintFill.Solid.A, Color.White), fade * col.Shine);
            }
            Bitmap edge = svg.Get(part + "_edge", scale, out RectangleF rEdge);
            if (edge != null && col.OutlineK > 0.02f)
            {
                skin.DrawLayerFill(g, edge, null, 0f, Offset(rEdge, offset), col.Role(ColorRole.Border, area), fade * Math.Min(col.OutlineK, 2f));
            }
            Bitmap glyph = svg.Get(part + "_glyph", scale, out RectangleF rGlyph);
            if (glyph != null)
            {
                skin.DrawLayer(g, glyph, null, 0f, Offset(rGlyph, offset), col.Text, fade);
            }
        }

        private static RectangleF Offset(RectangleF r, PointF o) => new(r.X + o.X, r.Y + o.Y, r.Width, r.Height);

        // PS5-Controller aus ps5.svg (ViewBox = Basis-Leinwand 330x290, Koordinaten 1:1).
        public static void DrawControllerSkin(Graphics g, SkinGraphics skin, ControllerState c, DrawColors col, float scale, float stickScale = 1f)
        {
            SvgSkin svg = skin.Controller;
            float fade = c.Connected ? 1f : 0.35f;
            var drawn = new System.Collections.Generic.HashSet<string>();
            UpdateTouchStrokes(c, true);

            foreach (string id in svg.Order)
            {
                string part = PartOf(id);
                if (part == null || !drawn.Add(part)) continue;

                switch (part)
                {
                    case "body":
                        DrawPart(g, skin, svg, part, scale, 0f, col.Panel, col, fade);
                        break;
                    case "ls_base":
                    case "rs_base":
                        DrawPart(g, skin, svg, part, scale, 0f, col.Idle, col, fade);
                        break;
                    case "ls_cap":
                    case "rs_cap":
                    {
                        bool left = part == "ls_cap";
                        float x = left ? c.LX : c.RX, y = left ? c.LY : c.RY;
                        bool click = left ? c.L3 : c.R3;
                        float len = MathF.Sqrt(x * x + y * y);
                        if (len > 1f) { x /= len; y /= len; }
                        float travel = svg.Bounds(left ? "ls_travel" : "rs_travel").Width / 2f * stickScale;
                        DrawPart(g, skin, svg, part, scale, click ? 1f : 0f, click ? col.Active : col.Accent, col, fade, new PointF(x * travel, y * travel));
                        break;
                    }
                    case "l2":
                    case "r2":
                    {
                        float v = Math.Clamp(part == "l2" ? c.LT : c.RT, 0f, 1f);
                        DrawPart(g, skin, svg, part, scale, v, Lerp(col.Idle, col.Active, v), col, fade, default, v);
                        break;
                    }
                    case "touchpad":
                    {
                        DrawPart(g, skin, svg, part, scale, c.Touchpad ? 1f : 0f, c.Touchpad ? col.Active : col.Idle, col, fade);
                        RectangleF tpb = svg.Bounds("touchpad_up");
                        if (tpb.Width <= 0f) tpb = svg.Bounds("touchpad_down");
                        if (tpb.Width > 0f && tpb.Height > 0f) DrawTouchStrokes(g, tpb, col, 2.6f, SkinTouchArea(svg));
                        break;
                    }
                    default:
                    {
                        bool on = ButtonState(c, part);
                        DrawPart(g, skin, svg, part, scale, on ? 1f : 0f, on ? col.Active : col.Idle, col, fade);
                        break;
                    }
                }
            }

            if (!c.Connected)
            {
                var msgArea = new RectangleF(0, 262, 330, 18);
                using Brush tb = col.Role(ColorRole.Text, msgArea).CreateBrush();
                using var font = new Font("Segoe UI", 8f, FontStyle.Bold);
                g.DrawString("Kein Controller verbunden", font, tb, msgArea, Center);
            }
        }

        private static bool ButtonState(ControllerState c, string part) => part switch
        {
            "cross" => c.South,
            "circle" => c.East,
            "square" => c.West,
            "triangle" => c.North,
            "dpad_up" => c.Up,
            "dpad_down" => c.Down,
            "dpad_left" => c.Left,
            "dpad_right" => c.Right,
            "l1" => c.L1,
            "r1" => c.R1,
            "create" => c.Select,
            "options" => c.Start,
            "ps" => c.Home,
            "touchpad" => c.Touchpad,
            _ => false,
        };

        // Tablet aus tablet.svg: Rahmen per 9-Slice um die aktive Flaeche gestreckt, Deko/Tasten an der
        // naechsten Ecke verankert (unskaliert), Stift-Cursor aus pen_cursor.svg.
        public static void DrawTabletSkin(Graphics g, SkinGraphics skin, TabletState t, PointF center, DrawColors col, float scale)
        {
            SvgSkin svg = skin.Tablet;
            RectangleF vb = svg.ViewBox;
            RectangleF refArea = svg.Bounds("active_area");

            const float maxW = 150f, maxH = 105f;
            float aspect = t.Present ? t.Aspect : 1.5f;
            float w = maxW, h = w / aspect;
            if (h > maxH) { h = maxH; w = h * aspect; }
            var area = new RectangleF(center.X - w / 2f, center.Y - h / 2f, w, h);

            // Raender des Rahmens = Abstand der aktiven Flaeche zur ViewBox.
            float ml = refArea.Left - vb.Left, mt = refArea.Top - vb.Top, mr = vb.Right - refArea.Right, mb = vb.Bottom - refArea.Bottom;
            var bezel = RectangleF.FromLTRB(area.Left - ml, area.Top - mt, area.Right + mr, area.Bottom + mb);

            // Abbildung ViewBox -> Ziel (Ecken 1:1, Mitte gestreckt).
            PointF Map(float x, float y) => new(
                bezel.X + SkinGraphics.MapSlice(x - vb.X, vb.Width, ml, mr, bezel.Width, 1f),
                bezel.Y + SkinGraphics.MapSlice(y - vb.Y, vb.Height, mt, mb, bezel.Height, 1f));

            DrawSliced(g, skin, svg, "bezel_up", scale, vb, bezel, ml, mt, mr, mb, col.Role(ColorRole.Panel, bezel));
            DrawSliced(g, skin, svg, "bezel_shine", scale, vb, bezel, ml, mt, mr, mb, new Fill(Color.FromArgb(col.Panel.A, Color.White)), col.Shine);
            if (col.OutlineK > 0.02f)
            {
                DrawSliced(g, skin, svg, "bezel_edge", scale, vb, bezel, ml, mt, mr, mb, col.Role(ColorRole.Border, bezel), Math.Min(col.OutlineK, 2f));
            }

            Bitmap ab = svg.Get("active_area", scale, out RectangleF ar);
            if (ab != null)
            {
                PointF p0 = Map(ar.Left, ar.Top), p1 = Map(ar.Right, ar.Bottom);
                var dst = RectangleF.FromLTRB(p0.X, p0.Y, p1.X, p1.Y);
                skin.DrawLayerFill(g, ab, null, 0f, dst, col.Role(ColorRole.Idle, dst).WithAlphaAdd(40));
            }

            // Unskalierte Teile: Position relativ zur naechsten Ecke des Rahmens.
            PointF Anchor(RectangleF r)
            {
                float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
                float dx = cx < vb.X + vb.Width / 2f ? bezel.Left - vb.Left : bezel.Right - vb.Right;
                float dy = cy < vb.Y + vb.Height / 2f ? bezel.Top - vb.Top : bezel.Bottom - vb.Bottom;
                return new PointF(dx, dy);
            }
            foreach (string id in svg.Order)
            {
                if (!id.StartsWith("deco_", StringComparison.Ordinal)) continue;
                Bitmap db = svg.Get(id, scale, out RectangleF dr);
                RectangleF dd = Offset(dr, Anchor(svg.Bounds(id)));
                skin.DrawLayerFill(g, db, null, 0f, dd, col.Role(ColorRole.Panel, dd));
            }
            foreach (var (name, on) in new[] { ("btn_barrel", t.Barrel), ("btn_barrel2", t.Barrel2), ("btn_eraser", t.Eraser) })
            {
                string anchorId = svg.Has(name + "_up") ? name + "_up" : name + "_down";
                if (!svg.Has(anchorId)) continue;
                DrawPart(g, skin, svg, name, scale, on ? 1f : 0f, on ? col.Active : col.Idle, col, 1f, Anchor(svg.Bounds(anchorId)));
            }

            if (!t.Present)
            {
                using Brush tb = col.Role(ColorRole.Text, area).CreateBrush();
                using var font = new Font("Segoe UI", 8f);
                g.DrawString("Kein Tablet erkannt", font, tb, area, Center);
                return;
            }

            if (t.InRange)
            {
                var pen = new PointF(area.X + t.X * area.Width, area.Y + t.Y * area.Height);
                if (skin.PenCursor != null)
                {
                    DrawPenCursor(g, skin, t, pen, col, scale);
                }
            }
        }

        private static void DrawSliced(Graphics g, SkinGraphics skin, SvgSkin svg, string id, float scale, RectangleF vb,
            RectangleF dest, float ml, float mt, float mr, float mb, Fill tint, float alphaMul = 1f)
        {
            if (!svg.Has(id)) return;
            dest = RectangleF.Inflate(dest, SkinGraphics.SlicePad, SkinGraphics.SlicePad);
            int pw = Math.Max(1, (int)Math.Round(dest.Width * scale)), ph = Math.Max(1, (int)Math.Round(dest.Height * scale));
            Bitmap sliced = skin.Sliced(svg, id, scale, vb, pw, ph, ml, mt, mr, mb);
            skin.DrawLayerFill(g, sliced, null, 0f, dest, tint, alphaMul);
        }

        // Stift-Cursor: ViewBox-Mitte = Spitze; 1 SVG-Einheit = 0.5 Basis-Einheiten (40er ViewBox ~ 20 Einheiten).
        private static void DrawPenCursor(Graphics g, SkinGraphics skin, TabletState t, PointF pen, DrawColors col, float scale)
        {
            SvgSkin svg = skin.PenCursor;
            RectangleF vb = svg.ViewBox;
            var hot = new PointF(vb.X + vb.Width / 2f, vb.Y + vb.Height / 2f);
            const float unit = 0.5f;
            Color accent = col.Role(ColorRole.Accent, new RectangleF(pen.X - 10f, pen.Y - 10f, 20f, 20f)).Solid;

            RectangleF Place(RectangleF r, float f) => new(
                pen.X + (r.X - hot.X) * unit * f, pen.Y + (r.Y - hot.Y) * unit * f, r.Width * unit * f, r.Height * unit * f);

            // Neigung: Form zeigt nach +X und wird in Neigungsrichtung gedreht, Laenge ~ Staerke.
            float tilt = MathF.Sqrt(t.TiltX * t.TiltX + t.TiltY * t.TiltY);
            Bitmap tb = svg.Get("cursor_tilt", scale * unit, out RectangleF tr);
            if (tb != null && tilt > 0.05f)
            {
                GraphicsState st = g.Save();
                g.TranslateTransform(pen.X, pen.Y);
                g.RotateTransform(MathF.Atan2(t.TiltY, t.TiltX) * 180f / MathF.PI);
                g.ScaleTransform(Math.Min(1f, tilt), 1f);
                g.TranslateTransform(-pen.X, -pen.Y);
                skin.DrawLayer(g, tb, null, 0f, Place(tr, 1f), accent, 0.8f);
                g.Restore(st);
            }

            if (t.Touching)
            {
                float p = Math.Clamp(t.Pressure, 0f, 1f);
                float f = 0.3f + 0.7f * p, a = 0.45f + 0.55f * p;
                Bitmap cb = svg.Get("cursor_touch", scale * unit, out RectangleF cr);
                skin.DrawLayer(g, cb, null, 0f, Place(cr, f), accent, a);
                Bitmap sb = svg.Get("cursor_touch_shine", scale * unit, out RectangleF sr);
                skin.DrawLayer(g, sb, null, 0f, Place(sr, f), Color.FromArgb(accent.A, Color.White), a * col.Shine);
            }
            else
            {
                Bitmap hb = svg.Get("cursor_hover", scale * unit, out RectangleF hr);
                skin.DrawLayer(g, hb, null, 0f, Place(hr, 1f), accent, 0.8f);
            }
        }

        private static Color Lerp(Color a, Color b, float t)
        {
            t = Math.Clamp(t, 0f, 1f);
            return Color.FromArgb(
                (int)(a.A + (b.A - a.A) * t),
                (int)(a.R + (b.R - a.R) * t),
                (int)(a.G + (b.G - a.G) * t),
                (int)(a.B + (b.B - a.B) * t));
        }
        #endregion

        private static Color Alpha(Color c, float f) => Color.FromArgb((int)(c.A * f), c);

        private static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            var path = new GraphicsPath();
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
