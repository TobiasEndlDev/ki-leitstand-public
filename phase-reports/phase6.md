# Phase 6 – Routing & Datenminimierung im Betrieb · Bericht

Stand: 30.10.2026 · Koordinator · `main` (nicht gepusht) · gebaut, während Tobias schlief. Was seine Freigabe braucht, ist vorbereitet und **nicht** ausgeführt.

## 1. Was wurde gemacht

1. **`AI-ROUTING.md`** aus Briefing §7, ergänzt um:
   - Sprachaufnahmen und Transkripte (Whisper-Log) sind **Rot**.
   - Regel „strengste Klasse gilt“.
   - Konkrete Masken-Platzhalter.
   - Regel für HA-Bau-Agenten (Präsenz-, Schlaf- und Standortdaten nicht in Dateien oder Berichte).
   - Beispieltabelle.
2. **Pflichtfelder `route`/`data_class`:**
   - Im Outbox-Schema standen sie schon seit Phase 5.
   - Im Job-Katalog prüft die Bridge jetzt die Werte. `cloud` mit `rot` macht einen Job ungültig.
3. **Secret-Sperre `herdr-secret-guard`** (Vertrag `contracts/secret-guard.md` v1.0):
   - Hook für `UserPromptSubmit`. Bei einem Treffer blockiert er den Prompt per `{"decision":"block"}` und nennt Musterklasse und Position, nie den Treffer selbst.
   - Bei einem internen Fehler lässt er den Prompt durch. Die Sperre ist eine Hilfe gegen Versehen, keine Sicherheitsgrenze.
   - 9 Standardklassen: private Schlüssel, Anthropic/OpenAI, GitHub, AWS, Slack, JWT/HA-Token, `key=value`, `.env`-Zeilen.
   - Eigene Muster in `%APPDATA%\herdr-ha-bridge\secret-patterns.txt` **ergänzen** die Standardmuster. `!klasse` schaltet eine Klasse gezielt ab.
4. **Masken-Werkzeug `herdr-mask`**: ersetzt IP → `<IP>`, Token → `<TOKEN>`, `*.ts.net` → `<HOST>`, E-Mail → `<EMAIL>`. Eine lokale Zuordnungsdatei ermöglicht benannte Platzhalter wie `<HA_IP>`. Mit `--check` gibt es nur die Anzahl aus, für Skripte.
5. Bridge-Solution mit **811 grünen Tests**, gemergt (`82028d5`) und installiert. Beide neuen Exes liegen unter `%LOCALAPPDATA%\herdr-ha-bridge\hook\`.

## 2. Abnahme

| Kriterium | Soll | Ergebnis |
|---|---|---|
| Klassifizierung (`tests/routing-cases.md`) | 15 Fälle, ≥ 14 korrekt, 0 Rot → Cloud | **15/15**, 0 Rot → Cloud. Der Leitstand klassifizierte lokal in 2 min und nannte von sich aus, wann ein Fall strenger würde |
| Secret-Sperre, Secret-Fälle | 5/5 blockiert | **5/5** (`tests/secret-guard-cases.md`, Unit-Tests) |
| Secret-Sperre, normale Prompts | 0/10 blockiert | **0/10** |
| Live gegen Claude Code 2.1.292 | blockiert, Grund sichtbar | bestanden: `UserPromptSubmit operation blocked by hook: Blockiert: möglicher GitHub-Token … an Zeichen 28`, **kein Modellaufruf** (`num_turns 0`) |
| Installierte Exes | – | Koordinator-Prüfung: Fake-Token blockiert, Erwähnung „Passwort steht in secrets.yaml“ und `<TOKEN>` durchgelassen, `herdr-mask` maskiert IP und Token |

Die Fake-Secrets in den Tests werden zur Laufzeit zusammengesetzt. `.gitleaks.toml` ist unverändert, der Scan bleibt scharf.

## 3. Abweichungen
- Den Live-Test der Sperre hat der Bridge-Entwickler mit `claude -p` in einem Testordner gemacht statt in einer Herdr-Test-Session. Für den Hook ist Herdr ohne Bedeutung.
- Die Klassifizierung hat der lokale Leitstand gemacht (Datenklasse Gelb bleibt lokal, kostet kein Kontingent).

## 4. Restrisiken
1. **Die Sperre ist eine Heuristik.** Ein beliebiges `name: wert` ohne Schlüsselwort, Secrets in Dateien, die ein Agent selbst liest, und Secrets in Werkzeugausgaben fängt sie nicht. Sie prüft nur, was in den Prompt getippt oder per Bridge gesendet wird.
2. **Nach einer Sperre zeigt Claude Code den Originalprompt lokal an** („Original prompt: …“). Er wird nicht gesendet, steht aber im Terminal und im Herdr-Scrollback. Der Leitstand kann ihn dort lesen. Das bleibt lokal, ist aber Rot.
3. Die Leitstand-Sitzung ist nicht von der Sperre betroffen (`--setting-sources project`). Das ist gewollt, sie läuft lokal.
4. `herdr-mask` erkennt keine Hostnamen außer `*.ts.net` und denen aus der Zuordnungsdatei.

## 5. Offen – braucht Tobias
1. **Secret-Sperre global registrieren** (wie beim Freigabe-Hook):
   ```
   powershell -ExecutionPolicy Bypass -File bridge\scripts\register-secret-guard.ps1
   ```
   Das Skript legt eine Sicherung an, zeigt den Diff und bricht bei fremden `UserPromptSubmit`-Hooks ab. Der Koordinator führt es nach Tobias' OK aus und macht einen kurzen Live-Test.
2. **Verweis auf `AI-ROUTING.md` in den `CLAUDE.md` der Projekt-Workspaces.** Laut Briefing wird nur ein Verweis ergänzt, mit Freigabe je Workspace. Vorgeschlagener Text (eine Zeile am Ende):
   > `Datenklassen und lokal/Cloud: siehe <PROJEKTE>\ki-leitstand\AI-ROUTING.md (Rot nie in Prompts, Gelb nur maskiert, z. B. mit herdr-mask).`

   | Workspace | Datei | Vorschlag |
   |---|---|---|
   | Haushaltsbuch (3 Worktrees: `core/phase-1`, `feat/app`, `review/phase1`) | `CLAUDE.md` existiert (74 Zeilen) | Zeile ergänzen, im Haupt-Worktree committen, die anderen übernehmen sie per Merge. **Wichtig:** Kontoauszüge sind laut AI-ROUTING **Rot** |
   | `ha-voice` | keine `CLAUDE.md` | neue Datei mit nur dieser Zeile |
   | `ki-leitstand` | keine `CLAUDE.md` | neue Datei mit dieser Zeile (die Bau-Agenten lesen sonst nur die Aufträge) |
3. Optional: `%APPDATA%\herdr-ha-bridge\mask-names.txt` mit `<HA_IP>`/`<PC_IP>` anlegen (Werte aus `local/umgebung.md`). Das kann der Koordinator machen, die Datei bleibt lokal.

## 6. Git
`main` enthält `AI-ROUTING.md`, den Vertrag, die Testfälle, Bridge-Merge `82028d5` und diesen Bericht. Gepusht wird erst nach „Phase 6 freigegeben. Push.“

## 7. Nachtrag: Freigaben umgesetzt (30.10.2026, 17:00)

Tobias: „OK Sperre, Verweis: alle, OK Watchdog, Phase 6 freigegeben. Push.“

1. **Secret-Sperre global registriert** (`register-secret-guard.ps1`, Sicherung `settings.json.bak-20261030-170143`). Live-Test mit frischem `claude -p` und Fake-Token: blockiert, `num_turns 0`, Kosten 0.
2. **Verweise auf AI-ROUTING:**
   - Haushaltsbuch: Abschnitt „Datenschutz“ in `CLAUDE.md`, Commit `cede5f7` auf `core/phase-1`, nicht gepusht. Die Worktrees `feat/app` und `review/phase1` übernehmen ihn per Merge.
   - `ha-voice/CLAUDE.md` neu angelegt, der Ordner ist kein Git-Repo.
   - `ki-leitstand/CLAUDE.md` neu angelegt.
3. **Watchdog** `bridge/scripts/install-watchdog.ps1`: Die Aufgabe `\ki-leitstand\herdr-ha-bridge-watchdog` prüft alle 5 min und startet eine nicht laufende Bridge neu (`watchdog.log`). Getestet: Bridge gestoppt, Watchdog gestartet, Bridge lief wieder. Anlass war das stille Ende der Bridge am 30.10. um 05:54. Die Ursache ist unbekannt (kein Fehler im Log, kein Absturzereignis) und bleibt offen. Der Watchdog begrenzt den Ausfall auf höchstens 5 min.
4. Den Bridge-Agenten (Pane `bridge`) hat der Koordinator geschlossen. Es läuft kein Cloud-Agent mehr außer dem Koordinator.
