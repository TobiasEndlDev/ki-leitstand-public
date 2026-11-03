# Auftrag Reviewer: Kurzreview workflow-v1 1.2 (Ausnahmen, id-Muster)

Von: Koordinator · Stand: 04.11.2026 · Modell: Opus, frisch · Rolle P5 (`prompts-lokale-ki-v1.md`), du änderst nichts außer deiner Datei. **Kurzreview**, gezielt lesen.

## Gegenstand

main `b3d78cf..HEAD` (Merge `8229c47`, Bridge-Commits `aea6102`, `7138d23`). Grundlage: `contracts/workflow-v1.md` 1.2 (§4.2 `C_rot_cloud`/`C_ausnahme`, §9a, id-Muster), `contracts/cmd.schema.json` 1.4, `AI-ROUTING.md` §5. Übergabe: `team/bw-bridge-p2-done.md` (Nachträge 1.2, 1.2b). Kontext P2: `review/bw-p2.md`.

## Prüfe

1. Wirkt eine Ausnahme **nur** auf `C_rot_cloud` (fehler → hinweis)? Bleiben `C_secret`/`C_ip`/`C_host`/`C_mac` und der gesperrt-Pfad unverändert? Kann ein Briefing selbst eine Ausnahme „mitbringen“ (Kopf, Inhalt, Dateiname), ohne Eintrag in `ausnahmen.yaml`?
2. `ausnahmen.yaml`-Lesen: fail-closed (fehlt/ungültig/zu groß/Reparse/abgelaufen/anderes Projekt → keine Ausnahme, `C_ausnahme` fehler bei gesetztem Feld); Datum UTC, `bis` inklusive; Rules rein (kein I/O).
3. id-Muster `^[a-z][a-z0-9-]{0,25}$` überall für die id (Eingang, Kopf, `A_id`, Policy, Parser), repo/workspace unverändert; keine Stelle mit altem Muster übrig.
4. Tests einmal: `cd bridge; dotnet test HerdrBridge.slnx --blame-hang-timeout 60s`, nicht parallel, danach `testhost.exe` prüfen.

## Ergebnis

`review/bw-p2-ausnahme.md`: Befunde hoch/mittel/niedrig mit Beleg und Empfehlung, klare Empfehlung zur Freigabe des Rules-Diffs. Committen auf main, melden.
