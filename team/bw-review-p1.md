# Auftrag Reviewer: briefing-workflow Phase 1, Kurzreview Bridge-Teil

Von: Koordinator · Stand: 03.11.2026 · Modell: Opus, frisch · Rolle: Prompt **P5** in `prompts-lokale-ki-v1.md` (Haltung: unabhängig, du änderst nichts). **Kurzreview**, kein Vollreview: Kontingent ist knapp, lies gezielt.

## Gegenstand

Branch `bridge-dev` im Worktree `..\ki-leitstand-bridge-dev`, Diff `main...bridge-dev` (Commits ab `4452563`). Grundlage: `contracts/power-v1.md` v1.2 und `contracts/cmd.schema.json` v1.1 (in main), Übergabe `team/bw-bridge-p1-done.md` (im Worktree).

## Prüfe

1. **Neue Befugnis begrenzt?** Kann irgendein Weg über MQTT (`herdr/config/power`, `herdr/cmd/power_hold`) mehr bewirken als „Standby erlaubt/nicht“, Leerlaufdauer, Halt? Insbesondere: kein Standby bei Regel `fehlt`/`ungueltig`, bei fehlender Quelle, bei `power.enabled: false` oder `suspend: false`.
2. **`HerdrBridge.Rules`**: Validierung vollständig gegen §3/§7, rein (kein I/O), Negativtests decken jede Regel.
3. **Win32/Prozesse**: nur die genannten P/Invoke-Aufrufe; `powercfg` mit Argument-Array, Zeitlimit, keine Shell; nichts Sensibles im Log/Audit.
4. **Sperre**: §9 in der Bridge und `bridge/scripts/register-autologon-lock.ps1` (Schicht 1): sperrt bei Autologon-Kaltstart, nicht bei späterer manueller Anmeldung; Fehler führen zu Sperren statt Offenbleiben, wo möglich.
5. **Allowlist**: `power_hold` ist die einzige neue Aktion; bestehende Ablehnungsfälle (Replay, ts, Schema) gelten auch für sie.
6. **Tests**: `dotnet test` für Solution laufen lassen (nur lesen/ausführen, nichts ändern), Ergebnis notieren.

## Ergebnis

`review/bw-p1-bridge.md` im Repo `ki-leitstand` (main): Befunde mit Stufe hoch/mittel/niedrig, Beleg (Datei:Zeile), Empfehlung; Liste dessen, was du nicht prüfen konntest. Nur diese Datei schreiben, committen auf main, Zug beenden. Befunde „hoch“ blockieren den Merge.
