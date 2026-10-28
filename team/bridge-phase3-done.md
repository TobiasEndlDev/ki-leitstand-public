# Übergabe Bridge-Entwickler – Phase 3

Von: Bridge-Entwickler (P3) · Stand: 28.10.2026 · Branch `bridge-dev` (nicht gepusht, nicht gemergt)

Kurz: .NET-10-Worker `herdr-ha-bridge` spiegelt Herdr-Agenten und Strata **nur lesend** nach MQTT nach `contracts/mqtt-v1.md` **v1.0.1** (Nachtrag §7). `dotnet build`/`dotnet test` grün (153 Tests). Dry-Run gegen die echte Session läuft; Latenz Statuswechsel → `herdr/state/agents` 146–226 ms (gegen echten Herdr-Server in eigener Test-Session). Keine Vertragsänderung nötig; drei Auslegungen und ein paar Befunde unten.

---

## 1. Was gebaut wurde

```
bridge/
  HerdrBridge.slnx
  bridge.example.yaml              Beispielkonfiguration (Platzhalter, keine Secrets)
  scripts/install-autostart.ps1    Aufgabenplanung „bei Anmeldung“ (nicht ausgeführt)
  scripts/uninstall-autostart.ps1
  src/HerdrBridge/                 Assembly herdr-ha-bridge.exe, Version 0.3.0
    Program.cs                     Start, --dry-run, --console, --config <pfad>
    Core/      ForeignText (ANSI/Steuerzeichen/Kürzung), IdNormalizer (§5.3), Iso/Json, Topics, ConsoleWindow
    Herdr/     HerdrMethods (Allowlist), HerdrClient, NamedPipeHerdrTransport, HerdrModels, HerdrMonitor (Abgleich §5.5)
    Agents/    AgentTracker (IDs §5.2, Kollisionen, since/since_exact, Übergänge), AgentPayloads (§5.1, §7), EventThrottle
    Strata/    StrataProbe (HTTP + strata.cmd), StrataEvaluator (Abbildungstabelle), StrataMonitor (30 s)
    Mqtt/      BridgeHub (Zustand + Reihenfolge §2), Discovery (§8), MqttConnectionService (MQTTnet), DryRunSink
    Secrets/   WindowsSecretSource (CredReadW per P/Invoke, STRATA_API_KEY aus User-Umgebung), SecretRedactor
    Logging/   JsonLineLoggerProvider (JSON-Zeilen, Rotation, Redaktion)
tests/bridge/
  HerdrBridge.Tests/               xUnit: Unit-, Replay- und MQTT-Integrationstests
  fixtures/                        bereinigte Aufnahmen (Snapshot, Ereignisse, events_lost) + README
```

Pakete: `MQTTnet` 4.3.7.1207, `YamlDotNet` 18.1.0, `Microsoft.Extensions.Hosting` 10.0.14; Tests: `xunit`, `xunit.runner.visualstudio`, `Microsoft.NET.Test.Sdk`, `Microsoft.Extensions.TimeProvider.Testing`. `coverlet.collector` aus der Vorlage entfernt (nicht auf der Liste). MQTTnet bewusst 4.x: In 5.x ist der Broker (für den eingebetteten Test-Broker) ein eigenes Paket `MQTTnet.Server` – das wäre ein zusätzliches Paket gewesen.

Laufzeit-Orte (nicht im Repo): Konfiguration `%APPDATA%\herdr-ha-bridge\bridge.yaml`, Logs `%LOCALAPPDATA%\herdr-ha-bridge\logs\herdr-ha-bridge.log` (JSON-Zeilen, 5 × 5 MB rotierend), Programm nach Installation `%LOCALAPPDATA%\herdr-ha-bridge\app\`.

## 2. Herdr-Anbindung – Befunde aus der installierten Version (0.9.4-preview.2026-10-14, Protokoll 22)

| Punkt | Befund |
|---|---|
| Transport | Windows **Named Pipe**, Pipe-Name = voller Socket-Pfad (`\\.\pipe\C:\…\herdr\herdr.sock`). NDJSON (`{"id","method","params"}\n`). **Eine Anfrage je Verbindung** – Herdr schließt nach der Antwort; Abo-Verbindungen bleiben offen. Kein Netzport. |
| Socket-Datei | Unter demselben Pfad liegt eine kleine Datei `<pid>:<startzeit>` des Servers. Die Bridge nutzt sie als **Instanzkennung**, um `herdr_restart` von `reconnect` zu unterscheiden. |
| Abo je Pane | `pane.agent_status_changed` verlangt `pane_id` (ohne → `invalid_request`). Eine unbekannte `pane_id` lässt das **ganze** Abo mit `pane_not_found` scheitern. Die Bridge abonniert alle Panes einzeln plus Lebenszyklus (`pane.created/closed/updated/moved/exited/agent_detected`, `workspace.created/updated/renamed/closed`, `tab.created/closed/moved`). Neue Pane → überlappend neu abonnieren, dann `pane.get`/`agent.get` für den aktuellen Stand. |
| Ereignisnamen | Status kommt als `"event":"pane.agent_status_changed"`, Lebenszyklus als `"pane_created"` usw. (Unterstrich). Beides wird verarbeitet. |
| Umbenennen | `pane.rename` erzeugt **kein** Ereignis (auch kein `pane_updated`). `workspace.rename` erzeugt `workspace_renamed`. Folge: ein neues Pane-Label (und damit eine neue ID) erscheint erst beim nächsten Abgleich (≤ 10 min) oder beim nächsten `pane_updated` dieser Pane. |
| `done` | In der headless Test-Session nicht erzeugbar (`pane.report_agent` kennt kein `done`, es entsteht aus der „gesehen“-Logik eines Clients). Pfad `done` daher per Replay/Unit getestet. |

### Ermitteltes Signal für verlorene Ereignisse (§5.5)

Experiment in der eigenen Session `bridgetest` (`herdr --session bridgetest server`), nie in `default`: Abonnent liest 25 s nicht, währenddessen 3000 Statuswechsel per `pane.report_agent`. Herdr liefert die gepufferten 136 Ereignisse, dann **auf dem Abo-Stream**:

```json
{"id":"<id der events.subscribe-Anfrage>","error":{"code":"events_lost","message":"event subscription fell behind retained history; resubscribe and resync with session.snapshot"}}
```

… und schließt die Verbindung (EOF). Die Bridge erkennt `error.code == "events_lost"` → Abgleich mit Grund `events_lost`. Jedes andere Ende (EOF, anderer Code) → `herdr/bridge/herdr = offline`, warten bis der Socket da ist, Abgleich mit `herdr_restart` (Instanzkennung geändert) oder `reconnect`. Die Fehlerzeile liegt als Fixture unter `tests/bridge/fixtures/events-lost.ndjson`.

### Abgleich-Ablauf (umgesetzt)

`herdr offline` → Snapshot 1 (Protokoll prüfen, Panes) → `events.subscribe` → Snapshot 2 (maßgeblich, ersetzt den Zustand) → Ereignisse, die vor der Snapshot-Antwort eintrafen, werden per `pane.get` nachgeprüft (zeitlich nicht eindeutig) → `herdr/state/agents` sofort → `herdr/bridge/info` → `herdr online` → Ereignisse `source: resync`. Auslöser: Start, Wiederverbindung, `events_lost`, Herdr-Neustart, Protokollwechsel, alle 10 min (`periodic`). Protokoll ≠ 22 → bleibt `offline`, `info.last_resync_reason = protocol_mismatch`, `herdr_protocol` = tatsächlicher Wert; neuer Versuch alle 30 s.

## 3. Wie getestet

```
cd bridge
dotnet build HerdrBridge.slnx     → 0 Warnungen, 0 Fehler
dotnet test  HerdrBridge.slnx     → 152 bestanden, 0 Fehler (3 Läufe hintereinander stabil, ~6 s)
```

Ausgabe (Ende, 28.10.2026 ~12:45 UTC):

```
dotnet build HerdrBridge.slnx
    0 Warnung(en)
    0 Fehler
dotnet test HerdrBridge.slnx
Bestanden!   : Fehler:     0, erfolgreich:   152, übersprungen:     0, gesamt:   152, Dauer: 6 s - HerdrBridge.Tests.dll (net10.0)
```

gitleaks-Hook bei jedem Commit: `no leaks found` (ein früher Fund – Test-IP im Tailscale-Bereich – wurde durch `broker.test.invalid` ersetzt, nie committet).

| Bereich | Tests |
|---|---|
| Normalisierung/IDs | §5.3-Beispiele, Umlaute, 32 Zeichen, leer → `unbenannt`; Stufe 1/2/3, leeres Label fällt durch, Kollision `~2`/`~3` nach Tab- dann Pane-Nummer, `id_stable` |
| Zustand | unbekannte Herdr-Werte → `unknown`, Zählwerte, Sortierung §5.4, `seen`, `truncated` bei > 50 (genau 50 → false), Zählwerte über alle |
| since / Ereignisse | `since_exact` nach Abgleich vs. Ereignis, unveränderter Zustand behält exakten Zeitpunkt, Übergang beim Abgleich → `source: resync`, erster Abgleich mit `blocked` → `previous: null`, kein Ereignis ohne Übergang/nach idle/working, Drossel 5 s je Agent und Ereignis |
| Strata | aus/lädt/bereit/beschäftigt, unbekannter `live.state` → beschäftigt, Timeout, 401, kaputtes/unvollständiges JSON, fehlender Key (`no_key`, `aus` ohne Key), `strata launch`-Fehler, fehlende Werte → `null` |
| Fremdtext | ANSI (CSI/OSC/C1), Steuer-/Format-/Bidi-Zeichen, Überlänge, Ersatzzeichen-Paare |
| Sicherheit | Allowlist (17 mutierende/fremde Methoden werfen, ohne dass verbunden wird), Fake-Key erscheint nicht im Log (auch nicht als 10-Zeichen-Anfang), Log-Rotation |
| Discovery | Topics, `unique_id`, `default_entity_id`, Gerät/Origin, Availability-Listen + `availability_mode: all`, `bridge_online` ohne Availability, `value_template` ohne Rückfallwert, keine select/button/text |
| Replay (Fake-Herdr über echte Named Pipe, Fixtures) | Start-Reihenfolge offline → agents → online → Ereignisse; Live-Ereignisse ≤ 1 s; `events_lost` → Abgleich mit `resync`-Ereignis; Herdr-Neustart (neue Instanzkennung) → `herdr_restart`; Wiederverbindung → `reconnect`; Protokoll 23 → bleibt offline; neue Pane wird abonniert; Pane geschlossen; `periodic`; nur Allowlist-Methoden auf der Leitung |
| MQTT (eingebetteter MQTTnet-Broker) | Client-ID, Benutzer, Keepalive 30, Clean Session, QoS 1, retained, Reihenfolge Discovery → herdr → local_ai → agents → online; LWT bei hartem Abbruch (TCP-Proxy mit RST) und Wiederverbinden; Neuveröffentlichung bei `homeassistant/status = online`, nichts bei `offline`; geordnetes Beenden → `offline`; ohne Snapshot keine `agents`-Nutzlast; fehlendes Passwort → kein Verbindungsversuch, kein Absturz |

### Läufe gegen echten Herdr (nur lesend bzw. eigene Test-Session)

**A. Echte Session `default`, Dry-Run, nur lesend** (`herdr-ha-bridge.exe --dry-run`, Zeiten UTC). Parallel ein unabhängiger, nur lesender Abonnent (eigene Pipe-Verbindung) als Zeitreferenz für das Herdr-Ereignis:

| Herdr-Ereignis (Referenz-Abonnent empfängt) | Bridge veröffentlicht `herdr/state/agents` | Δ |
|---|---|---|
| 12:41:46.675 Koordinator-Pane → `working` | 12:41:46.622 (`working` 1 → 2) | ≤ 0,1 s (Bridge sogar vor der Referenz) |
| 12:42:03.056 HA-Pane → `working` | 12:42:03.117 (`working` 2 → 3) | 61 ms |

Außerdem im Echtlauf belegt: Start-Reihenfolge (Discovery → `herdr offline` → Snapshot-Abgleich → `agents` → `info` mit `last_resync_reason: start`, Protokoll 22 → `herdr online`; offline-Phase 230 ms), IDs der benannten Team-Panes (`ki-leitstand-bau/koordinator`, `…/bridge`, `…/ha`, alle `id_stable: true`), Shell-Panes ohne Agent erscheinen nicht, 5-min-Neuveröffentlichung (12:32:43 → 12:37:43), Strata `bereit` mit Modell/Kontext/Warteschlange aus `/health` + `/metrics` + `strata launch`. Herdr-Aufrufe: Die Allowlist im Code lässt nur die sieben lesenden Methoden zu (Test auf der Leitung im Replay); das Herdr-Serverlog protokolliert nur beendete Abo-Streams (`request_id="bridge-…"`, `method="events.subscribe"`), andere Einträge der Bridge gibt es dort nicht. Key-Prüfung danach: echter `STRATA_API_KEY` 0 × im Log und in der Konsolenausgabe, auch der 10-Zeichen-Anfang 0 ×.

**B. Echter Herdr-Server in eigener Test-Session `bridgetest`** (Zustände per `pane.report_agent` gesetzt – nur dort):

| gesetzt (vor dem CLI-Aufruf) | `herdr/state/agents` | Δ |
|---|---|---|
| 12:34:46.382 working | 12:34:46.608 | 226 ms |
| 12:34:48.596 blocked | 12:34:48.813 (+ `agent_blocked` 48.815) | 217 ms |
| 12:34:50.775 idle | 12:34:50.921 | 146 ms |
| 12:34:52.956 working | 12:34:53.131 | 175 ms |
| 12:34:55.132 blocked | 12:34:55.341 (+ `agent_blocked`, 6,5 s nach dem ersten → nicht gedrosselt) | 209 ms |

Herdr-Neustart live (`herdr session stop bridgetest`, Neustart nach 4 s): 12:36:53.281 Abo-EOF → `herdr/bridge/herdr offline`; Socket fehlt → Backoff; 12:36:58.291 Abgleich mit `last_resync_reason: herdr_restart` (neue Instanzkennung) → `online`.

## 4. Auslegungen (keine Vertragsänderung, bitte bestätigen oder korrigieren)

1. **`value_template`**: Vertrag §8 verlangt „ohne Rückfallwert; fehlt das Feld oder ist `v` ≠ 1 → `unknown`“. Das Beispiel `{{ value_json.counts.working }}` allein erfüllt den `v`-Teil nicht. Umgesetzt: `{{ value_json.counts.working if value_json.v == 1 and value_json.counts is defined and value_json.counts.working is defined else None }}` – `None` macht HA zu `unknown`, nie `0`. Gleiches Muster für `local_ai_status` (`status`) und `agents_overview` (`total`).
2. **`json_attributes_template`** bei `sensor.agents_overview`: Attribute genau `agents`, `counts`, `truncated`, `ts` (ohne `v`).
3. **Kollision**: Der erste Agent einer Kollisionsgruppe behält seine ID und sein `id_stable` (Stufe 1/2 → `true`); nur die mit `~2`, `~3` … sind `false`.

Weitere Festlegungen im Rahmen des Vertrags: `default_entity_id` in voller Form (`sensor.agents_working`, `binary_sensor.agent_bridge_online`) – **HA-Agent bitte in 2026.10 live prüfen** (§8). Vor der ersten Strata-Abfrage wird `status: unbekannt, detail: "pending", last_check: null` gesendet (überschreibt einen alten retained `bereit`). `herdr/state/agents` wird erst nach dem ersten erfolgreichen Abgleich gesendet (nie leere Zählwerte als 0). Ereignisse ohne Broker-Verbindung verfallen (geloggt); maßgeblich ist der retained Zustand. `detail`-Werte: `pending`, `no_key`, `timeout`, `http_<code>`, `bad_json`, `metrics_unreachable`, `health_timeout`, `health_http_<code>`, `health_bad_json`, `health_unreachable`, `not_launched`, `status_timeout`, `status_failed`, `status_exit_code`, `status_bad_json`, `internal_error`.

## 5. Offene Punkte

1. **Periodischer Abgleich und „unverifiziert“**: Nach §4.2/§5.5 steht `herdr/bridge/herdr` während *jedes* Abgleichs auf `offline` – auch beim 10-min-Sicherheitsnetz. Gemessen dauert das ~200–300 ms. HA zeigt in dieser Zeit „unverifiziert“ bzw. `unavailable`. Frage an den Koordinator / HA-Agent: so lassen (HA entprellt z. B. mit `for: 5 s`) oder beim `periodic`-Abgleich ohne offline-Phase arbeiten (wäre eine Vertragsänderung)?
2. **Pane-Umbenennung ohne Ereignis** (siehe §2): neue ID bis zu 10 min verzögert. Unkritisch, solange die Team-Panes beim Start benannt werden (F-1).
3. **`strata launch --status --output json`** schreibt nach der JSON-Zeile eine Textzeile (`<name>: ready at http://…`). Die Bridge wertet nur die erste Zeile aus, die mit `{` beginnt. Hinweis für `contracts/strata-control.md` („Ergebnis“ ist nicht reines JSON).
4. `done` konnte live nicht erzeugt werden (nur Replay/Unit).
5. MQTT gegen den echten Broker: offen bis T5 (Benutzer `herdr_bridge` + ACL), Anleitung unten.
6. Autostart-Skript ist nicht ausgeführt. Ob die Registrierung ohne Admin klappt, zeigt erst der erste Lauf (das Skript meldet einen Admin-Schritt klar, falls Windows ablehnt).
7. Die Test-Session `bridgetest` (nur für Experimente) ist gestoppt und gelöscht; die Session `default` wurde nur gelesen.

## 6. Anleitung für den Koordinator

### Vorbereitung (Tobias, einmalig)

1. Mosquitto-Benutzer `herdr_bridge` + ACL (T5, Vorlage des HA-Agents).
2. Passwort in den Anmeldeinformationsspeicher (Kennwort wird abgefragt, landet nicht im Verlauf):
   `cmdkey /generic:herdr-ha-bridge/mqtt /user:herdr_bridge /pass`
3. Konfiguration: `bridge\bridge.example.yaml` nach `%APPDATA%\herdr-ha-bridge\bridge.yaml` kopieren, `<HA_TS_IP>` und `<STRATA_PORT>` ersetzen (Werte in `local/umgebung.md`).

### Testlauf ohne Autostart (empfohlen zuerst)

```powershell
cd <worktree>\bridge
dotnet build HerdrBridge.slnx
# nur lesen, kein Broker – Nachrichten mit Zeitstempel auf der Konsole:
dotnet run --project src\HerdrBridge -- --dry-run
# echter Broker, Logs zusätzlich auf der Konsole:
dotnet run --project src\HerdrBridge -- --console
```

Beenden mit **Strg+C** (geordnet: `herdr/bridge/availability = offline` retained). Optional `--config <pfad>` für eine andere Konfigurationsdatei.

Prüfen in HA bzw. mit einem MQTT-Client: `herdr/bridge/availability = online`, `herdr/bridge/herdr = online`, `herdr/state/agents`, `herdr/state/local_ai`, sechs Discovery-Topics unter `homeassistant/+/herdr_bridge/…`. LWT-Abnahme: Prozess hart beenden (Task-Manager) → `availability = offline` nach ≤ 60 s.

### Autostart

```powershell
powershell -ExecutionPolicy Bypass -File bridge\scripts\install-autostart.ps1            # registrieren
powershell -ExecutionPolicy Bypass -File bridge\scripts\install-autostart.ps1 -StartNow  # registrieren + starten
Start-ScheduledTask -TaskPath '\ki-leitstand\' -TaskName 'herdr-ha-bridge'
Stop-ScheduledTask  -TaskPath '\ki-leitstand\' -TaskName 'herdr-ha-bridge'               # hart → LWT
powershell -ExecutionPolicy Bypass -File bridge\scripts\uninstall-autostart.ps1 [-RemoveApp] [-Purge]
```

Das Skript veröffentlicht nach `%LOCALAPPDATA%\herdr-ha-bridge\app`, legt die Konfiguration aus der Vorlage an (falls fehlend), warnt bei fehlender Anmeldeinformation / fehlendem `STRATA_API_KEY` und registriert die Aufgabe `\ki-leitstand\herdr-ha-bridge` (bei Anmeldung, +30 s, interaktiv, eingeschränkte Rechte, Neustart bei Fehler 5 × 1 min, keine Laufzeitgrenze, eine Instanz). Das Konsolenfenster blendet die Bridge selbst aus, wenn sie nicht aus einem Terminal gestartet wurde. Admin ist nicht vorgesehen; lehnt Windows ab, sagt das Skript „ADMIN-SCHRITT“.

### Logs

`%LOCALAPPDATA%\herdr-ha-bridge\logs\herdr-ha-bridge.log` (JSON-Zeilen). Wichtige Meldungen: `Abgleich abgeschlossen: Grund …`, `Herdr-Abonnement beendet: events_lost`, `MQTT verbunden …`, `MQTT-Passwort fehlt …`, `Lokale KI: …`.

## 7. Nachtrag – Antworten des Koordinators umgesetzt (Vertrag v1.0.1)

Grundlage: `team/bridge-phase3-answers.md` und `contracts/mqtt-v1.md` v1.0.1 (Haupt-Repo, `main`).

- **Auslegungen 1–3** (§4 oben) sind als §13 (a)–(c) bestätigt; Code unverändert.
- **Periodischer Abgleich ohne `offline`** (§5.5): Bei `periodic` läuft das Abo weiter, `herdr/bridge/herdr` bleibt `online`. Ablauf: Snapshot → Protokoll prüfen → (nur falls eine Pane noch kein Abo hat: überlappend neu abonnieren + erneuter Snapshot) → Zustand ersetzen → zeitlich unklare Ereignisse per `pane.get` nachprüfen → `herdr/state/agents` sofort → `info` mit `last_resync_reason: periodic` → Ereignisse `source: resync`. Scheitert dabei etwas (Snapshot-Fehler, Abo-Ende), folgt der volle Ablauf mit `offline`. Protokoll ≠ 22 → wie bisher `offline` + `protocol_mismatch`. Alle anderen Gründe unverändert mit `offline`. Code: `HerdrMonitor.PeriodicResyncAsync`; gemeinsamer Teil in `SubscribeAndSnapshotAsync`/`FinishResyncAsync`.
- **Tests:** `PeriodicResync_StaysOnline_KeepsSubscription_ReplacesState` (keine Nachricht auf `herdr/bridge/herdr`, kein neues Abo, ohne Ereignis verpasster Wechsel kommt als `source: resync`, Abo liefert danach weiter) und `PeriodicResync_SnapshotFails_FallsBackToOfflineFlow` (Snapshot-Fehler → `offline` → nach Erholung `online`).
- **Strata-Textzeile:** im Vertrag nachgetragen; Verhalten unverändert. **MQTTnet 4.x** bestätigt.
- `bridge_version` bleibt `0.3.0` (Version der Bridge, nicht des Vertrags); die Vertragsversion wird nur in Kommentaren/Doku genannt (v1.0.1).
- Offene Punkte 1 und 3 aus §5 sind damit erledigt. Offen bleiben: `default_entity_id` live prüfen (HA-Agent), `done` nur per Replay/Unit getestet, Lauf gegen den echten Broker nach T5 (Koordinator), Autostart-Skript nicht ausgeführt.

```
dotnet build HerdrBridge.slnx   →   0 Warnung(en), 0 Fehler
dotnet test  HerdrBridge.slnx   →   Bestanden! Fehler: 0, erfolgreich: 153, gesamt: 153 (3 Läufe stabil)
```

## 8. Nachtrag 2 – Socket-Pfad und `state_class` (Antworten 2)

Grundlage: `team/bridge-phase3-answers-2.md`. Vorher `git merge main` (fast-forward auf `89f4fd0`).

- **Rangfolge Socket-Pfad, ausdrücklich vor implizit:** (1) `herdr.socket_path` aus `bridge.yaml`, (2) `HERDR_SOCKET_PATH`, (3) `%APPDATA%\herdr\herdr.sock`. `NamedPipeHerdrTransport.ResolveSocketPath` liefert zusätzlich die Quelle; Kommentare in `BridgeConfig.cs` und `bridge.example.yaml` angeglichen. Beim Start steht einmal im Log: `Herdr-Socket: <pfad> (Quelle: config|env|default)`. Geprüft per Dry-Run aus einer Herdr-Pane (`HERDR_SOCKET_PATH` gesetzt) mit konfiguriertem Pfad → `Quelle: config`. Die echte Session wurde dabei nicht berührt (Pfad existierte nicht), die laufende Bridge in `bridge-run` nicht angefasst.
- **Tests:** `SocketPathTests` – Konfiguration schlägt Umgebung, Umgebung bei leerer/fehlender Konfiguration, Standardpfad, Umgebungsvariablen im konfigurierten Pfad werden aufgelöst.
- **`sensor.agents_overview`:** `state_class` entfernt (Vertrag §8: `measurement` nur für die drei Zähl-Sensoren). Der Discovery-Test prüft das jetzt. Hinweis: HA übernimmt die geänderte Discovery beim nächsten Start der Bridge (retained Konfiguration wird überschrieben).

```
dotnet build HerdrBridge.slnx   →   0 Warnung(en), 0 Fehler
dotnet test  HerdrBridge.slnx   →   Bestanden! Fehler: 0, erfolgreich: 157, gesamt: 157
```
