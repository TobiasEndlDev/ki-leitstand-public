# Auftrag Reviewer – nach Phase 4

Von: Koordinator · Stand: 28.10.2026 · Rolle: Prompt **P5** in `prompts-lokale-ki-v1.md`, zuerst lesen und genau befolgen. Du hast an diesem System nicht mitgebaut.

## Unterlagen

- `briefing-lokale-ki-v1.md` (§5, §8, §12, Anhang A)
- `contracts/` (insb. `approval-v1.md` v1.0.1, `cmd.schema.json`, `mqtt-v1.md` v1.1.1)
- `bridge/` (Code, Skripte), `tests/bridge/`, `jobs.yaml`
- Testprotokolle: `team/e2e-phase4.md`, `team/bridge-phase4-done.md`, `team/ha-phase4-done.md`, Phase-3-Bericht `phase-reports/phase3.md`
- HA über den MCP-Server `HA` **nur lesend** (keine `set`/`remove`/`call_service`/`restart`/`mqtt.publish`)

## Grenzen

- Du änderst nichts: kein Code, keine Konfiguration, kein HA, kein Git-Commit außer deinem Bericht.
- **Nie gegen echte Arbeits-Agenten** (Session `default`, z. B. `ha-voice/voice-research`, `ki-leitstand-bau/*`). Angriffs- und Ablehnungstests nur mit den Unit-Test-Werkzeugen der Bridge oder in einer **eigenen benannten Herdr-Test-Session** mit einer Dry-Run-Bridge (`--dry-run --config … --command-file …`, siehe `team/bridge-phase4-done.md` §7), die du danach löschst. Die laufende Bridge (geplante Aufgabe) nicht anfassen.
- Keine Secrets ausgeben. `%USERPROFILE%\.claude.json`, `%APPDATA%\Strata\`, `%LOCALAPPDATA%\Strata\launch\` und Anmeldeinformationen nicht lesen.
- Prüfpunkt 4 (Injection) aus P5 gehört zu Phase 5. Hier entfällt er.

## Zusätzliche Prüfpunkte

- R-1: Andere HA-Benutzer können die MQTT-Tasten (Stopp, Auftrag, Modus) auslösen; Sichtbarkeit ist nur Komfort.
- B4/P8: Der interne Mosquitto-Benutzer `homeassistant` umgeht die ACL. Welche Wirkung hat das auf Freigaben, Jobs, Stopp?
- Die Hochrisiko-Liste (`RiskClassifier`): Umgehungen suchen (Schreibweisen, Verschachtelung, PowerShell-Aliasse, andere Werkzeuge wie `Write`/`Edit` auf Secret-Pfade, MCP-Werkzeuge).
- Allowlist der Herdr-Methoden: `pane.split` prüft den Arbeitsordner, nicht den Workspace des Jobs. Ist das ausnutzbar?
- Hook-Registrierung (`register-approve-hook.ps1`): fail-closed? Andere erlaubende `PermissionRequest`-Hooks?
- `jobs.yaml`: Kann ein Job-Prompt, eine Freigabe-Zeile oder ein Workspace-Label manipuliert werden, sodass etwas außerhalb der fünf Aktionen geschieht?

## Ergebnis

`review/phase4.md` nach P5: Befunde mit Stufe hoch/mittel/niedrig, Beleg, Empfehlung, und eine Liste dessen, was du **nicht** prüfen konntest. Dann committen (nur diese Datei, Branch `main`, nicht pushen) und den Zug beenden.
