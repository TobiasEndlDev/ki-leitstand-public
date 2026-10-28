# Auftrag Bridge-Entwickler – Phase 3 (Zustand spiegeln, nur lesend)

Von: Koordinator · Stand: 28.10.2026 · Rolle: Prompt **P3** in `prompts-lokale-ki-v1.md` (zuerst lesen)

## 0. Rahmen

- Du arbeitest im Worktree `..\ki-leitstand-bridge-dev`, Branch `bridge-dev`. Committen ja, **pushen nie**, nicht mergen.
- Dateigrenzen: nur `bridge/`, `tests/bridge/` und deine Übergabe `team/bridge-phase3-done.md`. Alles andere (Verträge, Briefing, `team/`-Aufträge) nur lesen.
- Verbindlich: `contracts/mqtt-v1.md` (v1.0), `contracts/strata-control.md`, `contracts/herdr-api.schema.json` (Protokoll 22). Unklarheit oder Widerspruch im Vertrag → **nicht selbst ändern**, sondern als Frage in `team/bridge-phase3-questions.md` schreiben und deinen Zug beenden. Der Koordinator antwortet.
- Nur Phase 3. Keine Kommandos, kein Hook `herdr-approve`, keine Outbox, keine select/button/text-Entities. Das kommt in Phase 4/5.
- Du hast **keinen** Zugriff auf HA (kein MCP-Server `HA`) und brauchst ihn nicht.
- Secrets: siehe §4. Nie ausgeben, nie loggen, nie in Tests oder Fixtures.
- Keine echten IPs, Hostnamen, Tailscale-Namen oder Benutzernamen in versionierten Dateien. Platzhalter (`<HA_TS_IP>`); echte Konfiguration liegt außerhalb des Repos (§3).
- NuGet-Pakete: erlaubt sind `MQTTnet`, `YamlDotNet`, `Microsoft.Extensions.*` (Hosting, Logging, Options), `xunit`/`xunit.runner.visualstudio`, `Microsoft.NET.Test.Sdk`, ggf. `FluentAssertions`. Jedes weitere Paket → Frage an den Koordinator. Keine globalen Werkzeuge installieren, kein `winget`.
- Keine Adminrechte. Was Admin braucht, als Skript liefern, nicht ausführen.

## 1. Ziel

Ein .NET-10-Worker `HerdrBridge`, der den Zustand aller Herdr-Agenten und von Strata **deterministisch und nur lesend** nach MQTT spiegelt – exakt nach `contracts/mqtt-v1.md`.

## 2. Umfang

1. **Solution** unter `bridge/` (z. B. `bridge/HerdrBridge.sln`, `bridge/src/HerdrBridge/`), Tests unter `tests/bridge/`. Strukturierte Logs (Microsoft.Extensions.Logging, JSON- oder Schlüssel-Wert-Format) in eine Datei unter `%LOCALAPPDATA%\herdr-ha-bridge\logs\` mit Rotation.
2. **Herdr-Anbindung** über den lokalen Socket der installierten Version (Pfad aus `HERDR_SOCKET_PATH`, sonst `%APPDATA%\herdr\herdr.sock` – Transport selbst ermitteln: Unix-Domain-Socket unter Windows oder Named Pipe; Herdr bekommt nie einen Netzport).
   - Nur lesende Methoden: `session.snapshot`, `events.subscribe`, `agent.list`/`agent.get`, `workspace.list`, `pane.list`/`pane.get`. **Erzwinge das im Code** mit einer Allowlist der Methodennamen; alles andere wirft. Test dafür.
   - Abonnement: `pane.agent_status_changed` plus die Lebenszyklus-Ereignisse, die du brauchst (Pane erzeugt/geschlossen, Agent erkannt, Workspace/Pane umbenannt, …) – Namen aus dem Schema, nicht raten.
   - Abgleich nach Vertrag §5.5 (Start, Wiederverbindung, Verlust von Ereignissen, Herdr-Neustart, Protokollwechsel, alle 10 min). **Ermittle das echte Signal für verlorene Ereignisse** (im Schema nicht benannt). Experimente, die Herdr belasten oder verändern, nur in einer **eigenen benannten Test-Session** (siehe `herdr --skill`), nie in der laufenden Session `default`. Ergebnis in die Übergabe.
   - Protokollversion prüfen (erwartet 22, konfigurierbar). Abweichung → `herdr/bridge/herdr = offline`, Grund `protocol_mismatch`.
   - Stabile Agent-ID, Normalisierung, Kollisionen, Sortierung, `since`/`since_exact`, `seen`, Kürzung von Fremdtext (Steuerzeichen raus, Längen nach §5.1): genau nach Vertrag.
3. **Strata-Status** alle 30 s nach `contracts/strata-control.md` (Abschnitt „Abbildung“): `GET /health` (ohne Key), `GET /metrics` (mit Key), `strata launch --status --output json` über den **vollen Pfad** und **Argument-Array**. Die Ausgabe von `strata launch` wird nie geloggt (enthält den Key-Anfang). Jede unerwartete Lage → `unbekannt` mit kurzem `detail`.
4. **MQTT** mit MQTTnet: LWT, Keepalive 30 s, QoS 1, Client-ID, Reihenfolge nach dem Verbinden (§2), erneutes Senden bei `homeassistant/status = online`, Discovery der sechs Entities (§8) mit `default_entity_id`, `unique_id`, Gerät, Availability-Listen. Wiederverbinden mit Backoff (max. 60 s).
5. **Ereignisse** `agent_blocked` / `agent_done` nur bei Übergängen, inkl. `source: resync`; technische Drossel 5 s je Agent und Ereignis.
6. **Autostart**: Skript `bridge/scripts/install-autostart.ps1` (Aufgabenplanung, Trigger „bei Anmeldung“, im Benutzerkonto, ohne Adminrechte wenn möglich, sonst klar als Admin-Schritt kennzeichnen) und `uninstall-autostart.ps1`. **Nicht ausführen**, nur liefern und in der Übergabe erklären.
7. **Beispielkonfiguration** `bridge/bridge.example.yaml` mit Platzhaltern. Die echte Datei liegt unter `%APPDATA%\herdr-ha-bridge\bridge.yaml` (nicht im Repo). Mindestens: MQTT-Host/Port/Benutzer, Strata-URL/Port, Pfad zu `strata.cmd`, erwartete Herdr-Protokollversion, Intervalle, max. Agentenzahl.

## 3. Konfiguration und Laufzeit

- Kein Secret in `bridge.yaml`.
- Die Bridge läuft später außerhalb von Herdr (Aufgabenplanung). Sie darf sich nicht auf `HERDR_*`-Umgebungsvariablen verlassen, nur als Vorrang vor der Standard-Ermittlung.

## 4. Secrets

| Secret | Quelle | Hinweis |
|---|---|---|
| MQTT-Passwort für `herdr_bridge` | Windows-Anmeldeinformationsspeicher, generische Anmeldeinformation, Ziel `herdr-ha-bridge/mqtt` | Tobias legt sie an, sobald der Mosquitto-Benutzer existiert (T5). Lesen per `CredRead` (P/Invoke), kein externes Paket nötig. Fehlt sie: klarer Logeintrag, kein Absturz-Loop |
| Strata-Key | Benutzer-Umgebungsvariable `STRATA_API_KEY`, zur Laufzeit gelesen mit `Environment.GetEnvironmentVariable("STRATA_API_KEY", EnvironmentVariableTarget.User)` | Fehlt er: `/metrics` nicht abfragbar → `unbekannt` mit `detail: "no_key"` (außer `aus`, das ohne Key erkennbar ist) |

Logs, Ausnahmen und Testausgaben dürfen Secrets nie enthalten. Schreibe einen Test, der prüft, dass ein bekannter Fake-Key nicht in den Logs landet.

## 5. Tests (Pflicht)

Unit-Tests mindestens für:
- Normalisierung und ID-Stufen (Label → Agentenname → Rückfall), Kollisionen mit `~2`, `id_stable`
- Zustandsabbildung, Zählwerte, unbekannte Herdr-Zustände → `unknown`, Kürzung (`truncated` bei > 50), Sortierung
- `since_exact` nach Abgleich vs. nach Ereignis; Ereignisse nur bei Übergang; `source: resync`; Drossel
- Strata-Abbildung inkl. Timeout, 401, kaputtes JSON, unbekannter `live.state` → `unbekannt`/`beschäftigt` laut Tabelle; fehlende Werte → `null`, nie `0`
- Fremdtext: Steuerzeichen, Überlänge, ANSI-Sequenzen
- Methoden-Allowlist: mutierende Herdr-Methode → Ausnahme
- Secret erscheint nicht im Log
- Discovery-Nutzlasten gegen Vertrag §8 (Topics, `unique_id`, Availability-Listen, `value_template` ohne Rückfallwert)

Integrationstests:
- **Replay** aufgezeichneter Herdr-Ereignisse und Snapshots (Fixtures unter `tests/bridge/fixtures/`). Aufnahme aus der echten Session **nur lesend**. Fixtures bereinigen: Pfade (`cwd`, Benutzername), Titel und IDs durch neutrale Werte ersetzen. Keine Pane-Inhalte.
- MQTT gegen einen **eingebetteten Test-Broker** (MQTTnet-Server im Test): Reihenfolge nach dem Verbinden, LWT bei hartem Abbruch, Neuveröffentlichung bei `homeassistant/status`.
- Abgleich bei simuliertem Verlust von Ereignissen und bei Herdr-Neustart (Replay oder Test-Session).

## 6. Abnahmekriterien für deine Übergabe

- `dotnet build` und `dotnet test` grün (Ausgabe in die Übergabe).
- Lauf gegen die echte Herdr-Session (nur lesend) **ohne** MQTT-Broker (Modus `--dry-run` o. ä., der die MQTT-Nachrichten nur ins Log bzw. auf die Konsole schreibt): Zustandswechsel eines Agenten erscheint in ≤ 1 s als neue `herdr/state/agents`-Nutzlast (Zeitstempel belegen).
- Verbindung zum echten Broker testet der Koordinator, sobald Tobias den Benutzer angelegt hat. Bereite dafür eine kurze Anleitung vor (Start, wo Logs liegen, wie stoppen).
- Kein Herdr-Aufruf außerhalb der Allowlist; keine Secrets in Repo/Logs; gitleaks-Hook bei jedem Commit sauber.

## 7. Übergabe

`team/bridge-phase3-done.md`: was gebaut wurde (Struktur), wie getestet (Befehle, Ergebnisse), ermitteltes Signal für verlorene Ereignisse, Abweichungen vom Vertrag (sollte keine geben – sonst vorher fragen), offene Punkte, Anleitung für den Koordinator. Danach committen (Branch `bridge-dev`) und den Zug beenden.

Wird dein Kontext deutlich voll, schreibe vorher einen Zwischenstand in die Übergabe und sag es.
