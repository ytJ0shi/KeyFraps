using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace KeyFraps.Ui
{
    // Bildwiederholrate des Monitors (fuer Frame-Takt und Perf-Log).
    internal static class Display
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
            public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
            public int dmFields;
            public int dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
            public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
            public short dmLogPixels;
            public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
            public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool EnumDisplaySettings(string deviceName, int modeNum, ref DEVMODE dm);

        private static int _hz;
        private static long _hzAt;

        // Aktuelle Rate des Monitors, auf dem das Control liegt (sonst Hauptmonitor); 60 als Rueckfall. Kurz zwischengespeichert.
        public static int RefreshHz(Control c = null)
        {
            long now = Stopwatch.GetTimestamp();
            if (_hz > 0 && (now - _hzAt) < Stopwatch.Frequency * 5) return _hz;
            int hz = 60;
            try
            {
                string dev = null;
                try { dev = (c != null && c.IsHandleCreated ? Screen.FromControl(c) : Screen.PrimaryScreen)?.DeviceName; } catch { }
                var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
                if (EnumDisplaySettings(dev, -1, ref dm) && dm.dmDisplayFrequency is >= 24 and <= 500) hz = dm.dmDisplayFrequency;
            }
            catch
            {
            }
            _hz = hz;
            _hzAt = now;
            return hz;
        }

        public static int FrameMs(Control c = null) => Math.Max(1, (int)Math.Round(1000.0 / RefreshHz(c)));
    }
}
