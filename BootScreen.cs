using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using KeyFraps.Ui;

namespace KeyFraps
{
    // Start-Splash: kleines randloses Fenster im Look der Einstellungen (Theme-Farben, runde Ecken,
    // Ein-/Ausblenden ueber PopupAnim). Wird nur beim App-Start vor dem TrayContext gezeigt, nie beim
    // Oeffnen der Einstellungen. Eigene Application.Run-Schleife, die mit dem Schliessen des Splash endet.
    internal static class BootScreen
    {
        public static void Show()
        {
            try
            {
                using var f = new SplashForm();
                Application.Run(f);
            }
            catch
            {
                // Splash ist rein kosmetisch - schlaegt er fehl, startet die App trotzdem normal.
            }
        }

        private sealed class SplashForm : Form, IBackdrop
        {
            public Color Backdrop => Theme.Window;

            // Echte Start-Phasen sind zu schnell zum Lesen; der Splash zeigt sie gestaffelt an.
            private static readonly string[] Phases = { "Lade Profile...", "Initialisiere Eingabe...", "Starte Overlay..." };
            private const int PhaseMs = 450;

            private readonly float _k;
            private readonly Stopwatch _clock = Stopwatch.StartNew();
            private readonly System.Windows.Forms.Timer _timer = new() { Interval = 15 };
            private readonly Bitmap _logo;
            private readonly int _holdMs;
            private bool _closing;

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    cp.ClassStyle |= 0x20000; // CS_DROPSHADOW
                    cp.ExStyle |= 0x80;       // WS_EX_TOOLWINDOW: kein Taskbar-/Alt-Tab-Eintrag
                    return cp;
                }
            }

            protected override bool ShowWithoutActivation => true;

            public SplashForm()
            {
                _k = Math.Max(0.5f, DeviceDpi / 96f);
                _holdMs = Theme.ReducedMotion ? 600 : Phases.Length * PhaseMs;
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                TopMost = true;
                DoubleBuffered = true;
                Opacity = 0; // Layered-Stil von Anfang an, kein Aufblitzen vor dem Einblenden
                BackColor = Theme.Window;
                ClientSize = new Size((int)(380 * _k), (int)(250 * _k));

                // Mittig auf dem Bildschirm unter dem Mauszeiger
                Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
                StartPosition = FormStartPosition.Manual;
                Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Top + (wa.Height - Height) / 2);

                try
                {
                    using Icon ico = AppInfo.LoadIcon();
                    if (ico != null)
                    {
                        using var big = new Icon(ico, (int)(64 * _k), (int)(64 * _k));
                        _logo = big.ToBitmap();
                    }
                }
                catch { /* ohne Logo weiter */ }

                _timer.Tick += (s, e) => OnTick();
            }

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                int round = 2;
                Native.DwmSetWindowAttribute(Handle, 33, ref round, 4);
            }

            protected override void OnShown(EventArgs e)
            {
                base.OnShown(e);
                PopupAnim.FadeIn(this);
                _clock.Restart();
                _timer.Start();
            }

            private void OnTick()
            {
                try
                {
                    if (!_closing && _clock.ElapsedMilliseconds >= _holdMs)
                    {
                        _closing = true;
                        PopupAnim.FadeOut(this, () => { _timer.Stop(); Close(); });
                    }
                    Invalidate();
                }
                catch
                {
                    _timer.Stop();
                    Close();
                }
            }

            protected override void OnFormClosed(FormClosedEventArgs e)
            {
                _timer.Stop();
                _timer.Dispose();
                _logo?.Dispose();
                base.OnFormClosed(e);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                g.Clear(Theme.Window);

                // Logo/Texte in logischen Pixeln (96 dpi), wie in den Einstellungen
                g.ScaleTransform(_k, _k);
                float w = Width / _k, h = Height / _k;
                long t = _clock.ElapsedMilliseconds;

                if (_logo != null)
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(_logo, new RectangleF((w - 64) / 2, 32, 64, 64));
                }
                Theme.Text_(g, "KeyFraps", Theme.Ui(26f, FontStyle.Bold), Theme.Text, new RectangleF(0, 104, w, 34), Theme.Center);
                Theme.Text_(g, "Build " + AppInfo.Version, Theme.Mono(12f), Theme.AccentText, new RectangleF(0, 136, w, 18), Theme.Center);

                // Unbestimmter Fortschrittsbalken: ein Akzent-Abschnitt gleitet ueber die Schiene
                var track = new RectangleF((w - 240) / 2, 176, 240, 6);
                Theme.FillRound(g, track, 3f, Theme.Track);
                float cycle = (t % 1200) / 1200f;
                float seg = track.Width * 0.38f;
                float x = track.Left - seg + (track.Width + seg) * Ease.InOutCubic(cycle);
                if (RectangleF.Intersect(new RectangleF(x, track.Top, seg, track.Height), track).Width > 1)
                {
                    using var clip = Theme.Round(track, 3f);
                    GraphicsState st = g.Save();
                    g.SetClip(clip, CombineMode.Intersect);
                    Theme.FillRoundGradient(g, new RectangleF(x, track.Top, seg, track.Height), 3f, Theme.Accent1, Theme.Accent2);
                    g.Restore(st);
                }

                // Statuszeile mit sanftem Wechsel zwischen den Phasen
                int idx = Math.Min(Phases.Length - 1, (int)(t / PhaseMs));
                float fade = Math.Clamp((t - idx * PhaseMs) / 120f, 0f, 1f);
                Theme.Text_(g, Phases[idx], Theme.Ui(13f), Theme.WithAlpha(Theme.TextSecondary, (int)(255 * fade)), new RectangleF(0, 192, w, 20), Theme.Center);

                Theme.Text_(g, "Tastatur- und Maus-Overlay", Theme.Ui(11f), Theme.TextFaint, new RectangleF(0, h - 28, w, 16), Theme.Center);

                g.ResetTransform();
                using var pen = new Pen(Theme.Divider);
                g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            }
        }
    }
}
