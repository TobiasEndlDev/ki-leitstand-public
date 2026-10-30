# Freigabe-Vertrag v1 – Hook `herdr-approve` ↔ Bridge ↔ HA

Stand: 30.10.2026 · **v1.2** (§12 Leitstand-Vorschläge) · v1.1 (§11, Review Phase 4) · v1.0.1 (§10 Nachtrag Koordinator) · v1.0 (Phase 4, freigegeben von Tobias am 28.10.2026: F-4 bis F-8) · Eigentümer: Koordinator · gehört zu `contracts/mqtt-v1.md` (ab v1.1) und `contracts/cmd.schema.json`

Grundlage: Briefing D9, D10, §8 (Grundsätze 2–3), Phase 4 Punkt 4, Anhang A. Hook-Format geprüft gegen die Claude-Code-Doku (Hooks, Ereignis `PermissionRequest`, Stand 28.10.2026). Claude Code 2.1.292 installiert. **Der Bridge-Entwickler prüft das Ausgabeformat zusätzlich live** mit einem Test-Agenten in einer eigenen Herdr-Test-Session.

---

## 1. Grundsätze

1. **Fail-closed heißt hier „ohne Entscheidung beenden“:** Der Hook gibt nichts aus und endet mit Exit 0. Dann bleibt Claude Codes normale Rückfrage im Terminal stehen. Exit 2 wird bei `PermissionRequest` ignoriert und ist kein Weg zum Ablehnen.
2. **Erlauben nur nach Tobias' Tippen**, einmalig, für genau diesen einen Werkzeug-Aufruf. Der Hook gibt nie `updatedPermissions` aus (kein „immer erlauben“) und nie `updatedInput` (der Befehl bleibt wie angezeigt).
3. **Hochrisiko (D10) ist vom Handy nie freigebbar.** Die Bridge veröffentlicht dann nur einen Hinweis „Wartet am Terminal (Hochrisiko)“ ohne Aktionen.
4. **Nichts ist geraten:** Unbekanntes Werkzeug, unlesbare Eingabe oder fehlende Herdr-Zuordnung → Hochrisiko bzw. ohne Entscheidung beenden.
5. Kein Sprachmodell entscheidet. Die Einstufung nimmt deterministischer Code vor (Hook **und** Bridge prüfen unabhängig voneinander).

## 2. Ablauf (Anhang A, präzisiert)

| # | Wer | Was |
|---|---|---|
| 1 | Claude Code | ruft `herdr-approve` mit dem `PermissionRequest`-JSON auf stdin auf |
| 2 | Hook | `HERDR_ENV` ≠ `1` → sofort ohne Entscheidung beenden |
| 3 | Hook | Hochrisiko-Prüfung §5. Bei Treffer: Bridge kurz benachrichtigen (`kind: high_risk`, best effort, 2 s), dann ohne Entscheidung beenden |
| 4 | Hook | Anfrage an die Bridge über die Named Pipe §3 und warten. Bridge nicht erreichbar → ohne Entscheidung beenden |
| 5 | Bridge | eigene Hochrisiko-Prüfung §5, Rate-Limit §7, Zuordnung Pane → Agent-ID. Scheitert etwas → Antwort `no_decision` |
| 6 | Bridge | Freigabe anlegen: `approval_id` (UUID v4), `nonce` (128 Bit, base64url), `expires_at` = jetzt + 300 s. Veröffentlicht `herdr/state/approvals` (retained) und `herdr/event/approval_requested` |
| 7 | HA | Push **nur** an das Android-Handy (F-8/E-A) mit den Aktionen „Einmal erlauben“ und „Ablehnen“, Tag `approval-<approval_id>` |
| 8 | Tobias | tippt → HA-Automation veröffentlicht `herdr/cmd/approval` (Schema `cmd.schema.json`, Aktion `approval`) |
| 9 | Bridge | prüft §6 → Antwort an den wartenden Hook: `allow` oder `deny` |
| 10 | Hook | gibt das JSON aus §4 aus, Exit 0 |
| 11 | Bridge | `herdr/event/approval_resolved` und `herdr/cmd_result/<request_id>`, entfernt die Freigabe aus `herdr/state/approvals`, Audit §8 |
| 12 | HA | räumt die Benachrichtigung ab (`clear_notification`, gleicher Tag) |
| – | Frist | Nach 300 s ohne gültige Entscheidung antwortet die Bridge `no_decision` → Hook endet ohne Ausgabe; `approval_resolved` mit `outcome: expired` |

## 3. Kanal Hook ↔ Bridge

- **Named Pipe** `\\.\pipe\herdr-ha-bridge-approve`. Zugriff per Pipe-ACL nur für das eigene Benutzerkonto (B7: gleiches Konto ist ohnehin Vertrauensbereich). **Kein TCP-Port** (sonst Sperr-Regel-Pflicht, siehe Phase 1).
- Eine Anfrage je Verbindung, NDJSON, UTF-8, je Zeile ≤ 64 KB.
- **Anfrage Hook → Bridge:**
  ```json
  {"v":1,"kind":"approval","herdr_pane_id":"w4:p2","herdr_workspace_id":"w4","session_id":"…","tool_use_id":"toolu_…","tool_name":"Bash","tool_input":{"command":"npm test"},"cwd":"C:\\…"}
  ```
  `kind`: `approval` oder `high_risk`. `tool_input` kürzt der Hook vorher: Strings ≤ 2000 Zeichen, höchstens 20 Felder.
- **Antwort Bridge → Hook** (erst nach Entscheidung oder Frist): `{"v":1,"decision":"allow"|"deny"|"no_decision","approval_id":"…","reason":"…"}`.
- Hook-Gesamtfrist 330 s (300 s Freigabe + Puffer). Danach beendet sich der Hook selbst ohne Entscheidung.

## 4. Ausgabe des Hooks an Claude Code

Erlauben (genau so, ohne weitere Felder):
```json
{"hookSpecificOutput":{"hookEventName":"PermissionRequest","decision":{"behavior":"allow","message":"Einmal erlaubt in Home Assistant (Freigabe <approval_id>)"}}}
```
Ablehnen:
```json
{"hookSpecificOutput":{"hookEventName":"PermissionRequest","decision":{"behavior":"deny","message":"In Home Assistant abgelehnt (Freigabe <approval_id>)"}}}
```
Ohne Entscheidung: keine Ausgabe, Exit 0.

**Registrierung** (F-7: ja, aber erst nach dem Review und mit Tobias' OK zur konkreten Änderung an `%USERPROFILE%\.claude\settings.json`): zusätzlicher Eintrag unter `hooks.PermissionRequest`, `matcher: "*"`, `type: command`, Pfad zu `herdr-approve.exe`, `timeout: 360` (Sekunden, > Frist). Bestehende Einträge (Herdr-Integration `SessionStart`) bleiben unverändert. Hinweis aus der Doku: Liefern mehrere `PermissionRequest`-Hooks Entscheidungen, setzt sich ein `allow` durch. Deshalb darf es neben `herdr-approve` keinen weiteren erlaubenden `PermissionRequest`-Hook geben (Prüfpunkt für den Reviewer).

## 5. Hochrisiko (D10) – deterministische Liste

Einstufung „hoch“, wenn **eines** zutrifft. Groß-/Kleinschreibung egal, Pfade normalisiert (`/` ↔ `\`, `~`, `%USERPROFILE%`, `$env:`).

| Gruppe | Regel |
|---|---|
| Löschen außerhalb des Repos | `rm`, `del`, `rmdir`, `rd`, `Remove-Item`, `erase` mit einem Ziel außerhalb von `cwd` bzw. des Git-Wurzelordners von `cwd`, **oder** mit `-r`/`-Recurse`/`/s` plus Wildcard, **oder** Ziel nicht auflösbar |
| History umschreiben | `git push` mit `--force`, `-f`, `--force-with-lease`, `+<ref>`; `git reset --hard` auf Remote-Refs; `git rebase`, `git filter-branch`, `git filter-repo`, `git commit --amend` auf gepushte Commits (vereinfachend: jedes `--amend` und jedes `rebase` = hoch); `git push --delete`, `git branch -D` |
| Skripte aus dem Netz | Download und Ausführung in einem Befehl: `curl`/`wget`/`iwr`/`Invoke-WebRequest`/`irm`/`Invoke-RestMethod` zusammen mit `| sh`, `| bash`, `| iex`, `Invoke-Expression`, `powershell -c`, `-EncodedCommand` |
| Secret-Dateien | Lesen oder Schreiben von `.env*`, `secrets*.yaml`, `*.pem`, `*.key`, `id_rsa*`, `id_ed25519*`, `.ssh\`, `credentials*`, `.git-credentials`, `%APPDATA%\Strata\`, `%LOCALAPPDATA%\Strata\launch\`, `.claude\settings*.json`, `.claude.json`; Befehle `cmdkey`, `Get-StoredCredential` |
| System/Netz | `netsh`, `New-NetFirewallRule`, `Set-NetFirewall*`, `Disable-NetFirewall*`, `reg add/delete HKLM`, `Set-ItemProperty HKLM:`, `Set-ExecutionPolicy`, `sc `/`Set-Service`/`New-Service`, `schtasks /create`/`Register-ScheduledTask`, `winget`, `choco`, `msiexec`, `tailscale`, `runas`, `Start-Process -Verb RunAs`, `bcdedit`, `diskpart`, `format`, `shutdown`, `Restart-Computer`, `Stop-Computer`, `herdr server stop`, `herdr session stop/delete` |
| Unklar | Werkzeug nicht in {`Bash`, `PowerShell`, `Read`, `Edit`, `Write`, `NotebookEdit`, `Glob`, `Grep`, `WebFetch`, `WebSearch`} und nicht `mcp__*`; oder `tool_input` nicht lesbar |
| HA-Schreibzugriff | **F-4: hoch.** `mcp__HA__*`-Werkzeuge, die schreiben (`ha_config_set_*`, `ha_config_remove_*`, `ha_call_service`, `ha_restart`, `ha_manage_*`, `ha_remove_*`, `ha_set_*`, `ha_bulk_control`) |

Die Liste liegt in der Bridge als Code **und** als Testfälle (≥ 1 Positiv- und 1 Negativfall je Zeile). Erweiterungen nur über den Vertrag.

## 6. Prüfungen bei `herdr/cmd/approval`

In dieser Reihenfolge; das erste Scheitern bestimmt den Grund in `cmd_result`:
Schema (`cmd.schema.json`) → `ts` nicht älter als 300 s und nicht mehr als 60 s in der Zukunft → `request_id` bisher unbekannt (Speicher 24 h) → `approval_id` offen → `nonce` stimmt (Vergleich in konstanter Zeit) → nicht abgelaufen → Rate-Limit. **Erst dann** geht die Entscheidung an den Hook. Jede Freigabe wird genau einmal entschieden. Spätere Nachrichten mit derselben `approval_id` → `already_resolved`.

Restrisiko (P8 aus Phase 3): Der interne HA-Benutzer kann trotz ACL auf `herdr/cmd/#` schreiben. Wer den HA-Host kontrolliert, kennt auch die Nonce (sie steht in `herdr/state/approvals`). Gegen einen kompromittierten HA-Host schützt diese Kette deshalb nicht (Briefing B4). Sie schützt gegen andere MQTT-Clients, Replay, Verspätung und Fehlbedienung.

## 7. Grenzen

- Höchstens **10 offene** Freigaben; weitere → `no_decision` + Hinweis „zu viele offene Freigaben“.
- Höchstens **30 neue Freigaben pro Stunde** je Agent (B5, Freigabe-Müdigkeit).
- Höchstens **1 Entscheidung pro Sekunde** (MQTT-Eingang).
- `summary` ≤ 200 Zeichen: bei `Bash`/`PowerShell` der Befehl, sonst `Werkzeug: Pfad` bzw. `Werkzeug: erste Parameter`. Steuerzeichen entfernt. Fremdtext, nie interpretiert.

## 8. Audit

JSONL, eine Datei je Monat unter `logs/` des Repos (nicht versioniert) bzw. `%LOCALAPPDATA%\herdr-ha-bridge\audit\audit-JJJJ-MM.jsonl`. Je Zeile: `ts`, `event` (`approval_requested`, `high_risk`, `decision_received`, `decision_rejected`, `resolved`, `expired`, `cmd_received`, `cmd_rejected`, `cmd_executed`), `approval_id`/`request_id`, `agent_id`, `tool`, `summary`, `outcome`, `reason`. Keine Secrets, kein `tool_input` außer `summary`.

## 9. Was dieser Vertrag nicht abdeckt

- Agenten außerhalb von Herdr (`HERDR_ENV` fehlt) fragen weiter normal im Terminal.
- Werkzeug-Aufrufe, die Claude Code ohne Rückfrage erlaubt (Allowlist, Auto-Modus), erreichen den Hook nie. Was sie tun, sieht nur der Leitstand (Phase 5) über die Pane.
- Die Hochrisiko-Liste ist eine Liste: Was sie nicht kennt, gilt als normal, sofern das Werkzeug bekannt ist. Der Klartext im Push ist die zweite Sicherung.
- Kompromittierter HA-Host (§6).

---

## 10. Nachtrag v1.0.1 (Rückfragen Bridge-Entwickler Q-1 bis Q-8, 28.10.2026)

1. **Vertrauensdialog (Q-1):** Betriebsregel: Jeder `workdir` aus `jobs.yaml` wird vorab einmal mit `claude` geöffnet und vertraut (für `ha-voice` erledigt). Zusätzlich darf die Bridge nach `agent.start` und vor `agent.prompt` **lesend** `agent.read` (nur `source: visible`, höchstens 40 Zeilen) aufrufen. Erkennt sie den Vertrauensdialog von Claude Code, sendet sie nichts und antwortet `job_precondition`, detail „Ordner nicht vertraut“. mqtt-v1 §14.5 wird um `agent.read` (nur in diesem Fall) ergänzt.
2. **Hochrisiko-Hinweis auflösen (Q-2):** `terminal`, sobald der Agent nach dem Hinweis `blocked` verlässt **oder** nach dem Hinweis `working` meldet (Herdr erkennt die Rückfrage nicht immer als `blocked`). Spätestens nach 30 min `expired`.
3. **Grenzen (Q-3):** 1 Kommando/s je Aktion; `local_ai_mode` zusätzlich höchstens 1 je 30 s (kein Hin- und Herschalten von Strata).
4. **Hochrisiko-Liste (Q-4):** Die Ergänzungen sind übernommen: `git push -d`, `git push <remote> :<ref>`, `git push --mirror`, `git branch -d/-D`, Alias `ri`, `secrets*.yml`, `-EncodedCommand` wird dekodiert und geprüft (nicht dekodierbar → unklar), verschachtelte Befehle (`bash -c`, `cmd /c`, `powershell -Command`, `$(…)`) werden rekursiv geprüft, ein vom Hook gekürzter String (≥ 2000 Zeichen) → unklar.
5. **`expired` (Q-5):** Nach Fristablauf meldet die Bridge `expired` (nach der Nonce-Prüfung). `already_resolved` nur nach Entscheidung oder Abbruch.
6. **`clock_skew_s` (Q-6):** nur aus `ts` schema-gültiger Kommandos, sonst `null`.
7. **Herdr-Session (Q-7):** Der Hook sendet zusätzlich `herdr_socket_path` (aus `HERDR_SOCKET_PATH`). Passt er nicht zum Socket der Bridge → `no_decision`.
8. **Neustart (Q-8):** Bereits gesehene `request_id`s speichert die Bridge 24 h in einer Datei unter `%LOCALAPPDATA%\herdr-ha-bridge\state\`. Offene Freigaben gehen beim Neustart verloren: Der Hook endet ohne Entscheidung. Das ist sicher und gewollt.

---

## 11. Änderung v1.1 (Review Phase 4, `review/phase4.md`; freigegeben von Tobias am 28.10.2026)

### 11.1 Nonce nur noch im Push (H-1)

- Die `nonce` steht **nicht mehr** in `herdr/state/approvals` und nicht mehr im Attribut von `sensor.agents_pending_approvals`. Sie steht nur im nicht-retained Ereignis `herdr/event/approval_requested` (`risk: normal`).
- HA schreibt sie in die Aktions-IDs des Pushs: `HERDR_ALLOW_<approval_id>_<nonce>` bzw. `HERDR_DENY_<approval_id>_<nonce>`. Die Aktions-Automation nimmt beides aus der Aktions-ID. HA speichert die Nonce nirgends (kein Helfer, kein Sensor). Automationen, die die Nonce berühren, laufen mit `trace: stored_traces: 1`.
- **Entscheiden geht nur noch über den Push.** Im Dashboard steht die Liste offener Freigaben ohne Entscheidungsknöpfe.
- Restrisiko (bewusst akzeptiert): Wer HA-Admin ist oder ha-mcp nutzt, sieht Automation-Traces und kann Steuer-Kommandos ohne Nonce senden (`agent_stop`, `job_run`, `local_ai_mode`; R-1). Gegenmaßnahme: Ask-Regel für `mcp__HA__ha_call_service` und `mcp__HA__ha_bulk_control` in Tobias' globalen Claude-Code-Einstellungen. Damit fragt jeder Agent dafür am Terminal, auch im Auto-Modus. Offen als Härtung: ha-mcp mit eigenem Benutzer ohne Admin-Rechte.
- §6 Restrisiko neu gefasst: Nicht nur ein kompromittierter HA-Host, sondern **jeder HA-API-Zugang** kann Steuer-Kommandos ohne Nonce senden. Freigaben erfordern die Nonce aus dem Push.

### 11.2 „Was das Handy nicht ganz zeigt, ist nicht vom Handy freigebbar“ (H-2)

Zusätzlich zu §5 gilt als **hoch** (Hook und Bridge):

| Regel | Beispiel |
|---|---|
| Shell-Befehl (bereinigt) länger als 150 Zeichen | langer `npm …`-Befehl mit angehängtem Löschbefehl |
| mehrzeilig oder mehrere Segmente (`;`, `&&`, `\|\|`, `\|`, `&` als Trenner, Zeilenumbruch) | `curl -o a.sh … && bash a.sh` |
| Escape- oder Fortsetzungszeichen im Befehlswort (PowerShell-Backtick, cmd-`^`) | ``Re`move-Item`` |
| Befehlswort aus Variable, Ausdruck oder .NET-Aufruf (`$x`, `& (…)`, `[…]::`, `Invoke-Expression`, `[scriptblock]::Create`) | `& ('Remove'+'-Item')` |
| Interpreter mit Inline-Code (`python -c`, `node -e`, `perl -e`, `ruby -e`, `php -r`, `powershell -c/-Command` mit mehr als einem Wort) | `python -c "…rmtree…"` |
| `git -c …`, `git --config-env`, Git-Aliasse in der Kommandozeile; lange Git-Optionen werden per **eindeutigem Präfix** erkannt (ab 3 Zeichen) | `git push --mirr`, `git commit --amen` |
| **jedes** `git push` und `git remote` (N-3, Guardrail 13: Push nur durch den Koordinator nach Freigabe) | `git push origin main` |
| Download-Befehl (`curl`, `wget`, `iwr`, `irm`, `Invoke-WebRequest`, `Invoke-RestMethod`, `Start-BitsTransfer`, `certutil -urlcache`, `bitsadmin`) mit Ausgabe in eine Datei | `iwr … -OutFile a.ps1` |
| zusätzliche System-/Löschbefehle: `Remove-NetFirewallRule`, `New-ItemProperty HKLM:`, `robocopy … /MIR`, `[IO.Directory]::Delete`, `[IO.File]::Delete` | – |
| `herdr` außer den lesenden Unterbefehlen (`list`, `get`, `read`, `snapshot`, `schema`, `status`, `--help`) | `herdr pane close …` |

Pfade werden vor dem Vergleich normalisiert: `Path.GetFullPath`, Endpunkte und Leerzeichen am Ende entfernt, `:`-Datenströme (`::$DATA`) abgeschnitten. Jede Pfadkomponente mit 8.3-Muster (`~\d`) → hoch.

**Werkzeuge:**

- `Write`/`Edit`/`NotebookEdit` auf Sicherheitsdateien → hoch: `jobs.yaml`, `.githooks/*`, `.gitleaks.toml`, `.gitleaksignore`, `.mcp.json`, `.claude/**`, PowerShell-Profile, `%APPDATA%\herdr-ha-bridge\**`, `%LOCALAPPDATA%\herdr-ha-bridge\**`, zusätzlich zu den Secret-Pfaden aus §5.
- **MCP-Werkzeuge:** Für Werkzeuge der Form `ha_*` gilt die Regel unabhängig vom Servernamen. Normal sind nur `ha_get_*`, `ha_search`, `ha_list_*`, `ha_eval_template`, alles andere ist hoch. Andere MCP-Server: Normal sind nur Werkzeuge, deren Name mit `get`, `list`, `search`, `read` oder `query` beginnt (nach dem letzten `__`), alles andere ist hoch.

**Anzeige:** Ist `summary` gekürzt, endet es mit „…“ (Bridge). Durch die 150-Zeichen-Regel sind Shell-Befehle im Push immer vollständig.

### 11.3 Registrierung (N-2)

`register-approve-hook.ps1` erkennt den eigenen Eintrag am **genauen** Befehl (Pfad), nicht per Teilstring, und **bricht ab**, wenn es weitere `PermissionRequest`-Hooks gibt (statt nur zu warnen). Vor der Registrierung prüft der Koordinator die `settings*.json` der Workspaces auf fremde `PermissionRequest`-Hooks.

### 11.4 Korrektur nach der Nachprüfung (`review/phase4b.md`, 29.10.2026)

- §11.1 „Freigaben erfordern die Nonce aus dem Push“ gilt nur, solange **kein Agent unbemerkt in HA schreiben kann**. Über `ha_config_set_automation` ließe sich eine Automation anlegen, die die Nonce aus `approval_requested` zurückschickt. Gegenmaßnahme: Ask-Regeln in Tobias' globalen Claude-Code-Einstellungen für **alle schreibenden** ha-mcp-Werkzeuge (Liste in `local/settings-ask-ha.md`), dazu `deny` für `mcp__HA__ha_get_camera_image` (D14). Jeder Agent fragt dann vor jeder HA-Änderung am Terminal (mit Hook: Hochrisiko, nur am Terminal).
- Offene Härtung: ha-mcp mit eigenem Benutzer ohne Admin-Rechte. Später: ein Wächter, der meldet, wenn außer `agenten_freigabe_aktion_vom_handy` eine Automation oder ein Skript `herdr/cmd` bzw. `approval_requested` enthält.
- §9 ergänzt: Ein Agent kann eine Datei schreiben (Freigabe zeigt nur den Pfad) und danach ausführen. Skript- und Konfigurationsdateien sind deshalb hoch (§11.2, Runde 2).

## 12. Änderung v1.2 (Phase 5 – Vorschläge des Leitstands; 30.10.2026)

1. **Gleicher Kanal:** Ein gültiger Vorschlag (`prompt_agent`, `run_job`; mqtt-v1 §15.3) wird eine Freigabe-Anfrage mit eigener `approval_id` und `nonce`, veröffentlicht als `herdr/event/approval_requested` mit zusätzlich `source: "leitstand"`, `proposal_id`, `proposal_type`, `target`, `route`, `data_class`, `reason`. `tool` = `Vorschlag: Prompt an Agent` bzw. `Vorschlag: Auftrag starten`. `summary` = der volle `text` (≤ 500 Zeichen; HA kürzt im Push wie gehabt auf 200, der volle Text steht im Dashboard). `risk: "normal"`. Die Entscheidung kommt wie gehabt über `herdr/cmd/approval` mit Nonce aus der Push-Aktions-ID.
2. **TTL 30 min** statt 300 s (Vorschläge sind nicht zeitkritisch). Danach `approval_resolved` mit `expired`. Höchstens 3 offene Vorschläge.
3. **Ausführung:** `allowed` → die Bridge führt genau den angezeigten Vorschlag aus (mqtt-v1 §15.5) und veröffentlicht `approval_resolved` mit `allowed`. Scheitert die Ausführung (Ziel beschäftigt, verschwunden, Job nicht verfügbar), steht der Grund im Audit und als `cmd_result`. Die Bridge wiederholt nichts.
4. **Hochrisiko:** Vorschläge sind nie Hochrisiko-Freigaben. Der Ziel-Agent fragt beim Ausführen selbst nach seinen eigenen Regeln (inklusive Hook und Hochrisiko-Liste).
5. **Grundsatz §8 Nr. 1:** Der Leitstand liest fremde Inhalte und löst nichts aus. Erst Tobias' Tippen macht aus einem Vorschlag eine Handlung.
