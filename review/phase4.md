# Review Phase 4 – Rückkanal (Freigaben, Stopp, Aufträge)

Stand: 28.10.2026 · Reviewer (P5, frisch, nicht am Bau beteiligt) · Grundlage: `team/review-phase4.md`, Briefing §5/§8/§12/Anhang A, `contracts/approval-v1.md` v1.0.1, `contracts/cmd.schema.json`, `contracts/mqtt-v1.md` v1.1.1, `bridge/`, `tests/bridge/`, `jobs.yaml`, Testprotokolle `team/e2e-phase4.md`, `team/bridge-phase4-done.md`, `team/ha-phase4-done.md`, `phase-reports/phase3.md`. HA nur lesend über MCP (Automationen, Skript, Zustände, Exponierung, Apps). Nichts geändert, keine Kommandos gesendet, keine echten Agenten berührt.

## Ergebnis in Kürze

| Stufe | Anzahl | Befunde |
|---|---|---|
| **hoch** | 2 | H-1 Freigaben (und alle Steuer-Kommandos) ohne Tobias über die HA-API · H-2 Hochrisiko-Liste umgehbar, und die Kürzung im Push verbirgt genau den gefährlichen Teil |
| mittel | 3 | M-1 Lücken der Hochrisiko-Liste (Secret-Pfade, Git, Netz-Skripte, HA-/MCP-Werkzeuge) · M-2 `jobs.yaml` und Freigabe-Zeile von Agenten schreibbar · M-3 Abnahme „falscher MQTT-Benutzer“ offen |
| niedrig | 5 | N-1 bis N-5 |

**Abnahme Phase 4 („kein offener Befund hoch“): derzeit nicht erfüllt.** Beide hohen Befunde lassen sich mit wenig Aufwand beheben (Konfiguration bzw. eine Regel). Empfehlungen stehen beim jeweiligen Befund.

Was gut ist (mit Beleg): Fail-closed-Pfade des Hooks, Pipe-ACL, Nonce-Vergleich in konstanter Zeit, genau einmal entscheiden, Prüfkette für Kommandos, Herdr-Allowlist mit Argumentprüfung, Push nur entsperrt erlaubbar, Recorder-Ausschluss, Exponierung und Secret-Scan. Details in §4.

---

## 1. Befunde „hoch“

### H-1 · Jeder Zugang zur HA-API kann Freigaben erteilen sowie Agenten stoppen, Aufträge starten und Strata schalten. Das gilt auch für Cloud-Agenten mit ha-mcp.

**Beleg**

1. Der interne Mosquitto-Benutzer `homeassistant` ist Superuser und umgeht die ACL (P8, `team/ha-phase3-done.md` §2.5, `phase-reports/phase3.md`). Alles, was HA über `mqtt.publish` sendet, erreicht `herdr/cmd/#`.
2. `mqtt.publish` ist ein normaler HA-Dienst (lesend geprüft: `ha_list_services(domain=mqtt)` → `publish`, `dump`, `reload`).
3. Die Nonce ist für alle HA-Zugänge lesbar. Sie steht retained in `herdr/state/approvals` und als Attribut `approvals[].nonce` in `sensor.agents_pending_approvals` (mqtt-v1 §14.1, `ApprovalPayloads.State`, `ApprovalStore.cs:301–317`). Der Recorder-Ausschluss verhindert nur die Historie, nicht den Live-Zustand.
4. Die Benutzerprüfung „Nur Tobias“ steckt **nur** im Skript `script.agents_approval_decide` (lesend geprüft, Bedingung `context.user_id in [none, tobias]`) und in der Aktions-Automation. Wer `mqtt.publish` direkt aufruft, geht daran vorbei. Die Bridge kann den Absender nicht prüfen (MQTT liefert ihn nicht, und der Absender ist ohnehin `homeassistant`).
5. Der Weg ist praktisch erprobt: Der HA-Agent hat in Phase 3 über ha-mcp `mqtt.publish` auf `herdr/event/…` ausgeführt, und die Nachricht wurde zugestellt (P8 Durchgang 2). Die ha-mcp-App läuft (`81f33d0f_ha_mcp`), ebenso eine Webhook-Proxy-App für Fernzugriff (`81f33d0f_ha_mcp_webhook_proxy`, derzeit gestoppt).
6. Daraus folgt dieser Ablauf: Agent A (Cloud, ha-mcp in einem HA-Bau-Workspace, Auto-Modus) liest `sensor.agents_pending_approvals`. Er findet eine offene Freigabe von Agent B (oder eine eigene aus einem Hintergrund-Subagenten). Dann ruft er `ha_call_service mqtt.publish` mit `{"v":1,"action":"approval","request_id":<neu>,"ts":<jetzt>,"approval_id":…,"nonce":…,"decision":"allow"}` auf. Alle Prüfungen nach approval-v1 §6 bestehen. Dasselbe gilt ohne Nonce für `agent_stop`, `job_run` und `local_ai_mode`. Für Nicht-Admin-Benutzer gilt es über die Tasten (R-1, `team/ha-phase4-done.md` O-3) und vermutlich auch über `mqtt.publish` (siehe §6).

**Warum hoch:** Das verletzt Briefing §8 Grundsatz 1 („Kein Sprachmodell hält zwei Schlüssel“: ein Cloud-Agent mit Web-Zugriff liest fremde Inhalte **und** kann auslösen) und Grundsatz 2 („außer Stopp nur nach einer bewussten Handlung von Tobias“). Es verletzt auch approval-v1 §1.2 („Erlauben nur nach Tobias' Tippen“). Das Restrisiko in approval-v1 §6 („nur bei kompromittiertem HA-Host“) beschreibt die Lage zu eng. Es genügt **jeder** HA-API-Zugang: ha-mcp-Token, Long-Lived-Token, Nicht-Admin-Benutzer. Briefing B6 akzeptiert nur, dass HA-Bau-Agenten Entity-Zustände **sehen**, nicht, dass sie den Rückkanal bedienen.

**Empfehlung** (1 und 2 genügen für die Herabstufung auf „mittel“, der Rest ist Härtung)

1. **Claude-Code-Regel in allen Workspaces mit ha-mcp:** `mcp__HA__ha_call_service` (und `ha_bulk_control`) auf `ask` oder `deny`, nie in einer Allow-Liste und nie im Auto-Modus ohne Rückfrage. Weil das Werkzeug als hoch eingestuft ist (F-4), bleibt die Rückfrage dann am Terminal. Belegen: Settings der HA-Bau-Workspaces und ein Testaufruf in einer Test-Session.
2. **Nonce aus dem Zustand nehmen:** nicht mehr in `herdr/state/approvals` und nicht im Sensor-Attribut, nur im nicht-retained Ereignis `approval_requested`. HA trägt sie in die Aktions-ID des Pushs ein (`HERDR_ALLOW_<approval_id>_<nonce>`), die Aktions-Automation nimmt sie aus dem Ereignis. Die Dashboard-Tasten entfallen oder bekommen die Nonce nur über das Skript, das sie aus dem Ereignis zwischenspeichert. Restleck: Automation-Traces (für Admins und ha-mcp lesbar). Deshalb zusätzlich `trace: stored_traces` klein halten und Punkt 1 umsetzen.
3. ha-mcp mit eigenem Nicht-Admin-Benutzer und, wenn die App das kann, ohne die Domäne `mqtt`. Die Webhook-Proxy-App gestoppt lassen.
4. approval-v1 §6/§9 und Briefing B4/B6 an die tatsächliche Angriffsfläche anpassen („jeder HA-API-Zugang“, nicht „kompromittierter Host“). R-1 dort als bewusst akzeptiertes Restrisiko mit Tobias' Entscheidung festhalten.

### H-2 · Die Hochrisiko-Liste lässt sich mit einfachen Schreibweisen umgehen, und der Push zeigt nur die ersten ~160 Zeichen. Der gefährliche Teil eines langen Befehls ist am Handy unsichtbar.

**Beleg**

- Offline gegen die gebaute `HerdrBridge.Approval.dll` geprüft (Testprogramm im Scratchpad, nicht versioniert). Alle folgenden Fälle stuft `RiskClassifier.ClassifyCommand` als **normal** ein (Kontrollen wie `git push --force`, `Remove-Item -Recurse <außerhalb>`, `irm … | iex` korrekt **hoch**):

  | Gruppe (D10) | als „normal“ durchgelassen |
  |---|---|
  | Löschen außerhalb | ``Re`move-Item -Recurse C:\…`` (PowerShell-Backtick im Befehlswort; der Lexer trennt am Backtick, `ShellLexer.cs:110`) · `& ('Remove'+'-Item') …` · `x=Remove-Item; $x …` · `cmd /c "r^d /s /q C:\…"` (cmd-Caret) · `[IO.Directory]::Delete(…, $true)` · `python -c "…shutil.rmtree(…)"` · `robocopy C:\leer C:\… /MIR` |
  | History umschreiben | `git push --mirr`, `git push --delet origin main`, `git commit --amen`, `git reset --har origin/main` (Git akzeptiert eindeutige Abkürzungen langer Optionen, **in einem Scratch-Repo bestätigt**: `--amen`, `--delet`, `--mirr`, `--har` wirken) · `git -c remote.origin.push=+refs/heads/*:refs/heads/* push` · `git -c alias.p='push --force' p` |
  | Skripte aus dem Netz | `curl … \| python3` · `curl -o a.sh … && bash a.sh` · `iwr … -OutFile a.ps1; ./a.ps1` · `& ([scriptblock]::Create((irm …)))` |
  | System | `Remove-NetFirewallRule`, `New-ItemProperty HKLM:\…` |
  | Secret-Dateien | `C:\Users\…\CLAUDE~1\settings.json` (8.3-Name, **auf diesem PC vorhanden**: `dir /x` zeigt `CLAUDE~1` für `.claude`) · `…\.claude\settings.json.` (Windows entfernt den Endpunkt) · `…\settings.json::$DATA` (Datenstrom) · ebenso `server.pem.` für `Edit`/`Write` |

- Die Kurzfassung im Push ist gekürzt. Die Bridge kürzt `summary` auf 200 Zeichen **ohne Kennzeichen** (`ApprovalProtocol.BuildSummary`, `ForeignText.Truncate`), die Push-Automation weiter auf 157 Zeichen + „…“ (lesend geprüft, Variable `sm`). Erst ab 2000 Zeichen stuft die Bridge einen Befehl als „unklar“ (= hoch) ein (`ApprovalService.HasTruncatedString`). Zwischen ~160 und 1999 Zeichen sieht Tobias den Rest **nirgends** außer am Terminal, auch nicht im Dashboard (dort ebenfalls nur 200 Zeichen ohne „…“).
- Beispiel: `npm run build -- <150 Zeichen harmloser Optionen>; Re`move-Item -Recurse <Dokumente>` erscheint am Handy als „npm run build -- …“ und ist mit „Einmal erlauben“ freigebbar.

**Warum hoch:** approval-v1 §9 nimmt Lücken der Liste bewusst hin („Der Klartext im Push ist die zweite Sicherung“). Die Kürzung hebt diese zweite Sicherung aber genau dann auf, wenn ein manipulierter Agent sie braucht. Zusammen ist D10 („Hochrisiko nie per Handy“) ohne Spur im Push umgehbar. Auslöser ist ein Cloud-Agent nach Prompt-Injection (B1), also das Hauptszenario.

**Empfehlung**

1. **Was das Handy nicht vollständig zeigen kann, ist nicht vom Handy freigebbar:** Shell-Befehle, deren bereinigter Text länger ist als die Push-Anzeige (z. B. > 150 Zeichen), mehrzeilige Befehle und Befehle mit mehreren Segmenten (`;`, `&&`, `|`, Zeilenumbruch) als „unklar“ einstufen (Hook **und** Bridge). Die Bridge setzt bei gekürzter `summary` ein sichtbares „…“.
2. Zusätzlich als „unklar“: Backtick oder `^` innerhalb eines Befehlsworts, Befehlswort aus Variable/Ausdruck (`$x`, `& (…)`, `[…]::`), `git -c`/`--config-env`, Interpreter mit Inline-Code (`python -c`, `node -e`, `perl -e`, `ruby -e`).
3. Die Einzellücken aus M-1 schließen.

---

## 2. Befunde „mittel“

### M-1 · Weitere Lücken der Hochrisiko-Liste

| # | Lücke | Beleg | Empfehlung |
|---|---|---|---|
| a | Git-Abkürzungen | siehe H-2. `ClassifyGit` vergleicht exakt (`RiskClassifier.cs:552, 563, 576, 579`) | lange Optionen per Präfix vergleichen (`"--force".StartsWith(a)` usw. ab 3 Zeichen) |
| b | Secret-Pfade | 8.3-Namen, Endpunkt/Leerzeichen, `::$DATA` (H-2) | Pfad mit `Path.GetFullPath` normalisieren, Endpunkte entfernen, `:`-Datenströme abschneiden; jede Komponente mit `~\d` als „unklar“ |
| c | Netz-Skripte | Download- und Ausführungsmuster sehr eng (`DownloadPattern`/`ExecutePattern`); `python`, `node`, `cmd`, `& ./datei` fehlen; Download-Befehle `Start-BitsTransfer`, `certutil -urlcache`, `bitsadmin` fehlen | Download-Befehl **plus** irgendein weiteres Segment = hoch; Download-Liste erweitern |
| d | HA-Schreibwerkzeuge | `ha_config_delete_dashboard`, `ha_config_delete_dashboard_resource`, `ha_call_event`, `ha_reload_core`, `ha_report_issue` (veröffentlicht nach außen) gelten als normal (offline bestätigt). Die Liste in approval-v1 §5 ist eine Präfixliste, die installierte ha-mcp-Version hat mehr | Umdrehen: bei `mcp__HA__*` nur `ha_get_*`, `ha_search`, `ha_list_*`, `ha_eval_template` normal, alles andere hoch |
| e | MCP-Servername | Nur der Name `HA` (Groß/klein egal) wird erkannt. Derselbe Server unter anderem Namen (`mcp__home-assistant__ha_call_service`) gilt als normal (offline bestätigt) | Werkzeugname ohne Serverpräfix prüfen (`ha_*`) |
| f | Andere MCP-Werkzeuge | Veröffentlichende oder löschende Connector-Werkzeuge (z. B. `…Google_Drive__share_file`, `…trash_file`) sind normal und am Handy freigebbar; Summary zeigt nur 3 Felder à 60 Zeichen | Vertrag ergänzen: MCP-Werkzeuge außerhalb einer kleinen Lese-Allowlist = hoch (oder ausdrücklich als akzeptiert notieren) |
| g | Herdr | `herdr pane close`, `herdr agent send-keys/prompt` an andere Agenten, `herdr workspace/pane rename` gelten als normal | `herdr` mit Ausnahme lesender Unterbefehle = hoch (Herdr-Socket = Vollzugriff, D8) |
| h | Schreiben in Sicherheitsdateien | `Write`/`Edit` auf `jobs.yaml`, `.githooks/*`, `.gitleaks.toml`, `.mcp.json`, PowerShell-Profil, `%LOCALAPPDATA%\herdr-ha-bridge\` (Hook-Exe, Konfiguration, Audit) gelten als normal (offline bestätigt für `jobs.yaml`) | in die Gruppe Secret/System aufnehmen |

### M-2 · `jobs.yaml` und die Freigabe-Zeile können von Agenten geschrieben werden

**Beleg:** `bridge.example.yaml` setzt `jobs.path` auf die Arbeitskopie `%USERPROFILE%\Projekte\ki-leitstand\jobs.yaml`. `FileJobSource` lädt die Datei bei jeder Änderung neu (`JobService.cs:42–56`). Jeder Bau-Agent in diesem Repo kann sie im Auto-Modus ohne Rückfrage ändern (`Write` gilt als normal, M-1h): neuer Job mit beliebigem Prompt, `workdir`, `kind` (beliebiges Wort), `permission_mode` (jedes Wort aus Kleinbuchstaben; `bypassPermissions` ist nur zufällig wegen des Großbuchstabens ausgeschlossen, `WordPattern`). Die Allowlist der Herdr-Methoden leitet sich aus genau dieser Datei ab (`BuildPolicy`), schützt also nicht dagegen. Auch Branch-Wechsel im Repo ändern den Katalog. Auslösen braucht danach nur noch ein `job_run` (über H-1 ohne Tobias, sonst über eine Taste, die nur den Titel zeigt).
Die Sperre `requires`/`marker` („Freigabe: OK von Tobias“) prüft nur, ob eine Zeile mit diesem Text beginnt (`RequiresMet`). Schreiben kann sie der Job-Agent selbst, also ein Cloud-Agent, der Web-Inhalte liest (`voice_research` recherchiert im Netz). Die Sperre ist eine Bitte an das Modell, keine Kontrolle. `voice_implement` bekommt so HA-Schreibzugriff im Auto-Modus, sobald jemand die Zeile schreibt.

**Empfehlung:** `jobs.yaml` außerhalb jedes Agenten-Arbeitsordners betreiben (`%APPDATA%\herdr-ha-bridge\jobs.yaml`, Vorgabe der Bridge). Änderungen nur durch Tobias, z. B. Kopie aus dem Repo nach Durchsicht. Nicht automatisch neu laden oder neu Geladenes erst nach Bestätigung in HA aktivieren. `permission_mode` gegen eine feste Liste (`auto`, `default`, `plan`), `kind` gegen `claude`. Die Freigabe für Schritt 2/3 nicht aus einer vom Agenten schreibbaren Datei ableiten, sondern aus einem Zustand, den nur Tobias setzt (z. B. ein HA-Helfer, den die Bridge liest, oder eine Datei außerhalb des Workspaces).

### M-3 · Abnahmefall „falscher MQTT-Benutzer“ nicht geprüft

**Beleg:** `team/e2e-phase4.md` Test 7: „nicht geprüft“. Die Abnahme Phase 4 verlangt ihn. Er belegt, dass die ACL Fremd-Clients (z. B. `<HASSAGENT_USER>`) von `herdr/cmd/#` **und** vom Lesen der Nonce in `herdr/state/approvals` fernhält. Ungeprüft ist auch, ob Fremd-Clients `herdr/state/approvals` **lesen** können. Ohne Leseschutz läge die Nonce offen.

**Empfehlung:** Test A5 aus `team/ha-phase4-mosquitto.md` mit Tobias am Broker ausführen (`mosquitto_pub`/`_sub` mit `<HASSAGENT_USER>` auf `herdr/cmd/approval` und `herdr/state/approvals`). Erwartet: kein `cmd_result`, kein Empfang.

---

## 3. Befunde „niedrig“

| # | Befund | Beleg | Empfehlung |
|---|---|---|---|
| N-1 | `pane.split` prüft nur `cwd ∈ workdirs`, nicht den Workspace (`HerdrMethods.cs:422`). Der Workspace kommt aus einem eindeutigen Label-Treffer (`JobService.Check`). **Ausnutzbar nur mit Herdr-Zugriff** (Workspaces umbenennen), also B7. Folge: Die Job-Pane landet in einem anderen Workspace; Prompt, Arbeitsordner und Argumente bleiben fest. Ebenso blockiert ein Agent mit gleichem `agent_name` einen Job (DoS) | Code | `MutationPolicy` um `(workspace_label → workspace_id)` des Laufs ergänzen; Label-Treffer zusätzlich gegen die ID vom Start prüfen. Kein Vorrang |
| N-2 | Hook-Registrierung prüft fremde `PermissionRequest`-Hooks nur in `%USERPROFILE%\.claude\settings.json` und nur als Warnung. Ein fremder Hook, dessen Befehl „herdr-approve“ enthält, wird nicht gemeldet, sondern von `RemoveOwn` stillschweigend gelöscht (`SettingsEditor.cs:96, 131`). Projekt-, lokale, verwaltete und Plugin-Hooks werden nicht betrachtet. Sonst fail-closed: falscher Pfad → Hook läuft nicht → Rückfrage bleibt (E2E „Befund beim Aufsetzen“) | Code, E2E | Eigenen Eintrag am exakten Befehl erkennen (Pfad), nicht per Teilstring. Bei fremden Hooks abbrechen statt warnen. Vor F-7 einmal alle `settings*.json` der Workspaces und `/hooks` in einer Sitzung prüfen |
| N-3 | Die Ask-Regeln in `.claude/settings.json` (Push, Remote) sollen eine Entscheidung am Terminal erzwingen. Mit dem Hook werden normale `git push`/`git remote add` am Handy freigebbar | approval-v1 §5 (nur Force-Push ist hoch) | Mit Tobias klären; ggf. `git push` und `git remote` generell als hoch einstufen (Guardrail 13) |
| N-4 | Workspace/Label im Push sind Fremdtext. Ein Agent mit Herdr-Zugriff kann seine Pane umbenennen und sich im Push als anderer Agent ausgeben | `ApprovalStore.TryCreate` übernimmt Labels | Im Push zusätzlich die Herdr-Pane-ID oder `id_stable` anzeigen; gehört zu B7 |
| N-5 | Rate-Limits gelten je Aktion global (1/s), nicht je Absender. Ein Flutender (H-1) blockiert Tobias' echte Kommandos (`rate_limited`) | `CommandProcessor` `_limiter` | Nach H-1 unkritisch; im Audit sichtbar |

---

## 4. Prüfpunkte P5 und Zusatzpunkte

### 4.1 Bedrohungen B1–B9 (Phase-4-Bezug)

| # | Gegenmaßnahme | Stand |
|---|---|---|
| B1 | Leitstand nur Vorschläge (Phase 5). Phase 4: Klartext im Push, Hochrisiko nie per Handy | ✗ siehe **H-2** (Klartext unvollständig, Liste umgehbar) |
| B2 | Expose-Liste ohne Steuer-Entities | ✓ lesend: 50 Entities für `conversation`, keine `select`/`button`/`text`/`sensor.agents_*`, kein Skript, keine Automation. Die vier erlaubten Agenten-/KI-Sensoren sind derzeit **nicht** exponiert (enger als erlaubt, kein Befund) |
| B3 | Strata-Endpunkt (Phase 1) | nicht erneut geprüft (§6) |
| B4 | ACL + Schema/ts/request_id/Nonce in der Bridge | Bridge-Prüfkette ✓ (Code, `CommandTests`, E2E 1–6). ACL für Fremd-Clients ungeprüft (**M-3**). Superuser `homeassistant` → **H-1** |
| B5 | Rate-Limit 30/h je Agent, max. 10 offen, kein „immer erlauben“ | ✓ Code (`ApprovalStore`, Hook gibt nie `updatedPermissions`/`updatedInput` aus, `HookRunner.Output`). Projekt-Allowlists nicht geprüft |
| B6 | ha-mcp nur in HA-Bau-Workspaces | Das reicht seit Phase 4 nicht mehr, siehe **H-1** |
| B7 | gleiches Konto | ✓ Pipe-ACL nur aktueller Benutzer, `FirstPipeInstance`, Client mit `CurrentUserOnly` (`ApprovalService.CreatePipe`, `HookRunner.ConnectAsync`); Herdr-Session-Abgleich über `herdr_socket_path` |
| B8 | Strata ausgehend (Phase 1) | nicht erneut geprüft |
| B9 | „Einmal erlauben“ nur entsperrt | ✓ `authenticationRequired: "true"` (lesend in `automation.agenten_freigabe_push`), E2E 1 am gesperrten FP5. „Ablehnen“ ohne Entsperren ist gewollt (E-H) |

### 4.2 Fail-closed (P5 Punkt 2)

| Fall | Ergebnis | Beleg |
|---|---|---|
| `HERDR_ENV` ≠ 1 | ohne Entscheidung | `HookRunner.cs:143` |
| Bridge weg / Pipe-Timeout 2 s | ohne Entscheidung | `ConnectAsync`, catch in `RunAsync`, E2E-Aufsetzbefund |
| Frist 300 s / Hook-Gesamtfrist 330 s < Hook-Timeout 360 s | ohne Entscheidung, `expired` | `ApprovalProtocol`, `SettingsEditor.TimeoutSeconds`, Tests |
| Hochrisiko | ohne Entscheidung, Hinweis ohne Aktionen | Hook + Bridge unabhängig; E2E 3 |
| kaputtes JSON (Hook-stdin, Pipe, MQTT) | ohne Entscheidung bzw. `bad_json` | `JsonDocument.Parse` in try, `CommandParser` |
| Antwort ohne gültige UUID / `v` ≠ 1 | ohne Entscheidung | `HookRunner.cs:203–213` |
| unbekanntes Werkzeug, unlesbare Eingabe, gekürzte Eingabe ≥ 2000 | hoch | `RiskClassifier.Classify`, `HasTruncatedString` |
| Bridge-Neustart | offene Freigaben verloren → ohne Entscheidung | approval-v1 §10.8 |

Ergebnis: **Kein Pfad liefert „allow“ ohne gültige Entscheidung über MQTT.** Das Problem liegt davor, bei der Frage, wer diese Entscheidung senden kann (H-1).

### 4.3 Allowlist (P5 Punkt 3)

- MQTT: genau fünf Aktionen, `oneOf` mit `additionalProperties: false`, Topic = `action`, retained verworfen, `leitstand_ask` → `not_enabled` (Schema, Parser, Tests). Kein Weg zu einer sechsten Aktion gefunden.
- Herdr: lesende sieben + `agent.read` (visible, ≤ 40), `send_keys` nur `esc`, `prompt` nur Katalogtexte, `split` nur Katalog-Ordner, `start` nur Katalog-Spezifikation; Prüfung **vor** dem Senden (`HerdrMethods.EnsureAllowed`). Schwachstelle: Der Katalog selbst ist schreibbar (**M-2**).
- Hook: gibt nur die zwei Formen aus §4 aus (`HookRunner.Output`).
- Outbox: Phase 5, nicht geprüft.
- Testsuite: `dotnet test tests/bridge/HerdrBridge.Tests -c Release` → **455/455 bestanden** (28.10.2026, lokal).

### 4.4 Secrets und Repo (P5 Punkt 5, soweit ohne Phase 5)

- `gitleaks git` über den ganzen Verlauf: 33 Commits, **keine Funde**.
- `git ls-files`: nichts aus der Nur-lokal-Spalte (`local/`, `logs/`, `bench/results/`, `.env*`, `settings.local`).
- Keine Tailscale- oder privaten IPs und kein `ts.net` in versionierten Dateien (Treffer nur in der gitleaks-Regelbeschreibung).
- `core.hooksPath = .githooks`. Ob der Hook bei fehlendem gitleaks blockiert, habe ich nicht erneut geprüft (Phase 0).
- Nicht gelesen (laut Auftrag): `%USERPROFILE%\.claude.json`, `%APPDATA%\Strata\`, `%LOCALAPPDATA%\Strata\launch\`, Audit-Log und Bridge-Log.

### 4.5 Unbekannt = unbekannt (P5 Punkt 8)

✓ lesend: Die Freigabe-Liste zeigt bei `unavailable` „Freigaben nicht verfügbar – unverifiziert“. Die Steuerung ist nur bei verbundener Bridge aktiv (`agents_unverified`). Jobs zeigen `available:false` mit Grund. Das Skript sendet nichts, wenn die Bridge offline ist, und meldet das. `clock_skew_s` ist ohne Kommando `null`, nicht 0. Kein Befund.

### 4.6 Zusatzpunkte aus `team/review-phase4.md`

| Punkt | Ergebnis |
|---|---|
| R-1 Andere HA-Benutzer lösen MQTT-Tasten aus | bestätigt, Teil von **H-1** (für Stopp/Auftrag/Modus allein „mittel“; zusammen mit der Nonce im Attribut auch für Freigaben) |
| B4/P8 Superuser `homeassistant` | Wirkung: Freigaben, Jobs, Stopp, Modus ohne Tobias durch **jeden** HA-API-Zugang → **H-1** |
| Hochrisiko-Liste | Schreibweisen, Verschachtelung, PowerShell-Aliasse/-Escapes, `Write`/`Edit` auf Secret-Pfade, MCP: **H-2**, **M-1** |
| `pane.split` | prüft den Ordner, nicht den Workspace; nur mit Herdr-Zugriff (B7) ausnutzbar → **N-1** |
| Hook-Registrierung | fail-closed ✓; Prüfung auf fremde erlaubende Hooks unvollständig → **N-2** |
| `jobs.yaml` | Prompt, Workspace, Arbeitsordner und Modus über die Datei manipulierbar, Freigabe-Zeile vom Agenten schreibbar → **M-2**. Über MQTT selbst (Parameter, Prompt) ist nichts manipulierbar: v1 lehnt Parameter ab, Prompt unverändert |

---

## 5. Vorgehen und Testumgebung

- Code gelesen: `HerdrBridge.Approval` (Klassifikator, Lexer, Protokoll), `HerdrApprove` (Hook, Settings-Editor), `Approvals`, `Commands`, `Jobs`, `Herdr/HerdrMethods`, Skripte.
- Hochrisiko-Fälle: kleines Konsolenprogramm im Scratchpad gegen die gebaute `HerdrBridge.Approval.dll`; Befehle wurden nur klassifiziert, **nie ausgeführt**. Die Testdaten nutzen Platzhalterpfade (`C:\Beispiel\ausserhalb`).
- Git-Abkürzungen: im Scratchpad mit eigenem Arbeits- und Bare-Repo (`--dry-run` für Push).
- 8.3-Name: `dir /x` im Benutzerordner (nur Namen gelesen, keinen Dateiinhalt).
- HA nur lesend: `automation.agenten_freigabe_push`, `automation.agenten_freigabe_aktion_vom_handy`, `script.agents_approval_decide`, Zustände der Steuer-Entities, Exponierung, installierte Apps, Dienste der Domäne `mqtt`.
- Keine Herdr-Test-Session angelegt (nicht nötig, die Unit-Werkzeuge genügten), keine Kommandos an MQTT, keine echten Agenten.

## 6. Nicht geprüft

| Punkt | Grund |
|---|---|
| Fremd-Client am Broker (Schreiben auf `herdr/cmd/#`, Lesen von `herdr/state/approvals`) | keine fremden MQTT-Zugangsdaten; siehe M-3 |
| Ob Nicht-Admin-Benutzer `mqtt.publish` aufrufen dürfen | kein Nicht-Admin-Token, und Publizieren ist mir untersagt. Nach meinem Kenntnisstand ist `mqtt.publish` kein Admin-Dienst; die Tasten (R-1) wirken in jedem Fall |
| Ob der Auto-Modus von Claude Code `ha_call_service`/`mqtt.publish` ohne Rückfrage zulässt, und welche Allow-Regeln die HA-Bau-Workspaces haben | deren Settings nicht gelesen (könnten Secrets enthalten); für H-1 entscheidend, Empfehlung 1 erzwingt es unabhängig davon |
| Ob Claude Codes `Read`/`Edit` Pfade mit Endpunkt, `::$DATA` oder 8.3-Namen tatsächlich öffnen | nicht gegen einen Agenten getestet; Windows-Pfadnormalisierung lässt es erwarten |
| Verhalten mehrerer `PermissionRequest`-Hooks (allow setzt sich durch) | nur Doku-Aussage im Vertrag übernommen |
| Globale Hook-Registrierung (F-7) | noch nicht erfolgt; E2E lief nur projektlokal |
| Hook-Timeout und Entscheidungsweg in der Git-Bash-Ausführung über 300 s | nicht live (Unit-Tests decken die Fristen ab) |
| B3, B8 (Strata-Netz), Strata-CLI `local_ai_mode` gegen Fehlbedienung | Phase 1 bzw. nur E2E 5 |
| Injection (P5 Punkt 4) und Outbox | laut Auftrag Phase 5 |
| Pre-Commit-Hook fail-closed, `ANTHROPIC_BASE_URL` | nicht erneut geprüft (Phase 0/5) |
| Audit-Log-Vollständigkeit | Audit-Datei nicht gelesen (enthält Befehls-Kurzfassungen); nur Code geprüft |
| iPhone | kein Empfänger (E-A) |
