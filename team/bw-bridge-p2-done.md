# Übergabe Bridge-Entwickler: briefing-workflow P2

Branch `bridge-dev`, nichts gepusht, nicht nach main gemergt. Geändert nur in `bridge/**`, `tests/bridge/**`, dieser Datei.

## Was

1. **Allowlist nach `HerdrBridge.Rules`** (Ä6): `HerdrMethods`, `MutationPolicy`, `AgentStartSpec`, `SplitTarget`, `HerdrMethodNotAllowedException` mit unverändertem Namespace `HerdrBridge.Herdr` (keine Testanpassung nötig, keine Assert geändert). Neu `WorkflowPolicy` (§5.5): `workspace.create`, `pane.split` mit `env`, `agent.start`, `agent.prompt`, `pane.close`; Zustand (Workspace, eigene Panes, gerenderte Prompts) führt die Bridge nach, Ordnerprüfung kommt als Delegate (Rules ohne I/O).
2. **Vorprüfer** `PreCheck` (Rules): alle Codes/Stufen aus §4.2, Muster §4.3 als öffentliche Konstanten. Secret-Muster als Delegate (`Func<string,bool>`), daher keine Abhängigkeit Rules → Approval.
3. **`SessionDone`** (Rules, §6): Prüfung, Bereinigung, wirksame Ampel, `AnnehmenErlaubt`. Dazu `ProjectRegister` (§8) und `WorkflowSettings` (§9) als reine Parser (YamlDotNet in Rules).
4. **Eingang, Sitzungen, Kommandos, MQTT**: `bridge/src/HerdrBridge/Workflow/` (`WorkflowService`, `WorkflowHost`, `WorkflowState`, `PreCheckCli`). Kommandos `briefing_decision`, `session_close` (Parser, Allowlist, Rate-Limit 1/s, `not_allowed`), Topics, Discovery `sensor.workflow_briefings`, Audit §7.5, `workflow:` in `bridge.example.yaml` (`enabled: false`).
5. **CLI** `herdr-ha-bridge --vorpruefen <datei> [--register <yaml>]`: JSON auf stdout, kein MQTT/Herdr/Schreibzugriff.

## Tests (Zahlen)

- Rules: 161 (vorher 42) – Allowlist je Zeile, Vorprüfer je Code, session-done je Feld.
- Bridge: 898 grün + 1 Skip (vorher 857) – Eingang, Sitzungen, Zeitlimit 45/120 min, Limits, Entscheidung, Manipulation der Kopien, `enabled:false`, Fixture `briefing-workflow` (keine `fehler`, kein `C_injection`; Ampel gelb).
- Daten-Test über `workflow/testbriefings/erwartung.json`: Skip mit Grund, Ordner fehlt im Worktree. Koordinator lässt ihn bei der Integration laufen.
- `JobCatalogTests.RepoCatalog_ParsesThreeVoiceJobs` war grün.

## Abweichungen / Auslegungen (bitte prüfen)

1. **Widerspruch §3.6 / §5.1**: §3.6 lehnt bei Status `warteschlange` mit `in_pruefung` ab, §5.1 sagt, ein neueres Briefing ersetzt ein wartendes. Umgesetzt: `warteschlange` wird ersetzt, nur `pruefung` → `in_pruefung`.
2. **B_workspace / B_repo / B_port** als Kollisionsprüfung gelesen (Wert ist Label/reserviert/bei anderem Projekt vergeben → `fehler`). Der eigene Registereintrag (gleiche Projekt-id) zählt nicht als Kollision; sonst wäre `briefing-workflow` selbst rot. Ohne Herdr-Labels: `B_workspace` = `nicht_geprueft`.
3. `agent.prompt` geht an das Ziel `<id>-koord` (Name, wie im Vertrag); nicht per Pane-ID. Ob Herdr Namen als `target` akzeptiert, ist an echtem Herdr nicht geprüft.
4. `workspace.create`-Antwort wird als `result.workspace.workspace_id` gelesen (analog `pane.split`); Schema-Beleg nur indirekt.
5. `agent.send_keys` (esc) bleibt wie bisher ohne Zielbindung (sonst bräche `agent_stop`); die Workflow-Bridge übergibt nur die eigene Pane.
6. Doppelte YAML-Schlüssel im Kopf → `kopf`/`A_kopf` (über `YamlStream`).
7. Unvollständige Läufe (Zeitlimit, Pane weg, `session_close`) bekommen mindestens Ampel gelb; feste Dateien werden bei Startversuch nachgeladen, wenn sie beim Start fehlten.
8. Symlink-Ablehnung (`link`) ist nicht getestet (Windows braucht Rechte).
9. Feste Dateien/State liegen unter `workflow.data_dir` (Standard `%APPDATA%\herdr-ha-bridge\workflow`), zusätzlich Konfig `scan_s`, `stable_s`.

## Offen

- Echter Herdr-/MQTT-Lauf nicht gemacht (Auftrag: nur Fakes). HA-Seite (Push, Aktionen) nicht Teil.
- `Rules/`-Diff braucht Tobias' Freigabe.
- Hinweis: Hängende Testläufe wegen `working`-Fake (Endlosschleife) waren die Ursache des Commit-Limit-Absturzes; Harness ist behoben (`Working` statt `StartStatus`).

## Nachtrag: Review-Korrekturen (review/bw-p2.md)

Umgesetzt, ohne Vertragsänderung:
- **H-1:** Ziffern-Regexe in PreCheck/SessionDone nur noch `[0-9]`, `int.TryParse`; `PreCheck.Run` fail-closed (jede Ausnahme → rot, `A_kopf` „Vorprüfung fehlgeschlagen“). Im Eingang läuft die Vorprüfung jetzt **vor** Verwerfen, `ArchiveOld`, Verschieben und Kopieren.
- **H-2:** Vor `esc`, `pane.close`, „lebt noch“ und `session_close` prüft die Bridge frisch aus dem Snapshot: Pane liegt im Workspace mit Label `workflow`, ein Agent darin heißt `<id>-koord`. Sonst gilt die Sitzung als `abgebrochen` und die Pane wird nie angefasst. Nach einem Neustart nimmt die Policy gespeicherte Panes erst nach dieser Prüfung als eigene an.
- **M-1:** `agent.prompt` geht an die eigene `pane_id`; die Policy verlangt `OwnsPane` und den Text zur id dieser Pane (Name als Ziel ist abgelehnt). Vertragsstelle §5.5/§5.2 Schritt 5 sollte entsprechend präzisiert werden (Ziel = Pane).
- **N-2:** `ergebnis` ≠ `fertig` ergibt mindestens gelb. **N-4:** Workflow-Esc über `HerdrClient.SendWorkflowEscAsync` (nur `OwnsPane`), `agent_stop` unverändert. **N-5:** Leer nach Bereinigung → `session-done.json` ungültig (`leer_nach_bereinigung`). **N-7:** Hardlink (Linkanzahl > 1) und Junction als Projektordner → Ablehnung `link`. **N-8:** unlesbares `state.json` → Sicherung `.defekt-<ts>`, `.tmp` als Rückfall, `workflow_notice` `fehler`.

Nicht umgesetzt (wartet auf Tobias/Vertrag): M-2, M-3, N-1, N-3. N-6 hingenommen.

Tests: Rules 166, Bridge 910, alle grün (`--blame-hang-timeout 60s`, einzeln). Neu u. a. Vollbreite-/arabische Ziffern, riesige Phasennummer, Prüfer-Ausnahme, gleiche `pane_id` in anderem Workspace, fremder Agentname, Neustart mit fremder Pane, `session_close` auf fremde Pane, Prompt-Ziel, Hardlink/Junction, defektes `state.json`. Der `Rules/`-Diff (PreCheck, SessionDone, WorkflowPolicy) braucht weiter Tobias' Freigabe.
