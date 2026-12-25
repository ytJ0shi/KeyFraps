using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace KeyFraps.Ui
{
    internal static class Native
    {
        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        [StructLayout(LayoutKind.Sequential)]
        public struct MARGINS { public int Left, Right, Top, Bottom; }

        [DllImport("dwmapi.dll")]
        public static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);

        [DllImport("user32.dll")]
        public static extern int GetSystemMetricsForDpi(int index, uint dpi);

        public static void RoundAndDark(IntPtr hwnd)
        {
            int dark = 1, round = 2;
            DwmSetWindowAttribute(hwnd, 20, ref dark, 4);   // DWMWA_USE_IMMERSIVE_DARK_MODE
            DwmSetWindowAttribute(hwnd, 33, ref round, 4);  // DWMWA_WINDOW_CORNER_PREFERENCE = rund
            int none = unchecked((int)0xFFFFFFFE);
            DwmSetWindowAttribute(hwnd, 34, ref none, 4);   // DWMWA_BORDER_COLOR = kein Rahmen
        }
    }

    // Eigene Titelleiste (Hoehe 44): Logo, Titel, Min/Max/Schliessen.
    internal sealed class TitleBar : UiControl
    {
        private static readonly Color CloseRed = ColorTranslator.FromHtml("#E81123");
        private static readonly Color ClosePress = ColorTranslator.FromHtml("#F1707A");
        private readonly Tween[] _hov = new Tween[3], _prs = new Tween[3]; // Hover-/Press-Tween je Knopf
        private int _hover = -1, _down = -1;

        public TitleBar()
        {
            for (int i = 0; i < 3; i++) { _hov[i] = NewTween(0f); _prs[i] = NewTween(0f); }
        }

        public override float LogicalHeight(float w) => 44f;

        private RectangleF Btn(int i, float w) => new(w - 46 * (3 - i), 0, 46, 44);

        protected override void Draw(Graphics g, float w, float h)
        {
            var logo = new RectangleF(20, 12, 20, 20);
            Image img = AppInfo.Logo;
            if (img != null)
            {
                InterpolationMode im = g.InterpolationMode;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(img, logo);
                g.InterpolationMode = im;
            }
            else
            {
                Theme.FillRoundGradient(g, logo, 6f, Theme.Accent1, Theme.Accent2);
            }
            Theme.Text_(g, "KeyFraps", Theme.Ui(14f, FontStyle.Bold), Theme.Text, new RectangleF(50, 0, 100, h), Theme.Left);
            float tw = Measure.Text("KeyFraps", Theme.Ui(14f, FontStyle.Bold)).Width;
            Theme.Text_(g, "Einstellungen", Theme.Ui(12f), Theme.TextDim, new RectangleF(50 + tw + 10, 1, 200, h), Theme.Left);

            Form f = FindForm();
            bool max = f != null && f.WindowState == FormWindowState.Maximized;
            for (int i = 0; i < 3; i++)
            {
                RectangleF b = Btn(i, w);
                float hv = _hov[i].Value, pv = _prs[i].Value;
                if (hv > 0.003f)
                {
                    Color bg = i == 2 ? Theme.Lerp(CloseRed, ClosePress, pv) : Theme.Lerp(Theme.Field, Theme.Off, pv);
                    Theme.FillRound(g, b, 0f, Theme.WithAlpha(bg, (int)(bg.A * hv)));
                }
                using var pen = new Pen(i == 2 ? Theme.Lerp(Theme.TextSecondary, Color.White, hv) : Theme.Lerp(Theme.TextSecondary, Theme.Text, hv), 1.2f);
                float cx = b.X + 23, cy = 22;
                if (i == 0) g.DrawLine(pen, cx - 5, cy, cx + 5, cy);
                else if (i == 1)
                {
                    if (max)
                    {
                        g.DrawRectangle(pen, cx - 5, cy - 2, 7, 7);
                        g.DrawLines(pen, new[] { new PointF(cx - 2, cy - 2), new PointF(cx - 2, cy - 5), new PointF(cx + 5, cy - 5), new PointF(cx + 5, cy + 2), new PointF(cx + 2, cy + 2) });
                    }
                    else g.DrawRectangle(pen, cx - 5, cy - 5, 10, 10);
                }
                else
                {
                    g.DrawLine(pen, cx - 5, cy - 5, cx + 5, cy + 5);
                    g.DrawLine(pen, cx + 5, cy - 5, cx - 5, cy + 5);
                }
            }
        }

        private int Hit(Point p)
        {
            float w = Width / K;
            PointF l = L(p);
            for (int i = 0; i < 3; i++) if (Btn(i, w).Contains(l)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int i = Hit(e.Location);
            if (i != _hover) { _hover = i; SyncAnim(); }
        }

        // Ziele der Tweens aus Hover-/Press-Zustand ableiten.
        private void SyncAnim()
        {
            for (int i = 0; i < 3; i++)
            {
                _hov[i].Go(_hover == i ? 1f : 0f, Motion.Hover, Ease.Smooth);
                _prs[i].Go(_down == i && _hover == i ? 1f : 0f, Motion.Press, Ease.Smooth);
            }
            Kick();
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = -1; SyncAnim(); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left) { _down = Hit(e.Location); SyncAnim(); }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            _down = -1;
            SyncAnim();
            Form f = FindForm();
            if (f == null) return;
            switch (Hit(e.Location))
            {
                case 0: f.WindowState = FormWindowState.Minimized; break;
                case 1: f.WindowState = f.WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized; Invalidate(); break;
                case 2: f.Close(); break;
            }
        }

        // Ausserhalb der Knoepfe (und im oberen Resize-Streifen) den Klick an das Fenster durchreichen (Ziehen/Snap).
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0084) // WM_NCHITTEST
            {
                Point p = PointToClient(new Point((short)(m.LParam.ToInt64() & 0xFFFF), (short)((m.LParam.ToInt64() >> 16) & 0xFFFF)));
                if (Hit(p) < 0 || p.Y < 4) { m.Result = new IntPtr(-1); return; } // HTTRANSPARENT
            }
            base.WndProc(ref m);
        }
    }

    internal sealed class PillTabBar : UiControl
    {
        private readonly Tween _x, _w;
        private Tween[] _hov = Array.Empty<Tween>(), _act = Array.Empty<Tween>(); // Hover / aktiv je Tab
        private int _sel, _hover = -1;

        public string[] Tabs { get; set; } = Array.Empty<string>();
        public event Action<int> SelectedChanged;

        public PillTabBar()
        {
            TabStop = true;
            _x = NewTween(0f);
            _w = NewTween(0f);
            Cursor = Cursors.Hand;
        }

        public const float GlowPad = 18f; // Raum rund um die Leiste fuer den Schatten der aktiven Pille

        public override float LogicalHeight(float w) => 52f + 2 * GlowPad;

        private float TabW(int i) => Measure.Text(Tabs[i], Theme.Ui(14f, FontStyle.Bold)).Width + 44f;

        public override float PreferredLogicalWidth => 12f + Tabs.Select((t, i) => TabW(i)).Sum() + 4f * Math.Max(0, Tabs.Length - 1) + 2 * GlowPad;

        private RectangleF TabRect(int i)
        {
            float x = 6;
            for (int j = 0; j < i; j++) x += TabW(j) + 4;
            return new RectangleF(x, 6, TabW(i), 40);
        }

        // Tween-Felder passend zur Tab-Anzahl anlegen (Tabs wird nachtraeglich gesetzt).
        private void EnsureTweens()
        {
            if (_hov.Length == Tabs.Length) return;
            _hov = new Tween[Tabs.Length];
            _act = new Tween[Tabs.Length];
            for (int i = 0; i < Tabs.Length; i++) { _hov[i] = NewTween(0f); _act[i] = NewTween(i == _sel ? 1f : 0f); }
        }

        public int SelectedIndex
        {
            get => _sel;
            set
            {
                _sel = value;
                EnsureTweens();
                for (int i = 0; i < _act.Length; i++) _act[i].Go(i == value ? 1f : 0f, Motion.Page, Ease.Smooth);
                RectangleF r = TabRect(value);
                _x.Go(r.X, Motion.Page, Ease.Smooth);
                _w.Go(r.Width, Motion.Page, Ease.Smooth);
                Kick();
            }
        }

        public void Snap()
        {
            EnsureTweens();
            RectangleF r = TabRect(_sel);
            _x.Set(r.X);
            _w.Set(r.Width);
            for (int i = 0; i < _act.Length; i++) _act[i].Set(i == _sel ? 1f : 0f);
            Invalidate();
        }

        protected override void Draw(Graphics g, float w, float h)
        {
            g.TranslateTransform(GlowPad, GlowPad);
            w -= 2 * GlowPad;
            h -= 2 * GlowPad;
            var bar = new RectangleF(0, 0, w, h);
            Theme.FillRound(g, bar, h / 2f, Theme.Card);

            // aktive Pille mit Schatten (0 6 20 rgba(108,92,245,.35))
            var pill = new RectangleF(_x.Value, 6, _w.Value, 40);
            for (int i = 6; i >= 1; i--)
            {
                Theme.FillRound(g, new RectangleF(pill.X - i * 1.5f, pill.Y - i * 1.5f, pill.Width + i * 3f, pill.Height + i * 3f), 20f + i * 1.5f, Color.FromArgb(7, 108, 92, 245)); // mittig um die Pille
            }
            Theme.FillRoundGradient(g, pill, 20f, Theme.Accent1, Theme.Accent2);

            EnsureTweens();
            for (int i = 0; i < Tabs.Length; i++)
            {
                RectangleF r = TabRect(i);
                float act = _act[i].Value, hv = _hov[i].Value * (1f - act);
                // Text der aktiven Pille liegt auf dem Verlauf (weiss), sonst gedaempft / bei Hover hell.
                float overlap = Math.Max(0f, Math.Min(r.Right, pill.Right) - Math.Max(r.X, pill.X)) / r.Width;
                if (hv > 0.003f) Theme.FillRound(g, r, 20f, Theme.WithAlpha(Theme.Field, (int)(Theme.Field.A * hv)));
                Color c = Theme.Lerp(Theme.TextDim, Theme.Text, hv);
                float white = Math.Clamp(overlap * 1.4f, 0f, 1f);
                if (overlap > 0.5f) white = Math.Max(white, overlap);
                c = Theme.Lerp(c, Color.White, white);
                Theme.Text_(g, Tabs[i], Theme.Ui(14f, act >= 0.5f ? FontStyle.Bold : FontStyle.Regular), c, r, Theme.Center);
            }
            if (ShowFocus) Theme.StrokeRound(g, RectangleF.Inflate(bar, -1, -1), h / 2f, Theme.AccentSolid, 2f);
        }

        private int Hit(Point p)
        {
            PointF l = L(p);
            l = new PointF(l.X - GlowPad, l.Y - GlowPad);
            for (int i = 0; i < Tabs.Length; i++) if (TabRect(i).Contains(l)) return i;
            return -1;
        }

        private void SetHover(int i)
        {
            if (i == _hover) return;
            _hover = i;
            EnsureTweens();
            for (int j = 0; j < _hov.Length; j++) _hov[j].Go(j == i ? 1f : 0f, Motion.Hover, Ease.Smooth);
            Kick();
        }

        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); SetHover(Hit(e.Location)); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); SetHover(-1); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            int i = Hit(e.Location);
            if (e.Button == MouseButtons.Left && i >= 0) { Focus(); Select_(i); }
        }

        public void Select_(int i)
        {
            if (i < 0 || i >= Tabs.Length || i == _sel) return;
            SelectedIndex = i;
            SelectedChanged?.Invoke(i);
        }

        protected override bool IsInputKey(Keys k) => k is Keys.Left or Keys.Right || base.IsInputKey(k);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Left) { Select_(Math.Max(0, _sel - 1)); e.Handled = true; }
            else if (e.KeyCode == Keys.Right) { Select_(Math.Min(Tabs.Length - 1, _sel + 1)); e.Handled = true; }
        }
    }

    internal sealed class ProfileSwitcher : UiControl
    {
        private readonly Tween _hover, _press, _open; // Hover / gedrueckt / Menue offen (Chevron dreht)

        public string ProfileName { get; set; } = "Default";
        public Func<IList<string>> GetProfiles { get; set; }
        public event Action<string> Picked;

        public ProfileSwitcher() { TabStop = true; Cursor = Cursors.Hand; _hover = NewTween(0f); _press = NewTween(0f); _open = NewTween(0f); }

        public override float LogicalHeight(float w) => 46f;

        public override float PreferredLogicalWidth =>
            18f + Measure.Text("Profil", Theme.Ui(12f)).Width + 10f + Measure.Text(ProfileName, Theme.Ui(14f, FontStyle.Bold)).Width + 10f + 30f + 8f;

        protected override void Draw(Graphics g, float w, float h)
        {
            var r = new RectangleF(0, 0, w, h);
            Theme.FillRound(g, r, h / 2f, Theme.Lerp(Theme.Card, Theme.CardHover, Math.Max(_hover.Value * 0.6f, _open.Value)));
            float x = 18;
            float lw = Measure.Text("Profil", Theme.Ui(12f)).Width;
            Theme.Text_(g, "Profil", Theme.Ui(12f), Theme.TextDim, new RectangleF(x, 0, lw + 4, h), Theme.Left);
            x += lw + 10;
            float nw = Measure.Text(ProfileName, Theme.Ui(14f, FontStyle.Bold)).Width;
            Theme.Text_(g, ProfileName, Theme.Ui(14f, FontStyle.Bold), Theme.Text, new RectangleF(x, 0, nw + 6, h), Theme.Left);

            var btn = new RectangleF(w - 8 - 30, 8, 30, 30);
            Color bc = Theme.Lerp(Theme.Field, Theme.Off, Math.Max(_hover.Value, _open.Value));
            using (var b = new SolidBrush(Theme.Lerp(bc, Theme.TextFaint, _press.Value * 0.3f))) g.FillEllipse(b, btn);
            using var pen = new Pen(Theme.AccentText, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            float cx = btn.X + 15, cy = btn.Y + 15;
            var st = g.Save();
            g.TranslateTransform(cx, cy);
            g.RotateTransform(180f * _open.Value); // Chevron dreht, solange das Menue offen ist
            g.DrawLines(pen, new[] { new PointF(-4.5f, -2.2f), new PointF(0, 2.4f), new PointF(4.5f, -2.2f) });
            g.Restore(st);
            FocusRing(g, r, h / 2f);
        }

        private void Open()
        {
            IList<string> names = GetProfiles?.Invoke();
            if (names == null || names.Count == 0) return;
            int sel = names.ToList().FindIndex(n => string.Equals(n, ProfileName, StringComparison.OrdinalIgnoreCase));
            Rectangle scr = RectangleToScreen(new Rectangle(0, 0, Width, Height));
            int width = Math.Max(scr.Width, (int)(240 * K));
            // Chevron dreht, bis das Menue wieder geschlossen ist.
            _open.Go(1f, Motion.State, Ease.Smooth);
            Kick();
            PopupMenu.ShowBelow(this, new Rectangle(scr.Right - width, scr.Y, width, scr.Height), names, sel, K, i => Picked?.Invoke(names[i]), () =>
            {
                if (IsDisposed) return;
                _open.Go(0f, Motion.State, Ease.Smooth);
                Kick();
            });
        }

        private void Release() { _press.Go(0f, Motion.Press, Ease.Smooth); Kick(); }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover.Go(1f, Motion.Hover, Ease.Smooth); Kick(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover.Go(0f, Motion.Hover, Ease.Smooth); Release(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); Release(); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            _press.Go(1f, Motion.Press, Ease.Smooth);
            Kick();
            Focus();
            Open();
        }
        protected override bool IsInputKey(Keys k) => k is Keys.Space or Keys.Enter or Keys.Down || base.IsInputKey(k);
        protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode is Keys.Space or Keys.Enter or Keys.Down) { Open(); e.Handled = true; } }
    }

    // Farb-Popover: Hex-Eingabe + Preset-Swatches (+ "Weitere Farben").
    internal sealed class ColorPopup : Form, IBackdrop
    {
        private readonly Action<Color> _apply;
        private readonly float _k;
        private readonly TextBox _hex;
        private readonly byte _alpha;
        private bool _loading, _fading, _closeNow; // Ausblend-Animation laeuft / echtes Schliessen erlaubt
        private bool _dialogOpen; // Systemdialog (Weitere Farben) offen
        public Color Backdrop => Theme.Card;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x20000;
                cp.ExStyle |= 0x80;
                return cp;
            }
        }

        public ColorPopup(Color current, float k, Action<Color> apply)
        {
            _k = k;
            _apply = apply;
            _alpha = current.A;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            DoubleBuffered = true;
            Opacity = 0; // Layered-Stil von Anfang an, kein Aufblitzen vor dem Einblenden (OnLoad)
            BackColor = Theme.Card;
            ClientSize = new Size((int)(300 * k), (int)(172 * k));

            _hex = new TextBox
            {
                BorderStyle = BorderStyle.None,
                BackColor = Theme.Field,
                ForeColor = Theme.Text,
                Font = new Font(Theme.Mono(14f).FontFamily, 14f * k, FontStyle.Bold, GraphicsUnit.Pixel),
                Text = "#" + (current.ToArgb() & 0xFFFFFF).ToString("X6"),
                MaxLength = 7,
                Bounds = new Rectangle((int)(38 * k), (int)(58 * k), (int)(220 * k), (int)(22 * k)),
            };
            _hex.TextChanged += (s, e) => TryApplyHex();
            _hex.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { Close(); e.SuppressKeyPress = true; } };
            Controls.Add(_hex);

            var presets = new SwatchPresets { Bounds = new Rectangle((int)(22 * k), (int)(106 * k), (int)(256 * k), (int)(30 * k)) };
            presets.Chosen += c => { SetHex(c); _apply(Color.FromArgb(_alpha, c)); };
            presets.CustomClicked += () =>
            {
                // Systemdialog oeffnet -> Popup verliert Aktivierung; Schliessen waehrenddessen unterdruecken
                _dialogOpen = true;
                try
                {
                    using var dlg = new ColorDialog { Color = Color.FromArgb(255, ParseOr(current)), FullOpen = true };
                    if (dlg.ShowDialog(this) == DialogResult.OK) { SetHex(dlg.Color); _apply(Color.FromArgb(_alpha, dlg.Color)); }
                }
                finally
                {
                    _dialogOpen = false;
                    if (!IsDisposed && IsHandleCreated) { Activate(); _hex.Focus(); }
                }
            };
            Controls.Add(presets);
        }

        private static Color ParseOr(Color fallback) => fallback;

        private void SetHex(Color c)
        {
            _loading = true;
            _hex.Text = "#" + (c.ToArgb() & 0xFFFFFF).ToString("X6");
            _loading = false;
        }

        private void TryApplyHex()
        {
            if (_loading) return;
            string t = _hex.Text.Trim().TrimStart('#');
            if (t.Length == 6 && int.TryParse(t, System.Globalization.NumberStyles.HexNumber, null, out int rgb))
            {
                _apply(Color.FromArgb(_alpha, (rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF));
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int round = 2;
            Native.DwmSetWindowAttribute(Handle, 33, ref round, 4);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            PopupAnim.FadeIn(this);
        }

        // Schliessen ausblenden: erst abbrechen, nach dem Fade wirklich schliessen (Besitzer-/App-Ende sofort).
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_closeNow && !e.Cancel && !Theme.ReducedMotion && IsHandleCreated && Visible
                && e.CloseReason is CloseReason.None or CloseReason.UserClosing)
            {
                e.Cancel = true;
                if (!_fading)
                {
                    _fading = true;
                    PopupAnim.FadeOut(this, () => { _closeNow = true; Close(); });
                }
            }
            base.OnFormClosing(e);
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (_dialogOpen) return; // Farbdialog offen: Popup bleibt bestehen
            Close();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.Clear(Theme.Card);
            g.ScaleTransform(_k, _k);
            Theme.Text_(g, "Farbe", Theme.Ui(15f, FontStyle.Bold), Theme.Text, new RectangleF(22, 16, 200, 26), Theme.Left);
            Theme.FillRound(g, new RectangleF(22, 50, 256, 38), 14f, Theme.Field);
            Theme.Text_(g, "Hex", Theme.Ui(12f), Theme.TextDim, new RectangleF(34, 50, 40, 38), Theme.Left);
            g.ResetTransform();
            using var pen = new Pen(Theme.Divider);
            g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { Close(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }

    // Dunkle Dialoge (Bestaetigen / Texteingabe / Hinweis), bestaetigungspflichtige Aktionen laufen hierueber.
    internal sealed class DarkDialog : Form, IBackdrop
    {
        public Color Backdrop => Theme.Card;
        private readonly float _k;
        private readonly string _title, _message;
        private readonly TextBox _input;
        private bool _fading, _closeNow; // Ausblend-Animation laeuft / echtes Schliessen erlaubt
        public string Value => _input?.Text ?? "";

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x20000;
                return cp;
            }
        }

        private DarkDialog(Control owner, string title, string message, string okText, ButtonKind okKind, bool cancel, string input, string cancelText = "Abbrechen", bool appWindow = false)
        {
            _k = Math.Max(0.5f, (owner?.DeviceDpi ?? DeviceDpi) / 96f);
            _title = title;
            _message = message;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = appWindow; // Update-Hinweis: im Taskbar auffindbar, nicht topmost
            StartPosition = FormStartPosition.CenterParent;
            TopMost = !appWindow;
            DoubleBuffered = true;
            Opacity = 0; // Layered-Stil von Anfang an, kein Aufblitzen vor dem Einblenden (OnLoad)
            BackColor = Theme.Card;

            float width = 420f;
            float msgH = string.IsNullOrEmpty(message) ? 0 : Measure.Text(message, Theme.Ui(14f), width - 52).Height + 6;
            float y = 26 + 30 + 10 + msgH;
            if (input != null)
            {
                _input = new TextBox
                {
                    BorderStyle = BorderStyle.None,
                    BackColor = Theme.Field,
                    ForeColor = Theme.Text,
                    Font = new Font(Theme.Ui(14f).FontFamily, 14f * _k, FontStyle.Regular, GraphicsUnit.Pixel),
                    Text = input,
                    Bounds = new Rectangle((int)(40 * _k), (int)((y + 12) * _k), (int)((width - 80) * _k), (int)(22 * _k)),
                };
                Controls.Add(_input);
                y += 52 + 14;
            }
            y += 14;

            var ok = new UiButton { Caption = okText, Kind = okKind };
            var cn = new UiButton { Caption = cancelText, Kind = ButtonKind.Secondary };
            float okW = ok.PreferredLogicalWidth, cnW = cn.PreferredLogicalWidth;
            ok.Bounds = new Rectangle((int)((width - 26 - okW) * _k), (int)(y * _k), (int)(okW * _k), (int)(40 * _k));
            cn.Bounds = new Rectangle((int)((width - 26 - okW - 10 - cnW) * _k), (int)(y * _k), (int)(cnW * _k), (int)(40 * _k));
            ok.Click += (s, e) => { DialogResult = DialogResult.OK; Close(); };
            cn.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
            Controls.Add(ok);
            if (cancel) Controls.Add(cn);
            ClientSize = new Size((int)(width * _k), (int)((y + 40 + 26) * _k));
            if (_input != null) ActiveControl = _input; else ActiveControl = ok;
            AcceptButton = null;

            // Ohne Besitzer (z.B. beim Start) mittig auf dem Bildschirm unter dem Mauszeiger statt oben links.
            if (owner == null)
            {
                Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
                StartPosition = FormStartPosition.Manual;
                Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Top + (wa.Height - Height) / 2);
            }
        }

        public static bool Confirm(Control owner, string title, string message, string okText, bool danger)
        {
            using var d = new DarkDialog(owner, title, message, okText, danger ? ButtonKind.Danger : ButtonKind.Primary, true, null);
            return d.ShowDialog(owner?.FindForm()) == DialogResult.OK;
        }

        // Hinweis, nicht topmost (stoert laufende Spiele nicht), mit Taskbar-Eintrag.
        // Ohne Besitzer mittig auf dem Bildschirm; mit Besitzer (z.B. offene Einstellungen) liegt er garantiert darueber, mittig auf ihm.
        // created liefert die Dialog-Form, damit der Aufrufer sie bei Bedarf in den Vordergrund holen kann.
        public static bool Ask(Form owner, string title, string message, string okText, string cancelText, Action<Form> created = null)
        {
            using var d = new DarkDialog(owner, title, message, okText, ButtonKind.Primary, true, null, cancelText, true);
            // Topmost-Besitzer (Einstellungen): ein nicht-topmost Dialog landet sonst hinter ihm und das Modal sperrt es (Deadlock).
            if (owner != null && owner.TopMost) d.TopMost = true;
            created?.Invoke(d);
            return d.ShowDialog(owner) == DialogResult.OK;
        }

        public static void Info(Control owner, string title, string message)
        {
            using var d = new DarkDialog(owner, title, message, "OK", ButtonKind.Primary, false, null);
            d.ShowDialog(owner?.FindForm());
        }

        public static string Prompt(Control owner, string title, string initial)
        {
            using var d = new DarkDialog(owner, title, "", "OK", ButtonKind.Primary, true, initial ?? "");
            return d.ShowDialog(owner?.FindForm()) == DialogResult.OK ? d.Value : null;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int round = 2;
            Native.DwmSetWindowAttribute(Handle, 33, ref round, 4);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            PopupAnim.FadeIn(this);
        }

        // Schliessen ausblenden; das gewaehlte DialogResult wird gemerkt (Abbrechen setzt es zurueck) und danach gesetzt.
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_closeNow && !e.Cancel && !Theme.ReducedMotion && IsHandleCreated && Visible
                && e.CloseReason is CloseReason.None or CloseReason.UserClosing)
            {
                DialogResult result = DialogResult;
                e.Cancel = true;
                if (!_fading)
                {
                    _fading = true;
                    PopupAnim.FadeOut(this, () =>
                    {
                        _closeNow = true;
                        if (result != DialogResult.None) DialogResult = result;
                        Close();
                    });
                }
            }
            base.OnFormClosing(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.Clear(Theme.Card);
            g.ScaleTransform(_k, _k);
            float w = Width / _k;
            Theme.Text_(g, _title, Theme.Ui(20f, FontStyle.Bold), Theme.Text, new RectangleF(26, 22, w - 52, 32), Theme.Left);
            if (!string.IsNullOrEmpty(_message))
            {
                using var b = new SolidBrush(Theme.TextSecondary);
                using var fmt = new StringFormat(StringFormat.GenericTypographic) { Trimming = StringTrimming.None };
                g.DrawString(_message, Theme.Ui(14f), b, new RectangleF(26, 62, w - 52, 400), fmt);
            }
            if (_input != null)
            {
                float y = _input.Top / _k - 12;
                Theme.FillRound(g, new RectangleF(26, y, w - 52, 46), 14f, Theme.Field);
            }
            g.ResetTransform();
            using var pen = new Pen(Theme.Divider);
            g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); return true; }
            if (keyData == Keys.Enter && _input != null) { DialogResult = DialogResult.OK; Close(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }
}
