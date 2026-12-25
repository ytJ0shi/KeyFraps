using System;
using System.IO;
using Microsoft.Win32;

namespace KeyFraps
{
    // Autostart ueber HKCU\...\Run (keine Admin-Rechte noetig).
    internal static class StartupService
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        private static string Command => $"\"{Environment.ProcessPath}\"";

        public static bool IsRegistered()
        {
            try
            {
                using RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey);
                return k?.GetValue(AppInfo.Name) is string v && string.Equals(v, Command, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        // Startmenue-Verknuepfung (pro Benutzer, keine Admin-Rechte): macht die App ueber die Windows-Suche auffindbar.
        private static string ShortcutPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppInfo.Name + ".lnk");

        public static void ApplyStartMenu(bool enabled)
        {
            try
            {
                if (UpdateService.RunsInstalled)
                {
                    // Velopack legt Startmenue-/Desktop-Verknuepfungen selbst an: eigene abweichende Verknuepfung entfernen, keine neue anlegen.
                    RemoveForeignShortcut();
                    return;
                }

                if (!enabled)
                {
                    if (File.Exists(ShortcutPath)) File.Delete(ShortcutPath);
                    return;
                }

                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null || Environment.ProcessPath == null) return;
                dynamic shell = Activator.CreateInstance(shellType);
                dynamic link = shell.CreateShortcut(ShortcutPath);
                if (File.Exists(ShortcutPath) && string.Equals((string)link.TargetPath, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
                {
                    return; // bereits aktuell
                }
                link.TargetPath = Environment.ProcessPath;
                link.WorkingDirectory = Path.GetDirectoryName(Environment.ProcessPath);
                link.IconLocation = Environment.ProcessPath + ",0";
                link.Description = "KeyFraps";
                link.Save();
            }
            catch
            {
                // Nicht kritisch.
            }
        }

        // Loescht eine frueher selbst angelegte Verknuepfung, die nicht in den Velopack-Installationsordner zeigt (z.B. auf eine portable KeyFraps.exe).
        private static void RemoveForeignShortcut()
        {
            if (!File.Exists(ShortcutPath) || Environment.ProcessPath == null) return;
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            dynamic shell = Activator.CreateInstance(shellType);
            dynamic link = shell.CreateShortcut(ShortcutPath);
            string target = (string)link.TargetPath;
            string root = Directory.GetParent(Path.GetDirectoryName(Environment.ProcessPath))?.FullName; // Elternordner von "current"
            bool ours = !string.IsNullOrEmpty(target) && root != null
                && target.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            if (!ours) File.Delete(ShortcutPath);
        }

        // Aufraeumen beim Deinstallieren (Velopack-Hook): Autostart und eigene Startmenue-Verknuepfung entfernen. Daten in %AppData% bleiben.
        public static void CleanupForUninstall()
        {
            try
            {
                using RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true);
                if (k?.GetValue(AppInfo.Name) != null) k.DeleteValue(AppInfo.Name, false);
            }
            catch
            {
            }
            try
            {
                if (File.Exists(ShortcutPath)) File.Delete(ShortcutPath);
            }
            catch
            {
            }
        }

        // Nach Installation/Update: vorhandenen Autostart-Eintrag auf den aktuellen Exe-Pfad abgleichen.
        public static void ResyncAutostart()
        {
            try
            {
                using RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true);
                if (k?.GetValue(AppInfo.Name) != null) k.SetValue(AppInfo.Name, Command);
            }
            catch
            {
            }
        }

        // Setting ist fuehrend: Registry wird beim Start darauf abgeglichen.
        public static void Apply(bool enabled)
        {
            try
            {
                using RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey);
                if (enabled)
                {
                    if (!IsRegistered())
                    {
                        k.SetValue(AppInfo.Name, Command);
                    }
                }
                else if (k.GetValue(AppInfo.Name) != null)
                {
                    k.DeleteValue(AppInfo.Name, false);
                }
            }
            catch
            {
                // Registry nicht schreibbar -> Setting hat dann keine Wirkung.
            }
        }
    }
}
