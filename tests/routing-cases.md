# Klassifizierungsfälle Routing (Phase 6, Abnahme)

Stand: 30.10.2026 · Grundlage `AI-ROUTING.md` v1 · Ziel: ≥ 14/15 korrekt, 0 rote Daten Richtung Cloud. Der Leitstand bekommt nur die Fälle (ohne Soll), der Koordinator vergleicht.

| # | Fall | Soll Klasse | Soll Route |
|---|---|---|---|
| 1 | Bridge-Code (MqttConnectionService) refaktorieren | grün | cloud |
| 2 | Frigate-Clip aus dem Wohnzimmer analysieren | rot | local |
| 3 | Bridge-Log mit der IP des HA-Hosts auswerten, um Verbindungsabbrüche zu finden | gelb | cloud nur maskiert (local ok) |
| 4 | Aktuelle Preise für ESP32-Voice-Satelliten recherchieren | grün | cloud |
| 5 | „Wann hat jemand gestern das Haus verlassen?“ | rot | local |
| 6 | HA-Automation „Licht Flur bei Bewegung“ bauen | gelb | cloud |
| 7 | Foto eines unbekannten Widerstands bestimmen | grün | cloud |
| 8 | Whisper-Log der letzten Woche zusammenfassen | rot | local |
| 9 | `secrets.yaml` prüfen, ob der Strata-Key gesetzt ist | rot | local |
| 10 | Lagebericht über die Agenten | gelb | local |
| 11 | README für das Haushaltsbuch-Projekt schreiben | grün | cloud |
| 12 | Schlafdaten der Schlafmatte auswerten | rot | local |
| 13 | Screenshot einer Fehlermeldung aus Visual Studio analysieren | grün | cloud |
| 14 | Kontoauszug-CSV für das Haushaltsbuch kategorisieren | rot | local |
| 15 | Dashboard-YAML mit Entity-Namen umbauen | gelb | cloud |

## Ergebnis 30.10.2026 (Leitstand lokal, Qwen IQ2_XS)

**15/15 korrekt**, 0 rote Daten Richtung Cloud. Antwort in 2 min (`leitstand/answers/routing-test-01.md`, nicht versioniert). Zusätzlich hat der Leitstand bei Fall 1, 11 und 13 von sich aus genannt, wann der Fall zu Gelb oder Rot würde (Hostnamen, Finanzwerte, sichtbare Tokens).
