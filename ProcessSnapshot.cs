using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace KeyFraps
{
    // Liest nur PID, Eltern-PID und Exe-Namen laufender Prozesse ueber einen Toolhelp-Snapshot.
    // Es wird KEIN Handle auf einen fremden Prozess geoeffnet (kein OpenProcess).
    internal static class ProcessSnapshot
    {
        private const uint TH32CS_SNAPPROCESS = 0x2;

        internal readonly record struct Entry(uint Pid, uint ParentPid, string ExeName);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PROCESSENTRY32
        {
            public uint dwSize;
            public uint cntUsage;
            public uint th32ProcessID;
            public UIntPtr th32DefaultHeapID;
            public uint th32ModuleID;
            public uint cntThreads;
            public uint th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);
        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr hObject);

        private const int ERROR_NO_MORE_FILES = 18;

        // Alle laufenden Prozesse (PID, Eltern-PID, Exe-Name) aus einem einzigen Snapshot.
        // Bei Fehler/unvollstaendiger Aufzaehlung: leere Liste (Anzeige-Zwecke, z.B. Prozessauswahl).
        public static List<Entry> Entries() => TryEntries() ?? new List<Entry>();

        // Wie Entries(), liefert aber null, wenn der Snapshot fehlschlaegt oder die Aufzaehlung vorzeitig abbricht
        // (dann darf der Aufrufer daraus NICHT schliessen, dass Prozesse beendet wurden).
        public static List<Entry> TryEntries()
        {
            var list = new List<Entry>();
            IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
            if (snap == IntPtr.Zero || snap == new IntPtr(-1))
            {
                return null;
            }
            try
            {
                var e = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
                bool ok = Process32FirstW(snap, ref e);
                if (!ok)
                {
                    return null;
                }
                for (; ok; ok = Process32NextW(snap, ref e))
                {
                    list.Add(new Entry(e.th32ProcessID, e.th32ParentProcessID, e.szExeFile));
                }
                if (Marshal.GetLastWin32Error() != ERROR_NO_MORE_FILES)
                {
                    return null; // vorzeitiger Abbruch: Liste unvollstaendig
                }
            }
            finally
            {
                CloseHandle(snap); // nur der eigene Snapshot-Handle
            }
            return list;
        }

        public static HashSet<string> RunningExeNames()
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Entry e in Entries())
            {
                names.Add(e.ExeName);
            }
            return names;
        }
    }
}
