# workflow/ — Briefing-Annahme (briefing-workflow, ab P2)

Vertrag: `contracts/workflow-v1.md`. Format des Briefings: `briefing-template.md` (v1).

## Ablauf
1. **Taildrop:** Briefing als `briefing-<id>.md` vom Handy an den PC senden (landet in `Downloads`).
2. **Eingang:** Die Bridge prüft Name, Größe, UTF-8 und Kopf, archiviert nach `eingang\` und legt `projects\<id>\briefing.md` an. Fehlerhaftes landet in `eingang\.abgelehnt\`.
3. **Vorprüfung:** deterministisch (C#), Ergebnis `vorpruefung.json`. Ein ❌ macht die Ampel rot, bindend.
4. **Sitzung:** Claude Code (Annahme, nur Lesen/Schreiben in `projects\<id>\`, ohne Bash/Netz/MCP) prüft nach `briefing-checkliste.md` und schreibt `pruefung.md`, bei Grün/Gelb `plan.json`, zuletzt `session-done.json`.
5. **Push:** HA zeigt Ampel und Befunde; Tobias tippt „Annehmen“ oder „Ablehnen“. Bis P6 setzt Annehmen nur den Status.

## Wo liegt was
| Ort | Inhalt |
|---|---|
| `workflow/` (Repo) | Vorlage, Checkliste, `prompts/briefing_neu.md`, `config/annahme-settings.template.json`, `templates/`, `testbriefings/` |
| `%USERPROFILE%\ki-workflow` | Laufzeitdaten: `eingang\`, `projects\<id>\`, `projects.yaml`, `config\` |
| `%APPDATA%\herdr-ha-bridge\workflow` | feste Dateien der Bridge (Prompt, Checkliste), `state.json` |

## Installation
`tools\workflow\install-workflow.ps1 -WhatIf` zeigt, was geschieht; ohne `-WhatIf` legt es Fehlendes an. Prompt und Checkliste werden überschrieben, Register und Schwellen nie.

## Testbriefings
`testbriefings/briefing-*.md` mit `erwartung.json` (Ampel und Codes je Datei). Prüfung: `HerdrBridge --vorpruefen <datei>`.
