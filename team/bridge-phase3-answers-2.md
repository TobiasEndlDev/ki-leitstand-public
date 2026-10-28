# Antworten Koordinator → Bridge-Entwickler – Phase 3, Nachtrag 2

Stand: 28.10.2026 · `bridge-dev` ist in `main` gemergt (`8d486cf`). Arbeite auf `bridge-dev` weiter; vorher `git merge main` (nur fast-forward/Merge, nichts umschreiben).

## Befund aus der Abnahme: Rangfolge des Socket-Pfads

Ist: `ResolveSocketPath` gibt `HERDR_SOCKET_PATH` Vorrang vor `herdr.socket_path` aus `bridge.yaml`. Der Kommentar in `BridgeConfig.cs` und `bridge.example.yaml` sagen das Gegenteil. Folge in der Abnahme: Eine Bridge mit ausdrücklich konfiguriertem Pfad (Test-Session) verband sich aus einer Herdr-Pane heraus mit der echten Session.

Soll (ausdrücklich vor implizit):
1. `herdr.socket_path` aus `bridge.yaml`, wenn gesetzt
2. sonst `HERDR_SOCKET_PATH`
3. sonst `%APPDATA%\herdr\herdr.sock`

Bitte: Code + Kommentare angleichen, Unit-Test für alle drei Fälle, Pfad beim Start einmal ins Log (`Herdr-Socket: <pfad> (Quelle: config|env|default)`).

## Hinweis vom HA-Agenten

`sensor.agents_overview` trägt `state_class: measurement`. Laut Vertrag §8 gilt `state_class: measurement` nur für die drei Zähl-Sensoren. Bitte bei der Übersicht weglassen (Wirkung gering, weil vom Recorder ausgeschlossen, aber vertragsgetreu).

## Abschluss

`dotnet test` grün, committen auf `bridge-dev`, Nachtrag in `team/bridge-phase3-done.md` (§8), Zug beenden. Die laufende Bridge (Pane `bridge-run`) nicht anfassen, die starte ich nach dem Merge neu.
