using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;
using KeyFraps.Ui;
using Microsoft.Win32;

namespace KeyFraps
{
    // Admin-/Debug-Modus: protokolliert 2-5 Minuten lang alles lokal (Eingaben, Fenster, Konfiguration, FPS).
    // Nur auf freigegebenen Rechnern nutzbar (Hash-Allowlist, siehe docs/admin-mode.md). Nichts wird hochgeladen.
    internal static class AdminMode
    {
        // Allowlist der freigegebenen Maschinen-Hashes (SHA-256, hex, kleingeschrieben).
        // Neuen Rechner aufnehmen: dort "KeyFraps.exe --machine-hash" ausfuehren, den Hash hier eintragen, neu bauen.
        // Die rohe Maschinen-ID wird nie gespeichert oder protokolliert.
        private static readonly string[] AuthorizedHashes =
        {
            "80043ebb023d8d1b823cc936bf9847d910a5093b9c34413846c605e3c8d631b1",
        };

        // Konstanter Pfeffer: der Hash laesst sich ohne Kenntnis dieses Werts nicht nachrechnen.
        private const string Pepper = "KeyFraps.AdminMode.v1|7c1e0b9a4d3f4e58";

        private static bool? _authorized;
        private static string _hash;
        private static AdminLogger _logger;
        private static Timer _timer;
        private static Stopwatch _sw;
        private static TimeSpan _duration;
        private static readonly object Gate = new();

        // Vom Aufrufer gesetzt: liefert ein Objekt (z.B. globale Einstellungen + aktives Profil) fuer den Konfig-Schnappschuss beim Start.
        public static Func<object> ConfigProvider { get; set; }

        // Vom Aufrufer (TrayContext) gesetzt: true, wenn gerade ein zugeordnetes Spiel laeuft (Start wird dann verweigert).
        public static Func<bool> GameRunningProbe { get; set; }

        public static event Action StateChanged;

        public static bool IsRunning => _logger != null;

        public static TimeSpan RemainingTime
        {
            get
            {
                if (_logger == null || _sw == null) return TimeSpan.Zero;
                TimeSpan r = _duration - _sw.Elapsed;
                return r > TimeSpan.Zero ? r : TimeSpan.Zero;
            }
        }

        // true, wenn dieser Rechner in AuthorizedHashes steht (einmal berechnet, gecacht).
        public static bool IsAuthorized
        {
            get
            {
                _authorized ??= CheckAuthorized();
                return _authorized.Value;
            }
        }

        // ---------------- Maschinen-Hash ----------------

        public static string ComputeMachineHash()
        {
            if (_hash != null) return _hash;
            string guid = "", cpu = "";
            try
            {
                using RegistryKey b = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using RegistryKey k = b.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
                guid = k?.GetValue("MachineGuid") as string ?? "";
            }
            catch { }
            try
            {
                using RegistryKey b = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using RegistryKey k = b.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
                cpu = k?.GetValue("ProcessorNameString") as string ?? "";
            }
            catch { }
            uint vol = 0;
            try
            {
                string root = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
                GetVolumeInformation(root, null, 0, out vol, out _, out _, null, 0);
            }
            catch { }

            byte[] data = Encoding.UTF8.GetBytes(Pepper + "|" + guid + "|" + cpu.Trim() + "|" + vol.ToString("x8"));
            _hash = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
            return _hash;
        }

        private static bool CheckAuthorized()
        {
            try
            {
                byte[] mine = Encoding.ASCII.GetBytes(ComputeMachineHash());
                bool ok = false;
                foreach (string h in AuthorizedHashes) // alle durchlaufen, kein vorzeitiger Abbruch
                {
                    if (string.IsNullOrWhiteSpace(h)) continue;
                    byte[] other = Encoding.ASCII.GetBytes(h.Trim().ToLowerInvariant());
                    if (other.Length == mine.Length && CryptographicOperations.FixedTimeEquals(mine, other)) ok = true;
                }
                return ok;
            }
            catch
            {
                return false;
            }
        }

        // Verarbeitet "--machine-hash" (Aufruf aus Program.Main, vor Einzelinstanz-Pruefung). true = Flag war da, Prozess soll enden.
        public static bool HandleCommandLine(string[] args)
        {
            bool found = false;
            foreach (string a in args)
                if (string.Equals(a, "--machine-hash", StringComparison.OrdinalIgnoreCase)) found = true;
            if (!found) return false;

            string hash = ComputeMachineHash();
            try
            {
                // WinExe hat keine Konsole: an die des Elternprozesses (cmd/PowerShell) anhaengen.
                if (AttachConsole(-1))
                {
                    Console.WriteLine();
                    Console.WriteLine("Maschinen-Hash: " + hash);
                }
            }
            catch { }
            try { Clipboard.SetText(hash); } catch { } // Main ist STA
            try
            {
                MessageBox.Show("Maschinen-Hash (in Zwischenablage kopiert):\n\n" + hash, "KeyFraps",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch { }
            return true;
        }

        // ---------------- Sitzung ----------------

        // Startet eine Sitzung (nach Bestaetigung). gameRunning: z.B. () => watcher.CurrentExe != null. Rueckgabe: true, wenn gestartet.
        public static bool Start(Form owner, int minutes, Func<bool> gameRunning = null)
        {
            if (!IsAuthorized || IsRunning) return false;
            minutes = Math.Clamp(minutes, 2, 5);

            if (!DarkDialog.Confirm(owner, "Admin-Modus starten?",
                "Stelle sicher, dass kein Spiel läuft. Der Admin-Modus protokolliert für " + minutes +
                " Minuten alle Eingaben (inkl. Tastatureingaben), Fensterpositionen, Konfiguration und FPS lokal auf diesem PC.",
                "Starten", false))
                return false;

            if (gameRunning != null && SafeCall(gameRunning))
            {
                DarkDialog.Info(owner, "Spiel erkannt",
                    "Es läuft ein zugeordnetes Spiel. Der Admin-Modus startet nicht, solange ein Spiel läuft.");
                return false;
            }

            AdminLogger logger = null;
            try
            {
                string dir = Path.Combine(AppInfo.DataDir, "admin-logs", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                logger = new AdminLogger(dir);
                WriteSystemInfo(dir, owner);
                lock (Gate)
                {
                    _logger = logger;
                    _duration = TimeSpan.FromMinutes(minutes);
                    _sw = Stopwatch.StartNew();
                }
                logger.Log("admin", "Sitzung gestartet, Dauer " + minutes + " min");
                try
                {
                    object cfg = ConfigProvider?.Invoke();
                    if (cfg != null) logger.Config(cfg, "start");
                }
                catch { }

                _timer = new Timer { Interval = 1000 };
                _timer.Tick += (s, e) => { if (RemainingTime <= TimeSpan.Zero) Stop(); else StateChanged?.Invoke(); };
                _timer.Start();
                StateChanged?.Invoke();
                return true;
            }
            catch
            {
                // Halb gestartete Sitzung vollstaendig abbauen (Schreib-Thread und Datei des Loggers, Timer).
                _timer?.Dispose();
                _timer = null;
                lock (Gate)
                {
                    _logger = null;
                    _sw = null;
                }
                try { logger?.Stop(); } catch { }
                DarkDialog.Info(owner, "Admin-Modus", "Der Protokollordner konnte nicht angelegt werden.");
                return false;
            }
        }

        public static void Stop()
        {
            AdminLogger lg;
            lock (Gate)
            {
                lg = _logger;
                if (lg == null) return;
                _logger = null; // ab hier sind alle Log-Aufrufe No-ops
            }
            try { _timer?.Stop(); _timer?.Dispose(); } catch { }
            _timer = null;
            try
            {
                lg.Log("admin", "Sitzung beendet");
                lg.Stop();
                var sb = new StringBuilder();
                sb.AppendLine("KeyFraps Admin-Log Zusammenfassung");
                sb.AppendLine("Dauer (ms): " + lg.ElapsedMs.ToString("F0"));
                sb.AppendLine("Geschrieben (Bytes): " + lg.Bytes);
                sb.AppendLine("Verworfen (Groessenlimit): " + lg.Dropped);
                sb.AppendLine("Ereignisse je Kategorie:");
                foreach (var kv in lg.Counts) sb.AppendLine("  " + kv.Key + ": " + kv.Value);
                File.WriteAllText(Path.Combine(lg.Directory, "summary.txt"), sb.ToString(), new UTF8Encoding(false));
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + lg.Directory + "\"") { UseShellExecute = true });
            }
            catch { }
            StateChanged?.Invoke();
        }

        // ---------------- Log-API (billig, wenn nicht aktiv) ----------------

        public static void Log(string category, string message) => _logger?.Log(category, message);

        // kind: key/mouse/controller/tablet; detail: z.B. "down VK=0x41"
        public static void LogInput(string kind, string detail) => _logger?.Log("input." + kind, detail);

        public static void LogWindow(string name, Rectangle bounds, int dpi, string evt)
        {
            AdminLogger l = _logger;
            if (l == null) return;
            l.Log("window", name + " " + evt + " x=" + bounds.X + " y=" + bounds.Y + " w=" + bounds.Width + " h=" + bounds.Height + " dpi=" + dpi);
        }

        // Pro Quelle wird je Sekunde eine Statistikzeile geschrieben (kein Eintrag pro Frame).
        public static void LogFrame(string source, double frameMs) => _logger?.Frame(source, frameMs);

        public static void LogConfig(object snapshot, string reason) => _logger?.Config(snapshot, reason);

        // ---------------- Hilfen ----------------

        private static bool SafeCall(Func<bool> f)
        {
            try { return f(); } catch { return false; }
        }

        private static void WriteSystemInfo(string dir, Form owner)
        {
            var sb = new StringBuilder();
            sb.AppendLine("KeyFraps " + AppInfo.Version);
            sb.AppendLine("OS: " + RuntimeInformation.OSDescription + " (" + RuntimeInformation.OSArchitecture + ")");
            sb.AppendLine(".NET: " + RuntimeInformation.FrameworkDescription);
            sb.AppendLine("Prozessor-Anzahl: " + Environment.ProcessorCount);
            sb.AppendLine("Zeit: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss zzz"));
            if (owner != null) sb.AppendLine("Fenster-DPI (Besitzer): " + owner.DeviceDpi);
            sb.AppendLine("Bildschirme:");
            foreach (Screen s in Screen.AllScreens)
            {
                string dpi = "?";
                try
                {
                    var pt = new POINT { X = s.Bounds.Left + 1, Y = s.Bounds.Top + 1 };
                    IntPtr mon = MonitorFromPoint(pt, 2);
                    if (GetDpiForMonitor(mon, 0, out uint dx, out uint dy) == 0) dpi = dx + "x" + dy;
                }
                catch { }
                sb.AppendLine("  " + s.DeviceName + (s.Primary ? " (primaer)" : "") + " Bounds=" + s.Bounds + " Arbeitsbereich=" + s.WorkingArea + " DPI=" + dpi);
            }
            File.WriteAllText(Path.Combine(dir, "system.txt"), sb.ToString(), new UTF8Encoding(false));
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetVolumeInformation(string root, StringBuilder volName, uint volNameLen, out uint serial,
            out uint maxComp, out uint flags, StringBuilder fsName, uint fsNameLen);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AttachConsole(int pid);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr mon, int type, out uint x, out uint y);
    }
}
