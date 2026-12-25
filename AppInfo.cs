using System;
using System.Drawing;
using System.IO;
using System.Reflection;

namespace KeyFraps
{
    // Zentrale App-Metadaten: Version kommt ausschliesslich aus der .csproj.
    internal static class AppInfo
    {
        public const string Name = "KeyFraps";

        public static string Version { get; } = ReadVersion();

        // %AppData%\KeyFraps
        public static string DataDir { get; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Name);

        private static string ReadVersion()
        {
            string v = Assembly.GetExecutingAssembly()
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
            int plus = v.IndexOf('+'); // SDK haengt ggf. "+<commit>" an
            return plus >= 0 ? v.Substring(0, plus) : v;
        }

        // Gleiches Icon fuer Fenster und Tray (eingebettete .ico).
        public static Icon LoadIcon()
        {
            try
            {
                using Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("KeyFraps.Assets.KeyFraps.ico");
                return s != null ? new Icon(s) : null;
            }
            catch
            {
                return null;
            }
        }

        // Logo (PNG) fuer die Titelleiste der Einstellungen; einmal geladen.
        private static Image _logo;
        public static Image Logo
        {
            get
            {
                if (_logo != null) return _logo;
                try
                {
                    using Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("KeyFraps.Assets.KeyFraps.png");
                    if (s != null) _logo = new Bitmap(s);
                }
                catch
                {
                }
                return _logo;
            }
        }

        // Aenderungen aus der eingebetteten CHANGELOG.md, die neuer als lastSeen und nicht neuer als die laufende Version sind.
        // Rueckgabe: Liste (Version, Eintraege), neueste zuerst; leer, wenn nichts Passendes vorhanden ist.
        public static System.Collections.Generic.List<(string version, System.Collections.Generic.List<string> items)> ChangelogSince(string lastSeen)
        {
            var result = new System.Collections.Generic.List<(string, System.Collections.Generic.List<string>)>();
            try
            {
                using Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("KeyFraps.CHANGELOG.md");
                if (s == null) return result;
                using var r = new StreamReader(s);
                System.Version.TryParse(Version, out System.Version cur);
                System.Version.TryParse(lastSeen ?? "", out System.Version seen);
                System.Collections.Generic.List<string> items = null;
                string line;
                while ((line = r.ReadLine()) != null)
                {
                    line = line.Trim();
                    if (line.StartsWith("## "))
                    {
                        items = null;
                        if (System.Version.TryParse(line.Substring(3).Trim(), out System.Version v)
                            && (cur == null || v <= cur) && (seen == null || v > seen))
                        {
                            items = new System.Collections.Generic.List<string>();
                            result.Add((v.ToString(), items));
                        }
                    }
                    else if (items != null && line.StartsWith("- "))
                    {
                        items.Add(line.Substring(2).Trim());
                    }
                }
            }
            catch
            {
            }
            result.RemoveAll(e => e.Item2.Count == 0);
            return result;
        }

        // Uebernimmt einmalig Daten aus dem alten Ordner %AppData%\KeyOverlay.
        public static void MigrateLegacyData()
        {
            try
            {
                string old = Path.Combine(Path.GetDirectoryName(DataDir)!, "KeyOverlay", "settings.json");
                string neu = Path.Combine(DataDir, "settings.json");
                if (File.Exists(old) && !File.Exists(neu))
                {
                    Directory.CreateDirectory(DataDir);
                    File.Copy(old, neu);
                }
            }
            catch
            {
                // Migration ist optional.
            }
        }
    }
}
