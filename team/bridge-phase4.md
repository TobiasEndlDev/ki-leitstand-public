# Auftrag Bridge-Entwickler – Phase 4 (Rückkanal: Freigaben, Stopp, Aufträge, Modus)

Von: Koordinator · Stand: 28.10.2026 · Rolle: Prompt **P3** in `prompts-lokale-ki-v1.md` (zuerst lesen). Dein Kontext ist frisch; der Stand von Phase 3 steht in `team/bridge-phase3-done.md`.

## 0. Rahmen

- Worktree `..\ki-leitstand-bridge-dev`, Branch `bridge-dev`. **Vorher `git merge main`** (main enthält die Phase-4-Verträge). Committen ja, pushen nie, nicht nach main mergen.
- Dateigrenzen: `bridge/`, `tests/bridge/`, `team/bridge-phase4-done.md`, Fragen in `team/bridge-phase4-questions.md`.
- Verbindlich: `contracts/approval-v1.md` (v1.0), `contracts/cmd.schema.json` (v1.0), `contracts/mqtt-v1.md` (v1.1, §14), `jobs.yaml` (v1), `contracts/strata-control.md`. Unklarheiten → Frage-Datei, Zug beenden, nicht selbst auslegen.
- Nur Phase 4. Keine Outbox, kein Leitstand (`leitstand_ask` → `not_enabled`).
- Pakete wie Phase 3. Für die Schema-Prüfung ist **ein** JSON-Schema-Paket erlaubt (z. B. `JsonSchema.Net`); alternativ handgeschriebene Prüfung mit Tests. Weitere Pakete → Frage.
- **Die echte Bridge läuft als geplante Aufgabe** `\ki-leitstand\herdr-ha-bridge` (App in `%LOCALAPPDATA%\herdr-ha-bridge\app`). Nicht anfassen, nicht stoppen, nicht neu installieren. Du testest mit `--dry-run`, eingebettetem Test-Broker und eigenen Herdr-Test-Sessions. Den Wechsel auf die neue Version macht der Koordinator.
- **Nie gegen echte Arbeits-Agenten testen.** Kein `agent.prompt`, `send_keys`, `agent.start`, `pane.split` in der Session `default`. Alles Mutierende nur in einer eigenen benannten Test-Session (`herdr --session <name> server`), die du danach löschst.
- Keine Änderung an `%USERPROFILE%\.claude\settings.json` (Hook-Registrierung kommt nach dem Review mit Tobias' OK). Du lieferst nur ein Skript dafür.
- Secrets wie Phase 3. Keine echten IPs/Hostnamen in versionierten Dateien.

## 1. Umfang

1. **Kommandos** auf `herdr/cmd/+` nach `cmd.schema.json`: alle Prüfungen in der Reihenfolge aus `approval-v1.md` §6 bzw. für alle Aktionen: kaputtes JSON → Schema → Topic passt zu `action` → retained? (verwerfen) → `ts` → `request_id` → aktionsspezifisch → Rate-Limit. Antwort immer auf `herdr/cmd_result/<request_id>` (bei unlesbarer `request_id` nur Audit). Jede Ablehnung ins Audit.
2. **`agent_stop`**: genau eine `esc`-Taste via `agent.send_keys` an die Pane der Agent-ID. Unbekannt → `unknown_target`.
3. **`job_run`** nach `jobs.yaml` (Kopfkommentar dort ist Teil des Auftrags): Workspace muss existieren; `requires` prüfen (Datei unter `workdir`, Zeile beginnt mit `marker`); `new_agent` → `pane.split` im Workspace (`--no-focus`, cwd = `workdir`) → `agent.start <agent_name> --kind claude -- --permission-mode auto` → nach `idle` `agent.prompt` mit dem Prompt **unverändert**. Läuft schon ein Agent mit dem Namen → `job_precondition`. `existing_agent` nur bei `idle`/`done`. `herdr/state/jobs` mit `available`/`reason`.
4. **`local_ai_mode`**: `bereit` → `strata launch --preset "IQ2_XS 64K" --yes --no-tui`, `aus` → `strata launch --stop --preset "IQ2_XS 64K"` (Argument-Arrays, vollen Pfad, Ausgabe nie loggen). Feld `mode` in `herdr/state/local_ai`. Status **`ruht`** nach mqtt-v1 §14.2.
5. **Freigaben** nach `approval-v1.md`: Named Pipe (ACL nur aktueller Benutzer), Freigabe-Objekte, Nonce, TTL 300 s, Grenzen §7, Hochrisiko-Liste §5 als Code **mit Tests je Zeile** (F-4: schreibende `mcp__HA__*` = hoch), `herdr/state/approvals`, Ereignisse `approval_requested`/`approval_resolved`, Antwort an den Hook.
6. **Hook-Programm `herdr-approve`** (eigenes Projekt in der Solution, kleine Konsolen-Exe): Verhalten exakt nach `approval-v1.md` §2–§5. Ausgabe nur die zwei JSON-Formen aus §4 oder nichts. Gesamtfrist 330 s. Eigene Hochrisiko-Prüfung (gleiche Bibliothek wie die Bridge).
   - **Live-Prüfung des Ausgabeformats** gegen Claude Code 2.1.292 in einer Herdr-Test-Session: ein Test-Claude in einem leeren Testordner mit **projektlokaler** `.claude/settings.json` (Hook nur dort registriert, Modus `default`), ein harmloser Befehl (z. B. `echo test`), Entscheidung `allow` und `deny` per eingebettetem bzw. Test-Broker oder Fake-Bridge. Belegen: allow lässt den Befehl laufen, deny verhindert ihn, keine Ausgabe lässt die Rückfrage stehen. Danach Testordner und Session löschen. Halte diesen Test kurz (wenige Züge), er kostet Kontingent.
   - Skript `bridge/scripts/register-approve-hook.ps1` (+ `-Unregister`): ergänzt `hooks.PermissionRequest` in `%USERPROFILE%\.claude\settings.json` um genau einen Eintrag (`matcher: "*"`, `timeout: 360`), lässt alles andere unverändert, legt vorher eine Sicherung an, zeigt den Diff. **Nicht ausführen.**
7. **Discovery** der neuen Entities nach §14.3 inkl. `command_template` (JSON mit `v`, `action`, `request_id`, `ts`, Parametern). `request_id` in Templates: `btn-` + Zeitstempel in Mikrosekunden o. Ä., Muster aus dem Schema einhalten. Neuveröffentlichung bei geänderten Optionen.
8. **Herdr-Allowlist** erweitern exakt nach §14.5, inkl. Argument-Prüfung (z. B. `send_keys` nur `esc`). Tests: alles andere wirft.
9. **Audit** nach `approval-v1.md` §8 (JSONL je Monat unter `%LOCALAPPDATA%\herdr-ha-bridge\audit\`).
10. **`clock_skew_s`** in `herdr/bridge/info` nach §14.2.
11. **Autostart**: `install-autostart.ps1` muss ein Update können (Aufgabe stoppen → neu veröffentlichen → starten), ohne die Konfiguration anzufassen. Nicht ausführen.

## 2. Testmatrix (Pflicht, ≥ 12 Fälle, je ein automatisierter Test)

gültige Freigabe (allow) · Ablehnen (deny) · abgelaufen · Replay (gleiche request_id) · falsche Nonce · bereits entschieden · unbekannte Aktion · kaputtes JSON · Topic ≠ action · `ts` zu alt / zu neu · retained Kommando · Rate-Limit · Hook ohne `HERDR_ENV` · Hook mit Bridge weg · Hook Hochrisiko (je Gruppe aus §5) · Hook Timeout · Stopp (eine `esc`) · Stopp unbekanntes Ziel · Job ok · Job `requires` fehlt · Job Workspace fehlt · Job Agent läuft schon · `local_ai_mode` an/aus (Fake-CLI) · `leitstand_ask` → `not_enabled` · zu lange Felder. „Falscher MQTT-Benutzer“ prüft der Koordinator am echten Broker.

## 3. Übergabe

`team/bridge-phase4-done.md`: Struktur, Testbefehle + Ergebnis, Live-Hook-Beleg, Abweichungen (vorher fragen), offene Punkte, Anleitung für den Koordinator (Update der laufenden Bridge, Hook-Registrierung). Committen auf `bridge-dev`, Zug beenden. Wird dein Kontext voll: Zwischenstand in die Übergabe, sagen.
