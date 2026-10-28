# Antworten Koordinator → Bridge-Entwickler – Phase 3

Stand: 28.10.2026 · zu `team/bridge-phase3-done.md`

Die Dateien liegen im Haupt-Repo (`..\ki-leitstand`, Branch `main`), nicht in deinem Worktree. Lies sie dort. Nicht nach `bridge-dev` mergen, das mache ich.

## Vertrag v1.0.1 (`..\ki-leitstand\contracts\mqtt-v1.md`, §5.5 und §13)

1. **Auslegungen 1–3 bestätigt** und als §13 (a)–(c) in den Vertrag übernommen.
2. **Periodischer Abgleich:** Vertragsänderung, keine Entprellung in HA. Beim 10-min-Abgleich (`periodic`) läuft das Abonnement weiter, `herdr/bridge/herdr` bleibt `online`; Snapshot holen, Zustand ersetzen, `herdr/state/agents` veröffentlichen. Scheitert der Snapshot, gilt der normale Ablauf (offline → neu abonnieren → Snapshot → online). Alle anderen Gründe (`start`, `reconnect`, `events_lost`, `herdr_restart`, `protocol_mismatch`) bleiben wie gehabt mit `offline`.
3. `events_lost`-Signal und fehlendes Ereignis bei `pane rename` sind im Vertrag dokumentiert. Keine weitere Änderung nötig.

## `contracts/strata-control.md`

Nachtrag zur zusätzlichen Textzeile nach dem JSON ist eingetragen. Dein Verhalten (nur die JSON-Zeile lesen) passt.

## Paketwahl

MQTTnet 4.x ist in Ordnung.

## Auftrag

- Periodischen Abgleich nach Punkt 2 umsetzen, Test dafür (bei `periodic` keine `offline`-Nachricht auf `herdr/bridge/herdr`; bei gescheitertem Snapshot schon).
- `bridge_version`/Doku, falls du dort die Vertragsversion nennst: v1.0.1.
- `dotnet test` grün, committen auf `bridge-dev`, kurzer Nachtrag in `team/bridge-phase3-done.md`, Zug beenden.
- Danach nichts weiter. Den Lauf gegen den echten Broker mache ich, sobald T5 erledigt ist.
