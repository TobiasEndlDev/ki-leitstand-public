# Bridge Phase 5 – erledigt (Leitstand)

Stand: 30.10.2026 · Branch `bridge-dev` · Bridge **0.5.0** · Tests **783 grün** (754 + 29 neu in `Phase5Tests.cs`, 3 Altests auf 15 Entities angepasst).

## Was
- `leitstand:` in `bridge.example.yaml` (dir, workspace_label, pane_label, Zeiten §15.4 / approval-v1 §12 mit Vorgabe). Fehlt der Abschnitt → `status: aus`, `leitstand_ask` → `not_enabled`.
- `herdr/state/leitstand` (Status-Logik §15.2, Bericht „Kurzfassung“ ≤ 600, `pending`, **`notes` nach §15.7**) + Discovery `sensor.leitstand_report`, `text.leitstand_question`, `button.leitstand_ask`.
- Outbox: FileSystemWatcher + Abgleich 30 s, Schema + Zusatzregeln (eigene Prüfung, kein neues Paket), `.done/` / `.rejected/`, `too_many`, `duplicate`, 4 KB.
- Vorschläge → Freigabe im gleichen Speicher (TTL 30 min, max 3, Zusatzfelder im Ereignis), nicht im Hook-Pfad. Nach `allowed`: `prompt_agent` (idle/done, sonst `target_busy`) bzw. `run_job` über `JobService.PrepareAsync`. Ergebnis als `cmd_result` der Entscheidung.
- Auslöser `ereignis`/`lage`/`frage` mit angehängtem Stand, Zusammenfassen, Zeitlimit 10 min; Antworten → `herdr/event/leitstand_answer` + Zustand (1000).
- Allowlist §15.5: Leitstand-Pane nur Vorlagen (Regex), Vorschlags-Prompt nur genau der freigegebene Text, einmal. Audit §15.6 ohne Frage-/Antworttexte.
- Code: `bridge/src/HerdrBridge/Leitstand/`, Ergänzungen in Approvals, HerdrClient/HerdrMethods, CommandProcessor, Discovery.

## Abweichungen / Auslegung (bitte bestätigen)
1. Zweite Frage, solange eine offen ist → `rejected` `rate_limited` („Frage offen“). `leitstand_ask` bei Modus ≠ bereit → `not_enabled`; ohne Leitstand-Agent → `target_not_running`.
2. `pending` enthält `frage` bis Antwort/Zeitlimit (nicht nur bis zum Senden).
3. `approval_resolved` trägt bei Vorschlägen zusätzlich `source`, `proposal_id` (additiv).
4. Strenger als bisher: Job-Prompts an die Leitstand-Pane sind jetzt verboten.
5. Ereignisse/Lage werden nur gesammelt, solange Modus bereit und Leitstand vorhanden (kein Rückstau).
6. Outbox-Dateien jünger als 1 s werden erst im nächsten Durchlauf gelesen (halb geschriebene Dateien).

## Offen
- Echte `%APPDATA%\herdr-ha-bridge\bridge.yaml` nicht angefasst: Koordinator muss `leitstand:` (mit `dir`) ergänzen, sonst bleibt alles `aus`.
- HA-Seite: Recorder-Ausschluss `sensor.leitstand_report`, nie an Assist exponieren.
- Kein Live-Test (nur Fake-Herdr, Dry-Run mit totem Socket-Pfad).
