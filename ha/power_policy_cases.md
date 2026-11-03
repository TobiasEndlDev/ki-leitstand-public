# Testtabelle `sensor.pc_power_policy` (power-v1 v1.1 §3.1)

Quelltext: `ha/power_policy.jinja` (Eingaben oben, Logik im Makro `regel`). Geprüft am 03.11.2026 per `ha_eval_template`: das Makro wurde für alle Kombinationen mit überschriebenen Eingaben aufgerufen (`idle` = `30.0`). Erwartung wurde aus §3.1 abgeleitet, Ergebnis = Ausgabe. **48/48 Fälle und 8/8 Sonderfälle stimmen überein.**

Zustand ist JSON `{"policy":…,"idle_min":…,"gruende":[…],"ki_braucht_pc":…}`. Unten: `W` = `wach_halten`, `S` = `schlafen_erlaubt` (Grund `leerlauf`). `KZ` = `schedule.local_ai_hours`, `PZ` = `schedule.pc_active_hours`. `ki_braucht_pc` = true genau dann, wenn `ki_immer` oder `ki_zeitplan` unter den Gründen ist.

## 4 × 3 × Zeitpläne (Ergebnis je KZ/PZ)

| KI-Bereitschaft | PC-Betrieb | KZ aus · PZ aus | KZ aus · PZ an | KZ an · PZ aus | KZ an · PZ an |
|---|---|---|---|---|---|
| Aus | Immer an | W pc_immer | W pc_immer | W pc_immer | W pc_immer |
| Aus | Schlafen nach Leerlauf | S | S | S | S |
| Aus | Nach Zeitplan | S | W pc_zeitplan | S | W pc_zeitplan |
| Wenn PC an | Immer an | W pc_immer | W pc_immer | W pc_immer | W pc_immer |
| Wenn PC an | Schlafen nach Leerlauf | S | S | S | S |
| Wenn PC an | Nach Zeitplan | S | W pc_zeitplan | S | W pc_zeitplan |
| Nach Zeitplan | Immer an | W pc_immer | W pc_immer | W ki_zeitplan, pc_immer (KI ja) | W ki_zeitplan, pc_immer (KI ja) |
| Nach Zeitplan | Schlafen nach Leerlauf | S | S | W ki_zeitplan (KI ja) | W ki_zeitplan (KI ja) |
| Nach Zeitplan | Nach Zeitplan | S | W pc_zeitplan | W ki_zeitplan (KI ja) | W ki_zeitplan, pc_zeitplan (KI ja) |
| Immer bereit | Immer an | W ki_immer, pc_immer (KI ja) | dito | dito | dito |
| Immer bereit | Schlafen nach Leerlauf | W ki_immer (KI ja) | dito | dito | dito |
| Immer bereit | Nach Zeitplan | W ki_immer (KI ja) | W ki_immer, pc_zeitplan (KI ja) | W ki_immer (KI ja) | W ki_immer, pc_zeitplan (KI ja) |

„KI ja“ = `ki_braucht_pc: true`, sonst false. Gegenprobe bestanden: Bei „Aus“/„Wenn PC an“ ändert KZ nichts; bei PC „Immer an“/„Schlafen“ ändert PZ nichts; bei PC „Nach Zeitplan“ entscheidet nur PZ über `pc_zeitplan`.

## Unlesbar und Grenzen

| Eingabe | Erwartung | Ergebnis |
|---|---|---|
| KI-Bereitschaft `unavailable` | `{"policy":"wach_halten","idle_min":30,"gruende":["unlesbar"],"ki_braucht_pc":false}` | ✔ |
| KZ `unknown` | wie oben | ✔ |
| PC-Betrieb `unavailable` | wie oben | ✔ |
| Leerlaufminuten `unavailable` | wie oben (idle_min 30) | ✔ |
| PZ `unavailable` | wie oben | ✔ |
| KI-Bereitschaft leer | wie oben | ✔ |
| Leerlauf 500 | `schlafen_erlaubt`, `idle_min` 240 (Obergrenze) | ✔ |
| Leerlauf 5 | `schlafen_erlaubt`, `idle_min` 10 (Untergrenze) | ✔ |

## Live-Prüfung im System

- Standardwerte: `{"policy":"schlafen_erlaubt","idle_min":30,"gruende":["leerlauf"],"ki_braucht_pc":false}` ✔
- KI „Immer bereit“, PC „Schlafen nach Leerlauf“: `wach_halten`, `["ki_immer"]`, `ki_braucht_pc` true; `sensor.pc_power_mode_hint` zeigt „Ausgesetzt: Lokale KI steht auf „Immer bereit“…“ ✔. Danach auf den Standard zurückgesetzt.
- Veröffentlichung `herdr/config/power` aus dem Ablauf: `{"v":1,"policy":"schlafen_erlaubt","idle_min":30,"gruende":["leerlauf"],"ts":"…Z"}`, retained, ohne `ki_braucht_pc` ✔ (Ablaufverfolgung).
