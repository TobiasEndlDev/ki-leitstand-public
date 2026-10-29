# Übergabe Bridge-Entwickler – Phase 4c (Härtung Runde 2)

Von: Bridge-Entwickler (P3) · Stand: 29.10.2026 · Branch `bridge-dev` (nicht gepusht, nicht gemergt) · Grundlage: `review/phase4b.md` §2.2–§2.5, `team/bridge-phase4c.md`, approval-v1 §11.4. Vorher `git merge main`.

Kurz: Alle sechs Punkte umgesetzt, gemeinsam für Hook und Bridge (`HerdrBridge.Approval`: `RiskClassifier`, `ShellLexer` unverändert). `dotnet build` 0 Warnungen/0 Fehler, `dotnet test` **754/754** grün (3 Läufe stabil). Nur Unit-Tests, nichts ausgeführt, laufende Bridge und Settings nicht angefasst. Neue Tests: `tests/bridge/HerdrBridge.Tests/ReviewPhase4bRiskTests.cs` (151 Fälle).

---

## Je Punkt

### 1. M-4 – Umgehungen in Shell-Befehlen

| Teil | Umsetzung | Tests (`ReviewPhase4bRiskTests`) |
|---|---|---|
| (1) Nicht-ASCII außerhalb von Anführungszeichen | `HasNonAsciiOutsideQuotes`: jedes Zeichen außerhalb 0x20–0x7E (außer Tab/Zeilenumbruch) außerhalb von `'…'`/`"…"` → unklar. Fängt NBSP, VT/FF, `–—`, `‘’“”`. In Anführungszeichen bleibt Text erlaubt (Commit-Nachrichten mit Umlauten) | `M4_AllReviewCases_AreHigh` (NBSP, VT, Gedankenstrich bei `-OutFile`/`-Verb`, typografische Anführungszeichen), `M4_NonAscii_OutsideQuotes_IsUnclear_InsideQuotes_Normal` |
| (2) Befehlswort mit `$ \ * ? [` irgendwo | Rohwort des Befehls (mit Anführungszeichen) geprüft. Folge: auch `C:\…\netsh.exe` und `& .\build.ps1` sind jetzt hoch | `r${u}m`, `"$(echo rm)"`, `"${x:-rm}"`, `r\m`, `/usr/bin/r?.exe`, `& "Remove-Item$null"`, `& "Remove$()-Item"`; `M4_PathInCommandWord_IsHigh` |
| (3) Präfixe | Liste: `sudo env command builtin exec nohup time call start xargs nice timeout stdbuf setsid ionice chrt doas`. Jede Option direkt nach einem Präfix → unklar; `timeout <dauer>` wird übersprungen; Zuweisungen `X=1` werden übersprungen | `env -u`, `exec -a`, `timeout 99`, `nice`, `nice -n`, `stdbuf -oL`, `setsid`, `sudo -u`, `xargs -0`; Gegenproben `timeout 30 npm test`, `nice npm test`, `env FOO=1 npm test` |
| (4) Wrapper mit Optionen | `ClassifyWrapper` neu: `cmd` → alles nach `/c`/`/k`/`/r`; `powershell/pwsh` → nach `-c/-Command` (mehr als ein Wort → unklar, ein Wort → als Befehl geprüft), Optionen mit Wert werden übersprungen, positionale Wörter = Befehl, `-EncodedCommand` wie bisher; `bash/sh/zsh` → nach einem Bündel mit `c` (`-c`, `-lc`); `wsl` → nach `-e/--exec/--` bzw. ab dem ersten Wort. Der Rest wird **mit** seinen Optionen geprüft | `cmd /c python -c …`, `pwsh -c python -c …`, `cmd /c curl -o …`, `cmd /c git -c …`, `bash -lc "curl -o …"`; Gegenproben `cmd /c dir`, `bash -c ls`, `powershell -NoProfile -Command Get-Date` |
| (5) Inline-Interpreter | `IsInlineCodeOption`: `-c/-e/-p/-r` auch angehängt (`-c'…'`, `-pe`), Kurzbündel mit `c/e/p/r` (`-Ic`), `--eval…/--print…/--command…/--exec…` per Präfix | `python3 -c'…'`, `node --eval=…`, `node -pe …`, `python -Ic …`; Gegenproben `python -m pytest`, `node scripts/build.js` |
| (6) curl, `GIT_*`, `find`, rimraf | curl: jedes Kurzbündel mit `o`/`O`, `--out…`/`--remote-name…` per Präfix; Zuweisung `GIT_*` vor `git` (auch nach `env`) → unklar; `find … -delete/-exec/-execdir/-ok/-okdir` → hoch; `rimraf`, `npx/bunx/pnpx rimraf`, `pnpm/yarn dlx rimraf` → hoch | `curl -sLo`, `curl -fsSLo`, `curl -sO`; `GIT_CONFIG_COUNT=…`, `env GIT_CONFIG_PARAMETERS=…`; `find … -delete/-exec/-execdir`; `npx rimraf`, `rimraf`; Gegenprobe `find . -name "*.cs"` |

### 2. M-1b – Secret-Pfade

- Ganzer Ordner `%USERPROFILE%\.claude\` ist Secret-Ort; Ausnahme nur `projects\<name>\memory\…`. Dazu Basisnamen `.credentials*` und `.claude.json*` (z. B. `.claude.json.backup`).
- Wildcards: in einem Pfad unter `~\.claude`, `~\.ssh`, `%APPDATA%\Strata`, `%LOCALAPPDATA%\Strata\launch` → hoch; außerdem ein Dateinamen-Muster mit festem Anfang, das einen Secret-Namen treffen kann (`.en?`, `.claude.jso?`). Reine Sternmuster (`*.log`, `*`) lösen das nicht aus.
- Suchwurzel: `Grep`/`Glob` (Pfad, sonst absolutes Glob-Muster, sonst `cwd`) und rekursive Shell-Suchen (`grep -r`, `rg`, `ag`, `find`, `findstr /s`, `Get-ChildItem -Recurse`, `dir /s`, `ls -R`, `cp -r`, `tree`, `robocopy`, `tar` …) → hoch, wenn die Wurzel ein Secret-Ort oder dessen Vorfahre ist (Benutzerordner, `C:\`).
- Relative Pfade werden gegen `cwd` aufgelöst; Bash-Variablen (`$APPDATA`, `${LOCALAPPDATA}`) werden wie `%…%`/`$env:` aufgelöst.
- **Tests:** `M1b_Read_SecretLocations_AreHigh` (inkl. `.claude\.credentials.json`), `M1b_Read_ClaudeMemory_IsNormal`, `M1b_Shell_WildcardsAndSearchRoots_AreHigh` (alle vier Wildcard-Fälle aus dem Review, `grep -r … .claude`, Suchwurzel Benutzerordner/`~`), `M1b_GrepGlob_RootIsAncestorOfSecret_IsHigh`, `M1b_Glob_AbsolutePatternOverHome_IsHigh`; Gegenproben `Grep` im Repo bzw. ohne Pfad, `grep -r TODO src`, `rg TODO`.

### 3. M-1h – Sicherheitsdateien per Shell, Links

- In jedem Shell-Segment wird jedes Wort (und jeder Teil von `--opt=wert`) zusätzlich gegen `IsSecurityFile` geprüft (auch lesende Befehle → im Zweifel hoch). `$PROFILE` zählt als PowerShell-Profil. `IsSecurityFile` kennt jetzt auch `.git\config` und `.git\hooks\*`.
- `mklink`, `subst`, `fsutil`, `New-Item`/`ni -ItemType Junction|SymbolicLink|HardLink`, `ln -s` → hoch.
- **Tests:** `M1h_ShellWritesToSecurityFilesAndLinks_AreHigh` – alle sieben Kopier-/Schreibfälle aus dem Review, `mklink` (auch in `cmd /c`), die drei `New-Item`-Arten, `subst`, `ln -s`, `echo x > .git/config`.

### 4. N-7 – MCP-Lese-Präfixe

- Normal nur `get/list/search/read/query` gefolgt von `_`, `-` oder einer camelCase-Grenze, bzw. `get`/`list`/`search`/`read` als ganzer Name. `query` allein → hoch.
- **Zusätzlich (Abweichung, bitte bestätigen):** Enthält der Name einen schreibenden Wortteil (`create, publish, send, delete, update, write, set, remove, post, upload, share, trash, move, rename, execute, run, insert, drop, put, patch, save, edit, modify, add, submit, invite` …), ist er hoch. Sonst bliebe das Review-Beispiel `get_or_create_and_publish` normal.
- **Tests:** `N7_McpPrefixWithoutSeparator_IsHigh` (`query`, `readwrite_file`, `get_or_create_and_publish`, `listen_and_send`, `getOrCreateItem`, `Claude_Docs__query`), `N7_McpReadingWithSeparator_Normal`.

### 5. N-8 – Git/GitHub ohne push

- `git config` schreibend → hoch (Wert gesetzt, `--add/--unset*/--replace-all/--rename-section/--remove-section/--edit/-e`, neue Syntax `set/unset/…`). Lesend normal: genau ein Schlüssel, `--get*`, `--list`/`-l`, `get`/`list`.
- `git send-pack` → hoch; `--no-verify` (per Präfix) bei **jedem** Git-Unterbefehl → hoch; `git commit -n` auch im Kurzbündel (`-anm`) → hoch.
- `gh`: normal nur `status`/`help`/`--version` und `<bereich> list|view|status|diff|checks`; `gh api` immer hoch.
- **Tests:** `N8_GitConfigAndGh_AreHigh` (alle Review-Fälle + Varianten), `N8_ReadingGitConfigAndGh_Normal`.

### 6. N-6 – Skripte und Git-Interna schreiben

- `Write`/`Edit`/`NotebookEdit` auf `*.ps1`, `*.psm1`, `*.psd1`, `*.sh`, `*.cmd`, `*.bat` (auch mit Endpunkt/Datenstrom), `.git\config`, `.git\hooks\*` → hoch. `Read` bleibt normal. `package.json` (im Review optional) nicht aufgenommen.
- **Tests:** `N6_WriteScriptsAndGitInternals_AreHigh`, `N6_ReadScript_IsNormal`.

## Verschobene frühere Erwartungen

Diese Fälle galten bisher als normal oder einer anderen Gruppe zugeordnet und sind jetzt mit Absicht hoch:
- `C:\Windows\System32\netsh.exe wlan show`: Gruppe jetzt „unklar“ wegen `\` im Befehlswort (vorher System).
- `& .\build.ps1`: vorher Gegenprobe, jetzt hoch.
- `mcp__claude_ai_Claude_Docs__query`: vorher normal, jetzt hoch.

## Gegenproben (normal)

`npm test`, `dotnet build`, `dotnet test …`, `git status`, `git commit -m "…"`, `git log --oneline -5`, `timeout 30 npm test`, `nice npm test`, `env FOO=1 npm test`, `FOO=1 npm test`, `python -m pytest`, `node scripts/build.js`, `grep -r TODO src`, `rg TODO`, `ls -la`, `cat *.log`, `curl -s …`, `powershell -NoProfile -Command Get-Date`, `cmd /c dir`, `bash -c ls`, `find . -name "*.cs"`; `Read`/`Edit`/`Write` im Repo, `Grep` im Repo und ohne Pfad, `Glob src/**/*.cs`, `ha_get_state`, Gedächtnisdatei unter `.claude\projects\…\memory`.

## Wirkung im Betrieb

Mehr Befehle fragen nur noch am Terminal: Aufruf lokaler Skripte über einen Pfad (`.\x.ps1`), jede Suche über den Benutzerordner, jede Erwähnung von `.claude`/`jobs.yaml`/`.mcp.json` in Shell-Befehlen, schreibendes `git config`, `gh` außer lesend. Das ist so gewollt (§11.2: im Zweifel hoch).

## Tests

```
cd bridge
dotnet build HerdrBridge.slnx   →   0 Warnung(en), 0 Fehler
dotnet test  HerdrBridge.slnx   →   Bestanden! Fehler: 0, erfolgreich: 754, gesamt: 754 (3 Läufe stabil)
```

## Für den Koordinator

Update wie bisher mit `install-autostart.ps1 -Update` (Bridge und Hook zusammen, beide tragen die neue Liste). Bitte bestätigen: die zusätzliche MCP-Regel mit schreibenden Wortteilen (Punkt 4) und dass `package.json` nicht aufgenommen ist (N-6).
