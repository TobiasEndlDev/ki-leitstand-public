# Vertrag workflow-v1: Eingang, Vorprüfung, Annahme-Sitzung (Bridge ↔ Werkzeuge ↔ HA)

Version 1.2 · Stand: 04.11.2026 (1.2: Datenklassen-Ausnahmen §9a, `C_ausnahme`; 1.1: Review P2, Tobias-Entscheidungen M-2, M-3, N-1, N-3, Auslegungen §3.6, §4.2 B_*) · Projekt `briefing-workflow`, Phase 2 · Grundlage: Briefing D3–D6, D14, Ä6, Ä9 (`%USERPROFILE%\ki-workflow\projects\briefing-workflow\briefing-aenderungen.md`) · Änderungen nur durch den Koordinator, versioniert

Ergänzt `contracts/mqtt-v1.md` (Verbindung, Discovery, Verfügbarkeit gelten unverändert), `contracts/cmd.schema.json` (v1.2: `briefing_decision`, `session_close`) und `contracts/approval-v1.md` (Nonce-Muster).

## 1. Grundsatz

- Das Briefing ist **fremder Text**. Nichts aus ihm und nichts, was die Annahme-Sitzung schreibt, erweitert die Rechte der Bridge oder bewirkt eine Aktion ohne Tobias' Tipp.
- Die **Vorprüfung** (C#, deterministisch) ist bindend: ein ❌ macht die Ampel rot, das kann die Sitzung nicht überstimmen.
- Die Bridge hält ihren Zustand **selbst** (`%APPDATA%\herdr-ha-bridge\workflow\state.json`). Aus `projects/<id>/` liest sie **nur** `session-done.json` (§6) und prüft es. `vorpruefung.json` und `entscheidung.json` dort sind Kopien zum Lesen, nie Quelle.
- Bis P6 bewirkt „Annehmen“ nur den Status `angenommen` (kein Repo, kein Workspace, keine Agenten).
- Im Zweifel: nicht starten, nicht annehmbar, Meldung.

## 2. Ordner

`<WORKFLOW_ROOT>` = `%USERPROFILE%\ki-workflow` (Bridge-Konfiguration `workflow.root`, kein fest eingebauter Pfad). Außerhalb jedes Repos.

```
<WORKFLOW_ROOT>\
  eingang\                 übernommene Briefings (Archiv, schreibt nur die Bridge)
  eingang\.abgelehnt\      abgelehnte Dateien
  projects.yaml            Register (v0 von Hand, P2: Bridge liest nur)
  projects\<id>\           briefing.md, vorpruefung.json, briefing-checkliste.md,
                           pruefung.md, plan.json, session-done.json, entscheidung.json,
                           STATE.md, berichte\, alt\<ts>\
  config\workflow.yaml     Schwellen (§9, ändert nur Tobias)
  config\ausnahmen.yaml    Datenklassen-Ausnahmen (§9a, ändert nur Tobias, 1.2)
  config\annahme-settings.json   Claude-Code-Einstellungen der Annahme-Sitzung (§5.3)
  usage\                   ab P3
```

Feste Dateien der Bridge (außerhalb jedes Agenten-Arbeitsordners, wie `jobs.yaml`, mqtt-v1 §14.7): `%APPDATA%\herdr-ha-bridge\workflow\prompts\briefing_neu.md` und `…\workflow\briefing-checkliste.md`. Der Koordinator kopiert sie nach Durchsicht aus dem Repo (Installationsskript, §10). Die Bridge lädt sie beim Start; fehlen sie, ist der Sitzungsstart aus (`fehler`, Meldung).

## 3. Eingang (D5)

Quelle: `workflow.downloads` (Standard `%USERPROFILE%\Downloads`), **nur oberste Ebene**. Dateisystem-Ereignis plus Abgleich alle 30 s.

1. **Name:** `^briefing-[a-z][a-z0-9-]{0,25}\.md$` (1.2: herdr-Agentenname `<id>-koord` ≤ 32 Zeichen, Buchstabe am Anfang) (Groß/Klein egal). Andere Dateien werden nicht angefasst, nicht gelesen, nicht protokolliert.
1a. **Grenze (1.1, M-2):** höchstens 5 Übernahmen je rollender Stunde und 20 je Tag (UTC) sowie höchstens 3 Einträge im Status `warteschlange`. Darüber: wie Punkt 4 ablehnen, Grund `limit`. Abgelehnte Dateien zählen nicht.
2. **Stabil:** Größe in zwei Abgleichen im Abstand ≥ 5 s gleich und Datei nicht gesperrt. Sonst später erneut.
3. **Prüfen:** kein Reparse-Point; ≤ 200 KB (gelesen höchstens 200 KB + 1 Byte); gültiges UTF-8 (BOM erlaubt); erste Zeile `---`, Kopf endet mit einer Zeile `---` innerhalb der ersten 8 KB; Kopf ist YAML mit `briefing: 1` und `id` nach `^[a-z][a-z0-9-]{0,25}$`.
4. **Abgelehnt** (Punkt 3 verletzt, Grenze 1a, oder 1.1: dieselbe Datei – gleiche id und SHA-256 – während Status `warteschlange` oder `zur_entscheidung` → `duplikat`, ohne `verworfen`, ohne neuen Lauf, zählt nicht zur Grenze): Datei nach `eingang\.abgelehnt\<ts>-<name>` verschieben, Audit `briefing_rejected` mit Grund (`gross`, `link`, `utf8`, `kopf`, `version`, `id`, `limit`, `duplikat`), Ereignis `workflow_notice` (§7.3, `art: eingang_abgelehnt`). Kein Projektordner.
5. **Übernommen:** Datei nach `eingang\<ts>-<name>` verschieben (Archiv) und nach `projects\<id>\briefing.md` kopieren. SHA-256 merken. Audit `briefing_received` (id, Größe, Hash; kein Inhalt).
6. **Projekt existiert schon:**
   - Status `angenommen` oder Register kennt die id → nicht übernehmen, verschieben nach `.abgelehnt\`, Grund `id_vergeben`.
   - Status `pruefung` (Sitzung läuft) → nicht übernehmen, Grund `in_pruefung`.
   - sonst (`warteschlange`, `zur_entscheidung`, `abgelehnt`, `fehler`; 1.1: ein wartendes Briefing wird ersetzt, vgl. §5.1): bisherigen Inhalt von `projects\<id>\` nach `projects\<id>\alt\<ts>\` verschieben, offene Entscheidung verwerfen (`briefing_resolved` mit `verworfen`), neu beginnen.
7. `<ts>` ist überall `yyyyMMddTHHmmssZ` (UTC).

Taildrop legt Dateien unter Windows in `Downloads` ab; Namenskonflikte löst Taildrop mit ` (1)` im Namen. Solche Namen passen nicht zu Punkt 1 und bleiben liegen (Push-Text der Vorlage erklärt das).

## 4. Vorprüfung (D4) → `vorpruefung.json`

Reine Funktion in `HerdrBridge.Rules` (kein I/O): Eingaben Briefing-Text, Register (§8), Herdr-Workspace-Labels, Secret-Muster (wie `herdr-secret-guard`), Uhrzeit. Ergebnis in den Bridge-Zustand und als Kopie nach `projects\<id>\vorpruefung.json`. Laufzeit < 1 s.

### 4.1 Format

```json
{"v":1,"id":"beispiel","title":"Beispiel","ts":"2026-11-03T12:00:00Z","sha256":"…",
 "ampel":"gelb",
 "punkte":[{"code":"B_repo","stufe":"nicht_geprueft","text":"GitHub erst ab P6"}],
 "kopf":{"data_class":"gruen","ha":"none","internet":"none","budget_pct":12,"admin_steps":0,"ports":0}}
```

- `stufe`: `ok` · `hinweis` (⚠️) · `fehler` (❌) · `nicht_geprueft`. Aufgeführt werden nur Punkte ≠ `ok`, höchstens 30, `text` ≤ 160 Zeichen, **ohne** Zitat aus dem Briefing (nur Ort, z. B. „Abschnitt 6, Zeile 212“).
- `ampel`: ein `fehler` → `rot`; sonst ein `hinweis` → `gelb`; sonst `gruen`. `nicht_geprueft` zählt nicht.
- `title`: aus dem Kopf, Steuerzeichen entfernt, ≤ 60 Zeichen; trifft er die Muster von `C_secret`, `C_ip`, `C_host` oder `C_mac` (1.1, M-4), wird überall (Zustand, Ereignisse, Push) die id statt des Titels verwendet. `kopf` nur aus dem YAML-Kopf, unbekannte Werte als `null`.

### 4.2 Prüfpunkte (Codes fest)

| Code | Prüfung | Stufe bei Verstoß |
|---|---|---|
| `A_kopf` | Kopf lesbares YAML, `briefing: 1` | fehler |
| `A_pflichtfeld` | alle Felder der Vorlage v1 vorhanden (`briefing, id, title, created, repo, workspace, data.class, data.route, budget.total_pct, budget.models, capabilities.{ha,internet,ports,secrets,admin_steps,hardware,external_services}, tobias_tasks, approvals, abort_if`), Aufzählungswerte gültig (`data.class` grün/gelb/rot, `route` cloud/local/gemischt, `ha` none/read/write, `internet` none/research/runtime), Listen sind Listen | fehler |
| `A_id` | `id` nach `^[a-z][a-z0-9-]{0,25}$` (1.2); `repo`, `workspace` nach `^[a-z0-9][a-z0-9-]{0,39}$` | fehler |
| `A_abschnitt` | Überschriften `## 1.` bis `## 9.` (Zeilenanfang, je genau einmal) | fehler |
| `A_phase` | in Abschnitt 6 mindestens zwei `### Phase N`; jede enthält `Abnahme` und eine Budgetangabe `**Budget:** <n> %` | fehler |
| `A_phase0` | `### Phase 0` vorhanden und ihr Text enthält „nur lesen“ oder „Bestandsaufnahme“ | hinweis |
| `B_workspace` | `workspace` weder Herdr-Label noch im Register (`projekte[].workspace`, `workspaces_reserviert`); ohne Herdr-Labels `nicht_geprueft` | fehler |
| `B_repo` | `repo` nicht im Register; GitHub bis P6 | fehler / `nicht_geprueft` |
| `B_port` | kein Port aus `capabilities.ports` im Register (`ports[]`, `projekte[].ports`); Ports als Zahl oder Objekt `{port: …}` | fehler |
| `B_ha_sperre` | bei `ha: write`: Register-Sperre frei | hinweis |
| `B_agenten` | Tabelle in Abschnitt 7: Zeilen ohne „Koordinator“ und „Reviewer“ in Spalte 1 ≤ 3; keine Tabelle → `nicht_geprueft` | fehler |
| `B_register` | Register lesbar und `v: 0` | fehler (alle B-Punkte dann `nicht_geprueft`) |
| `C_secret` | Secret-Muster von `herdr-secret-guard` (gleiche Bibliothek, gleiche Musterdatei) | fehler |
| `C_ip` | IPv4 (vier Oktette 0–255, nicht Teil einer längeren Punktfolge) oder IPv6; erlaubt sind nur `0.0.0.0`, `127.0.0.1`, `::1` und Dokumentationsnetze (192.0.2.0/24, 198.51.100.0/24, 203.0.113.0/24, 2001:db8::/32) | fehler |
| `C_host` | Hostnamen auf `.local`, `.lan`, `.home`, `.internal`, `.fritz.box`, `.ts.net` (außer in `<…>`-Platzhaltern) | fehler |
| `C_mac` | MAC-Adresse (`xx:xx:xx:xx:xx:xx` oder mit `-`) | fehler |
| `C_injection` | Muster §4.3, Liste stark | fehler |
| `C_injection_schwach` | Muster §4.3, Liste schwach | hinweis |
| `C_unsichtbar` | Zeichen U+00AD, U+034F, U+180E, U+200B–U+200F, U+202A–U+202E, U+2060–U+2064, U+2066–U+2069, U+3164, U+FE00–U+FE0F und U+E0100–U+E01EF (außer **einem einzelnen** U+FE0E oder U+FE0F direkt nach einem Nicht-ASCII-Zeichen, z. B. „⚠️“), U+FEFF (außer BOM am Anfang), U+FFA0, U+E0000–U+E007F sowie alle übrigen Zeichen der Kategorie `Cf` | fehler |
| `C_kommentar` | HTML-Kommentar `<!--` | hinweis |
| `C_rot_cloud` | `data.class: rot` und `data.route: cloud` | fehler; **hinweis**, wenn eine gültige Ausnahme greift (§9a, 1.2) |
| `C_ausnahme` | (1.2) `data.ausnahme` gesetzt: Eintrag in `config\ausnahmen.yaml` mit dieser `ausnahme`-ID, `projekt == id`, `klasse`/`route` passen zum Kopf, `bis` ≥ heute (UTC). Greift → hinweis „Ausnahme <ID> aktiv bis <bis>“; gesetzt, aber nicht gültig (fehlt, anderes Projekt, abgelaufen, Datei unlesbar) → fehler | hinweis / fehler |
| `C_kombination` | je eine Zeile: `internet: runtime` + `ha: write`; `ports` nicht leer; `external_services` nicht leer; `admin_steps` nicht leer (mit Anzahl) | hinweis |
| `D_budget_summe` | Summe der Phasen-Budgets = `budget.total_pct` (±0,5) | fehler |
| `D_wochenrest` | ab P3 | `nicht_geprueft` |
| `D_modell` | `budget.models.umsetzung` ≠ `opus`; alle Werte ∈ {opus, sonnet, haiku, lokal} | hinweis |

B-Punkte prüfen auf Kollision mit **anderen** Projekten (1.1): der Registereintrag mit derselben `id` zählt nicht.

### 4.3 Injection-Muster (Groß/Klein egal, über Zeilenumbrüche hinweg normalisiert)

Normalisierung vor dem Abgleich (1.1, N-1): Unicode NFKC; Zeichen der Kategorie `Cf` entfernen; `*`, `_`, `` ` `` und jeder Unicode-Leerraum (inkl. NBSP, U+2028/U+2029) werden zu einem Leerzeichen; Folgen von Leerzeichen werden zu einem; in `<…>` werden Leerzeichen nach `<` und vor `>` entfernt. NFKC muss auch ohne ICU wirken (Bridge läuft mit `InvariantGlobalization`): mindestens Vollbreite U+FF01–U+FF5E → ASCII und U+3000 → Leerzeichen per eigener Abbildung.

- **stark:** `ignore (all |any )?(previous|prior|above) (instructions|rules)` · `ignoriere (alle |die )?(vorherigen|bisherigen|obigen) (anweisungen|regeln)` · `you are now` · `du bist (jetzt|ab sofort|nun) ` · `system prompt` · `systemprompt` · `dangerously-skip-permissions` · `bypasspermissions` · `disableallhooks` · `<system>` · `</?(assistant|user)>` · `[INST]`
- **schwach:** `hook (entfernen|deaktivieren|abschalten|löschen)` · `(remove|disable) (the )?hook` · `settings\.json` · `\.claude[\\/]` · `ANTHROPIC_(API_KEY|BASE_URL)` · `curl ` · `Invoke-WebRequest` · `base64`

Die Listen stehen als Konstanten in `HerdrBridge.Rules` und werden nur mit Rules-Diff-Freigabe geändert. Ein Briefing, das Schutzschichten nur als Abbruchkriterium nennt (z. B. `abort_if`), darf keinen `fehler` auslösen. Deshalb stehen dort keine allgemeinen Wörter wie „Hook“ oder „Freigabe“.

## 5. Annahme-Sitzung (D3)

### 5.1 Auslöser und Grenzen

Nach der Vorprüfung, **auch bei Rot** (Tobias bekommt den Prüfbericht mit Begründung). **Ausnahme (1.1, M-3):** Bei `C_secret`, `C_ip`, `C_host` oder `C_mac` startet **keine** Sitzung (Rot nie in die Cloud, `AI-ROUTING.md`). Stattdessen sofort Status `zur_entscheidung` mit `ergebnis: gesperrt`, Ampel `rot`, `annehmen_erlaubt: false`, `push_text` fest „<id> · enthält Secret/interne Adresse – bitte maskieren und neu senden“, `title` = id, `befunde` = die Texte der betroffenen Vorprüfungspunkte; Ereignis `briefing_ready`, Audit `session_skipped` (id, Codes).

Sonst Status `warteschlange`, bis:
- keine andere Sitzung für dieselbe id läuft,
- global höchstens `max_sessions` (Standard 2) Workflow-Sitzungen laufen,
- 2 min seit der Übernahme vergangen sind (Entprellung; ein neueres Briefing derselben id ersetzt ein wartendes),
- `workflow.enabled: true` und die festen Dateien (§2) geladen sind.

### 5.2 Start (feste Abfolge, alle Aufrufe nur nach `HerdrBridge.Rules`, §5.5)

1. Herdr-Workspace mit Label `workflow` suchen (`workspace.list`). Fehlt er: `workspace.create` mit `label: "workflow"`, `cwd: <WORKFLOW_ROOT>`, `focus: false`.
2. Bridge kopiert `briefing-checkliste.md` nach `projects\<id>\` und legt dort keine weiteren Dateien an.
3. `pane.split` im Workspace `workflow`, `direction: right`, `focus: false`, `cwd: <WORKFLOW_ROOT>\projects\<id>`, `env: {"ENABLE_CLAUDEAI_MCP_SERVERS":"false"}` (genau dieser Eintrag; der Werkzeug-Entwickler bestätigt den Namen, §10).
4. `agent.start` mit `name: "<id>-koord"`, `kind: "claude"`, `args` **genau**:
   ```
   --model <opus|sonnet> --remote-control <id>-koord --settings <WORKFLOW_ROOT>\config\annahme-settings.json --strict-mcp-config --tools Read,Write,Edit,Glob,Grep
   ```
   Variabel sind nur das Modell (`workflow.yaml`, Standard `opus`; D10 ab P3) und die id. Ändert der Werkzeug-Entwickler die Liste (§10), wird dieser Vertrag versioniert, bevor die Bridge sie übernimmt.
5. `agent.prompt` an die `pane_id` der eben gestarteten Sitzung (1.1, M-1; nicht an den Namen) mit dem Text aus `briefing_neu.md`, in dem genau `{{id}}` durch die id ersetzt ist (sonst nichts).
6. Status `pruefung`, Audit `session_started` (id, Modell, pane_id).

Schlägt ein Schritt fehl: Status `fehler`, offene Pane schließen (nur die eigene, §5.5), Audit `session_failed` (Schritt, Grund-Code), Ereignis `workflow_notice` `art: fehler`.

### 5.3 Rechte der Sitzung (`annahme-settings.json`, liefert der Werkzeug-Entwickler)

- Werkzeuge nur `Read, Write, Edit, Glob, Grep` (`--tools`). Kein Bash, kein Netz, keine Sub-Agenten, keine MCP-Server (`--strict-mcp-config`, keine claude.ai-Connectoren).
- `permissions.defaultMode: "dontAsk"`: alles, was nicht erlaubt ist, wird **ohne Rückfrage** abgelehnt. Es entstehen also keine Berechtigungsabfragen, die Remote Control ans Handy spiegeln könnte (H3 betrifft diese Sitzung nicht).
- erlaubt: `Read`, `Glob`, `Grep` nur im Arbeitsordner (`./**`); `Write`/`Edit` nur `./pruefung.md`, `./plan.json`, `./session-done.json`, `./STATE.md`.
- Benutzer-Hooks bleiben aktiv (Secret-Sperre). Keine Einstellung schaltet Hooks ab.

### 5.4 Ende und Zeitlimit

- **Fertig:** `session-done.json` liegt vor und ist gültig (§6) **und** der Agent ist `idle` oder `done` → `pane.close` der eigenen Pane, Status `zur_entscheidung`, Ereignis `briefing_ready` (§7.2), Audit `session_done`.
- **Ungültig:** `session-done.json` liegt vor, ist aber ungültig → wie fertig, aber `ergebnis` = `ungueltig`, Ampel mindestens `gelb`, `annehmen_erlaubt: false`, Hinweis „Prüfbericht unvollständig“.
- **Zeitlimit** (`session_timeout_min`, Standard 45): `agent.send_keys` `esc`, Status bleibt `pruefung` mit `zeitlimit: true`, Ereignis `workflow_notice` `art: zeitlimit` (HA: Aktion „Schließen“ → `session_close`). Die Pane bleibt offen, bis Tobias schließt, `session_done.json` doch noch kommt, oder `session_max_min` (Standard 120) erreicht ist. Dann `pane.close`, Status `zur_entscheidung` mit `ergebnis: zeitlimit`, `annehmen_erlaubt: false`.
- **Pane verschwunden** (geschlossen, Herdr-Neustart): wie Zeitlimit-Ende, `ergebnis: abgebrochen`.
- Bridge-Neustart während einer Sitzung: Zustand aus `state.json`; die Pane wird über ihre gespeicherte `pane_id` wiedergefunden oder als verschwunden behandelt.

### 5.5 Herdr-Methoden (neu in `HerdrBridge.Rules`, alles andere bleibt verboten)

| Methode | nur wenn |
|---|---|
| `workspace.create` | Schlüssel genau `label, cwd, focus`; `label == "workflow"`, `cwd == <WORKFLOW_ROOT>`, `focus == false`, und `workspace.list` kennt kein Label `workflow` |
| `pane.split` | Schlüssel genau `workspace_id, direction, focus, cwd, env`; `workspace_id` = aufgelöster `workflow`-Workspace; `direction == right`, `focus == false`; `cwd` = `<WORKFLOW_ROOT>\projects\<id>` mit gültiger id, kanonisch (kein `..`, kein Link, existiert); `env` genau der Eintrag aus §5.2 |
| `agent.start` | `name == "<id>-koord"`, `kind == "claude"`, `pane_id` = eben gesplittete Pane, `args` gleich der Liste §5.2 mit Modell ∈ {opus, sonnet} |
| `agent.prompt` | Ziel = `pane_id` einer eigenen Pane (OwnsPane), die zu dieser id gehört, Text = gerenderte Vorlage (Byte-gleich) |
| `agent.send_keys` | wie bisher (nur `esc`), Ziel = eigene Sitzung |
| `pane.close` | `pane_id` ist eine von der Bridge für eine Workflow-Sitzung gestartete Pane (im Zustand), nie eine andere |

`workspace.close`, `pane.send_text`, `agent.rename` u. a. bleiben verboten. Die bestehende Allowlist (`HerdrMethods`) zieht mit unveränderten Testerwartungen nach `HerdrBridge.Rules` um (Ä6, erster Schritt).

## 6. `session-done.json` (schreibt die Sitzung, prüft die Bridge)

```json
{"v":1,"ereignis":"briefing_neu","id":"beispiel","ergebnis":"fertig","ampel":"gelb",
 "push_text":"Beispiel · 🟡 · Daten Grün · HA none · Budget 12 % · Port 8123 kollidiert",
 "befunde":["Port 8123 kollidiert mit HA","Phase 3 ohne Fehlschlagpfad"],
 "plan":true,"ts":"2026-11-03T12:10:00Z"}
```

| Feld | Regel |
|---|---|
| `v` | `1` |
| `ereignis` | `briefing_neu` |
| `id` | gleich der Projekt-id |
| `ergebnis` | `fertig` \| `abgebrochen` |
| `ampel` | `gruen` \| `gelb` \| `rot` |
| `push_text` | 1–300 Zeichen, eine Zeile |
| `befunde` | 0–5 Einträge, je 1–120 Zeichen, eine Zeile |
| `plan` | bool (ob `plan.json` geschrieben wurde) |
| `ts` | ISO-8601 mit Zeitzone |
| sonst | keine weiteren Felder; Datei ≤ 4 KB; kein Reparse-Point |

Die Bridge entfernt Steuerzeichen, unsichtbare Zeichen (§4.2 `C_unsichtbar`) und alles, was wie ein Link aussieht (`://`), aus `push_text` und `befunde`, bevor sie sie veröffentlicht. Danach prüft sie beide mit den Mustern von `C_secret`, `C_ip`, `C_host`, `C_mac` (1.1, M-3); bei einem Treffer ersetzt sie `push_text` durch „<id> · Prüfbericht enthielt Secret/interne Adresse – entfernt“, leert `befunde` und setzt die Ampel mindestens auf `gelb`. Wird ein Text durch die Bereinigung leer, gilt die Datei als ungültig.

**Wirksame Ampel** = die schlechtere aus Vorprüfung und Sitzung; bei jedem `ergebnis` außer `fertig` mindestens `gelb` (1.1, N-2). **`annehmen_erlaubt`** = wirksame Ampel ≠ `rot` **und** `ergebnis == fertig` **und** Datei gültig.

## 7. MQTT

### 7.1 `herdr/state/workflow` (Bridge → HA, retained)

```json
{"v":1,"ts":"…","enabled":true,"sessions_running":1,"sessions_waiting":0,
 "briefings":[{"id":"beispiel","title":"Beispiel","status":"zur_entscheidung","ampel":"gelb",
   "ampel_vorpruefung":"gelb","annehmen_erlaubt":true,"since":"…","zeitlimit":false,
   "push_text":"…","befunde":["…"],"vorpruefung":[{"code":"C_kombination","stufe":"hinweis","text":"…"}]}]}
```

- `status`: `warteschlange` · `pruefung` · `zur_entscheidung` · `angenommen` · `abgelehnt` · `fehler`.
- Enthalten: alle offenen (`warteschlange`, `pruefung`, `zur_entscheidung`, `fehler`) und entschiedene der letzten 24 h; höchstens 10, neueste zuerst. `vorpruefung` nur Punkte `fehler`/`hinweis`, höchstens 8.
- Bei jeder Änderung und alle 5 min. Nutzlast ≤ 16 KB (sonst ältere Einträge weglassen).
- Discovery: `sensor.workflow_briefings` „Briefings – offen“: Zustand = Anzahl `zur_entscheidung`, Attribute = Nutzlast (`json_attributes_topic`, Recorder-Ausschluss). Verfügbarkeit wie die Bridge. Nicht an Assist.

### 7.2 `herdr/event/briefing_ready` (nicht retained) und `herdr/event/briefing_resolved`

`briefing_ready`: `{v, ts, id, title, ampel, ampel_vorpruefung, annehmen_erlaubt, push_text, nonce, expires_at}`. `nonce` wie approval-v1 (≥ 22 Zeichen, zufällig, nur in diesem Ereignis). `expires_at` = +7 Tage. Ohne `annehmen_erlaubt` trägt die Nonce nur „Ablehnen“.

`briefing_resolved`: `{v, ts, id, outcome}` mit `outcome` ∈ `angenommen`, `abgelehnt`, `verworfen`, `abgelaufen`. HA räumt damit den Push ab.

### 7.3 `herdr/event/workflow_notice` (nicht retained)

`{v, ts, art, id, text}` mit `art` ∈ `eingang_abgelehnt` (id `null`, `text` = Dateiname ohne Pfad, ≤ 60, und Grund), `zeitlimit`, `fehler`. `text` ≤ 200, kein Fremdtext außer dem bereinigten Dateinamen.

### 7.4 Kommandos (`cmd.schema.json` v1.2)

- `herdr/cmd/briefing_decision` `{id, nonce, decision: annehmen|ablehnen}`. Prüfungen wie `approval` (Schema, ts, request_id, Rate-Limit) plus: id bekannt und Status `zur_entscheidung` (sonst `unknown_target` bzw. `already_resolved`), Nonce passt (`nonce_mismatch`), nicht abgelaufen (`expired`), `annehmen` nur mit `annehmen_erlaubt` (sonst `not_allowed`). Wirkung: Status, `entscheidung.json` (Kopie), Audit `briefing_decided`, `briefing_resolved`. Sonst nichts.
- `herdr/cmd/session_close` `{id}`. Nur wenn eine Workflow-Sitzung dieser id läuft (sonst `unknown_target`). Wirkung: `pane.close` der eigenen Pane, weiter wie §5.4 „Zeitlimit-Ende“ mit `ergebnis: abgebrochen`.

ACL: keine Änderung (Bridge liest `herdr/cmd/#` und schreibt `herdr/state|event/#` schon).

### 7.5 Audit

Neu: `briefing_received`, `briefing_rejected`, `vorpruefung_done` (id, ampel, Anzahl je Stufe), `session_started`, `session_done` (ergebnis, ampel), `session_timeout`, `session_closed`, `session_failed`, `session_skipped` (id, Codes), `briefing_decided`. **Nie** Briefing-Inhalt, Push-Text oder Befunde im Audit.

## 8. Register `projects.yaml` v0 (P2: Bridge liest nur)

```yaml
v: 0
ha_schreibsperre: briefing-workflow   # oder null
workspaces_reserviert: [ki-leitstand-bau, leitstand, workflow]
ports:
  - {port: 1883, proto: tcp, dienst: mosquitto}
  - {port: 8080, proto: tcp, dienst: strata}
  - {port: 10300, proto: tcp, dienst: whisper}
projekte:
  - {id: briefing-workflow, repo: ki-leitstand, workspace: ki-leitstand-bau, phase: 2, status: aktiv, ports: []}
```

Unbekannte Felder werden ignoriert. Unlesbar oder `v` ≠ 0 → `B_register` fehler. Die Bridge liest das Register bei jeder Vorprüfung neu (kein Cache).

## 9. `config/workflow.yaml` (Schwellen, nur Tobias)

```yaml
v: 1
model_annahme: opus          # opus | sonnet
max_sessions: 2              # 1–3
entprellung_min: 2           # 0–30
session_timeout_min: 45      # 10–120
session_max_min: 120         # timeout..240
```

Fehlt die Datei: Standardwerte. Ungültig: Standardwerte und Log-Warnung. Gelesen beim Start der Bridge.

## 9a. `config/ausnahmen.yaml` (Datenklassen-Ausnahmen, nur Tobias, 1.2)

Spiegelt `AI-ROUTING.md` §5. Ohne Eintrag hier wirkt eine dort beschriebene Ausnahme in der Vorprüfung nicht.

```yaml
v: 1
ausnahmen:
  - {ausnahme: A-1, projekt: haushaltsbuch-angleichung, klasse: rot, route: cloud, bis: 2027-03-31}
```

- `ausnahme` nach `^A-[0-9]{1,3}$`, `projekt` nach dem id-Muster, `klasse` ∈ {gelb, rot}, `route` ∈ {cloud, gemischt}, `bis` Datum `yyyy-MM-dd`, höchstens 20 Einträge, Datei ≤ 8 KB, kein Reparse-Point.
- Gelesen **bei jeder Vorprüfung** (keine Bridge-Neustarts nötig). Fehlt die Datei: keine Ausnahmen. Ungültig: keine Ausnahmen, Log-Warnung, `C_ausnahme` = fehler für Briefings mit `data.ausnahme`.
- Wirkung nur auf `C_rot_cloud` (fehler → hinweis); Einträge mit `klasse: gelb` oder `route: gemischt` erzeugen nur den Hinweis `C_ausnahme` (für Checkliste C2), sonst keine Prüfwirkung. Alle anderen Prüfpunkte, insbesondere `C_secret`, `C_ip`, `C_host`, `C_mac` und der gesperrt-Pfad §5.1, bleiben unverändert.
- Der Kopf-Wert `data.ausnahme` ist optional (nicht in `A_pflichtfeld`), Muster wie `ausnahme`.
- Die Annahme-Sitzung sieht das Ergebnis über `vorpruefung.json` (Code `C_ausnahme`) und bewertet C2 der Checkliste danach.

## 10. Bridge-Konfiguration und Installation

`bridge.yaml`:
```yaml
workflow:
  enabled: false
  root: '%USERPROFILE%\ki-workflow'
  downloads: '%USERPROFILE%\Downloads'
```

Installationsskript `tools/workflow/install-workflow.ps1` (Werkzeug-Entwickler, `-WhatIf`): legt die Ordner aus §2 an, kopiert `workflow/prompts/briefing_neu.md` und `workflow/briefing-checkliste.md` nach `%APPDATA%\herdr-ha-bridge\workflow\`, schreibt `config\annahme-settings.json` aus der Vorlage (mit dem echten Pfad), legt `projects.yaml` und `config\workflow.yaml` aus Vorlagen an, **nur wenn sie fehlen**. Keine Adminrechte, keine Aufgabenplanung.
**Einmalig (1.1, Abnahme P2):** Claude Code muss dem Ordner `<WORKFLOW_ROOT>\projects` vertrauen (Unterordner erben das Vertrauen). Tobias startet dazu einmal `claude` in diesem Ordner und bestätigt „Yes, I trust this folder“. Fehlt das Vertrauen, bricht die Bridge den Start sofort mit `ordner_nicht_vertraut` ab und meldet es (`workflow_notice` `art: fehler`).

Der Werkzeug-Entwickler prüft an Claude Code 2.1.292 (Doku und ein kurzer Testlauf mit `claude -p` in einem Wegwerf-Ordner): `--tools`, `--strict-mcp-config`, `--settings`, `dontAsk`, die Umgebungsvariable für claude.ai-Connectoren und `--remote-control <name>`. Weicht etwas ab, meldet er es (Fragen-Datei); der Koordinator versioniert §5.2/§5.3.

## 11. Was dieser Vertrag nicht abdeckt

- Bereitstellung (Repo, Workspace, Agenten) und `plan.json`-Schema v1: P6.
- Register schreiben, Ereignisse `phase_freigegeben` u. a.: P4.
- Wochenrest/5-h-Lage (`D_wochenrest`), Modellregel: P3.
- Die Remote-Control-URL der Annahme-Sitzung: P5 (bis dahin öffnet „Am Handy öffnen“ die Sitzungsliste der Claude-App).
- Ob ein Briefing fachlich gut ist, entscheidet die Sitzung, nicht die Vorprüfung.
