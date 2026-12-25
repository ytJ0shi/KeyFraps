using System;
using System.ComponentModel;
using System.Threading;
using System.Runtime.InteropServices;

namespace KeyFraps
{
    // Praeziser periodischer Timer ueber die Windows-Multimedia-Timer-API (winmm.dll).
    // System.Windows.Forms.Timer ist wegen USER_TIMER_MINIMUM auf ca. 10ms limitiert,
    // das reicht fuer die gewuenschte hohe Update-Rate der Mausanzeige nicht aus.
    // Reine Betriebssystem-Timer-Funktion, kein Eingriff in andere Prozesse.
    public sealed class HighResTimer : IDisposable
    {
        [DllImport("winmm.dll", SetLastError = true)]
        private static extern uint timeSetEvent(uint uDelay, uint uResolution, TimerEventHandler lpTimeProc, UIntPtr dwUser, uint fuEvent);

        [DllImport("winmm.dll", SetLastError = true)]
        private static extern uint timeKillEvent(uint uTimerID);

        [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint uPeriod);
        [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint uPeriod);

        private delegate void TimerEventHandler(uint id, uint msg, UIntPtr user, UIntPtr dw1, UIntPtr dw2);

        private const uint TIME_PERIODIC = 1;
        private const uint TIME_CALLBACK_FUNCTION = 0x0001;

        private readonly ISynchronizeInvoke _sync;
        private readonly TimerEventHandler _callback; // Referenz halten (sonst GC der P/Invoke-Delegate-Falle)
        private uint _timerId;
        private int _intervalMs;
        private bool _periodStarted;
        private int _busy; // 1 = ein Tick steht noch in der UI-Queue -> weitere Ticks verwerfen

        public event EventHandler Tick;

        public HighResTimer(ISynchronizeInvoke sync, int intervalMs)
        {
            _sync = sync;
            _intervalMs = Math.Clamp(intervalMs, 1, 1000);
            _callback = OnNativeTick;
        }

        public void Start()
        {
            Stop();
            if (!_periodStarted)
            {
                timeBeginPeriod(1);
                _periodStarted = true;
            }
            _timerId = timeSetEvent((uint)_intervalMs, 1, _callback, UIntPtr.Zero, TIME_PERIODIC | TIME_CALLBACK_FUNCTION);
        }

        public void Stop()
        {
            if (_timerId != 0)
            {
                timeKillEvent(_timerId);
                _timerId = 0;
            }
        }

        public void SetInterval(int intervalMs)
        {
            int clamped = Math.Clamp(intervalMs, 1, 1000);
            if (clamped == _intervalMs)
            {
                return; // unveraendert -> kein teurer Neustart (Slider feuern sehr oft)
            }
            _intervalMs = clamped;
            if (_timerId != 0)
            {
                Start(); // mit neuem Intervall neu starten
            }
        }

        private void OnNativeTick(uint id, uint msg, UIntPtr user, UIntPtr dw1, UIntPtr dw2)
        {
            // Callback kommt aus einem winmm-Worker-Thread. Wichtig: Es darf immer nur EIN
            // Tick in der UI-Queue stehen, sonst wird der UI-Thread bei kurzen Intervallen
            // mit Nachrichten geflutet und Fenster (z.B. Einstellungen) frieren ein.
            if (Interlocked.Exchange(ref _busy, 1) == 1)
            {
                return;
            }

            try
            {
                _sync.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        Tick?.Invoke(this, EventArgs.Empty);
                    }
                    finally
                    {
                        Interlocked.Exchange(ref _busy, 0);
                    }
                }), null);
            }
            catch (Exception)
            {
                Interlocked.Exchange(ref _busy, 0); // Fenster evtl. gerade weg/neu erstellt
            }
        }

        public void Dispose()
        {
            Stop();
            if (_periodStarted)
            {
                timeEndPeriod(1);
                _periodStarted = false;
            }
        }
    }
}
