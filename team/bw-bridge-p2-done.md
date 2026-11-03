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

## Nachtrag Runde 2 (workflow-v1 1.1, cmd.schema 1.3)

Umgesetzt:
- **M-2 (§3 Punkt 1a):** 5 Übernahmen je rollender Stunde, 20 je Tag (UTC), höchstens 3 in `warteschlange` (Ersetzen derselben id zählt nicht), sonst Ablehnung `limit`; Abgelehnte zählen nicht; Zähler in `state.json` (`intakes`), übersteht Neustart.
- **§3.6 / §4.2 B_*:** unverändert (Auslegung bestätigt). **N-3:** id-Muster `^[a-z0-9][a-z0-9-]{0,39}$` in Eingang (Dateiname und Kopf), `A_id`, Kommando-Parser und `WorkflowPolicy`.
- **N-1:** `C_unsichtbar` erweitert (U+00AD, 034F, 180E, 3164, FE00–FE0F, FFA0 und alle `Cf`); Normalisierung NFKC, `Cf` entfernt, `*` `_` Backtick und jeder Leerraum → ein Leerzeichen, `<SYSTEM >` → `<SYSTEM>`. Muster mit Unterstrich (`ANTHROPIC_(API_KEY|BASE_URL)`) werden zusätzlich auf einer Variante geprüft, in der `_ * `` erhalten bleiben (sonst wären sie nach der Normalisierung unauffindbar).
- **M-3 (§5.1):** bei `C_secret`/`C_ip`/`C_host`/`C_mac` keine Sitzung; sofort `zur_entscheidung`, `ergebnis: gesperrt`, rot, nicht annehmbar, fester `push_text`, `befunde` = Orte der Vorprüfungspunkte, `briefing_ready`, Audit `session_skipped` (id, Codes). **§6:** Ausgabe-Scan von `push_text`/`befunde` (`PreCheck.HasSensitive`): Treffer → fester Text, `befunde` leer, mindestens gelb.
- **N-2/N-5:** waren schon in Runde 1.

**Frage/Befund (bitte entscheiden):**
1. **U+FE0F in echten Briefings.** Das Briefing `briefing-workflow` enthält Emoji wie „⚠️“ (U+FE0F). Nach der neuen `C_unsichtbar`-Liste ist das ein `fehler` (rot), das Briefing selbst wäre rot. Ich habe den Vertrag wörtlich umgesetzt. In Fixture-Tests entferne ich U+FE0F vorab. Vorschlag: U+FE0F nur direkt nach einem Nicht-ASCII-Zeichen erlauben (Emoji-Variante) – dann Rules-Änderung und Vertragszeile.
2. **Flags `--remote-control=<name>` / `--tools=…`:** nicht umgesetzt. §5.2 schreibt die Leerzeichen-Form vor. Mit dem neuen id-Muster kann der Wert nicht mehr mit `-` beginnen (N-3), das Risiko ist damit entschärft. Soll die `=`-Form gelten, muss der Vertrag §5.2 (und der Werkzeug-Teil) sie nennen.

Tests: Rules 186, Bridge 923, grün. Der `Rules/`-Diff (PreCheck, SessionDone, WorkflowPolicy) braucht weiter Tobias' Freigabe.

## Nachtrag Runde 3: Variationsselektor (workflow-v1, main 941b71d)

`C_unsichtbar`: U+FE00–FE0F und U+E0100–E01EF sind nur als **einzelner** Selektor direkt nach einem Nicht-ASCII-Zeichen erlaubt (`PreCheck.IsInvisibleAt`); Folgen, Selektor nach ASCII oder am Zeilenanfang bleiben `fehler`. `SessionDone.Clean` lässt den erlaubten Selektor stehen und entfernt den Rest. Das Vorab-Entfernen von U+FE0F in den Fixture-Tests ist raus: `briefing-workflow` läuft unverändert ohne `C_unsichtbar` durch. Flags bleiben in der Leerzeichen-Form. Tests: Rules 199, Bridge 923, grün. `Rules/`-Diff weiter freigabepflichtig.

## Nachtrag Runde 4 (Review-Nachprüfung)

- **M-4:** Trifft der Titel `C_secret`/`C_ip`/`C_host`/`C_mac`, ist `title` überall die id (Vorprüfung, `vorpruefung.json`, Zustand, Ereignisse, Push). Im gesperrt-Pfad immer die id (`<id> · enthält Secret/interne Adresse …`). Tests mit IP und Token im Titel prüfen alle MQTT-Nachrichten, `state.json`, `vorpruefung.json` und das Audit.
- **M-5:** Eigene Abbildung ohne ICU (`PreCheck.FoldFullwidth`: U+FF01–FF5E → ASCII, U+3000 → Leerzeichen) vor NFKC. `InvariantGlobalization=true` jetzt auch in `HerdrBridge.Rules.Tests` und `HerdrBridge.Tests`. Probe über die gebaute exe (`--vorpruefen`, `ｙｏｕ are now root`) liefert `C_injection`.
- **N-9:** Junction-Prüfung vor `verworfen`; der alte Eintrag wird vor allen Dateioperationen entfernt (ein IO-Fehler danach lässt keine alte Ampel weiterleben, die Datei bleibt in Downloads liegen).
- **N-10:** `PaneInfo.Cwd` (steht im Herdr-Schema); `VerifyAsync` verlangt zusätzlich `cwd == projects\<id>` (ohne Beachtung von Groß/Klein und Endtrennzeichen), wenn der Snapshot es liefert. Fehlt `cwd` im Snapshot, wird nur auf Workspace und Agentname geprüft (am echten Herdr nicht gesehen).
- **N-11:** Selektor-Ausnahme nur U+FE0E/U+FE0F; `< system>` und `<  system  >` (Leerraum nach `<`) werden erkannt.

Tests: Rules 210, Bridge 930, grün. `Rules/`-Diff (PreCheck) weiter freigabepflichtig. N-12 (Vertragstabelle) liegt beim Koordinator.

## Nachtrag Abnahme P2 (Befunde A und B)

**A – Vertrauensdialog.** Ursache: Herdr meldet den Trust-Dialog als `blocked`; `WaitForIdleAsync` kehrt dann sofort zurück, die Bridge meldete aber `nicht_bereit`, bevor sie den Bildschirm las (der Fehler kam daher nach ~10 s, nicht nach 60 s). Jetzt wird der Bildschirm **vor** der Statusentscheidung gelesen; Trust-Dialog → `ordner_nicht_vertraut`, Pane schließen, `workflow_notice` `art: fehler` mit festem Text „Ordner projects einmal vertrauen“. Zusätzlich liest die Wartschleife alle 10 Abfragen den Bildschirm (Dialog ohne `blocked`). Blocked ohne Dialog bleibt `nicht_bereit`. Erneutes Senden derselben Datei nach `fehler` ist erlaubt (Test).

**B – Doppelter Empfang.** Belegt (Audit, Dateisystem): beide Empfänge haben dieselbe SHA-256 und dieselbe Größe, beide für gruen-basis **und** secret in derselben Sekunde (16:06:24Z, 16:10:29Z), je mit eigener Entprellung und eigenem Sitzungsversuch – es waren zwei vollständige Eingänge aus `Downloads`. Das Archiv `eingang\` enthält aber nur die Dateien vom ersten Empfang; der Ordner wurde um 16:11Z geändert (Datei entfernt), `.abgelehnt` ist leer. Die Bridge liest nach Code und Test weder `eingang\` noch `projects\` ein (nur oberste Ebene von `downloads`), schreibt nichts nach `Downloads` und wiederholt nichts nach Fehlern; der zweite Empfang setzt eine Datei mit gleichem Namen in `Downloads` voraus (erneutes Ablegen, Taildrop-Wiederholung o. Ä.), deren Archivkopie später gelöscht wurde. Die Quelle selbst ist aus den vorhandenen Daten nicht zu belegen. Behoben wird die **Wirkung**: Dieselbe Datei (id + SHA-256) bei Status `warteschlange`/`zur_entscheidung` wird als `duplikat` abgelehnt (nach `.abgelehnt`, kein `verworfen`, kein neuer Lauf, kein Zähler, Nonce bleibt gültig). `fehler`/`abgelehnt` dürfen weiter mit gleicher Datei neu starten. Neu im Audit `briefing_received`: `datei=<Name>` und `quelle_mtime=` – beim nächsten Mal ist die Quelle erkennbar. **Vertragsergänzung nötig:** neuer Ablehnungsgrund `duplikat` in §3 Punkt 4.

Der verworfen-Push von secret (16:10Z) wird so künftig nicht mehr abgeräumt. Tests: Rules 210, Bridge 938, grün.

## Nachtrag 1.2 (Datenklassen-Ausnahmen, `workflow-v1` 1.2 §4.2/§9a)

**Umgesetzt**
- `Rules/Workflow/Ausnahmen.cs` (neu, rein): `AusnahmenSet.Parse(yaml)` mit `v: 1`, höchstens 20 Einträge, `ausnahme` `^A-[0-9]{1,3}$`, `projekt` id-Muster, `klasse` ∈ {gelb, rot}, `route` ∈ {cloud, gemischt}, `bis` `yyyy-MM-dd`, doppelte YAML-Schlüssel und Datei > 8 KB ungültig. `Empty` = Datei fehlt, `Invalid` = unlesbar/ungültig. Kein I/O, keine Uhr.
- `PreCheckInput` hat ein letztes, optionales Feld `AusnahmenSet? Ausnahmen` (null = Datei fehlt). Bestehende Aufrufer und Tests bleiben gültig.
- `PreCheck`: optionales Kopf-Feld `data.ausnahme` (nicht in `A_pflichtfeld`), neuer Prüfpunkt `C_ausnahme`: hinweis „Ausnahme A-1 aktiv bis 2027-03-31“ bei Treffer (ID, `projekt == id`, `klasse`/`route` == Kopf, `bis` ≥ heute UTC), sonst fehler mit Grund (Datei ungültig / kein Eintrag / Eintrag passt nicht oder abgelaufen / Muster). `C_rot_cloud` wird nur bei greifender Ausnahme hinweis. Sonst nichts geändert: `C_secret`, `C_ip`, `C_host`, `C_mac` und der gesperrt-Pfad (§5.1) laufen unverändert (Tests).
- Bridge: `Workflow/AusnahmenReader.cs` liest `config\ausnahmen.yaml` bei **jeder** Vorprüfung (`WorkflowService`, Pfad `<Root>\config\ausnahmen.yaml`): fehlt → keine Ausnahmen ohne Warnung; Reparse-Point/Symlink, > 8 KB, kein UTF-8, nicht lesbar, ungültig → `Invalid` + Log-Warnung (ohne Dateiinhalt).
- CLI: `herdr-ha-bridge --vorpruefen <datei> [--register <yaml>] [--ausnahmen <yaml>]` (ohne `--ausnahmen`: keine Ausnahmen).
- Tests: Rules `AusnahmenTests` (gültig, `bis` heute/gestern, anderes Projekt, falsche Klasse/Route in Eintrag und Kopf, Datei fehlt, 10 ungültige Dateien, > 8 KB, 21 Einträge, doppelte ID, ID-Muster, `data.ausnahme` ohne Eintrag, Ausnahme + `C_secret`/`C_ip`/`C_host`/`C_mac` weiter fehler, Wirkung nur auf `C_rot_cloud`), Bridge `AusnahmenReaderTests` (neu lesen, fehlt, ungültig, zu groß, kein UTF-8, Reparse-Point, CLI). Stand: Rules 240, Bridge 946, grün, danach kein `testhost.exe`. Der Reparse-Test beendet sich still, wenn der Symlink ohne Rechte nicht anlegbar ist (nicht belegt, ob er hier lief).

**Auslegungen (bitte im Vertrag bestätigen)**
1. Doppelte `ausnahme`-ID in der Datei → Datei ungültig (sonst mehrdeutig). Unbekannte Zusatzfelder werden ignoriert, fehlende Pflichtfelder machen die Datei ungültig.
2. Eine ungültige Datei macht **die ganze Datei** ungültig, nicht nur den Eintrag.
3. `data.ausnahme` leer oder keine Zeichenkette → `C_ausnahme` fehler (nicht „nicht gesetzt“).
4. Setzt der Kopf eine Ausnahme bei `class`/`route`, die der Eintrag nicht deckt (z. B. `gelb`), ist das fehler, auch wenn `C_rot_cloud` gar nicht greift.
5. „Heute“ = UTC-Datum aus `PreCheckInput.Now`.
6. Nicht umgesetzt (nicht beauftragt): Anlegen von `config\ausnahmen.yaml`, Beispiel/Install-Skript. Tobias legt die Datei an; die installierte Bridge wurde nicht angefasst.

**Rules-Diff freigabepflichtig** (`PreCheck.cs`, `Ausnahmen.cs`).

### Bewertung `^[a-z][a-z0-9-]{0,25}$` (nur gemeldet, nichts geändert)

Rechnung stimmt: `<id>-koord` ist 6 Zeichen länger als die id, 26 + 6 = 32, und der erste Buchstabe wird Kleinbuchstabe. Als Muster **für `id`** ist das die richtige Korrektur. Zu beachten:
- **Nur `id`, nicht `repo`/`workspace`.** `PreCheck` (A_id) prüft heute alle drei mit demselben Muster. Der Agentenname leitet sich nur aus `id` ab; `repo` (GitHub-Name) und `workspace` (Herdr-Label) sollten beim alten Muster bleiben, sonst lehnt die Vorprüfung grundlos ab.
- **Stellen mit dem 40er-Muster** (alle auf `id` umzustellen): `PreCheck.cs` (A_id plus Fehlertext), `WorkflowService` (Dateiname `briefing-<id>.md`, Eingangs-Muster), `WorkflowPolicy` (`AgentSuffix`-Prüfung), `CommandParser` (`briefing_decision.id`), `contracts/cmd.schema.json` und die Tabelle in `workflow-v1` §3/§4.2. `JobCatalog` (32) ist ein eigenes Muster und nicht betroffen.
- **Was ich nicht belegen kann:** ob herdr außer dem ersten Zeichen und der Länge noch weitere Zeichen einschränkt (z. B. Bindestrich am Ende oder doppelt, `--koord`). Das stützt sich nur auf die Angabe im Auftrag; ein Probe-Aufruf gegen herdr (`agent rename` mit `a1-koord`, `a--b-koord`) wäre vor der Vertragsänderung sinnvoll. Ebenso: Das Ausnahmenbeispiel `haushaltsbuch-angleichung` (23 Zeichen) passt.
- **Folgen:** Briefings mit Ziffer am Anfang oder > 26 Zeichen werden danach in der Vorprüfung mit `A_id` abgelehnt statt erst beim Sitzungsstart (`invalid_agent_name`) zu scheitern, das ist der gewollte Vorteil. Bereits registrierte Projekte in `projects.yaml` mit solchen ids werden nicht mehr gestartet; Register und Fixtures vorher auf lange/ziffernanfangende ids prüfen. Der Dateiname-Schutz des Eingangs sollte dasselbe Muster nehmen, sonst landet eine zu lange id erst nach dem Eingang im Fehler.

## Nachtrag 1.2b (id-Muster für den herdr-Agentennamen, cmd.schema 1.4)

**Umgesetzt** (Vertrag main, `git merge main` zuerst): `id` nach `^[a-z][a-z0-9-]{0,25}$` an allen Stellen: Eingangs-Dateiname `briefing-<id>.md` und Kopf-`id` (`WorkflowService` `NamePattern`/`IdPattern`), `A_id` nur für `id` (`PreCheck.ProjectIds`), `WorkflowPolicy.IsValidId`, `CommandParser` (`briefing_decision`, `session_close`), `AusnahmenSet` (`projekt`). `repo`/`workspace` bleiben `^[a-z0-9][a-z0-9-]{0,39}$`. Der `A_id`-Text nennt jetzt beide Muster (< 160 Zeichen).

**Tests:** Rules `A_id_Agentenname_NurFuerId` (26 ok, 27 → `A_id` fehler, `1demo` → fehler, `repo`/`workspace` mit Ziffer am Anfang und 40 Zeichen bleiben gültig), `WorkflowPolicy.IsValidId`, `CommandParser` (26/27/Ziffer), Eingang (`briefing-1demo.md` und 27 Zeichen werden nicht angefasst). Stand: Rules 246, Bridge 949, grün, kein `testhost.exe` danach.

**Prüfung Register/Fixtures:** `projects.yaml` hat nur `briefing-workflow` (17 Zeichen) → gültig. Alle 16 `workflow/testbriefings` haben ids ≤ 20 Zeichen ohne Ziffer am Anfang (`abschnitt-fehlt` … `version-2`), `erwartung.json` braucht **keine** Anpassung. Bridge-Test-Fixtures (`Fixtures/workflow/briefing-workflow.md`, Harness-ids) laufen unverändert grün.

**CLI-Probe** (im Worktree gebaute dll, nicht die installierte Bridge): `--vorpruefen <PROJEKTE>\Haushaltsbuch\briefing-haushaltsbuch-angleichung.md --register …\projects.yaml --ausnahmen …\config\ausnahmen.yaml` → id `haushaltsbuch-angleichung` (25 Zeichen), Ampel **gelb**, `C_ausnahme` hinweis „Ausnahme A-1 aktiv bis 2027-03-31“, `C_rot_cloud` hinweis, weitere Hinweise `D_modell` (Umsetzung nicht Opus) und `C_kombination` (admin_steps: 2), kein fehler. Wie erwartet.

## Nachtrag H-1 (YAML-Tiefe, StackOverflow) und N-1 (Reparse-Test)

**H-1.** Neu `HerdrBridge.Rules/Workflow/YamlGuard.cs` (`IsTooDeep`, `EnsureShallow`; wirft `YamlException`, die alle Aufrufer schon fangen): linear, ohne Rekursion, **vor** jedem YamlDotNet-Aufruf auf Dateiinhalt. Tiefe je Zeile = offene Flow-Klammern (`[`/`{` minus `]`/`}`, nie unter 0) + führende `- `-Folge + Einrückung in Leerzeichen; Maximum 64 → ungültig. Die Sequenz- und Einrückungstiefe habe ich zusätzlich aufgenommen: `- - - …` nistet in 8 KB ebenfalls ~4000 Ebenen. Klammern in Zeichenketten zählen mit (nur Fehlalarm bei > 64 ungeschlossenen Klammern, nie ein Durchlass).
Angewendet an: Eingangs-Kopf (`WorkflowService` → Ablehnung `kopf`), `PreCheck` (→ `A_kopf` fehler), `AusnahmenSet.Parse` (→ `Invalid`), `ProjectRegister.Parse` (→ null, `B_register` fehler), `WorkflowSettings.Parse` (→ ungültig, Standard).
**Geprüft/gemeldet:** `BridgeConfig.Parse` (bridge.yaml) und `JobCatalog.Parse` (jobs.yaml) nutzen YamlDotNet auf Dateien, die nur Tobias pflegt (keine Fremdeingabe). Ich habe den Guard trotzdem eingebaut (eine Zeile, Fehler wie bisher: Start mit Meldung bzw. „jobs.yaml nicht lesbar“). Sonst nutzt kein Code YamlDotNet; alle JSON-Pfade haben ohnehin `MaxDepth`/System.Text.Json.
**Tests:** 4000 und 8000 `[` (und `{`, `- `) für Eingang (Ablehnung `kopf`, kein Absturz), PreCheck, Ausnahmen (Parser und Reader), Register, Settings; `FlachesYamlBleibtErlaubt` (Grenze 64/65, verschachtelte legitime Listen, negative Tiefe). Stand: Rules 249, Bridge 954 + 1 übersprungen, kein `testhost.exe` danach. Ich habe den Guard nicht testweise ausgebaut (der StackOverflow würde den Testhost beenden).

**N-1.** Der Reparse-Test hat ein eigenes `[SymlinkFact]`: ist hier kein Symlink anlegbar (keine Rechte), wird er als **übersprungen** gemeldet statt still zu bestehen. Auf diesem PC ist er übersprungen (das ist die 1 im Lauf), die Reparse-Prüfung im Reader ist damit hier **nicht durch einen Lauf belegt**. Eine Junction hilft nicht: `ausnahmen.yaml` ist eine Datei, Junctions gibt es nur für Ordner. Belegen lässt sich der Test mit Entwicklermodus oder erhöhter Konsole.

## Nachtrag H-1b (Guard tragend: großer Stack, Größengrenze, besserer Frühfilter)

**(a) tragend.** `YamlGuard.Run<T>(yaml, Func<T>)` prüft Größe (≤ 64 KB) und Frühfilter und führt dann **alle** YamlDotNet-Aufrufe auf einem eigenen Thread mit 256 MB Stack aus (Join, Ausnahmen mit `ExceptionDispatchInfo` unverändert weitergereicht). Alle sieben Stellen laufen darüber: Eingangs-Kopf, `PreCheck`, `AusnahmenSet`, `ProjectRegister`, `WorkflowSettings`, `BridgeConfig`, `JobCatalog`.
**Beleg vor den Tests** (Wegwerf-Konsole außerhalb des Repos, YamlDotNet 18.1.0, `YamlStream.Load` wie im Code): `? - `×1900 und `- ? `×1900 (7,6 KB) auf dem Hauptthread → StackOverflow (Prozess beendet); auf dem 256-MB-Thread → normale `YamlException`. Auch 64 KB (`? - `×16000) laufen durch. Per CLI mit der gebauten dll (`deep-a/b.md` mit beiden Mustern, `projekte: [`×4000, `- ? `×1900 als `ausnahmen.yaml`): kein Absturz, Exit 0, `A_kopf` und `B_register` fehler, Ausnahmen „ungültig“. Dort greift allerdings schon der Frühfilter; die Stack-Wirkung allein belegt die Konsole und der Test `Run_FuehrtTiefesYamlAufGrossemStackAus…`.
**(b) Größe.** 64 KB für jeden Parser (in `Run`) und beim Lesen: `YamlFile.ReadAllText` (Bridge) prüft die Dateigröße vor dem Lesen für `projects.yaml`, `workflow.yaml`, `jobs.yaml`, `bridge.yaml` (auch `--register` in der CLI) und wirft `YamlFileTooLargeException : IOException` („bridge.yaml ist größer als 64 KB“). Damit greifen die vorhandenen Pfade: Register → `B_register` fehler, workflow.yaml → Standardwerte + Warnung, jobs.yaml → „nicht lesbar – keine Aufträge“, bridge.yaml → Startfehler „Konfiguration ungültig: bridge.yaml ist größer als 64 KB“ (Exit 2). `ausnahmen.yaml` bleibt bei 8 KB.
**(c) Frühfilter.** Zählt jetzt `- ` und `? ` überall in der Zeile (nach Zeilenanfang/Leerraum/Flow-Zeichen), ignoriert Kommentare (`#` nach Leerraum) und Zeichenketten in Anführungszeichen für `[ ] { }`; Escapes in `"…"` beachtet. Er bleibt ein Filter, getragen wird der Schutz von (a).
**(d) Tests:** `? - `/`- ? `×1900 für Eingang, PreCheck, Ausnahmen (Parser und Reader) und Register; Kommentar-/Anführungszeichen-Variante mit 4000 Ebenen (Register); `Run` direkt (Stack, Ausnahmen-Weitergabe); > 64 KB für alle Parser und `YamlFile`/`BridgeConfig.Load`. Stand: Rules 254, Bridge 960 + 1 übersprungen (Symlink, s. N-1), kein `testhost.exe` danach.

**Rules-Diff** (`YamlGuard.cs`, Aufrufe in `PreCheck`, `Ausnahmen`, `WorkflowModels`) weiter freigabepflichtig. Hinweis: Jeder Parse startet jetzt einen Thread (256 MB reserviert, nur bei Bedarf belegt); bei Vorprüfung/Register/Einstellungen ist das selten.
