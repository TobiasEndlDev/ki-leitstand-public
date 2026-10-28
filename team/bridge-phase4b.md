# Auftrag Bridge-Entwickler – Phase 4b (Befunde aus dem Review)

Von: Koordinator · Stand: 28.10.2026 · Grundlage: `review/phase4.md` (lesen), Verträge **approval-v1 v1.1 (§11)** und **mqtt-v1 v1.2 (§14.7)**. Rahmen wie `team/bridge-phase4.md` §0 (Worktree, `git merge main` zuerst, nie gegen echte Agenten, laufende Bridge nicht anfassen, keine globalen Settings).

## Umfang

1. **H-1 / §11.1:** `nonce` aus `herdr/state/approvals` entfernen, nur in `approval_requested` (`risk: normal`). `pane_id` ins Ereignis (§14.7.4).
2. **H-2 + M-1 / §11.2:** alle neuen Hochrisiko-Regeln in `RiskClassifier` (gemeinsam für Hook und Bridge): 150-Zeichen-Grenze, Segmente/Mehrzeilig, Backtick/Caret im Befehlswort, Befehlswort aus Ausdruck, Inline-Interpreter, `git -c`/`--config-env`/Präfix-Erkennung langer Git-Optionen, jedes `git push`/`git remote`, Download mit Ausgabedatei, zusätzliche System-/Löschbefehle, `herdr` außer lesend, Pfad-Normalisierung (GetFullPath, Endpunkte, `::$DATA`, 8.3-Muster), `Write`/`Edit` auf Sicherheitsdateien, MCP-Regeln (`ha_*` unabhängig vom Servernamen, andere Server nur Lese-Präfixe). Für **jeden** Umgehungsfall aus `review/phase4.md` H-2/M-1 einen Test, der jetzt „hoch“ ergibt; dazu Gegenproben, die normal bleiben (`npm test`, `dotnet build`, `git status`, `Read` im Repo, `ha_get_state`).
3. **Anzeige:** gekürztes `summary` endet mit „…“.
4. **M-2 / §14.7.2:** Standardpfad des Katalogs `%APPDATA%\herdr-ha-bridge\jobs.yaml`; feste Listen für `kind`/`permission_mode` (ungültige Jobs nicht verfügbar + Warnung); kein automatisches Neuladen. `bridge.example.yaml` anpassen.
5. **N-1:** `pane.split` nur mit der `workspace_id`, die für den Job aufgelöst wurde (in `MutationPolicy` je Lauf).
6. **N-2 / §11.3:** `register-approve-hook.ps1`/`SettingsEditor`: eigener Eintrag am exakten Befehl, Abbruch bei fremden `PermissionRequest`-Hooks, Tests.
7. `install-autostart.ps1 -Update` unverändert nutzbar.

## Übergabe

`dotnet test` grün, committen auf `bridge-dev`, `team/bridge-phase4b-done.md` (je Befund: was geändert, welcher Test), Zug beenden.
