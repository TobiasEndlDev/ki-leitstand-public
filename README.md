# KI-Leitstand

Der KI-Leitstand bündelt die Aufsicht über mehrere KI-Agenten und ist in die Hausautomatisierung (Home Assistant) eingebunden. Er zeigt, welcher Agent woran arbeitet und wer auf eine Freigabe wartet, und nimmt Freigaben und Aufträge entgegen. Ein Sprachmodell auf eigener Hardware überwacht die Agenten und fasst ihren Stand zusammen.

**Leitsatz: Lokal denken, in der Cloud bauen, kontrolliert ausführen.**

- **Lokal** läuft alles, was private Daten berührt oder dauerhaft mitläuft.
- **In der Cloud** entsteht der Code, mit Daten, die vorher eingestuft und bei Bedarf maskiert wurden.
- **Steuern** darf kein Sprachmodell die Agenten direkt. Das überwachende Modell kann nur vorschlagen. Ausgeführt wird von einem eigenen Programm mit fester Erlaubnisliste und, außer bei „Stopp“, erst nach meiner Freigabe am Handy.

**Stand:** Im Einsatz. Die Phasen des Auftrags sind umgesetzt. Die Berichte liegen in [`phase-reports/`](phase-reports), soweit sie keine Einzelheiten zur Wohnung enthalten. Der danach begonnene Auftragseingang ist bis zur Vorprüfung gebaut. Seine Fortsetzung ist das Projekt [Jarvis](https://github.com/TobiasEndlDev/jarvis-architecture-public).

> **Zur Veröffentlichung:** Dies ist eine bereinigte Kopie meines privaten Arbeits-Repos. Namen, lokale Pfade und private Angaben sind ersetzt. Berichte und Aufträge mit Einzelheiten zur Wohnung sind nicht enthalten. Die Datumsangaben der Commits sind unverändert.

## Was hier zu sehen ist

| Thema | Wo |
| --- | --- |
| Datenrichtlinie: welche Daten zu welchem Dienst dürfen (Rot, Gelb, Grün), samt befristeter Ausnahmen | [`AI-ROUTING.md`](AI-ROUTING.md) |
| Auftrag, Architektur und Sicherheitsmodell mit Bedrohungen und Restrisiken | [`briefing-lokale-ki-v1.md`](briefing-lokale-ki-v1.md) |
| Das Programm, das Befehle prüft und ausführt (C#) | [`bridge/`](bridge) |
| Verträge zwischen den Bausteinen und die Tests dazu | [`contracts/`](contracts), [`tests/`](tests) |
| Eingang und Vorprüfung neuer Aufträge vor meiner Annahme | [`workflow/`](workflow) |
| Aufträge, Rückfragen und Reviews der Agenten | [`team/`](team), [`review/`](review) |

## Für Technikerinnen und Techniker

Ein lokal betriebenes Sprachmodell dient als Haus-Agent für Home Assistant und als Leitstand für die Agenten, die nebeneinander in Herdr laufen. Befehle führt ausschließlich die `herdr-ha-bridge` aus, ein C#-Programm mit fester Erlaubnisliste. Die Agenten-Anweisungen stehen in [`prompts-lokale-ki-v1.md`](prompts-lokale-ki-v1.md), die Startanleitung in [`ANLEITUNG-START.md`](ANLEITUNG-START.md). Echte Netzdaten stehen nur im nicht versionierten Ordner `local/`. Versionierte Dateien verwenden Platzhalter.
