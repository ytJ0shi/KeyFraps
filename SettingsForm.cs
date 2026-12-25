using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using KeyFraps.Ui;

namespace KeyFraps
{
    // Einstellungen im Tab-/Karten-Layout (Direction 1a). Alle Aenderungen wirken sofort; gespeichert wird
    // entprellt (200 ms). Settings-Logik, Persistenz und Overlay-Verhalten bleiben unveraendert.
    public sealed class SettingsForm : Form, IBackdrop
    {
        private static readonly string[] TabNames = { "Allgemein", "Profile", "Eingabe", "Darstellung", "Tasten & Layout", "Statistik" };

        private readonly AppSettings _settings;
        private readonly OverlayForm _overlay;
        private readonly PressStatsService _stats;
        private readonly ProfileManager _profiles;
        private readonly GlobalSettings _global;
        private readonly InputHub _input;
        private readonly HotkeyWindow _hotkey;
        private readonly Action _onGlobalChanged;
        private readonly UpdateService _updates;
        private UiText _updStatus;
        private UiButton _updCheck, _updInstall;

        private readonly TitleBar _title = new();
        private readonly PillTabBar _tabs = new();
        private readonly ProfileSwitcher _switcher = new();
        private readonly ScrollHost _host = new();
        private readonly Page[] _pages = new Page[6];
        private readonly List<Action> _sync = new();
        private readonly Timer _saveTimer = new() { Interval = 200 };
        private readonly Timer _tick = new() { Interval = 1000 };
        private readonly Timer _hoverTimer = new() { Interval = 33 }; // Hover-Erkennung per Cursor-Abfrage (Kinder decken die Karte ab)
        private bool _syncing;
        private DateTime _diagUntil = DateTime.MinValue;

        public Color Backdrop => Theme.Window;

        // Seitenspezifische Steuerelemente
        private RowList _profileList, _gameList, _keyList;
        private DeviceTiles _tiles;
        private ChipGroup _autoChips;
        private UiButton _diagBtn;
        private HotkeyField _hotkeyField;
        private Segmented _rateSeg, _statsScope;
        private RingChart _ring;
        private ShareBar _share;
        private StatTiles _tiles2;
        private StatBars _statBars;
        private Segmented _devSeg;
        // Statistik-Filter (null = alle; Spiel "" = kein Spiel). Gilt, solange das Fenster offen ist.
        private Dropdown _profDrop, _gameDrop, _desktopDrop;
        private readonly List<string> _desktopNames = new(); // Profilnamen zu den Desktop-Dropdown-Zeilen (Zeile 0 = "Keins")
        private string _fProfile, _fGame;
        private readonly List<string> _profFilter = new() { null }, _gameFilter = new() { null, "" };
        private bool _filterSync;
        private AreaChart _liveChart, _minChart;
        private ColumnChart _dayChart;
        // Tageszeit/Wochentag (Auswahl -1 = automatisch die staerkste Saeule)
        private BucketChart _hourChart, _wdayChart;
        private StatBars _hourBars, _wdayBars;
        private UiText _hourCap, _wdayCap;
        private StatTiles _funTiles;
        private int _hourSel = -1, _wdaySel = -1, _hourBarCount = -1, _wdayBarCount = -1;
        private readonly long[] _hourVals = new long[24], _wdayVals = new long[7];
        private static readonly string[] WdayShort = { "Mo", "Di", "Mi", "Do", "Fr", "Sa", "So" };
        private static readonly string[] WdayLong = { "Montag", "Dienstag", "Mittwoch", "Donnerstag", "Freitag", "Samstag", "Sonntag" };
        private Stepper _keyW, _keyH;
        private Dropdown _sizeDrop;
        private Dropdown _shapeDrop;
        private int _textLayer;
        private int _selColorRow = -1;
        private readonly List<(ColorRow row, Func<Color> get, Action<Color> set)> _colorRows = new();

        public SettingsForm(AppSettings settings, OverlayForm overlay, PressStatsService stats, ProfileManager profiles,
            GlobalSettings global, InputHub input, HotkeyWindow hotkey, UpdateService updates, Action onGlobalChanged)
        {
            _updates = updates;
            _settings = settings;
            _overlay = overlay;
            _stats = stats;
            _profiles = profiles;
            _global = global;
            _input = input;
            _hotkey = hotkey;
            _onGlobalChanged = onGlobalChanged;

            float k = Math.Max(1f, DeviceDpi / 96f);
            Text = "KeyFraps – Einstellungen";
            Icon = AppInfo.LoadIcon() ?? Icon;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size((int)(1200 * k), (int)(780 * k));
            MinimumSize = new Size((int)(1000 * k), (int)(680 * k));
            BackColor = Theme.Window;
            DoubleBuffered = true;
            TopMost = true;
            if (!Theme.ReducedMotion) Opacity = 0; // vor dem Handle: Fenster startet unsichtbar, OnShown blendet ein

            Controls.Add(_host);
            Controls.Add(_switcher);
            Controls.Add(_tabs);
            Controls.Add(_title);

            _tabs.Tabs = TabNames;
            _tabs.SelectedChanged += i => ShowTab(i, true);
            _switcher.GetProfiles = () => _profiles.Names();
            _switcher.Picked += n => _profiles.Activate(n);
            _switcher.ProfileName = _profiles.ActiveName;

            _pages[0] = BuildGeneral();
            _pages[1] = BuildProfiles();
            _pages[2] = BuildInput();
            _pages[3] = BuildAppearance();
            _pages[4] = BuildKeys();
            _pages[5] = BuildStats();

            _saveTimer.Tick += (s, e) => { _saveTimer.Stop(); _settings.Save(); };
            _tick.Tick += (s, e) => OnTick();
            _hoverTimer.Tick += (s, e) => UpdateCardHover();
            _idle.Tick += (s, e) => OnIdle();
            _profiles.ProfileChanged += OnProfileChanged;
            _input.ModeChanged += OnModeChanged;

            LayoutChrome();
            _tabs.Snap();
            SyncAll();
            ShowTab(0, false);
            _tick.Start();
            _hoverTimer.Start();
            _idle.Start();
        }

        #region Fensterrahmen (eigene Titelleiste, Snap, Resize)
        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.Style |= 0x00040000 | 0x00020000 | 0x00010000 | 0x00080000; // THICKFRAME | MINIMIZEBOX | MAXIMIZEBOX | SYSMENU
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Native.RoundAndDark(Handle);
            if (Perf.On) Perf.Start(this);
            var m = new Native.MARGINS { Bottom = 1 };
            Native.DwmExtendFrameIntoClientArea(Handle, ref m); // Schatten fuer das rahmenlose Fenster
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case 0x0086: // WM_NCACTIVATE: lParam = -1 verhindert, dass Windows den (inaktiven) Rahmen neu zeichnet
                    m.LParam = new IntPtr(-1);
                    base.WndProc(ref m);
                    return;
                case 0x0231: // WM_ENTERSIZEMOVE
                    _sizing = true;
                    base.WndProc(ref m);
                    return;
                case 0x0232: // WM_EXITSIZEMOVE
                    base.WndProc(ref m);
                    _sizing = false;
                    if (_host != null && !IsDisposed) LayoutChrome(); // Caches jetzt an die Endgroesse anpassen
                    return;
                case 0x0085: // WM_NCPAINT: kein nicht-Client-Bereich
                    m.Result = IntPtr.Zero;
                    return;
                case 0x0083: // WM_NCCALCSIZE: die ganze Flaeche ist Client
                    if (m.WParam != IntPtr.Zero)
                    {
                        if (WindowState == FormWindowState.Maximized)
                        {
                            uint dpi = (uint)DeviceDpi;
                            int fx = Native.GetSystemMetricsForDpi(32, dpi) + Native.GetSystemMetricsForDpi(92, dpi);
                            var r = System.Runtime.InteropServices.Marshal.PtrToStructure<RECT>(m.LParam);
                            r.Left += fx; r.Right -= fx; r.Top += fx; r.Bottom -= fx;
                            System.Runtime.InteropServices.Marshal.StructureToPtr(r, m.LParam, false);
                        }
                    }
                    m.Result = IntPtr.Zero; // auch bei wParam == 0: kein Rahmen
                    return;
                case 0x0084: // WM_NCHITTEST
                {
                    long lp = m.LParam.ToInt64();
                    Point p = PointToClient(new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF)));
                    float k = Math.Max(1f, DeviceDpi / 96f);
                    int edge = (int)(6 * k);
                    if (WindowState != FormWindowState.Maximized)
                    {
                        bool l = p.X < edge, r = p.X >= Width - edge, t = p.Y < edge, b = p.Y >= Height - edge;
                        if (t && l) { m.Result = (IntPtr)13; return; }
                        if (t && r) { m.Result = (IntPtr)14; return; }
                        if (b && l) { m.Result = (IntPtr)16; return; }
                        if (b && r) { m.Result = (IntPtr)17; return; }
                        if (l) { m.Result = (IntPtr)10; return; }
                        if (r) { m.Result = (IntPtr)11; return; }
                        if (t) { m.Result = (IntPtr)12; return; }
                        if (b) { m.Result = (IntPtr)15; return; }
                    }
                    m.Result = p.Y < (int)(44 * k) ? (IntPtr)2 : (IntPtr)1; // HTCAPTION / HTCLIENT
                    return;
                }
            }
            base.WndProc(ref m);
        }

        private bool _sizing; // Fenster wird gerade verschoben/in der Groesse gezogen

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (_host != null) LayoutChrome();
            _title?.Invalidate();
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            LayoutChrome();
            DirtyAll(); // Layout/Schrift aendern sich auch bei gleicher Hostgroesse
        }

        private void LayoutChrome()
        {
            float k = Math.Max(0.5f, DeviceDpi / 96f);
            int w = ClientSize.Width, h = ClientSize.Height;
            _title.SetBounds(0, 0, w, (int)(44 * k));

            int tabW = (int)Math.Ceiling(_tabs.PreferredLogicalWidth * k);
            int swW = (int)Math.Ceiling(_switcher.PreferredLogicalWidth * k);
            int y = (int)((44 + 14) * k);
            int gp = (int)(PillTabBar.GlowPad * k);
            _tabs.SetBounds((int)(28 * k) - gp, y - gp, tabW, (int)(52 * k) + 2 * gp);
            _switcher.SetBounds(w - (int)(28 * k) - swW, y + (int)(3 * k), swW, (int)(46 * k));

            int top = (int)((44 + 14 + 52 + 22) * k);
            _host.SetBounds((int)(28 * k), top, Math.Max(10, w - (int)(28 * k) - (int)(14 * k)), Math.Max(10, h - top));
            _host.DoLayout();
            if (_host.Size != _cacheSize)
            {
                // Host-Groesse bzw. DPI geaendert: laufendes Overlay und alle Bilder passen nicht mehr
                if (_sizing) { DropFade(); return; } // Caches erst nach dem Ziehen freigeben (WM_EXITSIZEMOVE ruft erneut auf)
                _cacheSize = _host.Size;
                DropFade();
                FreeCaches();
                KickIdle();
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.Tab)) { _tabs.Select_((_tabs.SelectedIndex + 1) % TabNames.Length); return true; }
            if (keyData == (Keys.Control | Keys.Shift | Keys.Tab)) { _tabs.Select_((_tabs.SelectedIndex + TabNames.Length - 1) % TabNames.Length); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }
        #endregion

        #region Tab-Wechsel mit Animation
        private FadeOverlay _fade;
        private int _shown = -1; // aktuell sichtbare Seite

        // Stellt sicher, dass alle Handles existieren, damit WM_PRINT ohne DoEvents ein korrektes Bild liefert.
        private static void EnsureHandles(Control c)
        {
            _ = c.Handle;
            foreach (Control ch in c.Controls) EnsureHandles(ch);
        }

        private void DropFade()
        {
            if (_fade == null) return;
            FadeOverlay f = _fade;
            _fade = null;
            Controls.Remove(f);
            f.Dispose(); // Puffer bleiben bei der Form
        }

        // Puffer (alle Host-Groesse, 32bpp opak): zwei abwechselnde Ausgangsbilder, ein Back-Buffer fuers Overlay,
        // ein Fensterpuffer fuer den PrintWindow-Rueckfall und je Seite ein Cache der Seite bei Scroll 0.
        private readonly Dib[] _oldBuf = new Dib[2];
        private int _oldIdx;
        private Dib _backBuf, _dibForm;
        private readonly Dib[] _cache = new Dib[6];
        private readonly bool[] _cacheOk = new bool[6];   // Cache entspricht dem aktuellen Inhalt der Seite
        private readonly bool[] _ready = new bool[6];     // Handles der Seite sind angelegt
        private Size _cacheSize;
        private long _lastChange;                         // letzte Wertaenderung durch den Nutzer (TickCount64)
        private IntPtr _winBrush;
        private readonly Timer _idle = new() { Interval = 120 };

        private static Dib Fit(ref Dib d, int w, int h)
        {
            w = Math.Max(1, w);
            h = Math.Max(1, h);
            if (d == null || d.W != w || d.H != h)
            {
                d?.Dispose();
                d = new Dib(w, h);
            }
            return d;
        }

        private IntPtr WinBrush() => _winBrush != IntPtr.Zero ? _winBrush : (_winBrush = Gdi.CreateSolidBrush(Gdi.Rgb(Theme.Window)));

        private void FreeCaches()
        {
            for (int i = 0; i < _cache.Length; i++) { _cache[i]?.Dispose(); _cache[i] = null; _cacheOk[i] = false; }
        }

        private void FreeBuffers()
        {
            FreeCaches();
            foreach (Dib d in _oldBuf) d?.Dispose();
            _oldBuf[0] = _oldBuf[1] = null;
            _backBuf?.Dispose();
            _dibForm?.Dispose();
            _backBuf = _dibForm = null;
            if (_winBrush != IntPtr.Zero) { Gdi.DeleteObject(_winBrush); _winBrush = IntPtr.Zero; }
        }

        private void Dirty(int i)
        {
            if (i < 0 || i >= _cacheOk.Length) return;
            _cacheOk[i] = false;
            KickIdle();
        }

        private void DirtyAll()
        {
            for (int i = 0; i < _cacheOk.Length; i++) _cacheOk[i] = false;
            KickIdle();
        }

        private void KickIdle()
        {
            if (!_idle.Enabled && !IsDisposed) _idle.Start();
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct LASTINPUTINFO { public int cbSize; public uint dwTime; }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);

        // ms seit der letzten Maus-/Tastatureingabe (systemweit)
        private static long IdleMs()
        {
            var li = new LASTINPUTINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<LASTINPUTINFO>() };
            return GetLastInputInfo(ref li) ? unchecked((uint)Environment.TickCount - li.dwTime) : 0;
        }

        // WM_PRINT direkt in den Speicher-DC (wie DrawToBitmap, aber ohne Zwischenbitmap und Kopien)
        private static void PrintTo(Control c, Dib d)
        {
            Gdi.SendMessage(c.Handle, 0x0317, d.Hdc, (IntPtr)(0x10 | 0x04 | 0x08 | 0x02)); // PRF_CHILDREN | CLIENT | ERASEBKGND | NONCLIENT
        }

        private static int WinRgb => (Theme.Window.R << 16) | (Theme.Window.G << 8) | Theme.Window.B;

        // Plausibilitaet: Pixel in der Scroll-Gasse ist immer Fensterfarbe; die Mitte einer sichtbaren Karte nie
        // (sonst fehlen die Kind-Fenster im Bild).
        private bool Plausible(Dib d, int page)
        {
            float k = Math.Max(1f, DeviceDpi / 96f);
            if (d.Pixel(Math.Max(0, d.W - (int)(12 * k)), d.H / 2) != WinRgb) return false;
            if (page < 0) return true;
            foreach (Card c in _pages[page].Cards)
            {
                Rectangle r = Rectangle.Intersect(_host.RectangleToClient(c.RectangleToScreen(c.ClientRectangle)), new Rectangle(0, 0, d.W, d.H));
                if (r.Width < 16 || r.Height < 16) continue;
                return d.Pixel(r.X + r.Width / 2, r.Y + r.Height / 2) != WinRgb;
            }
            return true;
        }

        // Schnellster Weg: BitBlt aus dem Fenster-DC (der DWM-Fensterpuffer enthaelt schon alle Kind-Fenster), ~1 ms.
        private bool CaptureBlt(Dib dst)
        {
            // DCX_PARENTCLIP | DCX_CACHE: Ursprung = Host, Clipping des Elternfensters (WS_CLIPCHILDREN der Form wird ignoriert)
            IntPtr dc = Gdi.GetDCEx(_host.Handle, IntPtr.Zero, 0x20 | 0x02);
            if (dc == IntPtr.Zero) return false;
            try { return Gdi.BitBlt(dst.Hdc, 0, 0, dst.W, dst.H, dc, 0, 0, Gdi.SrcCopy); }
            finally { Gdi.ReleaseDC(_host.Handle, dc); }
        }

        // Rueckfall: PrintWindow(PW_RENDERFULLCONTENT) des ganzen Fensters, dann den Host-Ausschnitt kopieren.
        private bool CapturePrintWindow(Dib dst)
        {
            if (!GetWindowRect(Handle, out RECT wr)) return false;
            Dib full = Fit(ref _dibForm, wr.Right - wr.Left, wr.Bottom - wr.Top);
            if (!PrintWindow(Handle, full.Hdc, 2)) return false;
            Point org = PointToScreen(Point.Empty);
            int sx = _host.Left + org.X - wr.Left, sy = _host.Top + org.Y - wr.Top;
            return Gdi.BitBlt(dst.Hdc, 0, 0, dst.W, dst.H, full.Hdc, sx, sy, Gdi.SrcCopy);
        }

        // Sichtbares Bild des Hosts: BitBlt -> PrintWindow -> WM_PRINT (Neuzeichnen, teuer). true = BitBlt hat gereicht.
        private bool CaptureHost(Dib dst, int page, string perfKey)
        {
            long pt = Perf.On ? Perf.Stamp() : 0;
            string how = "bitblt";
            bool blt = false;
            try { blt = CaptureBlt(dst) && Plausible(dst, page); } catch { }
            if (!blt)
            {
                how = "printwindow";
                bool pw = false;
                try { pw = CapturePrintWindow(dst) && Plausible(dst, page); } catch { }
                if (!pw)
                {
                    how = "print";
                    Gdi.Fill(dst.Hdc, dst.W, dst.H, WinBrush());
                    PrintTo(_host, dst);
                }
            }
            if (Perf.On) Perf.Add(perfKey + ":" + how, pt);
            return blt;
        }

        // Cache der Seite i, falls gueltig und passend (sonst null)
        private Dib CacheFor(int i)
        {
            Dib d = _cache[i];
            return _cacheOk[i] && d != null && d.W == _host.Width && d.H == _host.Height ? d : null;
        }

        // Ein Leerlauf-Schritt fuer die (nicht sichtbare) Seite i: erst Handles anlegen, danach Bild bei Scroll 0 rendern.
        // Rueckgabe: true = es gab etwas zu tun.
        private bool BuildOne(int i)
        {
            Page p = _pages[i];
            if (p.DeviceDpi != DeviceDpi) return false; // ausgehaengte Seiten bekommen die DPI erst beim Anzeigen
            long pt = Perf.On ? Perf.Stamp() : 0;
            if (!_ready[i])
            {
                EnsureHandles(p);
                _ready[i] = true;
                if (Perf.On) Perf.Add("idle:handles", pt);
                return true;
            }
            Size sz = _host.PageSize(p);
            p.SetBounds(0, 0, sz.Width, sz.Height);
            p.PerformLayout();
            Dib d = Fit(ref _cache[i], _host.Width, _host.Height);
            Gdi.Fill(d.Hdc, d.W, d.H, WinBrush());
            PrintTo(p, d);
            _cacheOk[i] = true;
            if (Perf.On) Perf.Add("idle:render", pt);
            return true;
        }

        private void OnIdle()
        {
            if (IsDisposed || !IsHandleCreated || !Visible || WindowState == FormWindowState.Minimized || _fadingOut || Theme.ReducedMotion) return;
            if (_fade != null || Animator.Busy || _host.Scrolling || _sizing || IdleMs() < 1500) return;
            // Vorrendern blockiert den UI-Thread: nur im Vordergrund und wenn die Maus nicht ueber dem Inhalt ist.
            if (ActiveForm != this || _host.RectangleToScreen(_host.ClientRectangle).Contains(Cursor.Position)) return;
            for (int i = 0; i < _pages.Length; i++)
            {
                if (i == _shown || (_cacheOk[i] && _ready[i])) continue;
                try
                {
                    if (BuildOne(i)) return;
                }
                catch
                {
                    _cacheOk[i] = false;
                }
            }
            _idle.Stop(); // alles aktuell; eine Invalidierung startet den Timer wieder
        }

        private void ShowTab(int i, bool animate)
        {
            long tabStart = Perf.On ? Perf.Stamp() : 0;
            int from = _shown;
            _shown = i;
            bool anim = animate && !Theme.ReducedMotion && IsHandleCreated && Visible && from >= 0 && from != i;
            Dib oldImg = null;
            bool fromBlt = false;
            if (anim)
            {
                try
                {
                    // Ausgangsbild: laufende Ueberblendung (aktueller Zwischenstand) oder die sichtbare Seite
                    _oldIdx ^= 1; // das Bild, das ein laufendes Overlay noch haelt, bleibt unberuehrt
                    oldImg = Fit(ref _oldBuf[_oldIdx], _host.Width, _host.Height);
                    if (_fade != null) _fade.SnapshotTo(oldImg);
                    else fromBlt = CaptureHost(oldImg, from, "tab:snapOld");
                }
                catch
                {
                    oldImg = null;
                    anim = false;
                }
            }
            DropFade();
            Page page = _pages[i];
            if (i == 5 && RefreshStats()) _cacheOk[5] = false; // Statistik beim Betreten aktualisieren; ein altes Seitenbild ist dann ungueltig

            if (!anim)
            {
                _host.Content = page;
                Dirty(from);
                return;
            }

            try
            {
                // 1) Overlay mit dem Ausgangsbild sofort zeigen (Frame 0), erst danach darunter austauschen
                long pt = Perf.On ? Perf.Stamp() : 0;
                Dib back = Fit(ref _backBuf, _host.Width, _host.Height);
                var overlay = new FadeOverlay(oldImg, back, Math.Max(1f, DeviceDpi / 96f)) { Bounds = _host.Bounds };
                _fade = overlay;
                Controls.Add(overlay);
                overlay.BringToFront();
                overlay.Finished += () => { if (_fade == overlay) { _fade = null; Controls.Remove(overlay); overlay.Dispose(); } };
                if (Perf.On) Perf.Add("tab:overlayCreate", pt);
                if (overlay.IsHandleCreated) overlay.Update(); // erster Frame jetzt, nicht erst nach dem Umbau
                if (Perf.On) Perf.Add("tab:firstFrame", tabStart);

                // 2) Inhalt tauschen (liegt komplett hinter dem Overlay)
                pt = Perf.On ? Perf.Stamp() : 0;
                _host.Content = page;
                if (Perf.On) Perf.Add("tab:swap", pt);
                pt = Perf.On ? Perf.Stamp() : 0;
                if (!_ready[i])
                {
                    EnsureHandles(page);
                    _ready[i] = true;
                    _host.DoLayout();
                }
                var rects = page.Cards.Select(c => _host.RectangleToClient(c.RectangleToScreen(c.ClientRectangle))).ToList();
                if (Perf.On) Perf.Add("tab:layout", pt);

                // 3) neue Seite: Cache sofort, sonst im naechsten Takt rendern, waehrend die alte noch ausblendet
                Dib cached = CacheFor(i);
                if (cached != null)
                {
                    if (Perf.On) Perf.AddMs("tab:cacheHit", 0);
                    overlay.SetIncoming(cached, rects);
                    overlay.Start();
                }
                else
                {
                    if (Perf.On) Perf.AddMs("tab:cacheMiss", 0);
                    overlay.Start();
                    Animator.Run(() =>
                    {
                        if (_fade != overlay || overlay.IsDisposed) return false;
                        try
                        {
                            long rt = Perf.On ? Perf.Stamp() : 0;
                            Dib d = Fit(ref _cache[i], _host.Width, _host.Height);
                            Gdi.Fill(d.Hdc, d.W, d.H, WinBrush());
                            PrintTo(_host, d); // die Seite liegt bei Scroll 0 -> zugleich ihr Cache
                            _cacheOk[i] = true;
                            if (Perf.On) Perf.Add("tab:snapNew:print", rt);
                            overlay.SetIncoming(d, rects);
                        }
                        catch
                        {
                            DropFade();
                        }
                        return false;
                    });
                }
                if (Perf.On) Perf.Add("tab:showTotal", tabStart);
            }
            catch
            {
                DropFade();
                if (_host.Content != page) _host.Content = page;
            }

            // Verlassene Seite: war das Bild stabil (kein Wert eben geaendert, Scroll 0, Maus nicht ueber dem Host),
            // wird es ihr Cache; sonst wird sie im Leerlauf neu gerendert.
            bool stable = fromBlt && _host.ScrollOffset == 0 && !_host.Scrolling
                && Environment.TickCount64 - _lastChange > 350
                && !_host.RectangleToScreen(_host.ClientRectangle).Contains(Cursor.Position);
            Dib oi = _oldBuf[_oldIdx];
            if (stable && oi != null)
            {
                Dib c = Fit(ref _cache[from], oi.W, oi.H);
                _cacheOk[from] = Gdi.BitBlt(c.Hdc, 0, 0, c.W, c.H, oi.Hdc, 0, 0, Gdi.SrcCopy);
            }
            else Dirty(from);
            KickIdle();
        }

        private void UpdateCardHover()
        {
            // Waehrend des Scrollens wandern Karten unter der Maus durch: Hover-Wechsel (teures Neuzeichnen) erst danach.
            if (!Visible || WindowState == FormWindowState.Minimized || ActiveForm != this || _host.Scrolling) return;
            Point p = Cursor.Position;
            // Frueh raus: Maus, Tab, Scroll-Stand und Inhaltshoehe unveraendert -> Hover-Ergebnis kann sich nicht aendern.
            int tab = _tabs.SelectedIndex, off = _host.ScrollOffset, ch = _host.Content?.Height ?? 0, hh = _host.Height;
            if (p == _hoverPos && tab == _hoverTab && off == _hoverOff && ch == _hoverContentH && hh == _hoverHostH) return;
            _hoverPos = p; _hoverTab = tab; _hoverOff = off; _hoverContentH = ch; _hoverHostH = hh;
            foreach (Card c in _pages[tab].Cards)
            {
                c.SetHot(c.RectangleToScreen(c.ClientRectangle).Contains(p));
            }
        }

        private Point _hoverPos = new(int.MinValue, int.MinValue);
        private int _hoverTab = -1, _hoverOff = -1, _hoverContentH = -1, _hoverHostH = -1;
        #endregion

        #region Hilfen zum Bauen
        private static T Put<T>(Control host, T c) where T : Control
        {
            host.Controls.Add(c);
            return c;
        }

        private static Card NewCard(UiStack col, string title) => Put(col, new Card(title));

        private static HRow Row(Control host, bool equal, float gap = 10f) => Put(host, new HRow { Equal = equal, Gap = gap });

        private static UiButton Btn(Control host, string text, ButtonKind kind, Action click)
        {
            var b = Put(host, new UiButton { Caption = text, Kind = kind });
            b.Click += (s, e) => click();
            return b;
        }

        // Aenderung an Profil-Settings: sofort anwenden, entprellt speichern.
        private void Changed()
        {
            if (_syncing) return;
            _lastChange = Environment.TickCount64;
            _statsKeyValid = false; // Tastenbeschriftungen o. ae. koennen sich geaendert haben
            Dirty(_shown);
            _settings.RaiseChanged();
            _saveTimer.Stop();
            _saveTimer.Start();
        }

        private void GlobalChanged()
        {
            _lastChange = Environment.TickCount64;
            _statsKeyValid = false;
            Dirty(_shown);
            _global.Save();
            _onGlobalChanged();
        }

        private SliderRow Slider(Control host, string label, double min, double max, double step, Func<double, string> fmt,
            Func<double> get, Action<double> set, Theme.GradientKind kind = Theme.GradientKind.Accent)
        {
            var s = Put(host, new SliderRow { Label = label, Min = min, Max = max, Step = step, Format = fmt, Kind = kind });
            s.ValueChanged += v => { set(v); Changed(); };
            _sync.Add(() => s.Value = get());
            return s;
        }

        private ToggleRow Toggle(Control host, string title, string hint, Func<bool> get, Action<bool> set, bool global = false)
        {
            var t = Put(host, new ToggleRow { Title = title, Hint = hint });
            t.CheckedChanged += v => { set(v); if (global) GlobalChanged(); else Changed(); };
            _sync.Add(() => t.Checked = get());
            return t;
        }

        private ColorRow AddColor(Control host, string label, Func<Color> get, Action<Color> set, bool selectable)
        {
            var row = Put(host, new ColorRow { Label = label, Color = get() });
            int idx = _colorRows.Count;
            _colorRows.Add((row, get, set));
            row.Click += (s, e) =>
            {
                if (selectable) SelectColorRow(idx);
                Rectangle scr = row.RectangleToScreen(new Rectangle(0, 0, row.Width, row.Height));
                float k = row.K;
                var pop = new ColorPopup(get(), k, c => { set(c); row.Color = c; Changed(); });
                pop.Location = new Point(scr.X + (int)(20 * k), scr.Bottom + (int)(6 * k));
                pop.Show(this);
            };
            _sync.Add(() => row.Color = get());
            return row;
        }

        private void SelectColorRow(int idx)
        {
            _selColorRow = idx;
            for (int i = 0; i < _colorRows.Count; i++)
            {
                _colorRows[i].row.Selected = i == idx;
                _colorRows[i].row.Invalidate();
            }
        }

        private SwatchPresets Presets(Control host)
        {
            var p = Put(host, new SwatchPresets());
            p.Chosen += c =>
            {
                if (_selColorRow < 0 || _selColorRow >= _colorRows.Count) SelectColorRow(0);
                var (row, get, set) = _colorRows[_selColorRow];
                if (!row.Enabled) return;
                set(Color.FromArgb(get().A, c));
                row.Color = get();
                Changed();
            };
            p.CustomClicked += () =>
            {
                if (_selColorRow < 0) SelectColorRow(0);
                var (row, get, set) = _colorRows[_selColorRow];
                using var dlg = new ColorDialog { Color = Color.FromArgb(255, get()), FullOpen = true };
                if (dlg.ShowDialog(this) == DialogResult.OK) { set(Color.FromArgb(get().A, dlg.Color)); row.Color = get(); Changed(); }
            };
            return p;
        }

        private void SyncAll()
        {
            _syncing = true;
            DirtyAll(); // Profilwechsel/Zuruecksetzen: alle Seitenbilder veraltet
            _lastChange = Environment.TickCount64;
            try
            {
                foreach (Action a in _sync) a();
                _statsKeyValid = false;
                string pn = _profiles.ActiveName;
                bool nameChanged = _switcher.ProfileName != pn;
                _switcher.ProfileName = pn;
                if (nameChanged) LayoutChrome(); // nur die Breite des Profil-Umschalters haengt vom Namen ab
                RefreshProfileLists();
                RefreshKeyList();
                RefreshInput();
                // Statistik nur aktualisieren, wenn sie sichtbar ist; beim Betreten (ShowTab) wird sie ohnehin neu berechnet.
                if (_shown == 5) RefreshStats();
                RefreshRate();
            }
            finally
            {
                _syncing = false;
            }
            Invalidate(true);
        }

        // Listen veraendern ihre Hoehe -> Spalte/Seite neu anordnen.
        private void Relayout(Control c)
        {
            for (Control p = c.Parent; p != null; p = p.Parent)
            {
                p.PerformLayout();
                if (p is Page) break;
            }
            _host.DoLayout();
            c.Invalidate();
        }
        #endregion

        #region Allgemein
        private Page BuildGeneral()
        {
            var page = new Page();
            UiStack c1 = page.AddColumn(0), c2 = page.AddColumn(1), c3 = page.AddColumn(2);

            Card sys = NewCard(c1, "System");
            Toggle(sys, "Mit Windows starten", "", () => _global.StartWithWindows, v =>
            {
                _global.StartWithWindows = v;
                StartupService.Apply(v);
            }, true);
            Toggle(sys, "Im Startmenü anzeigen", "Auffindbar über die Windows-Suche", () => _global.ShowInStartMenu, v =>
            {
                _global.ShowInStartMenu = v;
                StartupService.ApplyStartMenu(v);
            }, true);

            Card upd = NewCard(c1, "Updates");
            Put(upd, new ValueRow { Label = "Version", Value = _updates.CurrentVersion });
            _updStatus = Put(upd, new UiText { FontSize = 13f, Color = Theme.TextSecondary });
            HRow ur = Row(upd, false);
            _updCheck = Btn(ur, "Nach Updates suchen", ButtonKind.Secondary, () => _ = _updates.CheckAsync());
            _updInstall = Btn(ur, "Installieren & neu starten", ButtonKind.Primary, () => _ = _updates.InstallAsync());
            _updates.StateChanged += RefreshUpdate;
            RefreshUpdate();

            Card hk = NewCard(c2, "Hotkeys");
            Put(hk, new UiText { Value = "Modus wechseln", FontSize = 14f, Color = Theme.TextSecondary });
            _hotkeyField = Put(hk, new HotkeyField());
            _hotkeyField.Captured += (mods, vk) => SetHotkey(mods, vk);
            HRow hr = Row(hk, false);
            Btn(hr, "Ändern", ButtonKind.Secondary, () => _hotkeyField.BeginListen());
            Btn(hr, "Aus", ButtonKind.Secondary, () => SetHotkey(_global.ModeHotkeyModifiers, 0));
            _sync.Add(() =>
            {
                _hotkeyField.Modifiers = _global.ModeHotkeyModifiers;
                _hotkeyField.Vk = _global.ModeHotkeyVk;
                _hotkeyField.Registered = _hotkey.Registered;
                _hotkeyField.Invalidate();
            });

            Card streak = NewCard(c2, "Streak");
            bool hasStreak = StreakDetection.IsInstalled;
            ToggleRow streakRow = Toggle(streak, "Streak-Modus",
                hasStreak ? "Overlay im Clip-Editor an-/ausschaltbar" : "Benötigt Streak (nicht installiert)",
                () => hasStreak && _global.StreakMode, v => _global.StreakMode = v, true);
            streakRow.Enabled = hasStreak;

            Card info = NewCard(c3, "Info");
            Put(info, new ValueRow { Label = "Build", Value = AppInfo.Version });
            if (AdminMode.IsAuthorized)
            {
                // Admin-/Debug-Modus (nur auf freigegebenen Rechnern): Dauer waehlen, starten/beenden.
                var adminMin = Put(info, new Segmented { Options = new[] { "2 min", "3 min", "4 min", "5 min" }, Caption = "Admin-Modus Dauer" });
                adminMin.SelectedIndex = 1;
                UiButton adminBtn = null;
                void RefreshAdmin()
                {
                    if (adminBtn == null || adminBtn.IsDisposed) return;
                    string cap = AdminMode.IsRunning
                        ? "Admin-Modus beenden (" + AdminMode.RemainingTime.ToString(@"mm\:ss") + ")"
                        : "Admin-Modus starten";
                    if (adminBtn.Caption == cap) return;
                    adminBtn.Caption = cap;
                    adminBtn.Invalidate();
                    if (adminMin.Enabled == !AdminMode.IsRunning) return; // nur Countdown geaendert
                    adminMin.Enabled = !AdminMode.IsRunning;
                    adminMin.Invalidate();
                    Dirty(0); // Seitenbild der Allgemein-Seite veraltet
                }
                Action onAdminState = () =>
                {
                    if (IsDisposed || !IsHandleCreated) return;
                    if (InvokeRequired) BeginInvoke((Action)RefreshAdmin); else RefreshAdmin();
                };
                adminBtn = Btn(info, "Admin-Modus starten", ButtonKind.Danger, () =>
                {
                    if (AdminMode.IsRunning) AdminMode.Stop();
                    else AdminMode.Start(this, 2 + adminMin.SelectedIndex, AdminMode.GameRunningProbe);
                    RefreshAdmin();
                });
                AdminMode.StateChanged += onAdminState;
                adminBtn.Disposed += (s, e) => AdminMode.StateChanged -= onAdminState; // beim Schliessen des Fensters abmelden
                RefreshAdmin();
            }

            Card reset = NewCard(c3, "Zurücksetzen");
            Put(reset, new UiText { Value = "Setzt Darstellung, Layout und Tasten des aktuellen Profils auf die Standardwerte zurück.", FontSize = 13f, Color = Theme.TextDim });
            Btn(reset, "Profil zurücksetzen", ButtonKind.Danger, () =>
            {
                if (DarkDialog.Confirm(this, "Profil zurücksetzen?", "Alle Einstellungen des Profils \"" + _profiles.ActiveName + "\" werden auf die Standardwerte gesetzt.", "Zurücksetzen", true))
                    ResetToDefaults();
            });
            return page;
        }

        // Updates-Karte aus dem Zustand des UpdateService aktualisieren (immer UI-Thread).
        private void RefreshUpdate()
        {
            if (_updStatus == null || IsDisposed) return;
            string text;
            switch (_updates.State)
            {
                case UpdateState.NotInstalled: text = "Updates sind nur in der installierten Version verfügbar."; break;
                case UpdateState.Checking: text = "Suche nach Updates…"; break;
                case UpdateState.UpToDate: text = "Auf dem neuesten Stand"; break;
                case UpdateState.Available: text = $"Version {_updates.AvailableVersion} verfügbar"; break;
                case UpdateState.Downloading: text = $"Lade herunter… {_updates.Progress} %"; break;
                case UpdateState.ReadyToRestart: text = "Bereit – Neustart zum Installieren"; break;
                case UpdateState.Error: text = "Fehler: " + _updates.ErrorMessage; break;
                default: text = ""; break;
            }
            UpdateState st = _updates.State;
            bool canInstall = st == UpdateState.Available || st == UpdateState.ReadyToRestart;
            bool canCheck = st != UpdateState.NotInstalled && st != UpdateState.Checking && st != UpdateState.Downloading && st != UpdateState.ReadyToRestart;
            bool changed = _updStatus.Value != text || _updCheck.Enabled != canCheck || _updInstall.Enabled != canInstall;
            _updCheck.Enabled = canCheck;
            _updInstall.Enabled = canInstall;
            if (!changed) return;
            _updStatus.Value = text;
            Relayout(_updStatus); // Texthoehe kann sich aendern
            _updCheck.Invalidate();
            _updInstall.Invalidate();
            Dirty(0); // Seitenbild der Allgemein-Seite veraltet
        }

        private void SetHotkey(uint mods, int vk)
        {
            _global.ModeHotkeyModifiers = mods;
            _global.ModeHotkeyVk = vk;
            _global.Save();
            _hotkey.Set(mods, vk);
            _hotkeyField.Modifiers = mods;
            _hotkeyField.Vk = vk;
            _hotkeyField.Registered = _hotkey.Registered;
            _hotkeyField.Invalidate();
        }
        #endregion

        #region Profile
        private Page BuildProfiles()
        {
            var page = new Page();
            UiStack c1 = page.AddColumn(0), c2 = page.AddColumn(1), c3 = page.AddColumn(2);

            Card pc = NewCard(c1, "Profile");
            _profileList = Put(pc, new RowList { EmptyText = "Keine Profile" });
            _profileList.SelectedChanged += i => { if (!_syncing && i >= 0 && i < _profileList.Items.Count) _profiles.Activate(_profileList.Items[i].Text); };
            HRow pr = Row(pc, false);
            Btn(pr, "Neu", ButtonKind.Secondary, () => ProfileAction("Name des neuen Profils", "", n => _profiles.Create(n), true));
            Btn(pr, "Duplizieren", ButtonKind.Secondary, () => ProfileAction("Name der Kopie", _profiles.ActiveName + " Kopie", n => _profiles.Duplicate(_profiles.ActiveName, n), true));
            Btn(pr, "Umbenennen", ButtonKind.Secondary, () => ProfileAction("Neuer Name", _profiles.ActiveName, n => _profiles.Rename(_profiles.ActiveName, n), false));
            Btn(pr, "Löschen", ButtonKind.Danger, () =>
            {
                if (_profiles.ActiveName == ProfileManager.DefaultName)
                {
                    DarkDialog.Info(this, "Nicht möglich", "Das Default-Profil kann nicht gelöscht werden.");
                    return;
                }
                if (DarkDialog.Confirm(this, "Profil löschen?", "Das Profil \"" + _profiles.ActiveName + "\" wird endgültig gelöscht.", "Löschen", true))
                    _profiles.Delete(_profiles.ActiveName);
            });

            Card beh = NewCard(c2, "Verhalten");
            Toggle(beh, "Profil beim Spielstart automatisch laden", "", () => _global.AutoloadProfiles, v => _global.AutoloadProfiles = v, true);
            _desktopDrop = Put(beh, new Dropdown { Caption = "Desktop-Profil · wird aktiv, wenn kein Spiel läuft" });
            _desktopDrop.SelectedChanged += i =>
            {
                if (_syncing || i < 0 || i > _desktopNames.Count) return;
                _global.DesktopProfile = i == 0 ? null : _desktopNames[i - 1];
                GlobalChanged();
            };
            Toggle(beh, "Ruhemodus", "Overlay nur während eines Spiels anzeigen", () => _global.IdleMode, v => _global.IdleMode = v, true);
            var gameStart = Put(beh, new ToggleRow { Title = "KeyFraps mit diesem Spiel starten", Hint = "Overlay im Ruhemodus" });
            gameStart.CheckedChanged += v => { _profiles.Current.AutoStartWithGame = v; _profiles.SaveActive(); _onGlobalChanged(); };
            _sync.Add(() => gameStart.Checked = _profiles.Current.AutoStartWithGame);

            Card games = NewCard(c3, "Spiele");
            _gameList = Put(games, new RowList { EmptyText = "Noch keine Spiele zugeordnet", Selectable = false });
            _gameList.RemoveClicked += i =>
            {
                if (i < 0 || i >= _profiles.Current.Games.Count) return;
                _profiles.Current.Games.RemoveAt(i);
                _profiles.SaveActive();
                RefreshProfileLists();
                _onGlobalChanged();
            };
            HRow gr = Row(games, false);
            Btn(gr, "Spiel hinzufügen…", ButtonKind.Secondary, AddGame);
            Btn(gr, "Aus laufenden Prozessen…", ButtonKind.Secondary, AddRunningGame);
            return page;
        }

        private void RefreshProfileLists()
        {
            if (_profileList == null) return;
            Dirty(1);
            List<string> names = _profiles.Names();
            _profileList.Items.Clear();
            foreach (string n in names) _profileList.Items.Add(new RowItem { Text = n });
            _profileList.SelectedIndex = names.FindIndex(n => string.Equals(n, _profiles.ActiveName, StringComparison.OrdinalIgnoreCase));
            Relayout(_profileList);

            _desktopNames.Clear();
            _desktopNames.AddRange(names);
            _desktopDrop.Items.Clear();
            _desktopDrop.Items.Add("Keins");
            _desktopDrop.Items.AddRange(names);
            int di = names.FindIndex(n => string.Equals(n, _global.DesktopProfile, StringComparison.OrdinalIgnoreCase));
            _desktopDrop.SelectedIndex = di + 1; // -1 (nicht gesetzt/unbekannt) -> 0 = "Keins"

            _gameList.Items.Clear();
            foreach (string g in _profiles.Current.Games) _gameList.Items.Add(new RowItem { Text = g, Mono = true, Removable = true });
            Relayout(_gameList);
        }

        private void ProfileAction(string title, string initial, Func<string, bool> action, bool activate)
        {
            string name = DarkDialog.Prompt(this, title, initial);
            if (name == null) return;
            name = ProfileManager.Sanitize(name);
            if (name.Length == 0 || !action(name))
            {
                DarkDialog.Info(this, "Name nicht möglich", "Der Name ist ungültig oder bereits vergeben.");
                return;
            }
            if (activate) _profiles.Activate(name);
            else { _switcher.ProfileName = _profiles.ActiveName; LayoutChrome(); RefreshProfileLists(); }
        }

        // Der Datei-Dialog dient nur zum Ermitteln des Exe-Namens; der Ordner wird nicht gelesen.
        private void AddGame()
        {
            using var dlg = new OpenFileDialog { Filter = "Programm (*.exe)|*.exe", Title = "Spiel-Exe auswählen" };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            AddGameExe(System.IO.Path.GetFileName(dlg.FileName));
        }

        // Fuer Spiele, deren Prozess anders heisst als die gestartete Exe: aus Prozessen mit sichtbarem Fenster waehlen.
        private void AddRunningGame()
        {
            string exe = ProcessPickerDialog.Pick(this);
            if (exe != null) AddGameExe(exe);
        }

        private void AddGameExe(string exe)
        {
            if (_profiles.Current.Games.Contains(exe, StringComparer.OrdinalIgnoreCase)) return;
            _profiles.Current.Games.Add(exe);
            _profiles.SaveActive();
            RefreshProfileLists();
            _onGlobalChanged();
        }
        #endregion

        #region Eingabe
        private Page BuildInput()
        {
            var page = new Page();
            UiStack c12 = page.AddColumn(0, 2), c3 = page.AddColumn(2);

            Card dev = NewCard(c12, "Eingabegerät");
            _tiles = Put(dev, new DeviceTiles(_input));
            _tiles.Picked += m =>
            {
                _settings.InputMode = m;
                _input.SetMode(m);
                Changed();
            };

            Toggle(dev, "Automatisch umschalten", "Aus: manuell per Hotkey oder Tray-Menü", () => _settings.AutoSwitchModes, v =>
            {
                _settings.AutoSwitchModes = v;
                _autoChips.Enabled = v;
                _autoChips.Invalidate();
            });
            _autoChips = Put(dev, new ChipGroup());
            _autoChips.Chips.Add(new ChipGroup.Chip { Text = "Tastatur / Maus" });
            _autoChips.Chips.Add(new ChipGroup.Chip { Text = "Controller" });
            _autoChips.Chips.Add(new ChipGroup.Chip { Text = "Tablet" });
            _autoChips.Toggled += (i, on) =>
            {
                if (i == 0) _settings.AutoKeyboardMouse = on;
                else if (i == 1) _settings.AutoController = on;
                else _settings.AutoTablet = on;
                Changed();
            };
            _sync.Add(() =>
            {
                _autoChips.Chips[0].On = _settings.AutoKeyboardMouse;
                _autoChips.Chips[1].On = _settings.AutoController;
                _autoChips.Chips[2].On = _settings.AutoTablet;
                _autoChips.Enabled = _settings.AutoSwitchModes;
                _autoChips.Invalidate();
            });

            var ctype = Put(dev, new Dropdown { Caption = "Controller-Typ (Grafik)" });
            ctype.Items.AddRange(new[] { "Automatisch erkennen", "Xbox", "PlayStation" });
            ctype.SelectedChanged += i => { _settings.ControllerType = (ControllerTypeSetting)i; Changed(); };
            _sync.Add(() => ctype.SelectedIndex = (int)_settings.ControllerType);
            Slider(dev, "Stick-Ausschlag", 100, 400, 5, v => $"{v:0} %", () => Math.Round(_settings.StickTravelScale * 100), v => _settings.StickTravelScale = (float)(v / 100));
            Toggle(dev, "Touchpad-Zeichnen", "PS-Controller: Fingerbewegungen auf dem Touchpad als Striche anzeigen", () => _settings.TouchpadDrawing, v => _settings.TouchpadDrawing = v);
            Slider(dev, "Ausblendzeit Touchpad", 0.3, 10, 0.1, v => $"{v:0.0} s", () => Math.Round(_settings.TouchpadDrawFadeSeconds, 1), v => _settings.TouchpadDrawFadeSeconds = (float)v);

            HRow diag = Row(dev, false);
            _diagBtn = Btn(diag, "Controller-Diagnose · 40 s", ButtonKind.Secondary, StartDiagnose);

            Card mouse = NewCard(c3, "Maus");
            _rateSeg = Put(mouse, new Segmented { Options = new[] { "125 Hz", "250 Hz", "500 Hz", "1000 Hz" }, Caption = "Update-Rate Mauskreis" });
            _rateSeg.SelectedChanged += i =>
            {
                _settings.PollIntervalMs = new[] { 8, 4, 2, 1 }[i];
                RefreshRate();
                Changed();
            };
            Toggle(mouse, "Mauskreis anzeigen", "", () => _settings.ShowMouseCircle, v => _settings.ShowMouseCircle = v);
            Slider(mouse, "Empfindlichkeit", 1, 50, 1, v => (v / 100).ToString("0.00"), () => Math.Round(_settings.MouseSensitivity * 100), v => _settings.MouseSensitivity = (float)(v / 100));
            Slider(mouse, "Nachlauf-Dämpfung", 50, 95, 1, v => (v / 100).ToString("0.00"), () => Math.Round(_settings.MouseDecayPer16ms * 100), v => _settings.MouseDecayPer16ms = (float)(v / 100), Theme.GradientKind.Warm);
            return page;
        }

        private void RefreshRate()
        {
            if (_rateSeg == null) return;
            Dirty(2);
            int ms = Math.Max(1, _settings.PollIntervalMs);
            _rateSeg.SelectedIndex = Array.IndexOf(new[] { 8, 4, 2, 1 }, ms);
            _rateSeg.Caption = $"Update-Rate Mauskreis · {1000 / ms} Hz · {ms} ms";
            _rateSeg.Invalidate();
        }

        private void RefreshInput()
        {
            if (_tiles == null) return;
            Dirty(2);
            _tiles.Mode = _input.Mode;
            _tiles.Invalidate();
        }

        private void OnModeChanged(object sender, EventArgs e)
        {
            if (IsDisposed) return;
            if (InvokeRequired) BeginInvoke(new Action(RefreshInput)); else RefreshInput();
        }

        private void StartDiagnose()
        {
            if (DateTime.UtcNow < _diagUntil) return;
            bool ok = DarkDialog.Confirm(this, "Controller-Diagnose",
                "Nach dem Start laufen 40 Sekunden Aufzeichnung. Drücke nacheinander (je etwa 1,5 s Pause): D-Pad hoch, runter, links, rechts, Kreuz, Kreis, Quadrat, Dreieck, L1, R1, L2 (ganz), R2 (ganz), L3, R3, Share/Create, Options, PS-Taste, Touchpad.",
                "Starten", false);
            if (!ok) return;
            _input.StartHidDebug(40);
            _diagUntil = DateTime.UtcNow.AddSeconds(40);
            OnTick();
        }
        #endregion

        #region Darstellung
        private TextStyleSettings Layer => _textLayer == 0 ? _settings.LabelStyle : _settings.CpsStyle;
        private Action _syncText; // liest nur die Textebenen-Karte neu ein
        private readonly List<string> _fontNames = new(); // Schriftname je Dropdown-Zeile (null = Gruppenüberschrift)

        private Page BuildAppearance()
        {
            var page = new Page();
            UiStack c1 = page.AddColumn(0), c2 = page.AddColumn(1), c3 = page.AddColumn(2);

            Card size = NewCard(c1, "Größe & Schrift");
            Slider(size, "Gesamtgröße", 50, 300, 1, v => $"{v:0}%", () => Math.Round(_settings.Scale * 100), v => _settings.Scale = (float)(v / 100));
            Slider(size, "Tastenname", 40, 250, 1, v => $"{v:0}%", () => Math.Round(_settings.LabelFontScale * 100), v => _settings.LabelFontScale = (float)(v / 100));
            Slider(size, "CPS-Zahl", 40, 250, 1, v => $"{v:0}%", () => Math.Round(_settings.CpsFontScale * 100), v => _settings.CpsFontScale = (float)(v / 100));
            Slider(size, "Mauskreis", 50, 250, 1, v => $"{v:0}%", () => Math.Round(_settings.MouseCircleScale * 100), v => _settings.MouseCircleScale = (float)(v / 100));

            Card style = NewCard(c1, "Grafikstil");
            Toggle(style, "3D-Tasten", "Tasten als plastische Keycaps statt flacher Formen", () => _settings.Keys3D, v => _settings.Keys3D = v);
            Toggle(style, "Detaillierte Geräte", "PS5-Controller und Tablet als ausführliche Grafik", () => _settings.DeviceSkins, v => _settings.DeviceSkins = v);

            Card tone = NewCard(c1, "Glanz & Kontur");
            Slider(tone, "Glanz (3D-Tasten & Geräte)", 0, 150, 1, v => $"{v:0}%", () => Math.Round(_settings.ShinePercent), v => _settings.ShinePercent = (float)v);
            Slider(tone, "Konturbreite", 0, 3, 0.1, v => v < 0.05 ? "aus" : $"{v:0.0} px", () => Math.Round(_settings.OutlineWidth, 1), v => _settings.OutlineWidth = (float)v);

            Card fade = NewCard(c1, "Mauszeiger-Ausblendung");
            Toggle(fade, "Ausblenden bei Mauszeiger", "Overlay wird um den Mauszeiger herum durchsichtig", () => _settings.HoverFadeEnabled, v => _settings.HoverFadeEnabled = v);
            Slider(fade, "Deckkraft am Zeiger", 0, 100, 1, v => $"{v:0}%", () => Math.Round(_settings.HoverFadeOpacity), v => _settings.HoverFadeOpacity = (float)v);
            Slider(fade, "Ausblend-Radius", 30, 400, 1, v => $"{v:0} px", () => Math.Round(_settings.HoverFadeRadius), v => _settings.HoverFadeRadius = (float)v);

            Card col = NewCard(c2, "Farben");
            AddColor(col, "Idle", () => _settings.Idle, c => _settings.IdleArgb = c.ToArgb(), true);
            AddColor(col, "Aktiv (Tastendruck)", () => _settings.Active, c => _settings.ActiveArgb = c.ToArgb(), true);
            AddColor(col, "Rahmen", () => _settings.Border, c => _settings.BorderArgb = c.ToArgb(), true);
            AddColor(col, "Maus / Akzent", () => _settings.Accent, c => _settings.AccentArgb = c.ToArgb(), true);
            AddColor(col, "Fläche (Kreis & Geräte)", () => _settings.Panel, c => _settings.PanelArgb = c.ToArgb(), true);
            Presets(col);

            BuildColorAnimCard(c2, "Farbanimation", () => _settings.ColorAnim, false);

            Card txt = NewCard(c3, "Textebenen");
            var layer = Put(txt, new Segmented { Options = new[] { "Tastenname", "CPS-Zahl" }, Pill = true });
            // Ebenenwechsel: nur die Textkarte neu einlesen (statt SyncAll ueber alle Seiten)
            layer.SelectedChanged += i =>
            {
                _textLayer = i;
                if (_syncing || _syncText == null) return;
                _syncing = true;
                try { _syncText(); }
                finally { _syncing = false; }
                Dirty(_shown);
                txt.Invalidate(true);
            };
            var chips = Put(txt, new ChipGroup());
            chips.Chips.Add(new ChipGroup.Chip { Text = "Anzeigen" });
            chips.Chips.Add(new ChipGroup.Chip { Text = "Fett", Style = FontStyle.Bold });
            chips.Chips.Add(new ChipGroup.Chip { Text = "Kursiv", Style = FontStyle.Italic });
            chips.Toggled += (i, on) =>
            {
                if (i == 0) Layer.Visible = on; else if (i == 1) Layer.Bold = on; else Layer.Italic = on;
                Changed();
            };
            // Schriftart: erst die eingebetteten Schriften, dann alle installierten (Zeilen mit Strich = Gruppenüberschrift)
            _fontNames.Clear();
            var fontDrop = Put(txt, new Dropdown { Caption = "Schriftart" });
            fontDrop.Items.Add(PopupMenu.HeaderMark + " Mitgeliefert");
            _fontNames.Add(null);
            foreach (var (bn, _) in FontCatalog.Bundled) { fontDrop.Items.Add(bn); _fontNames.Add(bn); }
            fontDrop.Items.Add(PopupMenu.HeaderMark + " Auf diesem PC installiert");
            _fontNames.Add(null);
            foreach (string n in FontCatalog.InstalledNames()) { fontDrop.Items.Add(n); _fontNames.Add(n); }
            fontDrop.SelectedChanged += i =>
            {
                if (_syncing || i < 0 || i >= _fontNames.Count || _fontNames[i] == null) return;
                Layer.FontName = _fontNames[i] == FontCatalog.DefaultName ? null : _fontNames[i];
                Changed();
            };
            var fxseg = Put(txt, new Segmented { Options = new[] { "Keiner", "Schatten", "Kontur" }, Caption = "Texteffekt" });
            fxseg.SelectedChanged += i => { Layer.TextEffect = i; Changed(); };
            var hseg = Put(txt, new Segmented { Options = new[] { "Links", "Mitte", "Rechts" }, Caption = "Ausrichtung horizontal" });
            hseg.SelectedChanged += i => { Layer.HAlign = i; Changed(); };
            var vseg = Put(txt, new Segmented { Options = new[] { "Oben", "Mitte", "Unten" }, Caption = "Ausrichtung vertikal" });
            vseg.SelectedChanged += i => { Layer.VAlign = i; Changed(); };
            HRow off = Row(txt, true);
            var sx = Put(off, new Stepper { Label = "X", Min = -60, Max = 60, Step = 0.5, Decimals = 1 });
            var sy = Put(off, new Stepper { Label = "Y", Min = -60, Max = 60, Step = 0.5, Decimals = 1 });
            sx.ValueChanged += v => { Layer.OffsetX = (float)v; Changed(); };
            sy.ValueChanged += v => { Layer.OffsetY = (float)v; Changed(); };
            ColorRow tc = AddColor(txt, "Textfarbe", () => Layer.Color, c => Layer.ColorArgb = c.ToArgb(), false);

            _syncText = () =>
            {
                layer.SelectedIndex = _textLayer;
                TextStyleSettings t = Layer;
                chips.Chips[0].On = t.Visible;
                chips.Chips[1].On = t.Bold;
                chips.Chips[2].On = t.Italic;
                chips.Invalidate();
                string fam = string.IsNullOrWhiteSpace(t.FontName) ? FontCatalog.DefaultName : t.FontName;
                int fi = _fontNames.FindIndex(n => n != null && string.Equals(n, fam, StringComparison.OrdinalIgnoreCase));
                fontDrop.SelectedIndex = fi >= 0 ? fi : _fontNames.IndexOf(FontCatalog.DefaultName); // nicht mehr installiert -> Standard
                fxseg.SelectedIndex = Math.Clamp(t.TextEffect, 0, 2);
                hseg.SelectedIndex = Math.Clamp(t.HAlign, 0, 2);
                vseg.SelectedIndex = Math.Clamp(t.VAlign, 0, 2);
                sx.Value = t.OffsetX;
                sy.Value = t.OffsetY;
                tc.Color = t.Color;
            };
            _sync.Add(_syncText);

            BuildColorAnimCard(c3, "Textanimation", () => _settings.TextAnim, true);

            Card heat = NewCard(c1, "Tasten-Heatmap");
            Toggle(heat, "Aktivieren", "Ruhefarbe wird heißer bei häufigem Drücken", () => _settings.KeyHeatmapMode, v => _settings.KeyHeatmapMode = v);
            AddColor(heat, "Kalt (Tasten)", () => _settings.KeyHeatCold, c => _settings.KeyHeatColdArgb = c.ToArgb(), false);
            AddColor(heat, "Heiß (Tasten)", () => _settings.KeyHeatHot, c => _settings.KeyHeatHotArgb = c.ToArgb(), false);
            Slider(heat, "Tasten-Empfindlichkeit", 1, 100, 1, v => (v / 100).ToString("0.00"), () => Math.Round(_settings.KeyHeatGainPerPress * 100), v => _settings.KeyHeatGainPerPress = (float)(v / 100), Theme.GradientKind.Warm);
            Slider(heat, "Tasten-Abkühlzeit", 2, 120, 1, v => $"{v:0} s", () => Math.Round(_settings.KeyHeatCooldownSeconds), v => _settings.KeyHeatCooldownSeconds = (float)v, Theme.GradientKind.Warm);
            HRow r1 = Row(heat, false);
            Btn(r1, "Tasten-Heatmap zurücksetzen", ButtonKind.Secondary, () => _overlay.ResetKeyHeat());
            Card mheat = NewCard(c1,"Maus-Heatmap");
            Toggle(mheat, "Aktivieren", "Oft besuchte Bereiche im Kreis werden heiß", () => _settings.MouseHeatmapMode, v => _settings.MouseHeatmapMode = v);
            AddColor(mheat, "Kalt (Maus)", () => _settings.MouseHeatCold, c => _settings.MouseHeatColdArgb = c.ToArgb(), false);
            AddColor(mheat, "Heiß (Maus)", () => _settings.MouseHeatHot, c => _settings.MouseHeatHotArgb = c.ToArgb(), false);
            Slider(mheat, "Maus-Empfindlichkeit", 1, 30, 1, v => $"{v:0}/s", () => Math.Round(_settings.MouseHeatGainPerSecond), v => _settings.MouseHeatGainPerSecond = (float)v, Theme.GradientKind.Warm);
            Slider(mheat, "Maus-Abkühlzeit", 1, 60, 1, v => $"{v:0} s", () => Math.Round(_settings.MouseHeatCooldownSeconds), v => _settings.MouseHeatCooldownSeconds = (float)v, Theme.GradientKind.Warm);
            HRow r2 = Row(mheat, false);
            Btn(r2, "Maus-Heatmap zurücksetzen", ButtonKind.Secondary, () => _overlay.ResetMouseHeat());
            Put(mheat, new GradientLegend());
            return page;
        }
        private static readonly string[] AnimModeNames = { "Aus", "Regenbogen-Welle", "Paletten-Welle", "Farbwechsel", "Atmen", "Reaktiv (Farbe pro Druck)" };

        // Karte "Farbanimation": Modus, betroffene Farben, Tempo/Richtung/Breite, Palette.
        // text = true: eigene Karte "Textanimation" (Rolle Text, eigene Einstellungen, ohne Rollen-Auswahl).
        private void BuildColorAnimCard(UiStack column, string title, Func<ColorAnimSettings> getAnim, bool text)
        {
            Card card = NewCard(column, title);
            ColorAnimSettings A() => getAnim();

            var mode = Put(card, new Dropdown { Caption = "Modus" });
            foreach (string m in AnimModeNames) mode.Items.Add(m);
            Put(card, new UiText
            {
                Value = text
                    ? "Animiert die Textfarbe (Tastenbeschriftung, Controller-Texte) getrennt von den anderen Farben. Wellen laufen als Verlauf durch den Text."
                    : "Regenbogen- und Paletten-Welle ziehen als Verlauf über das ganze Overlay (jede Taste zeigt mehrere Farben). Eigene Farben einzelner Tasten oder Controller-Teile bleiben unverändert.",
                FontSize = 13f,
                Color = Theme.TextDim,
            });

            ChipGroup chips = text ? null : Put(card, new ChipGroup());   // Textkanal: keine Rollen-Auswahl
            string[] chipNames = { "Idle", "Aktiv", "Rahmen", "Akzent", "Fläche" };
            if (chips != null) foreach (string n in chipNames) chips.Chips.Add(new ChipGroup.Chip { Text = n });
            if (chips != null) chips.Toggled += (i, on) =>
            {
                ColorAnimSettings a = A();
                switch (i)
                {
                    case 0: a.AnimIdle = on; break;
                    case 1: a.AnimActive = on; break;
                    case 2: a.AnimBorder = on; break;
                    case 3: a.AnimAccent = on; break;
                    default: a.AnimPanel = on; break;
                }
                Changed();
            };

            SliderRow speed = Slider(card, "Tempo", 5, 500, 5, v => $"{v:0}%", () => Math.Round(A().Speed * 100), v => A().Speed = (float)(v / 100));
            SliderRow angle = Slider(card, "Wellenrichtung", 0, 355, 5, v => $"{v:0}°", () => Math.Round(A().AngleDeg / 5) * 5, v => A().AngleDeg = (float)v);
            SliderRow width = Slider(card, "Wellenbreite", 30, 600, 10, v => $"{v:0}", () => Math.Round(A().WaveWidth / 10) * 10, v => A().WaveWidth = (float)v);
            SliderRow sat = Slider(card, "Sättigung (Regenbogen)", 0, 100, 1, v => $"{v:0}%", () => Math.Round(A().Saturation * 100), v => A().Saturation = (float)(v / 100));
            SliderRow bri = Slider(card, "Helligkeit (Regenbogen)", 0, 100, 1, v => $"{v:0}%", () => Math.Round(A().Brightness * 100), v => A().Brightness = (float)(v / 100));
            SliderRow depth = Slider(card, "Tiefe (Atmen)", 0, 100, 1, v => $"{v:0}%", () => Math.Round(A().Depth * 100), v => A().Depth = (float)(v / 100));

            var count = Put(card, new Segmented { Options = new[] { "2", "3", "4", "5" }, Caption = "Anzahl Palettenfarben" });
            var palRows = new ColorRow[ColorAnimSettings.MaxPalette];
            for (int i = 0; i < palRows.Length; i++)
            {
                int idx = i;
                palRows[i] = AddColor(card, "Palette " + (i + 1), () => Color.FromArgb(255, Color.FromArgb(A().Palette[idx])),
                    c =>
                    {
                        var p = (int[])A().Palette.Clone(); // Kopie: der Overlay-Thread liest das Array parallel
                        p[idx] = Color.FromArgb(255, c).ToArgb();
                        A().Palette = p;
                    }, false);
            }
            count.SelectedChanged += i => { A().PaletteCount = i + 2; RefreshAnim(); Changed(); };
            mode.SelectedChanged += i => { A().Mode = (ColorAnimMode)i; RefreshAnim(); Changed(); };

            // Nicht benötigte Regler abblenden (Enabled), je nach Modus
            void RefreshAnim()
            {
                ColorAnimMode m = A().Mode;
                bool off = m == ColorAnimMode.Off;
                bool wave = m == ColorAnimMode.RainbowWave || m == ColorAnimMode.PaletteWave;
                bool pal = m == ColorAnimMode.PaletteWave || m == ColorAnimMode.Cycle || m == ColorAnimMode.Reactive;
                if (chips != null) chips.Enabled = !off;
                speed.Enabled = !off && m != ColorAnimMode.Reactive;
                angle.Enabled = width.Enabled = wave;
                sat.Enabled = bri.Enabled = m == ColorAnimMode.RainbowWave;
                depth.Enabled = m == ColorAnimMode.Breathe;
                count.Enabled = pal;
                for (int i = 0; i < palRows.Length; i++) palRows[i].Enabled = pal && i < A().PaletteCount;
                foreach (Control c in card.Controls) c.Invalidate();
            }
            _sync.Add(() =>
            {
                ColorAnimSettings a = A();
                mode.SelectedIndex = (int)a.Mode;
                if (chips != null)
                {
                    chips.Chips[0].On = a.AnimIdle;
                    chips.Chips[1].On = a.AnimActive;
                    chips.Chips[2].On = a.AnimBorder;
                    chips.Chips[3].On = a.AnimAccent;
                    chips.Chips[4].On = a.AnimPanel;
                }
                chips?.Invalidate();
                count.SelectedIndex = Math.Clamp(a.PaletteCount, 2, ColorAnimSettings.MaxPalette) - 2;
                RefreshAnim();
            });
        }

        #endregion

        #region Tasten & Layout
        private Page BuildKeys()
        {
            var page = new Page();
            UiStack c1 = page.AddColumn(0), c23 = page.AddColumn(1, 2);

            Card lay = NewCard(c1, "Layout");
            var edit = Put(lay, new ToggleRow { Title = "Layout bearbeiten", Hint = "Tasten und Mauskreis per Drag verschieben" });
            edit.CheckedChanged += v => _overlay.SetEditMode(v);
            Toggle(lay, "Am Raster einrasten", "", () => _settings.GridSnap, v => _settings.GridSnap = v);
            var grid = Put(lay, new Stepper { Label = "Rastergröße (px)", Min = 2, Max = 50, Step = 1, Decimals = 0 });
            grid.ValueChanged += v => { _settings.GridSize = (int)v; Changed(); };
            _sync.Add(() => grid.Value = _settings.GridSize);

            BuildControllerColors(c1);

            Card keys = NewCard(c23, "Tasten");
            HRow kb = Row(keys, false);
            Btn(kb, "Taste hinzufügen", ButtonKind.Secondary, AddKey);
            Btn(kb, "Ausgewählte entfernen", ButtonKind.Danger, RemoveSelectedKey);

            HRow sz = Row(keys, true);
            _keyW = Put(sz, new Stepper { Label = "Breite", Min = 10, Max = 330, Step = 1, Enabled = false });
            _keyH = Put(sz, new Stepper { Label = "Höhe", Min = 10, Max = 290, Step = 1, Enabled = false });
            _keyW.ValueChanged += v => { KeyBinding k = SelectedKey(); if (k != null) { k.Width = (float)v; SyncSizeDrop(k); Changed(); } };
            _keyH.ValueChanged += v => { KeyBinding k = SelectedKey(); if (k != null) { k.Height = (float)v; SyncSizeDrop(k); Changed(); } };

            Put(keys, new UiText { Value = "Größe (ausgewählte Taste)", FontSize = 14f, Color = Theme.TextSecondary });
            HRow sizeRow = Row(keys, false);
            _sizeDrop = Put(sizeRow, new Dropdown { Enabled = false, Width_ = 240f });
            foreach (var (name, _, _) in KeySizes.All) _sizeDrop.Items.Add(name);
            _sizeDrop.Items.Add(KeySizes.CustomName);
            _sizeDrop.SelectedChanged += i =>
            {
                KeyBinding k = SelectedKey();
                if (k == null || i < 0 || i >= KeySizes.All.Length) return; // Benutzerdefiniert: nichts tun
                k.Width = KeySizes.All[i].w;
                k.Height = KeySizes.All[i].h;
                _keyW.Value = k.Width;
                _keyH.Value = k.Height;
                _sizeDrop.SelectedIndex = KeySizes.IndexOf(k.Width, k.Height);
                _keyW.Invalidate();
                _keyH.Invalidate();
                Changed();
            };
            Btn(sizeRow, "Für alle", ButtonKind.Secondary, () =>
            {
                int i = _sizeDrop.SelectedIndex;
                if (i < 0 || i >= KeySizes.All.Length) return;
                foreach (KeyBinding k in _settings.Keys) { k.Width = KeySizes.All[i].w; k.Height = KeySizes.All[i].h; }
                LoadSelectedKey();
                Changed();
            });

            Put(keys, new UiText { Value = "Form (ausgewählte Taste)", FontSize = 14f, Color = Theme.TextSecondary });
            HRow shape = Row(keys, false);
            _shapeDrop = Put(shape, new Dropdown { Enabled = false, Width_ = 240f });
            foreach (var (_, name) in KeyShapes.All) _shapeDrop.Items.Add(name);
            _shapeDrop.SelectedChanged += i => { KeyBinding k = SelectedKey(); if (k != null) { k.Shape = KeyShapes.All[i].shape; Changed(); } };
            Btn(shape, "Für alle", ButtonKind.Secondary, () =>
            {
                int i = _shapeDrop.SelectedIndex;
                if (i < 0) return;
                KeyShape sh = KeyShapes.All[i].shape;
                foreach (KeyBinding k in _settings.Keys) k.Shape = sh;
                Changed();
            });
            BuildKeyColors(keys);
            _keyList = Put(keys, new RowList { EmptyText = "Keine Tasten" });
            _keyList.SelectedChanged += _ => LoadSelectedKey();
            _keyList.ItemToggled += (i, on) => { if (i < _settings.Keys.Count) { _settings.Keys[i].Visible = on; Changed(); } };
            _keyList.Renamed += (i, text) => { if (i < _settings.Keys.Count) { _settings.Keys[i].Label = text; RefreshKeyList(); Changed(); } };
            return page;
        }

        private void SyncSizeDrop(KeyBinding k)
        {
            if (_sizeDrop == null) return;
            int idx = KeySizes.IndexOf(k.Width, k.Height);
            if (_sizeDrop.SelectedIndex != idx) _sizeDrop.SelectedIndex = idx;
            _sizeDrop.Invalidate();
        }

        private KeyBinding SelectedKey()
        {
            int i = _keyList.SelectedIndex;
            return i >= 0 && i < _settings.Keys.Count ? _settings.Keys[i] : null;
        }

        private void RefreshKeyList()
        {
            if (_keyList == null) return;
            Dirty(4);
            int sel = _keyList.SelectedIndex;
            _keyList.Items.Clear();
            foreach (KeyBinding k in _settings.Keys) _keyList.Items.Add(new RowItem { Text = k.Label, Keycap = true, Checked = k.Visible });
            _keyList.SelectedIndex = sel < _settings.Keys.Count ? sel : -1;
            Relayout(_keyList);
            LoadSelectedKey();
        }

        private void LoadSelectedKey()
        {
            KeyBinding k = SelectedKey();
            bool has = k != null;
            _keyW.Enabled = _keyH.Enabled = _shapeDrop.Enabled = _sizeDrop.Enabled = has;
            if (has)
            {
                _keyW.Value = k.Width;
                _keyH.Value = k.Height;
                _shapeDrop.SelectedIndex = Math.Max(0, Array.FindIndex(KeyShapes.All, x => x.shape == k.Shape));
            }
            foreach (Action a in _keyColorRefresh) a();
            _keyW.Invalidate();
            _keyH.Invalidate();
            _sizeDrop.Invalidate();
            _shapeDrop.Invalidate();
        }

        private void AddKey()
        {
            using var capture = new KeyCaptureForm();
            if (capture.ShowDialog(this) != DialogResult.OK) return;

            string label = DarkDialog.Prompt(this, "Bezeichnung für die neue Taste", capture.SuggestedLabel);
            label = string.IsNullOrWhiteSpace(label) ? capture.SuggestedLabel : label.Trim();

            int n = _settings.Keys.Count;
            _settings.Keys.Add(new KeyBinding
            {
                Label = label,
                VkCode = capture.CapturedVkCode,
                X = 20 + (n * 18) % 220,
                Y = 20 + (n * 27) % 200,
                Width = 42,
                Height = 42,
                Visible = true,
            });
            RefreshKeyList();
            Changed();
        }

        private void RemoveSelectedKey()
        {
            int i = _keyList.SelectedIndex;
            if (i < 0 || i >= _settings.Keys.Count) return;
            if (!DarkDialog.Confirm(this, "Taste entfernen?", "Die Taste \"" + _settings.Keys[i].Label + "\" wird aus dem Overlay entfernt.", "Entfernen", true)) return;
            _settings.Keys.RemoveAt(i);
            _keyList.SelectedIndex = -1;
            RefreshKeyList();
            Changed();
        }
        #endregion

        #region Eigenfarben (Tasten, Controller-Teile)
        private readonly List<Action> _keyColorRefresh = new();
        private readonly List<Action> _partColorRefresh = new();
        private int _ctrlPart;

        // Teilnamen der PS5-Skin (siehe docs/asset-spec.md); gelten auch für die Vektor-Ansicht (PS und Xbox).
        private static readonly (string id, string name)[] CtrlParts =
        {
            ("body", "Gehäuse"), ("cross", "Kreuz ✕"), ("circle", "Kreis ○"), ("square", "Quadrat □"), ("triangle", "Dreieck △"),
            ("dpad_up", "Steuerkreuz oben"), ("dpad_down", "Steuerkreuz unten"), ("dpad_left", "Steuerkreuz links"), ("dpad_right", "Steuerkreuz rechts"),
            ("l1", "L1-Schultertaste"), ("r1", "R1-Schultertaste"), ("l2", "L2-Trigger"), ("r2", "R2-Trigger"),
            ("create", "Create-Taste"), ("options", "Options-Taste"), ("ps", "PS-Taste"), ("touchpad", "Touchpad"),
            ("ls_cap", "Linker Stick"), ("rs_cap", "Rechter Stick"), ("ls_base", "Linker Stick (Basis)"), ("rs_base", "Rechter Stick (Basis)"),
        };

        // Farbzeile für eine optionale Überschreibung: zeigt "Standard" bzw. "eigene Farbe"; Klick öffnet die Farbauswahl.
        private ColorRow OverrideRow(Control host, Func<string> title, Func<int?> cur, Func<Color> fallback, Action<int?> set, Func<bool> enabled, List<Action> refreshList)
        {
            var row = Put(host, new ColorRow { Label = title() });
            void Refresh()
            {
                int? v = cur();
                row.Enabled = enabled();
                row.Label = title() + (v.HasValue ? " · eigene Farbe" : " · Standard");
                row.Color = v.HasValue ? Color.FromArgb(v.Value) : fallback();
                row.Invalidate();
            }
            row.Click += (s, e) =>
            {
                if (!enabled()) return;
                Rectangle scr = row.RectangleToScreen(new Rectangle(0, 0, row.Width, row.Height));
                float k = row.K;
                var pop = new ColorPopup(row.Color, k, c => { set(c.ToArgb()); Refresh(); Changed(); });
                pop.Location = new Point(scr.X + (int)(20 * k), scr.Bottom + (int)(6 * k));
                pop.Show(this);
            };
            refreshList.Add(Refresh);
            _sync.Add(Refresh);
            return row;
        }

        private void BuildKeyColors(Control keys)
        {
            Put(keys, new UiText { Value = "Eigene Farben (ausgewählte Taste)", FontSize = 14f, Color = Theme.TextSecondary });
            OverrideRow(keys, () => "Idle", () => SelectedKey()?.IdleArgb, () => _settings.Idle,
                v => { KeyBinding k = SelectedKey(); if (k != null) k.IdleArgb = v; }, () => SelectedKey() != null, _keyColorRefresh);
            OverrideRow(keys, () => "Aktiv", () => SelectedKey()?.ActiveArgb, () => _settings.Active,
                v => { KeyBinding k = SelectedKey(); if (k != null) k.ActiveArgb = v; }, () => SelectedKey() != null, _keyColorRefresh);
            HRow rr = Row(keys, false);
            Btn(rr, "Idle zurücksetzen", ButtonKind.Secondary, () => { KeyBinding k = SelectedKey(); if (k != null) { k.IdleArgb = null; LoadSelectedKey(); Changed(); } });
            Btn(rr, "Aktiv zurücksetzen", ButtonKind.Secondary, () => { KeyBinding k = SelectedKey(); if (k != null) { k.ActiveArgb = null; LoadSelectedKey(); Changed(); } });
            Btn(rr, "Beide zurücksetzen", ButtonKind.Secondary, () =>
            {
                foreach (KeyBinding k in _settings.Keys) { k.IdleArgb = null; k.ActiveArgb = null; }
                LoadSelectedKey();
                Changed();
            });
        }

        private PartColorSetting PartSetting(string id) => _settings.ControllerColors.TryGetValue(id, out PartColorSetting p) ? p : null;

        // Ersetzt das Wörterbuch komplett (statt es zu ändern), weil der Overlay-Thread die Referenz parallel liest.
        private void SetPartColor(string id, bool active, int? argb)
        {
            var d = new Dictionary<string, PartColorSetting>(_settings.ControllerColors);
            PartColorSetting old = d.TryGetValue(id, out PartColorSetting o) ? o : null;
            var n = new PartColorSetting { IdleArgb = old?.IdleArgb, ActiveArgb = old?.ActiveArgb };
            if (active) n.ActiveArgb = argb; else n.IdleArgb = argb;
            if (n.IdleArgb == null && n.ActiveArgb == null) d.Remove(id); else d[id] = n;
            _settings.ControllerColors = d;
        }

        // Standardfarbe eines Teils, wenn keine eigene gesetzt ist (entspricht DrawColors.Part)
        private Color PartDefault(string id, bool active)
        {
            if (id == "body") return _settings.Panel;
            if (active) return _settings.Active;
            return id is "ls_cap" or "rs_cap" ? _settings.Accent : _settings.Idle;
        }

        private void BuildControllerColors(UiStack column)
        {
            Card cc = NewCard(column, "Controller-Farben");
            Put(cc, new UiText
            {
                Value = "Eigene Farbe pro Taste des Controllers (PS5- und Xbox-Ansicht). „Standard“ verwendet die globalen Farben.",
                FontSize = 13f,
                Color = Theme.TextDim,
            });
            var drop = Put(cc, new Dropdown { Caption = "Teil" });
            foreach (var (_, name) in CtrlParts) drop.Items.Add(name);
            string Id() => CtrlParts[Math.Clamp(_ctrlPart, 0, CtrlParts.Length - 1)].id;
            // Aktivfarbe gibt es nicht für Gehäuse und Stick-Basis
            bool HasActive() => Id() is not ("body" or "ls_base" or "rs_base");
            OverrideRow(cc, () => Id() == "body" ? "Farbe" : "Idle", () => PartSetting(Id())?.IdleArgb, () => PartDefault(Id(), false),
                v => SetPartColor(Id(), false, v), () => true, _partColorRefresh);
            OverrideRow(cc, () => "Aktiv", () => PartSetting(Id())?.ActiveArgb, () => PartDefault(Id(), true),
                v => SetPartColor(Id(), true, v), HasActive, _partColorRefresh);
            drop.SelectedChanged += i =>
            {
                _ctrlPart = i;
                foreach (Action a in _partColorRefresh) a();
            };
            _sync.Add(() => drop.SelectedIndex = Math.Clamp(_ctrlPart, 0, CtrlParts.Length - 1));
            HRow rr = Row(cc, false);
            Btn(rr, "Teil zurücksetzen", ButtonKind.Secondary, () =>
            {
                var d = new Dictionary<string, PartColorSetting>(_settings.ControllerColors);
                d.Remove(Id());
                _settings.ControllerColors = d;
                foreach (Action a in _partColorRefresh) a();
                Changed();
            });
            Btn(rr, "Alle zurücksetzen", ButtonKind.Danger, () =>
            {
                _settings.ControllerColors = new Dictionary<string, PartColorSetting>();
                foreach (Action a in _partColorRefresh) a();
                Changed();
            });
        }
        #endregion

        #region Statistik
        private Page BuildStats()
        {
            var page = new Page();
            UiStack c1 = page.AddColumn(0), c23 = page.AddColumn(1, 2);

            Card total = NewCard(c1, "Gesamt");
            HRow filt = Row(total, true);
            _profDrop = Put(filt, new Dropdown { Caption = "Profil" });
            _gameDrop = Put(filt, new Dropdown { Caption = "Spiel" });
            _profDrop.SelectedChanged += i => { if (!_filterSync && i >= 0 && i < _profFilter.Count) { _fProfile = _profFilter[i]; RefreshStats(); } };
            _gameDrop.SelectedChanged += i => { if (!_filterSync && i >= 0 && i < _gameFilter.Count) { _fGame = _gameFilter[i]; RefreshStats(); } };
            _statsScope = Put(total, new Segmented { Options = new[] { "Session", "All-time" }, Pill = true });
            _statsScope.SelectedChanged += _ => RefreshStats();
            _ring = Put(total, new RingChart());
            _share = Put(total, new ShareBar());

            Card kpi = NewCard(c1, "Kennzahlen");
            _tiles2 = Put(kpi, new StatTiles());
            Put(kpi, new UiText { Value = "Ø pro Minute und Dauer gelten für die Session, Heute und Aktive Tage für die gespeicherten Tage.", FontSize = 12f, Color = Theme.TextDim });

            Card days = NewCard(c1, "Verlauf · 30 Tage");
            _dayChart = Put(days, new ColumnChart { LeftLabel = "vor 30 Tagen", RightLabel = "heute", EmptyText = "Noch keine Tageswerte." });
            _dayChart.HoverText = i => DateTime.Today.AddDays(i - (_dayVals.Length - 1)).ToString("ddd dd.MM.", System.Globalization.CultureInfo.CurrentCulture) + " · " + ((long)_dayVals[i]).ToString("N0");

            Card fun = NewCard(c1, "Fun-Fakten");
            _funTiles = Put(fun, new StatTiles());
            Put(fun, new UiText { Value = "Uhrzeit-Werte gibt es erst für Eingaben seit Einführung dieser Statistik; ältere Eingaben fehlen darin. Erste/letzte Eingabe beziehen sich auf heute, die Serie ist die längste Zeit ohne Pause über 3 s.", FontSize = 12f, Color = Theme.TextDim });

            Card per = NewCard(c23, "Eingaben");
            _devSeg = Put(per, new Segmented { Options = new[] { "Alle", "Tastatur & Maus", "Controller", "Tablet" } });
            _devSeg.SelectedChanged += _ => RefreshStats();
            _statBars = Put(per, new StatBars());
            HRow br = Row(per, false);
            Btn(br, "Session zurücksetzen", ButtonKind.Secondary, () =>
            {
                if (DarkDialog.Confirm(this, "Session zurücksetzen?", "Die Session-Zähler werden auf 0 gesetzt – global, also auch für alle Profil- und Spiel-Filter.", "Zurücksetzen", false)) { _stats.ResetSession(); RefreshStats(); }
            });
            Btn(br, "All-time zurücksetzen", ButtonKind.Danger, () =>
            {
                if (DarkDialog.Confirm(this, "All-time zurücksetzen?", "Alle gespeicherten Zähler, Tageswerte und Rekorde werden unwiderruflich auf 0 gesetzt – global, einschließlich aller Profil- und Spiel-Statistiken (unabhängig vom gewählten Filter).", "Zurücksetzen", true)) { _stats.ResetAllTime(); RefreshStats(); }
            });

            Card act = NewCard(c23, "Aktivität");
            Put(act, new UiText { Value = "Hinweis: Die beiden Verläufe unten zeigen immer alle Eingaben und ignorieren den Profil-/Spiel-Filter.", FontSize = 12f, Color = Theme.TextDim });
            Put(act, new UiText { Value = "Live · Eingaben pro Sekunde", FontSize = 13f, Color = Theme.TextSecondary });
            _liveChart = Put(act, new AreaChart { LeftLabel = "vor 60 s", RightLabel = "jetzt", ChartHeight = 130f, EmptyText = "Gerade keine Eingaben." });
            _liveChart.HoverText = i => (_liveVals.Length - 1 - i == 0 ? "jetzt" : "vor " + (_liveVals.Length - 1 - i) + " s") + " · " + (int)_liveVals[i];
            Put(act, new UiText { Value = "Session · Eingaben pro Minute", FontSize = 13f, Color = Theme.TextSecondary });
            _minChart = Put(act, new AreaChart { LeftLabel = "vor 60 Min.", RightLabel = "jetzt", ChartHeight = 130f });
            _minChart.HoverText = i => (_minVals.Length - 1 - i == 0 ? "jetzt" : "vor " + (_minVals.Length - 1 - i) + " Min.") + " · " + (int)_minVals[i];

            Card hour = NewCard(c23, "Top-Eingaben nach Stunde");
            Put(hour, new UiText { Value = "Gilt für Session/All-time, Profil/Spiel-Filter und Eingabetyp oben. Klicke eine Stunde an, um ihre Top-Eingaben zu sehen.", FontSize = 12f, Color = Theme.TextDim });
            _hourChart = Put(hour, new BucketChart(24) { Labels = Enumerable.Range(0, 24).Select(i => i.ToString()).ToArray(), LabelStride = 3, EmptyText = "Noch keine Eingaben mit Uhrzeit." });
            _hourChart.HoverText = i => $"{i:00}–{(i + 1) % 24:00} Uhr · {_hourVals[i]:N0}";
            _hourChart.Picked += i => { _hourSel = i == _hourSel ? -1 : i; RefreshStats(); };
            _hourCap = Put(hour, new UiText { FontSize = 13f, Color = Theme.TextSecondary });
            _hourBars = Put(hour, new StatBars { EmptyText = "Keine Eingaben in dieser Stunde." });

            Card wday = NewCard(c23, "Top-Eingaben nach Wochentag");
            _wdayChart = Put(wday, new BucketChart(7) { Labels = WdayShort, EmptyText = "Noch keine Eingaben mit Wochentag." });
            _wdayChart.HoverText = i => WdayLong[i] + " · " + _wdayVals[i].ToString("N0");
            _wdayChart.Picked += i => { _wdaySel = i == _wdaySel ? -1 : i; RefreshStats(); };
            _wdayCap = Put(wday, new UiText { FontSize = 13f, Color = Theme.TextSecondary });
            _wdayBars = Put(wday, new StatBars { EmptyText = "Keine Eingaben an diesem Tag." });

            return page;
        }

        private static void SetText(UiText t, string s)
        {
            if (t.Value == s) return;
            t.Value = s;
            t.Invalidate();
        }

        private static int ArgMax(long[] v)
        {
            int b = -1;
            for (int i = 0; i < v.Length; i++)
            {
                if (v[i] > 0 && (b < 0 || v[i] > v[b])) b = i;
            }
            return b;
        }

        private static string Clock(int minute) => $"{minute / 60:00}:{minute % 60:00}";

        // Tageszeit-/Wochentag-Diagramme, deren Top-Listen und die Fun-Fakten (gleicher Filter wie der Rest der Seite).
        private void RefreshTimeStats(bool all, int dev, string fp, string fg, Func<int, string> keyLabel)
        {
            _stats.Buckets(all, dev, _hourVals, _wdayVals, fp, fg);
            _hourChart.Device = _wdayChart.Device = dev;
            _hourChart.Set(_hourVals);
            _wdayChart.Set(_wdayVals);

            int hs = _hourSel >= 0 ? _hourSel : ArgMax(_hourVals);
            int ds = _wdaySel >= 0 ? _wdaySel : ArgMax(_wdayVals);
            _hourChart.Selected = hs;
            _wdayChart.Selected = ds;

            var hl = hs >= 0 ? _stats.TopAt(all, true, hs, dev, keyLabel, _input.Controller.Kind, 5, fp, fg) : new List<(StatDevice dev, string name, long count)>();
            SetText(_hourCap, hs >= 0 ? $"Top-Eingaben {hs:00}:00–{hs:00}:59 Uhr · {_hourVals[hs]:N0} Eingaben" + (_hourSel < 0 ? " (stärkste Stunde)" : "") : "Noch keine Eingaben mit Uhrzeit.");
            if (_hourBars.SetRows(hl) && hl.Count != _hourBarCount)
            {
                _hourBarCount = hl.Count;
                Relayout(_hourBars);
            }

            var dl = ds >= 0 ? _stats.TopAt(all, false, ds, dev, keyLabel, _input.Controller.Kind, 5, fp, fg) : new List<(StatDevice dev, string name, long count)>();
            SetText(_wdayCap, ds >= 0 ? $"Top-Eingaben {WdayLong[ds]} · {_wdayVals[ds]:N0} Eingaben" + (_wdaySel < 0 ? " (stärkster Tag)" : "") : "Noch keine Eingaben mit Wochentag.");
            if (_wdayBars.SetRows(dl) && dl.Count != _wdayBarCount)
            {
                _wdayBarCount = dl.Count;
                Relayout(_wdayBars);
            }

            long hsum = _hourVals.Sum();
            long night = _hourVals[0] + _hourVals[1] + _hourVals[2] + _hourVals[3] + _hourVals[4] + _hourVals[5];
            var rec = _stats.Records(all, fp, fg);
            int ph = ArgMax(_hourVals), pd = ArgMax(_wdayVals);
            if (_funTiles.Set(
                ("Prime Time", ph >= 0 ? $"{ph:00}–{(ph + 1) % 24:00} Uhr" : "–"),
                ("Stärkster Wochentag", pd >= 0 ? WdayLong[pd] : "–"),
                ("Nachteule (0–6 Uhr)", hsum > 0 ? Math.Round(100.0 * night / hsum).ToString("0") + " %" : "–"),
                ("Längste Serie", rec.streak > 0 ? Dur2(rec.streak) : "–"),
                ("Erste Eingabe heute", rec.first >= 0 ? Clock(rec.first) + " Uhr" : "–"),
                ("Letzte Eingabe heute", rec.last >= 0 ? Clock(rec.last) + " Uhr" : "–"))) Relayout(_funTiles);
        }

        private static string Dur2(long sec) => sec >= 3600 ? $"{sec / 3600} h {sec % 3600 / 60} min" : sec >= 60 ? $"{sec / 60} min {sec % 60} s" : $"{sec} s";

        private readonly long[] _devTotals = new long[3];
        private readonly float[] _liveVals = new float[60], _minVals = new float[60], _dayVals = new float[30];
        private int _barCount = -1;

        private static string Dur(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes} min" : $"{(int)t.TotalMinutes} min";

        // Dropdown-Eintraege aus vorhandenen Profilen und Daten aufbauen; nur bei Aenderung neu setzen.
        private void SyncStatFilters()
        {
            var profs = _profiles.Names().Union(_stats.KnownProfiles(), StringComparer.OrdinalIgnoreCase).ToList();
            // Spiele: mit Profilen verknuepfte Exes + Spiele mit Daten; Wert = Exe-Name wie in der Statistik gespeichert, Anzeige = Dateiname.
            var games = _profiles.AllLinkedGames().Union(_stats.KnownGames(), StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g, StringComparer.CurrentCultureIgnoreCase).ToList();
            var gameNames = games.Select(g => System.IO.Path.GetFileName(g) is { Length: > 0 } f ? f : g).ToArray();
            if (_fProfile != null && !profs.Contains(_fProfile, StringComparer.OrdinalIgnoreCase)) _fProfile = null;
            if (!string.IsNullOrEmpty(_fGame) && !games.Contains(_fGame, StringComparer.OrdinalIgnoreCase)) _fGame = null;

            _filterSync = true;
            try
            {
                if (!_profFilter.Skip(1).SequenceEqual(profs))
                {
                    _profFilter.RemoveRange(1, _profFilter.Count - 1);
                    _profFilter.AddRange(profs);
                    _profDrop.Items.Clear();
                    _profDrop.Items.Add("Alle");
                    _profDrop.Items.AddRange(profs);
                }
                if (!_gameFilter.Skip(2).SequenceEqual(games))
                {
                    _gameFilter.RemoveRange(2, _gameFilter.Count - 2);
                    _gameFilter.AddRange(games);
                    _gameDrop.Items.Clear();
                    _gameDrop.Items.Add("Alle");
                    _gameDrop.Items.Add("Kein Spiel");
                    _gameDrop.Items.AddRange(gameNames);
                }
                int pi = _profFilter.FindIndex(p => string.Equals(p, _fProfile, StringComparison.OrdinalIgnoreCase));
                int gi = _gameFilter.FindIndex(g => string.Equals(g, _fGame, StringComparison.OrdinalIgnoreCase));
                if (_profDrop.SelectedIndex != pi) _profDrop.SelectedIndex = Math.Max(0, pi);
                if (_gameDrop.SelectedIndex != gi) _gameDrop.SelectedIndex = Math.Max(0, gi);
            }
            finally { _filterSync = false; }
        }

        // Eingabe der schweren Neuberechnung: aendert sich nichts davon, bleibt alles stehen (nur Zeit-Kacheln/Live-Verlaeufe laufen weiter).
        private (int ver, string fp, string fg, bool all, int dev, int hs, int ds, ControllerKind kind, long day) _statsKey;
        private bool _statsKeyValid;
        private string _cTopName = "–";
        private long _cSesTotal, _cPeak, _cToday, _cActive;

        private static Func<int, string> KeyLabeler(IEnumerable<KeyBinding> keys)
        {
            var map = new Dictionary<int, string>();
            foreach (KeyBinding k in keys) map.TryAdd(k.VkCode, k.Label); // erster Treffer wie FirstOrDefault
            return vk => map.TryGetValue(vk, out string l) && l != null ? l : KeyNames.Name(vk);
        }

        // true = die schwere Neuberechnung lief (Seiteninhalt hat sich ggf. veraendert).
        private bool RefreshStats()
        {
            if (_ring == null) return false;
            bool all = _statsScope.SelectedIndex == 1;
            int dev = _devSeg.SelectedIndex - 1; // -1 = alle Geraete
            var key = (ver: _stats.Version, fp: _fProfile, fg: _fGame, all, dev, hs: _hourSel, ds: _wdaySel, kind: _input.Controller.Kind, day: DateTime.Today.Ticks);
            bool heavy = !_statsKeyValid || key != _statsKey;
            if (heavy)
            {
                if (_shown != 5) Dirty(5); // sichtbar: das Bild entsteht beim Verlassen neu
                RefreshStatsHeavy(all, dev);
                _statsKey = (key.ver, _fProfile, _fGame, all, dev, _hourSel, _wdaySel, _input.Controller.Kind, DateTime.Today.Ticks);
                _statsKeyValid = true;
            }

            // Zeitabhaengig (jede Sekunde): Kacheln mit Dauer/Durchschnitt und die Live-Verlaeufe
            TimeSpan up = DateTime.Now - _stats.SessionStart;
            _tiles2.Set(
                ("Ø pro Minute", (_cSesTotal / Math.Max(1.0, up.TotalMinutes)).ToString("0.0")),
                ("Spitze (CPS)", _cPeak.ToString()),
                ("Session-Dauer", Dur(up)),
                ("Meistgenutzt", _cTopName),
                ("Heute", _cToday.ToString("N0")),
                ("Aktive Tage", _cActive.ToString("N0")));
            _liveChart.Device = _minChart.Device = dev;
            _stats.FillSeconds(dev, _liveVals);
            _liveChart.Set(_liveVals);
            _stats.FillMinutes(dev, _minVals);
            _minChart.Set(_minVals);
            return heavy;
        }

        private void RefreshStatsHeavy(bool all, int dev)
        {
            SyncStatFilters();
            string fp = _fProfile, fg = _fGame;
            _ring.Caption = dev < 0 ? "Eingaben gesamt" : StatColors.Names[dev];
            _ring.Total = _stats.Total(all, dev, fp, fg); // zeichnet selbst neu, wenn sich der Wert aendert
            _stats.DeviceTotals(all, _devTotals, fp, fg);
            _share.Set(_devTotals);

            Func<int, string> keyLabel = KeyLabeler(_settings.Keys);
            var items = _stats.Items(all, dev, keyLabel, _input.Controller.Kind, fp, fg);
            long top = items.Count > 0 ? items[0].count : 0;
            _cTopName = top > 0 ? items[0].name : "–";

            // Ring: Anteile der haeufigsten Eingaben am angezeigten Gesamtwert; Prozent bezieht sich auf den Gesamtwert.
            var ringTop = new List<(string name, long count)>();
            var dots = new Dictionary<(StatDevice, string), Color>();
            for (int i = 0; i < items.Count && i < RingChart.TopCount; i++)
            {
                if (items[i].count <= 0) break;
                ringTop.Add((items[i].name, items[i].count));
                dots[(items[i].dev, items[i].name)] = RingChart.ColorFor(i);
            }
            _ring.SetSegments(ringTop);
            _statBars.SetDots(dots);

            if (items.Count > 12) items.RemoveRange(12, items.Count - 12);
            if (_statBars.SetRows(items) && items.Count != _barCount)
            {
                _barCount = items.Count;
                Relayout(_statBars);
            }

            // Kennzahlen (zeitabhaengige Teile setzt RefreshStats jede Sekunde)
            _cSesTotal = _stats.Total(false, dev, fp, fg);
            _cPeak = _stats.PeakCps(all, dev, fp, fg);
            _cToday = _stats.Today(dev, fp, fg);
            _cActive = _stats.ActiveDays(dev, fp, fg);

            // Tagesverlauf
            _dayChart.Device = dev;
            _stats.FillDays(dev, _dayVals, fp, fg);
            _dayChart.Set(_dayVals);

            RefreshTimeStats(all, dev, fp, fg, keyLabel);
        }

        private void OnTick()
        {
            if (IsDisposed || !Visible || WindowState == FormWindowState.Minimized) return; // nichts neu zeichnen, wenn unsichtbar
            if (_tabs.SelectedIndex == 5) RefreshStats();
            if (_tabs.SelectedIndex == 2)
            {
                _tiles.Invalidate();
                if (DateTime.UtcNow < _diagUntil)
                {
                    int left = (int)Math.Ceiling((_diagUntil - DateTime.UtcNow).TotalSeconds);
                    _diagBtn.Caption = $"Aufzeichnung läuft · {left} s";
                }
                else
                {
                    _diagBtn.Caption = "Controller-Diagnose · 40 s";
                }
                _diagBtn.Invalidate();
            }
        }
        #endregion

        #region Profil-Wechsel / Zuruecksetzen / Schliessen
        private void OnProfileChanged(object sender, EventArgs e)
        {
            if (IsDisposed) return;
            SyncAll();
        }

        private void ResetToDefaults()
        {
            AppSettings def = new();
            _settings.Scale = def.Scale;
            _settings.HoverFadeEnabled = def.HoverFadeEnabled;
            _settings.HoverFadeOpacity = def.HoverFadeOpacity;
            _settings.HoverFadeRadius = def.HoverFadeRadius;
            _settings.PollIntervalMs = def.PollIntervalMs;
            _settings.MouseSensitivity = def.MouseSensitivity;
            _settings.MouseDecayPer16ms = def.MouseDecayPer16ms;
            _settings.RainbowMode = def.RainbowMode;
            _settings.ColorAnim = new ColorAnimSettings();
            _settings.TextAnim = new ColorAnimSettings();
            _settings.PanelArgb = def.PanelArgb;
            _settings.ShinePercent = def.ShinePercent;
            _settings.OutlineWidth = def.OutlineWidth;
            _settings.ControllerColors = new Dictionary<string, PartColorSetting>();
            _settings.IdleArgb = def.IdleArgb;
            _settings.ActiveArgb = def.ActiveArgb;
            _settings.BorderArgb = def.BorderArgb;
            _settings.AccentArgb = def.AccentArgb;
            _settings.GridSnap = def.GridSnap;
            _settings.GridSize = def.GridSize;
            _settings.StickTravelScale = def.StickTravelScale;
            _settings.MouseCircleX = def.MouseCircleX;
            _settings.MouseCircleY = def.MouseCircleY;
            _settings.ShowMouseCircle = def.ShowMouseCircle;
            _settings.Keys3D = def.Keys3D;
            _settings.DeviceSkins = def.DeviceSkins;
            _settings.LabelStyle = TextStyleSettings.DefaultLabel();
            _settings.CpsStyle = TextStyleSettings.DefaultCps();
            _settings.LabelFontScale = def.LabelFontScale;
            _settings.CpsFontScale = def.CpsFontScale;
            _settings.MouseCircleScale = def.MouseCircleScale;
            _settings.Keys = AppSettings.CreateDefaultKeys();
            _settings.KeyHeatmapMode = def.KeyHeatmapMode;
            _settings.KeyHeatColdArgb = def.KeyHeatColdArgb;
            _settings.KeyHeatHotArgb = def.KeyHeatHotArgb;
            _settings.KeyHeatGainPerPress = def.KeyHeatGainPerPress;
            _settings.KeyHeatCooldownSeconds = def.KeyHeatCooldownSeconds;
            _settings.MouseHeatmapMode = def.MouseHeatmapMode;
            _settings.MouseHeatColdArgb = def.MouseHeatColdArgb;
            _settings.MouseHeatHotArgb = def.MouseHeatHotArgb;
            _settings.MouseHeatGainPerSecond = def.MouseHeatGainPerSecond;
            _settings.MouseHeatCooldownSeconds = def.MouseHeatCooldownSeconds;
            _overlay.ResetKeyHeat();
            _overlay.ResetMouseHeat();
            _keyList.SelectedIndex = -1;
            SyncAll();
            _settings.RaiseChanged();
            _settings.Save();
        }

        private bool _fadingOut, _closeNow;

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (Theme.ReducedMotion) return;
            // Einblenden: Opacity wurde vor dem Handle auf 0 gesetzt (WS_EX_LAYERED von Anfang an)
            var tw = new Tween(0f);
            tw.Go(1f, Motion.Popup * 3 / 2, Ease.Smooth);
            Animator.Run(() =>
            {
                if (IsDisposed || _fadingOut) return false;
                tw.Step();
                Opacity = tw.Value;
                return tw.Running;
            });
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // Beim Schliessen durch den Nutzer erst ausblenden, dann mit Guard-Flag erneut Close()
            if (!_closeNow && !e.Cancel && e.CloseReason == CloseReason.UserClosing && !Theme.ReducedMotion && IsHandleCreated && Visible)
            {
                e.Cancel = true;
                if (_fadingOut) return;
                _fadingOut = true;
                PopupAnim.FadeOut(this, () => { _closeNow = true; Close(); }, Motion.Popup);
                return;
            }
            _idle.Stop();
            DropFade();
            FreeBuffers();
            _overlay.SetEditMode(false); // Sicherheitsnetz: Overlay bleibt nie versehentlich klickbar
            _saveTimer.Stop();
            _tick.Stop();
            _hoverTimer.Stop();
            _profiles.ProfileChanged -= OnProfileChanged;
            _input.ModeChanged -= OnModeChanged;
            _updates.StateChanged -= RefreshUpdate;
            _settings.Save();
            base.OnFormClosing(e);
        }

        protected override void OnPaint(PaintEventArgs e) => e.Graphics.Clear(Theme.Window);
        #endregion
    }

    // Drei waehlbare Kacheln fuer den Eingabemodus inkl. Statuszeile.
    internal sealed class DeviceTiles : UiControl
    {
        private readonly InputHub _hub;
        private readonly Tween[] _on = new Tween[3];
        private readonly Tween[] _hov = new Tween[3]; // Hover-Hintergrund je Kachel
        private int _hover = -1;
        private InputMode _mode;

        public event Action<InputMode> Picked;

        public InputMode Mode
        {
            get => _mode;
            set
            {
                _mode = value;
                for (int i = 0; i < 3; i++) _on[i].Go(i == (int)value ? 1f : 0f, Motion.State, Ease.Smooth);
                Kick();
            }
        }

        public DeviceTiles(InputHub hub)
        {
            _hub = hub;
            TabStop = true;
            Cursor = Cursors.Hand;
            for (int i = 0; i < 3; i++) { _on[i] = NewTween(0f); _hov[i] = NewTween(0f); }
        }

        public override float LogicalHeight(float w) => 92f;

        private RectangleF Tile(int i, float w)
        {
            float gap = 12f, tw = (w - gap * 2) / 3f;
            return new RectangleF(i * (tw + gap), 0, tw, 92);
        }

        private (string text, bool ok) Status(int i)
        {
            switch (i)
            {
                case 0: return ("Aktiv", true);
                case 1:
                    ControllerState c = _hub.Controller;
                    return c.Connected ? ("Aktiv · " + c.Source, true) : ("Nicht erkannt", false);
                default:
                    return _hub.Tablet.Present ? ("Aktiv", true) : ("Kein Stift-Signal", false);
            }
        }

        protected override void Draw(Graphics g, float w, float h)
        {
            string[] names = { "Tastatur / Maus", "Controller", "Tablet" };
            for (int i = 0; i < 3; i++)
            {
                RectangleF r = Tile(i, w);
                float t = _on[i].Value;
                Theme.FillRound(g, r, 18f, Theme.Lerp(Theme.Field, Theme.Lerp(Theme.Field, Theme.Off, 0.6f), _hov[i].Value));
                if (t > 0.01f)
                {
                    using var p = Theme.Round(r, 18f);
                    using var br = new LinearGradientBrush(r, Color.FromArgb((int)(60 * t), Theme.Accent1), Color.FromArgb((int)(40 * t), Theme.Accent2), LinearGradientMode.ForwardDiagonal);
                    g.FillPath(br, p);
                    Theme.StrokeRound(g, RectangleF.Inflate(r, -1f, -1f), 17f, Theme.WithAlpha(Theme.AccentSolid, (int)(255 * t)), 1.5f);
                }
                Theme.Text_(g, names[i], Theme.Ui(15f, FontStyle.Bold), Theme.Text, new RectangleF(r.X + 18, r.Y + 18, r.Width - 36, 24), Theme.Left);
                (string text, bool ok) = Status(i);
                Theme.Text_(g, text, Theme.Ui(12f), ok ? Theme.Ok2 : Theme.TextDim, new RectangleF(r.X + 18, r.Y + 46, r.Width - 36, 22), Theme.Left);
                if (ShowFocus && (int)_mode == i) Theme.StrokeRound(g, RectangleF.Inflate(r, 1, 1), 19f, Theme.AccentSolid, 2f);
            }
        }

        private int Hit(Point p)
        {
            PointF l = L(p);
            for (int i = 0; i < 3; i++) if (Tile(i, Width / K).Contains(l)) return i;
            return -1;
        }

        // Hover-Kachel weich ein-/ausblenden
        private void SetHover(int i)
        {
            if (i == _hover) return;
            _hover = i;
            for (int n = 0; n < 3; n++) _hov[n].Go(n == i ? 1f : 0f, Motion.Hover, Ease.Smooth);
            Kick();
        }

        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); SetHover(Hit(e.Location)); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); SetHover(-1); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            int i = Hit(e.Location);
            if (e.Button == MouseButtons.Left && i >= 0) { Focus(); Mode = (InputMode)i; Picked?.Invoke((InputMode)i); }
        }

        protected override bool IsInputKey(Keys k) => k is Keys.Left or Keys.Right || base.IsInputKey(k);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            int cur = (int)_mode;
            if (e.KeyCode == Keys.Left && cur > 0) { Mode = (InputMode)(cur - 1); Picked?.Invoke(Mode); e.Handled = true; }
            else if (e.KeyCode == Keys.Right && cur < 2) { Mode = (InputMode)(cur + 1); Picked?.Invoke(Mode); e.Handled = true; }
        }
    }

    // Ueberblendung beim Tab-Wechsel: die alte Seite blendet schnell aus, die Karten der neuen gleiten 8 px hoch
    // und blenden gestaffelt (30 ms) ein. Beides in einem Overlay; Maus-Eingaben fallen durch (HTTRANSPARENT).
    // Rein GDI: Snapshots sind DIB-Sections (gehoeren der Form), gezeichnet wird mit BitBlt/AlphaBlend in einen
    // gemeinsamen Back-Buffer und dann einmal auf das Fenster (kein GDI+, keine zweite WinForms-Pufferkopie).
    internal sealed class FadeOverlay : Control
    {
        private const int OutMs = Motion.State * 2 / 3;
        private const int Stagger = 30;
        private Dib _old, _new, _back;
        private List<Rectangle> _cards = new();
        private readonly float _k;
        private readonly IntPtr _bg;
        private readonly System.Diagnostics.Stopwatch _sw = new();
        private long _inAt;      // Zeitpunkt (ms), ab dem die neue Seite verfuegbar ist
        private bool _running;
        public event Action Finished;

        // Zeit bis zum ersten Paint (fuer Perf)
        public bool Painted { get; private set; }

        public FadeOverlay(Dib oldImg, Dib back, float k)
        {
            _old = oldImg;
            _back = back;
            _k = k;
            _bg = Gdi.CreateSolidBrush(Gdi.Rgb(Theme.Window));
            // Eigener Back-Buffer: kein WinForms-Doppelpuffer (der waere eine zusaetzliche Vollbildkopie)
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.Opaque, true);
            SetStyle(ControlStyles.OptimizedDoubleBuffer, false);
            TabStop = false;
        }

        // Neue Seite liegt vor: Karten starten ab jetzt (laeuft die Uhr noch nicht, bei 0).
        public void SetIncoming(Dib img, List<Rectangle> cards)
        {
            _inAt = _sw.IsRunning ? _sw.ElapsedMilliseconds : 0;
            _cards = cards;
            _new = img;
            Invalidate();
        }

        public void Start()
        {
            _sw.Restart();
            _inAt = 0;
            _running = true;
            Animator.Run(() =>
            {
                if (IsDisposed || !_running) return false;
                Invalidate();
                if (_new == null) return true; // neue Seite wird noch gerendert
                int total = (int)_inAt + Motion.Page + Stagger * Math.Max(0, _cards.Count - 1) + 20;
                if (_sw.ElapsedMilliseconds < total) return true;
                _running = false;
                Finished?.Invoke();
                return false;
            }, this);
        }

        // Aktueller Zwischenstand als Bild (fuer schnelles Weiterwechseln ohne Sprung).
        public void SnapshotTo(Dib dst) => Compose(dst.Hdc, Math.Min(dst.W, Width), Math.Min(dst.H, Height));

        private void Compose(IntPtr dc, int w, int h)
        {
            long ms = _sw.IsRunning ? _sw.ElapsedMilliseconds : 0;
            Dib old = _old;
            float a = old == null ? 0f : 1f - Ease.Smooth(Math.Clamp(ms / (float)OutMs, 0f, 1f));
            if (old != null && a >= 0.996f)
            {
                Gdi.BitBlt(dc, 0, 0, Math.Min(w, old.W), Math.Min(h, old.H), old.Hdc, 0, 0, Gdi.SrcCopy); // deckt alles ab, kein Fuellen noetig
            }
            else
            {
                Gdi.Fill(dc, w, h, _bg);
                if (old != null && a > 0.004f) Gdi.Blend(dc, 0, 0, Math.Min(w, old.W), Math.Min(h, old.H), old.Hdc, 0, 0, (int)(a * 255f + 0.5f));
            }
            Dib nw = _new;
            if (nw == null) return;
            Rectangle nb = new(0, 0, Math.Min(nw.W, w), Math.Min(nw.H, h));
            for (int i = 0; i < _cards.Count; i++)
            {
                float p = Ease.Smooth(Math.Clamp((ms - _inAt - i * Stagger) / (float)Motion.Page, 0f, 1f));
                Rectangle src = Rectangle.Intersect(_cards[i], nb);
                if (src.IsEmpty || p <= 0f) continue;
                int dy = src.Y + (int)((1f - p) * 8f * _k); // ganze Pixel
                if (p >= 0.996f) Gdi.BitBlt(dc, src.X, dy, src.Width, src.Height, nw.Hdc, src.X, src.Y, Gdi.SrcCopy);
                else Gdi.Blend(dc, src.X, dy, src.Width, src.Height, nw.Hdc, src.X, src.Y, (int)(p * 255f + 0.5f));
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            long pt = Perf.On ? Perf.Stamp() : 0;
            Dib back = _back;
            if (back != null && back.Hdc != IntPtr.Zero)
            {
                int w = Math.Min(Width, back.W), h = Math.Min(Height, back.H);
                Compose(back.Hdc, w, h);
                Rectangle r = Rectangle.Intersect(e.ClipRectangle, new Rectangle(0, 0, w, h));
                IntPtr dc = e.Graphics.GetHdc();
                try { Gdi.BitBlt(dc, r.X, r.Y, r.Width, r.Height, back.Hdc, r.X, r.Y, Gdi.SrcCopy); }
                finally { e.Graphics.ReleaseHdc(dc); }
            }
            Painted = true;
            if (Perf.On) Perf.Add("paint:FadeOverlay", pt);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0084) { m.Result = (IntPtr)(-1); return; } // WM_NCHITTEST -> HTTRANSPARENT: Maus faellt durch
            base.WndProc(ref m);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _running = false;
                _old = _new = _back = null; // die Puffer gehoeren der Form
            }
            if (_bg != IntPtr.Zero && !_bgFreed) { _bgFreed = true; Gdi.DeleteObject(_bg); }
            base.Dispose(disposing);
        }

        private bool _bgFreed;
    }
}
