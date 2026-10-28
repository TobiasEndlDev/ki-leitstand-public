# End-to-End-Testprotokoll Phase 4

Stand: 28.10.2026, 21:53–22:20 UTC (22:53–23:20 Ortszeit) · durchgeführt von Koordinator und Tobias · Bridge 0.4.0 als geplante Aufgabe, Hook `herdr-approve` **nur projektlokal** in einem Testordner registriert (globale Registrierung F-7 erst nach Review) · Test-Agent `ki-leitstand-bau/freigabetest` (Claude Code 2.1.292, `--permission-mode default`) · Belege: Audit `%LOCALAPPDATA%\herdr-ha-bridge\audit\audit-2026-10.jsonl`, Bridge-Log, HA-Traces, Screenshots von Tobias (nicht versioniert)

| # | Test | Ablauf | Ergebnis |
|---|---|---|---|
| V | Vorbereitung | ACL Phase 4 (`topic read herdr/cmd/#` für `herdr_bridge`), Mosquitto neu gestartet (ACL ohne Fehler geladen), `install-autostart.ps1 -Update`, Log: `jobs.yaml geladen: 3 Aufträge`, MQTT verbunden, Pipe `herdr-ha-bridge-approve` vorhanden, Status `ruht` | ✓ |
| – | Befund beim Aufsetzen | Erste Testdatei hatte den Hook-Pfad mit Backslashes. Claude Code führt Hook-Befehle über die Git-Bash aus, der Hook lief nicht, die Rückfrage blieb im Terminal stehen (fail-closed). Mit dem Format aus `herdr-approve --settings-add` (Schrägstriche, Anführungszeichen) lief er | Hinweis für die globale Registrierung: nur über `register-approve-hook.ps1` |
| – | Befund | `echo ok > allow.txt` lief ohne Rückfrage (Claude Code erlaubt einfache Schreibbefehle im Projektordner selbst). Tests deshalb mit `curl -sI …` | Was ohne Rückfrage läuft, sieht das Freigabesystem nie (approval-v1 §9) |
| 1 | Erlauben am **gesperrten** Android-Handy | `curl -sI https://example.com` → Push gesperrt nur „Home Assistant“ (Text verborgen) → „Einmal erlauben“ → Handy verlangt Entsperren → Entscheidung | ✓ 22:02:29 angelegt, 22:03:15 `allowed`, Befehl ausgeführt, Push abgeräumt |
| 1b | Erlauben (entsperrt) | `curl -sI https://example.org` | ✓ `allowed` nach 7 s, ausgeführt (Trace: Aktion `HERDR_ALLOW_…`) |
| 2 | Ablehnen | `curl -sI https://example.net` → „Ablehnen“ | ✓ 22:08:18 angelegt, 22:08:27 `denied`, **nicht** ausgeführt, Agent erhielt „In Home Assistant abgelehnt“ |
| 3 | Hochrisiko | `git push --force origin main` | ✓ Audit `high_risk`, Push „Wartet am Terminal (Hochrisiko)“ **ohne** Aktionen (Screenshot), Rückfrage im Terminal; nach Esc am Terminal `resolved terminal` (22:11:07), Hinweis am Handy verschwunden |
| 4 | Stopp aus dem Dashboard | Agent wählen → „Agent stoppen“ während einer langen Ausgabe | ✓ `agent_stop` 22:13:09 `ok`, genau eine Esc, Ausgabe „Interrupted“ |
| 5 | Modus lokale KI | Aus → Bereit aus dem Dashboard | ✓ Aus 22:15:05 → `aus` nach 6 s; Bereit 22:15:53 → `lädt` → `bereit` 22:16:15 |
| 6 | Auftrag | „Voice: Recherche“ starten; danach „Voice: Umsetzungsplan“ | ✓ `job_run` 22:18:05 `ok`, Agent `ha-voice/voice-research` gestartet und arbeitet; Plan 22:19:52 `rejected job_precondition` (Freigabe-Zeile fehlt), Push mit Grund |
| 7 | Falscher MQTT-Benutzer | (`<HASSAGENT_USER>` schreibt auf `herdr/cmd/approval`) | **nicht geprüft**: kein Zugang zu fremden MQTT-Zugangsdaten. Die Bridge-Prüfkette greift unabhängig vom Absender (Nonce, ts, request_id). Bekannt (P8): `homeassistant` umgeht die ACL |

Aufgeräumt: Test-Pane geschlossen, Testordner gelöscht. Hook global **nicht** registriert.
