# Übergabe Bridge-Entwickler – Phase 4

Von: Bridge-Entwickler (P3) · Stand: 28.10.2026 · Branch `bridge-dev` (nicht gepusht, nicht gemergt) · main gemergt (Verträge v1.1.1)

Kurz: Rückkanal umgesetzt nach `approval-v1.md` v1.0, `cmd.schema.json` v1.0, `mqtt-v1.md` v1.1.1 (§14 inkl. Nachtrag §14.6), `jobs.yaml` v1. Neuer Hook `herdr-approve`. `dotnet build` 0 Warnungen/0 Fehler, `dotnet test` **438/438** grün (3 Läufe stabil). Live geprüft in eigener Herdr-Test-Session `p4probe` (danach gelöscht): Auftrag, Stopp, Hook allow/deny/keine Ausgabe mit Claude Code 2.1.292. Die laufende Bridge (Aufgabe `\ki-leitstand\herdr-ha-bridge`) und `%USERPROFILE%\.claude\settings.json` wurden **nicht** angefasst. Zwei neue Herdr-/Claude-Befunde und Fragen in `team/bridge-phase4-questions.md` – bitte vor dem Update lesen (Q-1 betrifft die Voice-Aufträge direkt).

---

## 1. Struktur

```
bridge/
  HerdrBridge.slnx                     + 2 Projekte
  bridge.example.yaml                  + strata.preset/start_timeout_s, jobs.path, audit.directory
  scripts/install-autostart.ps1        + -Update (stoppen → Bridge+Hook veröffentlichen → starten), veröffentlicht Hook
  scripts/register-approve-hook.ps1    NEU, nicht ausgeführt (+ -Unregister)
  src/HerdrBridge.Approval/            NEU, gemeinsame Bibliothek Bridge + Hook
    RiskClassifier.cs, ShellLexer.cs   Hochrisiko-Liste §5 (deterministisch)
    ApprovalProtocol.cs                Pipe-Protokoll §3, Kürzung tool_input, summary §7
    ForeignText.cs                     (aus HerdrBridge/Core verschoben, Namespace gleich)
  src/HerdrApprove/                    NEU, herdr-approve.exe (Hook) + Hilfsmodus --settings-add/--settings-remove
  src/HerdrBridge/  (Version 0.4.0)
    Commands/   CommandParser (Schema handgeschrieben, kein Paket), CommandProcessor (Prüfkette), Limits, DryRunCommandFeeder
    Approvals/  ApprovalStore (Freigaben, Nonce, Grenzen, Hinweise), ApprovalService (Named Pipe mit ACL, Frist, Ereignisse)
    Jobs/       JobCatalog (jobs.yaml), JobService (job_run, herdr/state/jobs)
    Audit/      JsonlAuditLog (§8)
    Strata/     StrataControl (local_ai_mode), Evaluator: Status `ruht`, Feld `mode`
    Herdr/      HerdrMethods: Allowlist + Argumentprüfung (§14.5); HerdrClient: 4 schreibende Methoden
    Mqtt/       Discovery (+6 Entities, Attribute §14.6), BridgeHub (retained approvals/jobs, Discovery bei Optionsänderung, clock_skew_s)
tests/bridge/HerdrBridge.Tests/        + CommandTests (Matrix), HookTests, RiskClassifierTests, Phase4UnitTests, Fakes/Phase4Harness
```

Pakete: keine neuen (Schema-Prüfung handgeschrieben mit Tests; `System.IO.Pipes.AccessControl` ist Teil von .NET).

Laufzeit-Orte: Hook `%LOCALAPPDATA%\herdr-ha-bridge\hook\herdr-approve.exe`, Audit `%LOCALAPPDATA%\herdr-ha-bridge\audit\audit-JJJJ-MM.jsonl`, Katalog laut `jobs.path` (leer → `%APPDATA%\herdr-ha-bridge\jobs.yaml`).

## 2. Umsetzung je Punkt

1. **Kommandos** auf `herdr/cmd/+`: kaputtes JSON (`bad_json`, nur Audit) → Schema (unbekannte Aktion `unknown_action`, zu lange Felder/Zusatzfelder `schema`) → Topic = action (`topic_mismatch`) → retained → verworfen (`schema`, detail `retained`) → `ts` (> 300 s `stale_ts`, > 60 s Zukunft `future_ts`) → `request_id` (24 h, `duplicate_request`) → aktionsspezifisch → Rate-Limit → Ausführung. Antwort `herdr/cmd_result/<request_id>` (nicht retained, `$defs.cmd_result`); ohne gültige request_id nur Audit. Begrenzte Warteschlange (100), 4 Arbeiter, damit ein laufender Auftrag Freigaben nicht blockiert.
2. **`agent_stop`**: Agent-ID → Pane aus dem aktuellen Stand, genau `agent.send_keys {keys:["esc"]}`. Unbekannt → `unknown_target`; Herdr meldet `agent_not_found` → `target_not_running`; Herdr offline → `herdr_unavailable`.
3. **`job_run`**: frischer `session.snapshot`; Workspace = Label genau einmal, Arbeitsordner existiert, `requires` (Datei unter workdir, kein `..`, Zeile beginnt **genau** mit marker, ≤ 1 MB), Agent mit `agent_name` läuft schon → `job_precondition` (mit detail). Parameter → `unknown_param`. Ablauf: `pane.split {workspace_id, direction:"right", focus:false, cwd:workdir}` → `agent.start {name, kind, pane_id, args:["--permission-mode", mode], timeout_ms:60000}` → `agent.get` bis idle/done (≤ 60 s; blocked → Prompt **nicht** senden, `error`) → `agent.prompt {target, text}` unverändert. `existing_agent` nur bei idle/done. `herdr/state/jobs` (retained, alle 30 s und nach jedem Auftrag, nur bei Änderung), `reason` `job_precondition` | `herdr_unavailable` | null. Katalog wird bei Dateiänderung neu gelesen.
4. **`local_ai_mode`**: `strata.cmd` voller Pfad, Argument-Array (`launch --preset "IQ2_XS 64K" --yes --no-tui` bzw. `launch --stop --preset "IQ2_XS 64K"`), Ausgabe gelesen und verworfen. Exit ≠ 0/Timeout → `strata_cli_failed`. Danach sofort neue Strata-Abfrage. `mode` in `herdr/state/local_ai` aus `strata launch --status` (Lauf vorhanden → `bereit`, keiner → `aus`, unbekannt → `null`) – übersteht Bridge-Neustarts. Status **`ruht`**: `/health.loaded=false` und alle `running[].state=ready`; `lädt` nur bei `running[].state≠ready`.
5. **Freigaben**: Named Pipe `\\.\pipe\herdr-ha-bridge-approve`, ACL geschützt, nur aktueller Benutzer (Eigentümer + einzige Regel; Test liest die ACL zurück), erste Instanz mit `FirstPipeInstance` (keine Übernahme des Namens), Hook verbindet mit `CurrentUserOnly`. `approval_id` UUID v4, Nonce 128 Bit base64url (22 Zeichen), Vergleich `FixedTimeEquals`, TTL 300 s, ≤ 10 offen, ≤ 30/h je Agent, ≤ 1 Entscheidung/s, genau einmal entschieden. Prüfreihenfolge §6. Hook bricht ab → `cancelled`. Eigene Hochrisiko-Prüfung in der Bridge. Ereignisse/Zustand nach §14.1 und **§14.6**: Hochrisiko-Hinweis mit `approval_id`, ohne Nonce, nicht in `herdr/state/approvals`; `approval_resolved` mit `id, workspace, label, tool, risk`; `terminal`, sobald der Agent nach dem Hinweis als `blocked` gesehen wurde und `blocked` wieder verlässt; `cancelled`, wenn der Agent verschwindet; spätestens nach 30 min `expired`.
6. **Hook `herdr-approve`**: Ablauf §2 (HERDR_ENV ≠ 1 → nichts; Hochrisiko → Hinweis an Bridge mit 2 s, nichts; ohne `HERDR_PANE_ID` → nichts; Bridge weg/kaputte Antwort/Frist 330 s → nichts). Ausgabe nur die zwei Formen aus §4 (Test vergleicht den String exakt), `approval_id` muss UUID sein. Jede Ausnahme → nichts, Exit 0.
7. **Discovery** §14.3 + §14.6: `sensor.agents_pending_approvals`, `select.agents_target`, `button.agents_stop`, `select.agents_job` (Attribute aus `herdr/state/jobs`), `button.agents_job_run`, `select.local_ai_mode`; `binary_sensor.agent_bridge_online` mit Attributen aus `herdr/bridge/info`; `ruht` in den Optionen von `sensor.local_ai_status`. `command_template`s bauen das JSON mit `| tojson`; `request_id` = `btn-`/`sel-` + Mikrosekunden-Zeitstempel, `ts` = `utcnow().isoformat()`. Titel→job_id als Jinja-Dict im Template (unbekannt → `unbekannt` → `unknown_job`). Leere Optionsliste → `keiner`. Neuveröffentlichung nur der geänderten Konfigurationen.
8. **Allowlist** §14.5: 7 lesende + `agent.send_keys` (nur `["esc"]`), `agent.prompt` (nur Prompts aus jobs.yaml, ohne `wait`), `pane.split` (nur rechts, `focus:false`, cwd ∈ Job-workdirs, keine weiteren Felder), `agent.start` (nur Tupel name/kind/args aus jobs.yaml). Geprüft vor dem Senden; Tests für 18 verbotene Varianten.
9. **Audit** §8: alle Ereignisse `approval_requested`, `high_risk`, `decision_received`, `decision_rejected`, `resolved`, `expired`, `cmd_received`, `cmd_rejected`, `cmd_executed`; Zeile zusätzlich mit `action`; kein tool_input außer summary; durch den SecretRedactor.
10. **`clock_skew_s`** in `herdr/bridge/info` (gerundet, Bridge-Uhr − `ts` des letzten schema-gültigen Kommandos; `null` bis zum ersten). Betrag > 30 s → Warnung im Log (beim Überschreiten).
11. **Autostart**: `install-autostart.ps1 -Update`.

## 3. Tests

```
cd bridge
dotnet build HerdrBridge.slnx   →   0 Warnung(en), 0 Fehler
dotnet test  HerdrBridge.slnx   →   Bestanden! Fehler: 0, erfolgreich: 438, gesamt: 438 (~9 s, 3 Läufe stabil)
```

Testmatrix §2 (alle automatisiert, `CommandTests`/`HookTests`): allow · deny · abgelaufen (Ablaufschleife und vor der Schleife) · Replay · falsche Nonce · bereits entschieden · unbekannte Freigabe · unbekannte Aktion · kaputtes JSON · Topic ≠ action · ts zu alt/zu neu · HA-Format `…20.089541+00:00` · retained · Rate-Limit (Entscheidung, Stopp) · Hook ohne HERDR_ENV · ohne Pane-ID · Bridge weg · Hochrisiko je Gruppe (7, inkl. „Bridge sagt allow“ wird ignoriert) · Hook-Timeout · Hook bricht ab → cancelled · Ende zu Ende Hook → echte Pipe → Bridge → Kommando · ACL der Pipe · Stopp (eine `esc`) · Stopp unbekanntes Ziel · Job ok (Reihenfolge und Argumente) · Job Agent nicht idle → kein Prompt · Job requires fehlt/Marker eingerückt/Marker da · Job Workspace fehlt · Job Agent läuft schon · unbekannter Job/Parameter · `herdr/state/jobs` · local_ai_mode an/aus (Fake-CLI) + CLI-Fehler · leitstand_ask → not_enabled · zu lange Felder (question, target, job_id, params) · Zusatzfeld · Grenzen 10 offen / 30 je Stunde · Hochrisiko-Hinweis `terminal` und `expired` (30 min) · clock_skew_s.
Hochrisiko-Liste: 151 Fälle (`RiskClassifierTests`), je Zeile mehrere Positiv- und Negativfälle.

## 4. Live-Belege (Test-Session `p4probe`, 28.10.2026 17:42–17:46 UTC)

Bridge als `--dry-run --config … --command-file …` mit `herdr.socket_path` = Socket von `p4probe` (Log: `Herdr-Socket: …\sessions\p4probe\herdr.sock (Quelle: config)`), Kommandos über die Datei (gleiche Prüfkette wie MQTT). Kein `local_ai_mode` live (hätte das echte Strata geschaltet).

| Test | Ergebnis |
|---|---|
| `job_run probe_job` (eigener Katalog, Workspace `ha-voice` der Test-Session, Testordner) | split → start → prompt in 4,5 s, `cmd_result ok`; mehrzeiliger Prompt kam als **ein** Prompt an, Antwort „OK“ |
| erster Lauf in neuem Ordner | **Befund Q-1**: Vertrauensdialog von Claude Code, Herdr meldet `idle`, Prompt-Zeile + Enter wählt „No, exit“ → Claude beendet |
| `job_run` erneut | `rejected job_precondition "Agent läuft schon"` |
| `agent_stop ha-voice/probe-job` / unbekanntes Ziel | `ok "Esc gesendet"` / `rejected unknown_target` |
| Hook, projektlokal in `<testordner>\.claude\settings.json` (mit `herdr-approve --settings-add` erzeugt), Claude `--permission-mode default`, „touch allow-ok.txt“ | `approval_requested` (summary `touch allow-ok.txt`, id `ha-voice/hooktest`) → allow-Kommando → `approval_resolved allowed`, **Datei angelegt** |
| „touch deny-ok.txt“ → deny | `approval_resolved denied`, **Datei nicht angelegt**, Claude erhielt „In Home Assistant abgelehnt (Freigabe 5b0f2a7f-…)“ |
| Bridge gestoppt, „touch none-ok.txt“ | Hook ohne Ausgabe → normale Rückfrage im Terminal („Esc to cancel · Tab to amend“), Datei nicht angelegt; mit Esc in der Test-Session abgebrochen. **Befund Q-2**: Herdr meldete währenddessen `idle`, nicht `blocked` |

Audit des Laufs: 18 Zeilen, alle Ereignisarten wie erwartet. Danach: `herdr session stop/delete p4probe`, Testordner gelöscht. Übrig (nicht angefasst): Claude Codes Transkript-Ordner `~/.claude/projects/<PROJEKT>` und der Vertrauens-Eintrag für den gelöschten Testpfad in `~/.claude.json` – kann Tobias löschen, harmlos.

**Zwischenfall (ohne Folgen):** Beim ersten Start des Dry-Runs ging durch Shell-Escaping ein Backslash im `--config`-Pfad verloren; die Bridge lief still mit Standardwerten und las über `HERDR_SOCKET_PATH` die **echte Session `default`** (nur lesend: Snapshot/Abo). Nach 6 s beendet, kein Kommando gesendet (Kommandodatei leer, nur Discovery auf der Konsole). Gehärtet: fehlende `--config`-Datei → Exit 2; `--command-file` nur mit `--dry-run` **und** gesetztem `herdr.socket_path` (beides geprüft).

## 5. Auslegungen/Abweichungen (bitte bestätigen, Details Q-3 bis Q-8)

- Rate-Limit 1/s gilt für **jede** Aktion (Vertrag nennt es nur für Entscheidungen).
- `expired` wird nach der Nonce-Prüfung gemeldet; durch Frist beendete Freigaben gelten nicht als `already_resolved`.
- Hochrisiko-Liste: gleichwertige Schreibweisen ergänzt (`git push -d`, `:ref`, `--mirror`; `git branch -d` wegen „Groß-/Klein egal“; Alias `ri`; `secrets*.yml`; `-EncodedCommand` wird dekodiert und geprüft, nicht dekodierbar → unklar; `$(…)`/Wrapper `bash -c`, `cmd /c`, `powershell -Command` werden rekursiv geprüft). Bridge stuft zusätzlich gekürzte Eingaben (String ≥ 2000 Zeichen) als „unklar“ ein.
- Doppelte JSON-Schlüssel → `bad_json`.
- `clock_skew_s` nur aus Kommandos (`homeassistant/status` hat keinen Zeitstempel).
- `herdr/state/jobs` ohne `ts` (genau wie §14.1).

## 6. Offene Punkte

1. **Q-1 Vertrauensdialog** (wichtig vor dem ersten Voice-Auftrag): Ist `%USERPROFILE%\Projekte\ha-voice` in Claude Code noch nicht vertraut, beendet der erste Auftrag Claude sofort. Abhilfe ohne Codeänderung: Tobias öffnet den Ordner einmal mit `claude` und bestätigt. Siehe Fragen.
2. **Q-2** Herdr erkannte die Claude-Rückfrage in der (sehr schmalen) Test-Pane nicht als `blocked` → `terminal` für Hochrisiko-Hinweise greift dann nicht, Rückfall `expired` nach 30 min. In normal breiten Panes in Phase 3 beobachtet: ja; bitte am echten Agenten gegenprüfen.
3. Freigaben/request_ids liegen nur im Speicher: Neustart der Bridge beendet offene Freigaben (Hook endet ohne Entscheidung), Replay-Schutz danach nur über das 300-s-Fenster.
4. Pane-IDs sind je Herdr-Session vergeben: ein Hook aus einer anderen Session (z. B. Test-Session) mit gleicher Pane-ID würde dem Agenten der Session `default` zugeordnet (Q-7).
5. Retained-Erkennung nutzt das Retain-Flag bei MQTT 3.1.1 (gesetzt bei Zustellung aus dem Speicher; live weitergeleitete retained Nachrichten kommen ohne Flag, durchlaufen aber alle übrigen Prüfungen).
6. Live nicht geprüft: `local_ai_mode` gegen echtes Strata, echter Broker/ACL (Koordinator), Hook mit globaler Registrierung.

## 7. Anleitung für den Koordinator

### Update der laufenden Bridge

```powershell
cd <worktree>\bridge
dotnet test HerdrBridge.slnx
# bridge.yaml ergänzen (nicht durch das Skript): Abschnitt jobs, sonst sucht die Bridge %APPDATA%\herdr-ha-bridge\jobs.yaml
#   jobs:
#     path: '%USERPROFILE%\Projekte\ki-leitstand\jobs.yaml'
powershell -ExecutionPolicy Bypass -File scripts\install-autostart.ps1 -Update
```

Danach im Log `%LOCALAPPDATA%\herdr-ha-bridge\logs\herdr-ha-bridge.log`: `jobs.yaml geladen: 3 Aufträge`, keine `Freigabe-Pipe nicht verfügbar`. In HA: 6 neue Entities, `sensor.local_ai_status` kennt `ruht`, `herdr/state/approvals` count 0, `herdr/state/jobs` (voice_research verfügbar, sobald Workspace `ha-voice` existiert; voice_plan/implement `job_precondition`).

Rückweg: Phase-3-Stand auschecken (`a8b2d39`) und `-Update` erneut.

### Hook-Registrierung (erst nach Review und Tobias' OK, F-7)

```powershell
powershell -ExecutionPolicy Bypass -File bridge\scripts\register-approve-hook.ps1      # zeigt Diff, fragt, legt Sicherung an
powershell -ExecutionPolicy Bypass -File bridge\scripts\register-approve-hook.ps1 -Unregister
```

Wirkt in neu gestarteten Claude-Code-Sitzungen. Das Skript warnt bei weiteren PermissionRequest-Hooks (Prüfpunkt §4). Hinweis: settings.json wird einheitlich eingerückt neu geschrieben (inhaltlich gleich; der Diff zeigt die Formatierung der bisherigen `hooks`-Zeile).

### Lokaler Test ohne Broker

`herdr-ha-bridge.exe --dry-run --config <yaml mit herdr.socket_path einer Test-Session> --command-file <datei>`; Zeilen `herdr/cmd/<aktion> <json>` anhängen.

## 8. Nachtrag 2 – Antworten Q-1 bis Q-8 (approval-v1 v1.0.1 §10, mqtt-v1 §14.5 mit `agent.read`)

Grundlage: `team/bridge-phase4-answers-2.md`. Vorher `git merge main`.

| # | Umsetzung |
|---|---|
| Q-1 | `agent.read` in der Allowlist nur mit genau `{target, source:"visible", lines:1..40}` (nicht im ungeprüften Lese-Pfad). Nach `agent.start` und dem Warten auf idle liest die Bridge den sichtbaren Bildschirm (Inhalt wird nie geloggt). Enthält er – nach Zusammenfassen allen Leerraums, weil schmale Panes jedes Wort umbrechen – „trust this folder“ bzw. „trust the files in this folder“, sendet sie nichts und antwortet `rejected job_precondition`, detail „Ordner nicht vertraut“. Test mit dem Bildschirm aus dem Live-Befund. Die Pane mit dem Dialog bleibt stehen (die Bridge schließt keine Panes) |
| Q-2 | Hochrisiko-Hinweis → `terminal`, wenn der Agent nach dem Hinweis `blocked` verlässt **oder** nach dem Hinweis `working` meldet (`since` ≥ Hinweis und `since_exact`; ein schon vorher laufendes `working` zählt nicht). Sonst `expired` nach 30 min |
| Q-3 | 1/s je Aktion; `local_ai_mode` zusätzlich höchstens 1 je 30 s → sonst `rate_limited` |
| Q-4–Q-6 | bereits so umgesetzt, keine Änderung |
| Q-7 | Hook sendet `herdr_socket_path` (aus `HERDR_SOCKET_PATH`). Die Bridge vergleicht mit ihrem aufgelösten Socket (Pfad normalisiert, Groß/Klein egal). Weicht er ab oder fehlt er → `no_decision`, reason `other_session` (Audit). Hochrisiko-Hinweise aus anderer Session erscheinen ohne Agent-Zuordnung (`id: null`). Geprüft: `HERDR_SOCKET_PATH` in Panes der Session `default` = `%APPDATA%\herdr\herdr.sock` = Standardpfad der Bridge |
| Q-8 | request_ids dauerhaft in `%LOCALAPPDATA%\herdr-ha-bridge\state\request-ids.txt` (konfigurierbar `state.directory`): je neue ID eine Zeile `<unix-sekunden> <request_id>`, beim Start geladen (älter als 24 h und kaputte Zeilen verworfen, Datei verdichtet), Verdichtung auch im Betrieb. Offene Freigaben bleiben nur im Speicher |
| `--config` | bestätigt: Fehlt die angegebene Datei, **startet die Bridge nicht** (Meldung „Konfigurationsdatei nicht gefunden“, Exit 2). Ebenso Exit 2 bei `--command-file` ohne `--dry-run` oder ohne `herdr.socket_path`. Beides als automatisierter Test über `Program.Main` |

Tests (nur Fakes, keine Live-Läufe in diesem Nachtrag): Dialog-Erkennung (Live-Bildschirm, englische Variante, normaler Bildschirm), Job mit Dialog → kein Prompt, Allowlist `agent.read` (5 verbotene Varianten), `terminal` bei `working` nach Hinweis und nicht bei vorherigem `working`, `local_ai_mode` 30 s, andere Session/fehlender Pfad → `no_decision`, gleicher Pfad in anderer Schreibweise → Freigabe, Hinweis ohne Agent, Hook sendet den Pfad, request_ids über Neustart inkl. 24-h-Grenze und kaputter Zeilen, Standardort, `--config`/`--command-file`.

```
dotnet build HerdrBridge.slnx   →   0 Warnung(en), 0 Fehler
dotnet test  HerdrBridge.slnx   →   Bestanden! Fehler: 0, erfolgreich: 455, gesamt: 455 (3 Läufe stabil)
```

Für das Update gilt §7 unverändert. Neu angelegt wird beim ersten Kommando `%LOCALAPPDATA%\herdr-ha-bridge\state\`. Der Hook muss mit der Bridge zusammen aktualisiert werden (`-Update` macht beides): Ein alter Hook ohne `herdr_socket_path` bekäme von der neuen Bridge immer `no_decision`.
