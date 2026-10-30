# Review Phase 5 (P5, kurz)

Reviewer: frisch gestartet, 30.10.2026. Umfang nach `team/review-phase5.md`: Outbox, Allowlist §15.5, Ausführung nach Freigabe, Rechte des Leitstands. Grundlage: Code auf `d4ebbd7`, `dotnet test tests/bridge/HerdrBridge.Tests` grün (783/783).

**Ergebnis:** Kein Befund „hoch“. Auf keinem der geprüften Wege löst ein Inhalt, den der Leitstand liest oder schreibt, ohne Tobias' Tippen eine Handlung aus. Ein Befund „mittel“ betrifft das, *was* Tobias beim Tippen sieht.

## Befunde

### M-1 (mittel) – Im Push freigegebener Text ist länger als der angezeigte
- **Datei:** `bridge/src/HerdrBridge/Approvals/ApprovalStore.cs:160` (`Summary = text`, bis 500 Zeichen), ausgeführt in `bridge/src/HerdrBridge/Leitstand/LeitstandService.cs:628`. Laut Vertrag (approval-v1 §12 Nr. 1) kürzt HA den Push auf 200 Zeichen.
- **Szenario:** Der Leitstand liest einen fremden Pane-Inhalt mit eingeschleusten Anweisungen und schreibt einen `prompt_agent`-Vorschlag: Die ersten 200 Zeichen sind harmlos, danach folgen bis zu 300 Zeichen mit einem anderen Auftrag. Tobias tippt im Push „Einmal erlauben“ und gibt damit Text frei, den er nicht gesehen hat. (Der Ziel-Agent fragt bei Hochrisiko-Werkzeugen selbst nach, aber Prompts mit normalem Risiko laufen durch.)
- **Vorschlag:** Entweder `text` bei `prompt_agent` auf ≤ 200 Zeichen begrenzen (Schema und Validator), oder HA bietet für Vorschläge mit mehr als 200 Zeichen im Push keine Aktion „Erlauben“ an, nur „Ablehnen“ und den Hinweis aufs Dashboard. Die erste Variante ist einfacher und lässt sich prüfen.

### N-1 (niedrig) – Ziel an die Agent-ID gebunden, nicht an die Pane
- **Datei:** `LeitstandService.cs:649`
- **Szenario:** Zwischen Vorschlag und Freigabe (bis 30 min) wird der Ziel-Agent geschlossen, und eine neue Pane mit gleichem Workspace und Label entsteht (z. B. ein anderer Auftrag). Der freigegebene Prompt geht dann an diese neue Sitzung.
- **Vorschlag:** Beim Anlegen die `PaneId` (und `agent.Since` o. Ä.) im Vorschlag speichern und beim Ausführen vergleichen; weicht sie ab, `target_not_running`.

### N-2 (niedrig, nur Härtung) – Größe wird vor dem Lesen am Link gemessen
- **Datei:** `LeitstandService.cs:546-547`
- **Szenario:** Ist `outbox/x.json` ein symbolischer Link, liefert `FileInfo.Length` die Größe des Links (0), und `ReadAllBytesAsync` liest das ganze Ziel in den Speicher. Erst danach weist der Validator wegen `too_large` ab. Mit seinen Rechten kann der Leitstand keine Links anlegen (kein Shell-Schreibzugriff), deshalb nur niedrig.
- **Vorschlag:** Dateien mit `FileAttributes.ReparsePoint` als `schema` ablehnen und höchstens `MaxBytes + 1` Bytes über einen Stream lesen.

### N-3 (niedrig) – Gesehene Vorschläge nur im Speicher
- **Datei:** `LeitstandService.cs:72, 555-556, 607`
- **Szenario:** Die Bridge legt eine Freigabe an und stürzt ab oder wird beendet, bevor `Move` die Datei verschiebt. Nach dem Neustart ist dieselbe Datei wieder neu, und Tobias bekommt eine zweite Anfrage. Es wird nichts ohne Tippen ausgeführt, aber die Datei kann zweimal ausgeführt werden, wenn Tobias zweimal erlaubt.
- **Vorschlag:** Die Datei zuerst nach `.done/` verschieben und erst danach die Freigabe anlegen. Scheitert das Verschieben, keine Freigabe anlegen.

### N-4 (niedrig) – Rechte des Leitstands
- **Datei:** `leitstand/.claude/settings.json`, `leitstand/start-leitstand.ps1:20`
- **Befund:** Die Regeln selbst sind eng. Schreiben ist nur in `outbox/`, `reports/` und `answers/` erlaubt, Web, `curl`, `git` und Herdr-Schreibbefehle sind gesperrt, MCP ist aus. Zwei Punkte bleiben offen:
  1. `Edit(./outbox/**)` umfasst auch `outbox/.done/` und `outbox/.rejected/`. Der Leitstand kann dort IDs vorbelegen, die die Bridge dann als `duplicate` ablehnt. Das ist harmlos, er blockiert nur sich selbst.
  2. Claude Code führt Benutzer-Einstellungen (`~/.claude/settings.json`) und `leitstand/.claude/settings.local.json` mit den Projektregeln zusammen. Zurzeit gibt es dort keine Allow-Regeln, aber eine spätere Freigabe für andere Projekte würde auch hier gelten.
- **Vorschlag:** Im Startskript die Quellen auf Projekt-Einstellungen beschränken (`--setting-sources project`; vorher an der installierten Version prüfen). Optional `Edit(./outbox/.*/**)` in `deny` aufnehmen.

## Geprüft ohne Befund
- Schema und Zusatzregeln (`ProposalValidator`): Er prüft alle Felder und weist zusätzliche oder doppelte Schlüssel, Nicht-Strings, ungültiges UTF-8 und `cloud`+`rot` ab. Es muss gelten: Dateiname = `id`. `prompt_agent`-Text ohne Steuer- oder Format-Zeichen (auch kein Bidi oder Zero-Width), das Ziel ist ein bekannter Agent und nicht der Leitstand. `run_job` nur mit Job aus dem Katalog. Es werden nur Dateien direkt in `outbox/` gelesen, `..` ist über den Dateinamen nicht möglich.
- Auslöser-Regex (§15.5 a): Agent-IDs sind normalisiert (`a-z0-9-`, `/`), die `request_id` ist nach Schema auf `[A-Za-z0-9_-]{8,64}` beschränkt, die Frage ist auf eine Zeile gebracht. Ich habe keinen Weg gefunden, freien Text an den Leitstand zu bringen, der nicht der Vorlage entspricht. Der Pfad `answers/<request_id>.md` ist dadurch ebenfalls sicher.
- Einmalige Ausführung: `TryResolve` entscheidet genau einmal, die Nonce wird geprüft, Ablauf und TTL werden geprüft. `ApprovePromptOnce` gilt genau für das Paar (Pane, Text) und wird beim ersten `agent.prompt` verbraucht, weil `EnsureAllowed` vor dem Senden läuft. Es wird nichts wiederholt. Ein Vorschlag geht nie an die Leitstand-Pane.
- `target_busy`: Die Bridge lehnt vor dem Senden ab, wenn der Agent nicht `idle` oder `done` ist. `run_job` läuft über `JobService.PrepareAsync` (Pfad `job_run`, `Params = null`).

## Nicht geprüft
- HA-Seite: Push-Text und Aktionen für `source: leitstand`, Dashboard-Anzeige des vollen Texts (für M-1 relevant).
- `ApprovalPayloads` und der Inhalt von `approval_requested`, also ob Ziel und Route im Push sichtbar sind.
- `ForeignText.Clean`, `JobService.PrepareAsync` im Detail sowie Bericht- und Notizanzeige über das Kürzen hinaus.
- Verhalten der Herdr-CLI-Befehle in der Allow-Liste bei ungewöhnlichen Argumenten.
- Stale Agent-Status aus dem Cache bei `target_busy` (Zeitfenster bis zum nächsten Herdr-Ereignis).
- Kein Test gegen echte Agenten, die echte Bridge oder Strata (laut Auftrag).
