# Übergabe Werkzeug-Entwickler: briefing-workflow P2

Branch `tools-dev`, `git merge main`: bereits aktuell. Nicht gepusht.

## Was
- `workflow/config/annahme-settings.template.json` (relative Regeln, kein Platzhalter nötig; Installer ersetzt `{{WORKFLOW_ROOT}}` falls später eingesetzt)
- `workflow/prompts/briefing_neu.md` (33 Zeilen, Platzhalter nur `{{id}}`)
- `workflow/testbriefings/` 16 Briefings + `erwartung.json` (Codes nur aus §4.2)
- `workflow/templates/projects.v0.yaml`, `workflow.yaml`
- `tools/workflow/install-workflow.ps1` (`-WhatIf`, optionale Parameter `-Root`, `-BridgeDir`)
- Vorlage (Hinweise für Tobias) und Checkliste (Satz zur bindenden Vorprüfung) nachgezogen, Version bleibt `briefing: 1`
- `workflow/README.md`

## Feldprüfung Claude Code 2.1.292
| Flag / Einstellung | Ergebnis |
|---|---|
| `--tools` | vorhanden. **Variadisch**: Prompt nie direkt dahinter; bei `agent.start` kommt der Prompt separat, die Liste steht in §5.2 am Ende, passt. Sicherer: `--tools=Read,Write,Edit,Glob,Grep` |
| `--strict-mcp-config` | vorhanden; im Testlauf keine mcp__-Werkzeuge |
| `--settings <datei>` | vorhanden (Datei oder JSON) |
| `defaultMode: "dontAsk"` | vorhanden (auch als `--permission-mode`); im Testlauf keine Rückfrage |
| `--remote-control [name]` | vorhanden (nur Hilfetext geprüft, nicht gestartet) |
| `ENABLE_CLAUDEAI_MCP_SERVERS` | Name steht im Binary (11 Treffer); Wirkung nicht einzeln belegt, da `--strict-mcp-config` im Testlauf ohnehin alle MCP ausschließt |

Testlauf (`claude -p`, Haiku, Wegwerf-Ordner im Scratch): Bash nicht verfügbar; Schreiben `../aussen.txt` und `./andere.txt` abgelehnt; `./pruefung.md` geschrieben; keine MCP-Werkzeuge; keine Rückfrage.

## Abweichungen vom Vertrag
- **§5.3 Regelschreibweise:** `Glob`/`Grep` werden von `Read(...)` abgedeckt, `Write` von `Edit(...)`. Eigene `Glob(...)`/`Write(...)`-Regeln erzeugen Warnungen. Die Vorlage nutzt daher `Read(./**)` und `Edit(<datei>)`; Verhalten entspricht dem Vertrag. Kein Änderungsbedarf an §5.2, nur Hinweis auf `--tools=` (variadisch).
- Die Warnungen erscheinen sonst auf stderr; Vorlage ist warnungsfrei geprüft.

## Offene Punkte
- Testbriefings noch nicht gegen `HerdrBridge --vorpruefen` gelaufen (Bridge-Zweig fehlt hier); Erwartungen aus §4.2 abgeleitet. `gelb-kombination` erwartet auch `B_ha_sperre` (Sperre gehört `briefing-workflow`).
- `-WhatIf` geprüft: nur Pfade unter `%USERPROFILE%\ki-workflow` und `%APPDATA%\herdr-ha-bridge\workflow`; real nicht ausgeführt.
