# Admin-Modus

Protokolliert 2-5 Minuten lang lokal alle Eingaben (inkl. Tastatur), Fensterpositionen/-groessen, Konfiguration und FPS/Frame-Zeiten.
Nur auf freigegebenen Rechnern aktiv. Es wird nichts hochgeladen. Ausgabe: `%AppData%\KeyFraps\admin-logs\<yyyyMMdd-HHmmss>\`
(`events.log`, `config.json`, `config-changes.jsonl`, `system.txt`, `summary.txt`). Grenze ca. 200 MB pro Sitzung.

## Rechner freischalten (Enrollment)

1. Auf dem Zielrechner `KeyFraps.exe --machine-hash` ausfuehren (cmd, PowerShell oder Verknuepfung mit Argument).
   Der Hash wird in die Zwischenablage kopiert, in einem Dialog gezeigt und (aus einer Konsole gestartet) dort ausgegeben.
2. Hash in `AdminMode.cs` im Array `AuthorizedHashes` eintragen.
3. Neu bauen und verteilen. Der Admin-Modus erscheint nur, wenn der Hash des Rechners in der Liste steht.

Der Hash ist SHA-256 ueber Pfeffer + MachineGuid + CPU-Name + Volume-Seriennummer des Systemlaufwerks. Die rohe ID wird nie gespeichert.

## Sicherheitsgrenzen

- Das Gate ist rein clientseitig: es haelt Gelegenheitsnutzer fern, schuetzt aber nicht gegen Binaer-Patching.
- Die Logs enthalten Tastatureingaben, also ggf. Passwoerter. Nach Gebrauch loeschen und nicht teilen.
- Vor dem Start kein Spiel laufen lassen (Anti-Cheat); der Start wird bei erkanntem Spiel verweigert.
