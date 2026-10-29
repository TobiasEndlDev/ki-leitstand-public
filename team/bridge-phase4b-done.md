# Übergabe Bridge-Entwickler – Phase 4b (Befunde aus dem Review)

Von: Bridge-Entwickler (P3) · Stand: 29.10.2026 · Branch `bridge-dev` (nicht gepusht, nicht gemergt) · Grundlage: `review/phase4.md`, approval-v1 **v1.1 §11**, mqtt-v1 **v1.2 §14.7**, `team/bridge-phase4b.md`. Vorher `git merge main`.

Kurz: Alle Punkte umgesetzt. `dotnet build` 0 Warnungen/0 Fehler, `dotnet test` **603/603** grün (3 Läufe stabil). Nur Fakes/Unit-Tests, keine Herdr-Test-Session, keine echten Agenten, laufende Bridge und globale Settings nicht angefasst.

---

## Je Befund

### H-1 / §11.1 – Nonce nur im Push

- **Geändert:** `ApprovalPayloads.State` schreibt keine `nonce` mehr (`herdr/state/approvals` und damit das Attribut von `sensor.agents_pending_approvals`). `approval_requested` (`risk: normal`, nicht retained) trägt sie weiter und zusätzlich **`pane_id`** (§14.7.4, N-4; auch bei Hochrisiko-Hinweisen, ohne Nonce).
- **Tests:** `CommandTests.Approval_Allow_AnswersHook_PublishesResolved_RemovesFromState` (Zustand ohne `nonce`, Nonce-Wert kommt im retained Zustand nicht vor, Ereignis nicht retained mit `nonce` und `pane_id`); `Bridge_OwnHighRiskCheck_NoDecision_HintWithoutNonce`.
- Nicht Bridge-Seite: Ask-Regel für `mcp__HA__ha_call_service`/`ha_bulk_control` (Tobias' globale Settings), HA-Push mit Nonce in der Aktions-ID (HA-Agent).

### H-2 + M-1 / §11.2 – Hochrisiko-Liste (`RiskClassifier`, gemeinsam für Hook und Bridge)

- **Geändert (`HerdrBridge.Approval`):**
  - Shell-Befehl bereinigt > **150 Zeichen** → hoch (unklar).
  - **Mehrere Segmente/mehrzeilig** (`;`, `&&`, `||`, `|`, `&` als Trenner, Zeilenumbruch, auch Zeilenumbruch in Anführungszeichen) → hoch (`ShellLexer.HasMultipleSegments`; Umleitungen `2>&1`/`&>` und führender Aufrufoperator `& .\x.ps1` zählen nicht). Download+Ausführung bleibt Gruppe „Skript aus dem Netz“.
  - **Backtick/Caret im Befehlswort** → hoch. Der Lexer trennt nicht mehr am Backtick, sondern behält ihn im Rohwort (`Segment.RawWords`); Inhalte von `` `…` `` und `$(…)` werden zusätzlich geprüft.
  - **Befehlswort aus Variable/Ausdruck/.NET** (`$x`, `[…]`, `::`, `& (…)`, `& $x`, `. (…)`, `[Typ]::Methode`, `scriptblock`, `Invoke-Expression`/`iex`) → hoch.
  - **Inline-Interpreter** (`python*`/`py`/`node`/`perl`/`ruby`/`php`/`deno`/`bun` mit `-c`/`-e`/`-r`/`--eval`/`-p`; `powershell`/`pwsh -c/-Command` mit mehr als einem Wort) → hoch. `-EncodedCommand` wird dekodiert und geprüft; **auch ein harmloser kodierter Befehl ist hoch** (im Push nicht lesbar – strenger als §10.4, bitte bestätigen).
  - **Git:** `-c`, `--config-env` → hoch; lange Optionen per **Präfix** (ab 2 Zeichen nach `--`, also strenger als „ab 3“: `--am`, `--mirr`, `--delet`, `--har`); **jedes** `git push` und `git remote` → hoch (N-3).
  - **Download in Datei:** `curl -o/-O/--output…`, `wget` (außer `-O -`), `iwr/irm -OutFile`, Umleitung `>`, `Start-BitsTransfer`, `certutil -urlcache`, `bitsadmin` → hoch.
  - **System/Löschen:** zusätzlich `Remove-NetFirewallRule` (alles mit `netfirewall`), `New-/Remove-ItemProperty`, `New-/Set-/Remove-Item` mit HKLM, `robocopy /MIR|/PURGE|/MOVE`, `[IO.Directory]::Delete`/`[IO.File]::Delete` (über die Ausdrucksregel), `Remove-Service`, `Unregister-ScheduledTask`, `schtasks /delete|/change`, `reg import|restore` HKLM.
  - **herdr:** nur lesend normal (`status`, `--help`, `<bereich> list|get|read|snapshot|schema|status`); alles andere, auch `herdr` allein (Anhängen), → hoch.
  - **Pfad-Normalisierung:** `GetFullPath`, Endpunkte und Leerzeichen je Komponente entfernt, Datenströme (`::$DATA`, `:name`) abgeschnitten; Pfadkomponente mit `~\d` (8.3) → hoch (bei Shell-Wörtern nur, wenn das Wort wie ein Pfad aussieht, damit `HEAD~1` normal bleibt).
  - **Write/Edit/NotebookEdit auf Sicherheitsdateien** → hoch: `jobs.yaml`, `.githooks\*`, `.gitleaks.toml`, `.gitleaksignore`, `.mcp.json`, `.claude\**`, PowerShell-Profile (`*profile*.ps1`), `%APPDATA%`/`%LOCALAPPDATA%\herdr-ha-bridge\**`. `Read` darauf bleibt normal (außer Secret-Pfaden).
  - **MCP:** `ha_*` unabhängig vom Servernamen, normal nur `ha_get_*`, `ha_search*`, `ha_list_*`, `ha_eval_template` (damit ist auch `ha_config_get_*` hoch – wörtlich nach §11.2). Andere Server: normal nur Namen, die mit `get`/`list`/`search`/`read`/`query` beginnen.
- **Tests:** `ReviewPhase4RiskTests` (131 Fälle). **Jeder** Umgehungsfall aus H-2-Tabelle und M-1 a–h steht dort einzeln und ergibt jetzt „hoch“ (Gruppen: Löschen 9, Git 9, Netz 11, System 2, Secret-Pfade Shell 6 + Werkzeuge 6, langer Befehl inkl. Review-Beispiel, Segmente 7, Inline-Code 8, MCP 11, Herdr 7, Sicherheitsdateien 11, N-3 4). Gegenproben normal: `npm test`, `dotnet build`, `dotnet test …`, `git status`, `git diff`, `git log --oneline -5`, `git log HEAD~3`, `git reset --hard HEAD~1`, `git commit -m …`, `npm test 2>&1`, `& .\build.ps1`, `curl -s …`, `python -m pytest`, `node scripts/build.js`, `powershell -NoProfile -Command Get-Date`, `rm build/out.txt`, `Read`/`Edit`/`Write`/`Glob` im Repo, `ha_get_state`, `ha_search`, `ha_list_services`, `ha_eval_template`, lesende Drive-/Docs-Werkzeuge, lesende `herdr`-Befehle. Bestehende `RiskClassifierTests` angepasst (u. a. `git push origin main`, `curl … | grep`, `node -e …`, `mcp__other__thing`, `mcp__other__ha_call_service` sind jetzt hoch).

### Anzeige – gekürztes `summary` endet mit „…“

- **Geändert:** `ApprovalProtocol.BuildSummary` kürzt auf 199 Zeichen + „…“ (genau 200). Shell-Befehle > 150 Zeichen sind ohnehin hoch, also im Push vollständig.
- **Test:** `ReviewPhase4RiskTests.Summary_Truncated_EndsWithEllipsis`.

### M-2 / §14.7.2 – Katalog

- **Geändert:** Vorgabe `%APPDATA%\herdr-ha-bridge\jobs.yaml` (unverändert), `bridge.example.yaml` setzt **keinen** `jobs.path` mehr (Kommentar erklärt warum); ist er gesetzt, warnt die Bridge im Log. `kind` nur `claude`, `permission_mode` nur `auto`/`default`/`plan`; anderes → Job nicht im Katalog (= nicht verfügbar) + Warnung. `FileJobSource` liest **einmal** beim ersten Zugriff, kein Neuladen; Änderungen nach Neustart. `install-autostart.ps1 -Update` warnt, wenn `%APPDATA%\herdr-ha-bridge\jobs.yaml` fehlt oder `bridge.yaml` einen `path:` setzt.
- **Tests:** `Phase4bCatalogTests` – erlaubte Kombinationen, abgelehnt `codex`, `gemini`, `bypassPermissions`, `bypasspermissions`, `acceptEdits`, `dontask`; Standardpfad + Beispielkonfiguration ohne `jobs.path`; kein Neuladen (Datei geändert → alter Stand, neue Instanz → neuer Stand); fehlende Datei → keine Aufträge.

### N-1 – `pane.split` nur im aufgelösten Workspace

- **Geändert:** `MutationPolicy.SplitTarget(WorkspaceId, Workdir)`; `pane.split` nur, wenn `workspace_id` **und** `cwd` genau dem laufenden Auftrag entsprechen. `JobService.RunAsync` setzt das Ziel aus `PrepareAsync` und löscht es im `finally`; die 30-s-Statusschleife überschreibt es nicht. Ohne laufenden Auftrag ist `pane.split` nicht erlaubt.
- **Tests:** `Phase4bCatalogTests.N1_Split_OnlyWithResolvedWorkspaceOfRun`, `N1_JobRun_SetsAndClearsSplitTarget`; `MutationAllowlistTests` (zusätzlich verboten: `workspace_id` `w5`).

### N-2 / §11.3 – Registrierung

- **Geändert:** `SettingsEditor` erkennt den eigenen Eintrag nur am **genauen** Befehl (`"<pfad mit />"`). `Add` bricht mit `ForeignHookException` ab, sobald es irgendeinen anderen `PermissionRequest`-Hook gibt (auch Einträge ohne `hooks`-Liste/ohne `command`, oder wenn `PermissionRequest` keine Liste ist). `Remove` entfernt nur den exakten eigenen Eintrag, nie einen fremden mit ähnlichem Namen. CLI: `--settings-remove` braucht jetzt den Exe-Pfad; Abbruch = **Exit 3**, nichts geschrieben (manuell geprüft). `register-approve-hook.ps1` bricht bei Exit 3 mit klarer Meldung ab.
- **Tests:** `SettingsEditorTests` – `N2_ForeignPermissionHook_AbortsAdd`; `N2_SubstringMatch_IsForeign_NotSilentlyRemoved` (anderer Pfad gleicher Name, Befehl mit „herdr-approve“ im Namen, eigener Pfad mit Zusatzargument: jeweils Abbruch, und `Remove` lässt ihn stehen); `N2_OwnExactEntry_IsNotForeign_AndReplaced`; `N2_MalformedPermissionRequest_IsForeign`; bisherige Tests angepasst.
- Offen für den Koordinator (§11.3): vor F-7 die `settings*.json` der Workspaces (Projekt, lokal) auf fremde `PermissionRequest`-Hooks prüfen – das Skript sieht nur die angegebene Datei.

### 7 – `install-autostart.ps1 -Update`

Unverändert nutzbar (veröffentlicht Bridge und Hook, startet neu); nur die Katalog-Warnung ist an §14.7.2 angepasst. Syntax geprüft (Windows PowerShell 5.1 Parser).

## Nebenbefund

Beim Arbeiten mit Shell-Ersetzungen waren in drei Kommentaren (`BridgeConfig`) und einer Testzeile Backslashes verloren gegangen (`%LOCALAPPDATA%herdr-ha-bridgeudit` mit Steuerzeichen). Repariert; ein Scan über `bridge/` und `tests/bridge/` findet keine Steuerzeichen und keine verschluckten Pfadtrenner mehr.

## Abweichungen (strenger als Vertrag, bitte bestätigen)

1. Git-Präfixe ab 2 statt 3 Zeichen nach `--`.
2. Harmloser `-EncodedCommand` → hoch (§10.4 sagt „dekodiert und geprüft“).
3. Inline-Interpreter-Liste ergänzt um `deno`, `bun`, `py`, Flag `-p/--print` (Node).
4. Zusätzliche Löschbefehle für die Registry (`Remove-ItemProperty`, `Remove-Item HKLM:`), `Remove-Service`, `Unregister-ScheduledTask`, `schtasks /delete`.

## Tests

```
cd bridge
dotnet build HerdrBridge.slnx   →   0 Warnung(en), 0 Fehler
dotnet test  HerdrBridge.slnx   →   Bestanden! Fehler: 0, erfolgreich: 603, gesamt: 603 (3 Läufe stabil)
```

## Für den Koordinator

1. Katalog: `jobs.yaml` aus dem Repo nach Durchsicht nach `%APPDATA%\herdr-ha-bridge\jobs.yaml` kopieren; in `bridge.yaml` einen evtl. gesetzten `jobs.path` entfernen.
2. Update wie bisher: `powershell -ExecutionPolicy Bypass -File bridge\scripts\install-autostart.ps1 -Update` (Bridge und Hook gemeinsam – der Hook trägt die neue Hochrisiko-Liste).
3. Wirkung für Agenten: Viele bisher am Handy freigebbare Befehle (Pipes, `&&`-Ketten, lange Befehle, jedes `git push`, schreibende MCP-Werkzeuge) fragen jetzt nur noch am Terminal. Das ist gewollt (§11.2).
4. Hook-Registrierung erst nach Prüfung der Workspace-Settings (§11.3) und Tobias' OK.
