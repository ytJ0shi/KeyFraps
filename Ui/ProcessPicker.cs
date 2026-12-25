using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace KeyFraps.Ui
{
    // Laufende Prozesse mit sichtbarem Fenster (EnumWindows, kein Prozess-Handle) fuer die Spielzuordnung.
    internal static class WindowedProcesses
    {
        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern int GetWindowTextLengthW(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder sb, int max);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr hWnd, int index);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hWnd, int attr, out int value, int size);

        private const int GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x80, DWMWA_CLOAKED = 14;

        // Eine Zeile pro Exe (Fenstertitel des ersten Treffers), nach Name sortiert.
        public static List<(string exe, string title)> List()
        {
            var pidTitle = new Dictionary<uint, string>();
            EnumWindows((h, _) =>
            {
                if (!IsWindowVisible(h) || (GetWindowLong(h, GWL_EXSTYLE) & WS_EX_TOOLWINDOW) != 0) return true;
                if (DwmGetWindowAttribute(h, DWMWA_CLOAKED, out int cloaked, 4) == 0 && cloaked != 0) return true;
                int len = GetWindowTextLengthW(h);
                if (len <= 0) return true;
                var sb = new StringBuilder(len + 1);
                GetWindowTextW(h, sb, sb.Capacity);
                GetWindowThreadProcessId(h, out uint pid);
                pidTitle.TryAdd(pid, sb.ToString());
                return true;
            }, IntPtr.Zero);

            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (ProcessSnapshot.Entry e in ProcessSnapshot.Entries())
            {
                if (e.Pid == (uint)Environment.ProcessId || string.Equals(e.ExeName, "explorer.exe", StringComparison.OrdinalIgnoreCase)) continue;
                if (pidTitle.TryGetValue(e.Pid, out string title)) result.TryAdd(e.ExeName, title);
            }
            return result.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).Select(kv => (kv.Key, kv.Value)).ToList();
        }
    }

    // Dunkler Auswahldialog (wie DarkDialog) fuer laufende Prozesse; liefert den Exe-Namen oder null.
    internal sealed class ProcessPickerDialog : Form, IBackdrop
    {
        public Color Backdrop => Theme.Card;
        private const float Width_ = 460f, Height_ = 500f, RowH = 48f, ListTop = 70f, ListBottomPad = 90f;
        private readonly float _k;
        private readonly List<(string exe, string title)> _items;
        private readonly UiButton _ok;
        private float _scroll;
        private int _hover = -1, _sel = -1;

        public string Picked => _sel >= 0 ? _items[_sel].exe : null;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x20000;
                return cp;
            }
        }

        private ProcessPickerDialog(Control owner, List<(string exe, string title)> items)
        {
            _k = Math.Max(0.5f, (owner?.DeviceDpi ?? DeviceDpi) / 96f);
            _items = items;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            TopMost = true;
            DoubleBuffered = true;
            Opacity = 0;
            BackColor = Theme.Card;
            ClientSize = new Size((int)(Width_ * _k), (int)(Height_ * _k));

            _ok = new UiButton { Caption = "Hinzufügen", Kind = ButtonKind.Primary, Enabled = false };
            var cn = new UiButton { Caption = "Abbrechen", Kind = ButtonKind.Secondary };
            float okW = _ok.PreferredLogicalWidth, cnW = cn.PreferredLogicalWidth, y = Height_ - 26 - 40;
            _ok.Bounds = new Rectangle((int)((Width_ - 26 - okW) * _k), (int)(y * _k), (int)(okW * _k), (int)(40 * _k));
            cn.Bounds = new Rectangle((int)((Width_ - 26 - okW - 10 - cnW) * _k), (int)(y * _k), (int)(cnW * _k), (int)(40 * _k));
            _ok.Click += (s, e) => { DialogResult = DialogResult.OK; Close(); };
            cn.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
            Controls.Add(_ok);
            Controls.Add(cn);

            if (owner == null)
            {
                Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
                StartPosition = FormStartPosition.Manual;
                Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Top + (wa.Height - Height) / 2);
            }
        }

        // Zeigt die Auswahl; null bei Abbruch.
        public static string Pick(Control owner)
        {
            using var d = new ProcessPickerDialog(owner, WindowedProcesses.List());
            return d.ShowDialog(owner?.FindForm()) == DialogResult.OK ? d.Picked : null;
        }

        private float ViewH => Height_ - ListTop - ListBottomPad;
        private float MaxScroll => Math.Max(0f, _items.Count * RowH - ViewH);

        private int RowAt(Point p)
        {
            float y = p.Y / _k, x = p.X / _k;
            if (x < 26 || x > Width_ - 26 || y < ListTop || y >= ListTop + ViewH) return -1;
            int i = (int)((y - ListTop + _scroll) / RowH);
            return i >= 0 && i < _items.Count ? i : -1;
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

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int i = RowAt(e.Location);
            if (i != _hover) { _hover = i; Cursor = i >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hover != -1) { _hover = -1; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            int i = RowAt(e.Location);
            if (i < 0) return;
            _sel = i;
            _ok.Enabled = true;
            Invalidate();
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (RowAt(e.Location) >= 0 && _sel >= 0) { DialogResult = DialogResult.OK; Close(); }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            _scroll = Math.Clamp(_scroll - e.Delta / 120f * RowH, 0f, MaxScroll);
            _hover = RowAt(PointToClient(Cursor.Position));
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.Clear(Theme.Card);
            g.ScaleTransform(_k, _k);
            Theme.Text_(g, "Laufendes Programm wählen", Theme.Ui(20f, FontStyle.Bold), Theme.Text, new RectangleF(26, 22, Width_ - 52, 32), Theme.Left);

            var view = new RectangleF(26, ListTop, Width_ - 52, ViewH);
            Theme.FillRound(g, view, 14f, Theme.Field);
            if (_items.Count == 0)
            {
                Theme.Text_(g, "Keine Programme mit sichtbarem Fenster gefunden", Theme.Ui(13f), Theme.TextDim, view, Theme.Center);
            }
            else
            {
                GraphicsState st = g.Save();
                g.SetClip(view);
                for (int i = 0; i < _items.Count; i++)
                {
                    float y = ListTop + i * RowH - _scroll;
                    if (y + RowH < ListTop || y > ListTop + ViewH) continue;
                    var row = new RectangleF(view.X + 6, y + 3, view.Width - 12 - 8, RowH - 6);
                    if (i == _sel) Theme.FillRound(g, row, 10f, Theme.WithAlpha(Theme.Accent1, 70));
                    else if (i == _hover) Theme.FillRound(g, row, 10f, Theme.CardHover);
                    Theme.Text_(g, _items[i].exe, Theme.Mono(14f), Theme.Text, new RectangleF(row.X + 10, row.Y + 3, row.Width - 20, 20), Theme.Left);
                    Theme.Text_(g, _items[i].title, Theme.Ui(12f), Theme.TextSecondary, new RectangleF(row.X + 10, row.Y + 23, row.Width - 20, 18), Theme.Left);
                }
                if (MaxScroll > 0)
                {
                    float th = Math.Max(24f, ViewH * ViewH / (_items.Count * RowH));
                    float ty = ListTop + (ViewH - th) * (_scroll / MaxScroll);
                    Theme.FillRound(g, new RectangleF(view.Right - 8, ty, 4, th), 2f, Theme.ScrollThumb);
                }
                g.Restore(st);
            }
            g.ResetTransform();
            using var pen = new Pen(Theme.Divider);
            g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }
}
