using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace KeyFraps.Ui
{
    internal static class Measure
    {
        private static readonly Bitmap Dummy = new(1, 1);

        // Messergebnisse werden gemerkt (Text+Schrift+Breite): wird beim Layout/Zeichnen/Mausbewegen sehr oft gefragt.
        private static readonly Dictionary<(string, Font, int), SizeF> Cache = new();

        public static SizeF Text(string s, Font f, float width = 100000f)
        {
            var key = (s ?? "", f, (int)width);
            if (Cache.TryGetValue(key, out SizeF cached)) return cached;
            using Graphics g = Graphics.FromImage(Dummy);
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            SizeF size = g.MeasureString(key.Item1, f, key.Item3, StringFormat.GenericTypographic);
            if (Cache.Count >= 4096) Cache.Clear();
            Cache[key] = size;
            return size;
        }
    }

    internal sealed class UiText : UiControl
    {
        public string Value { get; set; } = "";
        public float FontSize { get; set; } = 12f;
        public Color Color { get; set; } = Theme.TextDim;
        public bool Mono { get; set; }
        public FontStyle Style { get; set; } = FontStyle.Regular;

        public override float LogicalHeight(float w)
        {
            Font f = Mono ? Theme.Mono(FontSize, Style) : Theme.Ui(FontSize, Style);
            return Math.Max(FontSize * 1.4f, Measure.Text(Value, f, Math.Max(10, w)).Height + 2);
        }

        protected override void Draw(Graphics g, float w, float h)
        {
            g.DrawString(Value, Mono ? Theme.Mono(FontSize, Style) : Theme.Ui(FontSize, Style), Theme.Brush(Color), new RectangleF(0, 0, w, h), Theme.Wrap);
        }
    }

    internal sealed class ValueRow : UiControl
    {
        public string Label { get; set; } = "";
        public string Value { get; set; } = "";
        public override float LogicalHeight(float w) => 28f;

        protected override void Draw(Graphics g, float w, float h)
        {
            Theme.Text_(g, Label, Theme.Ui(14f), Theme.TextSecondary, new RectangleF(0, 0, w / 2, h), Theme.Left);
            Theme.Text_(g, Value, Theme.Mono(14f, FontStyle.Bold), Theme.Text, new RectangleF(w / 2, 0, w / 2, h), Theme.Right);
        }
    }

    internal sealed class DividerLine : UiControl
    {
        public override float LogicalHeight(float w) => 1f;

        protected override void Draw(Graphics g, float w, float h)
        {
            g.FillRectangle(Theme.Brush(Theme.Divider), 0, 0, w, 1);
        }
    }

    internal sealed class Spacer : UiControl
    {
        public float Height_ { get; set; } = 8f;
        public override float LogicalHeight(float w) => Height_;
        protected override void Draw(Graphics g, float w, float h) { }
    }

    #region Slider
    internal sealed class SliderRow : UiControl
    {
        private readonly Tween _halo;
        private readonly Tween _disp;   // angezeigter Anteil 0..1 (gleitet bei Klick/Tasten)
        private bool _drag;
        private double _value;

        public string Label { get; set; } = "";
        public double Min { get; set; }
        public double Max { get; set; } = 100;
        public double Step { get; set; } = 1;
        public Func<double, string> Format { get; set; } = v => v.ToString("0");
        public Theme.GradientKind Kind { get; set; } = Theme.GradientKind.Accent;
        public event Action<double> ValueChanged;

        public SliderRow()
        {
            TabStop = true;
            _halo = NewTween(5f);
            _disp = NewTween(0f);
        }

        public double Value
        {
            get => _value;
            set
            {
                double v = Math.Clamp(value, Min, Max);
                // Gleichen Wert waehrend eines Gleitens nicht abwuergen (Rueckschreiben aus ValueChanged).
                if (v == _value && _disp.Running) { Invalidate(); return; }
                _value = v;
                _disp.Set(Frac); // aus Code: sofort springen
                Invalidate();
            }
        }

        public override float LogicalHeight(float w) => 64f;

        private float Frac => Max <= Min ? 0f : (float)((_value - Min) / (Max - Min));
        private float ShownFrac => _disp.Running ? _disp.Value : Frac;

        protected override void Draw(Graphics g, float w, float h)
        {
            Theme.Text_(g, Label, Theme.Ui(14f), Theme.TextSecondary, new RectangleF(0, 0, w * 0.65f, 20), Theme.Left);
            Theme.Text_(g, Format(_value), Theme.Mono(14f, FontStyle.Bold), Theme.Text, new RectangleF(w * 0.5f, 0, w * 0.5f, 20), Theme.Right);

            // Daumen-Mittelpunkt hat 17 px Abstand zum Rand, damit der Halo (bis 17 px Radius) nie abgeschnitten wird.
            const float pad = 17f, cy = 45f;
            float thumbX = pad + ShownFrac * (w - 2 * pad);
            Theme.FillRound(g, new RectangleF(8, cy - 4, w - 16, 8), 4f, Theme.Track);
            (Color a, Color b) = Theme.Gradient(Kind);
            Theme.FillRoundGradient(g, new RectangleF(8, cy - 4, Math.Max(8f, thumbX - 8f), 8), 4f, a, b);

            float ring = 9f + _halo.Value;
            g.FillEllipse(Theme.Brush(Color.FromArgb(56, Theme.AccentSolid)), thumbX - ring, cy - ring, ring * 2, ring * 2);
            g.FillEllipse(Theme.Brush(Color.White), thumbX - 9, cy - 9, 18, 18);
            if (ShowFocus) Theme.StrokeRound(g, new RectangleF(thumbX - 15, cy - 15, 30, 30), 15f, Theme.AccentSolid, 2f);
        }

        private void SetFromX(int px, bool glide)
        {
            float w = Width / K, x = px / K;
            double t = Math.Clamp((x - 17f) / (w - 34f), 0f, 1f);
            Commit(Min + t * (Max - Min), glide);
        }

        // glide=false: Daumen folgt 1:1 (Ziehen); sonst gleitet er zum neuen Wert.
        private void Commit(double v, bool glide = true)
        {
            v = Step > 0 ? Math.Round(v / Step) * Step : v;
            v = Math.Clamp(v, Min, Max);
            if (Math.Abs(v - _value) < 1e-9) return;
            _value = v;
            if (glide) _disp.Go(Frac, Motion.State, Ease.Smooth);
            else _disp.Set(Frac);
            Kick();
            ValueChanged?.Invoke(_value);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Focus();
            _drag = true;
            _halo.Go(8f, Motion.Hover);
            Kick();
            SetFromX(e.X, true); // Klick auf die Spur: gleiten
        }

        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (_drag) SetFromX(e.X, false); }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            _drag = false;
            _halo.Go(5f, Motion.State);
            Kick();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (Focused)
            {
                Commit(_value + Math.Sign(e.Delta) * Step);
                if (e is HandledMouseEventArgs h) h.Handled = true;
                return;
            }
            base.OnMouseWheel(e);
        }

        protected override bool IsInputKey(Keys k) => k is Keys.Left or Keys.Right or Keys.Up or Keys.Down || base.IsInputKey(k);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            double big = Step * 10;
            switch (e.KeyCode)
            {
                case Keys.Left: case Keys.Down: Commit(_value - Step); e.Handled = true; break;
                case Keys.Right: case Keys.Up: Commit(_value + Step); e.Handled = true; break;
                case Keys.PageDown: Commit(_value - big); e.Handled = true; break;
                case Keys.PageUp: Commit(_value + big); e.Handled = true; break;
                case Keys.Home: Commit(Min); e.Handled = true; break;
                case Keys.End: Commit(Max); e.Handled = true; break;
            }
        }
    }
    #endregion

    #region Toggle
    internal sealed class ToggleRow : UiControl
    {
        private readonly Tween _t;
        private bool _checked;

        public string Title { get; set; } = "";
        public string Hint { get; set; } = "";
        public event Action<bool> CheckedChanged;

        public ToggleRow()
        {
            TabStop = true;
            _t = NewTween(0f);
            Cursor = Cursors.Hand;
        }

        public bool Checked
        {
            get => _checked;
            set { if (_checked != value) { _checked = value; _t.Set(value ? 1f : 0f); } Invalidate(); }
        }

        private float TitleH(float w) => Math.Max(22f, Measure.Text(Title, Theme.Ui(15f), Math.Max(10f, w - 44 - 16)).Height + 4f);

        public override float LogicalHeight(float w) =>
            string.IsNullOrEmpty(Hint) ? Math.Max(30f, TitleH(w) + 8f) : TitleH(w) + 24f;

        protected override void Draw(Graphics g, float w, float h)
        {
            float a = Enabled ? 1f : 0.45f;
            float textW = w - 44 - 16;
            float th = TitleH(w);
            g.DrawString(Title, Theme.Ui(15f), Theme.Brush(Theme.WithAlpha(Theme.Text, (int)(255 * a))), new RectangleF(0, string.IsNullOrEmpty(Hint) ? (h - th) / 2f + 2f : 2f, textW, th), Theme.Wrap);
            if (!string.IsNullOrEmpty(Hint))
            {
                Theme.Text_(g, Hint, Theme.Ui(12f), Theme.WithAlpha(Theme.TextDim, (int)(255 * a)), new RectangleF(0, th + 2, textW, 18), Theme.Left);
            }

            float t = Math.Clamp(_t.Value, 0f, 1f);
            var track = new RectangleF(w - 44, (h - 26) / 2f, 44, 26);
            Theme.FillRound(g, track, 13f, Theme.WithAlpha(Theme.Off, (int)(255 * a)));
            if (t > 0.01f)
            {
                Theme.FillRoundGradient(g, track, 13f, Theme.WithAlpha(Theme.Accent1, (int)(255 * t * a)), Theme.WithAlpha(Theme.Accent2, (int)(255 * t * a)));
            }
            float knobX = track.X + 3f + _t.Value * 18f;
            SolidBrush kb = Theme.Brush(Theme.WithAlpha(Theme.Lerp(Theme.TextDim, Color.White, t), (int)(255 * a)));
            g.FillEllipse(kb, knobX, track.Y + 3f, 20, 20);
            if (ShowFocus) Theme.StrokeRound(g, RectangleF.Inflate(track, 3, 3), 16f, Theme.AccentSolid, 2f);
        }

        private void Flip()
        {
            // Nur Nutzer-Eingabe animiert; der Setter (aus Code) springt.
            _checked = !_checked;
            _t.Go(_checked ? 1f : 0f, Motion.State, Ease.OutBack);
            Kick();
            CheckedChanged?.Invoke(_checked);
        }

        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) { Focus(); Flip(); } }
        protected override bool IsInputKey(Keys k) => k is Keys.Space or Keys.Enter || base.IsInputKey(k);
        protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode is Keys.Space or Keys.Enter) { Flip(); e.Handled = true; } }
    }
    #endregion

    #region Farbe
    internal sealed class ColorRow : UiControl
    {
        private readonly Tween _hover;
        private readonly Tween _selT;
        private bool _selected;
        private static int _userClick; // >0 waehrend ein Klick-Handler laeuft: Selected darf dann ueberblenden

        public string Label { get; set; } = "";
        public Color Color { get; set; } = Color.White;

        public bool Selected
        {
            get => _selected;
            set
            {
                if (_selected == value) { Invalidate(); return; }
                _selected = value;
                if (_userClick > 0) _selT.Go(value ? 1f : 0f, Motion.State, Ease.Smooth); // durch Nutzerklick ausgeloest
                else _selT.Set(value ? 1f : 0f);                                           // aus Code: springen
                Kick();
            }
        }

        public new event EventHandler Click;

        public ColorRow()
        {
            TabStop = true;
            Cursor = Cursors.Hand;
            _hover = NewTween(0f);
            _selT = NewTween(0f);
        }

        private void FireClick()
        {
            _userClick++;
            try { Click?.Invoke(this, EventArgs.Empty); }
            finally { _userClick--; }
        }

        public override float LogicalHeight(float w) => 58f;

        protected override void Draw(Graphics g, float w, float h)
        {
            var r = new RectangleF(0, 0, w, h);
            Theme.FillRound(g, r, 18f, Theme.Lerp(Theme.Field, Theme.Lerp(Theme.Field, Theme.CardHover, 0.6f), _hover.Value));
            if (_selT.Value > 0.01f) Theme.StrokeRound(g, RectangleF.Inflate(r, -1f, -1f), 17f, Theme.WithAlpha(Theme.AccentSolid, (int)(255 * _selT.Value)), 1.5f);
            int da = Enabled ? 255 : 100; // deaktiviert: abgeblendet
            Theme.FillRound(g, new RectangleF(14, 12, 34, 34), 12f, Color.FromArgb(da, Color));
            Theme.Text_(g, Label, Theme.Ui(15f), Theme.WithAlpha(Theme.Text, da), new RectangleF(62, 0, w - 62 - 100, h), Theme.Left);
            Theme.Text_(g, "#" + (Color.ToArgb() & 0xFFFFFF).ToString("X6"), Theme.Mono(12f), Theme.WithAlpha(Theme.TextDim, da), new RectangleF(w - 100 - 14, 0, 100, h), Theme.Right);
            FocusRing(g, r, 18f);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover.Go(1f, Motion.Hover, Ease.Smooth); Kick(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover.Go(0f, Motion.Hover, Ease.Smooth); Kick(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) { Focus(); FireClick(); } }
        protected override bool IsInputKey(Keys k) => k is Keys.Space or Keys.Enter || base.IsInputKey(k);
        protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode is Keys.Space or Keys.Enter) { FireClick(); e.Handled = true; } }
    }

    internal sealed class SwatchPresets : UiControl
    {
        public static readonly Color[] Presets =
        {
            ColorTranslator.FromHtml("#6C5CF5"), ColorTranslator.FromHtml("#A66FF2"), ColorTranslator.FromHtml("#FF7A3D"),
            ColorTranslator.FromHtml("#FFB531"), ColorTranslator.FromHtml("#2CC98A"), ColorTranslator.FromHtml("#3FA9F5"),
        };

        public event Action<Color> Chosen;
        public event Action CustomClicked;

        private readonly Tween[] _hov = new Tween[Presets.Length + 1];
        private int _hotIdx = -1;

        public SwatchPresets()
        {
            Cursor = Cursors.Hand;
            for (int i = 0; i < _hov.Length; i++) _hov[i] = NewTween(0f);
        }

        public override float LogicalHeight(float w) => 30f;

        private RectangleF Cell(int i) => new(i * 34f, 2, 26, 26);

        protected override void Draw(Graphics g, float w, float h)
        {
            for (int i = 0; i < Presets.Length; i++)
            {
                float t = _hov[i].Value;
                SolidBrush b = Theme.Brush(Presets[i]);
                g.FillEllipse(b, RectangleF.Inflate(Cell(i), 0.8f * t, 0.8f * t)); // Hover: leichtes Anheben
                if (t > 0.01f)
                {
                    using var ring = new Pen(Theme.WithAlpha(Color.White, (int)(150 * t)), 1.2f);
                    g.DrawEllipse(ring, RectangleF.Inflate(Cell(i), 1.8f * t, 1.8f * t));
                }
            }
            float pt = _hov[Presets.Length].Value;
            RectangleF plus = RectangleF.Inflate(Cell(Presets.Length), 0.8f * pt, 0.8f * pt);
            using var pen = new Pen(Theme.Lerp(Theme.TextFaint, Theme.TextDim, pt), 1.5f) { DashStyle = DashStyle.Dash };
            g.DrawEllipse(pen, plus);
            using var pp = new Pen(Theme.Lerp(Theme.TextDim, Theme.Text, pt), 1.5f);
            float cx = plus.X + plus.Width / 2f, cy = plus.Y + plus.Height / 2f;
            g.DrawLine(pp, cx - 5, cy, cx + 5, cy);
            g.DrawLine(pp, cx, cy - 5, cx, cy + 5);
        }

        private void SetHot(int i)
        {
            if (i == _hotIdx) return;
            if (_hotIdx >= 0) _hov[_hotIdx].Go(0f, Motion.Hover, Ease.Smooth);
            _hotIdx = i;
            if (i >= 0) _hov[i].Go(1f, Motion.Hover, Ease.Smooth);
            Kick();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            PointF p = L(e.Location);
            int hit = -1;
            for (int i = 0; i <= Presets.Length; i++)
            {
                if (Cell(i).Contains(p)) { hit = i; break; }
            }
            SetHot(hit);
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); SetHot(-1); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            PointF p = L(e.Location);
            for (int i = 0; i <= Presets.Length; i++)
            {
                if (!Cell(i).Contains(p)) continue;
                if (i < Presets.Length) Chosen?.Invoke(Presets[i]);
                else CustomClicked?.Invoke();
                return;
            }
        }
    }
    #endregion

    #region Segmented / Chips
    internal sealed class Segmented : UiControl
    {
        private readonly Tween _pos;
        private int _sel;
        private readonly List<Tween> _on = new();   // Raster: Auswahl pro Zelle 0..1
        private readonly List<Tween> _hov = new();  // Raster: Hover pro Zelle
        private int _hotIdx = -1;

        public string[] Options { get; set; } = Array.Empty<string>();
        public bool Pill { get; set; }              // true: 2-Optionen-Pille, false: Raster
        public string Caption { get; set; } = "";
        public event Action<int> SelectedChanged;

        public Segmented() { TabStop = true; _pos = NewTween(0f); Cursor = Cursors.Hand; }

        // Zell-Tweens bei Bedarf anlegen (Startwert = aktueller Zustand, also ohne Animation).
        private void EnsureCells()
        {
            while (_on.Count < Options.Length)
            {
                _on.Add(NewTween(_on.Count == _sel ? 1f : 0f));
                _hov.Add(NewTween(0f));
            }
        }

        // Aus Code: springt ohne Animation.
        public int SelectedIndex
        {
            get => _sel;
            set
            {
                if (_sel != value)
                {
                    _sel = value;
                    _pos.Set(Math.Max(0, value));
                    for (int i = 0; i < _on.Count; i++) _on[i].Set(i == _sel ? 1f : 0f);
                }
                Invalidate();
            }
        }

        private float CapH => string.IsNullOrEmpty(Caption) ? 0f : 24f;
        public override float LogicalHeight(float w) => CapH + (Pill ? 44f : 40f);

        private RectangleF Cell(int i, float w)
        {
            int n = Math.Max(1, Options.Length);
            if (Pill)
            {
                float cw = (w - 8f) / n;
                return new RectangleF(4 + i * cw, CapH + 4, cw, 36);
            }
            float gap = 6f, gw = (w - gap * (n - 1)) / n;
            return new RectangleF(i * (gw + gap), CapH, gw, 40);
        }

        protected override void Draw(Graphics g, float w, float h)
        {
            if (CapH > 0) Theme.Text_(g, Caption, Theme.Ui(14f), Theme.TextSecondary, new RectangleF(0, 0, w, 20), Theme.Left);
            if (Pill)
            {
                Theme.FillRound(g, new RectangleF(0, CapH, w, 44), 22f, Theme.Window);
                RectangleF a = Cell(0, w);
                float cw = a.Width;
                Theme.FillRound(g, new RectangleF(4 + _pos.Value * cw, CapH + 4, cw, 36), 18f, Theme.Field);
                for (int i = 0; i < Options.Length; i++)
                {
                    bool on = i == _sel;
                    float near = Math.Clamp(1f - Math.Abs(_pos.Value - i), 0f, 1f); // Textfarbe folgt der Pille
                    Theme.Text_(g, Options[i], Theme.Ui(14f, on ? FontStyle.Bold : FontStyle.Regular), Theme.Lerp(Theme.TextDim, Theme.Text, near), Cell(i, w), Theme.Center);
                }
                FocusRing(g, new RectangleF(0, CapH, w, 44), 22f);
                return;
            }

            EnsureCells();
            for (int i = 0; i < Options.Length; i++)
            {
                RectangleF c = Cell(i, w);
                float t = _on[i].Value, hv = _hov[i].Value;
                Theme.FillRound(g, c, 12f, Theme.Lerp(Theme.Field, Theme.Lerp(Theme.Field, Theme.Off, 0.6f), hv));
                if (t > 0.01f) Theme.FillRoundGradient(g, c, 12f, Theme.WithAlpha(Theme.Accent1, (int)(255 * t)), Theme.WithAlpha(Theme.Accent2, (int)(255 * t)));
                Color off = Theme.Lerp(Theme.TextDim, Theme.TextSecondary, hv);
                Theme.Text_(g, Options[i], Theme.Ui(13f, t > 0.5f ? FontStyle.Bold : FontStyle.Regular), Theme.Lerp(off, Color.White, t), c, Theme.Center);
            }
            if (ShowFocus && _sel >= 0 && _sel < Options.Length) Theme.StrokeRound(g, RectangleF.Inflate(Cell(_sel, w), -1, -1), 12f, Theme.AccentSolid, 2f);
        }

        private void Pick(int i)
        {
            if (i < 0 || i >= Options.Length || i == _sel) return;
            EnsureCells(); // vor dem Wechsel, damit neue Zellen den alten Zustand haben
            int old = _sel;
            _sel = i;
            _pos.Go(i, Motion.Move, Ease.Smooth);
            if (old >= 0 && old < _on.Count) _on[old].Go(0f, Motion.State, Ease.Smooth);
            _on[i].Go(1f, Motion.State, Ease.Smooth);
            Kick();
            SelectedChanged?.Invoke(i);
        }

        private void SetHot(int i)
        {
            if (i == _hotIdx) return;
            EnsureCells();
            if (_hotIdx >= 0 && _hotIdx < _hov.Count) _hov[_hotIdx].Go(0f, Motion.Hover, Ease.Smooth);
            _hotIdx = i;
            if (i >= 0 && i < _hov.Count) _hov[i].Go(1f, Motion.Hover, Ease.Smooth);
            Kick();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (Pill) return;
            PointF p = L(e.Location);
            int hit = -1;
            for (int i = 0; i < Options.Length; i++)
            {
                if (Cell(i, Width / K).Contains(p)) { hit = i; break; }
            }
            SetHot(hit);
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); SetHot(-1); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Focus();
            PointF p = L(e.Location);
            for (int i = 0; i < Options.Length; i++)
            {
                if (Cell(i, Width / K).Contains(p)) { Pick(i); return; }
            }
        }

        protected override bool IsInputKey(Keys k) => k is Keys.Left or Keys.Right || base.IsInputKey(k);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Left) { Pick(Math.Max(0, _sel - 1)); e.Handled = true; }
            else if (e.KeyCode == Keys.Right) { Pick(Math.Min(Options.Length - 1, _sel + 1)); e.Handled = true; }
        }
    }

    internal sealed class ChipGroup : UiControl
    {
        public sealed class Chip
        {
            public string Text = "";
            public bool On;
            public FontStyle Style = FontStyle.Regular;
        }

        private int _focusIdx;
        private int _hotIdx = -1;
        private readonly List<Tween> _on = new();   // Zustand pro Chip 0..1
        private readonly List<Tween> _hov = new();  // Hover pro Chip
        public List<Chip> Chips { get; } = new();
        public event Action<int, bool> Toggled;

        public ChipGroup() { TabStop = true; Cursor = Cursors.Hand; }

        // Tweens an die Chip-Liste angleichen; Aenderungen aus Code (Chip.On gesetzt, Liste neu aufgebaut) springen.
        private void SyncTweens()
        {
            while (_on.Count < Chips.Count)
            {
                _on.Add(NewTween(Chips[_on.Count].On ? 1f : 0f));
                _hov.Add(NewTween(0f));
            }
            for (int i = 0; i < Chips.Count; i++)
            {
                float target = Chips[i].On ? 1f : 0f;
                if (!_on[i].Running && _on[i].Value != target) _on[i].Set(target);
            }
        }

        private float ChipW(Chip c) => Measure.Text(c.Text, Theme.Ui(13f, c.Style == FontStyle.Regular ? FontStyle.Regular : c.Style | FontStyle.Bold)).Width + 34f;

        private List<RectangleF> ComputeLayout(float w)
        {
            var r = new List<RectangleF>();
            float x = 0, y = 0;
            foreach (Chip c in Chips)
            {
                float cw = ChipW(c);
                if (x > 0 && x + cw > w) { x = 0; y += 42f; }
                r.Add(new RectangleF(x, y, cw, 34));
                x += cw + 8f;
            }
            return r;
        }

        public override float LogicalHeight(float w)
        {
            var r = ComputeLayout(w);
            return r.Count == 0 ? 34f : r.Max(c => c.Bottom);
        }

        protected override void Draw(Graphics g, float w, float h)
        {
            var rects = ComputeLayout(w);
            SyncTweens();
            float a = Enabled ? 1f : 0.45f;
            Color onFill = Theme.Lerp(BackdropColor, Theme.AccentSolid, 46 / 255f); // Akzent 18 % ueber dem Hintergrund
            for (int i = 0; i < Chips.Count; i++)
            {
                Chip c = Chips[i];
                RectangleF r = rects[i];
                float t = _on[i].Value, hv = _hov[i].Value;
                FontStyle fs = c.Style;
                if (c.On) fs |= FontStyle.Bold;
                Color offFill = Theme.Lerp(Theme.Field, Theme.Off, 0.5f * hv);
                Theme.FillRound(g, r, 17f, Theme.WithAlpha(Theme.Lerp(offFill, onFill, t), (int)(255 * a)));
                if (t > 0.01f) Theme.StrokeRound(g, RectangleF.Inflate(r, -0.5f, -0.5f), 17f, Color.FromArgb((int)(128 * a * t), Theme.AccentSolid), 1f);
                Color txt = Theme.Lerp(Theme.Lerp(Theme.TextDim, Theme.TextSecondary, hv), Theme.AccentTextHi, t);
                Theme.Text_(g, c.Text, Theme.Ui(13f, fs), Theme.WithAlpha(txt, (int)(255 * a)), r, Theme.Center);
                if (ShowFocus && i == _focusIdx) Theme.StrokeRound(g, r, 17f, Theme.AccentSolid, 2f);
            }
        }

        public void Flip(int i)
        {
            if (!Enabled || i < 0 || i >= Chips.Count) return;
            SyncTweens();
            Chips[i].On = !Chips[i].On;
            _on[i].Go(Chips[i].On ? 1f : 0f, Motion.State, Ease.Smooth);
            Kick();
            Toggled?.Invoke(i, Chips[i].On);
        }

        private void SetHot(int i)
        {
            if (i == _hotIdx) return;
            SyncTweens();
            if (_hotIdx >= 0 && _hotIdx < _hov.Count) _hov[_hotIdx].Go(0f, Motion.Hover, Ease.Smooth);
            _hotIdx = i;
            if (i >= 0 && i < _hov.Count) _hov[i].Go(1f, Motion.Hover, Ease.Smooth);
            Kick();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            PointF p = L(e.Location);
            var rects = ComputeLayout(Width / K);
            int hit = -1;
            for (int i = 0; i < rects.Count; i++)
            {
                if (rects[i].Contains(p)) { hit = i; break; }
            }
            SetHot(hit);
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); SetHot(-1); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Focus();
            PointF p = L(e.Location);
            var rects = ComputeLayout(Width / K);
            for (int i = 0; i < rects.Count; i++)
            {
                if (rects[i].Contains(p)) { _focusIdx = i; Flip(i); return; }
            }
        }

        protected override bool IsInputKey(Keys k) => k is Keys.Left or Keys.Right or Keys.Space || base.IsInputKey(k);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Left) { _focusIdx = Math.Max(0, _focusIdx - 1); Invalidate(); e.Handled = true; }
            else if (e.KeyCode == Keys.Right) { _focusIdx = Math.Min(Chips.Count - 1, _focusIdx + 1); Invalidate(); e.Handled = true; }
            else if (e.KeyCode is Keys.Space or Keys.Enter) { Flip(_focusIdx); e.Handled = true; }
        }
    }
    #endregion

    #region Stepper / Button
    internal sealed class Stepper : UiControl
    {
        private TextBox _edit;
        private int _hoverBtn = -1, _pressBtn = -1;
        private double _value;
        private readonly Tween[] _hov = new Tween[2];
        private readonly Tween[] _prs = new Tween[2];
        private readonly Tween _slide;   // Wertwechsel durch Nutzer: 0 -> 1
        private int _slideDir = 1;

        public string Label { get; set; } = "";
        public double Min { get; set; }
        public double Max { get; set; } = 100;
        public double Step { get; set; } = 1;
        public int Decimals { get; set; }
        public event Action<double> ValueChanged;

        public Stepper()
        {
            TabStop = true;
            for (int i = 0; i < 2; i++) { _hov[i] = NewTween(0f); _prs[i] = NewTween(0f); }
            _slide = NewTween(1f);
        }

        // Aus Code: springt ohne Animation.
        public double Value
        {
            get => _value;
            set { _value = Math.Clamp(value, Min, Max); Invalidate(); }
        }

        public override float LogicalHeight(float w) => 40f;

        // i = 0: Minus (links), i = 1: Plus (rechts)
        private RectangleF Button(int i, float w) => i == 0 ? new RectangleF(w - 6 - 26 - 4 - 26, 7, 26, 26) : new RectangleF(w - 6 - 26, 7, 26, 26);

        private string ValueText => _value.ToString("F" + Decimals, CultureInfo.CurrentCulture);

        protected override void Draw(Graphics g, float w, float h)
        {
            var r = new RectangleF(0, 0, w, h);
            float a = Enabled ? 1f : 0.45f;
            Theme.FillRound(g, r, 14f, Theme.WithAlpha(Theme.Field, (int)(255 * a)));
            Theme.Text_(g, Label, Theme.Ui(12f), Theme.WithAlpha(Theme.TextDim, (int)(255 * a)), new RectangleF(14, 0, 90, h), Theme.Left);
            float lw = Measure.Text(Label, Theme.Ui(12f)).Width + 22f;
            if (_edit == null)
            {
                float s = _slide.Value; // Wert gleitet ein paar px ein und blendet auf
                Theme.Text_(g, ValueText, Theme.Mono(14f, FontStyle.Bold), Theme.WithAlpha(Theme.Text, (int)(255 * a * (0.35f + 0.65f * s))),
                    new RectangleF(14 + lw, _slideDir * 5f * (1f - s), w - 14 - lw - 70, h), Theme.Left);
            }
            for (int i = 0; i < 2; i++)
            {
                RectangleF b = Button(i, w);
                float hv = _hov[i].Value, pr = _prs[i].Value;
                Color bc = Theme.Lerp(Theme.Lerp(Theme.Off, Theme.TextFaint, 0.4f * hv), Theme.TextFaint, 0.35f * pr);
                if (pr > 0.01f) b = RectangleF.Inflate(b, -1.2f * pr, -1.2f * pr); // gedrueckt: minimal kleiner
                Theme.FillRound(g, b, 8f, Theme.WithAlpha(bc, (int)(255 * a)));
                using var pen = new Pen(Theme.WithAlpha(Theme.TextSecondary, (int)(255 * a)), 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                float cx = b.X + b.Width / 2f, cy = b.Y + b.Height / 2f;
                g.DrawLine(pen, cx - 5, cy, cx + 5, cy);
                if (i == 1) g.DrawLine(pen, cx, cy - 5, cx, cy + 5);
            }
            FocusRing(g, r, 14f);
        }

        private void Commit(double v)
        {
            v = Math.Round(Math.Clamp(v, Min, Max), Math.Max(Decimals, 1));
            if (Math.Abs(v - _value) < 1e-9) return;
            _slideDir = v > _value ? 1 : -1;
            _value = v;
            _slide.Set(0f);
            _slide.Go(1f, Motion.State, Ease.Smooth);
            Kick();
            ValueChanged?.Invoke(_value);
        }

        private double Delta => (ModifierKeys & Keys.Shift) != 0 ? Step * 10 : Step;

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || !Enabled) return;
            Focus();
            PointF p = L(e.Location);
            float w = Width / K;
            if (Button(0, w).Contains(p)) { Press(0); Commit(_value - Delta); return; }
            if (Button(1, w).Contains(p)) { Press(1); Commit(_value + Delta); return; }
            BeginEdit(w);
        }

        private void Press(int i)
        {
            _pressBtn = i;
            _prs[i].Go(1f, Motion.Press, Ease.OutCubic);
            Kick();
        }

        private void ReleasePress()
        {
            if (_pressBtn < 0) return;
            _prs[_pressBtn].Go(0f, Motion.Press, Ease.OutCubic);
            _pressBtn = -1;
            Kick();
        }

        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); ReleasePress(); }

        private void BeginEdit(float w)
        {
            if (_edit != null) return;
            float lw = Measure.Text(Label, Theme.Ui(12f)).Width + 22f;
            _edit = new TextBox
            {
                BorderStyle = BorderStyle.None,
                BackColor = Theme.Field,
                ForeColor = Theme.Text,
                Font = new Font(Theme.Mono(14f).FontFamily, 14f * K, FontStyle.Bold, GraphicsUnit.Pixel),
                Text = ValueText,
                Bounds = new Rectangle((int)((14 + lw) * K), (int)(11 * K), (int)((w - 14 - lw - 70) * K), (int)(20 * K)),
            };
            _edit.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) { EndEdit(true); e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Escape) { EndEdit(false); e.SuppressKeyPress = true; }
            };
            _edit.LostFocus += (s, e) => EndEdit(true);
            Controls.Add(_edit);
            _edit.Focus();
            _edit.SelectAll();
            Invalidate();
        }

        private void EndEdit(bool apply)
        {
            if (_edit == null) return;
            TextBox box = _edit;
            _edit = null;
            if (apply && double.TryParse(box.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) Commit(v);
            Controls.Remove(box);
            box.Dispose();
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            PointF p = L(e.Location);
            int hb = Button(0, Width / K).Contains(p) ? 0 : Button(1, Width / K).Contains(p) ? 1 : -1;
            if (hb != _hoverBtn)
            {
                if (_hoverBtn >= 0) _hov[_hoverBtn].Go(0f, Motion.Hover, Ease.Smooth);
                if (hb >= 0) _hov[hb].Go(1f, Motion.Hover, Ease.Smooth);
                _hoverBtn = hb;
                Cursor = hb >= 0 ? Cursors.Hand : Cursors.IBeam;
                Kick();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverBtn >= 0) _hov[_hoverBtn].Go(0f, Motion.Hover, Ease.Smooth);
            _hoverBtn = -1;
            ReleasePress();
            Kick();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (Focused && _edit == null)
            {
                Commit(_value + Math.Sign(e.Delta) * Delta);
                if (e is HandledMouseEventArgs h) h.Handled = true;
                return;
            }
            base.OnMouseWheel(e);
        }

        protected override bool IsInputKey(Keys k) => k is Keys.Up or Keys.Down or Keys.Left or Keys.Right || base.IsInputKey(k);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode is Keys.Up or Keys.Right) { Commit(_value + Delta); e.Handled = true; }
            else if (e.KeyCode is Keys.Down or Keys.Left) { Commit(_value - Delta); e.Handled = true; }
            else if (e.KeyCode == Keys.Enter) { BeginEdit(Width / K); e.Handled = true; }
        }
    }

    internal enum ButtonKind { Secondary, Danger, Primary }

    internal sealed class UiButton : UiControl
    {
        private readonly Tween _hover;
        private readonly Tween _press;
        private bool _down;

        public string Caption { get; set; } = "";
        public ButtonKind Kind { get; set; } = ButtonKind.Secondary;

        public UiButton() { TabStop = true; Cursor = Cursors.Hand; _hover = NewTween(0f); _press = NewTween(0f); }

        private void SetPress(bool on)
        {
            _press.Go(on ? 1f : 0f, Motion.Press, Ease.OutCubic);
            Kick();
        }

        public override float LogicalHeight(float w) => 40f;
        public override float PreferredLogicalWidth => Measure.Text(Caption, Theme.Ui(13f)).Width + 40f;

        protected override void Draw(Graphics g, float w, float h)
        {
            var r = new RectangleF(0, 0, w, h);
            float a = Enabled ? 1f : 0.45f;
            float t = Enabled ? _hover.Value : 0f;
            if (!Enabled)
            {
                // Deaktiviert: einheitlich grau, unabhaengig von der Art (kein Hover/Press)
                Theme.FillRound(g, r, h / 2f, Theme.WithAlpha(Theme.Field, 160));
                Theme.Text_(g, Caption, Theme.Ui(13f), Theme.WithAlpha(Theme.TextDim, 200), r, Theme.Center);
                return;
            }
            GraphicsState st = g.Save();
            float sc = 1f - 0.03f * _press.Value; // gedrueckt: leicht kleiner, um die Mitte
            if (_press.Value > 0.001f)
            {
                g.TranslateTransform(w / 2f, h / 2f);
                g.ScaleTransform(sc, sc);
                g.TranslateTransform(-w / 2f, -h / 2f);
            }
            switch (Kind)
            {
                case ButtonKind.Danger:
                    Theme.FillRound(g, r, h / 2f, Color.FromArgb((int)(28 * t), Theme.Warm1));
                    Theme.StrokeRound(g, RectangleF.Inflate(r, -0.75f, -0.75f), h / 2f, Theme.WithAlpha(Theme.DangerOutline, (int)(Theme.DangerOutline.A * (0.8f + 0.2f * t) * a)), 1.5f);
                    Theme.Text_(g, Caption, Theme.Ui(13f), Theme.WithAlpha(Theme.Danger, (int)(255 * a)), r, Theme.Center);
                    break;
                case ButtonKind.Primary:
                    Theme.FillRoundGradient(g, r, h / 2f, Theme.Lerp(Theme.Accent1, Theme.AccentTextHi, 0.12f * t), Theme.Lerp(Theme.Accent2, Theme.AccentTextHi, 0.12f * t));
                    Theme.Text_(g, Caption, Theme.Ui(13f, FontStyle.Bold), Color.White, r, Theme.Center);
                    break;
                default:
                    Theme.FillRound(g, r, h / 2f, Theme.WithAlpha(Theme.Lerp(Theme.Field, Theme.Off, t), (int)(255 * a)));
                    Theme.Text_(g, Caption, Theme.Ui(13f), Theme.WithAlpha(Theme.Lerp(Theme.TextSecondary, Theme.Text, t), (int)(255 * a)), r, Theme.Center);
                    break;
            }
            if (_press.Value > 0.01f) Theme.FillRound(g, r, h / 2f, Color.FromArgb((int)(24 * _press.Value), 0, 0, 0));
            FocusRing(g, r, h / 2f);
            g.Restore(st);
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            if (!Enabled) { _down = false; _hover.Go(0f, Motion.Hover, Ease.Smooth); SetPress(false); }
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); if (!Enabled) return; _hover.Go(1f, Motion.Hover, Ease.Smooth); Kick(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover.Go(0f, Motion.Hover, Ease.Smooth); _down = false; SetPress(false); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (Enabled && e.Button == MouseButtons.Left) { Focus(); _down = true; SetPress(true); } }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            bool fire = _down && ClientRectangle.Contains(e.Location) && Enabled;
            _down = false;
            SetPress(false);
            if (fire) OnClick(EventArgs.Empty);
        }

        protected override bool IsInputKey(Keys k) => k is Keys.Space or Keys.Enter || base.IsInputKey(k);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode is Keys.Space or Keys.Enter)
            {
                if (Enabled) { SetPress(true); OnClick(EventArgs.Empty); }
                e.Handled = true;
            }
        }

        protected override void OnKeyUp(KeyEventArgs e) { base.OnKeyUp(e); if (!_down) SetPress(false); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); if (!_down) SetPress(false); }
    }
    #endregion

    #region Dropdown
    internal sealed class PopupMenu : Form
    {
        private readonly IList<string> _items;
        private readonly float _k;
        private int _hover = -1, _selected;
        private int _top;                       // erste sichtbare Zeile (lange Listen scrollen per Mausrad)
        private readonly int _visible;          // Anzahl sichtbarer Zeilen
        private const int MaxVisible = 10;
        public const char HeaderMark = '─'; // Eintraege, die so beginnen, sind nicht waehlbare Gruppenueberschriften
        private readonly Action<int> _onPick;
        private readonly Action _onClosed;
        private bool _closing;                  // Ausblenden laeuft / Menue ist schon verworfen
        private bool _animOn;
        private readonly Tween _hlPos = new(0f);    // Zeile des Hover-Balkens (gleitet)
        private readonly Tween _hlAlpha = new(0f);  // Balken ein-/ausblenden

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x20000; // CS_DROPSHADOW
                cp.ExStyle |= 0x80;       // WS_EX_TOOLWINDOW
                return cp;
            }
        }

        protected override bool ShowWithoutActivation => false;

        public PopupMenu(IList<string> items, int selected, float k, int widthPx, Action<int> onPick, Action onClosed = null)
        {
            _items = items;
            _selected = selected;
            _k = k;
            _onPick = onPick;
            _onClosed = onClosed;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            DoubleBuffered = true;
            BackColor = Theme.Card;
            _visible = Math.Max(1, Math.Min(items.Count, MaxVisible));
            _top = Math.Clamp(selected - _visible / 2, 0, Math.Max(0, items.Count - _visible));
            Size = new Size(widthPx, (int)((_visible * 40 + 16) * k));
        }

        private bool IsHeader(int i) => i >= 0 && i < _items.Count && _items[i].Length > 0 && _items[i][0] == HeaderMark;

        private void ScrollBy(int delta)
        {
            int top = Math.Clamp(_top + delta, 0, Math.Max(0, _items.Count - _visible));
            if (top == _top) return;
            _top = top;
            if (_hover >= 0) { _hlPos.Set(_hover); }
            Invalidate();
        }

        private void EnsureVisible(int i)
        {
            if (i < _top) ScrollBy(i - _top);
            else if (i >= _top + _visible) ScrollBy(i - (_top + _visible - 1));
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            ScrollBy(-Math.Sign(e.Delta) * 3);
            SetHover(HitIndex(PointToClient(Cursor.Position)));
        }

        public static void ShowBelow(Control owner, Rectangle fieldScreen, IList<string> items, int selected, float k, Action<int> onPick, Action onClosed = null)
        {
            var menu = new PopupMenu(items, selected, k, fieldScreen.Width, onPick, onClosed);
            menu.Location = new Point(fieldScreen.X, fieldScreen.Bottom + (int)(6 * k));
            PopupAnim.FadeIn(menu);
            menu.Show(owner.FindForm());
        }

        // Verwirft das Menue: Pick-Callback laeuft sofort (vom Aufrufer), das Fenster blendet danach aus und schliesst.
        // refocusOwner: Besitzer wieder aktivieren (nicht bei Klick auf ein anderes Fenster).
        private void Dismiss(bool refocusOwner)
        {
            if (_closing) return;
            _closing = true;
            _onClosed?.Invoke();
            if (refocusOwner && Owner != null && !Owner.IsDisposed) Owner.Activate();
            PopupAnim.FadeOut(this, () => { if (!IsDisposed) Close(); }, Motion.Popup * 2 / 3);
        }

        private void SetHover(int i)
        {
            if (IsHeader(i)) i = -1;
            if (i == _hover || _closing) return;
            _hover = i;
            if (i >= 0)
            {
                if (_hlAlpha.Value <= 0.01f && !_hlAlpha.Running) _hlPos.Set(i); // erster Treffer: Balken erscheint dort
                else _hlPos.Go(i, Motion.Hover, Ease.Smooth);
                _hlAlpha.Go(1f, Motion.Hover, Ease.Smooth);
            }
            else _hlAlpha.Go(0f, Motion.Hover, Ease.Smooth);
            StartAnim();
            Invalidate();
        }

        private void StartAnim()
        {
            if (_animOn) return;
            _animOn = true;
            Animator.Run(() =>
            {
                if (IsDisposed) { _animOn = false; return false; }
                _hlPos.Step();
                _hlAlpha.Step();
                Invalidate();
                bool more = _hlPos.Running || _hlAlpha.Running;
                if (!more) _animOn = false;
                return more;
            });
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int round = 2;
            DwmSetWindowAttribute(Handle, 33, ref round, 4);
        }

        protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); Dismiss(false); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.Clear(Theme.Card);
            g.ScaleTransform(_k, _k);
            float w = Width / _k;
            if (_hlAlpha.Value > 0.01f)
            {
                var hr = new RectangleF(8, 8 + (_hlPos.Value - _top) * 40, w - 16, 40);
                Theme.FillRound(g, hr, 12f, Theme.WithAlpha(Theme.Field, (int)(255 * _hlAlpha.Value)));
            }
            for (int i = _top; i < Math.Min(_items.Count, _top + _visible); i++)
            {
                var r = new RectangleF(8, 8 + (i - _top) * 40, w - 16, 40);
                var tr = new RectangleF(r.X + 12, r.Y, r.Width - 24, r.Height);
                if (IsHeader(i))
                {
                    Theme.Text_(g, _items[i].TrimStart(HeaderMark, ' '), Theme.Ui(12f, FontStyle.Bold), Theme.TextDim, tr, Theme.Left);
                    continue;
                }
                bool sel = i == _selected;
                Theme.Text_(g, _items[i], Theme.Ui(14f, sel ? FontStyle.Bold : FontStyle.Regular), sel ? Theme.AccentTextHi : Theme.Text, tr, Theme.Left);
            }
            g.ResetTransform();
            using var pen = new Pen(Theme.Divider);
            g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }

        private int HitIndex(Point p)
        {
            int row = (int)Math.Floor((p.Y / _k - 8) / 40);
            if (row < 0 || row >= _visible) return -1;
            int i = _top + row;
            return i < _items.Count && !IsHeader(i) ? i : -1;
        }

        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); SetHover(HitIndex(e.Location)); }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); SetHover(-1); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (_closing) return;
            int i = HitIndex(e.Location);
            Dismiss(true);
            if (i >= 0) _onPick(i); // sofort, nicht erst nach dem Ausblenden
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (_closing) return base.ProcessCmdKey(ref msg, keyData);
            switch (keyData)
            {
                case Keys.Escape: Dismiss(true); return true;
                case Keys.Down:
                {
                    int n = _hover + 1;
                    while (n < _items.Count && IsHeader(n)) n++;
                    if (n < _items.Count) { EnsureVisible(n); SetHover(n); }
                    return true;
                }
                case Keys.Up:
                {
                    int n = _hover - 1;
                    while (n >= 0 && IsHeader(n)) n--;
                    if (n >= 0) { EnsureVisible(n); SetHover(n); }
                    return true;
                }
                case Keys.Enter: { int i = _hover; Dismiss(true); if (i >= 0) _onPick(i); return true; }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }

    internal sealed class Dropdown : UiControl
    {
        private readonly Tween _hover;
        private readonly Tween _open;   // Chevron-Drehung 0..1 (0 -> 180 Grad)

        public string Caption { get; set; } = "";
        public List<string> Items { get; } = new();
        public event Action<int> SelectedChanged;

        private int _sel;
        public int SelectedIndex { get => _sel; set { _sel = value; Invalidate(); } }

        public Dropdown() { TabStop = true; Cursor = Cursors.Hand; _hover = NewTween(0f); _open = NewTween(0f); }

        public float Width_ { get; set; } = -1f; // feste Breite in Zeilen mit natuerlicher Breite
        public override float PreferredLogicalWidth => Width_;
        private float CapH => string.IsNullOrEmpty(Caption) ? 0f : 24f;
        public override float LogicalHeight(float w) => CapH + 46f;

        protected override void Draw(Graphics g, float w, float h)
        {
            if (CapH > 0) Theme.Text_(g, Caption, Theme.Ui(14f), Theme.TextSecondary, new RectangleF(0, 0, w, 20), Theme.Left);
            var r = new RectangleF(0, CapH, w, 46);
            float a = Enabled ? 1f : 0.45f;
            Theme.FillRound(g, r, 16f, Theme.WithAlpha(Theme.Lerp(Theme.Field, Theme.Off, _hover.Value * 0.5f), (int)(255 * a)));
            string text = _sel >= 0 && _sel < Items.Count ? Items[_sel] : "";
            Theme.Text_(g, text, Theme.Ui(14f), Theme.WithAlpha(Theme.Text, (int)(255 * a)), new RectangleF(16, CapH, w - 56, 46), Theme.Left);
            using var pen = new Pen(Theme.AccentText, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            float cx = w - 24, cy = CapH + 23;
            GraphicsState st = g.Save();
            g.TranslateTransform(cx, cy);
            g.RotateTransform(180f * _open.Value); // Chevron dreht sich, solange das Menue offen ist
            g.TranslateTransform(-cx, -cy);
            g.DrawLines(pen, new[] { new PointF(cx - 5, cy - 2.5f), new PointF(cx, cy + 2.5f), new PointF(cx + 5, cy - 2.5f) });
            g.Restore(st);
            FocusRing(g, r, 16f);
        }

        private void Open()
        {
            if (Items.Count == 0) return;
            Rectangle field = RectangleToScreen(new Rectangle(0, (int)(CapH * K), Width, (int)(46 * K)));
            _open.Go(1f, Motion.State, Ease.Smooth);
            Kick();
            PopupMenu.ShowBelow(this, field, Items, _sel, K, i => { _sel = i; Invalidate(); SelectedChanged?.Invoke(i); },
                () => { if (IsDisposed) return; _open.Go(0f, Motion.State, Ease.Smooth); Kick(); });
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover.Go(1f, Motion.Hover, Ease.Smooth); Kick(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover.Go(0f, Motion.Hover, Ease.Smooth); Kick(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) { Focus(); Open(); } }
        protected override bool IsInputKey(Keys k) => k is Keys.Space or Keys.Enter or Keys.Down || base.IsInputKey(k);
        protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode is Keys.Space or Keys.Enter or Keys.Down) { Open(); e.Handled = true; } }
    }
    #endregion

    #region Hotkey
    internal sealed class HotkeyField : UiControl
    {
        private readonly Tween _listen;   // Hoer-Zustand ein-/ausblenden
        private bool _pulseRunning;
        private DateTime _t0;

        public uint Modifiers { get; set; }
        public int Vk { get; set; }
        public bool Listening { get; private set; }
        public bool Registered { get; set; } = true;
        public event Action<uint, int> Captured;

        public HotkeyField() { TabStop = true; _listen = NewTween(0f); }

        public override float LogicalHeight(float w) => 40f;

        public void BeginListen()
        {
            Listening = true;
            _t0 = DateTime.UtcNow;
            Focus();
            _listen.Go(1f, Motion.State, Ease.Smooth);
            StartPulse();
            Kick();
        }

        public void CancelListen()
        {
            Listening = false;
            _listen.Go(0f, Motion.State, Ease.Smooth);
            Kick();
        }

        // Pulsieren laeuft auf dem gemeinsamen Takt, solange gehoert wird.
        private void StartPulse()
        {
            if (_pulseRunning || Theme.ReducedMotion) return;
            _pulseRunning = true;
            Animator.Run(() =>
            {
                if (IsDisposed || !Listening) { _pulseRunning = false; return false; }
                Invalidate();
                return true;
            });
        }

        private IEnumerable<string> Caps()
        {
            if (Vk == 0) yield break;
            if ((Modifiers & 2) != 0) yield return "Strg";
            if ((Modifiers & 1) != 0) yield return "Alt";
            if ((Modifiers & 4) != 0) yield return "Umschalt";
            yield return ((Keys)Vk).ToString();
        }

        protected override void Draw(Graphics g, float w, float h)
        {
            float alpha = 1f;
            float lt = _listen.Value;
            if (Listening && !Theme.ReducedMotion)
            {
                double ph = (DateTime.UtcNow - _t0).TotalMilliseconds % 900 / 900.0;
                alpha = 0.75f + 0.25f * (float)Math.Cos(ph * Math.PI * 2);
                alpha = 1f - (1f - alpha) * lt; // Pulsieren blendet mit dem Hoer-Zustand ein
            }

            List<string> caps = Listening ? new List<string> { "Taste drücken…" } : Caps().ToList();
            if (caps.Count == 0) caps.Add("Aus");
            float x = 0;
            for (int i = 0; i < caps.Count; i++)
            {
                if (i > 0)
                {
                    Theme.Text_(g, "+", Theme.Mono(13f), Theme.TextFaint, new RectangleF(x, 0, 18, h), Theme.Center);
                    x += 18;
                }
                float cw = Measure.Text(caps[i], Theme.Mono(13f, FontStyle.Bold)).Width + 22f;
                var r = new RectangleF(x, 4, cw, 32);
                Theme.FillRound(g, r, 9f, Theme.WithAlpha(Theme.Field, (int)(255 * alpha)));
                g.FillRectangle(Theme.Brush(Theme.WithAlpha(Theme.Window, (int)(255 * alpha))), r.X + 4, r.Bottom - 2, r.Width - 8, 2);
                Theme.Text_(g, caps[i], Theme.Mono(13f, FontStyle.Bold), Theme.WithAlpha(Theme.Lerp(Theme.Text, Theme.AccentTextHi, lt), (int)(255 * alpha)), new RectangleF(r.X, r.Y - 1, r.Width, r.Height), Theme.Center);
                x += cw + 6;
            }
            if (!Listening && !Registered && Vk != 0)
            {
                Theme.Text_(g, "von anderem Programm belegt", Theme.Ui(12f), Theme.Danger, new RectangleF(x + 8, 0, Math.Max(0, w - x - 8), h), Theme.Left);
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (!Listening) return base.ProcessCmdKey(ref msg, keyData);
            Keys key = keyData & Keys.KeyCode;
            if (key == Keys.Escape) { CancelListen(); return true; }
            if (key is Keys.ControlKey or Keys.Menu or Keys.ShiftKey or Keys.LWin or Keys.RWin) return true; // nur Modifier: weiter warten
            uint mods = 0;
            if ((keyData & Keys.Alt) != 0) mods |= 1;
            if ((keyData & Keys.Control) != 0) mods |= 2;
            if ((keyData & Keys.Shift) != 0) mods |= 4;
            Modifiers = mods;
            Vk = (int)key;
            CancelListen();
            Captured?.Invoke(mods, Vk);
            return true;
        }

        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); if (Listening) CancelListen(); }
    }
    #endregion

    #region Listen
    internal sealed class RowItem
    {
        public string Text = "";
        public bool Mono;
        public bool Keycap;          // Text als Tastenkappe darstellen
        public bool? Checked;        // null = kein Schalter
        public bool Removable;
    }

    internal sealed class RowList : UiControl
    {
        private int _hover = -1, _hoverX = -1, _sel = -1;
        private TextBox _edit;
        private int _editIdx;
        // Animationszustand pro Zeile (Index); Listen werden aus Code neu aufgebaut -> Abweichungen springen (SyncAnim).
        private readonly List<Tween> _hov = new(), _selT = new(), _tog = new(), _rx = new();

        public List<RowItem> Items { get; } = new();
        public string EmptyText { get; set; } = "";
        public bool Selectable { get; set; } = true;
        public event Action<int> SelectedChanged;
        public event Action<int, bool> ItemToggled;
        public event Action<int> RemoveClicked;
        public event Action<int, string> Renamed;

        public RowList() { TabStop = true; }

        // Aus Code: springt ohne Animation (Draw gleicht ab).
        public int SelectedIndex
        {
            get => _sel;
            set { _sel = value; Invalidate(); }
        }

        private void SyncAnim()
        {
            while (_hov.Count < Items.Count)
            {
                int i = _hov.Count;
                _hov.Add(NewTween(0f));
                _rx.Add(NewTween(0f));
                _selT.Add(NewTween(i == _sel ? 1f : 0f));
                _tog.Add(NewTween(Items[i].Checked == true ? 1f : 0f));
            }
            for (int i = 0; i < Items.Count; i++)
            {
                float s = i == _sel ? 1f : 0f, t = Items[i].Checked == true ? 1f : 0f;
                if (!_selT[i].Running && _selT[i].Value != s) _selT[i].Set(s);
                if (!_tog[i].Running && _tog[i].Value != t) _tog[i].Set(t);
            }
        }

        // Nutzer waehlt Zeile i (Maus/Tastatur): Umrandung blendet um.
        private void UserSelect(int i)
        {
            SyncAnim();
            if (_sel >= 0 && _sel < _selT.Count) _selT[_sel].Go(0f, Motion.State, Ease.Smooth);
            _sel = i;
            if (i >= 0 && i < _selT.Count) _selT[i].Go(1f, Motion.State, Ease.Smooth);
            Kick();
            SelectedChanged?.Invoke(i);
        }

        private void UserToggle(int i)
        {
            SyncAnim();
            Items[i].Checked = !Items[i].Checked;
            _tog[i].Go(Items[i].Checked == true ? 1f : 0f, Motion.State, Ease.OutBack);
            Kick();
            ItemToggled?.Invoke(i, Items[i].Checked.Value);
        }

        private void SetHot(int row, int xRow)
        {
            if (row == _hover && xRow == _hoverX) return;
            SyncAnim();
            if (row != _hover)
            {
                if (_hover >= 0 && _hover < _hov.Count) _hov[_hover].Go(0f, Motion.Hover, Ease.Smooth);
                if (row >= 0 && row < _hov.Count) _hov[row].Go(1f, Motion.Hover, Ease.Smooth);
            }
            if (xRow != _hoverX)
            {
                if (_hoverX >= 0 && _hoverX < _rx.Count) _rx[_hoverX].Go(0f, Motion.Hover, Ease.Smooth);
                if (xRow >= 0 && xRow < _rx.Count) _rx[xRow].Go(1f, Motion.Hover, Ease.Smooth);
            }
            _hover = row;
            _hoverX = xRow;
            Kick();
        }

        public override float LogicalHeight(float w) => Math.Max(1, Items.Count) * 52f - 8f;

        private RectangleF Row(int i, float w) => new(0, i * 52f, w, 44);
        private RectangleF RemoveBtn(int i, float w) => new(w - 14 - 22, i * 52f + 11, 22, 22);
        private RectangleF ToggleBox(int i) => new(14, i * 52f + 12, 36, 20);

        protected override void Draw(Graphics g, float w, float h)
        {
            if (Items.Count == 0)
            {
                Theme.FillRound(g, new RectangleF(0, 0, w, 44), 18f, Theme.Field);
                Theme.Text_(g, EmptyText, Theme.Ui(13f), Theme.TextDim, new RectangleF(16, 0, w - 32, 44), Theme.Left);
                return;
            }

            SyncAnim();
            for (int i = 0; i < Items.Count; i++)
            {
                RowItem it = Items[i];
                RectangleF r = Row(i, w);
                float hot = _hov[i].Value, selT = _selT[i].Value;
                Theme.FillRound(g, r, 18f, Theme.Lerp(Theme.Field, Theme.Lerp(Theme.Field, Theme.CardHover, 0.7f), hot));
                if (selT > 0.01f) Theme.StrokeRound(g, RectangleF.Inflate(r, -1f, -1f), 17f, Theme.WithAlpha(Theme.AccentSolid, (int)(255 * selT)), 1.5f);

                float x = 16;
                if (it.Checked.HasValue)
                {
                    RectangleF tb = ToggleBox(i);
                    float tg = Math.Clamp(_tog[i].Value, 0f, 1f);
                    Theme.FillRound(g, tb, 10f, Theme.Off);
                    if (tg > 0.01f) Theme.FillRoundGradient(g, tb, 10f, Theme.WithAlpha(Theme.Accent1, (int)(255 * tg)), Theme.WithAlpha(Theme.Accent2, (int)(255 * tg)));
                    SolidBrush kb = Theme.Brush(Theme.Lerp(Theme.TextDim, Color.White, tg));
                    g.FillEllipse(kb, tb.X + 2 + 16 * _tog[i].Value, tb.Y + 2, 16, 16);
                    x = 62;
                }

                if (_edit != null && i == _editIdx) continue;

                if (it.Keycap)
                {
                    float cw = Measure.Text(it.Text, Theme.Mono(13f, FontStyle.Bold)).Width + 22f;
                    var kr = new RectangleF(x, r.Y + 6, cw, 32);
                    Theme.FillRound(g, kr, 9f, Theme.Window);
                    Theme.Text_(g, it.Text, Theme.Mono(13f, FontStyle.Bold), Theme.Text, kr, Theme.Center);
                }
                else
                {
                    Font f = it.Mono ? Theme.Mono(14f) : Theme.Ui(15f, selT > 0.5f ? FontStyle.Bold : FontStyle.Regular);
                    Theme.Text_(g, it.Text, f, Theme.Text, new RectangleF(x, r.Y, w - x - 52, r.Height), Theme.Left);
                }

                if (it.Removable && hot > 0.01f)
                {
                    RectangleF xb = RemoveBtn(i, w);
                    float rxv = _rx[i].Value;
                    if (rxv > 0.01f) Theme.FillRound(g, xb, 11f, Theme.WithAlpha(Theme.Off, (int)(255 * rxv * hot)));
                    using var pen = new Pen(Theme.WithAlpha(Theme.Lerp(Theme.TextSecondary, Theme.Text, rxv), (int)(255 * hot)), 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                    g.DrawLine(pen, xb.X + 7, xb.Y + 7, xb.Right - 7, xb.Bottom - 7);
                    g.DrawLine(pen, xb.Right - 7, xb.Y + 7, xb.X + 7, xb.Bottom - 7);
                }
            }
            if (ShowFocus && _sel >= 0 && _sel < Items.Count) Theme.StrokeRound(g, RectangleF.Inflate(Row(_sel, w), 1, 1), 19f, Theme.AccentSolid, 2f);
        }

        private int HitRow(PointF p)
        {
            int i = (int)(p.Y / 52f);
            return i >= 0 && i < Items.Count && p.Y - i * 52f <= 44f ? i : -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            PointF p = L(e.Location);
            int i = HitRow(p);
            int hx = i >= 0 && Items[i].Removable && RemoveBtn(i, Width / K).Contains(p) ? i : -1;
            if (i != _hover || hx != _hoverX) { Cursor = i >= 0 && Selectable ? Cursors.Hand : Cursors.Default; SetHot(i, hx); }
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); SetHot(-1, -1); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Focus();
            PointF p = L(e.Location);
            int i = HitRow(p);
            if (i < 0) return;
            float w = Width / K;
            if (Items[i].Removable && RemoveBtn(i, w).Contains(p)) { RemoveClicked?.Invoke(i); return; }
            if (Items[i].Checked.HasValue && ToggleBox(i).Contains(p))
            {
                UserToggle(i);
                return;
            }
            if (Selectable && i != _sel) UserSelect(i);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            int i = HitRow(L(e.Location));
            if (i >= 0 && Renamed != null && !(Items[i].Checked.HasValue && ToggleBox(i).Contains(L(e.Location)))) BeginRename(i);
        }

        public void BeginRename(int i)
        {
            if (_edit != null || i < 0 || i >= Items.Count) return;
            _editIdx = i;
            float x = Items[i].Checked.HasValue ? 62 : 16;
            _edit = new TextBox
            {
                BorderStyle = BorderStyle.None,
                BackColor = Theme.Field,
                ForeColor = Theme.Text,
                Font = new Font(Theme.Ui(15f).FontFamily, 15f * K, FontStyle.Regular, GraphicsUnit.Pixel),
                Text = Items[i].Text,
                Bounds = new Rectangle((int)(x * K), (int)((i * 52 + 13) * K), (int)((Width / K - x - 24) * K), (int)(20 * K)),
            };
            _edit.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) { EndRename(true); e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Escape) { EndRename(false); e.SuppressKeyPress = true; }
            };
            _edit.LostFocus += (s, e) => EndRename(true);
            Controls.Add(_edit);
            _edit.Focus();
            _edit.SelectAll();
            Invalidate();
        }

        private void EndRename(bool apply)
        {
            if (_edit == null) return;
            TextBox box = _edit;
            _edit = null;
            string text = box.Text.Trim();
            int idx = _editIdx;
            Controls.Remove(box);
            box.Dispose();
            Invalidate();
            if (apply && text.Length > 0 && idx < Items.Count && text != Items[idx].Text) Renamed?.Invoke(idx, text);
        }

        protected override bool IsInputKey(Keys k) => k is Keys.Up or Keys.Down or Keys.Delete or Keys.F2 || base.IsInputKey(k);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Down && Selectable && Items.Count > 0) { UserSelect(Math.Min(Items.Count - 1, _sel + 1)); e.Handled = true; }
            else if (e.KeyCode == Keys.Up && Selectable && Items.Count > 0) { UserSelect(Math.Max(0, _sel - 1)); e.Handled = true; }
            else if (e.KeyCode == Keys.Delete && _sel >= 0 && _sel < Items.Count && Items[_sel].Removable) { RemoveClicked?.Invoke(_sel); e.Handled = true; }
            else if (e.KeyCode == Keys.F2 && Renamed != null) { BeginRename(_sel); e.Handled = true; }
            else if (e.KeyCode == Keys.Space && _sel >= 0 && _sel < Items.Count && Items[_sel].Checked.HasValue)
            {
                UserToggle(_sel);
                e.Handled = true;
            }
        }
    }
    #endregion

    #region Statistik
    // Ring um die Gesamtzahl: zeigt, wie sich die Summe auf die haeufigsten Eingaben verteilt
    // (die 6 haeufigsten Eingaben, Bogenlaengen relativ zu deren Summe). Mit der Maus ueber einem Segment erscheinen dessen Name und Anteil in der Mitte.
    internal sealed class RingChart : UiControl
    {
        // Feste Palette nach Rang (auch von der Liste darunter genutzt).
        public static readonly Color[] Palette = { Theme.Accent1, Theme.Warm1, Theme.Ok2, Theme.Accent2, Theme.Warm2, ColorTranslator.FromHtml("#3FB6E8") };

        public const int TopCount = 6;
        private const int Slots = TopCount;          // Rang 1..6
        private const float GapPx = 3f; // Luecke als konstante Breite in logischen Pixeln (skaliert mit dem DPI-Transform)
        private const float Stroke = 14f, StrokeHot = 18f, RingSize = 210f;

        public static Color ColorFor(int rank) => Palette[Math.Clamp(rank, 0, TopCount - 1)];

        private readonly Tween _disp;                // angezeigter Wert (zaehlt zum neuen Wert hoch/runter)
        private readonly Tween[] _v = new Tween[Slots];   // angezeigte Zaehler pro Segment (Animation der Bogenlaengen)
        private readonly long[] _target = new long[Slots];
        private readonly string[] _names = new string[Slots];
        private readonly float[] _start = new float[Slots], _sweep = new float[Slots], _gapScale = new float[Slots];
        private long _total;
        private bool _init, _segInit;
        private int _hot = -1;

        public RingChart()
        {
            _disp = NewTween(0f);
            _disp.Log = true;
            for (int i = 0; i < Slots; i++) { _v[i] = NewTween(0f); _v[i].Log = true; }
        }

        // Pinsel pro Segment, einmal angelegt (die Palette ist konstant).
        private static Brush[] _brushes;
        private static Pen _penTrack;

        // Luecke als Winkel auf dem Mittelradius (nur fuer die Aufteilung der Bogenlaengen).
        private static float GapDegMid => (float)(2.0 * Math.Asin(GapPx / 2f / ((RingSize - Stroke) / 2f)) * 180.0 / Math.PI);

        // Geschlossener Segmentpfad (Aussen- + Innenbogen) zwischen den Grenzwinkeln b0/b1. Die Winkel-Kuerzung an den Enden
        // haengt vom Radius ab (asin(Luecke/2 / r)), damit die Luecken parallele Kanten mit konstanter Breite haben.
        private static GraphicsPath SegmentPath(float cx, float cy, float rMid, float stroke, float b0, float b1, float gapScale)
        {
            float rOut = rMid + stroke / 2f, rIn = rMid - stroke / 2f;
            float tOut = gapScale * (float)(Math.Asin(GapPx / 2f / rOut) * 180.0 / Math.PI);
            float tIn = gapScale * (float)(Math.Asin(GapPx / 2f / rIn) * 180.0 / Math.PI);
            float swOut = Math.Max(0.1f, b1 - b0 - 2f * tOut), swIn = Math.Max(0.1f, b1 - b0 - 2f * tIn);
            var path = new GraphicsPath();
            path.AddArc(cx - rOut, cy - rOut, 2f * rOut, 2f * rOut, b0 + tOut, swOut);
            path.AddArc(cx - rIn, cy - rIn, 2f * rIn, 2f * rIn, b1 - tIn, -swIn);
            path.CloseFigure();
            return path;
        }

        // Erste Zuweisung springt, spaetere Aenderungen laufen als Zaehl-Animation.
        public long Total
        {
            get => _total;
            set
            {
                if (_init && value == _total) return;
                _total = value;
                if (!_init) { _init = true; _disp.Set(value); Invalidate(); return; }
                _disp.Go(value, Motion.Move, Ease.Smooth);
                Kick();
            }
        }

        // Segmente: bis zu 6 haeufigste Eingaben (in Rangfolge).
        // Erste Zuweisung springt, spaetere Aenderungen laufen als Animation der Bogenlaengen.
        public void SetSegments(IReadOnlyList<(string name, long count)> top)
        {
            var counts = new long[Slots];
            var names = new string[Slots];
            for (int i = 0; i < TopCount && i < top.Count; i++)
            {
                counts[i] = Math.Max(0, top[i].count);
                names[i] = top[i].name ?? "";
            }

            bool same = _segInit;
            for (int i = 0; i < Slots && same; i++) same = counts[i] == _target[i] && names[i] == _names[i];
            if (same) return;

            bool animate = _segInit;
            for (int i = 0; i < Slots; i++)
            {
                _target[i] = counts[i];
                _names[i] = names[i];
                if (animate) _v[i].Go(counts[i], Motion.Move, Ease.Smooth); else _v[i].Set(counts[i]);
            }
            _segInit = true;
            if (animate) Kick(); else Invalidate();
        }

        public string Caption { get; set; } = "Eingaben gesamt";

        public override float LogicalHeight(float w) => 236f;

        // Bogen-Start/-Laenge pro Segment aus den aktuellen (animierten) Werten; Rueckgabe: Anzahl sichtbarer Segmente.
        // Jedes Segment belegt seinen Anteil an 360 Grad (stetig in den Werten); die Luecke schrumpft fuer sehr kleine Segmente
        // und bei einem einzigen Segment auf 0, damit neu entstehende/verschwindende Segmente ohne Sprung ein- und ausblenden.
        private int ComputeArcs()
        {
            float sum = 0;
            int n = 0;
            for (int i = 0; i < Slots; i++)
            {
                _sweep[i] = 0;
                _gapScale[i] = 0;
                if (_v[i].Value > 0.001f) { sum += _v[i].Value; n++; }
            }
            if (n == 0 || sum <= 0f) return 0;

            float gapMid = GapDegMid;
            float a = -90f;
            for (int i = 0; i < Slots; i++)
            {
                if (_v[i].Value <= 0.001f) continue;
                float slice = 360f * _v[i].Value / sum;
                _start[i] = a;
                _sweep[i] = slice;
                _gapScale[i] = Math.Clamp(Math.Min(slice, 360f - slice) / gapMid, 0f, 1f);
                a += slice;
            }
            return n;
        }

        protected override void Draw(Graphics g, float w, float h)
        {
            long shown = _disp.Running ? (long)Math.Round(_disp.Value) : _total;
            const float size = RingSize;
            float cx = w / 2f, cy = h / 2f;
            var rect = new RectangleF(cx - size / 2f + Stroke / 2f, cy - size / 2f + Stroke / 2f, size - Stroke, size - Stroke);

            g.DrawEllipse(_penTrack ??= new Pen(Theme.Track, Stroke), rect);

            int n = ComputeArcs();
            if (n > 0)
            {
                if (_brushes == null)
                {
                    var bs = new Brush[Slots];
                    for (int i = 0; i < Slots; i++) bs[i] = new SolidBrush(ColorFor(i));
                    _brushes = bs;
                }
                float rMid = (size - Stroke) / 2f, gapMid = GapDegMid;
                for (int i = 0; i < Slots; i++)
                {
                    if (_sweep[i] <= 0f) continue;
                    float st = i == _hot ? StrokeHot : Stroke;
                    if (_sweep[i] >= 359.9f)
                    {
                        using var path = new GraphicsPath(FillMode.Alternate);
                        float ro = rMid + st / 2f, ri = rMid - st / 2f;
                        path.AddEllipse(cx - ro, cy - ro, 2f * ro, 2f * ro);
                        path.AddEllipse(cx - ri, cy - ri, 2f * ri, 2f * ri);
                        g.FillPath(_brushes[i], path);
                    }
                    else if (_sweep[i] - gapMid * _gapScale[i] > 0.3f)
                    {
                        using GraphicsPath seg = SegmentPath(cx, cy, rMid, st, _start[i], _start[i] + _sweep[i], _gapScale[i]);
                        g.FillPath(_brushes[i], seg);
                    }
                }
            }

            if (_hot >= 0 && _hot < Slots && _target[_hot] > 0)
            {
                long denom = _total > 0 ? Math.Max(_total, _target[_hot]) : _target[_hot];
                double pct = 100.0 * _target[_hot] / denom;
                Theme.Text_(g, _names[_hot], Theme.Ui(24f, FontStyle.Bold), Theme.Text, new RectangleF(cx - 84, cy - 30, 168, 46), Theme.Center);
                Theme.Text_(g, _target[_hot].ToString("N0", CultureInfo.CurrentCulture) + " · " + pct.ToString("0.#", CultureInfo.CurrentCulture) + " %",
                    Theme.Ui(13f), Theme.TextDim, new RectangleF(cx - 84, cy + 18, 168, 22), Theme.Center);
                return;
            }

            Theme.Text_(g, Theme.Compact(shown), Theme.Ui(52f, FontStyle.Bold), Theme.Text, new RectangleF(cx - 90, cy - 36, 180, 56), Theme.Center);
            Theme.Text_(g, Caption, Theme.Ui(13f), Theme.TextDim, new RectangleF(cx - 90, cy + 18, 180, 22), Theme.Center);
        }

        // Segment unter der Maus (Winkel + Ringband), -1 = keins.
        private int HitSegment(PointF p)
        {
            ComputeArcs();
            float cx = Width / K / 2f, cy = Height / K / 2f;
            float dx = p.X - cx, dy = p.Y - cy;
            float mid = (210f - Stroke) / 2f, dist = (float)Math.Sqrt(dx * dx + dy * dy);
            if (dist < mid - StrokeHot / 2f - 2f || dist > mid + StrokeHot / 2f + 2f) return -1;
            float ang = (float)(Math.Atan2(dy, dx) * 180.0 / Math.PI);   // 0 = rechts, im Uhrzeigersinn positiv
            for (int i = 0; i < Slots; i++)
            {
                if (_sweep[i] <= 0f) continue;
                float rel = (ang - _start[i]) % 360f;
                if (rel < 0) rel += 360f;
                if (rel <= _sweep[i]) return i;
            }
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int idx = HitSegment(L(e.Location));
            if (idx != _hot) { _hot = idx; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hot != -1) { _hot = -1; Invalidate(); }
        }
    }

    internal sealed class BarRows : UiControl
    {
        // Angezeigter Wert pro Zeilenname; Rows wird aus Code neu befuellt, Aenderungen laufen als Animation,
        // neue Namen (u. a. die erste Zuweisung) erscheinen ohne Animation.
        private sealed class RowAnim
        {
            public Tween T;
            public long Target;
        }

        private readonly Dictionary<string, RowAnim> _anim = new();

        public List<(string name, long count)> Rows { get; } = new();
        public string EmptyText { get; set; } = "Noch keine Eingaben.";

        public override float LogicalHeight(float w) => Math.Max(1, Rows.Count) * 32f;

        private float Shown(int i)
        {
            string key = Rows[i].name ?? "";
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
                Animator.Register(this);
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
            for (int i = 0; i < Rows.Count; i++)
            {
                float y = i * 32f, v = Shown(i);
                Theme.Text_(g, Rows[i].name, Theme.Mono(13f, FontStyle.Bold), Theme.Text, new RectangleF(0, y, 72, 28), Theme.Left);
                float bx = 80, bw = Math.Max(10, w - 80 - 72 - 8);
                Theme.FillRound(g, new RectangleF(bx, y + 9, bw, 10), 5f, Theme.Track);
                float fw = v <= 0.5f ? 0 : Math.Max(10f, bw * v / max);
                if (fw > 0) Theme.FillRoundGradient(g, new RectangleF(bx, y + 9, fw, 10), 5f, Theme.Accent1, Theme.Accent2);
                Theme.Text_(g, ((long)Math.Round(v)).ToString("N0", CultureInfo.CurrentCulture), Theme.Mono(13f), Theme.TextSecondary, new RectangleF(w - 72, y, 72, 28), Theme.Right);
            }
        }
    }

    internal sealed class GradientLegend : UiControl
    {
        public override float LogicalHeight(float w) => 40f;

        protected override void Draw(Graphics g, float w, float h)
        {
            var r = new RectangleF(0, 4, w, 10);
            using var p = Theme.Round(r, 5f);
            using var br = new LinearGradientBrush(r, Theme.Ok1, Theme.Accent2, LinearGradientMode.Horizontal);
            br.InterpolationColors = new ColorBlend(3)
            {
                Colors = new[] { Theme.Ok2, Theme.Warm2, Theme.Accent2 },
                Positions = new[] { 0f, 0.5f, 1f },
            };
            g.FillPath(br, p);
            Theme.Text_(g, "selten", Theme.Ui(12f), Theme.TextDim, new RectangleF(0, 18, w / 2, 20), Theme.Left);
            Theme.Text_(g, "häufig", Theme.Ui(12f), Theme.TextDim, new RectangleF(w / 2, 18, w / 2, 20), Theme.Right);
        }
    }
    #endregion
}
