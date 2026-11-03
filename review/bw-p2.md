# Review briefing-workflow P2: Bridge, Rules, Annahme-Rechte (P5)

Reviewer: frisch gestartet, 03.11.2026. Umfang nach `team/bw-review-p2.md`. Gegenstand: main `f3205bb..4b4842c` (Merge `db6d6a1`, Korrekturen `e55f9e9`, `d23a54c`). Grundlage: `contracts/workflow-v1.md` 1.0, `contracts/cmd.schema.json` 1.2, Übergaben `team/bw-bridge-p2-done.md`, `team/bw-werkzeug-p2-done.md`, `team/bw-ha-p2-done.md`. Ich habe gezielt gelesen: `WorkflowPolicy.cs`, `HerdrMethods.cs` (Diff gegen den alten Stand), `PreCheck.cs` (Kopf, Struktur, Inhalt, Normalisierung), `SessionDone.cs`, `WorkflowService.cs` (vollständig), `WorkflowState.cs`, `WorkflowHost.cs`, `PreCheckCli.cs` sowie die Diffs in Commands, Audit, Discovery, Config und HerdrClient. Dazu die Prompt-Vorlage, die Settings-Vorlage und die installierte `annahme-settings.json`. Den Vorprüfer habe ich mit eigenen Dateien über `herdr-ha-bridge --vorpruefen` im Scratch-Ordner geprüft. Im Repo habe ich nichts geändert.

**Ergebnis:** Zwei Befunde „hoch“, also **`workflow.enabled: true` vorerst nicht setzen**. Beide lassen sich mit wenig Aufwand beheben.
- **H-1:** Ein Briefing kann eine Ausnahme im Vorprüfer auslösen. Ich habe das reproduziert. Die Bridge hat die Datei dann schon in den Projektordner gelegt, ihr Zustand bleibt aber beim alten Briefing. So lässt sich die bindende Vorprüfung umgehen.
- **H-2:** `pane.close` und `esc` hängen nur an der gespeicherten `pane_id`. Nach einem Herdr-Neustart kann diese ID zu einer fremden Pane gehören.

Der Rules-Diff ist darüber hinaus sauber. Die Allowlist ist unverändert umgezogen, die neuen Methoden sind eng geprüft. Meine Empfehlung für Tobias' Freigabe: **erst nach den Korrekturen von H-1 (PreCheck) und M-1 (Prompt-Ziel, WorkflowPolicy).**

**Tests:** `cd bridge; dotnet test HerdrBridge.slnx --blame-hang-timeout 60s`, einmal gelaufen, Exit-Code 0: Rules **161/161**, Bridge **899/899** grün, 0 übersprungen. Der Datentest mit den Testbriefings lief also mit. Danach lief kein `testhost.exe` mehr (`tasklist` ohne Treffer), `taskkill` war nicht nötig.

## Geprüft ohne Befund

1. **Allowlist-Umzug:** Gegenüber `f3205bb` ist die Logik von `HerdrMethods` gleich geblieben. Neu sind nur die Workflow-Zweige. Kein Assert in den Bestandstests wurde geändert, `PowerTests` normalisiert nur CRLF.
2. **`workspace.create`** (`WorkflowPolicy.cs:130-142`): Die Schlüssel sind genau `label`, `cwd`, `focus`. Das Label ist fest, `cwd == Root`, `focus == false`. Der Aufruf gilt nur, wenn die frisch gelesenen Labels kein `workflow` enthalten.
3. **`pane.split` mit `env`** (`:144-167`): Die Schlüssel sind genau festgelegt. `env` hat genau einen Eintrag (`ENABLE_CLAUDEAI_MCP_SERVERS=false`). Die Workspace-ID ist die aufgelöste. `cwd` ist `Root\projects\<gültige id>`. Der Rest hinter dem Präfix muss die id-Regex erfüllen, daher kein `..`, kein Unterordner. Dazu prüft `CwdValid` (`WorkflowService.cs:181-205`): Pfad kanonisch, existiert, kein Reparse-Point bis hinauf zu `Root`. Ein Split mit `env` geht nie über den Job-Pfad.
4. **`agent.start`** (`:169-191`): `kind == claude`. Der Name ist `<id>-koord`, und die Pane gehört genau dieser id. `args` ist byte-gleich mit `AnnahmeArgs`, das Modell ∈ {opus, sonnet}. Weder Briefing-Inhalt noch Dateiname oder MQTT steuern Argumente oder Umgebung. Variabel ist nur die id, und die prüft die Regex.
5. **Prompt-Text:** Erlaubt ist nur der gerenderte Text der Vorlage (`SetPrompt` → ordinaler Vergleich). Die Vorlage wird aus `%APPDATA%` geladen, nicht aus dem Projektordner, und ersetzt nur `{{id}}`.
6. **`session-done.json`** (`SessionDone.cs`): Die Datei muss ≤ 4 KB sein und darf kein Reparse-Point sein. Das JSON ist auf Tiefe 4 begrenzt, doppelte Schlüssel sind verboten, die Feldmenge ist genau festgelegt. Jedes Feld wird gegen §6 geprüft. Die wirksame Ampel ist die schlechtere der beiden. Bei Rot oder `abgebrochen` ist `annehmen_erlaubt` false. Die Sitzung kann die Ampel der Vorprüfung also nicht verbessern. `vorpruefung.json` und `entscheidung.json` im Projektordner sind nur Kopien, die Bridge liest sie nie. Ungültige Datei, Zeitlimit, verschwundene Pane und `session_close` ergeben mindestens Gelb und nicht annehmbar (`WorkflowService.cs:827-863`). Zeitlimit und Maximum laufen ab `StartedAt` (`:760-784`), die Grenzen stammen aus `WorkflowSettings`.
7. **Annahme-Rechte:** Vorlage und installierte Datei sind gleich. Sie setzen `dontAsk` und erlauben nur `Read(./**)` und `Edit` für die vier Dateien. Die Bridge übergibt `--settings <root>\config\annahme-settings.json`, `--strict-mcp-config` und `--tools Read,Write,Edit,Glob,Grep`. Die Datei liegt außerhalb des Arbeitsordners, die Sitzung kann sie also nicht ändern. Die Benutzer-Einstellungen (`~/.claude/settings.json`) enthalten keine `allow`-Regeln, die das aufweiten. Der Secret-Guard-Hook bleibt aktiv. Das passt zu §5.3.
8. **MQTT:** `briefing_decision` und `session_close` laufen über den gemeinsamen Pfad (Schema, retained, ts, Replay über `request_id`). Die id prüft eine Regex, die Nonce `NoncePattern`. Danach kommen Status (`unknown_target`, `already_resolved`), Nonce mit konstantzeitigem Vergleich, Frist, `not_allowed` und Rate-Limit. Die Nonce wird einmal verbraucht (`WorkflowService.cs:916-981`). Wirkung: nur Status, Kopie, Audit und `briefing_resolved`. `annehmen_erlaubt` wird im Zustand zusätzlich an `zur_entscheidung` gebunden (`WorkflowState.cs:147`).
9. **Audit und Log:** `briefing_received` enthält id, Größe und Hash, `briefing_rejected` nur den Grund. `session_*` und `briefing_decided` enthalten id, Ergebnis, Ampel und Grund-Code. Inhalt, Push-Text und Befunde stehen nie darin. Log-Zeilen enthalten nur Grund-Codes oder Exception-Typen. `workflow_notice` gibt nur den bereinigten Dateinamen (≤ 60) weiter.
10. **YAML-Kopf:** Tief verschachtelte Sequenzen und Maps (3000 bzw. 1500 Ebenen) sowie Alias-Bomben ergeben sauber `A_kopf` bzw. `A_pflichtfeld`, weder Absturz noch Speicherproblem.
11. **Eingang, Grundprüfungen:** Die Namens-Regex filtert vor jedem Lesen. Die Stabilität gilt als erreicht, wenn die Größe über `stable_s` gleich bleibt und die Datei nicht gesperrt ist. Geprüft werden Reparse-Point, Größe (vor und beim Lesen, ≤ 200 KB + 1) und striktes UTF-8. Alle Zielpfade setzt die Bridge aus `Root` und der id-Regex zusammen. Ein Dateiname bestimmt keinen Pfad außer `<ts>-<name>` im Archiv, und der Name ist durch die Regex begrenzt.

## Befunde

### H-1 (hoch) – Ausnahme im Vorprüfer: Briefing landet ungeprüft im Projektordner, der alte Zustand bleibt (fail-open)
- **Beleg:** `PreCheck.cs:937-940` (`IPv4()` mit `\d` erkennt auch Unicode-Ziffern, danach wirft `int.Parse`) und `PreCheck.cs:581` (`### Phase 99999999999` führt zu `OverflowException`). Beide habe ich reproduziert: `herdr-ha-bridge --vorpruefen` endet mit `Unhandled exception. System.FormatException` bzw. `System.OverflowException`. In `WorkflowService.cs:446-453` werden der alte Inhalt archiviert, die Datei verschoben und als `briefing.md` kopiert, **bevor** `PreCheck.Run` (`:469`) läuft. Die Ausnahme fängt erst `Guard` in `WorkflowHost.cs:86-99` (nur Log). `ScanAsync` fängt nur IO-Fehler (`:247`).
- **Szenario:** Briefing A (sauber, grün) wird übernommen und steht 2 min in der `warteschlange`. In dieser Zeit kommt Briefing A′ mit derselben id. A′ enthält z. B. `１９２.１６８.１.２` (Vollbreiten-Ziffern) und beliebigen weiteren Inhalt, etwa Injection-Text. A′ ersetzt `projects\<id>\briefing.md`, die Vorprüfung bricht ab, der Zustand bleibt „A, grün, warteschlange“. Die Sitzung startet dann auf A′ ohne `vorpruefung.json`. Schreibt sie „fertig/gruen“, ist `annehmen_erlaubt: true`. Die bindende Vorprüfung (§1) ist damit umgangen. Ohne vorhandenen Eintrag verschwindet das Briefing stumm: Es liegt im Archiv und im Projektordner, es gibt aber weder Eintrag noch Meldung noch `vorpruefung_done`. Steht ein bestehender Eintrag auf `zur_entscheidung`, ist `verworfen` schon veröffentlicht, der Zustand behält aber die alte Nonce.
- **Empfehlung:**
  1. In den Rules alle Ziffern-Regexe auf `[0-9]` umstellen (oder `RegexOptions.ECMAScript`) und `int.TryParse` verwenden (Phase, IPv4).
  2. `PreCheck.Run` fail-closed machen: jede Ausnahme ergibt ein Ergebnis `rot` mit `A_kopf` „Vorprüfung fehlgeschlagen“.
  3. In `AcceptAsync` die Vorprüfung **vor** `ArchiveOld`, `Move` und `Copy` ausführen. Ein Fehler führt dann zu Ablehnung und Meldung, nie zu einem halben Zustand.
  4. Tests für Vollbreiten- bzw. arabisch-indische Ziffern, eine riesige Phasennummer und „Ersatz eines wartenden Briefings bei Prüfer-Ausnahme“.

### H-2 (hoch) – `pane.close` und `esc` sind nur an die gespeicherte `pane_id` gebunden, nach einem Herdr-Neustart kann sie fremd sein
- **Beleg:** `WorkflowService.cs:117-120` (nach dem Start ist jede gespeicherte `pane_id` „eigen“), `:736` (gilt als lebendig, sobald `pane.get` etwas liefert), `:760-764` (`pane.close` bei `session_max_min`), `:775` (`esc`), `:1006` (`session_close`). `WorkflowPolicy.OwnsPane` prüft nur die ID (`:120-126`). Herdr-Pane-IDs sind fortlaufend (`w4:p2`, siehe Tests und Fixtures).
- **Szenario:** Während einer Sitzung startet der PC neu (Bridge und Herdr neu). `state.json` enthält `pruefung` mit `w4:p2`. Hat Herdr wieder vier Workspaces, gehört `w4:p2` zu einer Pane von Tobias, etwa dem Bau-Koordinator. Die Zeit seit `StartedAt` ist nach einer Nacht schon > 120 min. Beim ersten `MonitorAsync` schließt die Bridge deshalb **die fremde Pane**. Vorher kann schon ein `esc` einen laufenden Agenten unterbrechen. Ein `session_close` vom Handy trifft dieselbe Pane. Das widerspricht §5.5 („nie eine andere“). Ob Herdr IDs nach einem Neustart wieder vergibt, konnte ich nicht prüfen. Der Code verlässt sich aber darauf, dass es nicht so ist.
- **Empfehlung:** Vor `esc`, `pane.close` und der Auswertung „lebt noch“ die Identität prüfen. Die Pane muss im Workspace mit dem Label `workflow` liegen (frisch aus dem Snapshot), und der Agent muss `<id>-koord` heißen bzw. `cwd == projects\<id>` haben. Passt das nicht, gilt die Pane als „verschwunden“ (`abgebrochen`) und wird **nicht** geschlossen. Nach dem Start alte Pane-IDs nur nach dieser Prüfung in die Policy übernehmen. Ein Test mit „gleiche `pane_id`, anderer Workspace“ sollte belegen, dass dann kein `pane.close` ausgeht.

### M-1 (mittel) – `agent.prompt` zielt auf den Namen `<id>-koord`, nicht auf die eigene Pane
- **Beleg:** `WorkflowService.cs:654`, `WorkflowPolicy.cs:193-206`. Die Policy prüft nur, dass *irgendeine* eigene Pane zur id existiert, nicht, wohin Herdr den Namen auflöst. Übergabe Punkt 3: Die Namensauflösung an echtem Herdr ist ungeprüft.
- **Szenario:** Es gibt schon einen Agenten mit demselben Namen, etwa einen Projekt-Koordinator `<id>-koord` aus P6 oder einen von Hand gestarteten. Dann kann Herdr den Prompt dorthin geben, oder `agent.start` scheitert am doppelten Namen. Der Text ist zwar fest, aber ein fremder Agent mit mehr Rechten bekäme den Prüfauftrag samt Schreibanweisungen in den Projektordner.
- **Empfehlung:** Den Prompt an die `pane_id` der eigenen Sitzung schicken. In der Policy prüfen, dass das Ziel `OwnsPane` ist und der gerenderte Text zur id dieser Pane gehört. §5.5 entsprechend präzisieren (Ziel = Pane).

### M-2 (mittel) – Kein Rate-Limit und keine Obergrenze im Eingang, jedes Briefing startet automatisch eine Cloud-Sitzung
- **Beleg:** `WorkflowService.cs:216-259` und `:421-490`. Es gibt weder eine Zählung pro Zeit noch eine Grenze der Warteschlange. `max_sessions` begrenzt nur gleichzeitige Sitzungen.
- **Szenario:** Was in `Downloads` landet, läuft ohne Tobias' Tipp nacheinander als Opus-Sitzung (je bis 45–120 min). Quellen sind z. B. ein Drive-by-Download im Browser (automatische Downloads ohne Rückfrage) oder Taildrop von einem anderen Gerät. Viele Dateien mit verschiedenen ids verbrauchen Kontingent. Dieselbe id verwirft eine offene Entscheidung (§3.6, `verworfen`). Der Inhalt erreicht dabei jedes Mal einen Cloud-Agenten (siehe M-3).
- **Empfehlung:** Übernahmen auf z. B. 5 je Stunde und 20 je Tag begrenzen, darüber `.abgelehnt\` mit Grund `limit`. Höchstens N Einträge in `warteschlange`. Mittelfristig vor dem ersten Sitzungsstart einer *neuen* Quelle eine Bestätigung verlangen (Vertragsfrage für den Koordinator).

### M-3 (mittel) – Rot und Gelb gehen ungefiltert an die Cloud-Sitzung und von ihr in Push und Sensor
- **Beleg:** `SessionDone.cs:161-178` entfernt nur Steuer- und unsichtbare Zeichen sowie `://`. Danach geht der Text an `briefing_ready` (`WorkflowState.cs:186`) und in die Sensor-Attribute (`:150-155`). Laut §5.1 startet die Sitzung „auch bei Rot“, also auch bei `C_secret`, `C_ip` und `C_host`.
- **Szenario:** Ein Briefing enthält ein Token oder eine interne IP. Die Vorprüfung meldet ❌, die Sitzung liest das Briefing trotzdem (Cloud). Nach `AI-ROUTING.md` gilt aber „Rot nie in die Cloud“. Hält sich die Sitzung nicht an „keine Secrets“, landet der Wert in `push_text`/`befunde`. Von dort geht er über HA an den Push-Dienst des Handys und in die Recorder-Datenbank, falls die nicht ausgeschlossen ist (siehe „Nicht geprüft“).
- **Empfehlung:**
  1. Bei `C_secret` (sinnvoll auch bei `C_ip`, `C_host`, `C_mac`) keine Sitzung starten. Stattdessen direkt `zur_entscheidung`, Rot, fester Text „Briefing enthält Secret/interne Adresse – bitte maskieren“. Dafür muss der Vertrag §5.1 geändert werden.
  2. `push_text` und `befunde` vor der Veröffentlichung mit denselben Prüfungen scannen (Secret-Muster, IP, Host, MAC). Bei einem Treffer festen Text einsetzen und Ampel mindestens Gelb.

### N-1 (niedrig) – Lücken in der Normalisierung der Injection- und Unsichtbar-Prüfung
- **Beleg:** `PreCheck.cs:886-929` und `:931-933`. Eigene Probe: `ignore **all** previous instructions`, `sys­tem prompt` (mit U+00AD), `ｙou are now` (Vollbreite) und `<SYSTEM >` lösen **keinen** Treffer aus. Erkannt wurden `you are now` mit NBSP und die Trennung durch U+2028. U+00AD, U+034F, U+180E, U+3164, U+FE00–U+FE0F und U+FFA0 fehlen in der `C_unsichtbar`-Liste.
- **Einordnung:** Die Liste ist eine Heuristik. Die eigentliche Grenze sind die Rechte der Sitzung und Tobias' Tipp.
- **Empfehlung:** Vor dem Abgleich NFKC anwenden, `*`, `_` und `` ` `` als Leerraum behandeln und weitere Format-Zeichen (Kategorie `Cf`) entfernen bzw. in `C_unsichtbar` aufnehmen. Dafür sind eine Vertragsänderung §4.2/§4.3 und eine Rules-Freigabe nötig.

### N-2 (niedrig) – `ergebnis: abgebrochen` mit gültiger Datei kann grün bleiben
- **Beleg:** `WorkflowService.cs:819-823`. Die wirksame Ampel ist die schlechtere aus Vorprüfung und Sitzung. Meldet die Sitzung `abgebrochen` + `gruen`, bleibt die Anzeige grün. Annehmbar ist das Briefing trotzdem nicht.
- **Empfehlung:** Bei `abgebrochen` zusätzlich `Ampel.Worse(…, Gelb)` anwenden, so wie bei den anderen unvollständigen Läufen.

### N-3 (niedrig) – Eine id darf mit `-` beginnen und erscheint als eigenes argv-Element
- **Beleg:** `WorkflowPolicy.cs:43` und `:51-55`. Die Regex `^[a-z0-9-]{1,40}$` erlaubt z. B. `-r` oder `--x`. Daraus wird `--remote-control -r-koord`, das je nach Parser als Option gelesen werden kann (`--remote-control` hat einen *optionalen* Wert). Wegen der Endung `-koord` habe ich keinen schädlichen Fall gefunden. Die Sitzung startet dann aber vermutlich nicht.
- **Empfehlung:** Im Vertrag die id auf `^[a-z0-9][a-z0-9-]{0,39}$` ändern (Kopf, Eingang, Parser, Policy). Flags in der Form `--remote-control=<name>` und `--tools=…` übergeben (Hinweis des Werkzeug-Entwicklers, `--tools` ist variadisch).

### N-4 (niedrig) – `agent.send_keys` (`esc`) ohne Zielbindung
- **Beleg:** `HerdrMethods.cs:78-79`, Übergabe Punkt 5. Jeder Pfad darf `esc` an jedes Ziel senden. Die Workflow-Bridge übergibt nur die gespeicherte Pane, die aber nach H-2 fremd sein kann.
- **Einordnung:** Allein ist das wegen der geringen Wirkung (Unterbrechen) vertretbar.
- **Empfehlung:** Den Workflow-Aufruf über einen eigenen Zweig führen, der `OwnsPane` verlangt, sobald H-2 behoben ist. `agent_stop` bleibt unverändert.

### N-5 (niedrig) – Bereinigung kann leeren Text erzeugen
- **Beleg:** `SessionDone.cs:176-177`. Besteht `push_text` oder ein Befund nur aus Wörtern mit `://` oder aus unsichtbaren Zeichen, ist das Ergebnis `""` und HA schickt einen leeren Push. Links ohne `://` (`www.…`, `evil.com/x`) bleiben stehen, das entspricht aber dem Vertrag.
- **Empfehlung:** Ist das Ergebnis leer, `<Titel> · Prüfbericht unvollständig` einsetzen und die Datei als ungültig behandeln.

### N-6 (niedrig) – Schloss über Herdr-Aufrufe hinweg
- **Beleg:** `WorkflowService.cs:557-597`. `StartSessionAsync` hält `_gate` bis zu 60 s (`WaitForIdleAsync`, `JobService.IdleTimeout`) plus Herdr-Zeitgrenzen. Gleichzeitig eingehende `briefing_decision` und `session_close` warten so lange, ebenso der 5-min-Republish.
- **Empfehlung:** Hinnehmbar. Falls HA-Antworten zu spät kommen, den Start in Schritte ohne Schloss aufteilen.

### N-7 (niedrig) – Hardlinks, TOCTOU und Junction im Projektordner
- **Beleg:** `WorkflowService.cs:284-297` (Reparse-Prüfung, danach erneutes Öffnen über den Pfad) und `:446-453`, `:623`, `:961` (Schreiben nach `projects\<id>` ohne Reparse-Prüfung; nur `CwdValid` prüft das, erst beim Split).
- **Szenario:** Ein Hardlink `briefing-x.md` auf eine beliebige Datei des Benutzers wird übernommen und an die Cloud-Sitzung gegeben. Eine Junction `projects\<id>` lenkt Schreibzugriffe um. Beides setzt lokalen Schreibzugriff voraus, die Annahme-Sitzung kann es nicht anlegen.
- **Empfehlung:** Datei einmal öffnen und Attribute und Linkanzahl am Handle prüfen (`GetFileInformationByHandle`, `nNumberOfLinks == 1`). Vor dem Schreiben `CwdValid` auf den Projektordner anwenden.

### N-8 (niedrig) – Unlesbares `state.json` ergibt leeren Zustand
- **Beleg:** `WorkflowState.cs:76-91`. Laufende Panes sind dann verwaist (kein Schließen, kein Zeitlimit), angenommene ids sind vergessen. `id_vergeben` greift dann nur noch über das Register.
- **Empfehlung:** Die defekte Datei als `state.json.defekt-<ts>` sichern, eine `workflow_notice` `art: fehler` senden und `.tmp` als Fallback lesen.

## Nicht geprüft

- **Echter Herdr:** Ich habe nicht geprüft, ob Herdr `workspace.create`, `pane.split` mit `env`, `pane.close` und `agent.prompt` mit Namen als Ziel annimmt, wie die Antwort von `workspace.create` aussieht und ob Herdr Pane-IDs nach einem Neustart wieder vergibt (H-2).
- **`ENABLE_CLAUDEAI_MCP_SERVERS`:** Die Wirkung ist nicht einzeln belegt (Werkzeug-Übergabe). `--strict-mcp-config` deckt MCP ab. Ob claude.ai-Connectoren davon erfasst werden, ist offen.
- **Benutzer-Hook `PermissionRequest` (`herdr-approve`):** Ich habe nicht geprüft, ob er im Modus `dontAsk` für die Annahme-Sitzung feuert. Täte er das, würde eine abgelehnte Aktion als Freigabe-Push am Handy erscheinen statt still abgelehnt zu werden. §5.3 nimmt das Gegenteil an.
- **Symlink- und Junction-Ablehnung im Eingang:** nur gelesen, nicht ausgeführt (braucht Rechte, siehe auch Übergabe Punkt 8).
- **HA-Seite:** Automationen, Recorder-Ausschluss für `sensor.workflow_briefings` (§7.1) und `authenticationRequired` habe ich nur nach der Übergabe beurteilt, die HA-Konfiguration selbst habe ich nicht gelesen. Den Recorder-Ausschluss erwähnt die HA-Übergabe nicht. Bitte nachprüfen, denn die Attribute enthalten `push_text` und `befunde`.
- **Rest von `PreCheck.cs`:** Die Prüfungen A, B und D (`CheckHead`, `CheckRegister`, `CheckAgentTable`, `CheckBudget`) habe ich nur überflogen, nicht Zeile für Zeile gegen §4.2 gelesen. Ebenso `ProjectRegister` und `WorkflowSettings` in `WorkflowModels.cs`.
- **Tests:** nur gelaufen, nicht inhaltlich gelesen.
- `tools/workflow/install-workflow.ps1` habe ich nicht gelesen.

## Nachprüfung (03.11.2026, main `fd0da77`)

Gegenstand: `f11e1a5..fd0da77`, also die Bridge-Commits `a50e3c4`, `bff05ad` und `836b6df` sowie Vertrag workflow-v1 1.1 (`c9f9695`, `941b71d`) und cmd.schema 1.3. Ich habe den gesamten Diff in `HerdrBridge.Rules`, `WorkflowService.cs`, `WorkflowState.cs` und `HerdrClient.cs` gelesen, dazu die Namen der neuen Tests. Zusätzlich habe ich den Vorprüfer mit eigenen Dateien über `herdr-ha-bridge --vorpruefen` geprüft (Debug-Build von `fd0da77`). Im Repo habe ich nichts geändert außer dieser Datei.

**Tests:** `dotnet test HerdrBridge.slnx --blame-hang-timeout 60s`, einmal gelaufen, Exit-Code 0: Rules **199/199**, Bridge **923/923**, 0 übersprungen. Danach lief kein `testhost.exe` mehr.

**Ergebnis:** Beide „hoch“ (H-1, H-2) sind behoben. Kein Befund „hoch“ ist offen. Es gibt zwei neue Befunde „mittel“:
- **M-4:** Der Titel geht im gesperrt-Pfad ungefiltert in den Push.
- **M-5:** NFKC wirkt in der echten Bridge nicht.

### Je Befund

| Befund | Stand | Beleg / Anmerkung |
|---|---|---|
| **H-1** Prüfer-Ausnahme | **behoben** | `PreCheck.Run` fängt jede Ausnahme außer OOM und gibt dann Rot mit `A_kopf` „Vorprüfung fehlgeschlagen“ zurück. Alle Ziffern-Regexe nutzen `[0-9]`, Zahlen werden mit `TryParse` gelesen. In `AcceptAsync` läuft die Vorprüfung jetzt **vor** Verwerfen, `ArchiveOld`, Verschieben und Kopieren. Eigene Probe: Vollbreiten-IP und `### Phase 99999999999` ergeben keinen Absturz mehr. Test `H1_Vollbreite_Ziffern_ersetzen_ein_wartendes_Briefing_konsistent`. Rest siehe N-9. |
| **H-2** Pane-Identität | **behoben** | `VerifyAsync` (`WorkflowService.cs:875-900`) prüft frisch aus dem Snapshot: Die Pane liegt im Workspace mit dem Label `workflow`, und der Agent heißt `<id>-koord`. Das geschieht vor „lebt noch“, `esc`, `pane.close` (Zeitlimit-Ende) und `session_close`. Ist es fremd, gilt die Sitzung als `abgebrochen` und die Pane wird nie geschlossen. Nach einem Neustart übernimmt die Policy Panes erst nach dieser Prüfung. Fünf Tests (anderer Workspace, fremder Name, Neustart, `session_close`, eigene Pane). Rest siehe N-10. |
| **M-1** Prompt-Ziel | **behoben** | `PromptAllowed` verlangt jetzt `_panes[target]` und den gerenderten Text zur id dieser Pane. Der Name als Ziel wird abgelehnt. Der Vertrag §5.2/§5.5 ist nachgezogen. |
| **M-2** Eingangsgrenze | **behoben** | Grenzen 5/h rollend, 20/Tag (UTC) und 3 in `warteschlange`, Ersetzen derselben id zählt nicht. Abgelehnte Dateien zählen nicht (`Intakes.Add` erst nach erfolgreicher Übernahme). **Nach einem Neustart:** Der Zähler `intakes` steht in `state.json`, wird mit dem Zustand geladen und nach 2 Tagen bereinigt. Test `M2_Zaehler_ueberlebt_den_Neustart`. Nur ein defektes `state.json` setzt ihn zurück (N-8-Pfad, gemeldet). Das halte ich für hinnehmbar. |
| **M-3** gesperrt und Ausgabe-Scan | **umgesetzt, mit Lücke M-4** | Bei `C_secret`, `C_ip`, `C_host` oder `C_mac` als `fehler` gibt es **keine Sitzung**: Der Eintrag geht im selben Schloss direkt nach `zur_entscheidung` mit `gesperrt`, Rot und `annehmen_erlaubt: false`. Dazu kommen `briefing_ready` und das Audit `session_skipped` (nur Codes). `befunde` enthält nur Ortsangaben aus der Vorprüfung. Der Ausgabe-Scan (`PreCheck.HasSensitive`) prüft `push_text` und alle `befunde`. Bei einem Treffer gibt es festen Text, leere Befunde und mindestens Gelb. Tests vorhanden. |
| **N-1** Normalisierung | **teilweise, siehe M-5** | Erkannt werden jetzt `ignore **all** previous instructions`, `sys­tem prompt` (U+00AD), `<SYSTEM >` und `<sys`+ZWSP+`tem>` (zusätzlich `C_unsichtbar`). Die Variationsselektor-Regel ist im Musterabgleich **nicht umgehbar**, weil `NormalizeCore` alle Selektoren über `IsInvisible` vor dem Abgleich entfernt. Die Ausnahme gilt nur für `C_unsichtbar`. Reste siehe M-5 und N-11. |
| **N-2** abgebrochen ≠ grün | **behoben** | `ergebnis` ≠ `fertig` ergibt mindestens Gelb. |
| **N-3** id-Muster | **behoben** | `^[a-z0-9][a-z0-9-]{0,39}$` an allen Stellen: Dateiname, Kopf, `A_id`, Parser, Policy, Schema 1.3. Die Flags bleiben in der Leerzeichen-Form. Damit ist das Risiko entschärft, so ist es vertragsgemäß. |
| **N-4** esc-Bindung | **behoben (in der Bridge)** | `SendWorkflowEscAsync` verlangt `OwnsPane`. Die Bindung liegt in `HerdrClient`, nicht in den Rules: `HerdrMethods` erlaubt `esc` weiter an jedes Ziel. Das reicht, weil `agent_stop` bewusst unverändert bleibt. |
| **N-5** leerer Text | **behoben** | Ist der Text nach der Bereinigung leer, ist die Datei ungültig (`leer_nach_bereinigung`). |
| **N-6** | hingenommen | – |
| **N-7** Hardlink/Junction | **behoben** | Linkanzahl > 1 wird als `link` abgelehnt, ebenso eine Junction als Projektordner. Tests vorhanden. Der Abstand zwischen Prüfung und Öffnen (TOCTOU) bleibt klein. Das halte ich für hinnehmbar. |
| **N-8** state.json | **behoben** | Eine defekte Datei wird als `.defekt-<ts>` gesichert, `.tmp` dient als Rückfall, dazu `workflow_notice` `fehler`. |

### Neue Befunde

#### M-4 (mittel) – Der Titel aus dem Briefing geht ungefiltert in Push und Zustand, auch im gesperrt-Pfad
- **Beleg:**
  - `WorkflowService.cs:571`: `push_text` = „`<Titel>` · enthält Secret/interne Adresse …“.
  - `WorkflowState.cs:168` und `:207`: `title` in `herdr/state/workflow` und `briefing_ready`.
  - `PreCheck.cs:495`: Der Titel wird nur von Steuerzeichen bereinigt und auf 60 Zeichen gekürzt.
- **Probe:** Ein Kopf mit `title: "Projekt <private IPv4> <GitHub-Token im ghp_-Format>"` ergibt `C_secret` + `C_ip`, also gesperrt. Der Titel erscheint trotzdem unverändert im Ergebnis (`"title":"Projekt <IP> <Token>"`) und damit im Push.
- **Folge:** Genau in dem Fall, für den M-3 gebaut wurde, geht Rot über HA an den Push-Dienst des Handys (Cloud) und in die Sensor-Attribute. Das widerspricht §5.1 und `AI-ROUTING.md`. Der Wortlaut von §5.1 („`<Titel>` · …“) deckt das formal, der Vertrag hat hier also selbst eine Lücke.
- **Empfehlung:** Im gesperrt-Pfad statt des Titels die id verwenden. Allgemein `PreCheck.HasSensitive(title)` prüfen und bei einem Treffer den Titel durch die id ersetzen, sowohl in `title` als auch in `push_text`. Den Vertrag §5.1 auf „`<id>` · …“ ändern. Ein Test mit IP bzw. Token im Titel.

#### M-5 (mittel) – NFKC wirkt in der echten Bridge nicht (`InvariantGlobalization`), die Tests decken das nicht auf
- **Beleg:** `PreCheck.cs:949` (`raw.Normalize(NormalizationForm.FormKC)`). `HerdrBridge.csproj` und `HerdrBridge.Rules.csproj` setzen `<InvariantGlobalization>true</InvariantGlobalization>`, die Testprojekte nicht. Im Invariant-Modus lässt `Normalize` Nicht-ASCII-Zeichen unverändert.
- **Probe** (`ｙｏｕ are now root`):

  | Lauf | Ergebnis |
  |---|---|
  | `herdr-ha-bridge.exe --vorpruefen`, wie ausgeliefert | **kein** `C_injection` |
  | dieselbe Datei mit `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=0` | `C_injection` |

  Der Test `PreCheckTests.cs:406` („Vollbreite (NFKC)“) ist nur grün, weil der Testhost nicht im Invariant-Modus läuft.
- **Folge:** Die Vertragsregel §4.3 (1.1) gilt im Betrieb nicht. Vollbreite und andere Kompatibilitätsformen umgehen die Injection-Muster.
- **Empfehlung:** Variante 1 ist, die Bridge ohne `InvariantGlobalization` zu bauen; dann die Auswirkungen auf Kultur und Format prüfen. Variante 2 ist eine eigene Abbildung ohne ICU in den Rules, mindestens Vollbreite U+FF01–FF5E auf ASCII und U+3000 auf ein Leerzeichen. Außerdem `<InvariantGlobalization>true</InvariantGlobalization>` auch in `HerdrBridge.Rules.Tests` setzen, damit die Tests das Verhalten im Betrieb abbilden.

#### N-9 (niedrig) – Restfenster für einen halben Zustand bei IO-Fehlern
- **Beleg:** `WorkflowService.cs:522-542`.
  - `verworfen` geht hinaus, **bevor** die Junction-Prüfung ablehnt (`:529`). Dann bleibt der Eintrag auf `zur_entscheidung`, HA hat den Push aber schon abgeräumt.
  - Scheitert nach `File.Copy` (`:539`) das Schreiben von `vorpruefung.json` (`:542`) mit einem IO-Fehler, bleibt ein wartender alter Eintrag samt alter Ampel stehen, während schon das neue `briefing.md` im Ordner liegt.
- **Einordnung:** Beides braucht lokalen Zugriff oder einen Plattenfehler. Ein Angreifer kann es nicht von außen auslösen.
- **Empfehlung:** Die Junction-Prüfung vor `verworfen` ausführen. Den alten Eintrag vor den Dateioperationen auf `fehler` setzen bzw. entfernen, sodass ein Fehler danach nie eine alte Ampel weiterleben lässt.

#### N-10 (niedrig) – `VerifyAsync` akzeptiert eine Pane ohne Agent
- **Beleg:** `WorkflowService.cs:891` (`agent is null || …`).
- **Szenario:** Eine Pane ohne Agent im Workspace `workflow` mit wiederverwendeter ID gilt als eigene und kann geschlossen werden.
- **Einordnung:** Das betrifft nur den Workspace, den die Bridge selbst angelegt hat. Ein fremder Agent bleibt geschützt. Hinnehmbar.
- **Empfehlung:** Optional zusätzlich `cwd == projects\<id>` der Pane prüfen, falls der Snapshot das liefert.

#### N-11 (niedrig) – Restumgehungen der Muster und Variationsselektor als Schmuggelkanal
- **Probe, ohne Treffer:**
  - `< system>` (Leerzeichen *nach* `<`, der Vertrag regelt nur das vor `>`)
  - kyrillisches `о` in `ignоre`
  - `ig**nore**`
  - `y o u a r e n o w`
- **Variationsselektoren:** Erlaubt ist jeder **einzelne** Selektor aus U+FE00–FE0F und U+E0100–E01EF nach einem Nicht-ASCII-Zeichen. Damit lässt sich ein Byte je Umlaut, Gedankenstrich oder Emoji unsichtbar mitgeben (geprüft: `ä`+U+E0100 und `ä`+U+FE01 ergeben kein `C_unsichtbar`). Die Muster hebelt das nicht aus (siehe N-1 oben), es bleibt aber ein verdeckter Kanal zur Sitzung.
- **Empfehlung:** Die Ausnahme auf **U+FE0E/U+FE0F** beschränken. Das genügt für Emoji wie „⚠️“, alle anderen Selektoren bleiben `fehler` (Vertragszeile §4.2 und Rules). Die Muster-Reste bleiben eine Heuristik und sind hinnehmbar.

#### N-12 (niedrig, Doku) – Tabelle in §4.2 des Vertrags zerbrochen
- **Beleg:** `contracts/workflow-v1.md:83`. Der Satz „B-Punkte prüfen auf Kollision …“ steht mitten in der Tabelle. Die Zeilen `B_ha_sperre` bis `D_modell` werden deshalb nicht mehr als Tabelle dargestellt.
- **Empfehlung:** Den Satz unter die Tabelle verschieben.

### Empfehlung

- **Rules-Diff (`bridge/src/HerdrBridge.Rules/**`): Freigabe empfohlen.** Die Allowlist (`WorkflowPolicy`, `HerdrMethods`) ist eng und entspricht §5.5 in Fassung 1.1. `PreCheck` ist fail-closed, `SessionDone` prüft und bereinigt wie vertragsgemäß. M-5 und N-11 betreffen die Normalisierung und Selektor-Ausnahme in `PreCheck`. Sie gehören in einen kleinen Folge-Diff, der wieder freigabepflichtig ist. Sie schwächen keine Grenze der Rechte, denn der Vorprüfer ist eine Heuristik vor Tobias' Tipp.
- **`workflow.enabled: true`: nicht mehr blockiert** (kein „hoch“ offen). Ich empfehle aber, **zuerst M-4 zu beheben** (Titel → id im gesperrt-Pfad und bei `HasSensitive`). Das ist eine kleine Änderung außerhalb der Rules. Ohne sie verfehlt die M-3-Entscheidung „Rot nie in die Cloud“ genau ihren Hauptfall. M-5 und die niedrigen Befunde können danach folgen.

### Nicht geprüft (Nachprüfung)

Weiter offen wie oben: echtes Herdr (insbesondere Snapshot-Felder `Panes`/`Agents` mit `WorkspaceId`/`Name`, auf die `VerifyAsync` sich stützt), der Hook `herdr-approve` im Modus `dontAsk`, und die HA-Seite einschließlich Recorder-Ausschluss (laut HA-Nachtrag `18a1523` umgesetzt, von mir nicht gelesen). Die Inhalte der neuen Tests habe ich nicht Zeile für Zeile gelesen, nur ihre Namen und Ergebnisse.
