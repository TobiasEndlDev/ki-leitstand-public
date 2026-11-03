---
briefing: 1
id: agenten-vier
title: "Testbriefing agenten-vier"
created: 2026-11-03
repo: test-repo
workspace: test-ws
data:
  class: grün
  route: local
budget:
  total_pct: 12
  models: {koordinator: opus, umsetzung: sonnet, review: opus}
capabilities:
  ha: none
  internet: none
  ports: []
  secrets: []
  admin_steps: []
  hardware: []
  external_services: []
tobias_tasks:
  - {phase: 0, where: pc, what: "Phase 0 freigeben"}
approvals: [annahme, phase-1, push]
abort_if: ["Ziel nicht erreichbar"]
---

## 1. Ziel und Nutzen
Kleines Testprojekt, nur Prüfmaterial.

## 2. Nicht-Ziele
Keine Produktion.

## 3. Ausgangslage
Nichts vorhanden.

## 4. Architektur und Entscheidungen
D1: Alles lokal, einfach gehalten.

## 5. Sicherheit und Datenschutz
Keine sensiblen Daten. Restrisiko gering.

## 6. Phasen
### Phase 0 – Bestandsaufnahme (nur lesen)
Abnahme: Liste liegt vor. **Budget:** 2 %
### Phase 1 – Umsetzung
Aufgaben: 1. Bauen. Abnahme: Test grün. **Budget:** 4 %
Bei Fehlschlag: stoppen und fragen.

### Phase 2 – Abschluss
Aufgaben: 1. Aufräumen. Abnahme: Review ohne Befund. **Budget:** 6 %
Bei Fehlschlag: stoppen und fragen.

## 7. Rollen und Agenten
| Rolle | Modell | Grenzen |
|---|---|---|
| Koordinator | opus | plant |
| Umsetzer A | sonnet | src/a |
| Umsetzer B | sonnet | src/b |
| Umsetzer C | sonnet | src/c |
| Umsetzer D | sonnet | src/d |
| Reviewer | opus | nur lesen |

## 8. Risiken und offene Fragen
Keine bekannten.

## 9. Wartung nach Abschluss
Keine.
