using System;
using System.Windows.Forms;
using Velopack;

namespace KeyFraps
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            // Velopack zuerst: Install-/Update-/Uninstall-Hooks laufen hier und beenden den Prozess (schnell, ohne UI).
            VelopackApp.Build()
                .OnBeforeUninstallFastCallback(v => StartupService.CleanupForUninstall())
                .OnAfterUpdateFastCallback(v => StartupService.ResyncAutostart())
                .OnFirstRun(v => StartupService.ResyncAutostart())
                .Run();

            // Versteckter Wartungs-Schalter (nach den Velopack-Hooks, vor der Einzelinstanz-Pruefung): Maschinen-Hash ausgeben und beenden.
            if (AdminMode.HandleCommandLine(args)) return;

            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2); // vor dem ersten Fenster
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // Zweite Instanz: Hinweis zeigen und sofort beenden (ohne Splash)
            if (!LaunchChecks.AcquireSingleInstance()) return;

            try
            {
                AppInfo.MigrateLegacyData();
                BootScreen.Show();
                LaunchChecks.CheckAnimationEffects();
                Application.Run(new TrayContext());
            }
            finally
            {
                LaunchChecks.ReleaseSingleInstance();
            }
        }
    }
}
