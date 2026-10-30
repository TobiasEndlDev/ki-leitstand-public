# MQTT-Vertrag v1 – herdr-ha-bridge ↔ Home Assistant

Stand: 30.10.2026 · **v1.3** (§15 Phase 5; v1.2 = §14.7 Review; Phase 4: §14 freigegeben von Tobias am 28.10.2026; Phase 3: v1.0 freigegeben von Tobias am 28.10.2026, v1.0.1 = Klarstellungen des Koordinators, siehe §13) · Eigentümer: Koordinator · Änderungen nur durch den Koordinator, versioniert, mit Nachricht an Bridge-Entwickler und HA-Agent.

Geprüft gegen: Herdr 0.9.4-preview.2026-10-14 (Protokoll 22, `contracts/herdr-api.schema.json`), Strata 0.2.7 (`contracts/strata-control.md`), HA Core 2026.10.4 mit Mosquitto 7.1.2.

Platzhalter: `<HA_TS_IP>` = Tailscale-IP von HA. Echte Werte nur in `local/umgebung.md`.

---

## 1. Geltungsbereich

| Teil | Phase | In diesem Dokument |
|---|---|---|
| Verfügbarkeit, Zustände (Agenten, lokale KI), Ereignisse `agent_blocked`/`agent_done`, Discovery der Anzeige-Entities | **3** | **verbindlich** (§3–§8) |
| Freigaben, Kommandos, Kommando-Ergebnisse, Steuer-Entities | 4 | nur Topic-Namen reserviert (§9); Inhalt folgt in `cmd.schema.json`, `approval-v1.md` und v1.1 dieses Vertrags |
| Leitstand-Bericht, Vorschläge | 5 | nur Topic-Namen reserviert (§9) |

Niemand veröffentlicht in Phase 3 auf reservierten Topics.

---

## 2. Verbindung

| Punkt | Festlegung |
|---|---|
| Broker | Mosquitto auf HA, `<HA_TS_IP>:1883` über Tailscale. Kein TLS: Tailscale verschlüsselt den Weg (WireGuard). Kein Zugriff über das LAN |
| Benutzer Bridge | `herdr_bridge` (legt Tobias an, T5). Passwort nur im Windows-Anmeldeinformationsspeicher, nie in `bridge.yaml`, Repo oder Logs |
| Client-ID | `herdr-ha-bridge` (fest, damit eine zweite Instanz die erste verdrängt statt doppelt zu senden) |
| Keepalive | 30 s → der Broker setzt den LWT spätestens nach ca. 45 s (Abnahme: `unavailable` ≤ 60 s) |
| Clean Session | ja; Zustände werden nach jedem Verbinden komplett neu veröffentlicht |
| QoS | 1 für alles |
| Kodierung | UTF-8, JSON ohne BOM, keine Zeilenumbrüche nötig |
| Zeit | ISO 8601 in UTC mit `Z`, Sekundengenauigkeit (`2026-10-28T13:05:00Z`) |
| Versionsfeld | Jede JSON-Nutzlast hat `"v": 1`. HA wertet unbekannte höhere Versionen nicht aus (Entities → `unbekannt`) |
| Netzport am PC | Die Bridge öffnet **keinen** eingehenden Port (nur ausgehend zu MQTT). Sonst gilt die Sperr-Regel-Pflicht aus Phase 1 |

**Reihenfolge nach jedem (Wieder-)Verbinden:** LWT gesetzt → Discovery (§8) → `herdr/bridge/herdr` → `herdr/state/local_ai` → `herdr/state/agents` → zuletzt `herdr/bridge/availability = online`. So sieht HA nie „online“ mit veralteten Zuständen.

**HA-Neustart:** Die Bridge abonniert `homeassistant/status`. Bei `online` veröffentlicht sie Discovery und alle Zustände erneut.

---

## 3. Topic-Übersicht (Phase 3)

| Topic | Richtung | retained | Nutzlast | Takt |
|---|---|---|---|---|
| `herdr/bridge/availability` | Bridge → HA | ja (LWT) | `online` / `offline` (Klartext, kein JSON) | beim Verbinden; LWT bei Abbruch; `offline` beim geordneten Beenden |
| `herdr/bridge/herdr` | Bridge → HA | ja | `online` / `offline` (Klartext) – Herdr-Verbindung der Bridge | bei jeder Änderung |
| `herdr/bridge/info` | Bridge → HA | ja | JSON §4.3 (Diagnose) | beim Verbinden und bei Änderung |
| `herdr/state/agents` | Bridge → HA | ja | JSON §5 | bei Änderung, höchstens alle 250 ms (zusammengefasst), sonst alle 5 min unverändert neu |
| `herdr/state/local_ai` | Bridge → HA | ja | JSON §6 | alle 30 s und bei Änderung |
| `herdr/event/agent_blocked` | Bridge → HA | **nein** | JSON §7 | bei Übergang nach `blocked` |
| `herdr/event/agent_done` | Bridge → HA | **nein** | JSON §7 | bei Übergang nach `done` |
| `homeassistant/<komponente>/herdr_bridge/<objekt>/config` | Bridge → HA | ja | Discovery §8 | nach dem Verbinden und nach `homeassistant/status = online` |
| `homeassistant/status` | HA → Bridge | (von HA) | `online` / `offline` | – |

---

## 4. Verfügbarkeit

### 4.1 Zwei Ebenen

| Topic | `offline` bedeutet | Wirkung in HA |
|---|---|---|
| `herdr/bridge/availability` | Bridge läuft nicht, PC aus/Standby, Netz weg | **alle** Bridge-Entities `unavailable` |
| `herdr/bridge/herdr` | Bridge läuft, erreicht Herdr aber nicht verlässlich: Socket fehlt, Herdr-Server neu gestartet und noch nicht abgeglichen, Abgleich läuft, **Protokoll ≠ 22** | Agenten-Entities `unavailable`; `sensor.local_ai_status` bleibt verfügbar |

Agenten-Entities verwenden beide Topics mit `availability_mode: all`. HA zeigt „unverifiziert“, sobald eine der beiden Ebenen nicht `online` ist (P4, Kopfzeile).

### 4.2 Wann `herdr/bridge/herdr = online`

Erst wenn (1) der Socket verbunden ist, (2) `protocol` im Snapshot = 22 ist, (3) `events.subscribe` aktiv ist und (4) danach ein vollständiger `session.snapshot`-Abgleich durchlief. Während eines Neuabgleichs (§5.5) steht es auf `offline` – **außer** beim periodischen Abgleich (`periodic`), siehe §5.5.

### 4.3 `herdr/bridge/info` (nur Diagnose, keine Steuerlogik in HA)

```json
{
  "v": 1,
  "ts": "2026-10-28T13:05:00Z",
  "bridge_version": "0.3.0",
  "herdr_version": "0.9.4-preview.2026-10-14",
  "herdr_protocol": 22,
  "herdr_protocol_expected": 22,
  "last_resync": "2026-10-28T13:04:58Z",
  "last_resync_reason": "start"
}
```

`last_resync_reason`: `start` | `reconnect` | `events_lost` | `herdr_restart` | `periodic` | `protocol_mismatch`. Felder, die die Bridge nicht kennt, sind `null`, nie geraten.

---

## 5. `herdr/state/agents`

### 5.1 Nutzlast

```json
{
  "v": 1,
  "ts": "2026-10-28T13:05:00Z",
  "counts": { "working": 2, "blocked": 1, "done": 0, "idle": 1, "unknown": 0, "total": 4 },
  "truncated": false,
  "agents": [
    {
      "id": "ki-leitstand-bau/bridge",
      "id_stable": true,
      "workspace": "ki-leitstand-bau",
      "label": "bridge",
      "agent": "claude",
      "status": "working",
      "since": "2026-10-28T12:58:12Z",
      "since_exact": true,
      "seen": true,
      "title": "Phase 3: Snapshot-Abgleich"
    }
  ]
}
```

| Feld | Typ | Regel |
|---|---|---|
| `counts.*` | Ganzzahl ≥ 0 | über **alle** erkannten Agenten, auch wenn `agents` gekürzt ist. `total` = Summe |
| `truncated` | bool | `true`, wenn mehr als 50 Agenten erkannt sind; dann nur die ersten 50 nach Sortierung §5.4 |
| `agents[].id` | String | stabile ID nach §5.2 |
| `id_stable` | bool | `false`, wenn die ID aus dem Rückfall (§5.2 Stufe 3) stammt – kann sich nach Herdr-Neustart ändern |
| `workspace` | String ≤ 64 | Workspace-Label im Original (Anzeige) |
| `label` | String ≤ 64 | Pane-Label bzw. Agentenname bzw. Rückfall (Anzeige) |
| `agent` | String ≤ 32 | Agent-Art laut Herdr (`claude`, `codex` …) oder `null` |
| `status` | Enum | `idle` · `working` · `blocked` · `done` · `unknown` (unverändert von Herdr). Jeder andere Wert wird als `unknown` gemeldet |
| `since` | Zeit | letzter beobachteter Statuswechsel |
| `since_exact` | bool | `false`, wenn der Agent beim Abgleich schon in diesem Zustand war (Herdr liefert keinen Zeitpunkt; `since` = erster Abgleich) |
| `seen` | bool | `false` nur bei `done` (Herdr unterscheidet `done` = ungesehen, `idle` = gesehen) |
| `title` | String ≤ 120 oder `null` | `terminal_title_stripped`. Fremdtext: gekürzt, Steuerzeichen entfernt, nie interpretiert |

**Agent** = Pane mit von Herdr erkanntem Agenten (`agent` ≠ `null`). Panes ohne Agent (z. B. Shells im Workspace `Haushaltsbuch`) erscheinen nicht. Ein erkannter Agent mit `agent_status = unknown` erscheint als `unknown` und zählt nur unter `counts.unknown`.

### 5.2 Stabile Agent-ID

Form `<workspace>/<pane>`, beide Teile normalisiert (§5.3). Nie die Herdr-Pane-ID (`w4:p1`), die sich nach Neustarts ändert.

| Stufe | Quelle für `<pane>` | `id_stable` |
|---|---|---|
| 1 | Pane-Label (`PaneInfo.label`, gesetzt mit `herdr pane rename`) | `true` |
| 2 | Agentenname (`herdr agent rename` / `agent start <name>`) | `true` |
| 3 | Rückfall: Agent-Art + Tab-Nummer, z. B. `claude-t1` | **`false`** |

Kollision (zwei Agenten ergeben dieselbe ID): ab dem zweiten wird `~2`, `~3` … angehängt, Reihenfolge nach Tab-Nummer, dann Pane-Nummer. Solche IDs haben `id_stable: false`.

> **Befund Phase 3:** In der installierten Version haben die laufenden Panes **kein** Label. Ohne Benennung landen alle Agenten in Stufe 3. Abnahme „Herdr-Neustart → Entity-IDs unverändert“ setzt Stufe 1 oder 2 voraus (entschieden: F-1, §12).

### 5.3 Normalisierung

1. Kleinbuchstaben. 2. `ä→ae`, `ö→oe`, `ü→ue`, `ß→ss`. 3. Jedes Zeichen außer `a-z 0-9 -` → `-`. 4. Mehrfache `-` zusammenfassen, `-` am Rand entfernen. 5. Je Teil höchstens 32 Zeichen. 6. Leerer Teil → `unbenannt`.

Beispiele: `Haushaltsbuch` → `haushaltsbuch` · `ki-leitstand-bau` → `ki-leitstand-bau` · `Größe Test` → `groesse-test`.

### 5.4 Sortierung

`blocked` → `done` → `working` → `unknown` → `idle`; innerhalb gleich `since` aufsteigend (am längsten Wartende zuerst).

### 5.5 Abgleich (Snapshot)

Vollständiger Abgleich per `session.snapshot` bei: Start · Wiederverbindung zum Socket · Verlust von Ereignissen · Herdr-Server-Neustart · Protokollwechsel · zusätzlich alle 10 min (Sicherheitsnetz, `periodic`).

**Verlust von Ereignissen:** Im Schema von Protokoll 22 nicht benannt, in Phase 3 in einer Test-Session ermittelt: Liest ein Abonnent zu langsam, sendet Herdr auf dem Abo-Stream `{"id":<abo-id>,"error":{"code":"events_lost",…}}` und schließt die Verbindung. Zusätzlich gilt weiter: jeder andere Fehler und jedes Ende des Abonnements → neu abonnieren + Snapshot. Lieber zu oft abgleichen als einen Zustand verpassen.

**Umbenennungen:** `pane rename` erzeugt in Protokoll 22 kein Ereignis. Eine neue ID nach Umbenennung erscheint erst beim nächsten Abgleich (spätestens nach 10 min).

Ablauf: `herdr/bridge/herdr = offline` → neu abonnieren → Snapshot → Zustand ersetzen (nicht zusammenführen) → `herdr/state/agents` → `herdr/bridge/herdr = online`.

**Periodischer Abgleich (`periodic`):** Das Abonnement läuft weiter; Snapshot holen, Zustand ersetzen, `herdr/state/agents` veröffentlichen. `herdr/bridge/herdr` bleibt dabei `online` (kein kurzes „unverifiziert“ in HA). Scheitert der Snapshot, gilt der Ablauf oben.

---

## 6. `herdr/state/local_ai`

```json
{
  "v": 1,
  "ts": "2026-10-28T13:05:00Z",
  "status": "bereit",
  "model": "qwen3.8-flash-next-iq2_xs",
  "max_context": 65536,
  "queued": 0,
  "last_check": "2026-10-28T13:05:00Z",
  "detail": null
}
```

| Feld | Regel |
|---|---|
| `status` | `aus` · `lädt` · `bereit` · `beschäftigt` · `unbekannt` – Abbildung exakt nach `contracts/strata-control.md` („Abbildung auf `sensor.local_ai_status`“). Im Zweifel `unbekannt`, nie `bereit` |
| `model`, `max_context`, `queued` | aus `/health` bzw. `/metrics`; unbekannt → `null` (nie `0`) |
| `last_check` | Zeitpunkt der letzten Abfrage, auch wenn sie scheiterte |
| `detail` | kurzer technischer Grund bei `unbekannt` (`timeout`, `http_401`, `bad_json` …), sonst `null`. Nie Key-Teile, nie Ausgaben von `strata launch` |

Den Modus (`mode`, Aus/Bereit) gibt es erst ab Phase 4 (`select.local_ai_mode`). In v1.0 fehlt das Feld.

`binary_sensor.local_ai_online` bleibt der **unabhängige** REST-Sensor von HA (Phase 2) und kommt nicht von der Bridge.

---

## 7. Ereignisse

```json
{
  "v": 1,
  "ts": "2026-10-28T13:05:03Z",
  "id": "ki-leitstand-bau/bridge",
  "workspace": "ki-leitstand-bau",
  "label": "bridge",
  "agent": "claude",
  "status": "blocked",
  "previous": "working",
  "source": "event"
}
```

| Feld | Regel |
|---|---|
| `previous` | vorheriger Zustand oder `null` (neu erkannt) |
| `source` | `event` (aus dem Abonnement) oder `resync` (Übergang erst beim Abgleich entdeckt) |

- Ereignisse entstehen nur bei einem **Übergang**, nicht beim bloßen Neuveröffentlichen. Nach Bridge-Start: Agenten, die schon `blocked`/`done` sind, erzeugen ein Ereignis mit `previous: null`, `source: resync`.
- Kein Text aus der Pane im Ereignis (nur `title` steht im Zustand).
- Die Drosselung „höchstens eine Push je Agent pro 15 min, gruppiert“ macht **HA** (P4). Die Bridge drosselt nur technisch: dasselbe Ereignis für denselben Agenten höchstens alle 5 s.

---

## 8. Discovery (Phase 3: nur Anzeige-Entities)

Gerät (in jeder Konfiguration gleich):

```json
"device": { "identifiers": ["herdr_ha_bridge"], "name": "Agenten-Brücke", "manufacturer": "ki-leitstand", "model": "herdr-ha-bridge", "sw_version": "<bridge_version>" },
"origin": { "name": "herdr-ha-bridge", "sw_version": "<bridge_version>" }
```

| Entity-ID | Komponente / Objekt | Anzeige | Quelle | Verfügbarkeit |
|---|---|---|---|---|
| `binary_sensor.agent_bridge_online` | `binary_sensor/…/bridge_online` | Agenten-Brücke online | `herdr/bridge/availability` (`online`→on, `offline`→off); `device_class: connectivity`. **Ohne** Availability, damit sie bei Ausfall `off` zeigt statt `unavailable` | – |
| `sensor.local_ai_status` | `sensor/…/local_ai_status` | Lokale KI – Status | `herdr/state/local_ai` → `status`; `device_class: enum`, `options` = die fünf Werte | Bridge |
| `sensor.agents_working` | `sensor/…/agents_working` | Agenten arbeiten | `counts.working` | Bridge + Herdr |
| `sensor.agents_waiting` | `sensor/…/agents_waiting` | Agenten warten auf dich | `counts.blocked` | Bridge + Herdr |
| `sensor.agents_done_unseen` | `sensor/…/agents_done_unseen` | Agenten fertig (ungesehen) | `counts.done` | Bridge + Herdr |
| `sensor.agents_overview` | `sensor/…/agents_overview` | Agenten – Übersicht | Zustand = `counts.total`; Attribute über `json_attributes_topic` = gesamte Nutzlast (`agents`, `counts`, `truncated`, `ts`) | Bridge + Herdr |

Festlegungen für alle:

- `unique_id` = `herdr_bridge_<objekt>`; Entity-ID über `default_entity_id` (Nachfolger von `object_id`; **in HA 2026.10 live prüfen**, sonst melden).
- Zähl-Sensoren: `state_class: measurement`, keine Einheit, `value_template` **ohne** Rückfallwert (`{{ value_json.counts.working }}`). Fehlt das Feld oder ist `v` ≠ 1, wird der Zustand `unknown` – nie `0`.
- „Bridge + Herdr“ = `availability: [{topic: herdr/bridge/availability}, {topic: herdr/bridge/herdr}]`, `availability_mode: all`. „Bridge“ = nur das erste Topic.
- `sensor.agents_overview` und später `sensor.leitstand_report` werden im Recorder ausgeschlossen (P4).
- Keine select/button/text-Entities in Phase 3. Keine der Entities außer den in §9 des Briefings erlaubten wird an Assist exponiert; in Phase 3 betrifft das `sensor.agents_working`, `sensor.agents_waiting`, `sensor.agents_done_unseen` (Exponierung entscheidet Tobias, Standard: nicht exponieren).
- Entfernen einer Entity: leere retained Nutzlast auf ihr `config`-Topic.

---

## 9. Reserviert für spätere Phasen (in Phase 3 nicht benutzen)

| Topic | Richtung | Phase | Vertrag |
|---|---|---|---|
| `herdr/state/approvals` | Bridge → HA, retained | 4 | `approval-v1.md` |
| `herdr/event/approval_requested`, `herdr/event/approval_resolved` | Bridge → HA | 4 | `approval-v1.md` |
| `herdr/cmd/<aktion>` (`approval`, `agent_stop`, `job_run`, `leitstand_ask`, `local_ai_mode`) | HA → Bridge | 4 | `cmd.schema.json` |
| `herdr/cmd_result/<request_id>` | Bridge → HA | 4 | `cmd.schema.json` |
| `herdr/state/leitstand`, `herdr/event/proposal` | Bridge → HA | 5 | `leitstand-outbox.schema.json` + v1.2 |
| `herdr/state/local_ai` → Feld `mode` | Bridge → HA | 4 | v1.1 |

---

## 10. Rechte (Vorlage für die Mosquitto-ACL, T5)

| Benutzer | schreibt | liest |
|---|---|---|
| `herdr_bridge` | `herdr/bridge/#`, `herdr/state/#`, `herdr/event/#`, `herdr/cmd_result/#`, `homeassistant/+/herdr_bridge/#` | `homeassistant/status`, ab Phase 4 `herdr/cmd/#` |
| Benutzer der HA-MQTT-Integration | `herdr/cmd/#` (ab Phase 4) | `herdr/#`, `homeassistant/#` |
| alle anderen | nichts unter `herdr/#` | nichts unter `herdr/#` |

Den Benutzernamen der HA-Integration und die bestehenden Rechte (Discovery anderer Geräte, HASS.Agent) ermittelt der HA-Agent, bevor die Vorlage fertig wird. Die ACL darf bestehende MQTT-Geräte nicht aussperren.

---

## 11. Was dieser Vertrag nicht abdeckt (blinde Flecken)

- „seit“ ist nach einem Bridge-Neustart nur der Zeitpunkt des Abgleichs (`since_exact: false`). Herdr liefert keine Zeitstempel.
- Ohne Pane-Label oder Agentennamen sind IDs nicht neustartfest (`id_stable: false`).
- `done` heißt „fertig, ungesehen“, nicht „erfolgreich“. Wird der Agent in einer Herdr-Oberfläche angesehen, wechselt er zu `idle`.
- Herdr erkennt Zustände teils heuristisch. `unknown` heißt „unklar“, nicht „ruhig“.
- Agenten außerhalb von Herdr erscheinen nicht.
- `title` ist fremder Text aus dem Terminal und kann irreführen. Er ist nur Anzeige.

---

## 12. Entscheidungen von Tobias (28.10.2026)

| # | Frage | Entscheidung |
|---|---|---|
| F-1 | Agenten-IDs: Sollen Panes künftig benannt werden? | **Ja**: Der Koordinator benennt die Team-Panes beim Start (`bridge`, `ha`, `review`). Für deine eigenen Workspaces genügt `herdr pane rename` einmalig; sonst Rückfall mit `id_stable: false` |
| F-2 | Sollen alle Workspaces erscheinen, auch `ki-setup` und `ki-leitstand-bau`? | **Ja**, alle. Ausschlüsse später per `bridge.yaml` möglich |
| F-3 | MQTT über Tailscale auf Port 1883 ohne TLS? | **Ja**, Tailscale verschlüsselt. TLS (8883) wäre mehr Aufwand ohne Sicherheitsgewinn auf diesem Weg |

---

## 13. Änderungen

| Version | Datum | Änderung | Wirkung |
|---|---|---|---|
| 1.0 | 28.10.2026 | erste Fassung, von Tobias freigegeben | – |
| 1.2 | 28.10.2026 | §14.7: Nonce nur im Ereignis, Job-Katalog außerhalb des Repos mit festen Listen, Freigabe-Zeile keine Grenze, pane_id im Ereignis | Bridge + HA |
| 1.1.1 | 28.10.2026 | §14.6: Hochrisiko-Hinweis mit approval_id + Auflösung, resolved mit Agent/Werkzeug, Attribute für Jobs und Bridge-Info, ts-Format, `ruht` in options | Bridge + HA |
| 1.1 | 28.10.2026 | §14: Freigaben, Kommandos, Jobs, Steuer-Entities, Status `ruht`, `mode`, `clock_skew_s`, ACL-Ergänzung, erweiterte Herdr-Allowlist | Bridge + HA: Phase 4 |
| 1.0.1 | 28.10.2026 | §4.2/§5.5: periodischer Abgleich ohne `offline`; §5.5: `events_lost`-Signal und fehlendes Umbenennungs-Ereignis dokumentiert; §13 Auslegungen: (a) `value_template` ergibt bei `v` ≠ 1 oder fehlendem Feld `None` → HA `unknown`; (b) bei ID-Kollision behält der erste Agent `id_stable`, nur `~2`, `~3` … bekommen `false`; (c) Attribute von `sensor.agents_overview` = genau `agents`, `counts`, `truncated`, `ts` | Bridge: periodischen Abgleich anpassen. HA: keine Änderung nötig |

---

## 14. Erweiterung v1.1 (Phase 4)

Freigegeben am 28.10.2026 (F-4 bis F-8). Kommandos: `contracts/cmd.schema.json`. Freigabe-Ablauf: `contracts/approval-v1.md`.

### 14.1 Neue Topics

| Topic | Richtung | retained | Inhalt |
|---|---|---|---|
| `herdr/state/approvals` | Bridge → HA | ja | `{"v":1,"ts":…,"count":n,"approvals":[{approval_id, nonce, id (Agent-ID), workspace, label, tool, summary, created_at, expires_at}]}` – nur offene, nicht-hochriskante Freigaben, höchstens 10 |
| `herdr/event/approval_requested` | Bridge → HA | nein | ein Eintrag wie oben plus `risk: "normal"` **oder** ein Hinweis `risk: "high"` **ohne** `nonce` (nur Anzeige „Wartet am Terminal“) |
| `herdr/event/approval_resolved` | Bridge → HA | nein | `{v, ts, approval_id, outcome: allowed\|denied\|expired\|cancelled}` – HA räumt damit den Push ab |
| `herdr/cmd/<aktion>` | HA → Bridge | **nein** | Schema `cmd.schema.json`; `<aktion>` ∈ `approval`, `agent_stop`, `job_run`, `leitstand_ask`, `local_ai_mode`. Retained-Kommandos verwirft die Bridge (`schema`) |
| `herdr/cmd_result/<request_id>` | Bridge → HA | nein | `$defs.cmd_result` in `cmd.schema.json` |
| `herdr/state/jobs` | Bridge → HA | ja | `{"v":1,"jobs":[{id, title, risk, available, reason}]}` – `available: false` mit `reason: job_precondition`, solange `requires` nicht erfüllt ist |

### 14.2 Änderungen an bestehenden Nutzlasten

- `herdr/state/local_ai`: neues Feld **`mode`** (`aus` \| `bereit` \| `null`). Neuer Status **`ruht`**: `/health` erreichbar, `running[].state = ready`, aber `loaded = false` (Strata hat das Modell im Leerlauf entladen, die erste Anfrage lädt neu, gemessen ~23 s). `lädt` bleibt für „Start läuft“ (`running[].state` ≠ `ready`).
- `herdr/bridge/info`: neues Feld **`clock_skew_s`** = Bridge-Uhr minus Zeitstempel der letzten HA-Kommandos bzw. von `homeassistant/status`, gerundet. Ist der Betrag > 30 s, schreibt die Bridge eine Warnung ins Log und HA zeigt einen Hinweis (Phase-3-Befund PC-Uhr).

### 14.3 Neue Entities (Discovery)

| Entity-ID | Komponente | Anzeige | Funktion |
|---|---|---|---|
| `sensor.agents_pending_approvals` | sensor | Offene Freigaben | Zustand = `count`, Attribute = `approvals` (Recorder-Ausschluss) |
| `select.agents_target` | select | Agent wählen | Optionen = aktuelle Agent-IDs; nur UI-Auswahl: `command_topic: herdr/ui/agents_target`, `optimistic: true`, `retain: false` – kein Kommando |
| `button.agents_stop` | button | Agent stoppen | `command_topic: herdr/cmd/agent_stop`, `command_template` baut das JSON aus `select.agents_target`, `utcnow()` und einer ID aus Zeitstempel |
| `select.agents_job` | select | Auftrag wählen | Optionen = `title` aus `herdr/state/jobs`; nur UI-Auswahl wie oben (`herdr/ui/agents_job`) |
| `button.agents_job_run` | button | Auftrag starten | `command_topic: herdr/cmd/job_run`; Dashboard zeigt vorher einen Bestätigungsdialog (`risk: low`) |
| `select.local_ai_mode` | select | Lokale KI – Modus | Optionen `Aus`/`Bereit`; `command_topic: herdr/cmd/local_ai_mode` mit `command_template`; Zustand aus `herdr/state/local_ai` → `mode` |

Alle neuen Entities: Verfügbarkeit wie die Agenten-Entities (Bridge + Herdr), bei `select.local_ai_mode` nur Bridge. **Nie an Assist exponieren** (§9 Briefing). Die Bridge veröffentlicht die Discovery neu, wenn sich Agenten- oder Job-Optionen ändern. Ein Select, dessen gewählte Option verschwindet, sendet nichts. Der Button schickt dann eine ID, die die Bridge mit `unknown_target` ablehnt.

### 14.4 ACL-Ergänzung (Vorlage für Tobias)

```
user herdr_bridge
topic read herdr/cmd/#
# (Rest wie Phase 3)

user homeassistant
topic write herdr/cmd/#
topic write herdr/ui/#
```
Restrisiko unverändert: Der interne Benutzer `homeassistant` ist Superuser (P8).

### 14.5 Herdr-Methoden der Bridge ab Phase 4 (Allowlist im Code, erweitert)

Zusätzlich zu den sieben lesenden Methoden: `agent.read` (nur `source: visible`, ≤ 40 Zeilen, nur zur Erkennung des Vertrauensdialogs vor dem Job-Prompt, approval-v1 §10.1), `agent.send_keys` (nur Taste `esc`, nur für `agent_stop`), `agent.prompt` (nur Prompt-Text aus `jobs.yaml`), `pane.split` (nur im `target`-Workspace eines Jobs, `--no-focus`), `agent.start` (nur `kind` aus `jobs.yaml`, mit `agent_name`). Alles andere wirft weiterhin. `workspace.create`, `pane.close`, `agent.rename`, `pane.send_text` u. a. bleiben verboten.

### 14.6 Nachtrag v1.1.1 (Rückfragen HA-Agent Q-1 bis Q-5, 28.10.2026)

1. **`herdr/event/approval_requested` mit `risk: "high"`** trägt eine `approval_id` (ohne `nonce`). Die Bridge veröffentlicht dazu `approval_resolved` mit `outcome: "terminal"`, sobald der Agent den Zustand `blocked` verlässt (Entscheidung am Terminal, Herdr-Ereignis), spätestens nach 30 min mit `outcome: "expired"`. Hochrisiko-Hinweise stehen nicht in `herdr/state/approvals`.
2. **`herdr/event/approval_resolved`** enthält zusätzlich `id`, `workspace`, `label`, `tool`, `risk` (für Logbuch und Aufräumen). Neue `outcome`-Werte: `allowed`, `denied`, `expired`, `cancelled`, `terminal`.
3. **Attribute statt eigener Sensoren:** `select.agents_job` erhält `json_attributes_topic: herdr/state/jobs` (Attribut `jobs` mit `id`, `title`, `risk`, `available`, `reason`). `binary_sensor.agent_bridge_online` erhält `json_attributes_topic: herdr/bridge/info` (u. a. `clock_skew_s`, `last_resync_reason`, Versionen). Beide ohne Wirkung auf den Zustand.
4. **`ts` von HA:** Die Bridge akzeptiert jedes ISO-8601-Datum mit Zeitzone bis 40 Zeichen, z. B. `2026-10-28T17:16:20.089541+00:00` (Mikrosekunden, `+00:00`).
5. **`ruht`** gehört in `options` von `sensor.local_ai_status` (`device_class: enum`), sonst verwirft HA den Zustand.

### 14.7 Änderung v1.2 (Review Phase 4, freigegeben 28.10.2026)

1. `herdr/state/approvals` und damit `sensor.agents_pending_approvals` enthalten **keine `nonce`** mehr (approval-v1 §11.1). Die `nonce` steht nur in `herdr/event/approval_requested`.
2. **Job-Katalog** (M-2): Die Bridge liest `jobs.yaml` aus `%APPDATA%\herdr-ha-bridge\jobs.yaml` (außerhalb jedes Agenten-Arbeitsordners). Tobias bzw. der Koordinator kopiert ihn nach Durchsicht aus dem Repo. `kind` nur `claude`; `permission_mode` nur `auto`, `default` oder `plan`. Alles andere wird beim Laden abgelehnt (Job nicht verfügbar, Log-Warnung). Die Datei wird nicht mehr automatisch neu geladen; Änderungen wirken nach einem Neustart der Bridge.
3. Die Freigabe-Zeile (`requires`/`marker`) bleibt als Schutz gegen versehentliches Starten. Sie ist **keine Sicherheitsgrenze**: Ein Agent kann sie selbst schreiben. Die Sicherheitsgrenze ist Tobias' Tippen auf „Auftrag starten“ mit Bestätigungsdialog (zusammen mit der Ask-Regel aus approval-v1 §11.1).
4. N-1: Die Bridge prüft beim `pane.split` zusätzlich, dass `workspace_id` zum Workspace gehört, den sie für diesen Job aufgelöst hat. N-4: `approval_requested` enthält zusätzlich `pane_id` (Herdr-Pane-ID); HA zeigt sie klein im Push.

## 15. Erweiterung v1.3 (Phase 5 – Leitstand)

Freigegeben am 30.10.2026 (F-9 bis F-12). Vorschläge: `contracts/leitstand-outbox.schema.json`. Freigabe der Vorschläge: approval-v1 §12. Machbarkeit am 30.10.2026 geprüft: Claude Code 2.1.292 gegen Strata (`/v1/messages`, Qwen IQ2_XS 64K) ruft Werkzeuge echt auf und schreibt Bericht und Outbox (66 s für einen Lagebericht).

### 15.1 Leitstand-Sitzung

- Herdr-Workspace-Label `leitstand`, Pane-Label `leitstand` → Agent-ID `leitstand/leitstand`. Arbeitsordner `ki-leitstand/leitstand` (Bridge-Konfiguration `leitstand.dir`, kein fest eingebauter Pfad).
- Start nur durch Tobias mit `leitstand/start-leitstand.ps1` (F-12). Die Bridge startet, stoppt und schließt die Sitzung nie.
- Der Leitstand erscheint wie jeder Agent in `herdr/state/agents`. Er löst selbst **keine** Auslöser aus (§15.4) und ist kein Ziel für `prompt_agent`, `agent_stop` oder Jobs.

### 15.2 Neue und geänderte Topics

| Topic | Richtung | retained | Inhalt |
|---|---|---|---|
| `herdr/state/leitstand` | Bridge → HA | ja | `{v:1, ts, status, report_ts, summary, details_path, last_question, last_answer, answer_ts, pending}` (siehe unten) |
| `herdr/event/leitstand_answer` | Bridge → HA | nein | `{v:1, ts, request_id, question, text}` – HA schickt die Antwort als Push |
| `herdr/event/approval_requested` | Bridge → HA | nein | zusätzlich für Vorschläge, siehe approval-v1 §12 (`source: "leitstand"`) |
| `herdr/cmd/leitstand_ask` | HA → Bridge | nein | ab jetzt aktiv (vorher `not_enabled`), Schema unverändert |

`herdr/state/leitstand`:
- `status`: `aus` (Modus „Aus“, F-10) · `nicht_verbunden` (kein Agent `leitstand/leitstand` in Herdr) · `bereit` (Agent idle/done, Strata `bereit`/`ruht`) · `arbeitet` (Agent working) · `wartet_auf_ki` (Auslöser liegt vor, Strata `beschäftigt` oder `lädt`) · `unbekannt`.
- `report_ts`, `summary`, `details_path`: neuester Bericht aus `reports/`. `summary` = Abschnitt „Kurzfassung“ (erste Absätze bis zur nächsten Überschrift), gekürzt auf 600 Zeichen, Steuerzeichen entfernt. `details_path` relativ zum Leitstand-Ordner.
- `last_question`, `last_answer` (≤ 1000 Zeichen), `answer_ts`: letzte Frage und Antwort.
- `pending`: Liste der offenen Auslöser-Arten (`ereignis`, `lage`, `frage`), höchstens drei Einträge.
- Entities (Discovery): `sensor.leitstand_report` (Zustand = `report_ts` als `timestamp`, Attribute `summary`, `details_path`, `status`, `last_question`, `last_answer`, `answer_ts`; Recorder-Ausschluss), `text.leitstand_question` (nur UI, `command_topic: herdr/ui/leitstand_question`, max 255, siehe §15.8), `button.leitstand_ask` (`command_topic: herdr/cmd/leitstand_ask`, `command_template` mit Frage, `utcnow()` und ID). Nie an Assist exponieren.

### 15.3 Outbox (Vorschläge)

Die Bridge überwacht `outbox/*.json` (Dateisystem-Ereignis plus Abgleich alle 30 s). Je Datei:
1. Größe ≤ 4 KB, UTF-8, Dateiname = `id`. Schema-Prüfung. Zusatzregeln:
   - `prompt_agent`: `target` ist eine bekannte Agent-ID, nicht `leitstand/leitstand`. `text` ist eine Zeile oder mehrere Zeilen ohne Steuerzeichen außer `\n`.
   - `run_job`: `target` ist eine Job-id aus dem geladenen Katalog.
   - `route: cloud` mit `data_class: rot` → ablehnen (schon im Schema).
   - Höchstens 3 offene Vorschläge; weitere werden mit `too_many` abgelehnt. Gleiche `id` zweimal → `duplicate`.
2. Gültig → `prompt_agent`/`run_job` als Freigabe-Anfrage (approval-v1 §12), `note` nur als Ereignis und im Bericht-Sensor (kein Push mit Aktionen).
3. Danach verschiebt die Bridge die Datei nach `outbox/.done/` bzw. `outbox/.rejected/` (mit Grund im Audit). Die Bridge führt **nie** eine Datei aus, ohne dass Tobias im Push „Einmal erlauben“ getippt hat.

### 15.4 Auslöser (Bridge → Leitstand)

Nur wenn `local_ai.mode = bereit` (F-10) und der Agent `leitstand/leitstand` existiert. Gesendet per `agent.prompt` an den Leitstand, nur wenn er `idle` oder `done` ist und Strata `bereit` oder `ruht` meldet. Sonst bleibt der Auslöser offen (`pending`). Gleichartige Auslöser werden zusammengefasst (je Art höchstens einer offen; Ereignisse werden zu einer Nachricht vereint).

| Art | Wann | Text (feste Vorlage der Bridge) |
|---|---|---|
| `ereignis` | ein Agent ist > 2 min `blocked` ohne offene Freigabe-Anfrage, oder wechselt zu `done` | `[EREIGNIS] <agent-id> wartet seit <n> min` bzw. `… ist fertig` |
| `lage` | alle 30 min, solange ≥ 1 Agent (außer dem Leitstand) `working` ist | `[LAGE]` |
| `frage` | `herdr/cmd/leitstand_ask` | `[FRAGE <request_id>] <question>` (Frage auf eine Zeile gebracht) |

An jede Nachricht hängt die Bridge den aktuellen Stand an: `Stand <ts UTC>:` und je Agent eine Zeile `<agent-id> · <status> · seit <since>`. **Dieser Stand ist maßgeblich**. Bildschirminhalte können alt sein (Befund Machbarkeitstest: der Leitstand hielt alten Pane-Text für aktuell).

Ein `frage`-Auslöser wird nach 10 min ohne `answers/<request_id>.md` mit `last_answer = "Keine Antwort (Zeitlimit)"` beendet.

### 15.5 Herdr-Methoden (Allowlist erweitert)

`agent.prompt` zusätzlich (a) an `leitstand/leitstand`, nur mit den Vorlagen aus §15.4, und (b) an das Ziel eines freigegebenen `prompt_agent`-Vorschlags, nur mit genau dem freigegebenen `text`. Das Ziel muss beim Ausführen `idle` oder `done` sein, sonst `cmd_result` `rejected` mit `target_busy`. Ein freigegebener `run_job` läuft wie `job_run` (§14, gleiche Prüfungen). Weitere Methoden kommen nicht dazu.

### 15.6 Audit

Neue Ereignisse: `proposal_received`, `proposal_rejected` (mit Grund), `proposal_executed`, `trigger_sent` (Art, ohne Text), `answer_published`. Fragen und Antworten stehen **nicht** im Audit (nur `request_id` und Länge).

### 15.7 Nachtrag v1.3.1 (Rückfrage HA-Agent E-1, 30.10.2026)

Notizen (`type: note`) stehen in `herdr/state/leitstand` im Feld **`notes`**: Liste `{ts, id, text}` (Text ≤ 500, Steuerzeichen entfernt), höchstens 3, neueste zuerst. Ältere fallen heraus. Es gibt kein eigenes Ereignis-Topic (`herdr/event/proposal` aus §9 entfällt). `sensor.leitstand_report` bekommt `notes` als Attribut.

### 15.8 Nachtrag v1.3.2 (Befund HA-Agent, 30.10.2026)

HA erlaubt bei `text`-Entities höchstens `max: 255`. `text.leitstand_question` hat deshalb `max: 255`. Das Kommando `leitstand_ask` akzeptiert weiter bis 500 Zeichen (Schema unverändert), über das Dashboard kommen höchstens 255.

### 15.9 Nachtrag v1.3.3 (Review Phase 5, `review/phase5.md`, 30.10.2026)

1. **M-1:** `prompt_agent`-`text` höchstens **200 Zeichen** (Schema v1.1 und Bridge-Prüfung). Tobias sieht im Push damit den ganzen freigegebenen Text.
2. **N-1:** Die Bridge speichert beim Anlegen eines Vorschlags die Herdr-`pane_id` des Ziels. Weicht sie beim Ausführen ab (Agent geschlossen, neue Pane mit gleichem Label), lehnt sie mit `target_not_running` ab.
3. **N-2:** Outbox-Einträge, die ein Reparse-Point (Link) sind, werden mit `schema` abgelehnt. Gelesen werden höchstens 4 KB + 1 Byte.
4. **N-3:** Die Bridge verschiebt eine gültige Datei **zuerst** nach `.done/` und legt erst danach die Freigabe an. Scheitert das Verschieben, entsteht keine Freigabe.
5. **N-4:** Der Leitstand startet mit `--setting-sources project`. Benutzer- und lokale Einstellungen gelten dort also nicht. `outbox/.done/` und `outbox/.rejected/` sind für ihn gesperrt.
