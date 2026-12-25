using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace KeyFraps
{
    // Liest HID-Eingabe (PS4/PS5-Controller, Zeichentabletts) ausschliesslich passiv ueber Raw Input
    // (WM_INPUT im eigenen Fenster). Es wird kein Geraet geoeffnet und nichts ans Geraet gesendet
    // (kein Rumble, keine LED, keine Output-Reports).
    internal sealed class HidInput
    {
        #region Win32
        private const uint RIDEV_INPUTSINK = 0x00000100;
        private const uint RID_INPUT = 0x10000003;
        private const uint RIDI_PREPARSEDDATA = 0x20000005;
        private const uint RIDI_DEVICEINFO = 0x2000000b;
        private const uint RIDI_DEVICENAME = 0x20000007;
        private const uint RIM_TYPEHID = 2;
        private const int HIDP_STATUS_SUCCESS = 0x00110000;
        private const short HidP_Input = 0;

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTDEVICE { public ushort usUsagePage, usUsage; public uint dwFlags; public IntPtr hwndTarget; }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] devices, uint count, uint size);
        [DllImport("user32.dll")]
        private static extern uint GetRawInputDeviceInfo(IntPtr hDevice, uint command, IntPtr data, ref uint size);

        [StructLayout(LayoutKind.Sequential)]
        private struct HIDP_CAPS
        {
            public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
            public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices;
            public ushort NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices;
            public ushort NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
        }

        // Beide Caps-Strukturen sind 72 Bytes gross (x64); nur die benoetigten Felder werden abgebildet.
        [StructLayout(LayoutKind.Explicit, Size = 72)]
        private struct HIDP_VALUE_CAPS
        {
            [FieldOffset(0)] public ushort UsagePage;
            [FieldOffset(12)] public byte IsRange;
            [FieldOffset(18)] public ushort BitSize;
            [FieldOffset(40)] public int LogicalMin;
            [FieldOffset(44)] public int LogicalMax;
            [FieldOffset(48)] public int PhysicalMin;
            [FieldOffset(52)] public int PhysicalMax;
            [FieldOffset(56)] public ushort UsageMin;   // bei IsRange == 0: der Usage-Wert
            [FieldOffset(58)] public ushort UsageMax;
        }

        [DllImport("hid.dll")]
        private static extern int HidP_GetCaps(IntPtr preparsed, out HIDP_CAPS caps);
        [DllImport("hid.dll")]
        private static extern int HidP_GetValueCaps(short reportType, [Out] HIDP_VALUE_CAPS[] caps, ref ushort length, IntPtr preparsed);
        [DllImport("hid.dll")]
        private static extern int HidP_GetUsages(short reportType, ushort usagePage, ushort linkCollection,
            [Out] ushort[] usageList, ref uint usageLength, IntPtr preparsed, byte[] report, uint reportLength);
        [DllImport("hid.dll")]
        private static extern uint HidP_MaxUsageListLength(short reportType, ushort usagePage, IntPtr preparsed);
        [DllImport("hid.dll")]
        private static extern int HidP_GetUsageValue(short reportType, ushort usagePage, ushort linkCollection, ushort usage,
            out uint value, IntPtr preparsed, byte[] report, uint reportLength);
        [DllImport("hid.dll")]
        private static extern int HidP_GetScaledUsageValue(short reportType, ushort usagePage, ushort linkCollection, ushort usage,
            out int value, IntPtr preparsed, byte[] report, uint reportLength);
        #endregion

        private enum Kind { Ignore, Sony, Pen }

        private sealed class Device
        {
            public Kind Kind;
            public bool IsDualSense;
            public bool Bluetooth;
            public string Path = "";
            public byte[] LastReport;
            public string Name = "";
            public IntPtr Preparsed;
            public readonly Dictionary<(ushort page, ushort usage), HIDP_VALUE_CAPS> Values = new();
        }

        private readonly Dictionary<IntPtr, Device> _devices = new();

        public readonly ControllerState Controller = new() { Kind = ControllerKind.PlayStation, Source = "HID" };
        public readonly TabletState Tablet = new();

        public void Register(IntPtr hwnd)
        {
            var list = new[]
            {
                new RAWINPUTDEVICE { usUsagePage = 0x01, usUsage = 0x05, dwFlags = RIDEV_INPUTSINK, hwndTarget = hwnd }, // Gamepad
                new RAWINPUTDEVICE { usUsagePage = 0x01, usUsage = 0x04, dwFlags = RIDEV_INPUTSINK, hwndTarget = hwnd }, // Joystick
                new RAWINPUTDEVICE { usUsagePage = 0x0D, usUsage = 0x01, dwFlags = RIDEV_INPUTSINK, hwndTarget = hwnd }, // Digitizer
                new RAWINPUTDEVICE { usUsagePage = 0x0D, usUsage = 0x02, dwFlags = RIDEV_INPUTSINK, hwndTarget = hwnd }, // Pen
            };
            RegisterRawInputDevices(list, (uint)list.Length, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
        }

        private Device GetDevice(IntPtr hDevice)
        {
            if (_devices.TryGetValue(hDevice, out Device d))
            {
                return d;
            }

            d = new Device();
            _devices[hDevice] = d;
            try
            {
                uint size = 32;
                IntPtr info = Marshal.AllocHGlobal(32);
                try
                {
                    Marshal.WriteInt32(info, 0, 32); // cbSize
                    if (GetRawInputDeviceInfo(hDevice, RIDI_DEVICEINFO, info, ref size) == unchecked((uint)-1))
                    {
                        return d;
                    }
                    uint type = (uint)Marshal.ReadInt32(info, 4);
                    if (type != RIM_TYPEHID)
                    {
                        return d;
                    }
                    uint vid = (uint)Marshal.ReadInt32(info, 8);
                    uint pid = (uint)Marshal.ReadInt32(info, 12);
                    ushort usagePage = (ushort)Marshal.ReadInt16(info, 20);

                    if (vid == 0x054C && (pid == 0x05C4 || pid == 0x09CC || pid == 0x0CE6 || pid == 0x0DF2))
                    {
                        d.Kind = Kind.Sony;
                        d.IsDualSense = pid == 0x0CE6 || pid == 0x0DF2;
                        d.Name = d.IsDualSense ? "DualSense (PS5)" : "DualShock 4 (PS4)";
                        d.Bluetooth = IsBluetoothPath(hDevice, out d.Path);
                    }
                    else if (usagePage == 0x0D)
                    {
                        d.Kind = Kind.Pen;
                        d.Name = $"Tablet {vid:X4}:{pid:X4}";
                        LoadPenCaps(hDevice, d);
                        if (!d.Values.ContainsKey((0x01, 0x30)) || !d.Values.ContainsKey((0x01, 0x31)))
                        {
                            d.Kind = Kind.Ignore; // keine absoluten X/Y-Werte -> kein Stift
                        }
                    }
                    // Xbox-Controller (VID 045E) werden ueber XInput gelesen, alle anderen HID-Geraete ignoriert.
                }
                finally
                {
                    Marshal.FreeHGlobal(info);
                }
            }
            catch
            {
                d.Kind = Kind.Ignore;
            }
            return d;
        }

        // Bluetooth-HID-Pfade enthalten die HID-Service-UUID 00001124 (bzw. BTH...).
        private static bool IsBluetoothPath(IntPtr hDevice, out string pathOut)
        {
            pathOut = "";
            uint chars = 0;
            GetRawInputDeviceInfo(hDevice, RIDI_DEVICENAME, IntPtr.Zero, ref chars);
            if (chars == 0) return false;
            IntPtr buf = Marshal.AllocHGlobal((int)chars * 2 + 2);
            for (int i = 0; i < (int)chars * 2 + 2; i++) Marshal.WriteByte(buf, i, 0);
            try
            {
                if (GetRawInputDeviceInfo(hDevice, RIDI_DEVICENAME, buf, ref chars) == unchecked((uint)-1)) return false;
                string path = Marshal.PtrToStringAnsi(buf) ?? ""; // der A-Import liefert ANSI
                pathOut = path;
                string up = path.ToUpperInvariant();
                return up.Contains("00001124") || up.Contains("BTH");
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }

        private static void LoadPenCaps(IntPtr hDevice, Device d)
        {
            uint size = 0;
            GetRawInputDeviceInfo(hDevice, RIDI_PREPARSEDDATA, IntPtr.Zero, ref size);
            if (size == 0)
            {
                d.Kind = Kind.Ignore;
                return;
            }
            d.Preparsed = Marshal.AllocHGlobal((int)size);
            if (GetRawInputDeviceInfo(hDevice, RIDI_PREPARSEDDATA, d.Preparsed, ref size) == unchecked((uint)-1))
            {
                d.Kind = Kind.Ignore;
                return;
            }
            if (HidP_GetCaps(d.Preparsed, out HIDP_CAPS caps) != HIDP_STATUS_SUCCESS)
            {
                d.Kind = Kind.Ignore;
                return;
            }

            ushort n = caps.NumberInputValueCaps;
            if (n == 0)
            {
                return;
            }
            var vc = new HIDP_VALUE_CAPS[n];
            if (HidP_GetValueCaps(HidP_Input, vc, ref n, d.Preparsed) != HIDP_STATUS_SUCCESS)
            {
                return;
            }
            for (int i = 0; i < n; i++)
            {
                HIDP_VALUE_CAPS c = vc[i];
                ushort lo = c.UsageMin;
                ushort hi = c.IsRange != 0 ? c.UsageMax : c.UsageMin;
                for (int u = lo; u <= hi; u++) // int: ein ushort liefe bei hi = 0xFFFF endlos ueber
                {
                    d.Values[(c.UsagePage, (ushort)u)] = c;
                }
            }
        }

        // buffer = kompletter RAWINPUT-Puffer (Header + RAWHID).
        // Process laeuft auf dem Raw-Input-Thread, StartDebug auf dem UI-Thread -> gemeinsamer Lock fuer _devices/Debug-Zustand.
        private readonly object _sync = new();

        public void Process(IntPtr buffer, int headerSize, IntPtr hDevice)
        {
            lock (_sync)
            {
                ProcessCore(buffer, headerSize, hDevice);
            }
        }

        private void ProcessCore(IntPtr buffer, int headerSize, IntPtr hDevice)
        {
            Device d = GetDevice(hDevice);
            if (d.Kind == Kind.Ignore)
            {
                return;
            }

            int sizeHid = Marshal.ReadInt32(buffer, headerSize);
            int count = Marshal.ReadInt32(buffer, headerSize + 4);
            if (sizeHid <= 0 || count <= 0 || count > 64)
            {
                return;
            }

            for (int i = 0; i < count; i++)
            {
                var report = new byte[sizeHid];
                Marshal.Copy(buffer + headerSize + 8 + i * sizeHid, report, 0, sizeHid);
                if (d.Kind == Kind.Sony)
                {
                    LogReport(d, report);
                    ParseSony(d, report);
                }
                else
                {
                    ParsePen(d, report);
                }
            }
        }


        #region Diagnose (nur auf Knopfdruck, schreibt Roh-Bytes der Sony-Reports in eine Textdatei)
        private DateTime _debugUntil = DateTime.MinValue;
        private DateTime _debugStart;
        private int _debugLines;
        private string _debugFile;
        private readonly HashSet<string> _debugSeen = new();

        public string DebugFile => _debugFile;
        public bool DebugActive => DateTime.UtcNow < _debugUntil;

        public void StartDebug(int seconds)
        {
            lock (_sync)
            {
                _debugFile = System.IO.Path.Combine(AppInfo.DataDir, "hid-debug.txt");
                System.IO.Directory.CreateDirectory(AppInfo.DataDir);
                System.IO.File.WriteAllText(_debugFile, "KeyFraps HID-Diagnose " + DateTime.Now + "\r\n");
                _debugStart = DateTime.UtcNow;
                _debugUntil = _debugStart.AddSeconds(seconds);
                _debugLines = 0;
                _debugSeen.Clear();
                foreach (Device d in _devices.Values) d.LastReport = null;
            }
        }

        private void LogReport(Device d, byte[] r)
        {
            if (DateTime.UtcNow >= _debugUntil || _debugLines > 3000) return;

            string key = d.Name + "|" + r[0] + "|" + r.Length;
            if (_debugSeen.Add(key))
            {
                Append($"# {d.Name} bluetooth={d.Bluetooth} reportId=0x{r[0]:X2} length={r.Length}\r\n#   path={d.Path}\r\n#   first={Hex(r, 0, Math.Min(r.Length, 24))}\r\n");
            }

            // Nur die ersten 16 Bytes vergleichen (dahinter liegen Gyro/Beschleunigung mit Dauer-Rauschen).
            int n = Math.Min(r.Length, 16);
            if (d.LastReport != null && d.LastReport.Length == r.Length && d.LastReport[0] == r[0])
            {
                var sb = new System.Text.StringBuilder();
                for (int i = 1; i < n; i++)
                {
                    if ((i == 7 ? (r[i] & 0x03) != (d.LastReport[i] & 0x03) : r[i] != d.LastReport[i])) sb.Append($" [{i}]={d.LastReport[i]:X2}->{r[i]:X2}");
                }
                if (sb.Length > 0)
                {
                    Append($"t={(DateTime.UtcNow - _debugStart).TotalSeconds:0.00} id=0x{r[0]:X2}{sb}\r\n");
                }
            }
            d.LastReport = r;
        }

        private static string Hex(byte[] b, int off, int len) => BitConverter.ToString(b, off, len).Replace('-', ' ');

        private void Append(string text)
        {
            _debugLines++;
            try { System.IO.File.AppendAllText(_debugFile, text); } catch { }
        }
        #endregion

        #region PlayStation
        // Die Layouts der Sony-Reports sind fest dokumentiert; die Parser lesen nur Eingabe-Bytes.
        private void ParseSony(Device d, byte[] r)
        {
            int b0, id = r[0];
            int lx, ly, rx, ry, l2, r2, btn1, btn2;
            bool ps, touch;
            // DualSense: USB = Report 0x01 (volles Layout), Bluetooth voll = 0x31. Im Bluetooth-Standardmodus sendet er
            // Report 0x01 im DS4-Layout (L2/R2 hinter den Tasten-Bytes). Die Report-Laenge taugt nicht zur
            // Unterscheidung allein (Windows fuellt auf) -> Verbindungsart nutzen; USB-Report ist genau 64 Byte,
            // Bluetooth wird auf 78 aufgefuellt (an echtem Geraet verifiziert).
            bool ds5Layout = d.IsDualSense && (id == 0x31 || (id == 0x01 && !d.Bluetooth && r.Length == 64));
            if (ds5Layout)
            {
                int bas = id == 0x01 ? 1 : 2;
                if (r.Length < bas + 10) return;
                lx = r[bas]; ly = r[bas + 1]; rx = r[bas + 2]; ry = r[bas + 3]; l2 = r[bas + 4]; r2 = r[bas + 5];
                b0 = r[bas + 7]; btn1 = r[bas + 8]; btn2 = r[bas + 9];
                ps = (btn2 & 0x01) != 0; touch = (btn2 & 0x02) != 0;
            }
            else
            {
                int bas = id == 0x01 ? 1 : id == 0x11 ? 3 : -1; // USB/BT-Standard: 0x01, DS4 Bluetooth voll: 0x11
                if (bas < 0 || r.Length < bas + 9) return;
                lx = r[bas]; ly = r[bas + 1]; rx = r[bas + 2]; ry = r[bas + 3];
                b0 = r[bas + 4]; btn1 = r[bas + 5]; int b2 = r[bas + 6];
                l2 = r[bas + 7]; r2 = r[bas + 8];
                ps = (b2 & 0x01) != 0; touch = (b2 & 0x02) != 0;
            }

            ControllerState c = Controller;
            c.Connected = true;
            c.Kind = ControllerKind.PlayStation;
            c.Source = d.Name;
            c.LastReport = DateTime.UtcNow;

            c.LX = (lx - 127.5f) / 127.5f; c.LY = (ly - 127.5f) / 127.5f;
            c.RX = (rx - 127.5f) / 127.5f; c.RY = (ry - 127.5f) / 127.5f;
            c.LT = l2 / 255f; c.RT = r2 / 255f;

            int hat = b0 & 0x0F; // 0=N .. 7=NW, 8=neutral
            c.Up = hat == 0 || hat == 1 || hat == 7;
            c.Right = hat == 1 || hat == 2 || hat == 3;
            c.Down = hat == 3 || hat == 4 || hat == 5;
            c.Left = hat == 5 || hat == 6 || hat == 7;

            c.West = (b0 & 0x10) != 0;   // Quadrat
            c.South = (b0 & 0x20) != 0;  // Kreuz
            c.East = (b0 & 0x40) != 0;   // Kreis
            c.North = (b0 & 0x80) != 0;  // Dreieck
            c.L1 = (btn1 & 0x01) != 0; c.R1 = (btn1 & 0x02) != 0;
            c.Select = (btn1 & 0x10) != 0; c.Start = (btn1 & 0x20) != 0;
            c.L3 = (btn1 & 0x40) != 0; c.R3 = (btn1 & 0x80) != 0;
            c.Home = ps; c.Touchpad = touch;

            // Touchpad-Finger. Nur dort lesen, wo das Layout sicher ist:
            //  DualSense (hid-playstation: points[2] bei Struct-Offset 32): USB 0x01 -> 33, BT 0x31 -> 34.
            //  DS4 (num_touch_reports + touch_reports[3] a 9 Byte: Zeitstempel + 2 Punkte): USB 0x01 -> erster Punkt bei 35,
            //  BT 0x11 -> 37. Der DualSense im kurzen BT-Standardreport (0x01) hat keine Touch-Daten.
            int touchOff = -1;
            float resX = 1920f, resY = 1080f;
            if (ds5Layout)
            {
                touchOff = id == 0x01 ? 33 : 34;
            }
            else if ((id == 0x01 && !d.Bluetooth && !d.IsDualSense && r.Length >= 64) || (id == 0x11 && r.Length >= 40))
            {
                touchOff = id == 0x01 ? 35 : 37;
                resY = 943f;
            }
            for (int i = 0; i < 2; i++)
            {
                TouchPoint tp = c.Touch[i];
                int o = touchOff + i * 4;
                if (touchOff < 0 || o + 3 >= r.Length) { tp.Active = false; continue; }
                tp.Active = (r[o] & 0x80) == 0;
                tp.Id = r[o] & 0x7F;
                int x = r[o + 1] | ((r[o + 2] & 0x0F) << 8);
                int y = (r[o + 2] >> 4) | (r[o + 3] << 4);
                tp.X = Math.Clamp(x / (resX - 1f), 0f, 1f);
                tp.Y = Math.Clamp(y / (resY - 1f), 0f, 1f);
            }
        }
        #endregion

        #region Tablet
        private float? Value(Device d, ushort page, ushort usage, byte[] rep)
        {
            if (!d.Values.TryGetValue((page, usage), out HIDP_VALUE_CAPS c))
            {
                return null;
            }

            int min = c.LogicalMin;
            long max = c.LogicalMax;
            if (max < min && c.BitSize > 0 && c.BitSize < 32)
            {
                max = (1L << c.BitSize) - 1; // Deskriptor ohne Vorzeichen-Angabe
            }
            if (max <= min)
            {
                return null;
            }

            double raw;
            if (min < 0)
            {
                if (HidP_GetScaledUsageValue(HidP_Input, page, 0, usage, out int sv, d.Preparsed, rep, (uint)rep.Length) != HIDP_STATUS_SUCCESS) return null;
                raw = sv;
            }
            else
            {
                if (HidP_GetUsageValue(HidP_Input, page, 0, usage, out uint uv, d.Preparsed, rep, (uint)rep.Length) != HIDP_STATUS_SUCCESS) return null;
                raw = uv;
            }
            return (float)Math.Clamp((raw - min) / (max - min), 0.0, 1.0);
        }

        private void ParsePen(Device d, byte[] rep)
        {
            float? x = Value(d, 0x01, 0x30, rep);
            float? y = Value(d, 0x01, 0x31, rep);
            if (x == null || y == null)
            {
                return; // anderer Report-Typ (z.B. Feature-/Zusatzdaten)
            }

            TabletState t = Tablet;
            t.Present = true;
            t.Device = d.Name;
            t.LastPacket = DateTime.UtcNow;
            t.X = x.Value;
            t.Y = y.Value;

            HIDP_VALUE_CAPS cx = d.Values[(0x01, 0x30)];
            HIDP_VALUE_CAPS cy = d.Values[(0x01, 0x31)];
            double w = (double)cx.LogicalMax - cx.LogicalMin, h = (double)cy.LogicalMax - cy.LogicalMin;
            if (w > 0 && h > 0)
            {
                t.Aspect = (float)Math.Clamp(w / h, 0.4, 3.0);
            }

            t.Pressure = Value(d, 0x0D, 0x30, rep) ?? 0f;
            float? tx = Value(d, 0x0D, 0x3D, rep), ty = Value(d, 0x0D, 0x3E, rep);
            t.TiltX = tx.HasValue ? tx.Value * 2f - 1f : 0f;
            t.TiltY = ty.HasValue ? ty.Value * 2f - 1f : 0f;

            // Schalter (Tip, Barrel, Eraser, In Range) liegen auf Usage Page 0x0D.
            bool tip = false, barrel = false, barrel2 = false, eraser = false, inRange = false, haveRange = false;
            uint max = HidP_MaxUsageListLength(HidP_Input, 0x0D, d.Preparsed);
            if (max > 0)
            {
                var usages = new ushort[max];
                uint len = max;
                if (HidP_GetUsages(HidP_Input, 0x0D, 0, usages, ref len, d.Preparsed, rep, (uint)rep.Length) == HIDP_STATUS_SUCCESS)
                {
                    for (int i = 0; i < len; i++)
                    {
                        switch (usages[i])
                        {
                            case 0x42: tip = true; break;
                            case 0x44: barrel = true; break;
                            case 0x5A: barrel2 = true; break;
                            case 0x45: eraser = true; break;
                            case 0x32: inRange = true; break;
                        }
                    }
                    haveRange = true;
                }
            }
            t.Touching = tip || (t.Pressure > 0.02f && !haveRange);
            t.Barrel = barrel;
            t.Barrel2 = barrel2;
            t.Eraser = eraser;
            t.InRange = haveRange ? (inRange || tip) : true; // ohne In-Range-Bit: Paket == Stift da
        }
        #endregion

        public const int RimTypeHid = (int)RIM_TYPEHID;
    }
}
