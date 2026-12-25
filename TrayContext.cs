using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Threading;
using System.Windows.Forms;
using KeyFraps.Ui;

namespace KeyFraps
{
    // Haelt Overlay + Settings-Fenster am Leben und stellt ein Tray-Icon
    // mit Kontextmenue bereit (das Overlay selbst hat keine Titelleiste/Taskbar-Eintrag).
    public sealed class TrayContext : ApplicationContext
    {
        private readonly GlobalSettings _global;
        private readonly ProfileManager _profiles;
        private readonly GameWatcher _watcher;
        private readonly AppSettings _settings;
        private string _profileBeforeGame;
        private readonly OverlayForm _overlay;
        private readonly InputHub _input = new();
        private readonly HotkeyWindow _hotkey = new();
        private readonly ToolStripMenuItem[] _modeItems = new ToolStripMenuItem[3];
        private readonly NotifyIcon _tray;
        private readonly PressStatsService _stats;
        private readonly System.Windows.Forms.Timer _statsSaveTimer;
        private SettingsForm _settingsForm;
        private readonly SynchronizationContext _uiContext;
        private bool _exiting;
        private UpdateService _updates;
        private System.Windows.Forms.Timer _updateTimer;
        private ToolStripMenuItem _updateItem;
        private string _announcedVersion;
        private bool _updateBalloon;
        private int _updateRetry;
        private bool _promptOpen;
        private Form _promptForm; // offener Update-Hinweis (zum Nach-vorn-Holen)
        private static readonly TimeSpan[] RetryDelays = { TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(10) };
        private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(6);

        public TrayContext()
        {
            bool existingUser = GlobalSettings.ExistsOnDisk;
            _global = GlobalSettings.Load();
            PrepareChangelog(existingUser);
            _profiles = new ProfileManager(_global);
            _settings = _profiles.Settings;
            StartupService.Apply(_global.StartWithWindows);
            StartupService.ApplyStartMenu(_global.ShowInStartMenu);
            _stats = new PressStatsService();
            _stats.SetContext(_profiles.ActiveName, null);
            _profiles.Renamed += (o, n) =>
            {
                _stats.RenameProfile(o, n);
                // Umbenanntes Desktop-Profil ist keine Aenderung der Auswahl: gemerkten Stand mitziehen, sonst wuerde
                // die naechste Einstellungsaenderung ein manuell gewaehltes Profil ueberschreiben.
                if (string.Equals(_desktopApplied.Item2, o, StringComparison.OrdinalIgnoreCase)) _desktopApplied.Item2 = n;
            };
            _profiles.ProfileChanged += (s, e) => _stats.SetContext(_profiles.ActiveName, _watcher?.CurrentExe);
            _statsSaveTimer = new System.Windows.Forms.Timer { Interval = 45_000 };
            _statsSaveTimer.Tick += (s, e) => _stats.Save();
            _statsSaveTimer.Start();
            // Overlay auf eigenem Thread (eigene Message-Loop), damit Tray/Settings nie von Poll-/Render-Ticks gebremst werden.
            // UI-Kontext explizit sicherstellen: InputHub.ModeChanged und das Speichern aus dem Edit-Modus kehren hierhin zurueck.
            if (SynchronizationContext.Current is not WindowsFormsSynchronizationContext)
            {
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            }
            _uiContext = SynchronizationContext.Current;
            _input.CaptureUiContext();
            _overlay = OverlayForm.StartOnOwnThread(_settings, _stats, _input, _uiContext);
            ApplyStreakMode();

            _tray = new NotifyIcon
            {
                Icon = AppInfo.LoadIcon() ?? CreateTrayIcon(),
                Visible = true,
                Text = $"KeyFraps {AppInfo.Version}",
            };

            var menu = new ContextMenuStrip();
            menu.Items.Add("Einstellungen\u2026", null, (s, e) => OpenSettings());
            menu.Items.Add(new ToolStripSeparator());
            string[] modeNames = { "Tastatur / Maus", "Controller", "Tablet" };
            for (int i = 0; i < 3; i++)
            {
                InputMode mode = (InputMode)i;
                _modeItems[i] = new ToolStripMenuItem("Modus: " + modeNames[i], null, (s, e) => SetModeFromUser(mode));
                menu.Items.Add(_modeItems[i]);
            }
            menu.Items.Add(new ToolStripSeparator());
            _updateItem = new ToolStripMenuItem("Update installieren") { Visible = false };
            _updateItem.Click += async (s, e) => await _updates.InstallAsync();
            menu.Items.Add(_updateItem);
            menu.Items.Add("Beenden", null, (s, e) => ExitApp());
            _tray.ContextMenuStrip = menu;
            _tray.DoubleClick += (s, e) => OpenSettings();
            _tray.BalloonTipClicked += (s, e) =>
            {
                if (_updateBalloon) OpenSettings();
                _updateBalloon = false;
            };

            // Updates: erste Pruefung ~5 s nach dem Start, bei Fehlern Wiederholung mit Backoff, danach alle 6 h.
            _updates = new UpdateService();
            _updates.StateChanged += OnUpdateStateChanged;
            _updates.ExitRequested += ExitApp; // Speichern, Overlay beenden, Mutex freigeben (Program.Main)
            _updates.ReopenSettings = () => _settingsForm != null && !_settingsForm.IsDisposed;
            if (_updates.IsInstalled)
            {
                _updateTimer = new System.Windows.Forms.Timer { Interval = 5000 };
                _updateTimer.Tick += async (s, e) =>
                {
                    _updateTimer.Stop();
                    UpdateState before = _updates.State;
                    if (before != UpdateState.Available && before != UpdateState.ReadyToRestart && !_updates.IsBusy)
                        await _updates.CheckAsync();
                    if (_exiting) return;
                    TimeSpan next = CheckInterval;
                    if (_updates.State == UpdateState.Error)
                        next = _updateRetry < RetryDelays.Length ? RetryDelays[_updateRetry++] : CheckInterval;
                    else
                        _updateRetry = 0;
                    _updateTimer.Interval = (int)next.TotalMilliseconds;
                    _updateTimer.Start();
                };
                _updateTimer.Start();
            }

            // Overlay wurde (z.B. per Alt+F4 im Edit-Modus) auf seinem Thread geschlossen -> App auf dem UI-Thread beenden.
            _overlay.FormClosed += (s, e) => _uiContext.Post(_ => ExitApp(), null);

            _input.ModeChanged += (s, e) =>
            {
                UpdateModeMenu();
                if (AdminMode.IsRunning) AdminMode.Log("mode", "Modus: " + _input.Mode);
            };
            UpdateModeMenu();
            _hotkey.Pressed += () => SetModeFromUser(_input.Mode == InputMode.Tablet ? InputMode.KeyboardMouse : (InputMode)((int)_input.Mode + 1));
            _hotkey.Set(_global.ModeHotkeyModifiers, _global.ModeHotkeyVk);

            _watcher = new GameWatcher(_profiles);
            _watcher.Changed += OnGameChanged;
            _watcher.Start();
            SetupAdminMode();
            ApplyDesktopProfile(true); // Start ohne laufendes Spiel: Poll meldet nichts -> Desktop-Profil hier aktivieren
            ApplyIdleState();

            if (Array.IndexOf(Environment.GetCommandLineArgs(), "--settings") >= 0)
            {
                OpenSettings(); // Komfort: Einstellungen direkt oeffnen (KeyFraps.exe --settings)
            }

            _tray.ShowBalloonTip(3000, $"KeyFraps {AppInfo.Version} laeuft",
                "Rechtsklick auf dieses Tray-Icon \u2192 Einstellungen.", ToolTipIcon.Info);
        }

        // Admin-Modus: Konfig-Schnappschuss, Tray-Tooltip, Aenderungs-Protokoll (entprellt). Alles No-op, wenn nicht aktiv.
        private System.Windows.Forms.Timer _adminCfgTimer;

        private void SetupAdminMode()
        {
            AdminMode.GameRunningProbe = () => _watcher.CurrentExe != null;
            AdminMode.ConfigProvider = () => new { Global = _global, Settings = _settings, ActiveProfile = _profiles.ActiveName };
            AdminMode.StateChanged += () =>
            {
                // Kann von beliebigem Thread kommen (Stop): Tray-Zugriff auf den UI-Thread holen.
                _uiContext.Post(_ =>
                {
                    if (_exiting) return;
                    try
                    {
                        _tray.Text = AdminMode.IsRunning
                            ? $"KeyFraps (Admin-Modus, noch {AdminMode.RemainingTime:mm\\:ss})"
                            : $"KeyFraps {AppInfo.Version}";
                    }
                    catch { }
                }, null);
            };
            _adminCfgTimer = new System.Windows.Forms.Timer { Interval = 600 };
            _adminCfgTimer.Tick += (s, e) =>
            {
                _adminCfgTimer.Stop();
                if (AdminMode.IsRunning)
                    AdminMode.LogConfig(new { Global = _global, Settings = _settings, ActiveProfile = _profiles.ActiveName }, "einstellung geaendert");
            };
            _settings.Changed += (s, e) =>
            {
                if (!AdminMode.IsRunning) return;
                // Changed kann auf dem Overlay-Thread feuern (Edit-Modus): Timer lebt auf dem UI-Thread.
                _uiContext.Post(_ => { _adminCfgTimer.Stop(); _adminCfgTimer.Start(); }, null);
            };
        }

        private void OnUpdateStateChanged()
        {
            if (_exiting) return;
            UpdateState st = _updates.State;
            if (AdminMode.IsRunning) AdminMode.Log("update", "Update-Status: " + st + (_updates.AvailableVersion != null ? " " + _updates.AvailableVersion : ""));
            bool offer = st == UpdateState.Available || st == UpdateState.Downloading || st == UpdateState.ReadyToRestart;
            _updateItem.Visible = offer;
            _updateItem.Enabled = st != UpdateState.Downloading;
            _updateItem.Text = $"Update installieren ({_updates.AvailableVersion})";

            if (st == UpdateState.Available && _announcedVersion != _updates.AvailableVersion)
            {
                _announcedVersion = _updates.AvailableVersion;
                _updateBalloon = true;
                _tray.ShowBalloonTip(5000, "KeyFraps Update",
                    $"KeyFraps {_updates.AvailableVersion} ist verfügbar – in den Einstellungen installieren.", ToolTipIcon.Info);
                if (!_promptOpen) _uiContext.Post(_ => ShowUpdatePrompt(), null);
            }
        }

        // Eigener Dialog zusaetzlich zum Balloon (Windows unterdrueckt Balloons oft); nicht topmost, mit Taskbar-Eintrag.
        private async void ShowUpdatePrompt()
        {
            if (_exiting || _promptOpen || _updates.State != UpdateState.Available) return;
            _promptOpen = true;
            try
            {
                // Offene Einstellungen als Besitzer: sonst landet der modale Hinweis dahinter und blockiert sie (Deadlock).
                Form owner = _settingsForm != null && !_settingsForm.IsDisposed ? _settingsForm : null;
                if (owner != null && owner.WindowState == FormWindowState.Minimized) owner.WindowState = FormWindowState.Normal;
                bool yes = DarkDialog.Ask(owner, "Update verfügbar",
                    $"KeyFraps {_updates.AvailableVersion} ist verfügbar (installiert: {_updates.CurrentVersion}). Jetzt herunterladen und neu starten?",
                    "Jetzt installieren", "Später", f => _promptForm = f);
                if (yes && !_exiting) await _updates.InstallAsync();
            }
            finally { _promptOpen = false; _promptForm = null; }
        }

        private void SetModeFromUser(InputMode mode)
        {
            _settings.InputMode = mode; // gilt auch als gespeicherter (Start-)Modus des Profils
            _input.SetMode(mode);
            _settings.Save();
        }

        private void UpdateModeMenu()
        {
            for (int i = 0; i < 3; i++)
            {
                _modeItems[i].Checked = (int)_input.Mode == i;
            }
        }

        private void OnGameChanged(string exe, string profile)
        {
            if (AdminMode.IsRunning) AdminMode.Log("game", "Spiel: " + (exe ?? "(keins)") + ", Profil: " + (profile ?? "-"));
            _stats.SetContext(_profiles.ActiveName, exe); // Statistik: Eingaben ab jetzt diesem Spiel zuordnen (ein Profilwechsel unten setzt den Kontext erneut)
            if (_global.AutoloadProfiles)
            {
                if (exe != null)
                {
                    _profileBeforeGame ??= _profiles.ActiveName;
                    _profiles.Activate(profile);
                }
                else if (DesktopProfileName() != null)
                {
                    // Kein Spiel mehr (Prozess-basiert, entprellt in GameWatcher): Desktop-Profil statt des vorherigen.
                    _profiles.Activate(DesktopProfileName());
                    _profileBeforeGame = null;
                }
                else if (_profileBeforeGame != null)
                {
                    _profiles.Activate(_profiles.Exists(_profileBeforeGame) ? _profileBeforeGame : ProfileManager.DefaultName);
                    _profileBeforeGame = null;
                }
            }
            else
            {
                _profileBeforeGame = null;
            }
            ApplyIdleState();
        }

        // Gewaehltes Desktop-Profil, wenn aktiv (Autoload an) und noch vorhanden, sonst null.
        private string DesktopProfileName()
        {
            string d = _global.DesktopProfile;
            return _global.AutoloadProfiles && !string.IsNullOrEmpty(d) && _profiles.Exists(d) ? d : null;
        }

        private (bool, string) _desktopApplied;

        // Desktop-Profil aktivieren, wenn kein Spiel laeuft. Ohne force nur, wenn sich Autoload/Desktop-Profil
        // seit dem letzten Aufruf geaendert haben (sonst wuerde jede andere Einstellung ein manuell gewaehltes Profil zuruecksetzen).
        private void ApplyDesktopProfile(bool force)
        {
            var key = (_global.AutoloadProfiles, _global.DesktopProfile);
            if (!force && key == _desktopApplied) return;
            _desktopApplied = key;
            string d = DesktopProfileName();
            if (d != null && _watcher.CurrentExe == null) _profiles.Activate(d);
        }

        // Ruhemodus: Overlay nur anzeigen, wenn ein Spiel laeuft, dessen Profil "mit Spiel starten" aktiv hat.
        // Solange das Settings-Fenster offen ist, bleibt das Overlay sichtbar (Layout-Bearbeitung).
        private void ApplyIdleState()
        {
            bool settingsOpen = _settingsForm != null && !_settingsForm.IsDisposed;
            bool show = !_global.IdleMode || settingsOpen
                || (_watcher.CurrentExe != null && _profiles.AutoStartFor(_watcher.CurrentProfile));
            _overlay.SetActive(show);
        }

        // Ohne installiertes Streak gilt der Modus als aus.
        private void ApplyStreakMode() => _overlay.SetStreakMode(_global.StreakMode && StreakDetection.IsInstalled);

        // Changelog nach einem Update: beim naechsten Oeffnen der Einstellungen einmalig anzeigen.
        private string _pendingChangelog;

        private void PrepareChangelog(bool existingUser)
        {
            // Bestandsnutzer ohne gespeicherten Stand kommen von 1.4.5 (letzte Version vor dem Changelog).
            string seen = _global.LastSeenVersion ?? (existingUser ? "1.4.5" : null);
            if (seen == null)
            {
                _global.LastSeenVersion = AppInfo.Version; // Neuinstallation: nichts anzeigen
                _global.Save();
                return;
            }
            if (seen == AppInfo.Version) return;
            var entries = AppInfo.ChangelogSince(seen);
            if (entries.Count == 0)
            {
                _global.LastSeenVersion = AppInfo.Version;
                _global.Save();
                return;
            }
            var sb = new System.Text.StringBuilder();
            foreach (var (version, items) in entries)
            {
                if (entries.Count > 1) sb.Append(sb.Length > 0 ? "\n" : "").Append("Version ").Append(version).Append('\n');
                foreach (string it in items) sb.Append("•  ").Append(it).Append('\n');
            }
            _pendingChangelog = sb.ToString().TrimEnd();
        }

        private void ShowPendingChangelog()
        {
            if (_pendingChangelog == null) return;
            string text = _pendingChangelog;
            _pendingChangelog = null;
            _global.LastSeenVersion = AppInfo.Version;
            _global.Save();
            _uiContext.Post(_ =>
            {
                if (_settingsForm != null && !_settingsForm.IsDisposed && !_exiting)
                    DarkDialog.Info(_settingsForm, "Neu in KeyFraps " + AppInfo.Version, text);
            }, null);
        }

        private void OpenSettings()
        {
            // Beim Oeffnen der Einstellungen nachpruefen, wenn die letzte erfolgreiche Pruefung > 1 h her ist.
            if (_updates.IsInstalled && !_updates.IsBusy && _updates.State != UpdateState.Available && _updates.State != UpdateState.ReadyToRestart
                && DateTime.UtcNow - _updates.LastSuccessUtc > TimeSpan.FromHours(1))
                _ = _updates.CheckAsync();
            // Update-Hinweis ist modal: statt Einstellungen (die er ohnehin sperren wuerde) ihn nach vorn holen.
            if (_promptOpen && _promptForm != null && !_promptForm.IsDisposed)
            {
                // TopMost-Toggle hebt ihn sicher ueber alle Fenster (auch ein topmost Settings-Fenster); danach wieder der
                // vorige Zustand (gehoert er zu offenen Einstellungen, ist er bereits topmost und muss es bleiben).
                bool wasTopMost = _promptForm.TopMost;
                _promptForm.TopMost = true;
                if (!wasTopMost) _promptForm.TopMost = false;
                _promptForm.Activate();
                return;
            }
            if (_settingsForm == null || _settingsForm.IsDisposed)
            {
                StreakDetection.Refresh(); // Streak inzwischen (de)installiert?
                ApplyStreakMode();
                _settingsForm = new SettingsForm(_settings, _overlay, _stats, _profiles, _global, _input, _hotkey, _updates, () => { _watcher.Poll(); ApplyDesktopProfile(false); ApplyIdleState(); ApplyStreakMode(); });
                _settingsForm.FormClosed += (s, e) =>
                {
                    if (AdminMode.IsRunning && s is Form sf) AdminMode.LogWindow("settings", sf.Bounds, sf.DeviceDpi, "close");
                    _settingsForm = null;
                    ApplyIdleState();
                };
                // Admin-Modus: Fensterereignisse des Settings-Fensters (billig, wenn aus).
                _settingsForm.Move += (s, e) => { if (AdminMode.IsRunning && s is Form sf) AdminMode.LogWindow("settings", sf.Bounds, sf.DeviceDpi, "move"); };
                _settingsForm.Resize += (s, e) => { if (AdminMode.IsRunning && s is Form sf) AdminMode.LogWindow("settings", sf.Bounds, sf.DeviceDpi, "resize"); };
                _settingsForm.DpiChanged += (s, e) => { if (AdminMode.IsRunning && s is Form sf) AdminMode.LogWindow("settings", sf.Bounds, sf.DeviceDpi, "dpi"); };
                _settingsForm.Show();
                ApplyIdleState();
                ShowPendingChangelog();
            }
            else
            {
                _settingsForm.Activate();
            }
        }

        private void ExitApp()
        {
            if (_exiting)
            {
                return; // z.B. FormClosed des Overlays nach dem eigenen Shutdown
            }
            _exiting = true;
            if (AdminMode.IsRunning) AdminMode.Stop();
            _adminCfgTimer?.Stop();
            _settings.Save();
            _statsSaveTimer.Stop();
            _updateTimer?.Stop();
            _watcher.Dispose();
            _hotkey.Dispose();
            _stats.Save();
            _tray.Visible = false;
            _tray.Dispose();
            _overlay.Shutdown(); // Close auf dem Overlay-Thread + kurzes Warten auf dessen Ende
            Application.ExitThread();
        }

        private static Icon CreateTrayIcon()
        {
            using var bmp = new Bitmap(32, 32);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using var brush = new SolidBrush(Color.FromArgb(255, 60, 200, 90));
                g.FillEllipse(brush, 2, 2, 28, 28);
                using var pen = new Pen(Color.White, 2f);
                g.DrawLine(pen, 16, 6, 16, 26);
                g.DrawLine(pen, 6, 16, 26, 16);
            }
            IntPtr hIcon = bmp.GetHicon();
            return Icon.FromHandle(hIcon);
        }
    }
}
