using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace KeyFraps
{
    // Zentrale fuer Eingabegeraete: Controller (XInput + HID), Tablet (HID) und Eingabemodus inkl. Auto-Umschaltung.
    // Alles rein lesend; keine Ausgabe an Geraete.
    public sealed class InputHub
    {
        #region XInput (offizielle Windows-API, nur lesen)
        [StructLayout(LayoutKind.Sequential)]
        private struct XINPUT_GAMEPAD
        {
            public ushort wButtons;
            public byte bLeftTrigger, bRightTrigger;
            public short sThumbLX, sThumbLY, sThumbRX, sThumbRY;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct XINPUT_STATE { public uint dwPacketNumber; public XINPUT_GAMEPAD Gamepad; }

        [DllImport("xinput1_4.dll")]
        private static extern uint XInputGetState(uint userIndex, out XINPUT_STATE state);
        #endregion

        // Auto-Umschaltung mit Hysterese: Das neue Geraet muss DwellMs am Stueck aktiv sein (Luecken < BurstGapMs
        // gelten als "am Stueck"), das Geraet des aktuellen Modus muss >= IdleMs ruhen, und nach einem Wechsel
        // gilt eine Sperre von CooldownMs.
        private const int DwellMs = 1500;
        private const int BurstGapMs = 1500; // grosszuegig, damit auch langsame Einzel-Tipps (Menues) als Serie zaehlen
        private const int IdleMs = 1000;
        private const int CooldownMs = 2500;
        private const float AutoStickThreshold = 0.35f; // groesser als die Deadzone: Stick-Drift zaehlt nicht als Aktivitaet
        private const int ControllerTimeoutMs = 2500;
        private const int TabletTimeoutMs = 1000;

        private readonly HidInput _hid = new();
        private readonly ControllerState _xinput = new() { Kind = ControllerKind.Xbox, Source = "XInput" };
        private int _xinputSlot = -1;
        private DateTime _lastXInputPoll = DateTime.MinValue;
        private DateTime _lastXInputScan = DateTime.MinValue;
        private bool _xinputAvailable = true;

        private DateTime _lastKbm = DateTime.MinValue, _lastCtrl = DateTime.MinValue, _lastTablet = DateTime.MinValue;
        private InputMode _candidate;
        private DateTime _candidateSince = DateTime.MinValue;
        private DateTime _lastSwitch = DateTime.MinValue;
        private DateTime _kbmBurst = DateTime.MinValue, _ctrlBurst = DateTime.MinValue, _tabletBurst = DateTime.MinValue;
        private InputMode _settingsMode;
        private bool _settingsModeKnown;

        public InputMode Mode { get; private set; } = InputMode.KeyboardMouse;
        public event EventHandler ModeChanged;

        public TabletState Tablet => _hid.Tablet;

        // Aktive Controller-Quelle: die zuletzt aktive, sonst die verbundene.
        public ControllerState Controller =>
            _xinput.Connected && (!_hid.Controller.Connected || _xinput.LastReport >= _hid.Controller.LastReport) ? _xinput : _hid.Controller;

        public void Register(IntPtr hwnd) => _hid.Register(hwnd);

        public void StartHidDebug(int seconds) => _hid.StartDebug(seconds);
        public string HidDebugFile => _hid.DebugFile;

        // Vom WM_INPUT-Handler des Overlay-Fensters aufgerufen (nur fuer HID-Pakete).
        internal void ProcessHid(IntPtr buffer, int headerSize, IntPtr hDevice) => _hid.Process(buffer, headerSize, hDevice);

        // SetMode kommt vom UI-Thread (Tray/Settings/Hotkey) und vom Overlay-Thread (Update/Auto-Umschaltung).
        private readonly object _modeLock = new();
        private SynchronizationContext _uiContext; // UI-Thread: ModeChanged-Handler fassen Controls an (Tray-Menue, Settings)

        // Vom UI-Thread aufrufen: ModeChanged wird dann immer dorthin zurueckgeleitet.
        public void CaptureUiContext() => _uiContext = SynchronizationContext.Current;

        public void SetMode(InputMode mode)
        {
            lock (_modeLock)
            {
                _candidate = mode;
                _candidateSince = DateTime.MinValue;
                if (mode == Mode)
                {
                    return;
                }
                Mode = mode;
                _lastSwitch = DateTime.UtcNow;
            }

            EventHandler handler = ModeChanged;
            if (handler == null)
            {
                return;
            }
            SynchronizationContext ctx = _uiContext;
            if (ctx == null || SynchronizationContext.Current == ctx)
            {
                handler(this, EventArgs.Empty);
            }
            else
            {
                ctx.Post(_ => handler(this, EventArgs.Empty), null);
            }
        }

        public void CycleMode() => SetMode((InputMode)(((int)Mode + 1) % 3));

        // Aktivitaet vermerken; startet eine neue "Burst"-Serie, wenn die letzte Aktivitaet laenger als BurstGapMs her ist.
        private static void Touch(ref DateTime last, ref DateTime burst, DateTime now)
        {
            if ((now - last).TotalMilliseconds > BurstGapMs)
            {
                burst = now;
            }
            last = now;
        }

        public void NoteKeyboardMouseActivity() => Touch(ref _lastKbm, ref _kbmBurst, DateTime.UtcNow);

        // Strengere Aktivitaetserkennung nur fuer die Auto-Umschaltung (Drift/Rauschen ignorieren).
        private static bool ControllerActiveForAuto(ControllerState c) =>
            c.Connected && (c.South || c.East || c.West || c.North || c.L1 || c.R1 || c.L3 || c.R3
                || c.Up || c.Down || c.Left || c.Right || c.Start || c.Select || c.Home || c.Touchpad
                || c.LT > 0.3f || c.RT > 0.3f
                || Math.Abs(c.LX) > AutoStickThreshold || Math.Abs(c.LY) > AutoStickThreshold
                || Math.Abs(c.RX) > AutoStickThreshold || Math.Abs(c.RY) > AutoStickThreshold);

        // Pro Overlay-Tick: Quellen abfragen, Aktivitaet erfassen, ggf. Modus automatisch wechseln.
        public void Update(AppSettings s)
        {
            DateTime now = DateTime.UtcNow;

            // Gespeicherter Modus (Profilwechsel / Einstellungsfenster) hat Vorrang vor dem Laufzeitwert.
            if (!_settingsModeKnown || _settingsMode != s.InputMode)
            {
                _settingsMode = s.InputMode;
                _settingsModeKnown = true;
                SetMode(s.InputMode);
            }

            PollXInput(now);

            if (_hid.Controller.Connected && (now - _hid.Controller.LastReport).TotalMilliseconds > ControllerTimeoutMs)
            {
                _hid.Controller.Connected = false;
                _hid.Controller.ClearInputs();
            }
            TabletState t = _hid.Tablet;
            if (t.InRange && (now - t.LastPacket).TotalMilliseconds > TabletTimeoutMs)
            {
                t.InRange = false;
                t.Touching = false;
            }

            if (ControllerActiveForAuto(Controller)) Touch(ref _lastCtrl, ref _ctrlBurst, now);
            if (t.InRange) Touch(ref _lastTablet, ref _tabletBurst, now);

            if (s.AutoSwitchModes)
            {
                AutoSwitch(s, now);
            }
        }

        private void AutoSwitch(AppSettings s, DateTime now)
        {
            // Sperre nach jedem Wechsel (auch manuell), damit zwei Geraete nicht hin und her springen.
            if ((now - _lastSwitch).TotalMilliseconds < CooldownMs)
            {
                return;
            }

            // Das Geraet des aktuellen Modus muss wirklich ruhen, sonst bleibt der Modus (z.B. Emulation durch Steam Input).
            DateTime curLast = Mode switch
            {
                InputMode.Controller => _lastCtrl,
                InputMode.Tablet => _lastTablet,
                _ => _lastKbm,
            };
            if ((now - curLast).TotalMilliseconds < IdleMs)
            {
                return;
            }

            // Kandidat: anderes, aktivierte Geraet, das gerade (Luecke < BurstGapMs) seit >= DwellMs am Stueck aktiv ist.
            InputMode? best = null;
            DateTime bestTime = DateTime.MinValue;
            void Consider(bool enabled, InputMode mode, DateTime last, DateTime burst)
            {
                if (enabled && mode != Mode
                    && (now - last).TotalMilliseconds <= BurstGapMs
                    && (last - burst).TotalMilliseconds >= DwellMs
                    && last > bestTime)
                {
                    best = mode;
                    bestTime = last;
                }
            }
            Consider(s.AutoKeyboardMouse, InputMode.KeyboardMouse, _lastKbm, _kbmBurst);
            Consider(s.AutoController, InputMode.Controller, _lastCtrl, _ctrlBurst);
            Consider(s.AutoTablet, InputMode.Tablet, _lastTablet, _tabletBurst);

            if (best != null)
            {
                SetMode(best.Value);
                _settingsMode = Mode; // Auto-Wechsel gilt nur zur Laufzeit, nicht als gespeicherter Modus
            }
        }

        private void PollXInput(DateTime now)
        {
            if (!_xinputAvailable)
            {
                return;
            }

            try
            {
                if (_xinputSlot < 0)
                {
                    // Getrennte Slots abzufragen ist teuer -> nur selten suchen.
                    if ((now - _lastXInputScan).TotalMilliseconds < 1500)
                    {
                        return;
                    }
                    _lastXInputScan = now;
                    for (uint i = 0; i < 4; i++)
                    {
                        if (XInputGetState(i, out _) == 0)
                        {
                            _xinputSlot = (int)i;
                            break;
                        }
                    }
                    if (_xinputSlot < 0)
                    {
                        return;
                    }
                }

                if ((now - _lastXInputPoll).TotalMilliseconds < 8)
                {
                    return;
                }
                _lastXInputPoll = now;

                if (XInputGetState((uint)_xinputSlot, out XINPUT_STATE st) != 0)
                {
                    _xinputSlot = -1;
                    _xinput.Connected = false;
                    _xinput.ClearInputs();
                    return;
                }

                XINPUT_GAMEPAD g = st.Gamepad;
                ControllerState c = _xinput;
                c.Connected = true;
                c.LastReport = now;
                ushort b = g.wButtons;
                c.Up = (b & 0x0001) != 0; c.Down = (b & 0x0002) != 0; c.Left = (b & 0x0004) != 0; c.Right = (b & 0x0008) != 0;
                c.Start = (b & 0x0010) != 0; c.Select = (b & 0x0020) != 0;
                c.L3 = (b & 0x0040) != 0; c.R3 = (b & 0x0080) != 0;
                c.L1 = (b & 0x0100) != 0; c.R1 = (b & 0x0200) != 0;
                c.South = (b & 0x1000) != 0; c.East = (b & 0x2000) != 0; c.West = (b & 0x4000) != 0; c.North = (b & 0x8000) != 0;
                c.Home = false; c.Touchpad = false;
                c.LT = g.bLeftTrigger / 255f; c.RT = g.bRightTrigger / 255f;
                c.LX = Math.Clamp(g.sThumbLX / 32767f, -1f, 1f); c.LY = -Math.Clamp(g.sThumbLY / 32767f, -1f, 1f);
                c.RX = Math.Clamp(g.sThumbRX / 32767f, -1f, 1f); c.RY = -Math.Clamp(g.sThumbRY / 32767f, -1f, 1f);
            }
            catch (DllNotFoundException)
            {
                _xinputAvailable = false;
            }
            catch (EntryPointNotFoundException)
            {
                _xinputAvailable = false;
            }
        }

        // Fuer die Anzeige: tatsaechlicher Typ unter Beruecksichtigung der manuellen Vorgabe.
        public static ControllerKind EffectiveKind(ControllerState c, ControllerTypeSetting setting) => setting switch
        {
            ControllerTypeSetting.Xbox => ControllerKind.Xbox,
            ControllerTypeSetting.PlayStation => ControllerKind.PlayStation,
            _ => c.Kind,
        };
    }
}
