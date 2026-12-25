using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Velopack;
using Velopack.Sources;

namespace KeyFraps
{
    public enum UpdateState { NotInstalled, Idle, Checking, UpToDate, Available, Downloading, ReadyToRestart, Error }

    // Selbst-Update ueber Velopack + GitHub Releases. Alle oeffentlichen Aufrufe kommen vom UI-Thread;
    // StateChanged wird immer auf dem UI-Thread ausgeloest. Fehler fuehren nur in den Error-Zustand, nie zum Absturz.
    public sealed class UpdateService
    {
        // Bis 1.5.0 lag die Update-Quelle in ytJ0shi/KeyFraps-releases. Dort bleibt 1.5.1 als letztes Release
        // stehen, damit aeltere Versionen hierher wechseln koennen (Repo nie loeschen).
        public const string RepoUrl = "https://github.com/ytJ0shi/KeyFraps";

        private static bool? _runsInstalled;

        // true, wenn die App per Velopack-Setup installiert ist (nicht bei Dev-Build / portabler exe).
        public static bool RunsInstalled
        {
            get
            {
                if (_runsInstalled == null)
                {
                    try { _runsInstalled = CreateManager().IsInstalled; }
                    catch { _runsInstalled = false; }
                }
                return _runsInstalled.Value;
            }
        }

        private static UpdateManager CreateManager() => new UpdateManager(new GithubSource(RepoUrl, null, false));

        private readonly SynchronizationContext _ui;
        private readonly UpdateManager _mgr;
        private UpdateInfo _info;
        private bool _busy;

        public event Action StateChanged;
        // Die App soll sich nach angestossenem Update geordnet beenden (Speichern, Overlay, Mutex).
        public event Action ExitRequested;
        // Liefert true, wenn die Einstellungen beim Update-Neustart wieder geoeffnet werden sollen.
        public Func<bool> ReopenSettings { get; set; }

        public bool IsInstalled { get; }
        public string CurrentVersion => AppInfo.Version;
        public UpdateState State { get; private set; }
        public string AvailableVersion { get; private set; } = "";
        public int Progress { get; private set; }
        public string ErrorMessage { get; private set; } = "";
        // Zeitpunkt der letzten erfolgreichen Pruefung (UTC), MinValue = noch keine.
        public DateTime LastSuccessUtc { get; private set; } = DateTime.MinValue;

        public UpdateService()
        {
            _ui = SynchronizationContext.Current;
            IsInstalled = RunsInstalled;
            if (IsInstalled)
            {
                try { _mgr = CreateManager(); }
                catch { IsInstalled = false; }
            }
            State = IsInstalled ? UpdateState.Idle : UpdateState.NotInstalled;
        }

        public bool IsBusy => State == UpdateState.Checking || State == UpdateState.Downloading;

        private void SetState(UpdateState s)
        {
            State = s;
            Action h = StateChanged;
            if (h == null) return;
            if (_ui != null && SynchronizationContext.Current != _ui) _ui.Post(_ => h(), null);
            else h();
        }

        public async Task CheckAsync()
        {
            if (!IsInstalled || _busy || State == UpdateState.ReadyToRestart) return;
            _busy = true;
            SetState(UpdateState.Checking);
            try
            {
                UpdateInfo info = await _mgr.CheckForUpdatesAsync().ConfigureAwait(false);
                if (info == null)
                {
                    _info = null;
                    LastSuccessUtc = DateTime.UtcNow;
                    Log("Pruefung: aktuell");
                    SetState(UpdateState.UpToDate);
                }
                else
                {
                    _info = info;
                    AvailableVersion = info.TargetFullRelease.Version.ToString();
                    LastSuccessUtc = DateTime.UtcNow;
                    Log("Pruefung: Update " + AvailableVersion + " verfuegbar");
                    SetState(UpdateState.Available);
                }
            }
            catch (Exception ex)
            {
                Fail(ex);
            }
            finally
            {
                _busy = false;
            }
        }

        public async Task DownloadAsync()
        {
            if (!IsInstalled || _busy || _info == null) return;
            if (State == UpdateState.ReadyToRestart) return;
            _busy = true;
            Progress = 0;
            SetState(UpdateState.Downloading);
            try
            {
                int last = -1;
                await _mgr.DownloadUpdatesAsync(_info, p =>
                {
                    if (p == last) return; // nur bei Aenderung melden
                    last = p;
                    Progress = p;
                    SetState(UpdateState.Downloading);
                }).ConfigureAwait(false);
                Progress = 100;
                SetState(UpdateState.ReadyToRestart);
                Log("Download fertig");
            }
            catch (Exception ex)
            {
                Fail(ex);
            }
            finally
            {
                _busy = false;
            }
        }

        // Komfort fuer Buttons/Menue: bei Bedarf herunterladen, danach installieren und neu starten.
        public async Task InstallAsync()
        {
            if (State == UpdateState.Available) await DownloadAsync();
            if (State == UpdateState.ReadyToRestart) ApplyAndRestart();
        }

        // Startet den Updater (wartet auf das Prozessende, installiert, startet neu) und beendet die App geordnet.
        public void ApplyAndRestart()
        {
            if (!IsInstalled || _info == null || State != UpdateState.ReadyToRestart) return;
            try
            {
                // Waren die Einstellungen offen, nach dem Neustart wieder oeffnen (KeyFraps.exe --settings).
                string[] restartArgs = ReopenSettings?.Invoke() == true ? new[] { "--settings" } : null;
                _mgr.WaitExitThenApplyUpdates(_info.TargetFullRelease, false, true, restartArgs);
            }
            catch (Exception ex)
            {
                Fail(ex);
                return;
            }
            // TrayContext speichert und beendet (Overlay-Thread, Tray, Single-Instance-Mutex in Program.Main)
            ExitRequested?.Invoke();
        }

        private static readonly object LogLock = new object();

        // Kleines Diagnose-Log (update.log in AppInfo.DataDir), bei ~100 KB wird die erste Haelfte verworfen.
        private void Log(string msg)
        {
            try
            {
                lock (LogLock)
                {
                    Directory.CreateDirectory(AppInfo.DataDir);
                    string path = Path.Combine(AppInfo.DataDir, "update.log");
                    var fi = new FileInfo(path);
                    if (fi.Exists && fi.Length > 100 * 1024)
                    {
                        string[] lines = File.ReadAllLines(path);
                        File.WriteAllLines(path, lines.Skip(lines.Length / 2));
                    }
                    File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " v" + CurrentVersion + " [" + State + "] " + msg + Environment.NewLine);
                }
            }
            catch { }
        }

        private void Fail(Exception ex)
        {
            Log("Fehler: " + ex.GetType().Name + ": " + ex.Message);
            // HTTP-Status unterscheiden: 404/401/403 heisst erreichbar, aber kein Zugriff bzw. Limit.
            int? status = ex is System.Net.Http.HttpRequestException h && h.StatusCode != null ? (int)h.StatusCode : null;
            ErrorMessage = status switch
            {
                404 or 401 => $"Update-Quelle nicht gefunden (HTTP {status}).",
                403 or 429 => "GitHub-Abfragelimit erreicht – später erneut versuchen.",
                not null => $"GitHub-Fehler (HTTP {status}).",
                _ when ex is System.Net.Http.HttpRequestException || ex is TaskCanceledException || ex is System.Net.WebException
                    => "Keine Verbindung zu GitHub.",
                _ => "Update fehlgeschlagen.",
            };
            SetState(UpdateState.Error);
        }
    }
}
