using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace KeyFraps
{
    // Erkennt zugeordnete Spiele anhand des Exe-Namens (Toolhelp-Snapshot, kein Handle aufs Spiel).
    // Nachfahren eines laufenden Spiels (Launcher/Bootstrapper startet das eigentliche Spiel) gelten als dasselbe Spiel;
    // sie bleiben erkannt, auch wenn der Launcher sich beendet. Bei mehreren Spielen gewinnt das zuletzt gestartete.
    public sealed class GameWatcher : IDisposable
    {
        // Kindprozesse, die nie als Spiel zaehlen (ihr Unterbaum wird auch nicht verfolgt).
        private static readonly HashSet<string> IgnoredChildren = new(StringComparer.OrdinalIgnoreCase)
        {
            "conhost.exe", "WerFault.exe", "crashpad_handler.exe", "CrashReportClient.exe",
        };

        private readonly ProfileManager _profiles;
        private readonly Timer _timer = new() { Interval = 3000 };
        private readonly Dictionary<string, int> _startOrder = new(StringComparer.OrdinalIgnoreCase);
        // Uebernommene Prozesse: PID -> (Exe-Name des Prozesses, zugeordnete Spiel-Exe). Der Exe-Name schuetzt vor PID-Wiederverwendung.
        private Dictionary<uint, (string exe, string game)> _adopted = new();
        private HashSet<string> _previous = new(StringComparer.OrdinalIgnoreCase);
        // Spiele, die im letzten Poll fehlten: Anzahl aufeinanderfolgender Fehl-Polls und Zeitpunkt des ersten.
        private readonly Dictionary<string, (int count, DateTime since)> _missing = new(StringComparer.OrdinalIgnoreCase);
        private int _seq;
        private static readonly uint OwnPid = (uint)Environment.ProcessId;
        private const int MinPlausibleProcesses = 10;

        // Zugeordneter Exe-Name (nicht zwingend der Name des laufenden Prozesses).
        public string CurrentExe { get; private set; }
        public string CurrentProfile { get; private set; }

        // Argumente: Exe-Name und Profilname (beide null, wenn kein Spiel laeuft).
        public event Action<string, string> Changed;

        public GameWatcher(ProfileManager profiles)
        {
            _profiles = profiles;
            _timer.Tick += (s, e) => Poll();
        }

        public void Start()
        {
            Poll();
            _timer.Start();
        }

        public void Poll()
        {
            if (!_profiles.HasAnyGames)
            {
                _previous.Clear();
                _adopted.Clear();
                _missing.Clear();
                Update(null, null);
                return;
            }

            var assigned = new HashSet<string>(_profiles.AllAssignedGames(), StringComparer.OrdinalIgnoreCase);
            List<ProcessSnapshot.Entry> entries = ProcessSnapshot.TryEntries();
            // Fehlgeschlagener oder unplausibler Snapshot (leer, zu klein, eigener Prozess fehlt): alten Zustand beibehalten.
            // Sonst wuerde das Spiel faelschlich als beendet gelten (-> Ruhemodus, Profilwechsel).
            if (entries == null || entries.Count < MinPlausibleProcesses || !entries.Any(e => e.Pid == OwnPid))
            {
                return;
            }

            var children = new Dictionary<uint, List<ProcessSnapshot.Entry>>();
            foreach (ProcessSnapshot.Entry e in entries)
            {
                if (!children.TryGetValue(e.ParentPid, out var list)) children[e.ParentPid] = list = new List<ProcessSnapshot.Entry>();
                list.Add(e);
            }

            // Startpunkte: Prozesse mit zugeordnetem Namen sowie bereits uebernommene, noch lebende Prozesse.
            var adopted = new Dictionary<uint, (string exe, string game)>();
            var queue = new Queue<uint>();
            foreach (ProcessSnapshot.Entry e in entries)
            {
                if (e.Pid != 0 && assigned.Contains(e.ExeName) && adopted.TryAdd(e.Pid, (e.ExeName, e.ExeName))) queue.Enqueue(e.Pid);
            }
            foreach (ProcessSnapshot.Entry e in entries)
            {
                if (_adopted.TryGetValue(e.Pid, out var old) && string.Equals(old.exe, e.ExeName, StringComparison.OrdinalIgnoreCase)
                    && assigned.Contains(old.game) && adopted.TryAdd(e.Pid, old))
                {
                    queue.Enqueue(e.Pid);
                }
            }

            // Nachfahren per Eltern-PID-Kette uebernehmen (jeden Poll neu).
            while (queue.Count > 0)
            {
                uint pid = queue.Dequeue();
                if (!children.TryGetValue(pid, out var kids)) continue;
                string game = adopted[pid].game;
                foreach (ProcessSnapshot.Entry k in kids)
                {
                    if (k.Pid == 0 || k.Pid == pid || IgnoredChildren.Contains(k.ExeName)) continue;
                    if (adopted.TryAdd(k.Pid, (k.ExeName, game))) queue.Enqueue(k.Pid);
                }
            }

            var running = new HashSet<string>(adopted.Values.Select(v => v.game), StringComparer.OrdinalIgnoreCase);

            // Entprellen: Ein Spiel zaehlt erst als beendet, wenn es in 2 aufeinanderfolgenden Polls (und >= 2 s) fehlt.
            // Start wird sofort erkannt. Bis dahin bleiben auch die uebernommenen Prozesse des Spiels erhalten.
            DateTime now = DateTime.UtcNow;
            foreach (string game in _previous)
            {
                if (running.Contains(game) || !assigned.Contains(game))
                {
                    _missing.Remove(game); // wieder da bzw. Zuordnung entfernt (dann sofort beendet)
                    continue;
                }
                (int count, DateTime since) m = _missing.TryGetValue(game, out var old) ? (old.count + 1, old.since) : (1, now);
                _missing[game] = m;
                if (m.count >= 2 && now - m.since >= TimeSpan.FromSeconds(2))
                {
                    _missing.Remove(game); // wirklich beendet
                    continue;
                }
                running.Add(game);
                foreach (var kv in _adopted)
                {
                    if (string.Equals(kv.Value.game, game, StringComparison.OrdinalIgnoreCase)) adopted.TryAdd(kv.Key, kv.Value);
                }
            }
            foreach (string game in _missing.Keys.Where(g => !running.Contains(g)).ToList()) _missing.Remove(game);
            _adopted = adopted;

            foreach (string exe in running)
            {
                if (!_previous.Contains(exe))
                {
                    _startOrder[exe] = ++_seq;
                }
            }
            _previous = running;

            string best = running.OrderByDescending(e => _startOrder.GetValueOrDefault(e)).FirstOrDefault();
            Update(best, best == null ? null : _profiles.ProfileForGame(best));
        }

        private void Update(string exe, string profile)
        {
            if (string.Equals(exe, CurrentExe, StringComparison.OrdinalIgnoreCase) && profile == CurrentProfile)
            {
                return;
            }
            CurrentExe = exe;
            CurrentProfile = profile;
            Changed?.Invoke(exe, profile);
        }

        public void Dispose() => _timer.Dispose();
    }
}
