# Anti-Cheat-Notizen

Keine Garantie moeglich, Ziel ist minimale Beruehrung mit dem Spiel.

## Phase 0 – Audit des Bestands (Stand V1.0)

Projekt: WinForms, .NET 8 (`net8.0-windows`), Namespace/Assembly `KeyOverlay`, Settings unter `%AppData%\KeyOverlay\settings.json`.

| Fund | Ort | Bewertung |
|---|---|---|
| `GetAsyncKeyState`-Polling (alle `PollIntervalMs`, Default 4 ms) fuer alle Tasten + LMB/RMB | `OverlayForm.cs:23`, `:475`, `:518` | **Riskant** (laut Plan "standardmaessig nicht verwenden", Keylogger-typisch). Migration auf Raw Input empfohlen. |
| Raw Input Maus (`RegisterRawInputDevices`, `RIDEV_INPUTSINK`, `WM_INPUT`) | `OverlayForm.cs:234-288` | OK, bevorzugte Methode. |
| Overlay: `WS_EX_LAYERED | TOPMOST | TOOLWINDOW`, im Normalbetrieb zusaetzlich `TRANSPARENT | NOACTIVATE` (nur im Edit-Modus ohne) | `OverlayForm.cs:215-228` | OK (click-through, kein Fokusklau). Edit-Modus bewusst interaktiv. |
| `UpdateLayeredWindow`, `GetDC(NULL)` nur als Ziel-DC fuer das eigene Fenster | `OverlayForm.cs:969-1003` | OK, kein Screen-Capture (kein BitBlt/CopyFromScreen). |
| `winmm` Timer | `HighResTimer.cs` | OK, unkritisch. |
| Hooks, `SendInput`, `OpenProcess`, `Read/WriteProcessMemory`, Registry, Netzwerk, Spielpfade | – | Nicht vorhanden. |

Ergebnis: Einziger Befund ist `GetAsyncKeyState`. Alles andere entspricht dem Regelwerk.

**Entscheidung Phase 0:** `GetAsyncKeyState`-Polling bleibt vorerst bestehen (Entwickler-Entscheidung; in CS2 bisher ohne Probleme genutzt, aber weiterhin ein von Anti-Cheats nicht freigegebenes Muster). Raw-Input-Migration jederzeit nachholbar.

## Phase 1 – Basics
- Build-Nummer: `Version`/`InformationalVersion` in `KeyFraps.csproj`, gelesen ueber `AppInfo.Version` (Reflection auf die eigene Assembly). Unkritisch.
- Icon: `<ApplicationIcon>` + eingebettete `.ico` (nur Ressourcen-Zugriff auf die eigene Assembly).
- Autostart: `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` (Microsoft.Win32.Registry), nur eigener Eintrag `KeyFraps`, keine Admin-Rechte, Default aus. Keine Spiel-Registry-Eintraege.

## Phase 2 – Press-Counter
- Keine neuen Windows-APIs: Zaehlung auf der steigenden Flanke des bestehenden `GetAsyncKeyState`-Pfads (kein Auto-Repeat).
- Gespeichert werden nur aggregierte Zaehler pro VK-Code in `%AppData%\KeyFraps\stats.json` (keine Reihenfolge, kein Text). Atomar via Temp-Datei + `File.Replace`.
- Spaeter ergaenzt: Gezaehlt werden per Raw Input alle Tasten systemweit, auch bei verstecktem Overlay (seit 1.4.6). Zusaetzlich gibt es Zaehler je Taste nach Tageszeit-Stunde und Wochentag, je Profil und Spiel, sowie die Minute der ersten und letzten Eingabe des Tages.

## Phase 3 – Tastenformen
- Reine GDI+-Zeichenlogik im eigenen Overlay-Fenster (`KeyShape.cs`), keine neuen Windows-APIs.

## Phase 4 – Profile, Game-Erkennung, Ruhemodus
- Profile: eine JSON-Datei pro Profil in `%AppData%\KeyFraps\Profiles`, globale Werte in `global.json`. Nur eigene Dateien.
- Spiel-Zuordnung: nur der Exe-Name (`Path.GetFileName`). Der Datei-Dialog wird nur zur Namensermittlung genutzt, Spielordner werden nicht gelesen/durchsucht.
- Game-Erkennung (`ProcessSnapshot.cs`): `CreateToolhelp32Snapshot` + `Process32FirstW/NextW` alle 3 s, liest nur Exe-Namen. Kein `OpenProcess`, kein Handle auf Spielprozesse, keine Pfad-/Modulabfrage. Der einzige geoeffnete Handle ist der eigene Snapshot (wird mit `CloseHandle` geschlossen).
- 4.4 (Option a): Key Fraps laeuft im Tray; Ruhemodus versteckt das Overlay und stoppt den Eingabe-Timer, solange kein zugeordnetes Spiel (mit aktivierter Option) laeuft. Kein zweiter Prozess, kein Starten fremder Programme.

## Phase 5 – Eingabegeraete (Controller, Tablet)
Alles rein lesend, im eigenen Fenster, ohne Handle auf Spielprozesse und ohne Schreibzugriff auf Geraete.

| Zweck | API | Begruendung |
|---|---|---|
| Xbox-Controller | `XInputGetState` (xinput1_4.dll) | Offizielle Windows-API, nur lesen. Kein Rumble (`XInputSetState` wird nicht importiert). Getrennte Slots werden nur alle 1,5 s abgefragt. |
| PS4 / PS5 | Raw Input (`RegisterRawInputDevices`, Usage 0x01/0x04+0x05, `RIDEV_INPUTSINK`, `WM_INPUT` im Overlay-Fenster) | **Entscheidung:** Kein `Windows.Gaming.Input.RawGameController` (liefert fuer PS-Pads nur anonyme Button-/Achsen-Indizes und braucht ein WinRT-TFM) und kein `CreateFile`/`ReadFile` auf das HID-Geraet (oeffnet ein Geraete-Handle). Raw Input liefert dieselben Eingabe-Reports passiv ueber die Nachrichtenschleife; Parser lesen nur Eingabe-Bytes (DS4: Report 0x01 USB / 0x11 BT, DualSense: 0x01 USB / 0x31 BT). Keine Output-Reports. |
| Tablet / Stift | Raw Input (Usage Page 0x0D, Digitizer/Pen) + `HidP_*` (hid.dll) zum Parsen der Eingabe-Reports | Rein lesend, im eigenen Fenster. Position relativ zur Tablet-Flaeche (logische X/Y-Bereiche). `GetRawInputDeviceInfo` liefert nur Geraeteinfos/Preparsed-Data. |
| Modus-Hotkey | `RegisterHotKey` (Nachrichtenfenster `HWND_MESSAGE`) | Statt globalem Hook. |

Einschraenkungen: Laeuft Steam Input/DS4Windows, erscheint ein PS-Pad evtl. als virtueller Xbox-Controller (Typ dann manuell waehlbar). DualSense ueber Bluetooth wird nur im Standard-/Vollmodus (0x01/0x31) gelesen. Andere HID-Gamepads werden ignoriert. Tablet-Treiber (z.B. Wacom Windows-Ink-Modus) koennen Raw-HID-Pakete filtern; die Active-Area des Treibers ist per HID nicht sichtbar (Position bezieht sich auf die ganze Flaeche).
Datenschutz: keine Aufzeichnung der Reihenfolge oder der Zeitpunkte einzelner Eingaben; gespeicherte Zaehler siehe Phase 2. Ausnahme: der Admin-Modus (`admin-mode.md`), nur auf freigegebenen Rechnern und nach Bestaetigung.
