# Strata – Steuerung und Status für die Bridge (v1)

Stand: 28.10.2026, Phase 1 · geprüft gegen **Strata 0.2.7** (Terminal/Control-Build 0.1.52, Engine 0.1.52 cuda13). Nach jedem Strata-Update neu prüfen.

Platzhalter: `<STRATA_PORT>` = Port, `<PC_TS_IP>` = Tailscale-IP des PCs. Echte Werte nur in `local/umgebung.md`.

## Preset

| Name | Modell | Kontext | Bilder | Zugriff | Key |
|---|---|---|---|---|---|
| `IQ2_XS 64K` | `qwen3.8-flash-next-iq2_xs` | 65.536 | aus | `tailscale` (bindet `0.0.0.0`, Absicherung über die Windows-Firewall, nur HA-IP) | aus `STRATA_API_KEY`; Strata legt ihn zusätzlich im Preset und in der Startkonfiguration ab |

Rückfall-Preset (nicht für den Betrieb): `IQ3_S 32K` (Modell `qwen3.8-flash-next-iq3_s`, nur lokal, ohne Key).

## Befehle (Prozessaufruf immer mit Argument-Array, nie als Shell-String)

| Aktion | Befehl | Ergebnis |
|---|---|---|
| Status | `strata launch --status --output json` | `{"schema_version":1,"ok":true,"running":[{"name":"iq2_xs-64k","state":"ready",...}]}`; läuft nichts: `running: []` (Text: ``Nothing from `strata launch` is running.``) |
| Start | `strata launch --preset "IQ2_XS 64K" --yes --no-tui` | lädt in ca. 15 s (warm), kehrt nach „Strata is serving." zurück; Exit 0 |
| Stopp | `strata launch --stop --preset "IQ2_XS 64K"` | entlädt Modell, gibt RAM/VRAM frei |

Hinweise:

- `strata launch --status --output json` gibt nach der JSON-Zeile noch eine Textzeile aus (beobachtet Phase 3). Nur die erste Zeile, die mit `{` beginnt, als JSON lesen.
- Ausgaben von `strata launch` enthalten den **Anfang des Keys** (`API key <10 Zeichen>••••`) und die Tailscale-Adresse. Die Bridge loggt diese Ausgaben **nicht** bzw. nur gefiltert.
- Nach Key-Wechsel einmal mit `--api-key-env STRATA_API_KEY --save-preset "IQ2_XS 64K" --restart` starten (die Umgebungsvariable vorher aus der Benutzerumgebung in den Prozess übernehmen), sonst bleibt der alte Key im Preset.
- `strata` liegt als `strata.cmd` im User-PATH (`%LOCALAPPDATA%\Strata\terminal\current\bin`). Die Bridge ruft es über den vollen Pfad auf.

## HTTP-Endpunkte (`http://127.0.0.1:<STRATA_PORT>`)

| Endpunkt | Key nötig | Nutzen |
|---|---|---|
| `GET /health` | nein | `{"status":"ok","loaded":true,"model":...,"max_context":65536,"api_key":true,...}` – erreichbar/geladen |
| `GET /v1/models` | ja | Modell-ID; für HAs REST-Sensor `binary_sensor.local_ai_online` |
| `GET /metrics` | ja (Key oder Telemetrie-Key) | JSON; **`live.state`** (`idle` …) und **`live.queued`** → beschäftigt/frei; `engine.model`, `hardware.*` |
| `POST /v1/chat/completions` | ja | OpenAI-kompatibel (HA llama.cpp-Integration) |
| `POST /v1/messages` | ja | Anthropic-kompatibel (Leitstand über Claude Code) |
| `GET /` | nein | lokaler Web-Chat (HTML); Anfragen daraus gehen über `/v1` und brauchen den Key |

Key-Header: `Authorization: Bearer <key>` oder `x-api-key: <key>`. Falscher/fehlender Key → HTTP 401.

## Abbildung auf `sensor.local_ai_status`

| Bedingung | Status |
|---|---|
| `/health` nicht erreichbar und `running: []` | `aus` |
| `running[].state` ≠ `ready` oder `/health.loaded` = false | `lädt` |
| `live.state` = `idle` und `live.queued` = 0 | `bereit` |
| `live.state` ≠ `idle` oder `live.queued` > 0 | `beschäftigt` |
| Abfrage scheitert anders (Timeout, 401, unerwartetes JSON) | `unbekannt` – nie `bereit` |

Beobachtete Werte (Phase 1, 32K-Anfrage, Abfrage alle 250 ms): `idle` (Phase leer) → `reading` (Phase `reading the prompt`) → `generating` (Phase `thinking`, später Antwort) → `idle`. Jeder Wert außer `idle` zählt als beschäftigt; unbekannte neue Werte ebenfalls.
