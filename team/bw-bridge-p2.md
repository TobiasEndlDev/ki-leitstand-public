# Auftrag Bridge-Entwickler: briefing-workflow Phase 2 (Eingang, Vorprüfung, Annahme-Sitzung)

Von: Koordinator · Stand: 03.11.2026 · Modell: Sonnet · Rolle: Prompt **P3** in `prompts-lokale-ki-v1.md` (Abschnitte Technik/Qualität gelten). Dein Kontext ist frisch.

**Kontingent ist knapp:** Lies nur, was du brauchst. Je Regel ein fokussierter Test, kein Ausbau bestehender Suiten. Kurze Übergabe.

## 0. Rahmen

- Worktree `..\ki-leitstand-bridge-dev`, Branch `bridge-dev`. **Zuerst `git merge main`.** Committen ja, pushen nie, nicht nach main mergen.
- Dateigrenzen: `bridge/**`, `tests/bridge/**`, `team/bw-bridge-p2-done.md`, Fragen in `team/bw-bridge-p2-questions.md` (dann Zug beenden).
- Verbindlich: `contracts/workflow-v1.md` v1.0 (ganz), `contracts/cmd.schema.json` v1.2, `contracts/approval-v1.md` (Nonce-Muster, §11.1), `contracts/mqtt-v1.md` (Verbindung/Discovery/Verfügbarkeit). Vertrag nie selbst ändern.
- Die echte Bridge läuft als geplante Aufgabe: nicht anfassen. Den echten `Downloads`-Ordner und `%USERPROFILE%\ki-workflow` nicht anfassen. Tests nur mit temporären Ordnern, Fake-Herdr, Fake-Uhr, eingebettetem Test-Broker. **Kein echtes `claude`, keine echte Herdr-Pane in Tests.**
- YamlDotNet darf ins Projekt `HerdrBridge.Rules` (schon in der Solution). Sonst keine neuen NuGet-Pakete ohne Frage.
- `HerdrBridge.Rules` bleibt ohne I/O (keine Datei-, Netz-, Uhr- oder Zufallszugriffe; Uhrzeit und Daten kommen als Parameter).

## 1. Umfang

1. **Herdr-Allowlist nach `HerdrBridge.Rules`** (Ä6, erster Umzug): `HerdrMethods.EnsureAllowed` samt `MutationPolicy`-Prüfung umziehen; `HerdrBridge` ruft nur noch auf. **Bestehende Testerwartungen bleiben unverändert** (Tests dürfen umziehen, Asserts nicht ändern). Dann die neuen Methoden aus workflow-v1 §5.5 dort ergänzen, mit Negativtests je Zeile (falsches Label/cwd/`..`/Link/fremde Pane/fremder Workspace/Zusatzschlüssel/falsche args/Modell `haiku`/Prompt nicht byte-gleich/`pane.close` fremde Pane).
2. **Vorprüfer** in `HerdrBridge.Rules` nach §4: reine Funktion, Codes und Stufen genau aus §4.2, Muster aus §4.3 als Konstanten, Secret-Muster über die bestehende Bibliothek (`HerdrBridge.Approval.SecretPatterns` o. ä.; wenn die Abhängigkeit Rules → Approval einen Zyklus ergibt: Muster als Parameter hineingeben). Negativtest je Code. Dazu ein Positivtest mit dem Briefing `briefing-workflow` als Fixture (Kopie aus `git show 9f9c152:workflow/eingang/briefing-workflow.md` unter `tests/bridge/…/Fixtures/`; erwartet **keine** `fehler`, kein `C_injection`).
3. **Prüfung `session-done.json`** (§6) in `HerdrBridge.Rules` inkl. Bereinigung und wirksamer Ampel, Negativtests je Feld.
4. **Eingang** (§3) im neuen Modul `HerdrBridge/Workflow/`: Beobachter (Ereignis + Abgleich 30 s), Stabilitätsprüfung, Verschieben/Kopieren, alle Ablehnungsgründe, „Projekt existiert schon“ (§3.6).
5. **Sitzungen** (§5): Warteschlange mit Grenzen, Start in fester Abfolge, Ende/Zeitlimit/verschwunden/Bridge-Neustart, Zustand in `%APPDATA%\herdr-ha-bridge\workflow\state.json` (Pfad über Konfiguration testbar). Feste Dateien (§2) beim Start laden.
6. **MQTT** (§7): `herdr/state/workflow`, `briefing_ready` (Nonce), `briefing_resolved`, `workflow_notice`, Discovery `sensor.workflow_briefings`, Kommandos `briefing_decision` und `session_close` über den bestehenden Kommandopfad (Allowlist um genau diese zwei, Rate-Limit wie `approval`), Ablehnungsgrund `not_allowed`, Audit §7.5.
7. **Register und Schwellen** lesen (§8, §9), Konfiguration `workflow:` in `bridge.example.yaml` (`enabled: false`).
8. **CLI** `HerdrBridge --vorpruefen <datei> [--register <projects.yaml>]`: gibt `vorpruefung.json` auf stdout aus, ohne MQTT, ohne Herdr (Workspace-Liste leer), ohne Schreibzugriff. Der Koordinator prüft damit die Testbriefings des Werkzeug-Entwicklers.
9. **Daten-Test** über `workflow/testbriefings/*.md` mit `workflow/testbriefings/erwartung.json` (Format unten). Fehlt der Ordner nach `git merge main`, Test mit sichtbarem Skip-Grund; der Koordinator lässt ihn bei der Integration laufen.

`erwartung.json`: `{"<dateiname>": {"ampel": "rot|gelb|gruen", "codes": ["C_injection", …]}}`. Bedeutung: genau diese Ampel; jeder genannte Code kommt mit Stufe ≠ `ok` vor (weitere dürfen vorkommen).

## 2. Tests, die ich bei der Abnahme sehen will

- Zeitlimit: nach 45 min (Fake-Uhr) genau ein `esc`, Ereignis `zeitlimit`; nach 120 min `pane.close` der eigenen Pane, `annehmen_erlaubt: false`.
- Nur eine Sitzung je id, global höchstens 2, Entprellung 2 min, Ersetzen eines wartenden Briefings.
- `briefing_decision`: falsche Nonce, abgelaufen, doppelt, `annehmen` bei Rot/ungültigem `session-done.json` → abgelehnt; gültig → Status, `briefing_resolved`, sonst keine Wirkung.
- Eine Sitzung, die `vorpruefung.json` oder `entscheidung.json` in ihrem Ordner überschreibt, ändert den Bridge-Zustand nicht.
- `workflow.enabled: false` → kein Beobachter, keine Herdr-Aufrufe, Kommandos `not_enabled`.

## 3. Abnahme (Koordinator prüft)

- Alle Bridge- und Rules-Tests grün (bisher Bridge 857, Rules 42), neue Tests grün. Der bekannte Fehler `JobCatalogTests.RepoCatalog_ParsesThreeVoiceJobs` ist inzwischen behoben; falls nicht, melden.
- Keine Änderung außerhalb der Dateigrenzen, keine geänderte bestehende Testerwartung.
- `HerdrBridge.Rules` ohne I/O.

## 4. Abschluss

Übergabe `team/bw-bridge-p2-done.md` (was, Tests mit Zahlen, Abweichungen, offene Punkte), committen auf `bridge-dev`, Zug beenden. Danach kommt ein Opus-Review; `Rules/`-Diff braucht Tobias' Freigabe.
