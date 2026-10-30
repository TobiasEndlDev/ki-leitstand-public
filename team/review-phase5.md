# Auftrag Reviewer – Phase 5 (kurz, gezielt)

Von: Koordinator · Stand: 30.10.2026 · Rolle: Prompt **P5** in `prompts-lokale-ki-v1.md`. Du hast an diesem System nicht mitgebaut.

**Tobias' Kontingent ist knapp. Umfang streng begrenzt:** nur die drei Prüfpunkte unten, höchstens etwa 30 Minuten, keine Durchsicht anderer Teile, keine Wiederholung früherer Reviews. Lies nur die genannten Dateien und was du für einen konkreten Befund brauchst.

## Prüfpunkte (Frage jeweils: Kann ein Inhalt, den der Leitstand liest oder schreibt, ohne Tobias' Tippen eine Handlung auslösen?)

1. **Outbox-Prüfung:** `bridge/src/HerdrBridge/Leitstand/` (Outbox-Teil) gegen `contracts/leitstand-outbox.schema.json` und `contracts/mqtt-v1.md` §15.3. Umgehungen von Schema/Zusatzregeln, Pfade (Symlinks, `..`, Dateiname ≠ id), Größe, doppelte Verarbeitung.
2. **Allowlist §15.5:** `LeitstandText.cs`, `HerdrMethods.cs`/`HerdrClient`. Kann über die Vorlagen-Regex (`[FRAGE …]`, Ereigniszeilen, angehängter Stand mit Agent-Labels aus Herdr) Text an den Leitstand gelangen, der nicht der Vorlage entspricht? Kann ein freigegebener Vorschlag an ein anderes Ziel oder mit anderem Text ausgeführt werden, oder zweimal?
3. **Ausführung nach Freigabe:** approval-v1 §12 – Bindung von approval_id/Nonce an genau diesen Vorschlag, TTL, Verhalten bei `target_busy`, `run_job` über den Job-Pfad.

Ergänzend nur lesen: `leitstand/.claude/settings.json` und `leitstand/start-leitstand.ps1`. Gibt es eine offensichtliche Lücke in den Rechten (Schreiben außerhalb von `outbox/`, `reports/`, `answers/`, Netzwerk)?

## Grenzen

Nichts ändern. Nie gegen echte Agenten oder die echte Bridge testen. Unit-Tests ausführen ist erlaubt (`dotnet test tests\bridge\...`). Keine Secrets lesen.

## Ergebnis

`review/phase5.md`: Befunde mit Stufe (hoch/mittel/niedrig), je Befund Datei:Zeile, Szenario, Vorschlag. Liste „nicht geprüft“. Kurz halten. Committen (nur diese Datei, `main`, nicht pushen), Zug beenden.
