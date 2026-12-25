using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace KeyFraps.Ui
{
    // Messwerkzeug fuer die Settings-Oberflaeche. Aktiv nur bei Umgebungsvariable KEYFRAPS_PERF=1 oder
    // wenn die Datei "perf.flag" im Datenordner (%AppData%\KeyFraps) liegt; sonst ist On eine JIT-konstante false
    // und alle Aufrufe fallen weg. Alle 2 s wird ein Block in %AppData%\KeyFraps\perf.log angehaengt.
    internal static class Perf
    {
        public static readonly bool On = Detect();

        private const int Cap = 8192;       // Stichproben pro Schluessel und Fenster (fuer p95)
        private const int WindowMs = 2000;
        private static readonly double MsPerTick = 1000.0 / Stopwatch.Frequency;
        private static readonly object Gate = new();
        private static readonly Dictionary<string, Stat> Stats = new();
        private static readonly Dictionary<Type, string> PaintKeys = new();
        private static SynchronizationContext _ui;
        private static System.Threading.Timer _probe;
        private static int _probePending;
        private static Control _form;
        private static long _windowStart;
        private static bool _started;

        private sealed class Stat
        {
            public int N, Cnt;
            public double Sum, Max;
            public float[] S = new float[64];

            public void Add(double ms)
            {
                N++;
                Sum += ms;
                if (ms > Max) Max = ms;
                if (Cnt >= Cap) return;
                if (Cnt == S.Length) Array.Resize(ref S, Math.Min(Cap, S.Length * 2));
                S[Cnt++] = (float)ms;
            }

            public double P95()
            {
                if (Cnt == 0) return 0;
                Array.Sort(S, 0, Cnt);
                return S[Math.Min(Cnt - 1, (int)Math.Ceiling(Cnt * 0.95) - 1)];
            }

            public void Reset() { N = Cnt = 0; Sum = Max = 0; }
        }

        private static bool Detect()
        {
            try
            {
                if (Environment.GetEnvironmentVariable("KEYFRAPS_PERF") == "1") return true;
                return File.Exists(Path.Combine(AppInfo.DataDir, "perf.flag"));
            }
            catch
            {
                return false;
            }
        }

        private static string LogPath => Path.Combine(AppInfo.DataDir, "perf.log");

        public static long Stamp() => Stopwatch.GetTimestamp();

        public static double MsSince(long stamp) => (Stopwatch.GetTimestamp() - stamp) * MsPerTick;

        // Dauer seit "start" unter dem Schluessel verbuchen.
        public static void Add(string key, long start) => AddMs(key, MsSince(start));

        public static void AddMs(string key, double ms)
        {
            if (!On) return;
            lock (Gate)
            {
                if (!Stats.TryGetValue(key, out Stat s)) Stats[key] = s = new Stat();
                s.Add(ms);
            }
        }

        // Zeichenzeit je Control-Typ
        public static void Paint(Type t, long start)
        {
            if (!On) return;
            string key;
            lock (Gate)
            {
                if (!PaintKeys.TryGetValue(t, out key)) PaintKeys[t] = key = "paint:" + t.Name;
            }
            Add(key, start);
        }

        // Einmal vom UI-Thread aus aufrufen (z.B. nach dem Erzeugen des Fensters): startet Probe und Log.
        public static void Start(Control form)
        {
            if (!On || _started) return;
            _started = true;
            _form = form;
            _ui = SynchronizationContext.Current;
            _windowStart = Stopwatch.GetTimestamp();
            try
            {
                Directory.CreateDirectory(AppInfo.DataDir);
                var fi = new FileInfo(LogPath);
                if (fi.Exists && fi.Length > 4_000_000) fi.Delete();
                File.AppendAllText(LogPath, $"{Environment.NewLine}==== KeyFraps {AppInfo.Version} perf start {DateTime.Now:yyyy-MM-dd HH:mm:ss} ===={Environment.NewLine}");
            }
            catch
            {
            }
            if (_ui == null) return;
            // UI-Latenz: alle 100 ms eine Nachricht auf den UI-Thread posten und messen, wann sie dort ankommt.
            _probe = new System.Threading.Timer(_ =>
            {
                if (Interlocked.Exchange(ref _probePending, 1) == 1) return; // vorige Probe steckt noch fest
                long t = Stopwatch.GetTimestamp();
                _ui.Post(__ =>
                {
                    Interlocked.Exchange(ref _probePending, 0);
                    AddMs("ui:latency", (Stopwatch.GetTimestamp() - t) * MsPerTick);
                    if ((Stopwatch.GetTimestamp() - _windowStart) * MsPerTick >= WindowMs) Flush();
                }, null);
            }, null, 100, 100);
        }

        private static void Flush()
        {
            string text;
            lock (Gate)
            {
                double win = (Stopwatch.GetTimestamp() - _windowStart) * MsPerTick / 1000.0;
                _windowStart = Stopwatch.GetTimestamp();
                var sb = new StringBuilder();
                int dpi = 0;
                try { dpi = _form is { IsDisposed: false } ? _form.DeviceDpi : 0; } catch { }
                int hz = Display.RefreshHz(_form);
                sb.Append('[').Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append("] window=").Append(win.ToString("0.00"))
                  .Append("s dpi=").Append(dpi).Append(" (").Append((dpi / 96.0).ToString("0.##")).Append("x) refresh=").Append(hz)
                  .Append("Hz target=").Append((1000.0 / hz).ToString("0.0")).Append("ms pacer=").Append(Animator.Mode).AppendLine();
                foreach (var kv in Stats.OrderBy(k => k.Key, StringComparer.Ordinal))
                {
                    Stat s = kv.Value;
                    if (s.N == 0) continue;
                    sb.Append("  ").Append(kv.Key.PadRight(24))
                      .Append(" n=").Append(s.N.ToString().PadLeft(5))
                      .Append(" avg=").Append((s.Sum / s.N).ToString("0.00").PadLeft(7))
                      .Append(" p95=").Append(s.P95().ToString("0.00").PadLeft(7))
                      .Append(" max=").Append(s.Max.ToString("0.00").PadLeft(7))
                      .Append(" ms/s=").Append((s.Sum / Math.Max(0.001, win)).ToString("0.0").PadLeft(6)).AppendLine();
                    s.Reset();
                }
                text = sb.ToString();
            }
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { File.AppendAllText(LogPath, text); } catch { }
            });
        }
    }
}
