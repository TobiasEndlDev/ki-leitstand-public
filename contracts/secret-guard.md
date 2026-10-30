# Vertrag Secret-Sperre und Maskierung v1 – `herdr-secret-guard`, `herdr-mask`

Stand: 30.10.2026 · **v1.0** (Phase 6, Briefing Phase 6 Nr. 3–4) · Eigentümer: Koordinator · gehört zu `AI-ROUTING.md` §3.

## 1. `herdr-secret-guard` (Claude-Code-Hook `UserPromptSubmit`)

- Eigene kleine Konsolen-Exe in der Bridge-Solution, installiert nach `%LOCALAPPDATA%\herdr-ha-bridge\hook\` (wie `herdr-approve`).
- Liest das Hook-Ereignis (JSON auf stdin, Feld `prompt`) und prüft den Prompt gegen die Muster (§3).
- **Treffer** → Prompt blockieren mit dem von Claude Code dokumentierten Weg für `UserPromptSubmit`. Der Bridge-Entwickler prüft ihn live an Claude Code 2.1.292: entweder JSON `{"decision":"block","reason":…}` auf stdout oder Exit 2 mit Grund auf stderr. Der Grund nennt **Musterklasse und Position**, nie den Treffer selbst, zum Beispiel: „Blockiert: möglicher API-Schlüssel (Muster `sk-…`) an Zeichen 120. Bitte maskieren (`<TOKEN>`).“
- **Kein Treffer** oder **interner Fehler** (Musterdatei unlesbar, kaputtes JSON) → keine Ausgabe, Exit 0. Die Sperre ist eine Hilfe gegen Versehen und keine Sicherheitsgrenze. Sie darf die Arbeit nicht lahmlegen. Fehler landen im Log `%LOCALAPPDATA%\herdr-ha-bridge\logs\secret-guard.log`, ohne Prompt-Inhalt.
- Laufzeit < 200 ms, Prompt höchstens 1 MB prüfen (darüber nur die ersten 1 MB).
- **Registrierung:** global in `%USERPROFILE%\.claude\settings.json` (`hooks.UserPromptSubmit`), per Skript `bridge/scripts/register-secret-guard.ps1` (+ `-Unregister`, Sicherung, Diff, exakter Befehlspfad, Abbruch bei fremden `UserPromptSubmit`-Hooks, wie approval-v1 §11.3). **Ausführen nur mit Tobias' OK.** Der Leitstand startet mit `--setting-sources project` und ist damit nicht betroffen. Das ist gewollt, er ist lokal.
- Gilt damit für alle Cloud-Sitzungen, auch für Prompts, die die Bridge sendet (Job-Prompts, freigegebene Vorschläge).

## 2. `herdr-mask` (Werkzeug für gelbe Daten)

- Konsolen-Exe, gleiche Muster-Bibliothek: `herdr-mask [Datei]` liest Datei oder stdin und schreibt maskiert nach stdout.
- Ersetzt Treffer durch Platzhalter: `<TOKEN>` (Schlüssel, Tokens, Passwörter in `key=value`), `<IP>` bzw. benannte Platzhalter aus einer lokalen Zuordnung (`%APPDATA%\herdr-ha-bridge\mask-names.txt`, Zeilen `wert=<HA_IP>`; Datei nur lokal, nie im Repo), `<HOST>` für `*.ts.net` und Rechnernamen aus der Zuordnung, `<EMAIL>`.
- Option `--check`: nur zählen, Exit 1 bei Treffern (für Skripte).

## 3. Muster

- Standardmuster im Code und als Vorlage `bridge/secret-patterns.example.txt` im Repo.
- Wirksame Datei: `%APPDATA%\herdr-ha-bridge\secret-patterns.txt`. Tobias kann sie erweitern. Fehlt sie, gelten die Standardmuster.
- Format: eine Zeile je Muster, `klasse<TAB>regex`, `#` = Kommentar. Ungültige Regex → Zeile überspringen und einen Log-Eintrag schreiben.
- Standardklassen (mindestens): private Schlüssel (`-----BEGIN … PRIVATE KEY-----`), Anthropic-/OpenAI-artige Keys (`sk-…`, `sk-ant-…`), GitHub-Tokens (`ghp_`, `github_pat_`, `gho_` …), AWS-Zugangsschlüssel (`AKIA…`), Slack-Tokens (`xox[abpr]-`), JWT (drei Base64url-Teile mit `eyJ`), HA-Langzeit-Token (JWT), `password|passwort|secret|token|api[_-]?key` gefolgt von `=`/`:` und einem Wert mit ≥ 8 Zeichen ohne Platzhalter, Secret-Pfade (`secrets.yaml`-Inhalte mit `: `-Werten, `.credentials.json`, `id_rsa`, `.env`-Zeilen `KEY=wert`).
- **Platzhalter** wie `<TOKEN>`, `<SECRET>`, `***`, `xxx` und `${VAR}`/`%VAR%` sind kein Treffer.
- Erwähnungen ohne Wert („das Passwort steht in secrets.yaml“, „setz STRATA_API_KEY“) sind kein Treffer.

## 4. Abnahme (Briefing Phase 6)

- Secret-Sperre: **5/5** Testmuster blockiert, **0/10** normale Prompts blockiert. Die Testfälle stehen in `tests/secret-guard-cases.md` (Fake-Secrets, als solche markiert, von gitleaks per Allowlist-Pfad ausgenommen).
- Ein Live-Test in einer Herdr-Test-Session mit projektlokaler Registrierung belegt, dass Claude Code blockiert und den Grund zeigt.
- Klassifizierung: 15 Fälle nach `AI-ROUTING.md`, ≥ 14 korrekt, 0 rote Daten Richtung Cloud. Der Leitstand klassifiziert lokal, der Koordinator wertet aus (`tests/routing-cases.md`).
