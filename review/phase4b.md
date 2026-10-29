# Review Phase 4b – Nachprüfung der Befunde aus `review/phase4.md`

Stand: 29.10.2026 · Reviewer (P5, frisch, weder am Bau noch am ersten Review beteiligt) · Grundlage: `team/review-phase4b.md`, `review/phase4.md`, `contracts/approval-v1.md` v1.1 (§5, §9, §11), `contracts/mqtt-v1.md` v1.2 (§14.7), `bridge/`, `tests/bridge/`, `team/bridge-phase4b-done.md`, `team/ha-phase4b-changes.md`, `team/ha-phase4b-done.md`, Beleg des Koordinators (29.10.2026, 07:10 UTC). HA nur lesend über MCP. Nichts geändert, keine Kommandos gesendet, keine echten Agenten berührt.

## Ergebnis in Kürze

| Stufe | offen | Befunde |
|---|---|---|
| **hoch** | 1 | **H-1 (Rest):** Ein ha-mcp-Zugang kann Freigaben weiterhin ohne Tobias erteilen. Er legt dazu eine Automation an, die auf `approval_requested` reagiert und die Nonce aus dem Ereignis zurückschickt. Die Ask-Regel deckt nur `ha_call_service`/`ha_bulk_control` ab |
| mittel | 4 | **M-4** neue Umgehungen der §11.2-Regeln in Shell-Befehlen (sichtbar im Push) · **M-1b (Rest)** Secret-Pfade: `.claude\.credentials.json`, Wildcards, Grep auf Ordner · **M-1h (Rest)** Sicherheitsdateien per Shell schreibbar (u. a. Hook-Exe, `jobs.yaml`) · M-3 (bekannt, heute Abend) |
| niedrig | 4 | N-5 (unverändert) · N-6 Umweg über selbst geschriebene Skripte · N-7 MCP-Präfix `query`/`read` · N-8 Git ohne `push`: `git config`, `send-pack`, `gh` |

**Abnahme Phase 4 („kein offener Befund hoch“): weiterhin nicht erfüllt.** H-2 ist im Kern behoben, weil der Push jetzt den ganzen Befehl zeigt. Bei H-1 ist der Weg über den Zustand geschlossen. Über die Automations-Werkzeuge von ha-mcp bleibt er aber offen.

Positiv (mit Beleg): Nonce nirgends mehr im Zustand, Dashboard ohne Tasten, Skript gelöscht, Push mit voller Kurzfassung und „…“, strenge Aktions-ID, Katalog außerhalb des Repos mit festen Listen und ohne Neuladen, `pane.split` an den Lauf gebunden, Registrierung am exakten Befehl. Testsuite **603/603** grün (eigener Lauf, `dotnet test -c Release`).

---

## 1. Befunde aus Phase 4: alt → neu

| Befund | alt | neu | Beleg |
|---|---|---|---|
| **H-1** Freigaben/Kommandos über die HA-API | hoch | **teilweise, Rest hoch** (§2.1) | Behoben ist der Weg „Nonce aus dem Zustand lesen“. `sensor.agents_pending_approvals` hat lesend nur noch `approvals: []`, ohne `nonce`. `ApprovalPayloads.State` schreibt keine Nonce mehr (Test `CommandTests.Approval_Allow_…`). `script.agents_approval_decide` ist gelöscht (`ENTITY_NOT_FOUND`). Die Push-Automation (`22afa578033a41bb`) setzt die Nonce nur in die Aktions-ID. Die Aktions-Automation (`167695537c064514`) prüft das Format streng (`\Z`) und gleicht den Benutzer mit `person.tobias` ab. Beide haben `stored_traces: 1`. Den echten Durchlauf belegt das Audit: 07:10:31 `approval_requested`, dann 07:10:56 `cmd_received` mit `request_id` = Kontext-ID der Aktions-Automation, dann `allowed`. Im Audit steht keine Nonce. **Offen:** der Weg über andere ha-mcp-Schreibwerkzeuge, siehe §2.1 |
| **H-2** Liste umgehbar + Push gekürzt | hoch | **teilweise, Rest mittel** (M-4) | Alle Fälle aus der H-2-Tabelle sind jetzt hoch (`ReviewPhase4RiskTests`, eigener Lauf grün). Shell-Befehle über 150 Zeichen, mehrere Segmente und `\r` sind hoch (eigene Probe). Die Bridge kürzt `summary` mit „…“, HA kürzt erst ab 200 Zeichen (Variable `sm`, gelesen). Damit ist **jeder vom Handy freigebbare Shell-Befehl vollständig im Push sichtbar**. Damit greift die „zweite Sicherung“ aus §9 wieder. Es gibt aber neue Schreibweisen, die die neuen Regeln umgehen (M-4). Sie bleiben im Push lesbar, deshalb mittel |
| M-1a Git-Abkürzungen | mittel | **teilweise, Rest in M-4/N-8** | `LongOpt` per Präfix, `-c`/`--config-env` hoch, jedes `push`/`remote` hoch. Umgehung über die Umgebung `GIT_CONFIG_COUNT/KEY/VALUE` (wie `git -c`, in einem Scratch-Repo bestätigt) und über `cmd /c`/`pwsh -c`, die das `-c` verlieren (M-4). Angehängtes `-calias…` lehnt Git selbst ab (geprüft, kein Befund) |
| M-1b Secret-Pfade | mittel | **teilweise, Rest mittel** (§2.3) | 8.3-Namen, Endpunkt, `::$DATA` sind behoben (Tests). Neu: `.claude\.credentials.json` gilt als normal (Datei **auf diesem PC vorhanden**, nur Name geprüft). Wildcards (`cat ~/.claude/s*.json`) und Grep auf den Ordner `.claude` umgehen die Regel ebenfalls |
| M-1c Netz-Skripte | mittel | **teilweise, Rest in M-4** | Download-Liste erweitert, `-o`/`-OutFile`/`>` hoch. Umgehbar mit kombinierten Kurzoptionen `curl -sLo a.ps1 …` (gleiche Wirkung wie `-o`, mit `file://` bestätigt), mit Gedankenstrich `iwr … –OutFile` (PowerShell 5.1 akzeptiert ihn, bestätigt) und über `cmd /c curl -o …` |
| M-1d HA-Schreibwerkzeuge | mittel | **behoben** (Klassifikator) | `ha_*` umgedreht: nur `ha_get_*`, `ha_search*`, `ha_list_*`, `ha_eval_template` normal. Probe: `ha_config_set_automation` und `ha_call_event` hoch. Der Klassifikator wirkt aber nur, wenn Claude Code überhaupt fragt. Dazu §2.1 |
| M-1e MCP-Servername | mittel | **behoben** | Prüfung am Werkzeugnamen ohne Server (`ClassifyMcp`), Tests `mcp__other__ha_call_service` |
| M-1f andere MCP-Werkzeuge | mittel | **behoben, Rest niedrig** (N-7) | Nur `get/list/search/read/query*` normal. Die Präfixe sind ohne Trenner, siehe N-7 |
| M-1g Herdr | mittel | **behoben** | Nur lesende Unterbefehle normal, `herdr` allein hoch. Probe mit `--session default pane close` hoch |
| M-1h Sicherheitsdateien | mittel | **teilweise, Rest mittel** (§2.4) | `Write`/`Edit`/`NotebookEdit` darauf hoch (Tests). **Shell-Befehle**, die dieselben Dateien schreiben, bleiben normal |
| **M-2** `jobs.yaml`/Freigabe-Zeile | mittel | **behoben** (Restrisiko vertraglich akzeptiert) | `%APPDATA%\herdr-ha-bridge\jobs.yaml` liegt vor, inhaltlich gleich mit dem Repo (`diff` ohne Unterschied). `kind: claude`, `permission_mode: auto`. `bridge.yaml` setzt keinen `jobs.path` (grep). Gelesen wird einmal über `Lazy<…>` (`JobService.cs:25`). Feste Listen in `Phase4bCatalogTests`. Die Freigabe-Zeile ist laut mqtt-v1 §14.7.3 ausdrücklich keine Grenze. Rest: Per Shell lässt sich die Datei weiter überschreiben und wirkt dann nach dem nächsten Neustart (→ M-1h) |
| M-3 falscher MQTT-Benutzer | mittel | **offen (bekannt)** | laut Auftrag nicht neu zu melden, Test heute Abend |
| N-1 `pane.split` | niedrig | **behoben** | `MutationPolicy.SplitTarget(WorkspaceId, Workdir)`, geprüft in `HerdrMethods.cs:69`. Tests `N1_Split_…`, `N1_JobRun_SetsAndClearsSplitTarget` |
| N-2 Hook-Registrierung | niedrig | **behoben** (für die angegebene Datei) | `SettingsEditor`: eigener Eintrag nur bei `cmd == own` (exakt), jeder andere Eintrag (auch unlesbar) → `ForeignHookException`, Exit 3. `Remove` entfernt nur den exakten Eintrag. Offen bleibt organisatorisch §11.3: Projekt- und lokale Settings sowie Plugins prüft der Koordinator vor F-7 |
| N-3 `git push`/`remote` am Handy | niedrig | **behoben, Rest niedrig** (N-8) | Jedes `push`/`remote` ist hoch. Gleiche Wirkung haben aber `git config remote.*`, `git send-pack` und `gh` |
| N-4 Label als Fremdtext | niedrig | **behoben** (Anzeige am Handy offen) | `pane_id` im Ereignis. Push zeigt `Pane {{ pn }}`, gefiltert auf `[A-Za-z0-9:_.-]`, ≤ 32 Zeichen. Ob Android `<small>` darstellt, ist offen (HA O-2) |
| N-5 Rate-Limit global | niedrig | **offen, niedrig** | unverändert, in 4b nicht bearbeitet. Weiter unkritisch, solange niemand flutet. Die Flut-Quelle wäre derselbe Zugang wie in §2.1 |

---

## 2. Neue und verbleibende Befunde

### 2.1 H-1 (Rest) · hoch · Freigaben ohne Tobias über ha-mcp-Automationen

**Beleg**

1. Der Vertrag (approval-v1 §11.1) nimmt hin, dass ha-mcp-Zugänge `agent_stop`, `job_run` und `local_ai_mode` senden können. Für Freigaben gilt dort: „Freigaben erfordern die Nonce aus dem Push.“ Als Gegenmaßnahme ist nur die Ask-Regel für `mcp__HA__ha_call_service` und `mcp__HA__ha_bulk_control` genannt. Laut Koordinator stehen auch nur diese beiden in Tobias' globalen Settings.
2. ha-mcp hat weitere Werkzeuge, die zu `mqtt.publish` führen, ohne `ha_call_service` aufzurufen. Die Liste der installierten Werkzeuge in dieser Sitzung enthält `ha_config_set_automation`, `ha_config_set_script`, `ha_call_event`, `ha_manage_blueprints` und andere. Dass der ha-mcp-Zugang Automationen schreiben darf, belegt Phase 4b selbst: Der HA-Agent hat beide Freigabe-Automationen über die API geändert (`team/ha-phase4b-done.md` §1).
3. **Weg A, dauerhafte Hintertür:** Eine Automation mit Auslöser `mqtt` auf `herdr/event/approval_requested` erhält die Nonce im Auslöser (`trigger.payload_json.nonce`). So arbeitet ja auch die Push-Automation. Als Aktion schickt sie `mqtt.publish herdr/cmd/approval` mit `decision: allow` zurück. Der Absender ist der Superuser `homeassistant`, und alle Prüfungen nach §6 bestehen. Danach wird **jede** normale Freigabe aller Agenten ohne Tobias erteilt, und der Push erscheint kaum oder gar nicht. Nötig ist dafür genau ein Aufruf von `ha_config_set_automation`, und der fällt nicht unter die Ask-Regel.
4. **Weg B:** `ha_get_automation_traces` ist lesend und damit normal. Es liefert die Nonce aus dem letzten Trace der Push-Automation (bewusstes Restrisiko O-3). `ha_call_event` mit `mobile_app_notification_action` und `action: HERDR_ALLOW_<id>_<nonce>` erreicht die Aktions-Automation. Ob die Benutzerprüfung greift, hängt davon ab, unter welchem Benutzer ha-mcp läuft. Das habe ich nicht geprüft (§4).
5. Der Klassifikator stuft beide Werkzeuge korrekt als hoch ein (Probe). Er wirkt aber nur, wenn Claude Code einen `PermissionRequest` auslöst. Im Auto-Modus (Guardrail 15) gehört das Schreiben von Automationen zur normalen Arbeit eines HA-Bau-Agenten und erreicht den Hook nie (approval-v1 §9, Punkt 2).

**Warum hoch:** Es ist dieselbe Wirkung wie H-1, nur ein Werkzeug weiter. Ein Cloud-Agent nach Prompt-Injection (B1) in einem HA-Bau-Workspace erteilt Freigaben für alle Agenten. Das verletzt Briefing §8 Grundsatz 1 und 2 sowie approval-v1 §1.2. Die Annahme in §11.1, Freigaben bräuchten den Push, trifft für ha-mcp-Zugänge nicht zu. Die Empfehlung 1 im ersten Review war hier zu eng gefasst.

**Empfehlung**

1. **Sofort:** Ask-Regel (oder deny) für **alle schreibenden** ha-mcp-Werkzeuge in Tobias' globalen Settings, nicht nur für zwei. Mindestens: `ha_config_set_*`, `ha_config_remove_*`, `ha_call_event`, `ha_manage_*`, `ha_set_*`, `ha_remove_*`, `ha_restart`, `ha_reload_core`, `ha_report_issue`. Am einfachsten über das Spiegelbild der Leseliste aus §11.2, gegen `ha_list_services`/die Werkzeugliste abgleichen. Hinweis: Ein `ask` auf den ganzen Server `mcp__HA` würde auch die Lesewerkzeuge fragen, weil `ask` vor `allow` gilt. Deshalb die Werkzeuge einzeln nennen. Die HA-Bau-Agenten fragen dann bei jeder Konfigurationsänderung am Terminal. Das ist der Preis.
2. **Härtung, jetzt nötig statt optional:** ha-mcp mit eigenem **Nicht-Admin**-Benutzer. Die Konfigurations-API für Automationen, Skripte und Blueprints verlangt Admin-Rechte. Damit sind Weg A und das Lesen der Traces zu. Für HA-Bauarbeiten einen getrennten, nur bei Bedarf aktiven Admin-Zugang nutzen.
3. **Erkennung:** eine Prüfung (Bridge-Start oder HA-Wächter), die meldet, wenn außer `agenten_freigabe_aktion_vom_handy` eine Automation oder ein Skript `herdr/cmd` oder `approval_requested` enthält. Mit `ha_search` ist das lesend machbar.
4. approval-v1 §11.1 korrigieren: „Freigaben erfordern die Nonce aus dem Push“ gilt nur, solange niemand mit Admin-Zugang Automationen schreiben kann.

### 2.2 M-4 · mittel · Neue Umgehungen der §11.2-Regeln in Shell-Befehlen

Offline gegen `HerdrBridge.Approval.dll` (Release, Stand `main` 3e4fb2d) eingestuft. Ausgeführt habe ich nichts davon, Ausnahme: harmlose Gegenstücke (`echo`, `status`, `Write-Output`, `file://`) zur Bestätigung der Shell-Semantik in Git Bash und Windows PowerShell 5.1. Alle Befehle unten ergeben **normal**, also am Handy freigebbar:

| Regel (§5/§11.2) | als normal durchgelassen | Shell-Semantik bestätigt |
|---|---|---|
| Löschen außerhalb | `env -u X rm -rf /c/…` · `exec -a x rm -rf /c/…` · `timeout 99 rm -rf /c/…` · `nice rm -rf /c/…` (Präfix-Überspringen schluckt das Optionsargument bzw. kennt den Präfix nicht) · `find /c/… -delete` · `npx rimraf C:\…` | `env -u`, `exec -a`, `timeout`, `find -delete` mit `echo`/Testordner |
| Befehlswort aus Variable/Ausdruck | `r${u}m -rf …` · `"$(echo rm)" -rf …` · `"${x:-rm}" -rf …` · `r\m -rf …` · `/usr/bin/r?.exe -rf …` (Glob) · `& "Remove-Item$null" …` · `& "Remove$()-Item" …` · `& ‘Remove-Item’ …` (typografische Anführungszeichen) | alle mit `echo`/`Write-Output` |
| Trennzeichen | `Remove-Item<NBSP>-Recurse<NBSP>C:\…` · `git<NBSP>push<NBSP>--force` · `Remove-Item<VT>-Recurse<VT>C:\…` (PowerShell trennt an NBSP/VT/FF, der Lexer nur an Leerzeichen/Tab) | NBSP und VT mit `Write-Output` |
| Inline-Interpreter | `python3 -c'…rmtree…'` (angehängt) · `node --eval="…rmSync…"` · `node -pe …` | (Interpreter-Semantik dokumentiert) |
| Wrapper | `cmd /c python -c __import__('shutil').rmtree(…)` · `pwsh -c python -c …` · `cmd /c curl -o a.ps1 …` · `cmd /c git -c alias.p=push p …`. `ClassifyWrapper` verwirft alle Wörter mit `-`/`/` und prüft den Rest, dabei gehen `-c`, `-o` und `-Recurse` verloren | – |
| `git -c` | `GIT_CONFIG_COUNT=1 GIT_CONFIG_KEY_0=alias.p GIT_CONFIG_VALUE_0='push --force' git p` · `env GIT_CONFIG_PARAMETERS=… git p` | `GIT_CONFIG_*` im Scratch-Repo |
| Download in Datei | `curl -sLo a.ps1 …` · `curl -fsSLo …` · `iwr … –OutFile a.ps1` (Gedankenstrich) | `curl -sLo` mit `file://`, Gedankenstrich-Parameter in PS 5.1 |
| System | `Start-Process –Verb RunAs …` (Gedankenstrich) | wie oben |

**Warum mittel, nicht hoch:** Die Befehle sind ≤ 150 Zeichen und stehen vollständig im Push. Die „zweite Sicherung“ aus §9 wirkt also. Bei NBSP sieht der Push sogar genau wie ein Hochrisiko-Befehl aus, bietet aber „Einmal erlauben“ an. D10 („Hochrisiko nie per Handy“) ist damit für Tippfehler und Unachtsamkeit nicht erzwungen.

**Empfehlung (Bridge, gemeinsam für Hook und Bridge):**
1. Jedes Zeichen außerhalb von druckbarem ASCII **außerhalb von Anführungszeichen** → unklar (fängt NBSP, VT/FF, Gedankenstriche, typografische Anführungszeichen). Alternativ: Der Lexer trennt an allen Unicode-Leerzeichen und an VT/FF und normalisiert `–—―` zu `-` und `‘’“”` zu Anführungszeichen.
2. Befehlswort mit `$`, `\`, `*`, `?`, `[` irgendwo (nicht nur am Anfang) → unklar.
3. Präfixe: nach `env`, `exec`, `sudo`, `nice`, `timeout`, `nohup`, `stdbuf`, `setsid`, `xargs` jedes Optionsargument → unklar, statt es zu überspringen. `timeout`, `nice`, `stdbuf`, `setsid` in die Präfixliste.
4. Wrapper (`cmd /c`, `pwsh -c`) nicht entflachen, sondern den Rest **mit** Optionen als Befehl prüfen.
5. Inline-Interpreter: Optionen per Präfix (`-c…`, `-e…`, `--eval…`, `-p…`, Kurzoptionsbündel mit `c`/`e`/`p`).
6. curl: jedes Kurzoptionsbündel mit `o`/`O`. Umgebungsvariablen `GIT_CONFIG_*`/`GIT_*` vor `git` → unklar. `find … -delete|-exec|-execdir` → hoch.

### 2.3 M-1b (Rest) · mittel · Secret-Pfade

- `Read C:\Users\…\.claude\.credentials.json` → **normal** (Probe). Hier liegen auf Windows die Claude-Code-Anmeldedaten. Die Datei ist auf diesem PC vorhanden (nur `ls`-Name geprüft). §5 nennt `credentials*`. Der Basisname beginnt aber mit `.`, deshalb greift `StartsWith("credentials")` nicht.
- Wildcards: `cat ~/.claude/s*.json`, `cat ~/.claude/settings.js?n`, `cat .en?`, `cat ~/.claude.jso?` → normal. `SecretLocation`/Basisnamen vergleichen wörtlich.
- Ordner statt Datei: `Grep {path: C:\Users\…\.claude}` und `grep -r token C:\Users\…\.claude` → normal. Beide durchsuchen `settings.json` und `.credentials.json`.

**Empfehlung:** Den ganzen Ordner `.claude\` (außer `projects\…\memory`, falls gebraucht) als Secret-Ort lesen. Dazu `.credentials*`, `.claude.json*` und jede Wildcard in einem Pfad unter `~\.claude`, `~\.ssh` oder `%APPDATA%\Strata` → hoch. Für Grep/Glob: Suchwurzel ist Vorfahre eines Secret-Orts → hoch (oder nur innerhalb des Repos normal).

### 2.4 M-1h (Rest) · mittel · Sicherheitsdateien per Shell schreibbar

Probe, alle **normal**: `Copy-Item evil.exe $env:LOCALAPPDATA\herdr-ha-bridge\hook\herdr-approve.exe` · `Set-Content -Path $env:APPDATA\herdr-ha-bridge\jobs.yaml …` · `cp evil.yaml "$APPDATA/herdr-ha-bridge/jobs.yaml"` · `echo x > .githooks/pre-commit` · `cp x.json .mcp.json` · `cp x.ps1 $PROFILE` · `Copy-Item … $env:USERPROFILE\.claude\hooks\x.json`. Dazu Junctions: `cmd /c mklink /J lnk C:\Users\…\.claude`, `New-Item -ItemType Junction …`, `subst X: …`, danach `Write lnk\settings.json` → normal.

`IsSecurityFile` gilt nur für `Write`/`Edit`/`NotebookEdit`. Für Shell-Wörter prüft der Klassifikator nur `IsSecretPath`. Schwerster Fall: Wer die Hook-Exe überschreibt, lässt **jede** künftige Rückfrage aller Agenten durch. Wer `jobs.yaml` überschreibt, ändert den Katalog beim nächsten Bridge-Start (M-2 Rest). Der Pfad steht im Push. Mittel aus demselben Grund wie M-4.

**Empfehlung:** In `ClassifySegment` jedes Wort zusätzlich gegen `IsSecurityFile` prüfen (lesende Befehle dürfen dann mit hoch einstufen, im Zweifel hoch). `mklink`, `New-Item -ItemType Junction|SymbolicLink|HardLink` und `subst` → hoch. Bridge-/Hook-Ordner per ACL nur für Tobias schreibbar zu machen hilft nicht, weil die Agenten unter seinem Konto laufen (B7).

### 2.5 Niedrig

| # | Befund | Beleg | Empfehlung |
|---|---|---|---|
| N-6 | **Umweg über selbst geschriebene Dateien:** `Write build.ps1` (Push zeigt nur `Write: …\build.ps1`, keinen Inhalt), danach `& .\build.ps1` → beide normal. Ebenso `Edit package.json` + `npm test` oder `Write .git\config` (Alias, `core.fsmonitor`) + `git status` | Probe, `BuildSummary` zeigt bei Write/Edit nur den Pfad | Im Vertrag §9 ausdrücklich als Grenze nennen. Optional: `Write`/`Edit` auf `*.ps1`, `*.sh`, `*.cmd`, `*.bat`, `.git\config`, `package.json` → hoch oder Inhaltsanfang in die Kurzfassung |
| N-7 | MCP-Präfixe ohne Trenner: `query`, `readwrite_file`, `get_or_create_and_publish`, `listen_and_send` → normal. Ein Datenbank-`query` führt beliebiges SQL aus | Probe | Präfix nur mit Trenner (`get_`, `list_`, `search_`, `read_`, `query_` bzw. Wortgrenze). Für generische `query`-Werkzeuge Einzelfallliste |
| N-8 | Git/GitHub ohne `push`: `git config remote.origin.url …`, `git config alias.sync push` + `git sync`, `git config core.hooksPath /dev/null` (schaltet gitleaks ab), `git commit -n`, `git send-pack --force …`, `gh repo delete …`, `gh api -X DELETE …` → normal | Probe | `git config` (schreibend), `send-pack`, `commit -n/--no-verify`, `gh` außer lesenden Unterbefehlen → hoch (Guardrail 13 gilt sinngemäß) |
| N-5 | unverändert (siehe §1) | – | – |

---

## 3. Vorgehen

- Code gelesen: `RiskClassifier`, `ShellLexer`, `ApprovalProtocol.BuildSummary`, `ForeignText.Clean`, `SettingsEditor`, `HerdrMethods` (`SplitTarget`), `JobService` (Laden). Tests: `dotnet build` + `dotnet test HerdrBridge.slnx -c Release` → **603/603 bestanden**.
- Probe: Konsolenprogramm im Scratchpad gegen die gebaute `HerdrBridge.Approval.dll` (≈ 90 Fälle, Kontrollen `Remove-Item -Recurse C:\…`/`git push --force` hoch, `npm test` normal). Befehle nur eingestuft. Shell-Semantik nur mit harmlosen Gegenstücken in einem Scratch-Ordner bzw. Scratch-Git-Repo bestätigt.
- Installierter Stand: Bridge und Hook in `%LOCALAPPDATA%\herdr-ha-bridge\` vom 29.10. 07:08, also nach der letzten Änderung an `HerdrBridge.Approval` (03:42). Nur Zeitstempel verglichen, keinen Hash.
- HA nur lesend: `sensor.agents_pending_approvals`, `binary_sensor.agent_bridge_online`, beide Freigabe-Automationen (Konfiguration und Hash), `script.agents_approval_decide` (nicht vorhanden), `person.tobias`, Suche `last_notification` (kein Companion-Sensor, der Push-Inhalte zurück nach HA spiegelt).
- Audit gelesen, nur die Zeilen vom 29.10. 07:10, Kurzfassungen beim Lesen ausgeblendet.
- Katalog: `%APPDATA%\herdr-ha-bridge\jobs.yaml` (Schlüsselzeilen, `diff` gegen das Repo), `bridge.yaml` nur per grep auf `jobs`/`path`.

## 4. Nicht geprüft

| Punkt | Grund |
|---|---|
| Unter welchem HA-Benutzer ha-mcp läuft (Admin? Tobias' Benutzer?) | über die Lesewerkzeuge nicht sichtbar. Für Weg B in §2.1 entscheidend, für Weg A nicht (Automationen schreiben hat der HA-Agent in 4b nachweislich getan) |
| Ob Claude Code im Auto-Modus `ha_config_set_automation`/`ha_call_event` ohne Rückfrage ausführt | kein Test gegen Agenten erlaubt. Inhalt von `permissions.ask` nur laut Koordinator (Datei nicht gelesen) |
| Weg A/B praktisch | würde `mqtt.publish` bzw. HA-Änderungen erfordern, untersagt |
| M-3 Fremd-Client am Broker | bekannt, Test heute Abend |
| Ob Claude Codes `Grep` versteckte Dateien (`.credentials.json`) durchsucht | nicht gegen einen Agenten getestet. `grep -r` in der Shell tut es |
| Ob Claude Code das Shell-`cwd` nach `cd` außerhalb des Projekts zurücksetzt | betrifft „Löschen innerhalb `cwd`“, nicht getestet |
| PowerShell 7 (`pwsh`) | nur Windows PowerShell 5.1 geprüft. Der Tokenizer ist in diesem Punkt nach meinem Kenntnisstand gleich |
| Projekt-/lokale Settings und Plugins auf fremde `PermissionRequest`-Hooks (§11.3) | Aufgabe des Koordinators vor F-7, Settings nicht gelesen |
| Globale Hook-Registrierung (F-7) | erfolgt erst nach diesem Bericht |
| HA-Tests T1–T7 außer dem Koordinator-Beleg, Android-Darstellung `<small>`, Sperrbildschirm | nur Konfiguration gelesen; Beleg 07:10 deckt T1/T2 teilweise ab |
| Inhalt der Automation-Traces | absichtlich nicht gelesen (enthält ggf. Nonce). Nur `stored_traces: 1` in der Konfiguration geprüft |
| Hash-Gleichheit installierter DLLs mit dem Build | nur Zeitstempel |
| Injection (P5 Punkt 4), Outbox, B3/B8 | Phase 5 bzw. Phase 1 |
