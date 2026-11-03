# Auftrag Reviewer: briefing-workflow Phase 2, Review Bridge + Rules + Annahme-Rechte

Von: Koordinator · Stand: 03.11.2026 · Modell: Opus, frisch · Rolle: Prompt **P5** in `prompts-lokale-ki-v1.md` (Haltung: unabhängig, du änderst nichts). Gezielt lesen, kein Vollreview der alten Bridge.

## Gegenstand

main ab `f3205bb` bis HEAD (Merges `db6d6a1`, Korrekturen `e55f9e9`, `d23a54c`). Grundlage: `contracts/workflow-v1.md` 1.0, `contracts/cmd.schema.json` 1.2, Übergaben `team/bw-bridge-p2-done.md`, `team/bw-werkzeug-p2-done.md`, `team/bw-ha-p2-done.md`. Der Rules-Diff (`bridge/src/HerdrBridge.Rules/**`) braucht danach Tobias' Freigabe – dein Befund ist die Grundlage.

## Prüfe

1. **Neue Herdr-Befugnis** (`WorkflowPolicy`, §5.5): `workspace.create`, `pane.split` mit `env`, `agent.start`, `agent.prompt`, `pane.close` nur für den eigenen Workflow-Workspace/eigene Panes und nur mit gerenderten Prompts? Kann ein Briefing-Inhalt, Dateiname, `id` oder MQTT-Kommando Argumente, Umgebungsvariablen, Ziel-Pane oder Prompt-Text außerhalb der Vorlage steuern? `agent.send_keys` ohne Zielbindung (Übergabe Punkt 5) bewerten.
2. **Eingang** (§3): Dateien aus Downloads/Eingang – Pfadtraversal, Symlinks/Junctions (ungetestet!), Größe, Stabilitätsprüfung, Ersetzen wartender Briefings (Auslegung §3.6/§5.1), Rate-Limits. Kann eine Datei die Bridge zum Schreiben/Lesen außerhalb von `root`/`data_dir` bringen?
3. **Vorprüfer** (`PreCheck`, §4): Umgehung der Injection-/Secret-/IP-/Host-/Unsichtbar-Muster (Normalisierung, Unicode, Zeilenumbrüche, HTML-Kommentare); fail-closed bei Parserfehlern; Ampel-Logik §4.2.
4. **session-done** (§6): Kann die Annahme-Sitzung (Agent mit Schreibrecht im Projektordner) `annehmen_erlaubt`, Ampel oder Befunde fälschen bzw. die festen Dateien/Kopien manipulieren? Zeitlimit 45/120 min, unvollständige Läufe mindestens gelb.
5. **Annahme-Rechte**: `workflow/config/annahme-settings.template.json` + Installiert `%USERPROFILE%\ki-workflow\config\annahme-settings.json`: keine Bash/kein Netz/kein MCP, Schreiben nur erlaubte Dateien; passt das zu dem, was die Bridge der Sitzung übergibt?
6. **MQTT/HA**: `briefing_decision`, `session_close` – Allowlist, Replay/ts/Schema wie bisher, Nonce/Bestätigung (Annehmen mit authenticationRequired auf HA-Seite), nichts aus dem Briefing ungefiltert in Push/Sensor-Attribute (Länge, Datenklasse Gelb/Rot laut `AI-ROUTING.md`).
7. **Audit/Log**: keine Briefing-Inhalte oder Secrets im Log.
8. **Tests**: `cd bridge; dotnet test HerdrBridge.slnx --blame-hang-timeout 60s` **einmal**, nicht parallel, danach `taskkill /F /IM testhost.exe` prüfen (ein hängender testhost hat heute den PC per Speichermangel abgeschossen). Ergebnis notieren.

## Ergebnis

`review/bw-p2.md` im Repo `ki-leitstand` (main): Befunde mit Stufe hoch/mittel/niedrig, Beleg (Datei:Zeile), Empfehlung; Liste dessen, was du nicht prüfen konntest. Nur diese Datei schreiben, auf main committen, Zug beenden. Befunde „hoch“ blockieren `workflow.enabled: true`.
