# AI-ROUTING – Was geht lokal, was in die Cloud?

Stand: 03.11.2026 · v1.1 (Ausnahme A-1; v1 Phase 6, aus Briefing §7) · Eigentümer: Tobias, gepflegt vom Koordinator. Gilt für alle Herdr-Workspaces, den Leitstand und den Job-Katalog.

**Grundregel: Im Zweifel lokal.**

## 1. Datenklassen

| Klasse | Inhalt | Cloud? |
|---|---|---|
| **Rot** | Bilder/Video aus der Wohnung · Präsenz-, Schlaf-, Bewegungsmuster · Standort · Secrets (Tokens, Passwörter, Schlüssel, Secret-Pfade) · persönliche Nachrichten · Gesundheits- und Finanzdaten · **Sprachaufnahmen und Transkripte aus der Wohnung** (z. B. Whisper-Log) | **nie** |
| **Gelb** | HA-Konfiguration und Entity-Namen ohne Secrets · Logs nach Maskierung · Projektcode mit internen Hostnamen/IPs | ja, **minimiert und maskiert**, nur für einen konkreten Bauauftrag |
| **Grün** | eigener Code ohne Secrets · Doku · Recherche · Bilder ohne Personen- oder Wohnungsbezug | ja |

Mischt sich etwas, gilt die strengste Klasse. Ein Log mit einem Token darin ist Rot, bis das Token maskiert ist. Danach ist es Gelb.

## 2. Aufgaben

| Aufgabe | Wo | Warum |
|---|---|---|
| Standardbefehle ans Haus | HA-Intents bzw. Pipeline „Zuhause“ (kein LLM) | schnell, PC-unabhängig |
| Unscharfe Hausfragen/-befehle („mach's gemütlich“, „ist es zu warm?“) | lokal (Haus-Agent, Pipeline „Zuhause KI“) | Hausdaten |
| Agenten überwachen, Lageberichte, Vorschläge | lokal (Leitstand) | läuft dauernd, sieht Pane-Inhalte, kostet kein Kontingent |
| Auftrags-Entwürfe für Cloud-Agenten | lokal entwerfen, Tobias gibt frei | Minimierung vor der Weitergabe |
| Projekte umsetzen, HA-Features bauen, Refactorings | Cloud (Claude Code in Herdr) | Leistung, Kontext |
| Web-Recherche | Cloud | lokal keine Websuche; das Injection-Risiko bleibt beim Bau-Agenten |
| Kamera- und Frigate-Bilder aus der Wohnung | lokal (Frigate; optional Qwen-Bildeingabe, Phase 7) | Rot |
| Sonstige Bild-/Videoanalyse (Screenshots, Bauteilfotos, Material ohne Personen/Wohnung) | Cloud | Leistung |

## 3. Regeln

1. **Jeder Leitstand-Vorschlag und jeder Job** trägt `route` (`local` | `cloud`) und `data_class` (`grün` | `gelb` | `rot`). `cloud` + `rot` lehnt die Bridge ab.
2. **Gelb vor der Weitergabe maskieren:** IPs → `<HA_IP>`, `<PC_IP>`, sonst `<IP>`; Tokens/Schlüssel → `<TOKEN>`; Hostnamen → `<HOST>`. Werkzeug: `herdr-mask` (siehe `contracts/secret-guard.md`).
3. **Cloud-Agenten** erhalten den Auftrag und die nötigen Dateien, nicht den Leitstand-Verlauf und keine Pane-Inhalte anderer Agenten.
4. **Secret-Sperre:** Ein Prompt an einen Cloud-Agenten mit einem Secret-Muster wird vor dem Absenden blockiert (Hook `herdr-secret-guard`). Die Muster stehen in einer Datei, die Tobias erweitern kann.
5. **Das GitHub-Repo zählt als Cloud:** Dort landet nur Grün und maskiertes Gelb. Echte IPs, Hostnamen, Tailscale-Namen, Secret-Pfade und alles Rote stehen nur in `local/` (nicht versioniert).
6. **HA-Bau-Agenten** (mit ha-mcp) sehen Entity-Zustände. Das ist bewusst akzeptiert (Briefing B6), aber: Kamerabilder sind gesperrt, Verlaufsdaten zu Präsenz, Schlaf oder Standort nur abfragen, wenn der Auftrag es verlangt, und nie in Dateien oder Berichte übernehmen.

## 4. Beispiele

| Fall | Klasse | Route |
|---|---|---|
| Bridge-Code refaktorieren | Grün | Cloud |
| HA-Automation mit Entity-Namen bauen | Gelb | Cloud (Auftrag minimal) |
| Bridge-Log mit IP des HA-Hosts analysieren | Gelb (nach Maskierung) | Cloud nur maskiert, sonst lokal |
| „Wann war heute jemand zu Hause?“ | Rot | lokal |
| Foto eines Bauteils bestimmen | Grün | Cloud |
| Frigate-Schnappschuss beschreiben | Rot | lokal |
| Whisper-Log auswerten | Rot | lokal |
| Lagebericht über die Agenten | Gelb (Pane-Inhalte) | lokal (Leitstand) |

## 5. Ausnahmen (nur mit Tobias' ausdrücklicher Entscheidung, befristet)

| ID | Projekt | Erlaubt | Weiterhin verboten | Gültig bis |
|---|---|---|---|---|
| A-1 (03.11.2026) | Haushaltsbuch-App (`<PROJEKTE>\Haushaltsbuch`), Angleichung an die bisher genutzte App | Bildschirmfotos und UI-Dumps (adb) der Alt-App und der neuen App **mit echten Finanzdaten**, nur an die Claude-Sitzungen dieses Projekts | echte Daten im GitHub-Repo (Ablage nur in nicht versioniertem `local/`), in Push-Texten, HA-Sensoren, Leitstand oder Logs außerhalb des Projekts; Weitergabe an andere Dienste; Secrets, Kontozugänge, Backup-Dateien in Prompts | Abschluss der Angleichungs-Phasen, spätestens 31.03.2027; danach gilt §1 wieder. Technisch: `ki-workflow\config\ausnahmen.yaml` (workflow-v1 §9a) |

Ein Briefing unter einer Ausnahme deklariert ehrlich `data.class: rot` und `route: cloud` und nennt die Ausnahme-ID. Mit gültigem Eintrag in `ki-workflow\config\ausnahmen.yaml` meldet die Vorprüfung `C_ausnahme` und `C_rot_cloud` als Hinweis (Ampel höchstens gelb); ohne gültigen Eintrag (fehlt, abgelaufen, Datei ungültig) bleibt `C_rot_cloud` Fehler (rot). Gelb bei dieser id heißt nicht „von Tobias geschrieben“ – Briefings sind nicht signiert. Annahme immer von Tobias.
