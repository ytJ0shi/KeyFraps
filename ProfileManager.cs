using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace KeyFraps
{
    public sealed class Profile
    {
        public List<string> Games { get; set; } = new();     // Exe-Namen, z.B. "cs2.exe"
        public bool AutoStartWithGame { get; set; } = false; // Ruhemodus: Overlay mit diesem Spiel anzeigen
        public AppSettings Settings { get; set; } = new();
    }

    // Eine JSON-Datei pro Profil in %AppData%\KeyFraps\Profiles. AppSettings (Settings) ist das
    // "lebende" Objekt des aktiven Profils; beim Wechsel wird sein Inhalt ausgetauscht.
    public sealed class ProfileManager
    {
        public const string DefaultName = "Default";

        private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
        private readonly GlobalSettings _global;
        private readonly Dictionary<string, (List<string> games, bool auto)> _meta = new(StringComparer.OrdinalIgnoreCase);

        public AppSettings Settings { get; } = new();
        public Profile Current { get; private set; }
        public string ActiveName { get; private set; }
        public event EventHandler ProfileChanged;
        public event Action<string, string> Renamed; // (alter Name, neuer Name), vor ProfileChanged

        private static string Dir => Path.Combine(AppInfo.DataDir, "Profiles");
        private static string FileFor(string name) => Path.Combine(Dir, name + ".json");

        public ProfileManager(GlobalSettings global)
        {
            _global = global;
            Directory.CreateDirectory(Dir);

            if (!File.Exists(FileFor(DefaultName)))
            {
                // Erststart nach Update: bisherige settings.json wird zum Default-Profil.
                Write(DefaultName, new Profile { Settings = AppSettings.Load() });
            }

            string start = File.Exists(FileFor(global.ActiveProfile ?? "")) ? global.ActiveProfile : DefaultName;
            Load(start);
            Settings.PersistHandler = SaveActive;
            RefreshMeta();
        }

        public List<string> Names() => Directory.GetFiles(Dir, "*.json")
            .Select(Path.GetFileNameWithoutExtension)
            .OrderBy(n => n == DefaultName ? 0 : 1).ThenBy(n => n, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        public static string Sanitize(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c.ToString(), "");
            return name.Trim();
        }

        public bool Exists(string name) => File.Exists(FileFor(name));

        private void Load(string name)
        {
            Profile p;
            try { p = JsonSerializer.Deserialize<Profile>(File.ReadAllText(FileFor(name))) ?? new Profile(); }
            catch { p = new Profile(); }
            p.Games ??= new();
            p.Settings ??= new AppSettings();
            p.Settings.Normalize();
            Settings.CopyFrom(p.Settings);
            p.Settings = Settings;
            Current = p;
            ActiveName = name;
        }

        private static void Write(string name, Profile p)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllText(FileFor(name), JsonSerializer.Serialize(p, JsonOpts));
            }
            catch
            {
            }
        }

        public void SaveActive()
        {
            Write(ActiveName, Current);
            _meta[ActiveName] = (new List<string>(Current.Games), Current.AutoStartWithGame);
        }

        public void Activate(string name)
        {
            if (!Exists(name) || string.Equals(name, ActiveName, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            SaveActive();
            Load(name);
            _global.ActiveProfile = name;
            _global.Save();
            Settings.RaiseChanged();
            ProfileChanged?.Invoke(this, EventArgs.Empty);
        }

        public bool Create(string name)
        {
            name = Sanitize(name);
            if (name.Length == 0 || Exists(name)) return false;
            Write(name, new Profile());
            RefreshMeta();
            return true;
        }

        public bool Duplicate(string source, string name)
        {
            name = Sanitize(name);
            if (name.Length == 0 || Exists(name) || !Exists(source)) return false;
            SaveActive();
            File.Copy(FileFor(source), FileFor(name));
            RefreshMeta();
            return true;
        }

        public bool Rename(string oldName, string name)
        {
            name = Sanitize(name);
            if (oldName == DefaultName || name.Length == 0 || Exists(name) || !Exists(oldName)) return false;
            SaveActive();
            File.Move(FileFor(oldName), FileFor(name));
            Renamed?.Invoke(oldName, name);
            if (string.Equals(_global.DesktopProfile, oldName, StringComparison.OrdinalIgnoreCase))
            {
                _global.DesktopProfile = name; // Desktop-Profil umbenannt: Verweis mitziehen
                _global.Save();
            }
            if (string.Equals(ActiveName, oldName, StringComparison.OrdinalIgnoreCase))
            {
                ActiveName = name;
                _global.ActiveProfile = name;
                _global.Save();
            }
            RefreshMeta();
            ProfileChanged?.Invoke(this, EventArgs.Empty);
            return true;
        }

        public bool Delete(string name)
        {
            if (name == DefaultName || !Exists(name)) return false;
            if (string.Equals(ActiveName, name, StringComparison.OrdinalIgnoreCase))
            {
                Activate(DefaultName);
            }
            try { File.Delete(FileFor(name)); } catch { return false; }
            if (string.Equals(_global.DesktopProfile, name, StringComparison.OrdinalIgnoreCase))
            {
                _global.DesktopProfile = null; // Desktop-Profil geloescht: Funktion aus
                _global.Save();
            }
            RefreshMeta();
            ProfileChanged?.Invoke(this, EventArgs.Empty);
            return true;
        }

        private void RefreshMeta()
        {
            var old = new Dictionary<string, (List<string> games, bool auto)>(_meta, StringComparer.OrdinalIgnoreCase);
            List<string> names = Names(); // wirft vor dem Leeren, falls das Verzeichnis nicht lesbar ist
            _meta.Clear();
            foreach (string n in names)
            {
                if (string.Equals(n, ActiveName, StringComparison.OrdinalIgnoreCase))
                {
                    _meta[n] = (new List<string>(Current.Games), Current.AutoStartWithGame);
                    continue;
                }
                try
                {
                    Profile p = JsonSerializer.Deserialize<Profile>(File.ReadAllText(FileFor(n)));
                    _meta[n] = (p?.Games ?? new(), p?.AutoStartWithGame ?? false);
                }
                catch
                {
                    // Lesefehler (z.B. Datei gerade gesperrt): bisherigen Stand behalten statt das Profil zu verlieren.
                    if (old.TryGetValue(n, out var prev)) _meta[n] = prev;
                }
            }
        }

        public bool HasAnyGames => _meta.Values.Any(m => m.games.Count > 0);

        // Profil, dem die Exe zugeordnet ist (bei Mehrfachzuordnung: erstes in Namensreihenfolge).
        // Nur aus dem Cache (kein Dateizugriff), damit ein I/O-Fehler nie faelschlich "kein Profil" liefert.
        public string ProfileForGame(string exe) => _meta.Keys
            .OrderBy(n => n == DefaultName ? 0 : 1).ThenBy(n => n, StringComparer.CurrentCultureIgnoreCase)
            .FirstOrDefault(n => _meta.TryGetValue(n, out var m) && m.games.Any(g => string.Equals(g, exe, StringComparison.OrdinalIgnoreCase)));

        public IEnumerable<string> AllAssignedGames() => _meta.Values.SelectMany(m => m.games);

        // Alle Exe-Namen, die irgendeinem Profil zugeordnet sind (inkl. ungespeicherter Stand des aktiven Profils).
        public List<string> AllLinkedGames() => AllAssignedGames().Concat(Current?.Games ?? new List<string>())
            .Where(g => !string.IsNullOrWhiteSpace(g)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        public bool AutoStartFor(string profile) => profile != null && _meta.TryGetValue(profile, out var m) && m.auto;
    }
}
