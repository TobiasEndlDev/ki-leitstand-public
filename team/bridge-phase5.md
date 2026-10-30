# Auftrag Bridge-Entwickler – Phase 5 (Leitstand: Outbox, Berichte, Fragen, Auslöser)

Von: Koordinator · Stand: 30.10.2026 · Rolle: Prompt **P3** in `prompts-lokale-ki-v1.md` (zuerst lesen). Dein Kontext ist frisch. Stand der Bridge: `team/bridge-phase4c-done.md` (0.4.x, 754 Tests).

**Tobias' Kontingent ist knapp. Arbeite zielgerichtet:** Lies nur, was du für den Auftrag brauchst. Kurze Rückmeldungen, keine langen Zusammenfassungen. Halte die Tests fokussiert (je Regel ein Test, kein Ausbau bestehender Suiten).

## 0. Rahmen (wie Phase 4)

- Worktree `..\ki-leitstand-bridge-dev`, Branch `bridge-dev`. **Zuerst `git merge main`.** Committen ja, pushen nie, nicht nach main mergen.
- Dateigrenzen: `bridge/`, `tests/bridge/`, `team/bridge-phase5-done.md`, Fragen in `team/bridge-phase5-questions.md`.
- Verbindlich: `contracts/mqtt-v1.md` **v1.3 §15**, `contracts/approval-v1.md` **v1.2 §12**, `contracts/leitstand-outbox.schema.json` v1.0, `contracts/cmd.schema.json` (unverändert; `leitstand_ask` wird jetzt aktiv). Unklarheiten → Frage-Datei, Zug beenden.
- Die echte Bridge läuft als geplante Aufgabe. Nicht anfassen. Test mit `--dry-run`, eingebettetem Test-Broker, eigener Herdr-Test-Session. Den Wechsel macht der Koordinator.
- **Nie gegen echte Agenten testen**, auch nicht gegen die echte Leitstand-Sitzung (`leitstand/leitstand` in Session `default`). Kein Strata-Aufruf in Tests (Fake).
- Keine neuen Pakete ohne Frage. Keine Secrets, keine echten IPs in versionierten Dateien.

## 1. Umfang

1. **Konfiguration** `leitstand:` in `bridge.yaml` (+ `bridge.example.yaml`): `dir` (Pfad, Umgebungsvariablen erlaubt), `workspace_label: leitstand`, `pane_label: leitstand`, Zeiten aus §15.4 als Werte mit Vorgabe. Fehlt der Abschnitt: Leitstand-Funktionen aus, `status: aus`.
2. **`herdr/state/leitstand`** und Discovery der drei Entities nach §15.2 (Status-Logik, Bericht aus `reports/` mit „Kurzfassung“-Abschnitt, 600 Zeichen).
3. **Outbox** nach §15.3: Überwachung + 30-s-Abgleich, Schema- und Zusatzprüfung, Verschieben nach `.done/`/`.rejected/`, Grenzen (3 offen, `duplicate`, 4 KB).
4. **Vorschläge als Freigaben** nach approval-v1 §12 (gleicher Freigabe-Speicher, TTL 30 min, zusätzliche Felder im Ereignis; nicht in den Hook-Pfad mischen). Nach `allowed`: Ausführung nach §15.5 (`target_busy` usw.), `run_job` über den bestehenden Job-Pfad.
5. **Auslöser** nach §15.4: Bedingungen (Modus, Leitstand vorhanden und idle/done, Strata frei), Zusammenfassen, `pending`, angehängter Stand, 10-min-Zeitlimit für Fragen. `leitstand_ask` aktivieren.
6. **Antworten**: `answers/<request_id>.md` → `herdr/event/leitstand_answer` + Zustand (1000 Zeichen, Steuerzeichen entfernt).
7. **Herdr-Allowlist** exakt nach §15.5 (Tests: anderer Text, anderes Ziel, Leitstand als Vorschlagsziel → wirft bzw. abgelehnt).
8. **Audit** nach §15.6 (keine Frage-/Antworttexte im Audit).

## 2. Abschluss

Übergabe `team/bridge-phase5-done.md` (kurz: was, Tests, Abweichungen, offene Punkte), committen, Zug beenden.
