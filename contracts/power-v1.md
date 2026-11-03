# Vertrag power-v1: Bereitschaft von PC und lokaler KI (HA ↔ Bridge)

Version 1.2 · Stand: 03.11.2026 · Projekt `briefing-workflow`, Phase 1 · Grundlage: Briefing D15/D7 neu, Ä1–Ä3 (`workflow/projects/briefing-workflow/briefing-aenderungen.md`, freigegeben 03.11.2026) · Änderungen nur durch den Koordinator, versioniert

Ergänzt `contracts/mqtt-v1.md` (Verbindung, Verfügbarkeit, Discovery-Regeln gelten unverändert) und `contracts/cmd.schema.json` (neue Aktion `power_hold`).

## 1. Grundsatz

- **HA entscheidet, ob der PC schlafen darf** (Regel aus Tobias' Einstellungen und der Uhrzeit, §3).
- **Die Bridge entscheidet, ob gerade Ruhe ist** (§5) und führt den Standby aus (§6).
- Tobias' Einstellungen werden von keiner Automation und keiner Bridge-Funktion geschrieben.
- Im Zweifel bleibt der PC **wach**: fehlende, ungültige oder unlesbare Regel → `wach_halten`.

## 2. Topics

| Topic | Richtung | retained | Inhalt |
|---|---|---|---|
| `herdr/config/power` | HA → Bridge | **ja** | Regel §3 |
| `herdr/state/power` | Bridge → HA | ja | Zustand §4 |
| `herdr/cmd/power_hold` | HA → Bridge | nein | Kommando nach `cmd.schema.json` (§7) |

ACL: `herdr_bridge` bekommt **nur** `topic read herdr/config/#` dazu (schreibt `herdr/state/#` schon). Kein anderer Benutzer außer HA schreibt `herdr/config/#`.

## 3. Regel `herdr/config/power` (HA → Bridge)

```json
{"v":1,"policy":"schlafen_erlaubt","idle_min":30,"gruende":["leerlauf"],"ts":"2026-11-03T10:00:00Z"}
```

| Feld | Regel |
|---|---|
| `v` | genau `1` |
| `policy` | `wach_halten` \| `schlafen_erlaubt` |
| `idle_min` | Ganzzahl 10–240 |
| `gruende` | Array, 1–4 Einträge, je einer von `ki_immer`, `ki_zeitplan`, `pc_immer`, `pc_zeitplan`, `leerlauf`, `unlesbar` (v1.1; nur mit `wach_halten` gültig); keine Dubletten |
| `ts` | ISO-8601 UTC, höchstens 5 min in der Zukunft |
| sonst | keine weiteren Felder; Nutzlast ≤ 512 Byte |

Die Bridge prüft genau das. Ungültig → letzte gültige Regel wird **verworfen**, es gilt `wach_halten`, `regel` in §4 = `ungueltig`, Audit-Eintrag `power_policy_rejected` (Grund-Code, kein Inhalt). Noch nie empfangen → `regel` = `fehlt`, `wach_halten`. Die Regel hat **keine** weitere Wirkung als „Standby erlaubt oder nicht“ und die Leerlaufdauer.

HA veröffentlicht die Regel bei jeder Zustandsänderung von `sensor.pc_power_policy` und beim HA-Start: Zustand (JSON) übernehmen, `ki_braucht_pc` entfernen, `v` und `ts` ergänzen, sonst nichts ändern.

### 3.1 Berechnung in HA (`sensor.pc_power_policy`)

Eingaben (Tobias' Einstellungen, Entity-IDs fest): `input_select.local_ai_readiness` (Aus · Wenn PC an · Nach Zeitplan · Immer bereit), `schedule.local_ai_hours`, `input_select.pc_power_mode` (Immer an · Schlafen nach Leerlauf · Nach Zeitplan), `input_number.pc_idle_minutes`, `schedule.pc_active_hours`, `input_boolean.pc_wake_on_schedule`.

| Bedingung | Grund |
|---|---|
| KI = Immer bereit | `ki_immer` |
| KI = Nach Zeitplan und `schedule.local_ai_hours` = on | `ki_zeitplan` |
| PC = Immer an | `pc_immer` |
| PC = Nach Zeitplan und `schedule.pc_active_hours` = on | `pc_zeitplan` |

Mindestens ein Grund → `wach_halten` mit allen zutreffenden Gründen. Keiner → `schlafen_erlaubt`, `gruende: ["leerlauf"]`. Unbekannte/unavailable Eingaben → `wach_halten`, Hinweis „Einstellung nicht lesbar“.

**Form (v1.1, ohne YAML):** `sensor.pc_power_policy` ist ein UI-Vorlagen-Helfer. Sein **Zustand** ist die kompakte Regel als JSON (≤ 255 Zeichen), z. B. `{"policy":"wach_halten","idle_min":30,"gruende":["ki_immer"],"ki_braucht_pc":true}`. Das ist die **einzige** Stelle mit Regel-Logik. Bei unlesbaren/unavailable Eingaben: `{"policy":"wach_halten","idle_min":30,"gruende":["unlesbar"],"ki_braucht_pc":false}`; das wird normal veröffentlicht (sicherer Zustand).

**Hinweise** (Klartext nach Ä1, Tabelle „Hinweise“) sind drei Anzeige-Sensoren als UI-Helfer, Zustand = Text oder leer: `sensor.local_ai_readiness_hint`, `sensor.pc_power_mode_hint`, `sensor.pc_active_hours_hint`. Sie lesen nur `sensor.pc_power_policy` und die Einstellungen und enthalten **keine** eigene Regel-Logik (nur Textauswahl).

## 4. Zustand `herdr/state/power` (Bridge → HA)

```json
{"v":1,"status":"leerlauf","leerlauf_s":720,"idle_min":30,"standby_um":null,
 "blocker":[],"regel":"ok","regel_gruende":["leerlauf"],"hold_bis":null,
 "selbstpruefung":{"nic_wecken":"ok","ruhezustand_aus":"ok","windows_standby_nie":"ok","anmeldung_nach_reaktivierung":"unbekannt"},
 "sperre_nachgeholt":false,"ts":"…"}
```

| Feld | Werte |
|---|---|
| `status` | `wach_regel` (Regel `wach_halten`) · `aktiv` (Regel erlaubt, aber Blocker) · `leerlauf` · `standby_angekuendigt` · `standby` (unmittelbar vor dem Einschlafen) · `aus` (Funktion abgeschaltet, `power.enabled: false`) · `unbekannt` |
| `leerlauf_s` | Sekunden seit dem letzten Blocker (§5); `null` bei `wach_regel`/`aus`/`unbekannt` |
| `standby_um` | ISO-Zeit, nur bei `standby_angekuendigt` |
| `blocker` | Liste aus `eingabe`, `agent:<n>` (Anzahl working/blocked; `agent:unbekannt`, wenn Herdr nicht abgeglichen ist), `freigabe_offen`, `ki_anfrage`, `hold`; reserviert (noch nicht liefern): `koordinator`, `fortsetzung` |
| `regel` | `ok` · `fehlt` · `ungueltig` |
| `hold_bis` | ISO-Zeit oder `null` |
| `selbstpruefung.*` | `ok` · `warnung` · `unbekannt` (§8) |
| `sperre_nachgeholt` | `true`, wenn die Bridge nach dem Start gesperrt hat (§9), bis zum nächsten Bridge-Start |

Veröffentlicht bei jeder Statusänderung und alle 60 s. Discovery: `sensor.pc_standby_status` (Anzeige „PC – Standby-Status“, `device_class: enum`, Optionen = `status`-Werte, Attribute aus dem JSON), Verfügbarkeit wie `sensor.local_ai_status` (nur Bridge). Nie an Assist exponieren.

## 5. Ruhe (Blocker)

Ein Blocker ist aktiv, wenn:

| Blocker | Bedingung |
|---|---|
| `eingabe` | letzte Tastatur-/Mauseingabe in der Sitzung < 60 s (`GetLastInputInfo`) |
| `agent:<n>` | mindestens ein Agent `working` oder `blocked`, **ohne** den Leitstand-Agenten |
| `freigabe_offen` | mindestens eine offene Freigabe im Freigabe-Speicher |
| `ki_anfrage` | Strata `beschäftigt` bei einer der letzten Abfragen **oder** eine bestehende TCP-Verbindung auf den Whisper-Port (`power.whisper_port`, lokale Endpunkte, Zustand Established), jeweils innerhalb der letzten `power.ki_nachlauf_min` (Standard 5) |
| `hold` | `hold_bis` liegt in der Zukunft |

`leerlauf_s` zählt ab dem Ende des letzten aktiven Blockers. Leitstand-Prüfungen und die Bridge selbst zählen nicht als Arbeit. Fehlt eine Quelle (Herdr weg, Strata-Status unbekannt), gilt sie als **Blocker** (`status: aktiv`), nicht als Ruhe.

## 6. Standby-Ablauf

1. Regel `schlafen_erlaubt`, kein Blocker, `leerlauf_s ≥ (idle_min − 10) · 60` → `status: standby_angekuendigt`, `standby_um = jetzt + 10 min`.
2. Jeder Blocker oder eine Regeländerung auf `wach_halten` vor `standby_um` → Abbruch der Ankündigung, zurück zu `aktiv`/`wach_regel`.
3. Bei `standby_um` und weiter ohne Blocker → `status: standby` veröffentlichen, ≥ 2 s warten, dann S3 über `SetSuspendState(false, false, false)` (powrprof, P/Invoke; nötiges Privileg per `AdjustTokenPrivileges`). Keine Shell, kein `shutdown.exe`, kein `rundll32`.
4. Nach dem Aufwachen: Zustand neu bestimmen, `leerlauf_s` beginnt bei 0.

Schalter in `bridge.yaml`, Abschnitt `power:` mit `enabled` (Standard **false**), `suspend` (Standard **false**: alles läuft, nur Schritt 3 wird durch Audit `power_suspend_simulated` ersetzt), `whisper_port`, `ki_nachlauf_min`, `nic_name` (für §8). Ohne Abschnitt: `status: aus`.

## 7. Kommando `power_hold`

`herdr/cmd/power_hold`, Schema in `cmd.schema.json`: `{"v":1,"action":"power_hold","request_id":"…","ts":"…","minutes":60}`, `minutes` ∈ {0, 30, 60, 120}. `0` hebt einen Halt auf. Wirkung: setzt bzw. löscht `hold_bis`; bricht eine Ankündigung ab. Ergebnis über `herdr/cmd_result` wie die anderen Aktionen. Rate-Limit wie `local_ai_mode`. Keine weitere Wirkung.

## 8. Selbstprüfung (beim Start und alle 6 h)

| Feld | Prüfung (nur lesen, ohne Admin) |
|---|---|
| `nic_wecken` | `powercfg /devicequery wake_armed` enthält `power.nic_name` |
| `ruhezustand_aus` | `HKLM\SYSTEM\CurrentControlSet\Control\Power\HibernateEnabled` = 0 (sonst wirkt Schnellstart wieder) |
| `windows_standby_nie` | Netzbetrieb-Standbyzeit des aktiven Energieplans = 0 (`powercfg /query SCHEME_CURRENT SUB_SLEEP STANDBYIDLE`, Index-Zeile) |
| `anmeldung_nach_reaktivierung` | Konsolensperre nach Reaktivierung aktiv; nicht lesbar → `unbekannt` |

Prozessaufrufe mit Argument-Array und Zeitlimit 10 s. Sprachabhängige Ausgaben nur über Hex-Werte/GUIDs auswerten.

## 9. Sperre nach Autologon (Schicht 2 von 3)

Beim Bridge-Start: Systemlaufzeit < 10 min **und** Sitzung nicht gesperrt (WTS-Sitzungsinformation) **und** seit der Anmeldung keine Eingabe → `LockWorkStation()` (user32, P/Invoke), `sperre_nachgeholt: true`, Audit `autologon_lock`. Keine weitere Bedingung, kein Kommando von außen. Schicht 1 (Windows-Aufgabe) und Schicht 3 (HA) stehen in den Aufträgen.

## 10. HA-seitige Pflichten (HA-Agent)

- Helfer §3.1 mit Standardwerten aus Ä1; **keine** Automation, kein Skript zielt auf sie (Abnahme: Referenzsuche).
- `sensor.pc_power_policy` (Vorlage) und Automation „Regel veröffentlichen“ (`mqtt.publish`, retained, Topic §2).
- `binary_sensor.pc_ready` „PC bereit“: `herdr/bridge/availability` online **und** Herdr online; das ist das `pc_bereit` aus D7.
- Push „PC schläft in 10 min“ bei `standby_angekuendigt` mit Aktion „Abbrechen“ → `power_hold` 60 min (Muster der Freigabe-Pushes, nur Tobias). Aufräumen bei Statuswechsel.
- Wecken nach Ä1, Pushes „PC bereit“ und „PC nicht aufgewacht“ (5 min).
- `select.local_ai_mode` nur bei Ereignissen setzen (Ä1 „Lokale KI schalten“).
- Sperre Schicht 3 (Ä3).
- Dashboard-Abschnitt „Strom & lokale KI“ im Reiter System (Ä1).

## 11. Änderungen
- 1.1 (03.11.2026): §3.1 Form ohne YAML (Tobias: A3) – Regel als JSON-Zustand, Hinweise als drei Anzeige-Sensoren; Veröffentlichung nur noch auf Zustandsänderung; neuer Grund `unlesbar` (§3), Feld `ki_braucht_pc` nur im HA-Zustand, nicht in der MQTT-Nutzlast.

- 1.0 (03.11.2026): erste Fassung.
- 1.2 (03.11.2026): Blocker `agent:unbekannt` (Herdr weg) aufgenommen; Sperre §9 nur bei `power.enabled: true` (Bridge-Übergabe P1, bestätigt).
