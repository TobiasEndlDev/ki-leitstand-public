> **Hinweis:** Bereinigte Kopie des privaten Arbeits-Repos. Namen weiterer Personen und lokale Pfade wurden ersetzt; Historie und Datum aller Commits sind unverändert.

# KI-Leitstand

Ein Leitstand für mehrere KI-Agenten, eingebunden in die Hausautomatisierung (Home Assistant). Er zeigt, welcher Agent woran arbeitet und wer auf eine Freigabe wartet, und nimmt Freigaben und Aufträge entgegen. Ein Sprachmodell auf eigener Hardware überwacht die Agenten und fasst zusammen.

**Leitsatz: Lokal denken, in der Cloud bauen, kontrolliert ausführen.**

- **Lokal** läuft alles, was private Daten berührt oder dauerhaft mitläuft.
- **In der Cloud** entsteht der Code, mit Daten, die vorher eingestuft und bei Bedarf maskiert wurden.
- **Ausführen** darf kein Sprachmodell direkt. Befehle laufen nur über ein eigenes Programm mit fester Erlaubnisliste, und erst nach meiner Freigabe.

**Stand:** Im Einsatz. Alle geplanten Phasen sind umgesetzt, die Berichte liegen in [`phase-reports/`](phase-reports).

## Was hier zu sehen ist

| Thema | Wo |
| --- | --- |
| Datenrichtlinie: Welche Daten dürfen zu welchem Dienst (Rot, Gelb, Grün) | [`AI-ROUTING.md`](AI-ROUTING.md) |
| Auftrag, Architektur und Sicherheitsmodell | [`briefing-lokale-ki-v1.md`](briefing-lokale-ki-v1.md) |
| Das Programm, das Befehle prüft und ausführt (C#) | [`bridge/`](bridge) |
| Arbeitsablauf vom Auftrag bis zur Abnahme, mit Vorprüfung jedes Auftrags | [`workflow/`](workflow) |
| Aufträge, Rückfragen und Reviews der Agenten im Original | [`team/`](team), [`review/`](review) |

## Technische Kurzfassung

Lokale KI (Strata mit Qwen3.8-Flash-Next) als Haus-Agent für Home Assistant und als Leitstand für die Herdr-Agenten: HA zeigt den Zustand aller Agenten, nimmt Freigaben und Aufträge entgegen, ausgeführt wird nur über die deterministische `herdr-ha-bridge` mit Allowlist. Auftrag, Architektur, Sicherheitsmodell und Phasen stehen in [`briefing-lokale-ki-v1.md`](briefing-lokale-ki-v1.md), die Agenten-Prompts in [`prompts-lokale-ki-v1.md`](prompts-lokale-ki-v1.md), die Startanleitung in [`ANLEITUNG-START.md`](ANLEITUNG-START.md). Echte Netzdaten stehen nur im nicht versionierten Ordner `local/`; versionierte Dateien verwenden Platzhalter wie `<PC_TS_IP>` und `<HA_TS_IP>`.
