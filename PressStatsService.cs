using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace KeyFraps
{
    public enum StatDevice
    {
        Keyboard = 0, // Tastatur & Maus
        Controller = 1,
        Tablet = 2,
    }

    // Zaehlt Eingaben (nur Druck-Flanken, kein Auto-Repeat) pro Taste/Knopf, pro Geraet und gesamt.
    // Datenschutz: ausschliesslich aggregierte Zaehler (Summen je Taste, je Tag und je Geraet, Spitzenwert pro Sekunde).
    // Keine Zeitstempel einzelner Tasten, keine Reihenfolge, kein Text. Der Minuten-/Sekundenverlauf der Session
    // liegt nur im Arbeitsspeicher und wird nie gespeichert.
    // Filter: Zusaetzlich zu den globalen Zaehlern fuehrt der Dienst dieselben aggregierten Zaehler pro Bereich
    // (Profil + Spiel; Spiel "" = kein Spiel). Auch das sind nur Summen, keine Einzelereignisse. Bereiche entstehen
    // erst ab dieser Version; aeltere globale Summen sind keinem Bereich zugeordnet (Filter "Alle/Alle" zeigt sie weiter).
    public sealed class PressStatsService
    {
        // Persistierte Zaehler eines Bereichs (Profil + Spiel). Optional in stats.json.
        private sealed class ScopeFile
        {
            public Dictionary<int, long> Keyboard { get; set; } = new();
            public Dictionary<string, long> Controller { get; set; } = new();
            public Dictionary<string, long> Tablet { get; set; } = new();
            public Dictionary<string, long[]> Days { get; set; } = new();
            public long[] PeakCps { get; set; } = new long[4];
            // Tageszeit-/Wochentag-Zaehler je Eingabe (Schluessel: Geraetezeichen + Id, z. B. "k65"). Fehlen in alten Dateien.
            public Dictionary<string, long>[] Hours { get; set; }
            public Dictionary<string, long>[] Weekdays { get; set; }
            public long Streak { get; set; }
            public string SpanDay { get; set; }
            public int SpanFirst { get; set; } = -1;
            public int SpanLast { get; set; } = -1;
        }

        private sealed class StatsFile
        {
            public Dictionary<int, long> AllTime { get; set; } = new();          // Tastatur/Maus: VK -> Anzahl (altes Format)
            public Dictionary<string, long> Controller { get; set; } = new();
            public Dictionary<string, long> Tablet { get; set; } = new();
            public Dictionary<string, long[]> Days { get; set; } = new();        // "yyyy-MM-dd" -> [Tastatur, Controller, Tablet]
            public long[] PeakCps { get; set; } = new long[4];                   // [alle, Tastatur, Controller, Tablet]
            public Dictionary<string, long>[] Hours { get; set; }                // 24 Stunden-Buckets: Eingabe -> Anzahl (nur ab v1.4.4 gefuellt)
            public Dictionary<string, long>[] Weekdays { get; set; }             // 7 Wochentag-Buckets (Mo..So)
            public long Streak { get; set; }                                     // laengste Serie ohne Pause (s)
            public string SpanDay { get; set; }                                  // Tag, auf den sich SpanFirst/SpanLast beziehen
            public int SpanFirst { get; set; } = -1;                             // erste/letzte Eingabe des Tages (Minute des Tages)
            public int SpanLast { get; set; } = -1;
            // Bereiche: Schluessel = Profil + U+001F + Spiel (Exe oder leer). Fehlt in alten Dateien.
            public Dictionary<string, ScopeFile> Scopes { get; set; }
        }

        public const int DayHistory = 365;
        private const long StreakGapMs = 3000;            // Pause, ab der eine Serie endet
        private const string DevChars = "kct";            // Schluessel-Praefix je Geraet (Tastatur, Controller, Tablet)
        private static readonly string[] KbKeys = Enumerable.Range(0, 256).Select(i => "k" + i).ToArray();
        private const char ScopeSep = '\u001F';

        private static readonly string[] CtrlIds =
        {
            "cross", "circle", "square", "triangle", "dpad_up", "dpad_down", "dpad_left", "dpad_right",
            "l1", "r1", "l2", "r2", "l3", "r3", "options", "create", "ps", "touchpad",
        };
        private static readonly string[] TabIds = { "touch", "barrel", "barrel2", "eraser" };

        // Ein Satz Zaehler (global oder pro Bereich, Session oder All-time).
        private sealed class Counters
        {
            public Dictionary<int, long> Kb = new();
            public readonly Dictionary<string, long>[] X = { new(), new() }; // [0] Controller, [1] Tablet
            public readonly long[] Dev = new long[3];
            public Dictionary<string, long[]> Days = new();
            public readonly long[] Peak = new long[4];                       // [alle, Tastatur, Controller, Tablet]
            private readonly bool _trackDays;
            private string _todayKey;
            private long[] _today = new long[3];

            // Tageszeit/Wochentag: je Bucket Eingabe-Schluessel -> Anzahl (Buckets entstehen erst bei Bedarf)
            public Dictionary<string, long>[] Hours = new Dictionary<string, long>[24];
            public Dictionary<string, long>[] Wdays = new Dictionary<string, long>[7];
            public long Streak;                                  // laengste Serie ohne Pause (s)
            public string SpanDay;
            public int SpanFirst = -1, SpanLast = -1;           // erste/letzte Eingabe von SpanDay (Minute des Tages)
            private long _lastMs, _streakStartMs;

            public Counters(bool trackDays) { _trackDays = trackDays; }

            public bool IsEmpty => Dev[0] + Dev[1] + Dev[2] == 0;

            public void Bump(int dev, string todayKey)
            {
                Dev[dev]++;
                if (!_trackDays) return;
                if (!ReferenceEquals(todayKey, _todayKey))
                {
                    _todayKey = todayKey;
                    if (!Days.TryGetValue(todayKey, out _today))
                    {
                        _today = new long[3];
                        Days[todayKey] = _today;
                        TrimDays(Days);
                    }
                }
                _today[dev]++;
            }

            // Tageszeit-/Wochentag-Zaehler, Serie und Tagesspanne (unter Lock).
            public void Mark(string key, DateTime now, string todayKey, long ms)
            {
                AddTo(Hours, now.Hour, key, 1);
                AddTo(Wdays, ((int)now.DayOfWeek + 6) % 7, key, 1);
                if (_lastMs == 0 || ms - _lastMs > StreakGapMs) _streakStartMs = ms;
                _lastMs = ms;
                long dur = (ms - _streakStartMs) / 1000;
                if (dur > Streak) Streak = dur;
                int min = now.Hour * 60 + now.Minute;
                if (!string.Equals(SpanDay, todayKey, StringComparison.Ordinal)) { SpanDay = todayKey; SpanFirst = SpanLast = min; }
                else
                {
                    if (min < SpanFirst) SpanFirst = min;
                    if (min > SpanLast) SpanLast = min;
                }
            }

            private static void MergeBuckets(Dictionary<string, long>[] dst, Dictionary<string, long>[] src)
            {
                for (int i = 0; i < dst.Length && i < src.Length; i++)
                {
                    if (src[i] == null) continue;
                    foreach (var kv in src[i]) AddTo(dst, i, kv.Key, kv.Value);
                }
            }

            private static void AddTo(Dictionary<string, long>[] a, int i, string key, long n)
            {
                Dictionary<string, long> d = a[i];
                if (d == null) a[i] = d = new Dictionary<string, long>();
                d[key] = d.GetValueOrDefault(key) + n;
            }

            public void Clear()
            {
                Array.Clear(Hours);
                Array.Clear(Wdays);
                Streak = 0;
                SpanDay = null;
                SpanFirst = SpanLast = -1;
                _lastMs = _streakStartMs = 0;
                Kb.Clear();
                X[0].Clear();
                X[1].Clear();
                Array.Clear(Dev);
                Days.Clear();
                Array.Clear(Peak);
                _todayKey = null;
            }

            // Summiert einen anderen Zaehlersatz hinein (Profil-Umbenennung).
            public void Merge(Counters o)
            {
                foreach (var kv in o.Kb) Kb[kv.Key] = Kb.GetValueOrDefault(kv.Key) + kv.Value;
                for (int i = 0; i < 2; i++)
                {
                    foreach (var kv in o.X[i]) X[i][kv.Key] = X[i].GetValueOrDefault(kv.Key) + kv.Value;
                }
                for (int i = 0; i < 3; i++) Dev[i] += o.Dev[i];
                foreach (var kv in o.Days)
                {
                    if (!Days.TryGetValue(kv.Key, out long[] v)) Days[kv.Key] = (long[])kv.Value.Clone();
                    else for (int i = 0; i < 3; i++) v[i] += kv.Value[i];
                }
                for (int i = 0; i < 4; i++) Peak[i] = Math.Max(Peak[i], o.Peak[i]);
                MergeBuckets(Hours, o.Hours);
                MergeBuckets(Wdays, o.Wdays);
                Streak = Math.Max(Streak, o.Streak);
                if (o.SpanDay != null && o.SpanFirst >= 0)
                {
                    int c = SpanDay == null ? 1 : string.CompareOrdinal(o.SpanDay, SpanDay);
                    if (c > 0) { SpanDay = o.SpanDay; SpanFirst = o.SpanFirst; SpanLast = o.SpanLast; }
                    else if (c == 0) { SpanFirst = Math.Min(SpanFirst, o.SpanFirst); SpanLast = Math.Max(SpanLast, o.SpanLast); }
                }
                _todayKey = null;
            }
        }

        // Ein Bereich = Profil + Spiel: Session (nur Speicher) und All-time (gespeichert).
        private sealed class Scope
        {
            public string Profile, Game;
            public readonly Counters Ses = new(false), All = new(true);
            public readonly Queue<long>[] Win = { new(), new(), new(), new() };
        }

        // Globale Zaehler ("Alle/Alle"), unveraendert gegenueber frueher.
        private readonly Counters _gSes = new(false);
        private Counters _gAll = new(true);

        // Bereiche; _cur ist der Bereich des aktuellen Kontexts (als Referenz gecacht -> kein Lookup pro Eingabe).
        private readonly Dictionary<string, Scope> _scopes = new(StringComparer.OrdinalIgnoreCase);
        private Scope _cur;
        private string _ctxProfile = "", _ctxGame = "";

        // Heutiger Tag (Schluessel-String wird einmal pro Tag erzeugt; Zaehler vergleichen per Referenz)
        private DateTime _todayDate = DateTime.MinValue;
        private string _todayKey;

        // Verlauf der Session (nur Speicher, global): Minuten-Buckets pro Geraet, letzte 60 s
        private DateTime _start = DateTime.Now;
        private readonly List<int>[] _minutes = { new(), new(), new() };
        private readonly int[][] _secCount = { new int[60], new int[60], new int[60] };
        private readonly long[][] _secStamp = { new long[60], new long[60], new long[60] };

        // Spitzen-CPS (Eingaben innerhalb von 1 s), globales Fenster
        private readonly Queue<long>[] _win = { new(), new(), new(), new() };

        private bool _dirty;

        // Wird bei jeder Aenderung der Zaehler erhoeht (unter Lock); die Einstellungen sparen damit unnoetige Neuberechnungen.
        private int _version;
        public int Version => System.Threading.Volatile.Read(ref _version);

        // Zwischenspeicher fuer zusammengefuehrte Tage (gueltig fuer genau eine Version + Filter)
        private int _mdVer = -1;
        private string _mdProfile, _mdGame;
        private Dictionary<string, long[]> _mdDays;

        // Vorheriger Controller-/Tablet-Zustand (nur Overlay-Thread)
        private readonly bool[] _cNow = new bool[CtrlIds.Length], _cPrev = new bool[CtrlIds.Length];
        private readonly bool[] _tNow = new bool[TabIds.Length], _tPrev = new bool[TabIds.Length];

        private static string PathOnDisk => Path.Combine(AppInfo.DataDir, "stats.json");

        // Aufzeichnung laeuft auf dem Overlay-Thread; Lesen/Speichern/Reset auf dem UI-Thread -> ein Lock fuer allen Zustand.
        private readonly object _lock = new();

        public DateTime SessionStart { get { lock (_lock) { return _start; } } }
        public long SessionTotal { get { lock (_lock) { return _gSes.Dev.Sum(); } } }
        public long AllTimeTotal { get { lock (_lock) { return _gAll.Dev.Sum(); } } }

        public PressStatsService()
        {
            try
            {
                if (File.Exists(PathOnDisk))
                {
                    StatsFile f = JsonSerializer.Deserialize<StatsFile>(File.ReadAllText(PathOnDisk));
                    if (f != null)
                    {
                        _gAll.Kb = f.AllTime ?? new();
                        _gAll.X[0] = f.Controller ?? new();
                        _gAll.X[1] = f.Tablet ?? new();
                        _gAll.Days = f.Days ?? new();
                        LoadPeak(_gAll.Peak, f.PeakCps);
                        LoadExtras(_gAll, f.Hours, f.Weekdays, f.Streak, f.SpanDay, f.SpanFirst, f.SpanLast);
                        LoadScopes(f.Scopes);
                    }
                }
            }
            catch
            {
                // Beschaedigte Datei -> bei 0 anfangen
                _gAll = new Counters(true);
                _scopes.Clear();
            }

            // Summen je Geraet neu aufbauen; kaputte Tageswerte verwerfen
            Rebuild(_gAll);
            foreach (Scope sc in _scopes.Values) Rebuild(sc.All);
            _cur = GetScope("", "");
            _start = DateTime.Now;
        }

        private static void LoadPeak(long[] dst, long[] src)
        {
            if (src == null) return;
            for (int i = 0; i < 4 && i < src.Length; i++) dst[i] = Math.Max(0, src[i]);
        }

        // Neue Felder (Tageszeit, Wochentag, Serie, Tagesspanne): fehlen in alten Dateien -> leer.
        private static void LoadExtras(Counters c, Dictionary<string, long>[] hours, Dictionary<string, long>[] wdays, long streak,
            string spanDay, int first, int last)
        {
            CopyBuckets(hours, c.Hours);
            CopyBuckets(wdays, c.Wdays);
            c.Streak = Math.Max(0, streak);
            if (spanDay != null && first >= 0 && last >= first && last < 1440) { c.SpanDay = spanDay; c.SpanFirst = first; c.SpanLast = last; }
        }

        private static void CopyBuckets(Dictionary<string, long>[] src, Dictionary<string, long>[] dst)
        {
            if (src == null) return;
            for (int i = 0; i < dst.Length && i < src.Length; i++)
            {
                if (src[i] == null) continue;
                var d = new Dictionary<string, long>();
                foreach (var kv in src[i])
                {
                    if (kv.Value > 0 && !string.IsNullOrEmpty(kv.Key) && DevChars.IndexOf(kv.Key[0]) >= 0) d[kv.Key] = kv.Value;
                }
                if (d.Count > 0) dst[i] = d;
            }
        }

        // Defekte Bereiche werden einzeln uebersprungen; die globalen Zaehler bleiben davon unberuehrt.
        private void LoadScopes(Dictionary<string, ScopeFile> scopes)
        {
            if (scopes == null) return;
            foreach (var kv in scopes)
            {
                try
                {
                    if (kv.Value == null) continue;
                    int i = kv.Key.IndexOf(ScopeSep);
                    if (i < 0) continue;
                    Scope sc = GetScope(kv.Key.Substring(0, i), kv.Key.Substring(i + 1));
                    sc.All.Kb = kv.Value.Keyboard ?? new();
                    sc.All.X[0] = kv.Value.Controller ?? new();
                    sc.All.X[1] = kv.Value.Tablet ?? new();
                    sc.All.Days = kv.Value.Days ?? new();
                    LoadPeak(sc.All.Peak, kv.Value.PeakCps);
                    LoadExtras(sc.All, kv.Value.Hours, kv.Value.Weekdays, kv.Value.Streak, kv.Value.SpanDay, kv.Value.SpanFirst, kv.Value.SpanLast);
                }
                catch
                {
                    // Bereich ignorieren
                }
            }
        }

        private static void Rebuild(Counters c)
        {
            c.Dev[0] = c.Kb.Values.Sum();
            c.Dev[1] = c.X[0].Values.Sum();
            c.Dev[2] = c.X[1].Values.Sum();
            foreach (string k in c.Days.Where(d => d.Value == null || d.Value.Length != 3).Select(d => d.Key).ToList()) c.Days.Remove(k);
        }

        private static string ScopeKey(string profile, string game) => profile + ScopeSep + game;

        private Scope GetScope(string profile, string game)
        {
            string key = ScopeKey(profile, game);
            if (!_scopes.TryGetValue(key, out Scope sc))
            {
                sc = new Scope { Profile = profile, Game = game };
                _scopes[key] = sc;
            }
            return sc;
        }

        #region Kontext
        // Setzt Profil und Spiel (Exe-Name oder null/"" = kein Spiel), denen neue Eingaben zugeordnet werden.
        public void SetContext(string profile, string game)
        {
            lock (_lock)
            {
                _ctxProfile = profile ?? "";
                _ctxGame = game ?? "";
                _cur = GetScope(_ctxProfile, _ctxGame);
            }
        }

        // Profil umbenannt: alle Bereiche des alten Namens wandern unter den neuen Namen (Zaehler werden zusammengefuehrt).
        // Geloeschte Profile werden nicht angefasst; ihre Statistik bleibt waehlbar, solange Daten existieren.
        public void RenameProfile(string oldName, string newName)
        {
            lock (_lock)
            {
                foreach (Scope sc in _scopes.Values.Where(s => string.Equals(s.Profile, oldName, StringComparison.OrdinalIgnoreCase)).ToList())
                {
                    _scopes.Remove(ScopeKey(sc.Profile, sc.Game));
                    Scope dst = GetScope(newName, sc.Game);
                    dst.Ses.Merge(sc.Ses);
                    dst.All.Merge(sc.All);
                }
                if (string.Equals(_ctxProfile, oldName, StringComparison.OrdinalIgnoreCase)) _ctxProfile = newName;
                _cur = GetScope(_ctxProfile, _ctxGame);
                _dirty = true;
                _version++;
            }
        }

        // Profile bzw. Spiele (Exe), fuer die All-time-Daten vorliegen. Spiel "" (kein Spiel) wird nicht aufgefuehrt.
        public List<string> KnownProfiles()
        {
            lock (_lock)
            {
                return _scopes.Values.Where(s => !s.All.IsEmpty && s.Profile.Length > 0).Select(s => s.Profile)
                    .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
            }
        }

        public List<string> KnownGames()
        {
            lock (_lock)
            {
                return _scopes.Values.Where(s => !s.All.IsEmpty && s.Game.Length > 0).Select(s => s.Game)
                    .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
            }
        }
        #endregion

        #region Aufzeichnen
        public void RecordPress(int vkCode)
        {
            lock (_lock)
            {
                Scope sc = _cur;
                _gSes.Kb[vkCode] = _gSes.Kb.GetValueOrDefault(vkCode) + 1;
                _gAll.Kb[vkCode] = _gAll.Kb.GetValueOrDefault(vkCode) + 1;
                sc.Ses.Kb[vkCode] = sc.Ses.Kb.GetValueOrDefault(vkCode) + 1;
                sc.All.Kb[vkCode] = sc.All.Kb.GetValueOrDefault(vkCode) + 1;
                Bump(0, sc, vkCode >= 0 && vkCode < KbKeys.Length ? KbKeys[vkCode] : "k" + vkCode);
            }
        }

        private void RecordX(int dev, string id) // dev: 1 Controller, 2 Tablet
        {
            lock (_lock)
            {
                Scope sc = _cur;
                int x = dev - 1;
                _gSes.X[x][id] = _gSes.X[x].GetValueOrDefault(id) + 1;
                _gAll.X[x][id] = _gAll.X[x].GetValueOrDefault(id) + 1;
                sc.Ses.X[x][id] = sc.Ses.X[x].GetValueOrDefault(id) + 1;
                sc.All.X[x][id] = sc.All.X[x].GetValueOrDefault(id) + 1;
                Bump(dev, sc, DevChars[dev] + id);
            }
        }

        // Gemeinsame Zaehler (unter Lock): Summen, Tag, Minute, Sekunde, Spitzen-CPS.
        private void Bump(int dev, Scope sc, string key)
        {
            _dirty = true;
            _version++;

            DateTime now = DateTime.Now;
            if (now.Date != _todayDate)
            {
                _todayDate = now.Date;
                _todayKey = _todayDate.ToString("yyyy-MM-dd");
            }
            _gSes.Bump(dev, _todayKey);
            _gAll.Bump(dev, _todayKey);
            sc.Ses.Bump(dev, _todayKey);
            sc.All.Bump(dev, _todayKey);
            long ms = Environment.TickCount64;
            _gSes.Mark(key, now, _todayKey, ms);
            _gAll.Mark(key, now, _todayKey, ms);
            sc.Ses.Mark(key, now, _todayKey, ms);
            sc.All.Mark(key, now, _todayKey, ms);

            int min = Math.Max(0, (int)(now - _start).TotalMinutes);
            List<int> m = _minutes[dev];
            while (m.Count <= min) m.Add(0);
            m[min]++;

            long sec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            int slot = (int)(sec % 60);
            if (_secStamp[dev][slot] != sec) { _secStamp[dev][slot] = sec; _secCount[dev][slot] = 0; }
            _secCount[dev][slot]++;

            long t = Stopwatch.GetTimestamp();
            Window(_win, 0, t, _gSes, _gAll);
            Window(_win, dev + 1, t, _gSes, _gAll);
            Window(sc.Win, 0, t, sc.Ses, sc.All);
            Window(sc.Win, dev + 1, t, sc.Ses, sc.All);
        }

        private void Window(Queue<long>[] wins, int i, long t, Counters ses, Counters all)
        {
            Queue<long> q = wins[i];
            q.Enqueue(t);
            while (q.Count > 0 && t - q.Peek() > Stopwatch.Frequency) q.Dequeue();
            if (q.Count > ses.Peak[i]) ses.Peak[i] = q.Count;
            if (q.Count > all.Peak[i]) { all.Peak[i] = q.Count; _dirty = true; }
        }

        private static void TrimDays(Dictionary<string, long[]> days)
        {
            if (days.Count <= DayHistory) return;
            foreach (string k in days.Keys.OrderBy(s => s, StringComparer.Ordinal).Take(days.Count - DayHistory).ToList()) days.Remove(k);
        }

        // Pro Tick aufrufen: erkennt Druck-Flanken von Controller (Knoepfe, Trigger ueber Schwelle) und Stift.
        public void ObserveDevices(ControllerState c, TabletState t)
        {
            bool cc = c != null && c.Connected;
            bool[] n = _cNow;
            n[0] = cc && c.South; n[1] = cc && c.East; n[2] = cc && c.West; n[3] = cc && c.North;
            n[4] = cc && c.Up; n[5] = cc && c.Down; n[6] = cc && c.Left; n[7] = cc && c.Right;
            n[8] = cc && c.L1; n[9] = cc && c.R1;
            n[10] = cc && c.LT > ControllerState.TriggerThreshold; n[11] = cc && c.RT > ControllerState.TriggerThreshold;
            n[12] = cc && c.L3; n[13] = cc && c.R3;
            n[14] = cc && c.Start; n[15] = cc && c.Select; n[16] = cc && c.Home; n[17] = cc && c.Touchpad;
            for (int i = 0; i < n.Length; i++)
            {
                if (n[i] && !_cPrev[i]) RecordX(1, CtrlIds[i]);
                _cPrev[i] = n[i];
            }

            bool tp = t != null && t.Present;
            bool[] m = _tNow;
            m[0] = tp && t.Touching; m[1] = tp && t.Barrel; m[2] = tp && t.Barrel2; m[3] = tp && t.Eraser;
            for (int i = 0; i < m.Length; i++)
            {
                if (m[i] && !_tPrev[i]) RecordX(2, TabIds[i]);
                _tPrev[i] = m[i];
            }
        }
        #endregion

        #region Abfragen
        // Zaehlersaetze, die zum Filter passen: profile/game null = alle, game "" = kein Spiel.
        // Ohne Filter (null/null) sind das die globalen Zaehler. Aufruf nur unter Lock.
        private List<Counters> Sel(bool allTime, string profile, string game)
        {
            var l = new List<Counters>();
            if (profile == null && game == null)
            {
                l.Add(allTime ? _gAll : _gSes);
                return l;
            }
            foreach (Scope sc in _scopes.Values)
            {
                if (profile != null && !string.Equals(sc.Profile, profile, StringComparison.OrdinalIgnoreCase)) continue;
                if (game != null && !string.Equals(sc.Game, game, StringComparison.OrdinalIgnoreCase)) continue;
                l.Add(allTime ? sc.All : sc.Ses);
            }
            return l;
        }

        private static long DevSum(List<Counters> l, int dev) => l.Sum(c => dev < 0 ? c.Dev[0] + c.Dev[1] + c.Dev[2] : c.Dev[dev]);

        // Tage ueber alle passenden Zaehlersaetze zusammengefuehrt (bei einem Satz ohne Kopie).
        private static Dictionary<string, long[]> MergedDays(List<Counters> l)
        {
            if (l.Count == 1) return l[0].Days;
            var d = new Dictionary<string, long[]>();
            foreach (Counters c in l)
            {
                foreach (var kv in c.Days)
                {
                    if (!d.TryGetValue(kv.Key, out long[] v)) d[kv.Key] = v = new long[3];
                    for (int i = 0; i < 3; i++) v[i] += kv.Value[i];
                }
            }
            return d;
        }

        // All-time-Tage fuer einen Filter; die Zusammenfuehrung wird je (Version, Filter) nur einmal berechnet. Nur unter Lock.
        private Dictionary<string, long[]> DaysFor(string profile, string game)
        {
            var l = Sel(true, profile, game);
            if (l.Count == 1) return l[0].Days;
            if (_mdDays != null && _mdVer == _version && string.Equals(_mdProfile, profile, StringComparison.Ordinal)
                && string.Equals(_mdGame, game, StringComparison.Ordinal)) return _mdDays;
            _mdDays = MergedDays(l);
            _mdVer = _version;
            _mdProfile = profile;
            _mdGame = game;
            return _mdDays;
        }

        // Summiert Zaehlerlisten gleicher Schluessel (bei genau einer Quelle ohne Kopie).
        private static IEnumerable<KeyValuePair<TKey, long>> Combine<TKey>(List<Dictionary<TKey, long>> sources)
        {
            if (sources.Count == 1) return sources[0];
            var d = new Dictionary<TKey, long>();
            foreach (var src in sources)
            {
                foreach (var kv in src) d[kv.Key] = d.GetValueOrDefault(kv.Key) + kv.Value;
            }
            return d;
        }

        public long Session(int vkCode) { lock (_lock) { return _gSes.Kb.GetValueOrDefault(vkCode); } }
        public long AllTime(int vkCode) { lock (_lock) { return _gAll.Kb.GetValueOrDefault(vkCode); } }

        // Alle Tasten mit Zaehlerstand (Session oder All-time > 0).
        public IEnumerable<int> KnownKeys() { lock (_lock) { return _gAll.Kb.Keys.Union(_gSes.Kb.Keys).ToList(); } }

        // Summe fuer ein Geraet (0..2) oder alle (-1). profile/game: Filter (null = alle, game "" = kein Spiel).
        public long Total(bool allTime, int dev, string profile = null, string game = null)
        {
            lock (_lock) { return DevSum(Sel(allTime, profile, game), dev); }
        }

        public void DeviceTotals(bool allTime, long[] dst, string profile = null, string game = null)
        {
            lock (_lock)
            {
                var l = Sel(allTime, profile, game);
                for (int i = 0; i < 3; i++) dst[i] = DevSum(l, i);
            }
        }

        // Alle Eintraege (Tasten/Knoepfe) mit Zaehler > 0, absteigend sortiert. dev -1 = alle Geraete.
        public List<(StatDevice dev, string name, long count)> Items(bool allTime, int dev, Func<int, string> keyLabel, ControllerKind kind,
            string profile = null, string game = null)
        {
            var list = new List<(StatDevice dev, string name, long count)>();
            lock (_lock)
            {
                var sel = Sel(allTime, profile, game);
                if (dev < 0 || dev == 0)
                {
                    foreach (var kv in Combine(sel.Select(c => c.Kb).ToList()))
                    {
                        if (kv.Value > 0) list.Add((StatDevice.Keyboard, keyLabel(kv.Key), kv.Value));
                    }
                }
                if (dev < 0 || dev == 1)
                {
                    foreach (var kv in Combine(sel.Select(c => c.X[0]).ToList()))
                    {
                        if (kv.Value > 0) list.Add((StatDevice.Controller, ControllerLabel(kv.Key, kind), kv.Value));
                    }
                }
                if (dev < 0 || dev == 2)
                {
                    foreach (var kv in Combine(sel.Select(c => c.X[1]).ToList()))
                    {
                        if (kv.Value > 0) list.Add((StatDevice.Tablet, TabletLabel(kv.Key), kv.Value));
                    }
                }
            }
            return list.OrderByDescending(x => x.count).ToList();
        }

        // Eingaben je Stunde (0..23) und je Wochentag (Mo..So) ueber alle passenden Zaehlersaetze; dev -1 = alle Geraete.
        // Nur Daten ab v1.4.4 (aeltere Eingaben haben keine Tageszeit).
        public void Buckets(bool allTime, int dev, long[] hours, long[] wdays, string profile = null, string game = null)
        {
            Array.Clear(hours);
            Array.Clear(wdays);
            lock (_lock)
            {
                foreach (Counters c in Sel(allTime, profile, game))
                {
                    AccumBuckets(c.Hours, hours, dev);
                    AccumBuckets(c.Wdays, wdays, dev);
                }
            }
        }

        private static void AccumBuckets(Dictionary<string, long>[] src, long[] dst, int dev)
        {
            for (int i = 0; i < dst.Length && i < src.Length; i++)
            {
                if (src[i] == null) continue;
                foreach (var kv in src[i])
                {
                    if (dev < 0 || kv.Key[0] == DevChars[dev]) dst[i] += kv.Value;
                }
            }
        }

        // Haeufigste Eingaben in einer Stunde (byHour, idx 0..23) bzw. an einem Wochentag (idx 0..6 = Mo..So).
        public List<(StatDevice dev, string name, long count)> TopAt(bool allTime, bool byHour, int idx, int dev, Func<int, string> keyLabel,
            ControllerKind kind, int max, string profile = null, string game = null)
        {
            var sum = new Dictionary<string, long>();
            lock (_lock)
            {
                foreach (Counters c in Sel(allTime, profile, game))
                {
                    Dictionary<string, long>[] arr = byHour ? c.Hours : c.Wdays;
                    if (idx < 0 || idx >= arr.Length || arr[idx] == null) continue;
                    foreach (var kv in arr[idx])
                    {
                        if (dev < 0 || kv.Key[0] == DevChars[dev]) sum[kv.Key] = sum.GetValueOrDefault(kv.Key) + kv.Value;
                    }
                }
            }
            var list = new List<(StatDevice dev, string name, long count)>();
            foreach (var kv in sum.OrderByDescending(x => x.Value).Take(max))
            {
                string id = kv.Key.Substring(1);
                switch (kv.Key[0])
                {
                    case 'k':
                        if (int.TryParse(id, out int vk)) list.Add((StatDevice.Keyboard, keyLabel(vk), kv.Value));
                        break;
                    case 'c': list.Add((StatDevice.Controller, ControllerLabel(id, kind), kv.Value)); break;
                    default: list.Add((StatDevice.Tablet, TabletLabel(id), kv.Value)); break;
                }
            }
            return list;
        }

        // Laengste Serie ohne Pause (s, Pause = mehr als 3 s) sowie erste/letzte Eingabe von heute (Minute des Tages, -1 = keine).
        public (long streak, int first, int last) Records(bool allTime, string profile = null, string game = null)
        {
            lock (_lock)
            {
                string today = DateTime.Now.ToString("yyyy-MM-dd");
                long streak = 0;
                int first = -1, last = -1;
                foreach (Counters c in Sel(allTime, profile, game))
                {
                    streak = Math.Max(streak, c.Streak);
                    if (c.SpanFirst < 0 || c.SpanDay != today) continue;
                    first = first < 0 ? c.SpanFirst : Math.Min(first, c.SpanFirst);
                    last = Math.Max(last, c.SpanLast);
                }
                return (streak, first, last);
            }
        }

        // Spitzen-CPS fuer ein Geraet (0..2) oder alle (-1). Bei mehreren Bereichen der groesste Einzelwert.
        public long PeakCps(bool allTime, int dev, string profile = null, string game = null)
        {
            lock (_lock)
            {
                var l = Sel(allTime, profile, game);
                return l.Count == 0 ? 0 : l.Max(c => c.Peak[dev + 1]);
            }
        }

        // Tage mit mindestens einer Eingabe
        public int ActiveDays(int dev, string profile = null, string game = null)
        {
            lock (_lock) { return DaysFor(profile, game).Values.Count(v => Sum(v, dev) > 0); }
        }

        public long Today(int dev, string profile = null, string game = null)
        {
            lock (_lock)
            {
                string key = DateTime.Now.ToString("yyyy-MM-dd");
                long n = 0;
                foreach (Counters c in Sel(true, profile, game))
                {
                    if (c.Days.TryGetValue(key, out long[] v)) n += Sum(v, dev);
                }
                return n;
            }
        }

        public long BestDay(int dev, string profile = null, string game = null)
        {
            lock (_lock)
            {
                var d = DaysFor(profile, game);
                return d.Count == 0 ? 0 : d.Values.Max(v => Sum(v, dev));
            }
        }

        private static long Sum(long[] v, int dev) => dev < 0 ? v[0] + v[1] + v[2] : v[dev];

        // Die Live-Verlaeufe (Sekunden/Minuten) sind global und ignorieren den Profil-/Spiel-Filter.
        // Letzte Sekunden (aelteste links), je Sekunde die Anzahl; dst.Length <= 60.
        public void FillSeconds(int dev, float[] dst)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            lock (_lock)
            {
                for (int i = 0; i < dst.Length; i++)
                {
                    long sec = now - (dst.Length - 1 - i);
                    int slot = (int)(sec % 60);
                    float v = 0;
                    for (int d = 0; d < 3; d++)
                    {
                        if ((dev < 0 || dev == d) && _secStamp[d][slot] == sec) v += _secCount[d][slot];
                    }
                    dst[i] = v;
                }
            }
        }

        // Letzte Minuten der Session (aelteste links); vor dem Sessionstart 0. Global, ohne Filter.
        public void FillMinutes(int dev, float[] dst)
        {
            lock (_lock)
            {
                int cur = Math.Max(0, (int)(DateTime.Now - _start).TotalMinutes);
                for (int i = 0; i < dst.Length; i++)
                {
                    int min = cur - (dst.Length - 1 - i);
                    float v = 0;
                    if (min >= 0)
                    {
                        for (int d = 0; d < 3; d++)
                        {
                            if ((dev < 0 || dev == d) && min < _minutes[d].Count) v += _minutes[d][min];
                        }
                    }
                    dst[i] = v;
                }
            }
        }

        // Letzte Tage (aeltester links, letzter = heute).
        public void FillDays(int dev, float[] dst, string profile = null, string game = null)
        {
            DateTime today = DateTime.Now.Date;
            lock (_lock)
            {
                var days = DaysFor(profile, game);
                for (int i = 0; i < dst.Length; i++)
                {
                    string key = today.AddDays(-(dst.Length - 1 - i)).ToString("yyyy-MM-dd");
                    dst[i] = days.TryGetValue(key, out long[] v) ? Sum(v, dev) : 0;
                }
            }
        }
        #endregion

        #region Beschriftung
        public static string ControllerLabel(string id, ControllerKind kind)
        {
            bool ps = kind == ControllerKind.PlayStation;
            switch (id)
            {
                case "cross": return ps ? "Kreuz" : "A";
                case "circle": return ps ? "Kreis" : "B";
                case "square": return ps ? "Quadrat" : "X";
                case "triangle": return ps ? "Dreieck" : "Y";
                case "dpad_up": return "D-Pad Hoch";
                case "dpad_down": return "D-Pad Runter";
                case "dpad_left": return "D-Pad Links";
                case "dpad_right": return "D-Pad Rechts";
                case "l1": return ps ? "L1" : "LB";
                case "r1": return ps ? "R1" : "RB";
                case "l2": return ps ? "L2" : "LT";
                case "r2": return ps ? "R2" : "RT";
                case "l3": return ps ? "L3" : "LS";
                case "r3": return ps ? "R3" : "RS";
                case "options": return ps ? "Options" : "Menü";
                case "create": return ps ? "Create" : "Ansicht";
                case "ps": return ps ? "PS" : "Xbox";
                case "touchpad": return "Touchpad";
                default: return id;
            }
        }

        public static string TabletLabel(string id) => id switch
        {
            "touch" => "Stift-Tippen",
            "barrel" => "Stifttaste 1",
            "barrel2" => "Stifttaste 2",
            "eraser" => "Radierer",
            _ => id,
        };
        #endregion

        // Setzt global zurueck: globale Session-Zaehler und alle Profil-/Spiel-Bereiche.
        public void ResetSession()
        {
            lock (_lock)
            {
                _gSes.Clear();
                foreach (Scope sc in _scopes.Values)
                {
                    sc.Ses.Clear();
                    foreach (var q in sc.Win) q.Clear();
                }
                foreach (var m in _minutes) m.Clear();
                foreach (var a in _secCount) Array.Clear(a);
                foreach (var a in _secStamp) Array.Clear(a);
                foreach (var q in _win) q.Clear();
                _start = DateTime.Now;
                _version++;
            }
        }

        // Setzt global zurueck: globale All-time-Zaehler und alle Profil-/Spiel-Bereiche (inkl. Bereiche geloeschter Profile).
        public void ResetAllTime()
        {
            lock (_lock)
            {
                _gAll.Clear();
                _scopes.Clear();
                _cur = GetScope(_ctxProfile, _ctxGame);
                _todayDate = DateTime.MinValue;
                _todayKey = null;
                _dirty = true;
                _version++;
            }
            Save();
        }

        // Nur bei Aenderung; atomar ueber Temp-Datei + Replace.
        public void Save()
        {
            string json;
            lock (_lock)
            {
                if (!_dirty)
                {
                    return;
                }
                // Nur kurz unter Lock serialisieren; Datei-I/O laeuft ausserhalb (blockiert die Aufzeichnung nicht).
                var scopes = new Dictionary<string, ScopeFile>();
                foreach (Scope sc in _scopes.Values)
                {
                    if (sc.All.IsEmpty) continue;
                    scopes[ScopeKey(sc.Profile, sc.Game)] = new ScopeFile
                    {
                        Keyboard = sc.All.Kb,
                        Controller = sc.All.X[0],
                        Tablet = sc.All.X[1],
                        Days = sc.All.Days,
                        PeakCps = sc.All.Peak,
                        Hours = sc.All.Hours,
                        Weekdays = sc.All.Wdays,
                        Streak = sc.All.Streak,
                        SpanDay = sc.All.SpanDay,
                        SpanFirst = sc.All.SpanFirst,
                        SpanLast = sc.All.SpanLast,
                    };
                }
                json = JsonSerializer.Serialize(new StatsFile
                {
                    AllTime = _gAll.Kb,
                    Controller = _gAll.X[0],
                    Tablet = _gAll.X[1],
                    Days = _gAll.Days,
                    PeakCps = _gAll.Peak,
                    Hours = _gAll.Hours,
                    Weekdays = _gAll.Wdays,
                    Streak = _gAll.Streak,
                    SpanDay = _gAll.SpanDay,
                    SpanFirst = _gAll.SpanFirst,
                    SpanLast = _gAll.SpanLast,
                    Scopes = scopes,
                }, new JsonSerializerOptions { WriteIndented = true });
                _dirty = false;
            }

            try
            {
                Directory.CreateDirectory(AppInfo.DataDir);
                string tmp = PathOnDisk + ".tmp";
                File.WriteAllText(tmp, json);
                if (File.Exists(PathOnDisk))
                {
                    File.Replace(tmp, PathOnDisk, null);
                }
                else
                {
                    File.Move(tmp, PathOnDisk);
                }
            }
            catch
            {
                // Naechster Versuch beim naechsten Intervall.
                lock (_lock)
                {
                    _dirty = true;
                }
            }
        }
    }
}
