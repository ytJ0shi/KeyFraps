using System;
using System.IO;
using System.Text.Json;

namespace KeyFraps
{
    // App-weite Einstellungen (nicht profilgebunden): %AppData%\KeyFraps\global.json
    public sealed class GlobalSettings
    {
        public bool StartWithWindows { get; set; } = false;
        public bool ShowInStartMenu { get; set; } = true;    // Startmenue-Verknuepfung (Windows-Suche)
        public bool AutoloadProfiles { get; set; } = true;   // Profil beim Spielstart automatisch laden
        public bool IdleMode { get; set; } = false;          // Ruhemodus: Overlay nur waehrend eines Spiels
        public bool StreakMode { get; set; } = false;        // Overlay als eigene Ebene an Streak liefern (nur wenn installiert)
        public string DesktopProfile { get; set; } = null;   // Profil, das aktiv ist, wenn kein Spiel laeuft (null = aus)
        // Hotkey zum Durchschalten der Eingabemodi (RegisterHotKey). Modifier: 1 = Alt, 2 = Strg, 4 = Umschalt.
        public uint ModeHotkeyModifiers { get; set; } = 3;   // Alt + Strg
        public int ModeHotkeyVk { get; set; } = 0x79;        // F10 (0 = aus)
        public bool SkipAnimationPrompt { get; set; } = false; // Hinweis "Animationseffekte aus" nicht mehr zeigen
        public string ActiveProfile { get; set; } = ProfileManager.DefaultName;
        public string LastSeenVersion { get; set; } = null;   // zuletzt gezeigter Changelog-Stand (null = noch nie)

        public static bool ExistsOnDisk => File.Exists(PathOnDisk);

        private static string PathOnDisk => Path.Combine(AppInfo.DataDir, "global.json");

        public static GlobalSettings Load()
        {
            try
            {
                if (File.Exists(PathOnDisk))
                {
                    return JsonSerializer.Deserialize<GlobalSettings>(File.ReadAllText(PathOnDisk)) ?? new GlobalSettings();
                }
            }
            catch
            {
                // Beschaedigt -> Standardwerte
            }
            return new GlobalSettings();
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(AppInfo.DataDir);
                File.WriteAllText(PathOnDisk, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch
            {
            }
        }
    }
}
