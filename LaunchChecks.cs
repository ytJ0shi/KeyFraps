using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using KeyFraps.Ui;

namespace KeyFraps
{
    // Pruefungen beim Start: Einzelinstanz und Hinweis auf deaktivierte Windows-Animationseffekte.
    internal static class LaunchChecks
    {
        private const uint SPI_SETCLIENTAREAANIMATION = 0x1043;
        private const uint SPIF_UPDATEINIFILE = 0x01;
        private const uint SPIF_SENDCHANGE = 0x02;

        private static Mutex _instanceMutex; // lebt bis Prozessende

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SystemParametersInfo(uint action, uint param, IntPtr value, uint winIni);

        // true = diese Instanz darf laufen; false = es laeuft bereits eine (Hinweis wurde angezeigt).
        public static bool AcquireSingleInstance()
        {
            bool owned;
            try
            {
                _instanceMutex = new Mutex(true, @"Local\KeyFraps.SingleInstance", out owned);
            }
            catch
            {
                return true; // Mutex nicht moeglich -> nicht blockieren
            }

            if (owned) return true;

            // Abgestuerzte Vorgaenger-Instanz: Mutex ist verwaist, Besitz wird uebernommen
            try
            {
                if (_instanceMutex.WaitOne(0)) return true;
            }
            catch (AbandonedMutexException)
            {
                return true;
            }

            try
            {
                DarkDialog.Info(null, "KeyFraps laeuft bereits",
                    "KeyFraps laeuft bereits. Das Symbol findest du im Infobereich der Taskleiste.");
            }
            catch
            {
                MessageBox.Show("KeyFraps laeuft bereits. Das Symbol findest du im Infobereich der Taskleiste.",
                    "KeyFraps", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            return false;
        }

        public static void ReleaseSingleInstance()
        {
            try { _instanceMutex?.ReleaseMutex(); } catch { }
            try { _instanceMutex?.Dispose(); } catch { }
            _instanceMutex = null;
        }

        // Fragt einmalig, ob die Windows-Animationseffekte eingeschaltet werden sollen.
        public static void CheckAnimationEffects()
        {
            if (!Theme.ReducedMotion) return;

            GlobalSettings gs = GlobalSettings.Load();
            if (gs.SkipAnimationPrompt) return;

            bool yes = DarkDialog.Confirm(null, "Animationseffekte aus",
                "Die Animationseffekte von Windows sind ausgeschaltet, daher werden die Oberflaechen von KeyFraps nicht animiert. "
                + "Jetzt einschalten?\n\n(Bei \"Abbrechen\" wirst du nicht erneut gefragt.)",
                "Einschalten", false);

            if (!yes)
            {
                gs.SkipAnimationPrompt = true;
                gs.Save();
                return;
            }

            bool ok;
            try
            {
                ok = SystemParametersInfo(SPI_SETCLIENTAREAANIMATION, 0, (IntPtr)1, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
            }
            catch
            {
                ok = false;
            }

            if (ok)
            {
                Theme.RefreshReducedMotion();
            }
            else
            {
                DarkDialog.Info(null, "Nicht moeglich",
                    "Die Animationseffekte konnten nicht eingeschaltet werden. "
                    + "Aktiviere sie manuell unter Einstellungen > Barrierefreiheit > Visuelle Effekte > Animationseffekte.");
            }
        }
    }
}
