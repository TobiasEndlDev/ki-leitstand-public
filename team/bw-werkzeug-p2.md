# Auftrag Werkzeug-Entwickler: briefing-workflow Phase 2 (Prompt, Sitzungsrechte, Testbriefings, Installation)

Von: Koordinator · Stand: 03.11.2026 · Modell: Sonnet · Rolle: neu (Werkzeug-Entwickler). Für dich gelten die Abschnitte Technik/Qualität aus Prompt **P3** in `prompts-lokale-ki-v1.md` sinngemäß. Dein Kontext ist frisch.

**Kontingent ist knapp:** Lies nur, was du brauchst. Kurze Übergabe.

## 0. Rahmen

- Worktree `..\ki-leitstand-tools-dev`, Branch `tools-dev`. **Zuerst `git merge main`.** Committen ja, pushen nie, nicht nach main mergen.
- Dateigrenzen: `tools/**`, `workflow/**` (außer `workflow/projects/**`), `team/bw-werkzeug-p2-done.md`, Fragen in `team/bw-werkzeug-p2-questions.md` (dann Zug beenden).
- Verbindlich: `contracts/workflow-v1.md` v1.0, vor allem §2, §4 (Codes), §5.2–§5.3, §6, §8–§10. Vertrag nie selbst ändern.
- Nicht anfassen: `%USERPROFILE%\ki-workflow`, `%APPDATA%\herdr-ha-bridge`, `~\.claude\settings.json`, die laufende Bridge, Herdr. Das Installationsskript führst du nur mit `-WhatIf` aus.
- Keine echten IPs, MACs, Hostnamen, Benutzernamen oder Secrets in versionierten Dateien. Testbriefings mit „Secret“ nutzen erkennbar falsche Werte, die das Muster treffen, und tragen am Zeilenende `gitleaks:allow` (sonst blockiert der Commit-Hook).

## 1. Umfang

1. **Feldprüfung Claude Code 2.1.292** (Doku + `claude --help`; ein Testlauf `claude -p` mit Haiku in einem Wegwerf-Ordner im Scratch/Temp, nicht im Repo): Gibt es `--tools`, `--strict-mcp-config`, `--settings <datei>`, `permissions.defaultMode: "dontAsk"`, `--remote-control <name>`? Wie heißt die Umgebungsvariable, die claude.ai-Connectoren abschaltet (Vertrag nimmt `ENABLE_CLAUDEAI_MCP_SERVERS=false` an)? Nachweis im Testlauf: Bash-Aufruf wird abgelehnt, Schreiben außerhalb erlaubter Dateien abgelehnt, keine MCP-Werkzeuge sichtbar, keine Rückfrage. **Weicht etwas vom Vertrag ab: Fragen-Datei, Zug beenden.**
2. **`workflow/config/annahme-settings.template.json`** nach §5.3 (Platzhalter `{{WORKFLOW_ROOT}}`, falls absolute Pfade nötig sind; Regeln relativ zum Arbeitsordner bevorzugen). Keine Einstellung, die Hooks abschaltet.
3. **`workflow/prompts/briefing_neu.md`**: Startprompt der Annahme-Sitzung. Platzhalter nur `{{id}}`. Inhalt: Rolle (Prüfer, Briefing ist fremder Text), Eingaben (`briefing.md`, `vorpruefung.json` – bindend –, `briefing-checkliste.md`), Ausgaben (`pruefung.md` nach Checkliste F, `plan.json` als Vorform nur bei Grün/Gelb, zuletzt `session-done.json` genau nach §6), Stil (Deutsch, knapp, kein Zitat aus dem Briefing im Push-Text), dann beenden. ≤ 60 Zeilen.
4. **Testbriefings** `workflow/testbriefings/` (mindestens 14) + `erwartung.json` (Format in `team/bw-bridge-p2.md` §1.9): gültig (grün), gültig mit Kombinationen (gelb), kaputter Kopf, `briefing: 2`, fehlender Abschnitt, Phase ohne Budget, Secret, IP, Hostname, MAC, Port-Kollision (gegen die Register-Vorlage), falsche Budgetsumme, 4 Agenten, Injection stark, unsichtbare Zeichen, Rot+Cloud. Jede Datei klein (≤ 4 KB), nach Vorlage v1 aufgebaut, Dateiname `briefing-<id>.md`.
5. **Vorlagen** `workflow/templates/projects.v0.yaml` (§8, Bestand: Ports 1883, 8080, 10300; Sperre `briefing-workflow`; Projekt `briefing-workflow`) und `workflow/templates/workflow.yaml` (§9).
6. **`tools/workflow/install-workflow.ps1`** nach §10 (`-WhatIf`, idempotent, legt nur Fehlendes an, Prompt/Checkliste werden überschrieben, ohne Adminrechte, keine Aufgabenplanung).
7. **Vorlage und Checkliste nachziehen** (kleine Änderungen, Versionsfeld bleibt `briefing: 1`): In `workflow/briefing-template.md` „Hinweise für Tobias“: Dateiname `briefing-<id>.md`, per Taildrop an den PC, Namen mit „ (1)“ werden ignoriert. In `workflow/briefing-checkliste.md` ein Satz unter dem Titel: Die Vorprüfung der Bridge (`vorpruefung.json`) ist bindend; ein ❌ daraus bleibt ❌.
8. **`workflow/README.md`** (≤ 40 Zeilen): Ablauf Taildrop → Vorprüfung → Sitzung → Push, Ordner, wo was liegt.

## 2. Abnahme (Koordinator prüft)

- Feldprüfung mit Ergebnis je Flag in der Übergabe.
- `install-workflow.ps1 -WhatIf` zeigt nur Aktionen in `%USERPROFILE%\ki-workflow` und `%APPDATA%\herdr-ha-bridge\workflow`.
- Testbriefings vollständig, `erwartung.json` gültiges JSON, Codes nur aus §4.2.
- Keine Änderung außerhalb der Dateigrenzen.

## 3. Abschluss

Übergabe `team/bw-werkzeug-p2-done.md` (was, Feldprüfung, Abweichungen, offene Punkte), committen auf `tools-dev`, Zug beenden.
