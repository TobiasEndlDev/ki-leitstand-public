# Auftrag Bridge-Entwickler – Phase 4c (Härtung Runde 2)

Von: Koordinator · Stand: 29.10.2026 · Grundlage: `review/phase4b.md` §2.2–§2.5 (lesen), Rahmen wie `team/bridge-phase4.md` §0 (`git merge main` zuerst, nur Fakes/Unit-Tests, laufende Bridge nicht anfassen).

Setze die Empfehlungen des Reviewers um, gemeinsam für Hook und Bridge (`RiskClassifier`/`ShellLexer`):

1. **M-4:** (1) jedes Zeichen außerhalb von druckbarem ASCII außerhalb von Anführungszeichen → unklar (NBSP, VT/FF, Gedankenstriche, typografische Anführungszeichen); (2) Befehlswort mit `$`, `\`, `*`, `?`, `[` an beliebiger Stelle → unklar; (3) Präfixe `env`, `exec`, `sudo`, `nice`, `timeout`, `nohup`, `stdbuf`, `setsid`, `xargs`: jedes Optionsargument → unklar, Liste ergänzen; (4) Wrapper (`cmd /c`, `pwsh -c`, `powershell -c`, `bash -c`) mit Optionen weiterprüfen statt sie zu verwerfen; (5) Inline-Interpreter per Präfix und Kurzoptionsbündel (`-c…`, `-e…`, `--eval…`, `-p…`); (6) curl-Kurzoptionsbündel mit `o`/`O`, `GIT_*`-Umgebungsvariablen vor `git`, `find … -delete|-exec|-execdir`, `npx rimraf` → hoch.
2. **M-1b:** ganzer Ordner `~\.claude\` als Secret-Ort (Ausnahme nur `projects\*\memory\`), `.credentials*`, `.claude.json*`; Wildcards in Pfaden unter `~\.claude`, `~\.ssh`, `%APPDATA%\Strata` → hoch; `Grep`/`Glob`/`grep -r` mit Suchwurzel, die Vorfahre eines Secret-Orts ist → hoch.
3. **M-1h:** in Shell-Segmenten jedes Wort zusätzlich gegen `IsSecurityFile`; `mklink`, `New-Item -ItemType Junction|SymbolicLink|HardLink`, `subst` → hoch.
4. **N-7:** MCP-Lese-Präfixe nur mit Trenner (`get_`, `list_`, `search_`, `read_`, `query_` bzw. Wortgrenze); `query` allein → hoch.
5. **N-8:** `git config` (schreibend), `git send-pack`, `git commit -n/--no-verify`, `gh` außer lesenden Unterbefehlen → hoch.
6. **N-6:** `Write`/`Edit` auf `*.ps1`, `*.psm1`, `*.sh`, `*.cmd`, `*.bat`, `.git\config`, `.git\hooks\*` → hoch.

Je Fall aus `review/phase4b.md` §2.2–§2.5 ein Test, der jetzt „hoch“ ergibt; Gegenproben wie bisher normal (`npm test`, `dotnet build`, `git status`, `git commit -m …`, `ha_get_state`, `Read` im Repo). Dann `dotnet test` grün, committen auf `bridge-dev`, `team/bridge-phase4c-done.md`, Zug beenden.
