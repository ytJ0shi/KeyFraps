using System;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace KeyFraps
{
    // Streak-Modus: stellt das gerenderte Overlay als eigene Ebene ueber Shared Memory bereit und nimmt das Fenster
    // aus der Bildschirmaufnahme, solange Streak diese Ebene aufzeichnet. Es werden nur Pixel uebergeben, keine
    // Tasten, Codes oder Eingabe-Ereignisse; nichts wird protokolliert.
    //
    // Layout v1 (Little Endian), Gegenstueck im Streak-Repo (docs/keyfraps-layer.md):
    //   Header: 0 Magic, 4 Version, 8 Slot-Anzahl, 12 Slot-Groesse, 16 Herzschlag KeyFraps, 24 Frame-Nummer n,
    //           32 excluded, 36 visible, 40 Herzschlag Streak
    //   Slot-Header i bei 128 + 64*i: 0 Seqlock (2n-1 schreibend, 2n fertig), 8 x, 12 y, 16 Breite, 20 Hoehe
    //   Pixel Slot i bei 4096 + i*SlotCapacity: BGRA premultiplied, top-down
    //
    // Publish/Sync/Release nur vom Overlay-Thread aufrufen (Fenster-Besitzer, einziger Frame-Schreiber).
    internal sealed unsafe class StreakLayer : IDisposable
    {
        private const string MapName = @"Local\KeyFraps.StreakLayer.v1";
        private const uint Magic = 0x4C53464B; // "KFSL"
        private const uint Version = 1;
        private const int SlotCount = 3;
        private const int SlotCapacity = 8_294_400;
        private const int HeaderBytes = 4096;
        private const long TotalBytes = HeaderBytes + (long)SlotCount * SlotCapacity;
        private const long ConsumerTimeoutMs = 3000;
        private const int HeartbeatMs = 250;

        private const uint WDA_NONE = 0x0;
        private const uint WDA_EXCLUDEFROMCAPTURE = 0x11;

        [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);
        [DllImport("user32.dll")] private static extern bool GetWindowDisplayAffinity(IntPtr hWnd, out uint pdwAffinity);

        private readonly object _lock = new(); // Timer-Thread vs. Dispose
        private MemoryMappedFile _map;
        private MemoryMappedViewAccessor _view;
        private byte* _base;
        private Timer _timer;
        private Action _onTick;
        private int _ticks;

        private ulong _frame;      // zuletzt geschriebene Frame-Nummer
        private bool _frameFits;   // aktuelles Bild liegt vollstaendig in einem Slot
        private IntPtr _excludedWindow; // Fenster mit gesetzter Affinity (Zero = keins)

        private StreakLayer() { }

        // null, wenn das Mapping nicht angelegt werden kann. onTick kommt ca. 2x pro Sekunde von einem Pool-Thread.
        public static StreakLayer TryCreate(Action onTick)
        {
            var layer = new StreakLayer();
            try
            {
                layer.Open();
                layer._onTick = onTick;
                layer._timer = new Timer(layer.OnTimer, null, HeartbeatMs, HeartbeatMs);
                return layer;
            }
            catch
            {
                layer.Dispose();
                return null;
            }
        }

        private void Open()
        {
            _map = MemoryMappedFile.CreateOrOpen(MapName, TotalBytes);
            _view = _map.CreateViewAccessor(0, TotalBytes);
            byte* p = null;
            _view.SafeMemoryMappedViewHandle.AcquirePointer(ref p);
            _base = p + _view.PointerOffset;

            // Mapping kann noch existieren (Streak haelt es offen): Frame-Nummern muessen weiter steigen.
            if (Volatile.Read(ref U32(0)) == Magic)
            {
                _frame = Volatile.Read(ref U64(24));
                for (int i = 0; i < SlotCount; i++)
                {
                    ulong seq = Volatile.Read(ref U64(SlotHeader(i)));
                    _frame = Math.Max(_frame, seq / 2 + (seq & 1));
                }
            }

            Volatile.Write(ref U32(0), 0);
            Interlocked.MemoryBarrier();
            U32(4) = Version;
            U32(8) = SlotCount;
            U32(12) = SlotCapacity;
            U32(32) = 0;
            U32(36) = 0;
            Volatile.Write(ref U64(24), _frame);
            Volatile.Write(ref U64(16), (ulong)Environment.TickCount64);
            Interlocked.MemoryBarrier();
            Volatile.Write(ref U32(0), Magic); // zuletzt
        }

        private ref uint U32(int offset) => ref *(uint*)(_base + offset);
        private ref ulong U64(int offset) => ref *(ulong*)(_base + offset);
        private static int SlotHeader(int i) => 128 + 64 * i;

        private void OnTimer(object state)
        {
            try
            {
                lock (_lock)
                {
                    if (_base == null) return;
                    Volatile.Write(ref U64(16), (ulong)Environment.TickCount64);
                }
                if ((++_ticks & 1) == 0) _onTick?.Invoke();
            }
            catch
            {
                // Timer-Thread darf die App nie mitreissen
            }
        }

        // Streak zeichnet die Ebene auf (Herzschlag juenger als 3 s).
        public bool ConsumerAlive
        {
            get
            {
                lock (_lock)
                {
                    if (_base == null) return false;
                    ulong beat = Volatile.Read(ref U64(40));
                    if (beat == 0) return false;
                    long age = unchecked(Environment.TickCount64 - (long)beat);
                    return age < ConsumerTimeoutMs && age > -ConsumerTimeoutMs;
                }
            }
        }

        // Kopiert das aktuelle Bild in den naechsten Slot. Zu grosse Bilder werden nicht veroeffentlicht.
        public void Publish(int x, int y, int width, int height, IntPtr bits)
        {
            lock (_lock)
            {
                if (_base == null) return;
                long bytes = (long)width * height * 4;
                _frameFits = bits != IntPtr.Zero && width > 0 && height > 0 && bytes <= SlotCapacity;
                if (!_frameFits) return;

                ulong n = _frame + 1;
                int slot = (int)(n % SlotCount);
                int head = SlotHeader(slot);

                Volatile.Write(ref U64(head), 2 * n - 1);
                Interlocked.MemoryBarrier(); // ungerade Sequenz sichtbar, bevor Daten ueberschrieben werden
                *(int*)(_base + head + 8) = x;
                *(int*)(_base + head + 12) = y;
                U32(head + 16) = (uint)width;
                U32(head + 20) = (uint)height;
                Buffer.MemoryCopy((void*)bits, _base + HeaderBytes + (long)slot * SlotCapacity, SlotCapacity, bytes);
                Interlocked.MemoryBarrier(); // Daten sichtbar, bevor die Sequenz gerade wird
                Volatile.Write(ref U64(head), 2 * n);
                Volatile.Write(ref U64(24), n);
                _frame = n;
            }
        }

        // Sichtbarkeit melden und das Fenster je nach Lage aus der Aufnahme nehmen oder wieder freigeben.
        public void Sync(IntPtr hWnd, bool visible, bool editMode)
        {
            bool exclude = !editMode && _frameFits && ConsumerAlive;
            SetFlag(36, visible);

            if (!exclude)
            {
                Release(hWnd);
                return;
            }

            // Bereits gesetzt: nur pruefen, ob es noch gilt.
            if (_excludedWindow == hWnd && IsExcluded(hWnd)) return;

            SetFlag(32, false);
            SetWindowDisplayAffinity(hWnd, WDA_EXCLUDEFROMCAPTURE);
            if (IsExcluded(hWnd))
            {
                _excludedWindow = hWnd;
                SetFlag(32, true);
            }
            else
            {
                SetWindowDisplayAffinity(hWnd, WDA_NONE);
                _excludedWindow = IntPtr.Zero;
            }
        }

        // Normale Aufnahme: erst excluded zuruecknehmen, dann die Affinity.
        public void Release(IntPtr hWnd)
        {
            SetFlag(32, false);
            if (_excludedWindow == IntPtr.Zero) return;
            if (hWnd != IntPtr.Zero) SetWindowDisplayAffinity(hWnd, WDA_NONE);
            _excludedWindow = IntPtr.Zero;
        }

        private static bool IsExcluded(IntPtr hWnd) =>
            GetWindowDisplayAffinity(hWnd, out uint a) && a == WDA_EXCLUDEFROMCAPTURE;

        private void SetFlag(int offset, bool value)
        {
            lock (_lock)
            {
                if (_base != null) Volatile.Write(ref U32(offset), value ? 1u : 0u);
            }
        }

        // Vorher Release() aufrufen.
        public void Dispose()
        {
            _timer?.Dispose();
            _timer = null;
            lock (_lock)
            {
                if (_base != null)
                {
                    Volatile.Write(ref U32(32), 0);
                    Volatile.Write(ref U32(36), 0);
                    Volatile.Write(ref U64(16), 0); // Streak sieht sofort: KeyFraps ist weg
                    _view.SafeMemoryMappedViewHandle.ReleasePointer();
                    _base = null;
                }
                _view?.Dispose();
                _view = null;
                _map?.Dispose();
                _map = null;
            }
        }
    }

    // Ist Streak auf diesem Rechner installiert? Ergebnis wird gecacht; Refresh() prueft neu.
    internal static class StreakDetection
    {
        private const string ExeName = "streak.exe";
        private static bool? _installed;

        public static bool IsInstalled => _installed ?? Refresh();

        public static bool Refresh()
        {
            bool found = Try(FromUninstallKey) || Try(FromDefaultDir) || Try(FromAutostart) || Try(IsRunning);
            _installed = found;
            return found;
        }

        private static bool Try(Func<bool> check)
        {
            try { return check(); }
            catch { return false; }
        }

        private static bool FromUninstallKey()
        {
            foreach (RegistryHive hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
            {
                foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                {
                    using RegistryKey root = RegistryKey.OpenBaseKey(hive, view);
                    using RegistryKey key = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\Streak");
                    string dir = (key?.GetValue("InstallLocation") as string)?.Trim().Trim('"');
                    if (!string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, ExeName))) return true;
                }
            }
            return false;
        }

        private static bool FromDefaultDir() => File.Exists(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Streak", ExeName));

        private static bool FromAutostart()
        {
            using RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            string cmd = (key?.GetValue("Streak") as string)?.Trim();
            if (string.IsNullOrEmpty(cmd)) return false;
            if (cmd[0] == '"')
            {
                int end = cmd.IndexOf('"', 1);
                cmd = end > 0 ? cmd.Substring(1, end - 1) : cmd.Substring(1);
            }
            else
            {
                int exe = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                if (exe >= 0) cmd = cmd.Substring(0, exe + 4);
            }
            return File.Exists(cmd);
        }

        // Nur ueber den Prozessnamen, es wird nichts am Prozess geoeffnet.
        private static bool IsRunning()
        {
            Process[] found = Process.GetProcessesByName("streak");
            foreach (Process p in found) p.Dispose();
            return found.Length > 0;
        }
    }
}
