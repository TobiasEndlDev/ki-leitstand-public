# Bridge Phase 6 – erledigt (Secret-Sperre, Maskierung)

Stand: 30.10.2026 · Branch `bridge-dev` · Tests **811 grün** (+24 in `Phase6Tests.cs`, +2 Zeilen JobCatalog).

## Was
- **Muster-Bibliothek** `bridge/src/HerdrBridge.Approval/SecretPatterns.cs` (von beiden Exes genutzt): Klassen private_key, anthropic_key, openai_key, github_token, aws_key, slack_token, jwt (auch HA-Token), key_value, env_line. Vorlage `bridge/secret-patterns.example.txt` (Test prüft Gleichheit mit dem Code). `%APPDATA%\herdr-ha-bridge\secret-patterns.txt` **ergänzt** die Standardmuster (siehe Nachtrag). Ungültige Zeilen werden übersprungen und geloggt. Platzhalter und Code-Werte (`os.environ[…]`, `config.x`, Variablennamen in Großbuchstaben, reine Zahlen) zählen nicht als Treffer. Den RiskClassifier habe ich nicht wiederverwendet: Er prüft nur Pfade, keine Werte, und ist unverändert.
- **`herdr-secret-guard`** (`bridge/src/HerdrSecretGuard`): stdin-Ereignis → bei Treffer `{"decision":"block","reason":…}`, Grund mit Klasse und 1-basierter Position, nie der Treffer. Fehler → leer, Exit 0, Log `logs\secret-guard.log` ohne Inhalt. Höchstens 1 MB. Gemessen 91 ms. `--settings-add/--settings-remove` für `UserPromptSubmit`.
- **`herdr-mask`** (`bridge/src/HerdrMask`): Zuordnung `mask-names.txt` zuerst, dann Secrets → `<TOKEN>` (bei key=value nur der Wert), `*.ts.net` → `<HOST>`, E-Mail → `<EMAIL>`, IPv4 → `<IP>`. Mit `--check` gibt es nur die Anzahl aus, Exit 1 bei Treffern.
- **`bridge/scripts/register-secret-guard.ps1`** (+ `-Unregister`, Sicherung, Diff, exakter Befehl, Abbruch bei fremden UserPromptSubmit-Hooks). **Nicht ausgeführt.** `install-autostart.ps1` (auch `-Update`) veröffentlicht beide Exes nach `%LOCALAPPDATA%\herdr-ha-bridge\hook\`.
- `SettingsEditor` aus HerdrApprove in die gemeinsame Bibliothek verschoben und um Ereignis, Timeout und Matcher als Parameter ergänzt. Die Vorgaben bleiben wie bisher (PermissionRequest), die alten Tests sind unverändert grün.
- **JobCatalog:** `route` ∈ {local, cloud}, `data_class` ∈ {grün, gelb, rot}, `cloud`+`rot` → Job ungültig (Log-Warnung).
- `tests/secret-guard-cases.md`: 5 Secret-Fälle, 10 normale, nur beschrieben. Ergebnis: **5/5 blockiert, 0/10 blockiert.**

## Live-Beleg
Claude Code 2.1.292, leerer Testordner im Scratchpad, Hook nur in dessen projektlokaler `.claude/settings.json`, `claude -p --setting-sources project` mit einem Fake-GitHub-Token. Ausgabe:
`UserPromptSubmit operation blocked by hook: Blockiert: möglicher GitHub-Token (Muster ghp_…/github_pat_…) an Zeichen 28. …`
Es gab keinen Modellaufruf (`num_turns 0`, Kosten 0). Das Format JSON `decision: block` auf stdout funktioniert also. Testordner und Exe sind gelöscht.

## Abweichungen / Hinweise
1. Live-Test mit `claude -p` statt einer interaktiven Sitzung in einer Herdr-Test-Session: Für den Hook spielt Herdr keine Rolle, und so lief kein Agent dauerhaft. Einen normalen Prompt habe ich live nicht geschickt, um Kontingent zu sparen. Der Durchlass ist am Exe direkt belegt (keine Ausgabe, Exit 0).
2. Claude Code zeigt nach der Sperre den **Originalprompt lokal** an („Original prompt: …“). Er wird nicht gesendet, steht aber im Terminal und ggf. im Herdr-Scrollback.
3. ~~Musterdatei ersetzt~~ → geändert, siehe Nachtrag.
4. Die Klasse „secrets.yaml-Inhalte“ ist nur über key_value/env_line abgedeckt (z. B. `mqtt_password: …`). Ein beliebiges `name: wert` ohne Schlüsselwort blockiert nicht, weil das zu viele Fehlalarme gäbe.

## Nachtrag (Koordinator zu Hinweis 3)
Die Musterdatei ist jetzt **additiv**. Die Standardmuster gelten immer, eigene Zeilen ergänzen sie, und eine unvollständige Datei kann den Schutz nicht abschalten. Eine Zeile `!klasse` schaltet gezielt eine Standardklasse ab. In der Vorlage stehen die Standardmuster nur noch als Kommentar. Tests `PatternFile_Additive_DisableClass_InvalidLineSkipped` und `ExampleFile_ListsDefaults_OnlyAsComments`, 811 grün.
