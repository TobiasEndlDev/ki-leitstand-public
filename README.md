> **Hinweis:** Bereinigte Kopie des privaten Arbeits-Repos. Namen weiterer Personen und lokale Pfade wurden ersetzt; Historie und Datum aller Commits sind unverändert.

# ki-leitstand

Lokale KI (Strata mit Qwen3.8-Flash-Next) als Haus-Agent für Home Assistant und als Leitstand für die Herdr-Agenten: HA zeigt den Zustand aller Agenten, nimmt Freigaben und Aufträge entgegen, ausgeführt wird nur über die deterministische `herdr-ha-bridge` mit Allowlist. Auftrag, Architektur, Sicherheitsmodell und Phasen stehen in [`briefing-lokale-ki-v1.md`](briefing-lokale-ki-v1.md), die Agenten-Prompts in [`prompts-lokale-ki-v1.md`](prompts-lokale-ki-v1.md), die Startanleitung in [`ANLEITUNG-START.md`](ANLEITUNG-START.md). Echte Netzdaten stehen nur im nicht versionierten Ordner `local/`; versionierte Dateien verwenden Platzhalter wie `<PC_TS_IP>` und `<HA_TS_IP>`.
