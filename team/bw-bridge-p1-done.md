# Übergabe Bridge-Entwickler: briefing-workflow Phase 1

Stand: 03.11.2026 · Branch `bridge-dev` (nicht gepusht, nicht nach main) · Grundlage: power-v1 **v1.1** (main gemerged), cmd.schema 1.1.

## Was

- **`HerdrBridge.Rules`** (neu, reine Funktionen, keine Paketabhängigkeit, kein I/O): `PowerRules.Validate` (§3 inkl. v1.1 `unlesbar` nur mit `wach_halten`) und `PowerHold` (§7). Grund-Codes: `too_large, bad_json, not_object, extra_field, bad_version, bad_policy, bad_idle_min, bad_gruende, unknown_grund, duplicate_grund, unlesbar_needs_wach_halten, bad_gruende_count, bad_ts`. Bestehende Prüfungen nicht umgezogen; `CommandParser` ruft nur `PowerHold.TryReadMinutes`.
- **`Power/`-Modul** (`PowerService`, `PowerPlatform`): Abo `herdr/config/power` (nur bei `enabled`), `herdr/state/power` (bei Änderung + alle 60 s, retained), Discovery `sensor.pc_standby_status`, Blocker §5, Ablauf §6, Selbstprüfung §8 (Start + alle 6 h), Sperre §9. Win32 per P/Invoke: `GetLastInputInfo`, `SetSuspendState`, `AdjustTokenPrivileges`, `LockWorkStation`, `WTSQuerySessionInformation(WTSSessionInfoEx)`. `powercfg` nur mit Argument-Array, Zeitlimit 10 s, Auswertung über Hex-Werte/GUIDs.
- **`power_hold`**: Allowlist, Parser, Prozessor (`not_enabled` ohne aktivierte Funktion), Rate-Limit wie `local_ai_mode` (1/s und 1 je 30 s).
- **Konfiguration** `power:` in `bridge.example.yaml` (`enabled: false`, `suspend: false`). Platzhalter `nic_name` wird nur bei `enabled: true` geprüft.
- **Schicht 1**: `bridge/scripts/register-autologon-lock.ps1` (registriert nur mit `-Register`, `-WhatIf`, `-Unregister`). Nicht registriert.

## Tests

- Rules: 29 (Negativtests aus dem Auftrag + `unlesbar` mit `schlafen_erlaubt` abgelehnt).
- Bridge: 35 neue in `PowerTests.cs` (jede Blocker-Zeile, Ankündigung/Abbruch/Ausführung, Regelwechsel während der Ankündigung, `fehlt`/`ungueltig` → `wach_regel`, Halt, Rate-Limit, Sperre mit drei Einzel-Negativen, Selbstprüfung, Discovery, Config). Alles mit Fakes, kein echter Standby, keine echte Sperre.
- Gesamt: Rules 29/29, Bridge 845/846. **Der eine Fehler ist nicht von mir:** `JobCatalogTests.RepoCatalog_ParsesThreeVoiceJobs` liest das Repo-`jobs.yaml`, das auf main seit Commit `2bd4e14` `jobs: []` ist. Mit meinen Änderungen ist 811 + 34 = 845 grün. Außerhalb meiner Dateigrenzen, daher nicht angefasst.
- Keine bestehende Testerwartung geändert. Die Discovery-Liste in `DiscoveryTests` bleibt gleich: der neue Sensor kommt nur über `Discovery.Options.Power` (der Power-Dienst schaltet ihn im Hub ein).

## Abweichungen und Annahmen

1. **Sperre §9 nur bei `power.enabled: true`.** Ohne Abschnitt/ausgeschaltet läuft nichts (weder Standby noch Sperre). Sonst bräuchte jeder Test-Host eine Sperre.
2. **Fehlende Quelle** → Blocker: Eingabe nicht lesbar = `eingabe`; Herdr weg/kein Abgleich = `agent:unbekannt` (**nicht im Vertrag, bitte bestätigen**); Strata `unbekannt` oder TCP-Tabelle nicht lesbar = `ki_anfrage`. Folge: ist Strata dauerhaft nicht erreichbar, schläft der PC nie.
3. `freigabe_offen` zählt alle offenen normalen Freigaben (auch Leitstand-Vorschläge), keine Hochrisiko-Hinweise.
4. Nach der Veröffentlichung `standby` wird nach der Wartezeit (2 s) **erneut geprüft**; kommt in der Zeit Eingabe, Halt oder Regeländerung, wird abgebrochen. Zusätzlicher Schutz, im Vertrag nicht verlangt.
5. Nach simuliertem Standby wie nach echtem Aufwachen: `leerlauf_s` beginnt bei 0.
6. Sperre §9 „keine Eingabe seit Anmeldung“ = letzte Eingabe liegt mindestens so lange zurück wie die Anmeldung (5 s Toleranz). Sitzung/Eingabe nicht lesbar → keine Sperre.
7. `whisper_port` hat im Beispiel den Wert 10300 (Wyoming-Standard) als Beispielwert.
8. Die Auswertung läuft im festen Takt von 10 s (Regeländerung und Halt lösen sofort aus).

## Offene Punkte

- WTS-Sperrflag nur für den **entsperrten** Fall geprüft (lesend, hier: `Locked=False`, Anmeldezeit passt zur Laufzeit). Der gesperrte Fall ist nicht getestet, um keine echte Sperre auszulösen. Bitte bei der ersten echten Abnahme einmal mit gesperrter Sitzung beobachten (`sperre_nachgeholt`).
- ACL (`topic read herdr/config/#`) liegt außerhalb meiner Dateien.
- `power.suspend: true` und `enabled: true` nur schrittweise einschalten (erst simuliert beobachten).

## Antwort Admin-Frage Schicht 1

Voraussichtlich **kein Admin nötig**: gleiche Form wie `install-autostart.ps1` (eigener Benutzer, Trigger „bei Anmeldung“ mit `-User`, `RunLevel Limited`); das Skript liest nur `AutoAdminLogon`, nie das Kennwort. Nicht ausprobiert, nur über `-WhatIf` geprüft. Meldet Windows „Zugriff verweigert“, gibt das Skript einen ADMIN-SCHRITT-Hinweis aus.

## Nachtrag Durchsicht (Korrekturen)

1. `register-autologon-lock.ps1`: Systemlaufzeit jetzt aus `Win32_OperatingSystem.LastBootUpTime` (< 5 min) statt `[Environment]::TickCount64` (in Windows PowerShell 5.1 nicht vorhanden). Nicht lesbar → sperren (fail-safe, im Kommentar genannt); `AutoAdminLogon` nicht lesbar oder ≠ 1 → nicht sperren. Neuer Schalter `-Check` wertet nur den Bedingungsausdruck in `powershell.exe` aus (ohne Sperrzeile). Geprüft hier: Bedingung `False` (Laufzeit 63 min), Laufzeit-Ausdruck `< 5 min` = `False`, bei Lesefehler fällt er auf `True` (sperren).
2. `JobCatalogTests.RepoCatalog_ParsesThreeVoiceJobs` liest den alten Drei-Jobs-Katalog aus `tests/bridge/fixtures/jobs-three-voice.yaml` (Stand `2bd4e14^`); Erwartung unverändert.

## Nachtrag Review (`review/bw-p1-bridge.md`, power-v1 v1.2 gemerged)

- **M-1:** Schicht 2 sperrt bei Laufzeit < 10 min auch, wenn Sitzung oder Eingabe nicht lesbar sind (fail-safe). Ausgelassen wird nur bei `Locked: true` oder nachweislicher Eingabe seit der Anmeldung. Sperrfehler → Audit `autologon_lock` mit Outcome `error` (und `sperre_nachgeholt` bleibt `false`). Tests angepasst/ergänzt (gesperrt, Sitzung unlesbar, Eingabe unlesbar, Eingabe seit Anmeldung, Sperrfehler).
- **N-1:** Zusätzlich an `AutoAdminLogon = 1` gebunden (`IPowerSystemReader.AutoAdminLogonEnabled`, nur Registry lesen, nicht lesbar = nicht 1). Test dazu.
- **N-2:** Die Sperre läuft als erster Schritt von `ExecuteAsync`, vor Discovery und MQTT (nur bei `enabled`, v1.2 §9). Test über `StartAsync`.
- **N-3:** Selbstprüfung (`SelfCheckSafeAsync`) und Tick laufen in getrennten Fehlerbehandlungen; `_lastSelfCheck` wird immer gesetzt, Ergebnis bei Fehler `unbekannt`. Test.
- **N-4:** `powercfg` wird bei Zeitlimit und bei Beenden der Bridge beendet (`Kill` mit Fehlerbehandlung).
- **N-5:** `nic_wecken` vergleicht zeilenweise exakt (getrimmt, ohne Groß-/Kleinschreibung); Tests inkl. „Intel“ gegen „Intel(R) Ethernet“ = `warnung`. **Folge:** `power.nic_name` muss dem Zeilentext aus `powercfg /devicequery wake_armed` genau entsprechen.
- **N-6:** `PowerHold.Validate` samt Ergebnis-Typ entfernt; nur `TryReadMinutes` bleibt (Tests umgestellt).
- **N-7:** Rules-Negativtests für jedes fehlende Pflichtfeld, `gruende` als Nicht-Array und Nicht-String-Einträge; `power_hold`-Tests für Replay (`duplicate_request`), `stale_ts`, `future_ts`, retained, `topic_mismatch`; zusätzlicher Test, der das echte Repo-`jobs.yaml` lädt (aktuell leer, ohne Fehler). Der Fixture-Test bleibt.
- Tests: Rules 42/42, Bridge 857/857 (zweimal gelaufen).

## Nachtrag Herdr-Autostart

- Neu: `bridge/scripts/register-herdr-autostart.ps1` (`-Register`, `-WhatIf`, `-Unregister`; registriert nichts von selbst). Aufgabe `\ki-leitstand\herdr-autostart`, Trigger bei Anmeldung dieses Benutzers mit 10 s Verzögerung, RunLevel Limited, Zeitlimit 1 min.
- Aktion (fester Text, kein Netz): `herdr status server`; nur wenn nicht `status: running` gemeldet wird, startet `cmd.exe /c start "herdr" /min cmd.exe /k herdr` (minimiertes Fenster wie von Hand).
- Geprüft: `-WhatIf` (nichts registriert) und der Bedingungsausdruck gegen die echte Ausgabe von `herdr status server` (hier läuft Herdr: kein Start; leere Ausgabe: Start). Die Startzeile selbst wurde nicht ausgeführt.
- Annahme: Der Server meldet im Ruhezustand eine andere Zeile als `status: running` (nur die laufende Ausgabe war prüfbar). Ist `herdr` für die Aufgabe nicht im PATH, wird gestartet und das Fenster zeigt den Fehler.
- Admin: voraussichtlich nicht nötig (wie die anderen Skripte), nicht ausprobiert.
