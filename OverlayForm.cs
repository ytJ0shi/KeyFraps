using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace KeyFraps
{
    // Reines Anzeige-Overlay: liest per GetAsyncKeyState nur den aktuellen
    // Tastenstatus ab und per Raw Input (WM_INPUT) die relative Mausbewegung.
    // Kein Hook in andere Prozesse, keine Injection, keine Eingabe-Automatisierung
    // oder -Weiterleitung an CS2. Rendering ueber UpdateLayeredWindow (echtes
    // Pixel-Alpha) fuer saubere Kanten und echte Transparenz.
    public sealed class OverlayForm : Form
    {
        #region Win32 - Tastatur/Fenster
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hDC);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hObj);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObj);
        [DllImport("user32.dll")]
        private static extern bool UpdateLayeredWindow(IntPtr hWnd, IntPtr hdcDst, ref POINT pptDst,
            ref SIZE psize, IntPtr hdcSrc, ref POINT pprSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; public POINT(int x, int y) { X = x; Y = y; } }
        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE { public int cx, cy; public SIZE(int cx, int cy) { this.cx = cx; this.cy = cy; } }
        [StructLayout(LayoutKind.Sequential)]
        private struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool EnumDisplaySettings(string lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode);

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public int biSize;
            public int biWidth;
            public int biHeight;
            public short biPlanes;
            public short biBitCount;
            public int biCompression;
            public int biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public int biClrUsed;
            public int biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
            public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
            public int dmFields;
            public int dmPositionX, dmPositionY;
            public int dmDisplayOrientation, dmDisplayFixedOutput;
            public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
            public short dmLogPixels;
            public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags;
            public int dmDisplayFrequency;
            public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
        }

        private const int ENUM_CURRENT_SETTINGS = -1;
        private const int ULW_ALPHA = 0x2;
        private const byte AC_SRC_OVER = 0x0;
        private const byte AC_SRC_ALPHA = 0x1;
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        #endregion

        #region Win32 - Raw Input (relative Mausbewegung)
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);

        [DllImport("user32.dll")]
        private static extern uint GetRawInputData(IntPtr hRawInput, uint uiCommand, IntPtr pData, ref uint pcbSize, uint cbSizeHeader);

        private const int WM_INPUT = 0x00FF;
        private const uint RIDEV_INPUTSINK = 0x00000100;
        private const uint RID_INPUT = 0x10000003;
        private const uint RIM_TYPEMOUSE = 0;
        private const ushort HID_USAGE_PAGE_GENERIC = 0x01;
        private const ushort HID_USAGE_GENERIC_MOUSE = 0x02;
        private const ushort HID_USAGE_GENERIC_KEYBOARD = 0x06;
        private const uint RIM_TYPEKEYBOARD = 1;

        // Statistik: Tasten-/Maustasten-Zustand aus Raw Input, damit Auto-Repeat nicht doppelt zaehlt.
        // Zaehlt alle Tasten, auch bei verstecktem Overlay (Ruhemodus) - das Fenster existiert weiter.
        private readonly bool[] _rawKeyDown = new bool[256];

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTDEVICE
        {
            public ushort usUsagePage;
            public ushort usUsage;
            public uint dwFlags;
            public IntPtr hwndTarget;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTHEADER
        {
            public uint dwType;
            public uint dwSize;
            public IntPtr hDevice;
            public IntPtr wParam;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct RAWMOUSE
        {
            [FieldOffset(0)] public ushort usFlags;
            [FieldOffset(4)] public uint ulButtons;
            [FieldOffset(4)] public ushort usButtonFlags;
            [FieldOffset(6)] public ushort usButtonData;
            [FieldOffset(8)] public uint ulRawButtons;
            [FieldOffset(12)] public int lLastX;
            [FieldOffset(16)] public int lLastY;
            [FieldOffset(20)] public uint ulExtraInformation;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUT
        {
            public RAWINPUTHEADER header;
            public RAWMOUSE mouse;
        }
        #endregion

        private const int WS_EX_LAYERED = 0x80000;
        private const int WS_EX_TRANSPARENT = 0x20;   // Klicks fallen durch (nur wenn nicht im Edit-Modus)
        private const int WS_EX_TOPMOST = 0x8;
        private const int WS_EX_TOOLWINDOW = 0x80;     // kein Taskbar-/Alt-Tab-Eintrag
        private const int WS_EX_NOACTIVATE = 0x08000000;

        // --- Basis-Leinwand (wird per Scale skaliert) ---
        internal const int BaseFormWidth = 330;
        internal const int BaseFormHeight = 290;
        internal const float MouseCircleRadius = 56f;
        // Effektiver Radius inkl. eigener Mauskreis-Skalierung (unabhaengig von der Gesamtgroesse).
        private float CircleRadius => MouseCircleRadius * Math.Clamp(_settings.MouseCircleScale, 0.5f, 2.5f);
        private const float MouseDotRadius = 5.5f;

        private const float FadeDecayPerMs = 1f / 260f; // Ausklingen in ~260ms

        // Farben ohne eigene Einstellung (strukturell, nicht im UI editierbar)
        private static readonly Color CrossColor = Color.FromArgb(120, 210, 210, 210);
        private static readonly Color EditHintColor = Color.FromArgb(170, 255, 220, 90);

        private readonly AppSettings _settings;
        private readonly PressStatsService _stats;
        private readonly InputHub _input;
        private readonly HighResTimer _timer;
        private readonly Stopwatch _clock = Stopwatch.StartNew(); // Zeitbasis der Farbanimation
        private readonly ColorEngine _engine;
        private long _lastTickTs = Stopwatch.GetTimestamp(); // Stopwatch statt DateTime: monotone, hochaufloesende dt
        private float _appliedScale = -1f;
        // Aktuelle Leinwand-Erweiterung (Basis-Einheiten): Ursprung der Basis-Flaeche in der Leinwand + Gesamtgroesse.
        private float _canvasOx, _canvasOy;
        private float _canvasW = BaseFormWidth, _canvasH = BaseFormHeight;
        private string _canvasKey = "";

        // Skin-Grafiken (3D-Tasten, PS5, Tablet); erst bei Bedarf auf dem Overlay-Thread geladen.
        private SkinGraphics _skin;
        private SkinGraphics Skin => _skin ??= new SkinGraphics();

        // Seit PerMonitorV2 skaliert Windows das Overlay nicht mehr selbst -> Groesse wie zuvor selbst mit dem DPI-Faktor multiplizieren.
        private float Dpi => Math.Max(0.5f, DeviceDpi / 96f);
        private bool _editMode;
        private bool _timerRunning = true;

        private StreakLayer _streak; // null = Streak-Modus aus (dann keinerlei Zusatzaufwand)
        private bool _rendering;     // waehrend Render() meldet erst PresentFrame das fertige Bild

        // Render-Zielpuffer: einmalige DIB-Section + Memory-DC, Bitmap zeigt direkt auf den DIB-Speicher
        // (kein GetHbitmap-Kopieren pro Frame). Premultiplied Alpha, wie UpdateLayeredWindow es braucht.
        private Bitmap _frameBmp;
        private IntPtr _dibDc;
        private IntPtr _dibHandle;
        private IntPtr _dibOldObj;
        private IntPtr _dibBits;
        private int _dibW, _dibH;

        // Render-Drosselung: Polling laeuft mit Poll-Rate, gezeichnet wird nur bei Aenderung und max. mit Monitor-Hz
        private bool _dirty = true;
        private bool _heatPending;
        private long _lastRenderTs = Stopwatch.GetTimestamp();
        private double _frameIntervalMs = 1000.0 / 60.0;
        private InputMode _lastRenderedMode;
        private bool _lastRenderedEdit;

        // Mauszeiger-Ausblendung: Zustand des zuletzt gerenderten Frames (Aktiv, Zeigerposition im Fenster, Radius, Restdeckkraft)
        private bool _lastFadeActive;
        private int _lastFadeX, _lastFadeY, _lastFadeR;
        private float _lastFadeMin;

        [StructLayout(LayoutKind.Sequential)]
        private struct CURSORINFO
        {
            public int cbSize;
            public int flags;
            public IntPtr hCursor;
            public int ptX;
            public int ptY;
        }

        [DllImport("user32.dll")]
        private static extern bool GetCursorInfo(ref CURSORINFO pci);
        private const int CURSOR_SHOWING = 0x1;

        // Berechnet, ob/wo die Ausblendung wirkt (Fenster-Client-Koordinaten, physische Pixel)
        private bool GetFadeState(out int cx, out int cy, out int radius, out float minOpacity)
        {
            cx = cy = radius = 0;
            minOpacity = 1f;
            if (!_settings.HoverFadeEnabled || _editMode) return false;
            CURSORINFO ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
            if (!GetCursorInfo(ref ci) || (ci.flags & CURSOR_SHOWING) == 0) return false;
            float r = _settings.HoverFadeRadius;
            if (!float.IsFinite(r)) r = 120f;
            radius = (int)Math.Ceiling(Math.Clamp(r, 30f, 400f) * Dpi);
            cx = ci.ptX - Left;
            cy = ci.ptY - Top;
            if (cx + radius <= 0 || cy + radius <= 0 || cx - radius >= Width || cy - radius >= Height) return false;
            float o = _settings.HoverFadeOpacity;
            minOpacity = float.IsFinite(o) ? Math.Clamp(o, 0f, 100f) / 100f : 0.15f;
            return true;
        }

        // Radiale Alpha-Maske auf das premultiplizierte DIB (alle 4 Kanaele skalieren)
        private unsafe void ApplyFadeMask(int cx, int cy, int radius, float minOpacity)
        {
            if (_dibBits == IntPtr.Zero || _dibW <= 0 || _dibH <= 0) return;
            int x0 = Math.Max(0, cx - radius), x1 = Math.Min(_dibW - 1, cx + radius);
            int y0 = Math.Max(0, cy - radius), y1 = Math.Min(_dibH - 1, cy + radius);
            float invR = 1f / radius;
            byte* basePtr = (byte*)_dibBits;
            for (int y = y0; y <= y1; y++)
            {
                byte* row = basePtr + (long)y * _dibW * 4;
                float dy = y - cy;
                for (int x = x0; x <= x1; x++)
                {
                    float dx = x - cx;
                    float t = MathF.Sqrt(dx * dx + dy * dy) * invR;
                    if (t >= 1f) continue;
                    float s = t * t * (3f - 2f * t);
                    float f = minOpacity + (1f - minOpacity) * s;
                    byte* p = row + x * 4;
                    p[0] = (byte)(p[0] * f + 0.5f);
                    p[1] = (byte)(p[1] * f + 0.5f);
                    p[2] = (byte)(p[2] * f + 0.5f);
                    p[3] = (byte)(p[3] * f + 0.5f);
                }
            }
        }

        private sealed class KeyState
        {
            public float Intensity;
            public bool Prev;
            public readonly Queue<DateTime> Presses = new();
            public int Cps;
            public float Heat; // 0..1, fuer Heatmap-Modus (nicht persistiert)
            public int PressCount; // Tastendruecke seit Start, Seed fuer die Farbanimation "Reaktiv"
        }

        // Laufzeit-Status pro KeyBinding.Id (Intensitaet/CPS), synchronisiert mit _settings.Keys
        private readonly Dictionary<string, KeyState> _states = new();

        // Mausbewegung: Fadenkreuz-Punkt mit Feder-Rueckstellung zur Mitte + geglaettete Trail-Linie
        private double _pendingDx;
        private double _pendingDy;
        private double _realMoveAbs; // nur echte (nicht injizierte) Mausbewegung, fuer die Auto-Umschaltung
        private readonly object _rawLock = new(); // schuetzt _pendingDx/_pendingDy/_realMoveAbs/_logDx/_logDy
        private float _mouseX;
        private float _mouseY;
        private readonly Queue<(PointF pos, long ts)> _mouseTrail = new(); // ts = Stopwatch-Ticks (DateTime.UtcNow ist zu grob/springt)
        private long _lastTrailSampleTs;

        // Maus-Heatmap: kleines Raster akkumuliert Aufenthalt, wird periodisch in ein
        // Mini-Bitmap gerendert (billiger als jeden Tick per SetPixel neu zu zeichnen)
        // und beim Anzeigen hochskaliert/interpoliert -> weicher "Blob"-Look.
        private const int HeatGridSize = 20;
        private readonly float[,] _mouseHeatGrid = new float[HeatGridSize, HeatGridSize];
        private Bitmap _heatBitmap;
        private DateTime _lastHeatBitmapUpdate = DateTime.MinValue;

        // Drag & Drop im Layout-Editor
        private string _dragId; // KeyBinding.Id, "__mouse__" oder null
        private PointF _dragOffset;

        // --- Threading: Das Overlay laeuft auf einem eigenen STA-Thread mit eigener Message-Loop (siehe StartOnOwnThread),
        // damit der UI-Thread (Tray + Einstellungen) nie von Poll-/Render-Ticks belastet wird. Oeffentliche Methoden sind
        // von jedem Thread aufrufbar und leiten sich selbst auf den Overlay-Thread um.
        private readonly int _threadId = Environment.CurrentManagedThreadId;
        private readonly SynchronizationContext _uiContext;  // Haupt-UI-Thread (Rueckweg, z.B. Settings.Save)
        private SynchronizationContext _ownContext;          // Overlay-Thread; ueberlebt RecreateHandle (eigenes Marshal-Control)
        private Thread _thread;
        private int _resyncPending;

        // Schnappschuss von _settings.Keys: der UI-Thread veraendert die Liste (Add/Remove/Profilwechsel), das Overlay
        // iteriert nur ueber dieses Array. Aktualisiert wird es synchron im Changed-Handler (laeuft auf dem aendernden Thread,
        // die Aenderung ist dann abgeschlossen). Die KeyBinding-Objekte selbst sind geteilt (Float/Bool-Lesen ist atomar).
        private volatile KeyBinding[] _keys;

        private bool OnOwnThread => Environment.CurrentManagedThreadId == _threadId;

        // Fuehrt a auf dem Overlay-Thread aus (asynchron, nie blockierend -> keine Deadlocks).
        private void Post(Action a)
        {
            try
            {
                SynchronizationContext ctx = _ownContext;
                if (ctx != null)
                {
                    ctx.Post(_ => { if (!IsDisposed) a(); }, null);
                }
            }
            catch (InvalidOperationException)
            {
                // Overlay-Thread ist schon beendet (App-Ende), inkl. ObjectDisposedException
            }
        }

        // Erzeugt das Overlay auf einem eigenen Hintergrund-STA-Thread und kehrt zurueck, sobald das Fenster existiert.
        public static OverlayForm StartOnOwnThread(AppSettings settings, PressStatsService stats, InputHub input, SynchronizationContext uiContext)
        {
            OverlayForm form = null;
            using var ready = new ManualResetEventSlim(false);
            var thread = new Thread(() =>
            {
                try
                {
                    var ctx = new WindowsFormsSynchronizationContext();
                    SynchronizationContext.SetSynchronizationContext(ctx);
                    form = new OverlayForm(settings, stats, input, uiContext) { _ownContext = ctx };
                    form._thread = Thread.CurrentThread;
                    form.Show();
                }
                catch
                {
                    form = null;
                    throw;
                }
                finally
                {
                    ready.Set();
                }
                Application.Run(); // eigene Message-Loop; Ende ueber OnFormClosed -> ExitThread
            })
            {
                IsBackground = true,
                Name = "KeyFraps.Overlay",
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.Wait();
            return form ?? throw new InvalidOperationException("Overlay konnte nicht gestartet werden.");
        }

        // Schliesst das Overlay (auf seinem Thread) und wartet kurz, bis dessen Message-Loop beendet ist.
        public void Shutdown()
        {
            Thread t = _thread;
            if (OnOwnThread)
            {
                Close();
                return;
            }
            Post(Close);
            t?.Join(2000);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            DisableStreak();
            base.OnFormClosed(e);
            Application.ExitThread(); // beendet die Message-Loop dieses Threads
        }

        public OverlayForm(AppSettings settings, PressStatsService stats, InputHub input, SynchronizationContext uiContext)
        {
            _settings = settings;
            _engine = new ColorEngine(settings);
            _stats = stats;
            _input = input;
            _uiContext = uiContext;
            _keys = _settings.Keys.ToArray();
            _settings.Changed += OnSettingsChanged;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;

            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.Opaque, true);

            SyncStates();

            _timer = new HighResTimer(this, _settings.PollIntervalMs);
            _timer.Tick += Tick;
        }

        // Laeuft auf dem aendernden (UI-)Thread: Key-Schnappschuss sofort ziehen, Rest gebuendelt auf den Overlay-Thread.
        private void OnSettingsChanged(object sender, EventArgs e)
        {
            _keys = _settings.Keys.ToArray();
            if (Interlocked.Exchange(ref _resyncPending, 1) == 1)
            {
                return; // es steht schon ein Re-Sync an
            }
            Post(() =>
            {
                Interlocked.Exchange(ref _resyncPending, 0);
                _timer?.SetInterval(_settings.PollIntervalMs); // startet nur bei geaendertem Wert neu
                SyncStates();
                Render();
            });
        }

        // Legt fuer jede aktuelle KeyBinding einen Laufzeit-Status an bzw. entfernt verwaiste.
        private void SyncStates()
        {
            KeyBinding[] keys = _keys;
            var validIds = new HashSet<string>(keys.Select(k => k.Id));
            foreach (string staleId in _states.Keys.Where(id => !validIds.Contains(id)).ToList())
            {
                _states.Remove(staleId);
            }
            foreach (KeyBinding kb in keys)
            {
                if (!_states.ContainsKey(kb.Id))
                {
                    _states[kb.Id] = new KeyState();
                }
            }
        }

        // Ruhemodus: Overlay verstecken und Eingabe-Timer anhalten (keine Abfrage, keine Zaehlung).
        public void SetActive(bool active)
        {
            if (!OnOwnThread)
            {
                Post(() => SetActive(active));
                return;
            }
            if (active == Visible && active == _timerRunning)
            {
                return;
            }
            if (active)
            {
                _lastTickTs = Stopwatch.GetTimestamp();
                Show();
                UpdateFrameInterval();
                _timer.Start();
                _timerRunning = true;
                Render();
            }
            else
            {
                _timer.Stop();
                _timerRunning = false;
                Hide();
            }
        }

        // Streak-Modus ein-/ausschalten (siehe StreakLayer).
        public void SetStreakMode(bool enabled)
        {
            if (!OnOwnThread)
            {
                Post(() => SetStreakMode(enabled));
                return;
            }
            if (enabled == (_streak != null))
            {
                return;
            }
            if (!enabled)
            {
                DisableStreak();
                return;
            }
            _streak = StreakLayer.TryCreate(() => Post(() => StreakSync(false)));
            StreakSync(true);
        }

        // publish: aktuelles Bild mitschicken. Fehler schalten den Modus still ab, das Overlay bleibt normal aufnehmbar.
        private void StreakSync(bool publish)
        {
            if (_streak == null || !IsHandleCreated)
            {
                return;
            }
            try
            {
                if (publish && _dibBits != IntPtr.Zero)
                {
                    _streak.Publish(Left, Top, _dibW, _dibH, _dibBits);
                }
                _streak.Sync(Handle, IsWindowVisible(Handle), _editMode);
            }
            catch
            {
                DisableStreak();
            }
        }

        private void DisableStreak()
        {
            StreakLayer layer = _streak;
            if (layer == null)
            {
                return;
            }
            _streak = null;
            try { layer.Release(IsHandleCreated ? Handle : IntPtr.Zero); } catch { }
            try { layer.Dispose(); } catch { }
        }

        public void SetEditMode(bool enabled)
        {
            if (!OnOwnThread)
            {
                Post(() => SetEditMode(enabled));
                return;
            }
            if (_editMode == enabled)
            {
                return;
            }
            _editMode = enabled;
            _dragId = null;
            if (IsHandleCreated)
            {
                RecreateHandle();
                StreakSync(true);
            }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                int ex = WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_TOOLWINDOW;
                if (!_editMode)
                {
                    ex |= WS_EX_TRANSPARENT | WS_EX_NOACTIVATE;
                }
                cp.ExStyle |= ex;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);

            StartRawInputThread(); // Maus/Tastatur/HID auf eigenem Thread (einmalig, ueberlebt RecreateHandle)

            UpdateCanvasExtent();
            ApplySizeAndPosition(_settings.Scale * Dpi);
            _appliedScale = _settings.Scale * Dpi;
            UpdateFrameInterval();
            _timer.Start();
            Render();
            StreakSync(true);
        }

        // Neues Fenster startet ohne Affinity (z.B. RecreateHandle): excluded vorher zuruecknehmen.
        protected override void OnHandleDestroyed(EventArgs e)
        {
            try { _streak?.Release(Handle); } catch { }
            base.OnHandleDestroyed(e);
        }

        // Inhalt kommt vollstaendig ueber UpdateLayeredWindow, WM_PAINT wird nicht genutzt.
        protected override void OnPaintBackground(PaintEventArgs e) { }

        // Admin-Modus: Fensterereignisse (billig, wenn aus).
        protected override void OnMove(EventArgs e)
        {
            base.OnMove(e);
            if (AdminMode.IsRunning) AdminMode.LogWindow("overlay", Bounds, DeviceDpi, "move");
            if (!_rendering) StreakSync(true);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (AdminMode.IsRunning) AdminMode.LogWindow("overlay", Bounds, DeviceDpi, "resize");
            if (!_rendering) StreakSync(true);
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            if (AdminMode.IsRunning) AdminMode.LogWindow("overlay", Bounds, DeviceDpi, "dpi");
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (AdminMode.IsRunning) AdminMode.LogWindow("overlay", Bounds, DeviceDpi, Visible ? "show" : "hide");
            StreakSync(true);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_INPUT)
            {
                ProcessRawInput(m.LParam);
            }
            base.WndProc(ref m);
        }

        // Maus/Tastatur-Raw-Input auf eigenem Thread mit Nachrichtenfenster (HWND_MESSAGE): WM_INPUT wird sofort
        // abgeholt, auch wenn ein Render auf dem Overlay-Thread lange dauert. Sonst stauen sich bei Maeusen > 125 Hz
        // die Nachrichten hinter dem Rendern, und die Mauseingabe (auch im Spiel) ruckelt.
        private Thread _rawThread;

        private sealed class RawInputWindow : NativeWindow
        {
            private readonly OverlayForm _owner;
            public RawInputWindow(OverlayForm owner)
            {
                _owner = owner;
                CreateHandle(new CreateParams { Parent = new IntPtr(-3) }); // HWND_MESSAGE
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WM_INPUT)
                {
                    try { _owner.ProcessRawInput(m.LParam); } catch { }
                }
                base.WndProc(ref m);
            }
        }

        private void StartRawInputThread()
        {
            if (_rawThread != null) return;
            _rawThread = new Thread(() =>
            {
                var win = new RawInputWindow(this);
                var rid = new RAWINPUTDEVICE[2];
                rid[0].usUsagePage = HID_USAGE_PAGE_GENERIC;
                rid[0].usUsage = HID_USAGE_GENERIC_MOUSE;
                rid[0].dwFlags = RIDEV_INPUTSINK; // Bewegung auch ohne Fokus empfangen
                rid[0].hwndTarget = win.Handle;
                rid[1].usUsagePage = HID_USAGE_PAGE_GENERIC;
                rid[1].usUsage = HID_USAGE_GENERIC_KEYBOARD;
                rid[1].dwFlags = RIDEV_INPUTSINK; // Tastendruecke fuer die Statistik, passiv (kein Hook)
                rid[1].hwndTarget = win.Handle;
                RegisterRawInputDevices(rid, 2, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
                // Controller/Tablet (HID) ebenfalls hier: PS-Controller senden 250-1000 Reports/s. Auf dem Overlay-Thread
                // stauten sie sich bei langsamen Renders (Systemlast) und wurden minutenlang verspaetet "abgespielt".
                _input.Register(win.Handle);
                Application.Run(); // eigene Message-Loop; Hintergrund-Thread endet mit dem Prozess
                GC.KeepAlive(win);
            })
            {
                IsBackground = true,
                Name = "KeyFraps RawInput",
                Priority = ThreadPriority.AboveNormal,
            };
            _rawThread.SetApartmentState(ApartmentState.STA);
            _rawThread.Start();
        }

        private void ProcessRawInput(IntPtr hRawInput)
        {
            uint size = 0;
            uint headerSize = (uint)Marshal.SizeOf<RAWINPUTHEADER>();
            GetRawInputData(hRawInput, RID_INPUT, IntPtr.Zero, ref size, headerSize);
            if (size == 0)
            {
                return;
            }

            IntPtr buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                if (GetRawInputData(hRawInput, RID_INPUT, buffer, ref size, headerSize) != size)
                {
                    return;
                }

                int type = Marshal.ReadInt32(buffer, 0);
                if (type == HidInput.RimTypeHid)
                {
                    IntPtr hDevice = Marshal.ReadIntPtr(buffer, 8);
                    _input.ProcessHid(buffer, (int)headerSize, hDevice);
                }
                else if (type == (int)RIM_TYPEKEYBOARD && size >= headerSize + 16)
                {
                    // RAWKEYBOARD: MakeCode(0) Flags(2) Reserved(4) VKey(6) Message(8) ExtraInformation(12)
                    int flags = (ushort)Marshal.ReadInt16(buffer, (int)headerSize + 2);
                    int vk = (ushort)Marshal.ReadInt16(buffer, (int)headerSize + 6);
                    if (vk > 0 && vk < 255)
                    {
                        bool down = (flags & 0x01) == 0; // RI_KEY_BREAK
                        if (down && !_rawKeyDown[vk]) _stats.RecordPress(vk);
                        _rawKeyDown[vk] = down;
                    }
                }
                else if (type == (int)RIM_TYPEMOUSE && size >= Marshal.SizeOf<RAWINPUT>())
                {
                    RAWINPUT raw = Marshal.PtrToStructure<RAWINPUT>(buffer);
                    int bf = raw.mouse.usButtonFlags;
                    if (bf != 0)
                    {
                        // Maustasten -> VK (LBUTTON, RBUTTON, MBUTTON, XBUTTON1, XBUTTON2)
                        if ((bf & 0x0001) != 0) _stats.RecordPress(0x01);
                        if ((bf & 0x0004) != 0) _stats.RecordPress(0x02);
                        if ((bf & 0x0010) != 0) _stats.RecordPress(0x04);
                        if ((bf & 0x0040) != 0) _stats.RecordPress(0x05);
                        if ((bf & 0x0100) != 0) _stats.RecordPress(0x06);
                    }
                    if ((raw.mouse.usFlags & 0x01) == 0) // nur relative Bewegung (MOUSE_MOVE_RELATIVE)
                    lock (_rawLock) // Raw-Input-Thread schreibt, Overlay-Tick liest
                    {
                        _pendingDx += raw.mouse.lLastX;
                        _pendingDy += raw.mouse.lLastY;
                        if (AdminMode.IsRunning)
                        {
                            _logDx += raw.mouse.lLastX; // Admin-Modus: Summen bis zur naechsten Protokollzeile
                            _logDy += raw.mouse.lLastY;
                        }
                        // hDevice == 0: per SendInput eingespeist (Steam Input, Remote-Tools) -> kein Hinweis auf echte Maus
                        if (raw.header.hDevice != IntPtr.Zero)
                        {
                            _realMoveAbs += Math.Abs(raw.mouse.lLastX) + Math.Abs(raw.mouse.lLastY);
                        }
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        #region Layout-Editor: Drag & Drop
        private float CurrentScaleOrOne => _appliedScale > 0f ? _appliedScale : 1f;

        private float Snap(float v) => _settings.GridSnap ? MathF.Round(v / _settings.GridSize) * _settings.GridSize : v;

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (!_editMode)
            {
                return;
            }

            float scale = CurrentScaleOrOne;
            var baseP = new PointF(e.X / scale - _canvasOx, e.Y / scale - _canvasOy);

            float dxc = baseP.X - _settings.MouseCircleX;
            float dyc = baseP.Y - _settings.MouseCircleY;
            if (_settings.ShowMouseCircle && MathF.Sqrt(dxc * dxc + dyc * dyc) <= CircleRadius)
            {
                _dragId = "__mouse__";
                _dragOffset = new PointF(dxc, dyc);
                return;
            }

            KeyBinding[] keys = _keys;
            for (int i = keys.Length - 1; i >= 0; i--)
            {
                KeyBinding kb = keys[i];
                if (!kb.Visible)
                {
                    continue;
                }
                if (baseP.X >= kb.X && baseP.X <= kb.X + kb.Width && baseP.Y >= kb.Y && baseP.Y <= kb.Y + kb.Height)
                {
                    _dragId = kb.Id;
                    _dragOffset = new PointF(baseP.X - kb.X, baseP.Y - kb.Y);
                    return;
                }
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!_editMode || _dragId == null)
            {
                return;
            }

            float scale = CurrentScaleOrOne;
            var baseP = new PointF(e.X / scale - _canvasOx, e.Y / scale - _canvasOy);

            if (_dragId == "__mouse__")
            {
                _settings.MouseCircleX = Snap(baseP.X - _dragOffset.X);
                _settings.MouseCircleY = Snap(baseP.Y - _dragOffset.Y);
            }
            else
            {
                KeyBinding kb = _keys.FirstOrDefault(k => k.Id == _dragId);
                if (kb != null)
                {
                    kb.X = Snap(baseP.X - _dragOffset.X);
                    kb.Y = Snap(baseP.Y - _dragOffset.Y);
                }
            }
            Render();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_editMode && _dragId != null)
            {
                _dragId = null;
                if (AdminMode.IsRunning) AdminMode.LogWindow("overlay", Bounds, DeviceDpi, "drag-end");
                // Speichern (Profil-Datei, _meta) gehoert auf den UI-Thread, wo auch alle anderen Settings-Zugriffe laufen.
                if (_uiContext != null)
                {
                    _uiContext.Post(_ => _settings.Save(), null);
                }
                else
                {
                    _settings.Save();
                }
            }
        }
        #endregion

        // Fonts werden gecacht (Erzeugen pro Frame und Taste war sehr teuer). Nur auf dem Overlay-Thread benutzt.
        private static readonly Dictionary<(string, float, FontStyle), Font> FontCache = new();

        private static Font MakeFont(float size, FontStyle style) => MakeFont(null, size, style);

        // name: Schriftfamilie (eingebettet oder installiert); null/leer oder nicht verfuegbar -> Smooch Sans -> Segoe UI.
        private static Font MakeFont(string name, float size, FontStyle style)
        {
            float key = MathF.Round(size * 2f) / 2f; // auf 0.5pt runden -> wenige Cache-Eintraege
            string fam = string.IsNullOrWhiteSpace(name) ? FontCatalog.DefaultName : name;
            if (FontCache.TryGetValue((fam, key, style), out Font cached))
            {
                return cached;
            }

            Font created = null;
            FontFamily family = FontCatalog.Resolve(fam) ?? FontCatalog.Resolve(FontCatalog.DefaultName);
            if (family != null)
            {
                try
                {
                    // Nur Stile verwenden, die die Schrift wirklich hat (sonst wirft GDI+).
                    // Fehlende Stile (z.B. Fett/Kursiv bei Variable-Fonts) werden beim
                    // Zeichnen in DrawStyledText nachgebaut.
                    FontStyle useStyle = FontStyle.Regular;
                    if (style.HasFlag(FontStyle.Bold) && family.IsStyleAvailable(FontStyle.Bold)) useStyle |= FontStyle.Bold;
                    if (style.HasFlag(FontStyle.Italic) && family.IsStyleAvailable(FontStyle.Italic)) useStyle |= FontStyle.Italic;
                    if (!family.IsStyleAvailable(useStyle)) useStyle = family.IsStyleAvailable(FontStyle.Regular) ? FontStyle.Regular : FontStyle.Bold;
                    created = new Font(family, key, useStyle);
                }
                catch
                {
                    created = null;
                }
            }
            created ??= new Font("Segoe UI", key, style);
            FontCache[(fam, key, style)] = created;
            return created;
        }

        // Zeichnet Text mit Fett/Kursiv; fehlende Schnitte werden simuliert
        // (Fett = leicht versetzt doppelt zeichnen, Kursiv = Scherung).
        // effect: 0 keiner, 1 Schatten, 2 Kontur (jeweils in dunkler Farbe unter dem Text).
        private static void DrawStyledText(Graphics g, string text, Font font, Brush brush, PointF pos, SizeF size, bool wantBold, bool wantItalic, int effect = 0)
        {
            bool fakeBold = wantBold && !font.Bold;
            bool fakeItalic = wantItalic && !font.Italic;

            GraphicsState state = g.Save();
            try
            {
                if (fakeItalic)
                {
                    const float k = 0.22f;
                    float baseY = pos.Y + size.Height;
                    using var shear = new Matrix(1f, 0f, -k, 1f, k * baseY, 0f);
                    g.MultiplyTransform(shear, MatrixOrder.Prepend);
                }

                float o = Math.Max(0.5f, font.Size * 0.045f);
                if (effect != 0)
                {
                    // Deckkraft des dunklen Effekts folgt der Textfarbe
                    int ea = brush is SolidBrush sb ? (int)(sb.Color.A * 0.75f) : 190;
                    using var eff = new SolidBrush(Color.FromArgb(ea, 0, 0, 0));
                    float d = Math.Max(0.6f, font.Size * 0.06f);
                    if (effect == 1)
                    {
                        DrawGlyphs(g, text, font, eff, new PointF(pos.X + d, pos.Y + d), o, fakeBold);
                    }
                    else
                    {
                        for (int i = 0; i < 8; i++)
                        {
                            double ang = i * Math.PI / 4.0;
                            DrawGlyphs(g, text, font, eff, new PointF(pos.X + (float)Math.Cos(ang) * d, pos.Y + (float)Math.Sin(ang) * d), o, fakeBold);
                        }
                    }
                }
                DrawGlyphs(g, text, font, brush, pos, o, fakeBold);
            }
            finally
            {
                g.Restore(state);
            }
        }

        private static void DrawGlyphs(Graphics g, string text, Font font, Brush brush, PointF pos, float boldOffset, bool fakeBold)
        {
            g.DrawString(text, font, brush, pos);
            if (fakeBold)
            {
                g.DrawString(text, font, brush, new PointF(pos.X + boldOffset, pos.Y));
            }
        }

        private static float AlignPos(int align, float start, float length, float itemLength, float pad)
        {
            return align switch
            {
                0 => start + pad,
                2 => start + length - itemLength - pad,
                _ => start + (length - itemLength) / 2f,
            };
        }

        private static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

        // Liefert true genau beim Key-Down (steigende Flanke, kein Auto-Repeat).
        private static bool UpdatePress(KeyState k, bool pressed, float dtMs, bool heatmapOn, float heatGainPerPress, float heatCooldownSeconds)
        {
            k.Intensity = pressed ? 1f : Math.Max(0f, k.Intensity - FadeDecayPerMs * dtMs);

            bool keyDown = pressed && !k.Prev;
            if (keyDown)
            {
                k.PressCount++;
                k.Presses.Enqueue(DateTime.UtcNow);
                if (heatmapOn)
                {
                    k.Heat = Math.Min(1f, k.Heat + heatGainPerPress);
                }
            }
            k.Prev = pressed;

            if (heatmapOn)
            {
                float decayPerMs = 1f / Math.Max(0.5f, heatCooldownSeconds * 1000f);
                k.Heat = Math.Max(0f, k.Heat - dtMs * decayPerMs);
            }

            DateTime cutoff = DateTime.UtcNow.AddSeconds(-1);
            while (k.Presses.Count > 0 && k.Presses.Peek() < cutoff)
            {
                k.Presses.Dequeue();
            }
            k.Cps = k.Presses.Count;
            return keyDown;
        }

        private void Tick(object sender, EventArgs e)
        {
            try
            {
                long nowTs = Stopwatch.GetTimestamp();
                float dtMs = (float)((nowTs - _lastTickTs) * 1000.0 / Stopwatch.Frequency);
                if (dtMs < 0.1f) dtMs = 0.1f;
                _lastTickTs = nowTs;

                bool anyPressed = false;
                foreach (KeyBinding kb in _keys)
                {
                    if (_states.TryGetValue(kb.Id, out KeyState state))
                    {
                        bool isDown = Down(kb.VkCode);
                        anyPressed |= isDown;
                        if (isDown != state.Prev && AdminMode.IsRunning)
                        {
                            AdminMode.LogInput(kb.VkCode <= 6 ? "mouse" : "key", (isDown ? "down" : "up") + " VK=0x" + kb.VkCode.ToString("X2"));
                        }
                        float oldInt = state.Intensity, oldHeat = state.Heat;
                        int oldCps = state.Cps;
                        UpdatePress(state, isDown, dtMs, _settings.KeyHeatmapMode, _settings.KeyHeatGainPerPress, _settings.KeyHeatCooldownSeconds);
                        // Statistik zaehlt per Raw Input (ProcessRawInput), unabhaengig von Bindungen/Sichtbarkeit.
                        if (state.Intensity != oldInt || state.Heat != oldHeat || state.Cps != oldCps)
                        {
                            _dirty = true; // Taste hat sich sichtbar veraendert (Druck/Fade/Heat/CPS)
                        }
                    }
                }

                // Schwelle als Rate (ca. 3 Counts pro 8ms), nicht pro Tick: bei 1ms-Ticks haette
                // eine feste Schwelle > 3 jede normale Bewegung verworfen.
                double moveAbs;
                lock (_rawLock) { moveAbs = _realMoveAbs; _realMoveAbs = 0; }
                if (anyPressed || (moveAbs > 0 && moveAbs > 0.375 * Math.Min(dtMs, 50f)))
                {
                    _input.NoteKeyboardMouseActivity();
                }
                _input.Update(_settings);
                _stats.ObserveDevices(_input.Controller, _input.Tablet);
                if (AdminMode.IsRunning) LogAdminInput(nowTs);

                float prevMx = _mouseX, prevMy = _mouseY;
                // Auch VOR dem Update pruefen: verfaellt der letzte abweichende Trail-Punkt im Update,
                // waere TrailStillMoving danach false und das letzte gerenderte Bild (mit Rest-Trail) bliebe stehen.
                bool trailWasMoving = TrailStillMoving();
                UpdateMousePoint(dtMs);
                if (_mouseX != prevMx || _mouseY != prevMy || trailWasMoving || TrailStillMoving())
                {
                    _dirty = true;
                }
                if (AccumulateMouseHeat(dtMs))
                {
                    _heatPending = true;
                }

                // Controller/Tablet (nicht fein verfolgbar) und zeitgesteuerte Farbanimationen -> immer dirty
                _engine.BeginFrame(_clock.Elapsed.TotalSeconds);
                if (_input.Mode != _lastRenderedMode || _editMode != _lastRenderedEdit
                    || (!_editMode && _input.Mode != InputMode.KeyboardMouse) || _engine.Animating)
                {
                    _dirty = true;
                }

                // Mauszeiger-Ausblendung: Maske folgt dem Zeiger und verschwindet, wenn er weg ist / Option aus
                bool fadeNow = GetFadeState(out int fx, out int fy, out int fr, out float fm);
                if (fadeNow != _lastFadeActive
                    || (fadeNow && (fx != _lastFadeX || fy != _lastFadeY || fr != _lastFadeR || fm != _lastFadeMin)))
                {
                    _dirty = true;
                }

                // Nur rendern, wenn sich etwas geaendert hat UND ein Frame-Intervall (Monitor-Hz) vergangen ist.
                // Polling/Zaehlung oben laeuft weiter mit voller Poll-Rate.
                if ((_dirty || _heatPending) && FrameElapsed())
                {
                    UpdateHeatBitmap(); // Rebuild nur direkt vor dem Render
                    Render();
                }
            }
            catch (Exception)
            {
                // Ein einzelner fehlgeschlagener Frame soll die App nie mitreissen -
                // naechster Tick versucht es einfach erneut.
            }
        }

        // Admin-Modus: Mausbewegung (~20 Hz gedrosselt, Summen dx/dy) sowie Controller-/Tablet-Aenderungen protokollieren.
        private long _lastMoveLogTs;
        private long _logDx, _logDy;
        private int _padSig, _tabSig;

        private void LogAdminInput(long nowTs)
        {
            if ((nowTs - _lastMoveLogTs) * 1000.0 / Stopwatch.Frequency >= 50.0)
            {
                long ldx, ldy;
                lock (_rawLock) { ldx = _logDx; ldy = _logDy; _logDx = _logDy = 0; }
                if (ldx != 0 || ldy != 0)
                {
                    AdminMode.LogInput("mouse", "move dx=" + ldx + " dy=" + ldy);
                    _lastMoveLogTs = nowTs;
                }
            }

            ControllerState c = _input.Controller;
            if (c != null && c.Connected)
            {
                int bits = (c.South ? 1 : 0) | (c.East ? 2 : 0) | (c.West ? 4 : 0) | (c.North ? 8 : 0) | (c.L1 ? 16 : 0) | (c.R1 ? 32 : 0)
                    | (c.L3 ? 64 : 0) | (c.R3 ? 128 : 0) | (c.Up ? 256 : 0) | (c.Down ? 512 : 0) | (c.Left ? 1024 : 0) | (c.Right ? 2048 : 0)
                    | (c.Start ? 4096 : 0) | (c.Select ? 8192 : 0) | (c.Home ? 16384 : 0) | (c.Touchpad ? 32768 : 0)
                    | (c.Touch[0].Active ? 65536 : 0) | (c.Touch[1].Active ? 131072 : 0);
                int sig = HashCode.Combine(bits, (int)(c.LT * 10f), (int)(c.RT * 10f), (int)(c.LX * 10f), (int)(c.LY * 10f), (int)(c.RX * 10f), (int)(c.RY * 10f));
                if (sig != _padSig)
                {
                    _padSig = sig;
                    AdminMode.LogInput("controller", "btn=0x" + bits.ToString("X5") + " LT=" + c.LT.ToString("0.0") + " RT=" + c.RT.ToString("0.0")
                        + " L=" + c.LX.ToString("0.0") + "," + c.LY.ToString("0.0") + " R=" + c.RX.ToString("0.0") + "," + c.RY.ToString("0.0"));
                }
            }

            TabletState t = _input.Tablet;
            if (t != null && t.Present)
            {
                int tb = (t.InRange ? 1 : 0) | (t.Touching ? 2 : 0) | (t.Barrel ? 4 : 0) | (t.Barrel2 ? 8 : 0) | (t.Eraser ? 16 : 0);
                int sig = HashCode.Combine(tb, (int)(t.X * 50f), (int)(t.Y * 50f), (int)(t.Pressure * 20f));
                if (sig != _tabSig)
                {
                    _tabSig = sig;
                    AdminMode.LogInput("tablet", "flags=0x" + tb.ToString("X2") + " x=" + t.X.ToString("0.00") + " y=" + t.Y.ToString("0.00") + " p=" + t.Pressure.ToString("0.00"));
                }
            }
        }

        private void UpdateMousePoint(float dtMs)
        {
            // Raw-Input-Thread schreibt die Summen, der Tick liest und setzt sie unter _rawLock zurueck.
            float dx, dy;
            lock (_rawLock)
            {
                dx = (float)_pendingDx;
                dy = (float)_pendingDy;
                _pendingDx = 0;
                _pendingDy = 0;
            }

            float sensitivity = _settings.MouseSensitivity;
            float decayPer16ms = Math.Clamp(_settings.MouseDecayPer16ms, 0.01f, 0.999f);

            // Exakte Integration von x' = u - k*x ueber dtMs (u = Bewegung pro ms, k = Rueckstellrate).
            // Die Auslenkung bei gleicher Mausgeschwindigkeit ist damit unabhaengig von der Tick-Rate;
            // frueher wurde pro Tick (x + d) * decay gerechnet, was bei grossem dt anders ausschlug als bei kleinem.
            float dt = Math.Max(dtMs, 0.1f);
            float k = -MathF.Log(decayPer16ms) / 16f;
            float decay = MathF.Exp(-k * dt);
            float gain = (1f - decay) / (k * dt); // Mittelwert des abklingenden Impulses ueber dt (-> 1 fuer dt -> 0)

            _mouseX = _mouseX * decay + dx * sensitivity * gain;
            _mouseY = _mouseY * decay + dy * sensitivity * gain;

            float maxR = CircleRadius -MouseDotRadius - 4f;
            float mag = MathF.Sqrt(_mouseX * _mouseX + _mouseY * _mouseY);
            if (mag > maxR && mag > 0f)
            {
                float scale = maxR / mag;
                _mouseX *= scale;
                _mouseY *= scale;
            }

            // Trail zeitbasiert abtasten (max. alle 4ms): bei 1ms-Ticks sonst 80er-Limit = nur 80ms Nachlauf,
            // bei 16ms-Ticks nur wenige Punkte. Kopf-Punkt wird bei jedem Tick aktualisiert.
            long nowTs = Stopwatch.GetTimestamp();
            if (_mouseTrail.Count == 0 || (nowTs - _lastTrailSampleTs) * 1000.0 / Stopwatch.Frequency >= 4.0)
            {
                _mouseTrail.Enqueue((new PointF(_mouseX, _mouseY), nowTs));
                _lastTrailSampleTs = nowTs;
            }
            long cutoff = nowTs - (long)(160.0 * Stopwatch.Frequency / 1000.0);
            while (_mouseTrail.Count > 0 && _mouseTrail.Peek().ts < cutoff)
            {
                _mouseTrail.Dequeue();
            }
            while (_mouseTrail.Count > 80) // Sicherheitslimit bei sehr hoher Update-Rate
            {
                _mouseTrail.Dequeue();
            }
        }

        // Traegt die aktuelle Position ins Heat-Raster ein und laesst alles langsam abkuehlen.
        // Reine Array-Arbeit, daher auch bei sehr hoher Tick-Rate unkritisch.
        // Liefert true, solange das Raster noch Waerme enthaelt (Bitmap muss dann neu gebaut werden).
        private bool AccumulateMouseHeat(float dtMs)
        {
            dtMs = Math.Min(dtMs, 50f); // nach UI-Haenger kein Heat-Sprung
            if (!_settings.MouseHeatmapMode)
            {
                return false;
            }
            bool any = false;

            float cr = CircleRadius;
            float nx = (_mouseX + cr) / (cr * 2f);
            float ny = (_mouseY + cr) / (cr * 2f);
            int gx = Math.Clamp((int)(nx * HeatGridSize), 0, HeatGridSize - 1);
            int gy = Math.Clamp((int)(ny * HeatGridSize), 0, HeatGridSize - 1);

            float gainPerMs = _settings.MouseHeatGainPerSecond / 1000f;
            _mouseHeatGrid[gx, gy] = Math.Min(1f, _mouseHeatGrid[gx, gy] + dtMs * gainPerMs);

            float decay = dtMs / Math.Max(0.5f, _settings.MouseHeatCooldownSeconds * 1000f);
            for (int x = 0; x < HeatGridSize; x++)
            {
                for (int y = 0; y < HeatGridSize; y++)
                {
                    if (_mouseHeatGrid[x, y] > 0f)
                    {
                        _mouseHeatGrid[x, y] = Math.Max(0f, _mouseHeatGrid[x, y] - decay);
                        any = true; // war warm -> Bitmap aendert sich
                    }
                }
            }
            return any;
        }

        // true, solange der Trail noch Punkte enthaelt, die vom Kopf abweichen (Trail zieht noch nach).
        private bool TrailStillMoving()
        {
            foreach ((PointF pos, long ts) in _mouseTrail)
            {
                if (pos.X != _mouseX || pos.Y != _mouseY)
                {
                    return true;
                }
            }
            return false;
        }

        // true, wenn seit dem letzten Render mindestens ein Frame-Intervall (Monitor-Hz) vergangen ist.
        private bool FrameElapsed()
        {
            double ms = (Stopwatch.GetTimestamp() - _lastRenderTs) * 1000.0 / Stopwatch.Frequency;
            // halbe Poll-Periode Toleranz, damit das Poll-Raster das Ziel nicht systematisch ueberschiesst
            return ms >= _frameIntervalMs - _settings.PollIntervalMs * 0.5;
        }

        // Bildwiederholrate des Monitors, auf dem das Overlay liegt (Fallback 60, begrenzt 30..240).
        private void UpdateFrameInterval()
        {
            int hz = 60;
            try
            {
                var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
                string dev = Screen.FromControl(this).DeviceName;
                if (EnumDisplaySettings(dev, ENUM_CURRENT_SETTINGS, ref dm) && dm.dmDisplayFrequency > 1)
                {
                    hz = dm.dmDisplayFrequency;
                }
            }
            catch
            {
                // Fallback 60 Hz
            }
            _frameIntervalMs = 1000.0 / Math.Clamp(hz, 30, 240);
        }

        // Rendert das Raster nur alle ~90ms in ein kleines Bitmap (statt jeden Tick per
        // SetPixel neu zu zeichnen) - beim Anzeigen wird dieses Mini-Bitmap hochskaliert
        // und interpoliert, das ergibt den weichen "Blob"-Heatmap-Look.
        private void UpdateHeatBitmap()
        {
            if (!_settings.MouseHeatmapMode)
            {
                _heatPending = false;
                return;
            }

            DateTime now = DateTime.UtcNow;
            if ((now - _lastHeatBitmapUpdate).TotalMilliseconds < 90)
            {
                return; // _heatPending bleibt -> naechster Frame versucht es erneut (Endzustand wird sicher gerendert)
            }
            _lastHeatBitmapUpdate = now;
            _heatPending = false;

            _heatBitmap ??= new Bitmap(HeatGridSize, HeatGridSize, PixelFormat.Format32bppArgb);
            for (int x = 0; x < HeatGridSize; x++)
            {
                for (int y = 0; y < HeatGridSize; y++)
                {
                    Color c = HeatColor(_mouseHeatGrid[x, y], _settings.MouseHeatCold, _settings.MouseHeatHot);
                    _heatBitmap.SetPixel(x, y, c);
                }
            }
        }

        private static Color HeatColor(float t, Color cold, Color hot)
        {
            t = Math.Clamp(t, 0f, 1f);
            // Deckkraft kommt aus den Farben selbst (cold.A .. hot.A), nicht aus t alleine -
            // sonst ist der Kreis bei t=0 unsichtbar statt durchgehend "kalt blau", und die
            // Faerbung "verschwindet" beim Abkuehlen statt zur blauen Grundfarbe zurueckzukehren.
            byte a = (byte)(cold.A + (hot.A - cold.A) * t);
            return Color.FromArgb(a,
                (int)(cold.R + (hot.R - cold.R) * t),
                (int)(cold.G + (hot.G - cold.G) * t),
                (int)(cold.B + (hot.B - cold.B) * t));
        }

        // Von aussen (Settings-Fenster) aufrufbar, um eine Sitzung neu zu beginnen.
        public void ResetMouseHeat()
        {
            if (!OnOwnThread)
            {
                Post(ResetMouseHeat);
                return;
            }
            Array.Clear(_mouseHeatGrid, 0, _mouseHeatGrid.Length);
            _heatBitmap?.Dispose();
            _heatBitmap = null;
            _dirty = true;
        }

        public void ResetKeyHeat()
        {
            if (!OnOwnThread)
            {
                Post(ResetKeyHeat);
                return;
            }
            foreach (KeyState state in _states.Values)
            {
                state.Heat = 0f;
            }
            _dirty = true;
        }

        // Einfache 3-Punkt-Glaettung (Gewichte 1-2-1): numerisch immer stabil,
        // egal wie eng oder weit die Punkte auseinander liegen.
        private static PointF[] SmoothPolyline(List<PointF> pts)
        {
            if (pts.Count < 3)
            {
                return pts.ToArray();
            }

            var smoothed = new PointF[pts.Count];
            smoothed[0] = pts[0];
            smoothed[^1] = pts[^1];
            for (int i = 1; i < pts.Count - 1; i++)
            {
                PointF prev = pts[i - 1];
                PointF cur = pts[i];
                PointF next = pts[i + 1];
                smoothed[i] = new PointF(
                    (prev.X + 2f * cur.X + next.X) / 4f,
                    (prev.Y + 2f * cur.Y + next.Y) / 4f);
            }
            return smoothed;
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

        // Kontur-Faktor: 1 = bisherige Breite (1.5 px), 0 = keine Kontur
        private float OutlineK => _settings.OutlineWidth / 1.5f;

        // Farben einer Taste: Eigenfarben (KeyBinding.IdleArgb/ActiveArgb) ersetzen die globalen Farben und werden NICHT
        // animiert (der Nutzer hat sie bewusst festgelegt); ohne Eigenfarbe gilt Heatmap bzw. globale Farbe plus Farbanimation.
        private void DrawKey(Graphics g, KeyBinding kb, KeyState state)
        {
            var r = new RectangleF(kb.X, kb.Y, kb.Width, kb.Height);
            float inten = state.Intensity;
            Color idleBase = kb.IdleArgb.HasValue ? Color.FromArgb(kb.IdleArgb.Value)
                : _settings.KeyHeatmapMode ? Lerp(_settings.KeyHeatCold, _settings.KeyHeatHot, state.Heat) : _settings.Idle;
            Fill fill = _engine.Resolve(ColorRole.Idle, idleBase, r, inten, state.PressCount, kb.IdleArgb.HasValue);
            if (inten > 0.0005f)
            {
                Color activeBase = kb.ActiveArgb.HasValue ? Color.FromArgb(kb.ActiveArgb.Value) : _settings.Active;
                Fill act = _engine.Resolve(ColorRole.Active, activeBase, r, inten, state.PressCount, kb.ActiveArgb.HasValue);
                fill = Fill.Lerp(fill, act, inten);
            }
            float ok = OutlineK;
            Fill border = _engine.Resolve(ColorRole.Border, _settings.Border, r, inten, state.PressCount);

            // Beschriftung wird in textRect ausgerichtet: flach = ganze Taste, 3D = Oberseite der Keycap.
            RectangleF textRect = r;
            KeycapSkin caps = _settings.Keys3D ? Skin.Keycaps : null;
            if (caps != null)
            {
                float t = Math.Clamp(inten, 0f, 1f);
                KeycapSkin.Sized sized = caps.GetSized(kb.Shape, r.Width, r.Height, CurrentScaleOrOne);
                Bitmap[,] img = sized.Img;
                Skin.DrawLayerFill(g, img[KeycapSkin.Up, KeycapSkin.Base], img[KeycapSkin.Down, KeycapSkin.Base], t, r, fill);
                Skin.DrawLayer(g, img[KeycapSkin.Up, KeycapSkin.Shine], img[KeycapSkin.Down, KeycapSkin.Shine], t, r, Color.FromArgb(fill.Solid.A, Color.White), _settings.ShinePercent / 100f);
                if (ok > 0.02f)
                {
                    Skin.DrawLayerFill(g, img[KeycapSkin.Up, KeycapSkin.Edge], img[KeycapSkin.Down, KeycapSkin.Edge], t, r, border, Math.Min(ok, 2f));
                }
                textRect = caps.Face(kb.Shape, sized, r, t);
            }
            else
            {
                using GraphicsPath path = KeyShapes.CreatePath(kb.Shape, r);
                using Brush brush = fill.CreateBrush();
                g.FillPath(brush, path);
                if (ok > 0.02f)
                {
                    using Brush bb = border.CreateBrush();
                    using var pen = new Pen(bb, _settings.OutlineWidth);
                    g.DrawPath(pen, path);
                }
            }

            TextStyleSettings ls = _settings.LabelStyle;
            TextStyleSettings cs = _settings.CpsStyle;
            const float pad = 4f;

            if (ls.Visible && !string.IsNullOrEmpty(kb.Label))
            {
                float fontSize = Math.Max(4f, r.Height * 0.34f * _settings.LabelFontScale);
                FontStyle fs = (ls.Bold ? FontStyle.Bold : FontStyle.Regular) | (ls.Italic ? FontStyle.Italic : FontStyle.Regular);
                Font font = MakeFont(ls.FontName, fontSize, fs);
                // Textanimation (eigener Kanal); r = Tastenflaeche, damit eine Welle ueber den Text laeuft
                using Brush textBrush = _engine.Resolve(ColorRole.Text, ls.Color, r, inten, state.PressCount).CreateBrush();
                SizeF ts = g.MeasureString(kb.Label, font);

                float x = AlignPos(ls.HAlign, textRect.X, textRect.Width, ts.Width, pad) + ls.OffsetX;
                float y = AlignPos(ls.VAlign, textRect.Y, textRect.Height, ts.Height, pad) + ls.OffsetY;
                if (ls.VAlign == 1 && cs.Visible && cs.VAlign == 2)
                {
                    y -= textRect.Height * 0.12f; // Platz fuer die CPS-Zahl darunter
                }
                DrawStyledText(g, kb.Label, font, textBrush, new PointF(x, y), ts, ls.Bold, ls.Italic, ls.TextEffect);
            }

            if (cs.Visible)
            {
                string cps = state.Cps.ToString();
                float smallSize = Math.Max(3f, r.Height * 0.2f * _settings.CpsFontScale);
                FontStyle fs = (cs.Bold ? FontStyle.Bold : FontStyle.Regular) | (cs.Italic ? FontStyle.Italic : FontStyle.Regular);
                Font smallFont = MakeFont(cs.FontName, smallSize, fs);
                using var smallBrush = new SolidBrush(cs.Color);
                SizeF sz = g.MeasureString(cps, smallFont);

                float x = AlignPos(cs.HAlign, textRect.X, textRect.Width, sz.Width, pad) + cs.OffsetX;
                float y = AlignPos(cs.VAlign, textRect.Y, textRect.Height, sz.Height, 3f) + cs.OffsetY;
                DrawStyledText(g, cps, smallFont, smallBrush, new PointF(x, y), sz, cs.Bold, cs.Italic, cs.TextEffect);
            }
        }

        private void DrawMouseCircle(Graphics g, PointF center, float radius)
        {
            var circleRect = new RectangleF(center.X - radius, center.Y - radius, radius * 2, radius * 2);

            using (Brush fill = _engine.Resolve(ColorRole.Panel, _settings.Panel, circleRect).CreateBrush())
            {
                g.FillEllipse(fill, circleRect);
            }
            if (OutlineK > 0.02f)
            {
                using Brush bb = _engine.Resolve(ColorRole.Border, _settings.Border, circleRect).CreateBrush();
                using var pen = new Pen(bb, 1.6f * OutlineK);
                g.DrawEllipse(pen, circleRect);
            }

            if (_settings.MouseHeatmapMode && _heatBitmap != null)
            {
                GraphicsState clipState = g.Save();
                InterpolationMode oldInterp = g.InterpolationMode;
                try
                {
                    using var clipPath = new GraphicsPath();
                    clipPath.AddEllipse(circleRect);
                    g.SetClip(clipPath);
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    g.DrawImage(_heatBitmap, circleRect);
                }
                finally
                {
                    g.InterpolationMode = oldInterp;
                    g.Restore(clipState);
                }
            }

            using var crossPen = new Pen(CrossColor, 1.1f);
            g.DrawLine(crossPen, center.X - radius, center.Y, center.X + radius, center.Y);
            g.DrawLine(crossPen, center.X, center.Y - radius, center.X, center.Y + radius);

            Fill accent = _engine.Resolve(ColorRole.Accent, _settings.Accent, circleRect);
            PointF[] rawPts = _mouseTrail.Select(t => new PointF(center.X + t.pos.X, center.Y + t.pos.Y)).ToArray();

            // Kopf immer als letzten Punkt anhaengen: der Trail wird nur alle 4ms abgetastet,
            // sonst haengt die Linie dem Punkt hinterher und flackert beim Nachziehen.
            rawPts = rawPts.Append(new PointF(center.X + _mouseX, center.Y + _mouseY)).ToArray();

            // Aufeinanderfolgende (Fast-)Duplikate rausfiltern (z.B. wenn die Maus still steht).
            var pts = new List<PointF>(rawPts.Length);
            const float minDist = 0.05f;
            foreach (PointF p in rawPts)
            {
                if (pts.Count == 0)
                {
                    pts.Add(p);
                    continue;
                }
                PointF last = pts[^1];
                float ddx = p.X - last.X;
                float ddy = p.Y - last.Y;
                if ((ddx * ddx + ddy * ddy) > minDist * minDist)
                {
                    pts.Add(p);
                }
            }

            // Bewusst keine GDI+ DrawCurve-Spline hier: die reagiert instabil sowohl auf
            // (fast-)identische Punkte (still stehende Maus) als auch auf grosse Spruenge
            // zwischen Punkten (schnelle/lange Bewegungen) und kann dabei Exceptions werfen,
            // die den kompletten Render-Frame ausfallen lassen. Stattdessen: einfache,
            // garantiert stabile 3-Punkt-Glaettung + normale Linien.
            if (pts.Count >= 2)
            {
                PointF[] smooth = SmoothPolyline(pts);
                using Brush trailBrush = accent.WithAlpha(150).CreateBrush();
                using var trailPen = new Pen(trailBrush, 2.6f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                    LineJoin = LineJoin.Round,
                };
                g.DrawLines(trailPen, smooth);
            }

            PointF head = new(center.X + _mouseX, center.Y + _mouseY);
            using var headBrush = new SolidBrush(accent.AtPoint(head));
            g.FillEllipse(headBrush, head.X - MouseDotRadius, head.Y - MouseDotRadius, MouseDotRadius * 2, MouseDotRadius * 2);
        }

        private void DrawEditOverlay(Graphics g)
        {
            if (_settings.GridSnap)
            {
                using var gridPen = new Pen(Color.FromArgb(35, 255, 255, 255), 1f);
                for (int gx = 0; gx < BaseFormWidth; gx += Math.Max(2, _settings.GridSize))
                {
                    g.DrawLine(gridPen, gx, 0, gx, BaseFormHeight);
                }
                for (int gy = 0; gy < BaseFormHeight; gy += Math.Max(2, _settings.GridSize))
                {
                    g.DrawLine(gridPen, 0, gy, BaseFormWidth, gy);
                }
            }

            using var hintPen = new Pen(EditHintColor, 1.4f) { DashStyle = DashStyle.Dash };
            foreach (KeyBinding kb in _keys)
            {
                if (!kb.Visible) continue;
                g.DrawRectangle(hintPen, kb.X, kb.Y, kb.Width, kb.Height);
            }
            if (_settings.ShowMouseCircle)
            {
                float hr = CircleRadius;
                g.DrawEllipse(hintPen, _settings.MouseCircleX - hr, _settings.MouseCircleY - hr, hr * 2, hr * 2);
            }

            Font bannerFont = MakeFont(11f, FontStyle.Bold);
            using var bannerBrush = new SolidBrush(EditHintColor);
            g.DrawString("Layout-Bearbeitung aktiv \u2013 ziehen zum Verschieben", bannerFont, bannerBrush, 4, BaseFormHeight - 18);
        }

        // Leinwand = Basis-Flaeche + Bounding-Box des (skalierten) Mauskreises, damit er nie abgeschnitten wird.
        // Liefert true, wenn sich die Leinwand geaendert hat.
        private bool UpdateCanvasExtent()
        {
            float cx = _settings.MouseCircleX, cy = _settings.MouseCircleY, r = CircleRadius;
            bool show = _settings.ShowMouseCircle;
            string key = show ? $"{cx:0.##}|{cy:0.##}|{r:0.##}" : "-";
            if (key == _canvasKey)
            {
                return false;
            }
            _canvasKey = key;

            float minX = 0f, minY = 0f, maxX = BaseFormWidth, maxY = BaseFormHeight;
            if (show && float.IsFinite(cx) && float.IsFinite(cy))
            {
                const float pad = 3f; // Platz fuer Kontur/Hint-Linie
                minX = Math.Min(minX, cx - r - pad);
                minY = Math.Min(minY, cy - r - pad);
                maxX = Math.Max(maxX, cx + r + pad);
                maxY = Math.Max(maxY, cy + r + pad);
            }
            float ox = MathF.Ceiling(-minX), oy = MathF.Ceiling(-minY);
            float nw = MathF.Ceiling(maxX) + ox, nh = MathF.Ceiling(maxY) + oy;
            bool changed = ox != _canvasOx || oy != _canvasOy || nw != _canvasW || nh != _canvasH;
            _canvasOx = ox; _canvasOy = oy; _canvasW = nw; _canvasH = nh;
            return changed;
        }

        private void ApplySizeAndPosition(float scale)
        {
            int w = Math.Max(1, (int)Math.Ceiling(_canvasW * scale));
            int h = Math.Max(1, (int)Math.Ceiling(_canvasH * scale));

            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            int margin = (int)(30 * Dpi);
            // Die Basis-Flaeche bleibt an ihrem Platz; ein ueberstehender Mauskreis vergroessert nur die Leinwand.
            int px = wa.Right - (int)(BaseFormWidth * scale) - margin - (int)Math.Round(_canvasOx * scale);
            int py = wa.Top + margin - (int)Math.Round(_canvasOy * scale);

            Size = new Size(w, h);
            Location = new Point(px, py);
        }

        private void Render()
        {
            // Im Ruhemodus (versteckt, Timer aus) nichts zeichnen; SetActive(true) rendert beim Aufwachen.
            if (!IsHandleCreated || !_timerRunning)
            {
                return;
            }

            _dirty = false;
            long frameT0 = AdminMode.IsRunning ? Stopwatch.GetTimestamp() : 0; // Admin-Modus: Frame-Dauer
            _engine.BeginFrame(_clock.Elapsed.TotalSeconds);
            _lastRenderTs = Stopwatch.GetTimestamp();
            _lastRenderedEdit = _editMode;
            _lastRenderedMode = _editMode ? InputMode.KeyboardMouse : _input.Mode;

            float scale = Math.Clamp(_settings.Scale, 0.4f, 4f) * Dpi;
            bool canvasChanged = UpdateCanvasExtent();
            if (canvasChanged || Math.Abs(scale - _appliedScale) > 0.0001f)
            {
                _rendering = true;
                try { ApplySizeAndPosition(scale); }
                finally { _rendering = false; }
                _appliedScale = scale;
            }

            if (Width <= 0 || Height <= 0)
            {
                return;
            }

            if (!EnsureDib(Width, Height))
            {
                return;
            }
            Bitmap bmp = _frameBmp;
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);
                // SmoothingMode glaettet nur Formen/Linien, NICHT Text. Fuer sauberen Text auf
                // transparentem Hintergrund braucht es zusaetzlich TextRenderingHint.AntiAlias
                // (ClearType/SystemDefault erzeugt auf transparenten Bitmaps Farbraender).
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                g.ScaleTransform(scale, scale); // "alles bisschen groesser" ueber Settings
                g.TranslateTransform(_canvasOx, _canvasOy); // Basis-Ursprung innerhalb der erweiterten Leinwand

                // Im Layout-Editor immer die Tastatur/Maus-Ansicht (dort werden Tasten verschoben).
                InputMode mode = _editMode ? InputMode.KeyboardMouse : _input.Mode;
                var colors = new DrawColors(_settings.Idle, _settings.Active, _settings.Border, _settings.Accent, _settings.LabelStyle.Color,
                    _settings.Panel, _engine, _settings.ShinePercent / 100f, OutlineK, _settings.ControllerColors);

                if (mode == InputMode.Controller)
                {
                    DeviceRenderers.TouchDrawEnabled = _settings.TouchpadDrawing;
                    DeviceRenderers.TouchFadeSeconds = _settings.TouchpadDrawFadeSeconds;
                    // Controller-Modus ersetzt die komplette Darstellung.
                    ControllerKind kind = InputHub.EffectiveKind(_input.Controller, _settings.ControllerType);
                    if (kind == ControllerKind.PlayStation && _settings.DeviceSkins && Skin.Controller != null)
                    {
                        DeviceRenderers.DrawControllerSkin(g, Skin, _input.Controller, colors, scale, _settings.StickTravelScale);
                    }
                    else
                    {
                        DeviceRenderers.DrawController(g, _input.Controller, kind, colors, _settings.StickTravelScale);
                    }
                }
                else
                {
                    foreach (KeyBinding kb in _keys)
                    {
                        if (!kb.Visible) continue;
                        if (_states.TryGetValue(kb.Id, out KeyState state))
                        {
                            DrawKey(g, kb, state);
                        }
                    }

                    if (_settings.ShowMouseCircle)
                    {
                        var circleCenter = new PointF(_settings.MouseCircleX, _settings.MouseCircleY);
                        if (mode == InputMode.Tablet)
                        {
                            // Tablet-Modus ersetzt den Mauskreis und skaliert mit ihm (um dessen Mittelpunkt).
                            float cs = Math.Clamp(_settings.MouseCircleScale, 0.5f, 2.5f);
                            GraphicsState tabState = g.Save();
                            g.TranslateTransform(circleCenter.X, circleCenter.Y);
                            g.ScaleTransform(cs, cs);
                            g.TranslateTransform(-circleCenter.X, -circleCenter.Y);
                            if (_settings.DeviceSkins && Skin.Tablet != null && Skin.PenCursor != null)
                            {
                                DeviceRenderers.DrawTabletSkin(g, Skin, _input.Tablet, circleCenter, colors, scale * cs);
                            }
                            else
                            {
                                DeviceRenderers.DrawTablet(g, _input.Tablet, circleCenter, colors);
                            }
                            g.Restore(tabState);
                        }
                        else
                        {
                            DrawMouseCircle(g, circleCenter, CircleRadius);
                        }
                    }
                }

                if (_editMode)
                {
                    DrawEditOverlay(g);
                }
            }

            // Graphics ist hier bereits entsorgt (using oben) -> DIB-Bits sind sicher zugreifbar
            _lastFadeActive = GetFadeState(out int fadeX, out int fadeY, out int fadeR, out float fadeMin);
            if (_lastFadeActive)
            {
                ApplyFadeMask(fadeX, fadeY, fadeR, fadeMin);
                _lastFadeX = fadeX; _lastFadeY = fadeY; _lastFadeR = fadeR; _lastFadeMin = fadeMin;
            }

            PresentFrame(255);
            if (frameT0 != 0)
            {
                AdminMode.LogFrame("overlay", (Stopwatch.GetTimestamp() - frameT0) * 1000.0 / Stopwatch.Frequency);
            }
        }

        // Legt DIB-Section (32bpp, top-down) + Memory-DC einmalig an und haengt ein PArgb-Bitmap auf den DIB-Speicher.
        // Bei Groessenaenderung wird neu erzeugt.
        private bool EnsureDib(int w, int h)
        {
            if (_frameBmp != null && _dibW == w && _dibH == h)
            {
                return true;
            }
            FreeDib();

            var bmi = new BITMAPINFOHEADER
            {
                biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = w,
                biHeight = -h, // negativ = top-down, passt zum GDI+-Bitmap (Stride = w*4)
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0, // BI_RGB
            };
            _dibHandle = CreateDIBSection(IntPtr.Zero, ref bmi, 0, out _dibBits, IntPtr.Zero, 0);
            if (_dibHandle == IntPtr.Zero || _dibBits == IntPtr.Zero)
            {
                FreeDib();
                return false;
            }
            _dibDc = CreateCompatibleDC(IntPtr.Zero);
            _dibOldObj = SelectObject(_dibDc, _dibHandle);
            _dibW = w;
            _dibH = h;
            // PArgb = premultiplied, genau das, was UpdateLayeredWindow mit AC_SRC_ALPHA erwartet
            _frameBmp = new Bitmap(w, h, w * 4, PixelFormat.Format32bppPArgb, _dibBits);
            return true;
        }

        private void FreeDib()
        {
            _frameBmp?.Dispose(); // zuerst, da es auf den DIB-Speicher zeigt
            _frameBmp = null;
            if (_dibDc != IntPtr.Zero)
            {
                SelectObject(_dibDc, _dibOldObj);
                DeleteDC(_dibDc);
            }
            if (_dibHandle != IntPtr.Zero)
            {
                DeleteObject(_dibHandle);
            }
            _dibDc = IntPtr.Zero;
            _dibHandle = IntPtr.Zero;
            _dibOldObj = IntPtr.Zero;
            _dibBits = IntPtr.Zero;
            _dibW = _dibH = 0;
        }

        private void PresentFrame(byte opacity)
        {
            var size = new SIZE(_dibW, _dibH);
            var pointSource = new POINT(0, 0);
            var topPos = new POINT(Left, Top);
            var blend = new BLENDFUNCTION
            {
                BlendOp = AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = opacity,
                AlphaFormat = AC_SRC_ALPHA
            };

            // hdcDst = NULL ist erlaubt (Bildschirm-DC), spart GetDC/ReleaseDC pro Frame
            UpdateLayeredWindow(Handle, IntPtr.Zero, ref topPos, ref size, _dibDc, ref pointSource, 0, ref blend, ULW_ALPHA);
            StreakSync(true);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                DisableStreak();
                _settings.Changed -= OnSettingsChanged;
                _timer?.Dispose();
                _heatBitmap?.Dispose();
                _skin?.Dispose();
                FreeDib();
            }
            base.Dispose(disposing);
        }
    }
}
