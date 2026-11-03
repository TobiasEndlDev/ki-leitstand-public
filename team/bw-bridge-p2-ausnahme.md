# Auftrag Bridge-Entwickler: Datenklassen-Ausnahmen (workflow-v1 1.2)

Von: Koordinator · Stand: 04.11.2026 · Modell: Sonnet, frisch · Worktree `..\ki-leitstand-bridge-dev`, Branch `bridge-dev` (zuerst `git merge main`).

## Hintergrund

P2 (Briefing-Eingang, Vorprüfung, Annahme-Sitzung) ist fertig und gepusht. Übergabe mit allen Runden: `team/bw-bridge-p2-done.md`, Review `review/bw-p2.md`. Tobias hat in `AI-ROUTING.md` §5 eine befristete Ausnahme A-1 erlaubt (Haushaltsbuch-Projekt darf echte Finanzdaten an Claude geben). Die Vorprüfung soll das erkennen, statt pauschal `C_rot_cloud` als Fehler zu melden.

## Umsetzen (Vertrag `contracts/workflow-v1.md` 1.2, §4.2 und §9a)

1. Parser für `config\ausnahmen.yaml` **rein in `HerdrBridge.Rules`** (Grenzen §9a). Das Lesen der Datei (≤ 8 KB, kein Reparse-Point) macht die Bridge, Übergabe an die Vorprüfung als Delegate/Wert wie bei den Secret-Mustern. Gelesen wird **bei jeder Vorprüfung**.
2. Optionales Kopf-Feld `data.ausnahme` (nicht in `A_pflichtfeld`).
3. Neuer Prüfpunkt `C_ausnahme` (hinweis bei gültiger Ausnahme, fehler wenn gesetzt, aber nicht gültig). `C_rot_cloud` wird nur bei gültiger Ausnahme zum Hinweis. **Keine** andere Wirkung, der gesperrt-Pfad (`C_secret`, `C_ip`, `C_host`, `C_mac`) bleibt unverändert.
4. CLI `herdr-ha-bridge --vorpruefen <datei> [--register <yaml>] [--ausnahmen <yaml>]`.
5. Tests: gültig; abgelaufen; anderes Projekt; falsche `klasse`/`route`; Datei fehlt, ungültig, zu groß, Reparse-Point; `data.ausnahme` ohne Eintrag; Ausnahme + `C_secret` → weiter gesperrt.

## Nur melden, nicht umsetzen

herdr erlaubt Agentennamen nur mit 1–32 Zeichen und einem Kleinbuchstaben am Anfang (`invalid_agent_name`). Der Name ist `<id>-koord`, das id-Muster erlaubt aber bis 40 Zeichen und eine Ziffer am Anfang. Bewerte, ob `^[a-z][a-z0-9-]{0,25}$` überall (Eingang, `A_id`, Parser, Policy, cmd.schema) die richtige Korrektur ist. Den Vertrag zieht der Koordinator nach.

## Regeln

- Tests nur mit `dotnet test … --blame-hang-timeout 60s`, nie parallel oder im Hintergrund, danach auf `testhost.exe` prüfen (ein hängender Testhost hat am 03.11. den PC per Speichermangel abgeschossen).
- Die installierte Bridge nicht anfassen und keine Bridge-exe ohne `--vorpruefen` starten (sonst läuft eine zweite Instanz).
- Rules-Änderungen brauchen Tobias' Freigabe, sie laufen über den Koordinator.
- Commit auf `bridge-dev`, Übergabe als Abschnitt „Nachtrag 1.2“ in `team/bw-bridge-p2-done.md`, dann melden.
