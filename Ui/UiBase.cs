using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Windows.Forms;

namespace KeyFraps.Ui
{
    internal interface IBackdrop
    {
        Color Backdrop { get; }
    }

    internal interface IAnimated
    {
        // Ein Animationsschritt; true = laeuft noch (bleibt registriert), false = fertig.
        bool StepAnimation();
    }

    // Gemeinsamer Animations-Takt fuer alle laufenden Animationen. Getaktet wird auf die Bildwiederholrate:
    // ein Hintergrund-Thread wartet per DwmFlush auf den naechsten DWM-Frame und postet genau einen Tick an den
    // UI-Thread (kein WM_TIMER mit ~15,6 ms Raster -> gleichmaessiges Pacing). Ohne UI-Kontext: Timer-Rueckfall.
    internal static class Animator
    {
        private static readonly List<IAnimated> Items = new();
        private static readonly List<IAnimated> Work = new();
        private static readonly List<Control> Tops = new();
        private static Timer _timer;
        private static System.Threading.SynchronizationContext _ui;
        private static System.Threading.Thread _pacer;
        private static readonly System.Threading.ManualResetEventSlim Wake = new(false);
        private static volatile bool _active;
        private static int _pending;
        private static long _lastTick;

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        private static extern int DwmFlush();

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool RedrawWindow(IntPtr hwnd, IntPtr rect, IntPtr rgn, uint flags);

        private const uint RDW_ALLCHILDREN = 0x80, RDW_UPDATENOW = 0x100;

        public static string Mode => _pacer != null ? "dwm" : "timer";

        // Es laeuft mindestens eine Animation (Idle-Arbeit soll dann warten).
        public static bool Busy => Items.Count > 0;

        public static void Register(IAnimated a)
        {
            if (!Items.Contains(a)) Items.Add(a);
            if (_ui == null && System.Threading.SynchronizationContext.Current is WindowsFormsSynchronizationContext ctx) _ui = ctx;
            if (_ui != null)
            {
                _active = true;
                if (_pacer == null)
                {
                    _pacer = new System.Threading.Thread(PacerLoop) { IsBackground = true, Name = "KeyFraps.FramePacer" };
                    _pacer.Start();
                }
                Wake.Set();
                return;
            }
            if (_timer == null)
            {
                _timer = new Timer { Interval = 10 };
                _timer.Tick += (s, e) => Tick();
            }
            if (!_timer.Enabled) _timer.Start();
        }

        // Fuer Formen/Overlays: step liefert true, solange weiter animiert werden soll.
        // owner: Control, das der Schritt veraendert (wird nach dem Tick sofort mitgezeichnet).
        public static void Run(Func<bool> step, Control owner = null) => Register(new FuncAnim(step, owner));

        // Laeuft im Hintergrund: pro DWM-Frame genau ein Tick (zusammengefasst, falls der UI-Thread hinterherhaengt).
        private static void PacerLoop()
        {
            long last = System.Diagnostics.Stopwatch.GetTimestamp();
            while (true)
            {
                if (!_active) { Wake.Wait(); continue; }
                int ms = Display.FrameMs();
                int hr;
                try { hr = DwmFlush(); } catch { hr = -1; }
                long now = System.Diagnostics.Stopwatch.GetTimestamp();
                double el = (now - last) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                // DWM aus / Flush kehrt sofort zurueck: nicht spinnen, sondern grob im Bildtakt schlafen.
                if (hr != 0 || el < ms * 0.5) System.Threading.Thread.Sleep(ms);
                last = System.Diagnostics.Stopwatch.GetTimestamp();
                if (!_active) continue;
                if (System.Threading.Interlocked.Exchange(ref _pending, 1) == 0)
                {
                    try { _ui.Post(static _ => { System.Threading.Interlocked.Exchange(ref _pending, 0); Tick(); }, null); }
                    catch { System.Threading.Interlocked.Exchange(ref _pending, 0); }
                }
            }
        }

        private static void Tick()
        {
            if (Items.Count == 0)
            {
                // Nichts mehr zu tun: Taktgeber schlafen legen, sonst postet er weiter jeden Frame.
                _active = false;
                Wake.Reset();
                _timer?.Stop();
                return;
            }
            long t0 = 0;
            long adminStart = AdminMode.IsRunning ? System.Diagnostics.Stopwatch.GetTimestamp() : 0; // Admin-Modus: Frame-Zeit der Oberflaeche
            if (Perf.On)
            {
                t0 = Perf.Stamp();
                if (_lastTick != 0) Perf.AddMs("tick:interval", (t0 - _lastTick) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
                _lastTick = t0;
            }
            Work.Clear();
            Work.AddRange(Items);
            Tops.Clear();
            foreach (IAnimated a in Work)
            {
                bool more;
                try { more = a.StepAnimation(); }
                catch { more = false; }
                if (!more) Items.Remove(a);
                Control owner = a is Control c ? c : a is FuncAnim f ? f.Owner : null;
                Control top = owner is { IsDisposed: false, IsHandleCreated: true } ? owner.TopLevelControl : null;
                if (top is { IsHandleCreated: true } && !Tops.Contains(top)) Tops.Add(top);
            }
            long t1 = Perf.On ? Perf.Stamp() : 0;
            // Alle in diesem Tick ungueltig gewordenen Flaechen jetzt in einem Durchgang zeichnen (statt irgendwann per WM_PAINT).
            // Ein spaeterer Schritt im selben Tick kann die Form geschlossen haben (z. B. Ausblenden -> Close()):
            // .Handle auf einer disposten Form wuerde das Handle neu anlegen wollen -> ObjectDisposedException.
            foreach (Control top in Tops)
            {
                if (top.IsDisposed || !top.IsHandleCreated) continue;
                RedrawWindow(top.Handle, IntPtr.Zero, IntPtr.Zero, RDW_UPDATENOW | RDW_ALLCHILDREN);
            }
            if (Perf.On)
            {
                Perf.AddMs("tick:step", (t1 - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
                Perf.AddMs("tick:flush", Perf.MsSince(t1));
                Perf.AddMs("tick:total", Perf.MsSince(t0));
            }
            if (adminStart != 0)
                AdminMode.LogFrame("settings", (System.Diagnostics.Stopwatch.GetTimestamp() - adminStart) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
            if (Items.Count == 0)
            {
                _active = false;
                Wake.Reset();
                _timer?.Stop();
                _lastTick = 0;
            }
        }

        private sealed class FuncAnim : IAnimated
        {
            private readonly Func<bool> _step;
            public Control Owner { get; }
            public FuncAnim(Func<bool> step, Control owner) { _step = step; Owner = owner; }
            public bool StepAnimation() => _step();
        }
    }

    // Ein-/Ausblenden von Popup-Formularen. Nutzung: FadeIn direkt nach dem Positionieren aufrufen
    // (setzt Opacity selbst auf 0; am besten vor Show(), damit nichts aufblitzt); FadeOut(f, () => f.Close()).
    // Ein neuer Aufruf auf derselben Form bricht den vorigen ab.
    internal static class PopupAnim
    {
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Form, object> Tokens = new();

        private static object NewToken(Form f)
        {
            var t = new object();
            Tokens.Remove(f);
            Tokens.Add(f, t);
            return t;
        }

        private static bool Current(Form f, object token) => !f.IsDisposed && Tokens.TryGetValue(f, out object t) && ReferenceEquals(t, token);

        public static void FadeIn(Form f, int ms = Motion.Popup)
        {
            object token = NewToken(f);
            if (Theme.ReducedMotion || ms <= 0) { f.Opacity = 1; return; }
            int top = f.Top, off = (int)Math.Round(5f * f.DeviceDpi / 96f);
            f.Opacity = 0;
            f.Top = top + off;
            var tw = new Tween(0f);
            tw.Go(1f, ms, Ease.Smooth);
            Animator.Run(() =>
            {
                if (!Current(f, token)) return false;
                tw.Step();
                f.Opacity = tw.Value;
                f.Top = top + (int)Math.Round(off * (1f - tw.Value));
                return tw.Running;
            });
        }

        public static void FadeOut(Form f, Action done, int ms = Motion.Popup * 2 / 3)
        {
            object token = NewToken(f);
            if (Theme.ReducedMotion || ms <= 0) { f.Opacity = 0; done?.Invoke(); return; }
            var tw = new Tween((float)f.Opacity);
            tw.Go(0f, ms, Ease.Smooth);
            Animator.Run(() =>
            {
                if (!Current(f, token)) return false;
                tw.Step();
                f.Opacity = tw.Value;
                if (tw.Running) return true;
                done?.Invoke();
                return false;
            });
        }
    }

    // Basis aller selbst gezeichneten Controls. Gezeichnet wird in logischen Pixeln (96 dpi);
    // K = DeviceDpi / 96 skaliert auf die tatsaechliche Aufloesung (scharf bei 100/125/150 %).
    internal abstract class UiControl : Control, IAnimated
    {
        private readonly List<Tween> _tweens = new();

        public float K => Math.Max(0.5f, DeviceDpi / 96f);

        protected UiControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw | ControlStyles.Opaque, true);
            TabStop = false;
            DoubleBuffered = true;
        }

        // Hoehe in logischen Pixeln fuer eine gegebene logische Breite.
        public abstract float LogicalHeight(float logicalWidth);

        // Bevorzugte Breite fuer Zeilen mit natuerlicher Breite (-1 = fuellt den Platz).
        public virtual float PreferredLogicalWidth => -1f;

        public Color BackdropColor
        {
            get
            {
                for (Control c = Parent; c != null; c = c.Parent)
                {
                    if (c is IBackdrop b) return b.Backdrop;
                }
                return Theme.Window;
            }
        }

        protected Tween NewTween(float v)
        {
            var t = new Tween(v);
            _tweens.Add(t);
            return t;
        }

        protected void Kick()
        {
            Animator.Register(this);
            Invalidate();
        }

        protected PointF L(Point p) => new(p.X / K, p.Y / K);

        protected bool ShowFocus => Focused && ShowFocusCues;

        protected override void OnPaint(PaintEventArgs e)
        {
            long pt = Perf.On ? Perf.Stamp() : 0;
            Graphics g = e.Graphics;
            g.FillRectangle(Theme.Brush(BackdropColor), ClientRectangle);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.ScaleTransform(K, K);
            Draw(g, Width / K, Height / K);
            g.ResetTransform();
            if (Perf.On) Perf.Paint(GetType(), pt);
        }

        protected abstract void Draw(Graphics g, float w, float h);

        protected void FocusRing(Graphics g, RectangleF r, float radius)
        {
            if (ShowFocus) Theme.StrokeRound(g, RectangleF.Inflate(r, -1f, -1f), radius, Theme.AccentSolid, 2f);
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

        bool IAnimated.StepAnimation()
        {
            if (IsDisposed) return false;
            bool any = false;
            foreach (Tween t in _tweens)
            {
                t.Step();
                any |= t.Running;
            }
            Invalidate();
            return any;
        }
    }

    // Vertikaler Stapel mit Innenabstand und Zeilenabstand (logische Pixel).
    internal class UiStack : Control, IBackdrop
    {
        public Padding PadL { get; set; } = Padding.Empty;
        public float Gap { get; set; } = 14f;
        public float TopExtra { get; set; }
        public virtual Color Backdrop => Theme.Window;
        public float K => Math.Max(0.5f, DeviceDpi / 96f);

        public UiStack()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Opaque, true);
        }

        public IEnumerable<Control> Items => Controls.Cast<Control>();

        public virtual float LogicalHeight(float logicalWidth)
        {
            float inner = logicalWidth - PadL.Left - PadL.Right;
            float h = PadL.Top + TopExtra + PadL.Bottom;
            bool first = true;
            foreach (Control c in Items)
            {
                if (!first) h += Gap;
                h += ChildHeight(c, inner);
                first = false;
            }
            return h;
        }

        public static float ChildHeight(Control c, float logicalWidth) => c switch
        {
            UiControl u => u.LogicalHeight(logicalWidth),
            UiStack s => s.LogicalHeight(logicalWidth),
            HRow r => r.LogicalHeight(logicalWidth),
            Page p => p.LogicalHeight(logicalWidth),
            _ => c.Height / Math.Max(0.5f, c.DeviceDpi / 96f),
        };

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            float k = K;
            int x = (int)(PadL.Left * k);
            int innerW = Math.Max(1, Width - (int)((PadL.Left + PadL.Right) * k));
            float y = (PadL.Top + TopExtra) * k;
            foreach (Control c in Items)
            {
                int h = (int)Math.Ceiling(ChildHeight(c, innerW / k) * k);
                c.SetBounds(x, (int)y, innerW, h);
                y += h + Gap * k;
            }
        }

        // Solange der Stapel noch keine Breite hat (Aufbau vor dem Einhaengen), lohnt kein Layout pro Put (O(n^2));
        // die erste echte Groesse loest OnLayout ohnehin aus.
        protected override void OnControlAdded(ControlEventArgs e) { base.OnControlAdded(e); if (Width > 1) PerformLayout(); }
        protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); PerformLayout(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            long pt = Perf.On ? Perf.Stamp() : 0;
            e.Graphics.FillRectangle(Theme.Brush(Backdrop), ClientRectangle);
            if (Perf.On) Perf.Paint(GetType(), pt);
        }
    }

    // Waagrechte Zeile: Kinder mit gleicher Breite (Equal) oder natuerlicher Breite (Natural, mit Umbruch).
    internal sealed class HRow : Control, IBackdrop
    {
        public bool Equal { get; set; } = true;
        public float Gap { get; set; } = 10f;
        public Color Backdrop => BackdropOf(this);
        public float K => Math.Max(0.5f, DeviceDpi / 96f);

        public HRow()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Opaque, true);
        }

        private static Color BackdropOf(Control c)
        {
            for (Control p = c.Parent; p != null; p = p.Parent)
            {
                if (p is IBackdrop b) return b.Backdrop;
            }
            return Theme.Window;
        }

        private IEnumerable<Control> Items => Controls.Cast<Control>();

        private List<List<(Control c, float w)>> Rows(float logicalWidth)
        {
            var rows = new List<List<(Control, float)>>();
            if (Equal)
            {
                var items = Items.ToList();
                float w = (logicalWidth - Gap * Math.Max(0, items.Count - 1)) / Math.Max(1, items.Count);
                rows.Add(items.Select(c => (c, w)).ToList());
                return rows;
            }

            var cur = new List<(Control, float)>();
            float used = 0;
            foreach (Control c in Items)
            {
                float pw = c is UiControl u && u.PreferredLogicalWidth > 0 ? u.PreferredLogicalWidth : 120f;
                if (cur.Count > 0 && used + Gap + pw > logicalWidth)
                {
                    rows.Add(cur);
                    cur = new List<(Control, float)>();
                    used = 0;
                }
                used += (cur.Count > 0 ? Gap : 0) + pw;
                cur.Add((c, pw));
            }
            if (cur.Count > 0) rows.Add(cur);
            return rows;
        }

        public float LogicalHeight(float logicalWidth)
        {
            float h = 0;
            bool first = true;
            foreach (var row in Rows(logicalWidth))
            {
                if (!first) h += Gap;
                h += row.Count == 0 ? 0 : row.Max(t => UiStack.ChildHeight(t.c, t.w));
                first = false;
            }
            return h;
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            float k = K, lw = Width / k, y = 0;
            foreach (var row in Rows(lw))
            {
                float x = 0, rowH = row.Count == 0 ? 0 : row.Max(t => UiStack.ChildHeight(t.c, t.w));
                foreach (var (c, w) in row)
                {
                    c.SetBounds((int)(x * k), (int)(y * k), (int)Math.Ceiling(w * k), (int)Math.Ceiling(UiStack.ChildHeight(c, w) * k));
                    x += w + Gap;
                }
                y += rowH + Gap;
            }
        }

        protected override void OnControlAdded(ControlEventArgs e) { base.OnControlAdded(e); if (Width > 1) PerformLayout(); }
        protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); PerformLayout(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.FillRectangle(Theme.Brush(Backdrop), ClientRectangle);
        }
    }

    // Karte: bg.card, Radius 28, Padding 26, Titel 20/600.
    internal sealed class Card : UiStack, IAnimated
    {
        private readonly string _title;
        private readonly Tween _hover = new(0f);
        private bool _hot;

        public override Color Backdrop => Theme.Lerp(Theme.Card, Theme.CardHover, _hover.Value);

        public Card(string title)
        {
            _title = title;
            PadL = new Padding(26, 26, 26, 26);
            Gap = 14f;
            TopExtra = 26f + 22f; // Titelzeile + Abstand zum Inhalt
        }

        // Hover wird vom Fenster-Timer gemeldet (die Kinder decken die Karte ab).
        public void SetHot(bool hot)
        {
            if (hot == _hot) return;
            _hot = hot;
            if (Theme.ReducedMotion) { _hover.Set(hot ? 1f : 0f); _lastBack = Backdrop.ToArgb(); Invalidate(); InvalidateChildren(); return; }
            _hover.Go(hot ? 1f : 0f, Motion.Hover, Ease.Smooth);
            Animator.Register(this);
        }

        // Farbe ist nur ~4 Stufen breit: nur neu zeichnen (Karte + alle Kinder), wenn sich der Farbwert wirklich aendert.
        private int _lastBack = Theme.Card.ToArgb();

        bool IAnimated.StepAnimation()
        {
            if (IsDisposed) return false;
            _hover.Step();
            int now = Backdrop.ToArgb();
            if (now != _lastBack)
            {
                _lastBack = now;
                Invalidate();
                InvalidateChildren();
            }
            return _hover.Running;
        }

        private void InvalidateChildren()
        {
            foreach (Control c in Controls) c.Invalidate(true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            long pt = Perf.On ? Perf.Stamp() : 0;
            Graphics g = e.Graphics;
            g.FillRectangle(Theme.Brush(Theme.Window), ClientRectangle);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.ScaleTransform(K, K);
            float w = Width / K, h = Height / K;
            Theme.FillRound(g, new RectangleF(0, 0, w, h), 28f, Backdrop);
            Theme.Text_(g, _title, Theme.Ui(20f, FontStyle.Bold), Theme.Text, new RectangleF(26, 22, w - 52, 30), Theme.Left);
            g.ResetTransform();
            if (Perf.On) Perf.Paint(typeof(Card), pt);
        }
    }

    // Eine Seite (Tab): freie Anordnung von Spalten in einem 3-Spalten-Raster (Spalte, Start, Breite).
    internal sealed class Page : Control, IBackdrop
    {
        public const float ColGap = 20f;
        private readonly List<(Control col, int start, int span)> _cols = new();
        public Color Backdrop => Theme.Window;
        public float K => Math.Max(0.5f, DeviceDpi / 96f);

        public Page()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Opaque, true);
        }

        public IEnumerable<Card> Cards => _cols.SelectMany(c => c.col.Controls.OfType<Card>());

        public UiStack AddColumn(int start = 0, int span = 1)
        {
            var col = new UiStack { Gap = ColGap };
            _cols.Add((col, start, span));
            Controls.Add(col);
            return col;
        }

        public float LogicalHeight(float lw)
        {
            float colW = (lw - 2 * ColGap) / 3f;
            return _cols.Count == 0 ? 0 : _cols.Max(c => ((UiStack)c.col).LogicalHeight(colW * c.span + ColGap * (c.span - 1)));
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            float k = K, lw = Width / k, colW = (lw - 2 * ColGap) / 3f;
            foreach (var (col, start, span) in _cols)
            {
                float w = colW * span + ColGap * (span - 1), x = start * (colW + ColGap);
                col.SetBounds((int)(x * k), 0, (int)Math.Ceiling(w * k), (int)Math.Ceiling(((UiStack)col).LogicalHeight(w) * k));
            }
        }

        protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); PerformLayout(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            long pt = Perf.On ? Perf.Stamp() : 0;
            e.Graphics.FillRectangle(Theme.Brush(Theme.Window), ClientRectangle);
            if (Perf.On) Perf.Paint(typeof(Page), pt);
        }
    }

    // Scroll-Container mit duenner dunkler Scrollleiste (Thumb #25304A).
    internal sealed class ScrollHost : Control, IBackdrop, IAnimated
    {
        private Control _content;
        private int _offset;      // Geraetepixel (aktuell sichtbar)
        private int _target;      // Zielposition der Scroll-Animation
        private readonly Tween _pos = new(0f);   // animierte Position -> _offset
        private readonly Tween _hov = new(0f);   // Thumb-Hover 0..1
        private bool _drag;
        private int _dragY, _dragOffset;
        private bool _hoverBar;
        public Color Backdrop => Theme.Window;
        public float K => Math.Max(0.5f, DeviceDpi / 96f);

        // Scroll-Animation laeuft oder Leiste wird gezogen (Hover-Updates der Karten warten dann).
        public bool Scrolling => _pos.Running || _drag;

        public ScrollHost()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Opaque, true);
        }

        public Control Content
        {
            get => _content;
            set
            {
                if (_content != null) Controls.Remove(_content);
                _content = value;
                _offset = _target = 0;
                _pos.Set(0f);
                if (value != null) Controls.Add(value);
                DoLayout();
            }
        }

        // Aktueller Scroll-Offset (Geraetepixel)
        public int ScrollOffset => _offset;

        // Groesse, die eine Seite im Host haette (fuer Seiten, die gerade nicht eingehaengt sind)
        public Size PageSize(Page p)
        {
            int w = Math.Max(1, Width - Gutter);
            float k = K;
            return new Size(w, (int)Math.Ceiling(p.LogicalHeight(w / k) * k));
        }

        private int Gutter => (int)(14 * K);
        private int Extra => (int)(28 * K); // Abstand unter dem Inhalt
        private int ContentHeight => _content == null ? 0 : _content.Height + Extra;
        private int MaxOffset => Math.Max(0, ContentHeight - Height);

        public void DoLayout()
        {
            if (_content == null) return;
            int w = Math.Max(1, Width - Gutter - (int)(28 * K) * 0);
            float k = K;
            float lh = _content is Page p ? p.LogicalHeight(w / k) : _content.Height / k;
            int max = Math.Max(0, (int)(lh * k) + Extra - Height);
            _offset = Math.Clamp(_offset, 0, max);
            _target = Math.Clamp(_target, 0, max);
            if (_pos.Running) _pos.Go(_target, Motion.Scroll, Ease.Smooth);
            else { _target = _offset; _pos.Set(_offset); }
            _content.SetBounds(0, -_offset, w, (int)Math.Ceiling(lh * k));
            Invalidate();
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); DoLayout(); }
        protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); DoLayout(); }

        // Nur die Leiste neu zeichnen: der Inhalt verschiebt sich als Fenster, freigelegte Streifen meldet Windows selbst.
        private void InvalidateBar() => Invalidate(new Rectangle(Math.Max(0, Width - Gutter), 0, Gutter, Height));

        private void SetOffset(int o)
        {
            _offset = o;
            long pt = Perf.On ? Perf.Stamp() : 0;
            if (_content != null) _content.Top = -o;
            if (Perf.On) Perf.Add("scroll:move", pt);
            if (_content == null || _content.Bottom < Height) Invalidate(); else InvalidateBar();
        }

        // Absolute Zielposition (Geraetepixel); animate=false springt sofort.
        public void ScrollTo(int y, bool animate)
        {
            y = Math.Clamp(y, 0, MaxOffset);
            _target = y;
            if (!animate) _pos.Set(y);
            else _pos.Go(y, Motion.Scroll, Ease.Smooth);
            if (_pos.Running) Animator.Register(this);
            else SetOffset(y);
        }

        // Relativ zum Ziel (nicht zur aktuellen Position), damit Mausrad-Ticks sich aufsummieren.
        public void ScrollBy(int delta, bool animate = true) => ScrollTo(_target + delta, animate);

        public void EnsureVisible(Control c, bool animate = true)
        {
            if (_content == null) return;
            Rectangle r = RectangleToClient(c.RectangleToScreen(c.ClientRectangle));
            r.Offset(0, _offset - _target); // Lage relativ zum Scroll-Ziel
            if (r.Top < 0) ScrollBy(r.Top - (int)(16 * K), animate);
            else if (r.Bottom > Height) ScrollBy(r.Bottom - Height + (int)(16 * K), animate);
        }

        bool IAnimated.StepAnimation()
        {
            if (IsDisposed) return false;
            bool moving = _pos.Running;
            _pos.Step();
            _hov.Step();
            if (moving && !_drag)
            {
                int o = (int)Math.Round(_pos.Value);
                if (o != _offset) SetOffset(o); // gleiche Pixelposition: nichts verschieben
            }
            InvalidateBar();
            return _pos.Running || _hov.Running;
        }

        private void UpdateBar()
        {
            _hov.Go(_hoverBar || _drag ? 1f : 0f, Motion.Hover, Ease.Smooth);
            if (_hov.Running) Animator.Register(this);
            InvalidateBar();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            ScrollBy((int)(-e.Delta / 120f * 60 * K));
        }

        private Rectangle Thumb()
        {
            if (MaxOffset <= 0 || ContentHeight <= 0) return Rectangle.Empty;
            int trackH = Height;
            int th = Math.Max((int)(40 * K), (int)((float)Height / ContentHeight * trackH));
            int ty = (int)((float)_offset / MaxOffset * (trackH - th));
            int w = (int)(6 * K);
            return new Rectangle(Width - w - (int)(2 * K), ty, w, th);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            long pt = Perf.On ? Perf.Stamp() : 0;
            Graphics g = e.Graphics;
            g.Clear(Theme.Window);
            Rectangle t = Thumb();
            if (!t.IsEmpty)
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using var p = Theme.Round(t, t.Width / 2f);
                g.FillPath(Theme.Brush(Theme.Lerp(Theme.ScrollThumb, Theme.Lerp(Theme.ScrollThumb, Theme.TextFaint, 0.6f), _hov.Value)), p);
            }
            if (Perf.On) Perf.Paint(typeof(ScrollHost), pt);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Rectangle t = Thumb();
            if (!t.IsEmpty && e.X >= Width - Gutter)
            {
                if (t.Contains(e.Location))
                {
                    _pos.Set(_offset); // laufende Animation abbrechen, Drag ist 1:1
                    _target = _offset;
                    _drag = true; _dragY = e.Y; _dragOffset = _offset; Capture = true;
                    UpdateBar();
                }
                else ScrollBy(e.Y < t.Top ? -Height : Height);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool hover = e.X >= Width - Gutter;
            if (hover != _hoverBar) { _hoverBar = hover; UpdateBar(); }
            if (_drag)
            {
                Rectangle t = Thumb();
                int travel = Math.Max(1, Height - t.Height);
                int o = Math.Clamp(_dragOffset + (int)((float)(e.Y - _dragY) / travel * MaxOffset), 0, MaxOffset);
                _target = o;
                _pos.Set(o);
                SetOffset(o);
            }
        }

        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _drag = false; Capture = false; UpdateBar(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (_hoverBar) { _hoverBar = false; UpdateBar(); } }
    }
}
