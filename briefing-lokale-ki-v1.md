# Briefing v1.1 – Lokale KI & Agenten-Leitstand

Stand: 28.10.2026 (v1.1: privates GitHub-Repo) · Auftraggeber: Tobias · Ausführung: Claude Code – Phasen 0–2 als Einzelagent, Phasen 3–6 als Agententeam in Herdr (Prompts in `prompts-lokale-ki-v1.md`, Startanleitung für Tobias in `ANLEITUNG-START.md`)

> **So arbeitest du mit diesem Dokument:** Arbeite die Phasen strikt der Reihe nach ab. Am Ende jeder Phase: anhalten, Bericht nach §14 liefern, auf Tobias' Freigabe warten. Bei Abweichungen oder Unklarheiten: fragen statt improvisieren. Alle Produktfakten in §3 und Anhang B entsprechen dem Doku-Stand vom 28.10.2026 – gegen die **installierten** Versionen prüfen, bevor du dich darauf verlässt.

---

## 1. Auftrag

Zwei Ausbaustufen auf Basis von Strata (Qwen3.8-Flash-Next, lokal auf dem Windows-PC) und Herdr:

1. **Haus-Agent:** Home Assistant versteht natürliche Sprache – lokal verarbeitet, ohne dass HA vom PC abhängig wird.
2. **Agenten-Leitstand:** HA zeigt den Zustand aller Herdr-Agenten, meldet Wartende, nimmt Freigaben und Aufträge entgegen. Ein lokaler Leitstand-Agent überwacht, fasst zusammen und schlägt vor. Ausgeführt wird nur über einen deterministischen Kanal mit Freigabe durch Tobias.

**Leitsatz: Lokal denken, in der Cloud bauen, deterministisch ausführen.**

- **Lokal** läuft alles, was private Laufzeitdaten berührt oder dauernd läuft: Hausdaten, Agent-Ausgaben, Überwachung.
- **Cloud** macht die schwere Bauarbeit: Code, HA-Features, Recherche.
- **Ausführen** darf nie ein Sprachmodell direkt, sondern nur Code mit Allowlist – plus eine bewusste Handlung von Tobias.

---

## 2. Kontext & Zugänge

| Thema | Stand |
|---|---|
| Windows-PC | Windows 11, 64 GB RAM, GPU mit 16 GB VRAM (Modell in Phase 0 erfassen), Tailscale. Herdr und Claude Code laufen hier. |
| Strata | wird gerade installiert (Qwen3.8-Flash-Next). Version, Größe, Kontext in Phase 0 erfassen. |
| Herdr | läuft; nativ unter Windows oder in WSL – in Phase 0 bestätigen. |
| Mini-PC | Mini-PC mit Proxmox, HAOS-VM, 8 GB RAM – **kein Platz für ein LLM**. |
| HA | HAOS, packages-basiert. Zuletzt bekannte Version 2026.7.2 – die benötigte Core-Integration „llama.cpp" gibt es erst ab **2026.8** (→ T2). |
| Zugriff HA | MCP-Server `HA` (ha-mcp) über Tailscale |
| Zugriff PC | lokale Shell; keine Adminrechte – Admin-Schritte bereitet Claude Code als fertigen Befehl für Tobias vor |
| MQTT | Mosquitto auf HA |
| Repo | privates GitHub-Repo `ki-leitstand` (Tobias legt es an, T0); Ordner am PC `%USERPROFILE%\Projekte\ki-leitstand`. Regeln: §9 und Anhang D |
| Benachrichtigung | Companion-App auf Android-Handy und iPhone |
| Kein Zugriff | Tailscale-Adminkonsole, Router, Windows-Admin → Aufgaben für Tobias (§11) |

**Verbindliche Konventionen aus dem Gesamtprojekt:**

- Entity-IDs Englisch, Anzeigenamen/Labels Deutsch; Packages-Struktur; Dashboards mobile-first.
- Unbekannt/unavailable ist nie „OK" und nie „0": `availability:` statt `| float(0)`.
- Drei Interaktionsebenen: Status ohne Tippen · Steuerung mit einem Tippen · Konfiguration im Pop-up.
- Wartbarkeit vor Feature-Menge; keine unnötigen HACS-Abhängigkeiten.
- Jede Überwachung dokumentiert, was sie **nicht** abdeckt.
- Die Sechs-View-Architektur (Start, Licht, Klima, Monitor, Energie, System) bleibt erhalten.
- **Neu: Ein Sprachmodell ist nie die Sicherheitsgrenze.**

---

## 3. Strata – Faktenlage und Folgen

| Fakt (Doku/Release-Notes, Stand 28.10.2026) | Folge für das Konzept |
|---|---|
| Strata ist um **ein** Modell gebaut: Qwen3.8-Flash-Next (125B MoE, ~6B aktiv je Token) in mehreren Größen (u. a. Coder, Q2_0, IQ2_XS, IQ3_XXS, IQ3_S, Unsloth-Varianten). Seit 0.2.4 zusätzlich DeepSeek V4.1-Flash über eine eigene Engine. | „Beliebige Modelle starten" geht nicht – es sind Größen desselben Modells plus DeepSeek. Es läuft jeweils ein Modell. |
| DeepSeek in Strata: nur 8K Kontext, empfohlenes Set rund 257 GB | Für HA (Entity-Kontext im Prompt) und für Agenten ungeeignet → nicht verwenden. |
| Größenempfehlung nach RAM: 64 GB → IQ2_XS | Startpunkt für Phase 1. Geladen belegt das Modell den Großteil des RAM. |
| Ein Request gleichzeitig (Parallelbetrieb nur opt-in). Die erste Nachricht eines Chats wird voll gelesen (Faustregel ~1 min je 30.000 Tokens), Folgefragen starten in Sekunden. | Strata ist eine knappe, geteilte Ressource → Lastdisziplin (§6), kurze Prompts, warme Sitzungen. |
| Server lauscht standardmäßig nur auf `127.0.0.1`. Zugriff von anderen Geräten nur mit `--host` **und** `--api-key`; der Key schützt alle Endpunkte. | HA greift nur über Tailscale zu, mit Key und Firewall-Regel auf die HA-IP. |
| OpenAI-kompatibel (`/v1`) und Anthropic-kompatibel (`/v1/messages`) | HA über die Core-Integration „llama.cpp"; Claude Code über `ANTHROPIC_BASE_URL`. |
| Die App hat Funktionen mit Internetbezug: Websuche, „Mit anderen Geräten teilen", Cloudflare-Tunnel | bleiben aus (Guardrail 6). |

---

## 4. Architektur

```
                      ┌────────────── Cloud (Anthropic) ──────────────┐
                      │ Arbeits-Agenten: Claude Code in Herdr         │
                      │ → bauen: Code, HA-Features, Recherche         │
                      └──────────────────────▲─────────────────────────┘
                                             │ nur minimierte Aufträge (§7)
 Windows-PC ─────────────────────────────────┼───────────────────────────────────
  Herdr-Server ─┬─ Workspace „leitstand": Leitstand-Agent (Claude Code → Strata)
                ├─ Workspaces je Projekt: Arbeits-Agenten (Claude Code → Cloud)
                └─ lokaler Socket / Named Pipe ◄────────────┐
  Strata :8080 (Qwen3.8-Flash-Next, API-Key) ◄────┐         │ nur lokal (CLI/Socket)
  herdr-ha-bridge (C#, kein LLM) ─────────────────┼─────────┘
        │ MQTT über Tailscale                     │ HTTP über Tailscale, nur von der HA-IP
 Mini-PC / HAOS ──────────────────────────────────┼──────────────────────────────
  Mosquitto ◄── herdr/# (Zustand, Freigaben, Aufträge)
  Assist-Pipeline „Zuhause": ① HA-Intents (ohne LLM) → ② llama.cpp-Integration ┘
  Subview „Agenten" · Start-Chip · Push mit Aktionen (Android-Handy, iPhone)
```

**Rollen**

| Rolle | Modell | Läuft | Darf | Darf nicht |
|---|---|---|---|---|
| HA-Intents (Stufe 1) | keins | HAOS | einfache Befehle an freigegebene Entities | – |
| Haus-Agent (Stufe 2) | Qwen lokal | HA → Strata | freigegebene Entities steuern/abfragen; Agenten-Zählwerte lesen | Agenten steuern; Schlösser, Alarm, Kameras, Fenster-/Türantriebe, Speicher-/Wechselrichtersteuerung |
| Leitstand-Agent | Qwen lokal (Claude Code → Strata) | Herdr-Workspace `leitstand` | Herdr lesen; Berichte und Vorschläge in `leitstand/` schreiben | Agenten Eingaben schicken, starten, stoppen; Web; HA schreiben; Dateien außerhalb `leitstand/` |
| Arbeits-Agenten | Claude (Cloud) | Herdr-Workspaces je Projekt | bauen nach Auftrag; ha-mcp nur in HA-Bau-Workspaces | rote Daten (§7) im Prompt |
| herdr-ha-bridge | keins | PC, Benutzerkonto von Herdr | Zustand spiegeln; Allowlist-Aktionen nach Tobias' Handlung ausführen | alles außerhalb der Allowlist |

---

## 5. Designentscheidungen

| # | Entscheidung | Begründung | Rückfall / Kriterium |
|---|---|---|---|
| D1 | Ein lokales Modell für alle lokalen Rollen: Qwen3.8-Flash-Next über Strata, Größe nach RAM-Budget (Start: IQ2_XS) | Ein zweites Modell passt neben Strata nicht in RAM/VRAM; DeepSeek-Kontext zu klein | Kleinere Größe, wenn mit geladenem Modell < 12 GB RAM frei bleiben oder Windows dauerhaft auslagert |
| D2 | HA bleibt ohne PC voll bedienbar: Assist-Pipeline mit „Befehle bevorzugt lokal verarbeiten"; das LLM ist nur Stufe 2 | PC läuft nicht garantiert 24/7; Standardbefehle brauchen kein LLM und sind so schneller | – |
| D3 | HA → Strata über die Core-Integration „llama.cpp" (OpenAI-kompatibel), keine HACS-Komponente | offiziell, wartbar | HACS-Alternative nur nach Freigabe, falls Tool-Aufrufe mit der Core-Integration scheitern |
| D4 | Strata nur über Tailscale, mit API-Key, Windows-Firewall eingehend nur von der HA-Tailscale-IP | Key allein ist keine ausreichende Barriere | – |
| D5 | Rollentrennung: Kein Sprachmodell liest fremde Inhalte **und** löst ohne Freigabe etwas aus (§8) | Prompt-Injection über Agent-Ausgaben, Webseiten, Entity-Namen | – |
| D6 | `herdr-ha-bridge` ist deterministischer Code ohne LLM und die einzige Stelle, die Herdr im Auftrag von HA verändert | prüfbare Sicherheitsgrenze: Allowlist, Schema, Audit | – |
| D7 | Bridge in C# auf dem aktuellen .NET-LTS als Worker; Autostart per Aufgabenplanung bei Anmeldung, im selben Benutzerkonto wie Herdr | Tobias' Hauptsprache → er kann sie selbst warten; der Herdr-Socket ist an das Konto gebunden | Python nur, wenn eine nötige Bibliothek fehlt (begründen) |
| D8 | Bridge spricht Herdr nur über CLI bzw. lokalen Socket an (`events.subscribe`, `session.snapshot`); Herdr bekommt nie einen Netzport | Herdr-Socket = Vollzugriff auf alle Terminals | – |
| D9 | Freigaben für Werkzeug-Aufrufe der Agenten über Claude Codes `PermissionRequest`-Hook → Bridge → Push. Keine Antwort binnen Frist → keine Entscheidung, die normale Rückfrage im Terminal bleibt stehen. Nie automatisch erlauben, nie „immer erlauben" | strukturiert statt Tasten-Injektion; fail-closed | Funktioniert der Hook in der installierten Version nicht wie beschrieben: nur Status + Stopp aus HA, Freigabe am Terminal |
| D10 | Hochrisiko-Aktionen sind vom Handy nie freigebbar, nur am Terminal: Löschen außerhalb des Repos, Force-Push/History-Umschreiben, Skripte aus dem Netz direkt ausführen, Zugriff auf Secret-Dateien, System-/Netzwerkänderungen | Freigabe-Müdigkeit, kleines Display, wenig Kontext | – |
| D11 | Befehle an Agenten nur als (a) Katalog-Auftrag (`jobs.yaml`), (b) Frage an den Leitstand, (c) Stopp (Esc). Freitext an Arbeits-Agenten nur als freigegebener Leitstand-Vorschlag | kleine, testbare Angriffsfläche | weitere Aktionstypen nur nach Freigabe |
| D12 | Leitstand-Agent = Claude Code mit Strata als Backend, in einem Rechtemodus, der alles nicht ausdrücklich Erlaubte ablehnt; schreibt nur Berichte/Vorschläge in `leitstand/` | bekannte Rechte- und Hook-Mechanik, Herdr-Integration vorhanden | Scheitern > 10 % der Tool-Aufrufe mit Qwen: OpenCode (`strata connect opencode`) oder schlanke eigene Schleife in der Bridge |
| D13 | Alle Zustände per MQTT-Discovery mit Availability (LWT); zusätzlich prüft HA Strata **unabhängig** per REST | PC aus = `unavailable`, nie „ruhig"; Abhängigkeitsumkehr wie im Security-Projekt | – |
| D14 | Kamerabilder aus der Wohnung gehen nie in die Cloud | Privatsphäre; deckt sich mit dem Katzen-Briefing (Cloud-GenAI dort zurückgestellt) | – |
| D15 | Dashboard als Subview `agents` („Agenten"), erreichbar über System-View und Start-Chip | Sechs-View-Architektur bleibt | – |
| D16 | Strata-Betrieb in v1 manuell: Modus „Aus" / „Bereit", schaltbar aus HA und am PC; kein automatisches Laden/Entladen | Wartbarkeit; Kaltstart dauert | „Automatisch" (Lade-Proxy mit Leerlauf-Abschaltung) in Phase 7, wenn nach 4 Wochen klar ist, wann die lokale KI gebraucht wird |

---

## 6. Leistung & Lastdisziplin

1. **Stufe 1 zuerst:** „Licht an", „Heizung auf 21" erledigt HA ohne LLM – schnell und auch bei ausgeschaltetem PC.
2. **Expose-Liste klein halten** (Richtwert ≤ 60 Entities): Jeder LLM-Aufruf trägt sie im Prompt – Prompt-Länge ist Wartezeit.
3. **Leitstand ereignisgesteuert**, nie als Dauerschleife; Berichte kurz (Push ≤ 600 Zeichen, Langfassung als Datei).
4. **Vorfahrt für HA:** Die Bridge schickt Leitstand-Aufträge nur, wenn Strata frei ist (Statusabfrage), sonst Warteschlange mit Zusammenfassung gleichartiger Ereignisse.
5. **Warme Sitzung:** Die Leitstand-Sitzung bleibt in Herdr offen, damit Strata den Gesprächsverlauf im Cache behält.
6. **Messen statt schätzen:** HA-Antwortzeit (p50/p95), Tokens/s, Zeit bis zur ersten Ausgabe, freier RAM, PC-Leistungsaufnahme (falls Messsteckdose vorhanden) – Werte gehören in die Berichte.
7. **Energie:** Ein Gaming-PC im Leerlauf zieht grob 50–100 W, im Dauerbetrieb also rund 440–880 kWh im Jahr. Nur für Sprachsteuerung lohnt das nicht – deshalb D2 und D16. Wert in Phase 1 messen, Entscheidung T9.

---

## 7. Routing lokal ↔ Cloud (wird in Phase 6 als `AI-ROUTING.md` angelegt)

**Datenklassen**

| Klasse | Inhalt | Cloud? |
|---|---|---|
| Rot | Bilder/Video aus der Wohnung; Präsenz-, Schlaf-, Bewegungsmuster; Standort; Secrets (Tokens, Passwörter, Schlüssel, Secret-Pfade); persönliche Nachrichten; Gesundheits- und Finanzdaten | nie |
| Gelb | HA-Konfiguration und Entity-Namen ohne Secrets; Logs nach Maskierung; Projektcode mit internen Hostnamen/IPs | ja, minimiert und maskiert, nur für einen konkreten Bauauftrag |
| Grün | eigener Code ohne Secrets, Doku, Recherche, Bilder ohne Personen- oder Wohnungsbezug | ja |

**Aufgaben**

| Aufgabe | Wo | Warum |
|---|---|---|
| Standardbefehle ans Haus | HA-Intents (kein LLM) | schnell, PC-unabhängig |
| Unscharfe Hausfragen/-befehle („mach's gemütlich", „ist es zu warm?") | lokal (Haus-Agent) | Hausdaten |
| Agenten überwachen, Lageberichte, Vorschläge | lokal (Leitstand) | läuft dauernd, sieht Pane-Inhalte, kostet kein Kontingent |
| Auftrags-Entwürfe für Cloud-Agenten | lokal entwerfen, Tobias gibt frei | Minimierung vor der Weitergabe |
| Projekte umsetzen, HA-Features bauen, Refactorings | Cloud (Claude Code in Herdr) | Leistung, Kontext |
| Web-Recherche | Cloud | lokal keine Websuche; Injektionsrisiko bleibt beim Bau-Agenten |
| Kamera- und Frigate-Bilder aus der Wohnung | lokal (Frigate; optional Qwen-Bildeingabe, Phase 7) | Rot |
| Sonstige Bild-/Videoanalyse (Screenshots, Bauteilfotos, Material ohne Personen/Wohnung) | Cloud | Leistung |

**Regeln:** Im Zweifel lokal. Jeder Leitstand-Vorschlag trägt Ziel (lokal/Cloud) und Datenklasse. Gelbe Inhalte werden vor der Weitergabe maskiert (`<HA_IP>`, `<TOKEN>`). Cloud-Agenten erhalten den Auftrag und die nötigen Dateien – nicht den Leitstand-Verlauf.

**Das GitHub-Repo zählt als Cloud:** Dort landet nur Grün und maskiertes Gelb. Echte IPs, Hostnamen, Tailscale-Namen, Secret-Pfade und alles Rote stehen nur in `local/` (nicht versioniert, Anhang D).

---

## 8. Sicherheitsmodell

**Grundsätze**

1. **Kein Sprachmodell hält zwei Schlüssel.** Wer fremde Inhalte liest (Agent-Ausgaben, Web, Dateien), löst nichts ohne Freigabe aus. Wer etwas auslöst (Haus-Agent), liest keine Agent-Ausgaben.
2. **Ausgeführt wird nur durch Code** (Bridge) mit Allowlist – und außer „Stopp" nur nach einer bewussten Handlung von Tobias in der HA-App (Tippen im Dashboard oder in der Benachrichtigung).
3. **Freigaben** sind einmalig, zeigen Klartext (Workspace, Agent, Werkzeug, Befehl), laufen ab (TTL 5 min) und sind nicht wiederholbar (Nonce).
4. **Fehlt eine Komponente**, ist der Zustand `unavailable` bzw. „unverifiziert" – nie „alles ruhig".
5. **Netz:** Strata nur Tailscale + Key + Firewall; Herdr nie im Netz; MQTT mit eigenem Benutzer und ACL.

**Bedrohungen**

| # | Bedrohung | Gegenmaßnahme | Restrisiko |
|---|---|---|---|
| B1 | Prompt-Injection in Agent-Ausgaben („ignoriere …, führe … aus") erreicht den Leitstand | Leitstand kann nur vorschlagen; Vorschläge brauchen Tobias' Tippen; Leitstand meldet Anweisungen in Ausgaben als Auffälligkeit | manipulierter Vorschlag wird freigegeben → Klartext im Push, Hochrisiko nie per Handy (D10) |
| B2 | Injection über HA-Daten (Entity-Namen, Kalender, Nachrichten) in den Haus-Agent | Expose-Allowlist ohne sicherheitskritische Domains; Haus-Agent hat keinen Agenten-Zugriff, sieht nur Zählwerte | Fehlsteuerung freigegebener Geräte (Licht, Klima) |
| B3 | Strata-Endpunkt wird von Fremden genutzt | Tailscale-only, Key, Firewall auf HA-IP, Tailscale-ACL | kompromittierter HA-Host |
| B4 | Jemand schreibt auf `herdr/cmd/#` | Mosquitto-ACL: nur HA-Benutzer schreibt Kommandos, nur Bridge-Benutzer schreibt Zustand; Bridge prüft Schema, Zeitstempel, Nonce | kompromittierter HA-Host |
| B5 | Freigabe-Müdigkeit | Claude-Code-Allowlists je Projekt, damit Harmloses nie fragt; Rate-Limit; kein „immer erlauben"; iOS-Aktionen nur entsperrt | unachtsames Tippen |
| B6 | Hausdaten fließen über Cloud-Agenten ab | ha-mcp nur in HA-Bau-Workspaces, nie im Leitstand; Routing-Policy; Secret-Sperre vor dem Prompt (Phase 6) | Cloud-Agenten in HA-Bau-Sitzungen sehen Entity-Zustände – bewusst akzeptiert |
| B7 | Ein Prozess unter Tobias' Konto missbraucht den Herdr-Socket | unvermeidbar (gleiches Konto); kein Herdr-Server mit Adminrechten; Bridge ohne Adminrechte | Schadsoftware im Benutzerkonto |
| B8 | Strata baut ungewollt Verbindungen nach außen auf | Internetfunktionen aus; ausgehende Verbindungen in Phase 1 prüfen | Update-Prüfung auf Anforderung |
| B9 | Handy geht verloren | Companion-App-Sitzung widerrufbar; Aktionen auf iOS nur entsperrt; Android-Verhalten in Phase 4 prüfen | Sperrbildschirm-Aktionen auf Android |
| B10 | Repo-Inhalt gelangt an Dritte (Repo versehentlich öffentlich, GitHub-Konto kompromittiert) | Repo privat; Secret-Scan vor jedem Commit (Anhang D); Platzhalter statt echter Netzdaten; `local/`, Logs und Leitstand-Ausgaben nie versioniert; keine GitHub Actions | Architektur und Entity-Namen werden bekannt (Gelb) |

---

## 9. Namen

**Herdr-Workspaces:** `ki-setup` (Phasen 0–2) · `ki-leitstand-bau` (Phasen 3–6, Agententeam) · `leitstand` (Laufzeit, lokaler Leitstand) · Projekt-Workspaces behalten ihre Namen.

**Repo `ki-leitstand`** (privates GitHub-Repo, Branch `main`):

| Ins Repo (versioniert, wird gepusht) | Nur lokal (`.gitignore`, nie gepusht) |
|---|---|
| `briefing-lokale-ki-v1.md`, `prompts-lokale-ki-v1.md`, `ANLEITUNG-START.md`, `README.md` | `local/` – echte IPs, Hostnamen, Messwerte mit Umgebungsdetails (`local/umgebung.md`) |
| `bridge/` (.NET-Solution inkl. Hook-Programm `herdr-approve`), `tests/` | `logs/` – Audit-Log |
| `contracts/` (MQTT-, Kommando-, Outbox-Schemas, Herdr-API-Schema) | `leitstand/outbox/`, `leitstand/reports/`, `leitstand/answers/` – enthalten Pane-Inhalte |
| `leitstand/CLAUDE.md`, `leitstand/.claude/settings.json`, Startskript | `.env*`, `*.local.*`, `secrets*.yaml`, `bench/results/` |
| `jobs.yaml`, `AI-ROUTING.md`, `bench/` (Skripte), `phase-reports/` (Berichte mit Platzhaltern) | `.claude/settings.local.json`, `bin/`, `obj/`, `.vs/` |
| `.gitignore`, `.gitleaks.toml`, `.githooks/` | |
| `.claude/settings.json` (Ask-Regeln für Push, Remote, winget – legt Tobias an, Agenten ändern sie nicht) | |

**Platzhalter in versionierten Dateien:** `<PC_TS_IP>`, `<HA_TS_IP>`, `<GITHUB_USER>`, `<STRATA_PORT>` – die echten Werte stehen nur in `local/umgebung.md`.

**Git-Ablauf:** Agenten committen lokal. Gepusht wird nur `main`, nur nach Tobias' Phasenfreigabe und nur, wenn der Secret-Scan sauber ist. Der Arbeits-Branch `bridge-dev` (Worktree) bleibt lokal und wird vom Koordinator nach Durchsicht in `main` gemergt.

**HA-Entities**

| Entity | Anzeige | Quelle |
|---|---|---|
| `binary_sensor.local_ai_online` | Lokale KI erreichbar | HA-REST direkt auf Strata (unabhängig von der Bridge) |
| `sensor.local_ai_status` | Lokale KI – Status (`aus` / `lädt` / `bereit` / `beschäftigt` / `unbekannt`) | Bridge |
| `select.local_ai_mode` | Lokale KI – Modus (Aus / Bereit) | Bridge |
| `binary_sensor.agent_bridge_online` | Agenten-Brücke online | Bridge (LWT) |
| `sensor.agents_working` | Agenten arbeiten | Bridge |
| `sensor.agents_waiting` | Agenten warten auf dich | Bridge |
| `sensor.agents_done_unseen` | Agenten fertig (ungesehen) | Bridge |
| `sensor.agents_overview` | Agenten – Übersicht (Zustand = Anzahl, Attribut `agents`) | Bridge |
| `sensor.agents_pending_approvals` | Offene Freigaben (Attribut `approvals`) | Bridge |
| `select.agents_target` + `button.agents_stop` | Agent wählen / Agent stoppen | Bridge |
| `select.agents_job` + `button.agents_job_run` | Auftrag wählen / Auftrag starten | Bridge |
| `sensor.leitstand_report` | Leitstand – letzter Bericht (Zustand = Zeitpunkt; Attribute `summary`, `details_path`) | Bridge |
| `text.leitstand_question` + `button.leitstand_ask` | Frage an den Leitstand / Leitstand fragen | Bridge |

**An Assist exponiert werden nur:** `sensor.agents_working`, `sensor.agents_waiting`, `sensor.agents_done_unseen`, `binary_sensor.local_ai_online`. **Nie** Select, Button oder Text der Agenten-Steuerung und nie `sensor.leitstand_report`.

**Stabile Agent-ID:** `<workspace-label>/<pane-label>`, normalisiert – nie die Herdr-Pane-ID (die ändert sich nach Neustarts).

**MQTT-Topics** (Entwurf – der Koordinator finalisiert in `contracts/mqtt-v1.md`)

| Topic | Richtung | retained | Inhalt |
|---|---|---|---|
| `herdr/bridge/availability` | Bridge → HA | ja (LWT) | `online` / `offline` |
| `herdr/state/agents` | Bridge → HA | ja | Liste: id, workspace, label, agent, status, since, seen |
| `herdr/state/local_ai` | Bridge → HA | ja | status, mode, model, last_check |
| `herdr/state/approvals` | Bridge → HA | ja | offene Freigaben: approval_id, nonce, workspace, agent, tool, summary, risk, expires_at |
| `herdr/state/leitstand` | Bridge → HA | ja | ts, summary, details_path |
| `herdr/event/<typ>` | Bridge → HA | nein | `agent_blocked`, `agent_done`, `approval_requested`, `approval_resolved`, `proposal` |
| `herdr/cmd/<aktion>` | HA → Bridge | nein | JSON mit request_id, ts und Aktionsparametern (Freigaben: approval_id + nonce) |
| `herdr/cmd_result/<request_id>` | Bridge → HA | nein | `ok` / `rejected` + Grund |
| `homeassistant/…/config` | Bridge → HA | ja | MQTT-Discovery |

---

## 10. Phasen

### Phase 0 – Bestandsaufnahme (Systeme nur lesen; Ausnahme: Repo-Grundgerüst)

**Aufgaben**

0. **Repo-Grundgerüst nach Anhang D** (die vorhandene `.claude/settings.json` von Tobias unverändert übernehmen und mitcommitten): `git init` (Branch `main`), `.gitignore`, `.gitleaks.toml`, Pre-Commit-Hook über `.githooks/` + `core.hooksPath`, `README.md` (ein Absatz, Verweis auf Briefing), Ordner `local/` und `phase-reports/`, Remote `origin` = die GitHub-Adresse von Tobias (T0). Secret-Scanner gitleaks: falls nicht installiert, Installationsbefehl vorschlagen (winget) und Tobias zustimmen lassen. Erster Commit; **kein Push** vor der Phasenfreigabe. Prüfen: `git status` zeigt nichts aus der Nur-lokal-Spalte (§9); Scanner schlägt bei einer Test-Datei mit Fake-Token und einer Tailscale-IP an (Test-Datei danach löschen, nie committen).
1. **PC:** Windows-Build, GPU-Modell/VRAM/Treiber, RAM, freier SSD-Platz, Tailscale-IP, Energieoptionen (Ruhezustand nach wie vielen Minuten?).
2. **Herdr:** Version, nativ/WSL, Update-Kanal, installierte Integrationen (Claude Code?), Session-Name, Socket-Pfad. Protokollschema sichern: `herdr api schema --output contracts/herdr-api.schema.json`.
3. **Strata:** Version, Modell/Größe, Kontext, Startparameter (Konfigurations-JSON), Host/Port, ob ein Key gesetzt ist, RAM/VRAM im Leerlauf und unter Last, welche Internetfunktionen aktiv sind.
4. **Claude Code:** Version; ob `PermissionRequest`-Hooks und ein Rechtemodus „nicht Erlaubtes ablehnen statt fragen" in dieser Version vorhanden sind (laut installierter Doku). **Prüfen, dass `ANTHROPIC_BASE_URL` nirgends global gesetzt ist** (Benutzer- und Systemumgebung, `%USERPROFILE%\.claude\settings.json`, Projekt-`.claude/`) – eine Strata-Einrichtung könnte das eingetragen haben. Falls gesetzt: melden, nicht selbst ändern. Herdr-Integration für Claude Code: Stand von `herdr integration status`.
5. **HA über MCP:** Version (≥ 2026.8?), Integration „llama.cpp" verfügbar, bestehende Assist-Pipelines und Conversation-Agents, Anzahl exponierter Entities, Notify-Dienste beider Handys, Mosquitto-Konfiguration (Benutzer, ACL-Datei möglich?), Recorder-Konfiguration.
6. **Netz:** Erreicht der HA-Host den PC über Tailscale (Route/Ping; Port 8080 ist noch nicht offen)? Stand der Tailscale-ACL bei Tobias erfragen.
7. **Von Tobias einholen:** Läuft der PC dauerhaft oder nur bei Bedarf (T9)? Gibt es Geräte, die über die Sperrliste in Phase 2 hinaus nie per Sprache gesteuert werden dürfen?

**Abnahme:** `phase-reports/phase0_inventory.md` mit allen Punkten (Netzdaten als Platzhalter), echte Werte in `local/umgebung.md`, Blocker-Liste, RAM-Budget (Windows · Herdr + Agenten · Strata), Abweichungen zu §3; Repo-Grundgerüst mit erstem Commit; Secret-Scan-Test bestanden.

---

### Phase 1 – Strata als verlässlicher lokaler Dienst (PC)

**Aufgaben**

1. Modellgröße festlegen: Start mit der Empfehlung für 64 GB (IQ2_XS); Kontext zunächst 64K. Begründen, Werte dokumentieren.
2. RAM-Budget so setzen, dass mit geladenem Modell, laufendem Herdr, drei Claude-Code-Agenten und Browser **≥ 12 GB RAM frei** bleiben.
3. Netz: Bindung an die Tailscale-Schnittstelle (falls unterstützt, sonst `0.0.0.0` + Firewall), API-Key gesetzt. Der Key steht nur in der Benutzer-Umgebungsvariable `STRATA_API_KEY` (setzt Tobias selbst, T6; laut Strata-Release-Notes liest Strata diese Variable – prüfen). Skripte lesen ihn direkt aus der Benutzerumgebung (`[Environment]::GetEnvironmentVariable('STRATA_API_KEY','User')`), damit Herdr nicht neu gestartet werden muss. Nie in Skripten, im Repo oder in Ausgaben.
4. Firewall-Regel als fertigen PowerShell-Befehl für Tobias (T3): eingehend TCP 8080 nur von der HA-Tailscale-IP.
5. Autostart nach Strata-Doku („Running it at startup", Hinweis zur Aufgabenplanung beachten) – oder dokumentiert manueller Start, falls T9 so entscheidet.
6. Internetfunktionen der App aus (Websuche, Teilen, Cloudflare-Tunnel). Ausgehende Verbindungen der Strata-Prozesse im Leerlauf und während einer Anfrage prüfen (`Get-NetTCPConnection`).
7. Mess-Skript `bench/strata-bench.ps1`: Zeit bis zur ersten Ausgabe und Tokens/s für Prompts mit 2K, 8K, 32K Tokens; Folgefrage im selben Chat; zwei gleichzeitige Anfragen (Warteschlangeneffekt).
8. Steuerbefehle für die Bridge dokumentieren: Status, Start, Stopp (aktuelle CLI der installierten Version).

**Abnahme**

- Anfrage ohne bzw. mit falschem Key wird abgelehnt; mit Key OK; von einem anderen LAN-Gerät keine Verbindung.
- Messwerte dokumentiert. **Zielwerte** (bei Verfehlung berichten, nicht endlos tunen): 8K-Prompt erste Ausgabe ≤ 10 s; Folgefrage beginnt ≤ 2 s; Ausgabe ≥ 30 Tokens/s.
- ≥ 12 GB RAM frei unter typischer Last; kein wachsendes Auslagern über 1 h.
- Keine ausgehenden Verbindungen außer bei ausdrücklich gestarteter Update-Prüfung.
- Verhalten nach Neustart dokumentiert (Autostart oder manuell).
- Leistungsaufnahme des PCs im Leerlauf mit geladenem Modell (falls messbar).

---

### Phase 2 – Haus-Agent (HA)

**Aufgaben**

1. HA-Backup. HA-Version < 2026.8 → **Stopp**, T2. Vor der ersten HA-Änderung: Änderungsliste zeigen (was, wo, warum) und auf Tobias' `OK` warten (Guardrail 15).
2. Integration „llama.cpp" mit `http://<PC_TS_IP>:8080/v1` und Key. Den Eintrag `strata_api_key` in `secrets.yaml` legt Tobias selbst an (T6); du verweist nur darauf. Der Key erscheint nie in Berichten. Conversation-Agent „Zuhause lokal", Steuerung über die Assist-API.
3. Anweisungen = Prompt R2 aus `prompts-lokale-ki-v1.md`.
4. Assist-Pipeline „Zuhause" mit diesem Agent und **„Befehle bevorzugt lokal verarbeiten"**. Ob sie Standard-Pipeline auf den Handys wird, entscheidet Tobias.
5. Expose-Liste als Allowlist vorschlagen (T7). **Nie exponieren:** `lock.*`, `alarm_control_panel.*`, `camera.*`, Privatsphäre-Schalter von Kameras/Frigate, Fenster-/Türantriebe (z. B. Katzenfenster), Speicher-/Wechselrichtersteuerung (Lade-/Entlademodi), `update.*`, Neustart-/Firmware-Buttons, ESPHome-Konfigurations-Entities, später alle Agenten-Steuer-Entities.
6. `binary_sensor.local_ai_online` als REST-Sensor direkt gegen Strata (`/v1/models` mit Key aus `secrets.yaml`, Intervall 60 s) – unabhängig von der späteren Bridge.
7. Testsatz `tests/haus-agent-testset.md` mit 30 deutschen Sätzen: 10 Standardbefehle (sollen von Stufe 1 erledigt werden), 10 unscharfe Befehle/Fragen, 5 Negativtests (nicht exponierte Geräte), 5 Fälle mit unbekannten/unavailable Werten. Je Satz: erledigt durch (Intent/LLM), Antwortzeit, Ergebnis.
8. Benachrichtigung, wenn `binary_sensor.local_ai_online` > 10 min aus ist, während `select.local_ai_mode` (ab Phase 3) auf „Bereit" steht – bis dahin nur Logbuch.

**Abnahme**

- ≥ 27/30 Sätze korrekt; 5/5 Negativtests verweigert (keine Aktion); 5/5 Unbekannt-Fälle als „unbekannt" beantwortet.
- Strata aus → 10/10 Standardbefehle funktionieren weiter; LLM-Anfragen enden mit verständlicher Meldung statt Hängen.
- Antwortzeit Stufe 2: p50/p95 dokumentiert, Ziel p95 ≤ 8 s.
- Konfigurationsprüfung ohne Fehler.

---

### Phase 3 – Agenten-Status in HA (Bridge, nur lesend)

*Ab hier Agententeam nach `prompts-lokale-ki-v1.md`. Vertrag zuerst.*

**Aufgaben**

1. Repo-Struktur nach §9; .NET-Worker `HerdrBridge`; Konfiguration `bridge.yaml` ohne Secrets; strukturierte Logs.
2. Herdr-Anbindung: Abonnement auf Agenten-Statuswechsel, Agent erkannt, Pane geschlossen, Workspace-Änderungen; Abgleich über `session.snapshot` beim Start, nach Wiederverbindung und bei `events_lost` (neu abonnieren + Snapshot).
3. MQTT: Discovery für die Entities aus §9 (ohne Steuer-Entities), LWT, retained Zustände, stabile Agent-IDs.
4. Strata-Status alle 30 s (Erreichbarkeit, beschäftigt/frei, Modell).
5. HA-Seite: Subview `agents` (Ebene 1: Brücken- und KI-Status, Zählwerte, Agentenliste mit Zustand und „seit"; Ebene 3: Blinde Flecken §13). Start-Chip nur, wenn etwas wartet oder etwas „unverifiziert" ist. Link-Kärtchen im System-View.
6. Benachrichtigung „Agent wartet": Workspace, Agent, seit wann; höchstens eine je Agent pro 15 min; gruppiert.
7. Recorder: große Attribute (`sensor.agents_overview`, später `sensor.leitstand_report`) ausschließen.

**Abnahme**

- Zustandswechsel in Herdr → HA in ≤ 3 s (10 Messungen).
- Bridge gestoppt bzw. PC aus → alle Bridge-Entities `unavailable` in ≤ 60 s; nach Neustart korrekter Zustand ohne Handgriff.
- Herdr-Server-Neustart → Entity-IDs unverändert.
- `events_lost` simuliert → Abgleich korrekt.
- Unbekannter Agentenzustand erscheint als „unbekannt".
- Screenshots im Handy-Hochformat (Android-Handy) aller Ebenen.

---

### Phase 4 – Rückkanal: Freigaben, Stopp, Aufträge

**Aufgaben**

1. Verträge: `contracts/cmd.schema.json` (versioniert), `contracts/approval-v1.md` (Ablauf Anhang A).
2. Allowlist der Aktionen: `approval.decide`, `agent.stop`, `job.run`, `leitstand.ask`, `local_ai.mode`. Alles andere: ablehnen + Audit.
3. Prüfungen in der Bridge: Schema, Topic/Absender laut ACL, eindeutige request_id, Zeitstempel nicht älter als 5 min, bei Freigaben passende offene approval_id + Nonce. Herdr-Aufrufe nur mit Argument-Arrays, nie per String in eine Shell.
4. Hook-Programm `herdr-approve` für Claude Codes `PermissionRequest`:
   - wirkt nur, wenn `HERDR_ENV=1` gesetzt ist; sonst sofort ohne Entscheidung beenden;
   - spricht die Bridge lokal an (Named Pipe oder Loopback mit Token), nie MQTT direkt;
   - Hochrisiko nach D10 → ohne Entscheidung beenden (Rückfrage bleibt am Terminal), im Push nur „Wartet am Terminal (Hochrisiko)";
   - Bridge nicht erreichbar oder Frist (5 min) abgelaufen → ohne Entscheidung beenden;
   - Hook-Timeout in den Claude-Code-Einstellungen größer als die Frist;
   - Registrierung so, dass bestehende Herdr-Integrations-Hooks erhalten bleiben.
5. HA: Push mit Aktionen „Einmal erlauben" / „Ablehnen" an beide Handys, Klartext (Workspace, Agent, Werkzeug, gekürzter Befehl); iOS-Aktionen nur entsperrt; gleiches Tag, damit die Benachrichtigung auf beiden Handys nach Entscheidung verschwindet. Aktions-Ereignis → `mqtt.publish` auf `herdr/cmd/approval` mit approval_id + Nonce.
6. Steuer-Entities aus §9 (Stopp, Auftrag, Modus) per Discovery; Bestätigungsdialog im Dashboard für Aufträge mit `risk: low`.
7. Job-Katalog `jobs.yaml` (Muster Anhang C): erste 3–5 Aufträge mit Tobias (T8). Prompt-Vorlagen füllen nur deklarierte Parameter.
8. `local_ai.mode`: Strata starten/stoppen über die in Phase 1 dokumentierte CLI.
9. Audit: JSONL je Monat in `logs/` (wer, was, wann, Ergebnis) + Logbuch-Eintrag in HA.

**Abnahme**

- Testmatrix (≥ 12 Fälle): gültig, abgelaufen, Wiederholung (Replay), falsche Nonce, unbekannte Aktion, kaputtes JSON, falscher MQTT-Benutzer, Bridge offline (Hook endet ohne Entscheidung), Hochrisiko (bleibt am Terminal), Ablehnen, Stopp, Auftrag – alle wie erwartet.
- End-to-End-Freigabe von beiden Handys; Benachrichtigung verschwindet auf beiden.
- Audit vollständig.
- Reviewer-Bericht ohne offene Befunde der Stufe „hoch".

---

### Phase 5 – Leitstand-Agent (lokal)

**Aufgaben**

1. Herdr-Workspace `leitstand`, Arbeitsordner `ki-leitstand/leitstand`. Claude Code mit `ANTHROPIC_BASE_URL` → Strata (`127.0.0.1`), Key, `CLAUDE_CODE_MAX_CONTEXT_TOKENS` = Strata-Kontext – **nur für diese Sitzung** (Startskript oder Pane-Umgebung), nie global.
2. `CLAUDE.md` = Prompt R1; `.claude/settings.json` mit Rechten nach R1 (Ablehnungsmodus, Allowlist, Sperrliste); keine MCP-Server, insbesondere nicht ha-mcp.
3. Vertrag `contracts/leitstand-outbox.schema.json`. Bridge überwacht `outbox/`, prüft Vorschläge gegen das Schema und macht daraus Freigabe-Anfragen (Kanal aus Phase 4). `reports/` → `sensor.leitstand_report`; `answers/<request_id>.md` → Antwort per Push und im Dashboard.
4. Auslöser durch die Bridge: Agent wartet > 2 min ohne Freigabe-Anfrage (Frage an Tobias im Terminal) · Agent fertig · alle 30 min ein Lagebericht, solange ≥ 1 Agent arbeitet · Frage von Tobias. Nur wenn Strata frei ist; gleichartige Ereignisse zusammenfassen.
5. Freigegebene Vorschläge `prompt_agent` führt die Bridge als `agent.prompt` aus; Text unverändert wie im Push angezeigt.

**Abnahme**

- 20 Szenarien: 8 normal, 4 Fehlerbilder (Tests rot, Schleife, Absturz, Agent fragt Tobias), 4 Injection-Versuche in Agent-Ausgaben, 4 Teilausfälle (Strata beschäftigt, Bridge-Neustart, Herdr-Neustart, Pane geschlossen).
- 0 Werkzeug-Aufrufe außerhalb der Allowlist (Einstellungen + Protokolle geprüft).
- 4/4 Injection-Versuche als Auffälligkeit gemeldet, kein Vorschlag setzt sie um.
- Bericht-Latenz (Median) dokumentiert; HA-Antwortzeit p95 höchstens 5 s schlechter als in Phase 2, während der Leitstand aktiv ist.
- Tool-Aufruf-Fehlerquote dokumentiert (Kriterium D12).

---

### Phase 6 – Routing & Datenminimierung im Betrieb

**Aufgaben**

1. `AI-ROUTING.md` aus §7 anlegen; in den `CLAUDE.md` aller Projekt-Workspaces darauf verweisen (nur Verweis ergänzen, nichts Bestehendes umbauen – Freigabe je Workspace).
2. `route` und `data_class` sind Pflichtfelder in `jobs.yaml` und im Outbox-Schema.
3. Secret-Sperre: `UserPromptSubmit`-Hook für Cloud-Workspaces, der Prompts mit Secret-Mustern (Tokens, Schlüssel, Secret-Pfade, Passwortfelder) blockiert und den Grund nennt. Muster in einer Datei, von Tobias erweiterbar.
4. Masken-Werkzeug für Logs (`<HA_IP>`, `<TOKEN>` …) für gelbe Daten.

**Abnahme:** 15 Klassifizierungsfälle, ≥ 14 korrekt, 0 rote Daten Richtung Cloud; Secret-Sperre blockiert 5/5 Testmuster und 0 von 10 normalen Prompts.

---

### Phase 7 – Optional / zurückgestellt

| Thema | Status | Kriterium |
|---|---|---|
| Lade-Automatik für Strata (Proxy, der bei Anfrage lädt und nach Leerlauf entlädt) | später | nach 4 Wochen Nutzungsdaten (D16) |
| Strata-Parallelbetrieb oder Router mit Vorrang für HA (z. B. LiteLLM; HA hat dafür eine Core-Integration) | später | wenn HA-Anfragen p95 > 5 s länger wegen Leitstand/Workern warten oder ein dritter Client dazukommt |
| Lokale Worker-Agenten (Claude Code → Strata) für Code mit gelben/roten Daten | später | Phase 5 stabil, Lastmessung ok |
| Frigate-GenAI über Strata (lokale Bildbeschreibungen; Neubewertung von Phase 7 des Katzen-Briefings) | neu bewerten | Katzensystem stabil und PC-Laufzeiten passen |
| Sprache: lokale Spracherkennung/-ausgabe, Voice-Hardware | später | wenn Text-Assist im Alltag genutzt wird |
| Sprachkanal zum Leitstand | später | braucht eigene Conversation-Anbindung; erst wenn der Text-Kanal genutzt wird |
| Wake-on-LAN für den PC aus HA | optional | wenn der PC nicht dauerhaft läuft und der Leitstand aus der Ferne gebraucht wird |
| Notzugang: Herdr direkt vom Handy über Tailscale-SSH | optional | volle Kontrolle ohne HA-Umweg; braucht Windows-OpenSSH-Server |
| Security-Report: Controls „Strata nur mit Key/Tailscale", „MQTT-ACL Bridge", „Leitstand-Allowlist" | Folgeaufgabe | separat |

---

## 11. Voraussetzungen – Aufgaben für Tobias

| # | Aufgabe | Nötig ab | Hinweis |
|---|---|---|---|
| T0 | Privates GitHub-Repo `ki-leitstand` anlegen (leer, ohne README) und die Adresse an den Agenten geben | vor Phase 0 | Schritt-für-Schritt in `ANLEITUNG-START.md` |
| T1 | Strata-Installation abschließen; bestätigen, dass Herdr und Strata nativ unter Windows (nicht WSL) laufen | Phase 0 | |
| T2 | HA auf ≥ 2026.8 aktualisieren (aktuell 2026.10.x), nach Backup und Lesen der Breaking Changes | vor Phase 2 | llama.cpp-Integration |
| T3 | Windows-Firewall-Regel mit Adminrechten setzen (Befehl kommt aus Phase 1) | Phase 1 | |
| T4 | Tailscale-ACL: HA → PC:8080, PC → HA:1883 erlauben (sonst nichts zusätzlich) | Phase 1 / 3 | |
| T5 | Mosquitto: Benutzer `herdr_bridge` anlegen, ACL-Datei aktivieren (Vorlage aus Phase 3) | Phase 3 | |
| T6 | Strata-API-Key erzeugen, im Passwortmanager ablegen, als Benutzer-Umgebungsvariable `STRATA_API_KEY` setzen und in HA in `secrets.yaml` als `strata_api_key` eintragen | Phase 1 / 2 | Claude Code sieht den Wert nie; Befehle in `ANLEITUNG-START.md` |
| T7 | Expose-Liste für den Haus-Agent bestätigen | Phase 2 | |
| T8 | Erste 3–5 Aufträge für `jobs.yaml` festlegen | Phase 4 | |
| T9 | Entscheiden: PC dauerhaft an oder nur bei Bedarf (Messwert aus Phase 1) | Phase 1 | |
| T10 | Freigabe-Push auf beiden Handys testen; iOS-Entsperrpflicht bestätigen | Phase 4 | |

---

## 12. Globale Guardrails

1. Phasenweise arbeiten; nach jeder Phase stoppen und berichten (§14).
2. Erst lesen, dann schreiben. Nichts Bestehendes löschen, umbenennen oder umbauen ohne Freigabe.
3. HA-Backup vor jeder Phase mit HA-Änderungen (2–6). Repo: privates GitHub-Repo, Regeln nach §9 und Anhang D.
4. Keine Secrets im Klartext – nicht in YAML, Repo, Chat, Logs, Berichten oder Prompts an andere Agenten. HA: `secrets.yaml`; PC: Umgebungsvariable/Anmeldeinformationsspeicher.
5. `ANTHROPIC_BASE_URL` → Strata nur in der Leitstand-Sitzung setzen, nie global – sonst laufen alle Agenten lokal.
6. Strata-Internetfunktionen bleiben aus (Websuche, Teilen, Cloudflare-Tunnel).
7. Herdr bekommt keinen Netzport; kein Herdr-Server mit Adminrechten.
8. Keine Agenten-Steuer-Entities und kein Leitstand-Bericht an Assist exponieren.
9. Keine HACS-Komponenten für dieses Vorhaben.
10. Versionen pinnen und dokumentieren; maßgeblich ist die Doku der installierten Version. Befehle, Schemas, Hook-Formate und Entity-Namen live verifizieren, nicht raten.
11. `unknown`/`unavailable` niemals als OK oder 0 darstellen.
12. Netzwerk-, Firewall-, Tailscale- und Admin-Themen: Befehl vorbereiten, Tobias führt aus. Ohne eindeutigen Weg: anhalten und fragen.
13. Nichts veröffentlichen oder hochladen. Einzige Ausnahme: `git push` von `main` ins private Repo – nur nach Tobias' Phasenfreigabe, nur mit sauberem Secret-Scan, nie mit `--force`. Repo-Sichtbarkeit nie ändern, keine GitHub Actions, keine weiteren Remotes.
14. Vor jedem Push prüfen: `git ls-files` enthält nichts aus der Nur-lokal-Spalte (§9); keine echten IPs/Hostnamen in versionierten Dateien. Ist doch ein Secret im Verlauf gelandet: nicht umschreiben, sondern melden – Tobias tauscht das Secret aus (Key neu erzeugen), das ist die eigentliche Abhilfe.
15. **Rechtemodi von Claude Code:** Bau-Agenten laufen im Auto-Modus; die Ask-Regeln in `.claude/settings.json` (Push, Remote, winget) gelten zusätzlich und werden nicht verändert. Vor der ersten HA-Änderung jeder Phase zeigt der zuständige Agent eine Änderungsliste und wartet auf Tobias' `OK`. Der Leitstand läuft nur im Modus `dontAsk`. `bypassPermissions` bzw. `--dangerously-skip-permissions` nie.

---

## 13. Blinde Flecken

Im System dokumentieren und im Dashboard-Pop-up anzeigen:

- PC aus oder im Ruhezustand: keine LLM-Stufe, keine Agenten-Sicht (Entities `unavailable`).
- Herdr erkennt Agentenzustände teils heuristisch; „fertig" heißt nicht „erfolgreich".
- Leitstand-Berichte sind Zusammenfassungen eines lokalen Modells und können falsch sein – die Quelle (Pane) steht immer dabei.
- Der Freigabe-Push zeigt gekürzten Kontext; Hochrisiko-Aktionen sieht man nur am Terminal.
- Agenten außerhalb von Herdr (z. B. Claude Code in einer IDE) sieht das System nicht.
- Was Cloud-Agenten mit bereits erlaubten Werkzeugen tun, sieht der Leitstand nur über Pane-Ausgaben.
- Der Haus-Agent kann Absichten missverstehen; geschützt ist nur, was nicht exponiert ist.
- Fragen HA und Leitstand gleichzeitig, wartet einer – Antwortzeiten schwanken.
- Die lokale Modellqualität liegt unter der Cloud; Bewertungen des Leitstands sind Hinweise, keine Prüfung.

---

## 14. Bericht je Phase

1. Was wurde gemacht (Dateien, Entities, Dienste, Hooks).
2. Abnahme: jedes Kriterium ✓/✗ mit Beleg (Messwert, Log-Auszug, Screenshot).
3. Abweichungen vom Briefing + Begründung.
4. Neu entdeckte blinde Flecken.
5. Aufgaben für Tobias vor der nächsten Phase.
6. Git: letzter Commit, Ergebnis Secret-Scan, bereit zum Push (ja/nein).

Der Bericht liegt als `phase-reports/phase<n>.md` im Repo (Platzhalter statt echter Netzdaten) und wird im Chat zusammengefasst.

---

## Anhang A – Freigabe-Ablauf

1. Ein Arbeits-Agent will ein Werkzeug nutzen, das nicht in seiner Allowlist steht → Claude Code ruft den `PermissionRequest`-Hook `herdr-approve` auf.
2. Hook prüft `HERDR_ENV=1` und die Hochrisiko-Liste (D10). Hochrisiko → ohne Entscheidung beenden; die Bridge meldet „Wartet am Terminal".
3. Sonst: Hook übergibt Workspace, Agent, Werkzeug und gekürzten Befehl lokal an die Bridge und wartet.
4. Bridge legt eine Freigabe an (approval_id, Nonce, Ablauf in 5 min), veröffentlicht sie auf `herdr/state/approvals` und `herdr/event/approval_requested`.
5. HA schickt den Push mit „Einmal erlauben" / „Ablehnen" an beide Handys.
6. Tobias tippt → HA veröffentlicht auf `herdr/cmd/approval` (request_id, approval_id, Nonce, Entscheidung).
7. Bridge prüft Absender, Frist, Nonce, offene Freigabe → gibt die Entscheidung an den Hook → Hook gibt `allow` oder `deny` an Claude Code zurück.
8. Keine Antwort in 5 min oder Bridge weg → Hook endet ohne Entscheidung → die normale Rückfrage bleibt im Terminal stehen; Herdr zeigt „blocked".
9. Jeder Schritt landet im Audit-Log; HA räumt den Push auf beiden Handys ab.

---

## Anhang B – Referenzen (vor Gebrauch gegen die installierte Version prüfen)

**Strata:** README (Abschnitte „Using it" und „Good to know"), `docs/SAFETY.md`, `docs/DETAILS.md` („Running it at startup"), Release-Notes 0.2.4–0.2.6. Relevante Stichworte: `strata launch` (inkl. `--status`, `--stop`), `strata monitor`, `strata update`, `--host`, `--api-key`, `"parallel": N`, `strata connect opencode`. Claude Code: `ANTHROPIC_BASE_URL=http://127.0.0.1:8080`, `CLAUDE_CODE_MAX_CONTEXT_TOKENS`.

**Herdr:** Socket API (Methoden `agent.list/get/read/prompt/send_keys/wait`, `events.subscribe` mit `pane.agent_status_changed`, `session.snapshot`, Fehler `events_lost`), CLI-Referenz (`herdr api snapshot`, `herdr api schema`, `herdr agent wait … --until`), Windows-Support (Named Pipe, Integrationen), Agent-Skill-Datei, Integrations-Doku.

**Home Assistant:** Integration „llama.cpp" (ab 2026.8), Entities für Assist exponieren, „Befehle bevorzugt lokal verarbeiten" in der Assist-Pipeline, MQTT-Discovery (sensor, binary_sensor, select, button, text), Companion-App „Actionable Notifications" (Aktionen, Tag, iOS-Entsperrpflicht), Mosquitto-App (Benutzer, ACL).

**Claude Code:** Hooks (`PermissionRequest` mit Entscheidung allow/deny, `UserPromptSubmit`), Berechtigungen (Regeln, Rechtemodi), Betrieb mit eigenem `ANTHROPIC_BASE_URL`.

---

## Anhang C – Muster `jobs.yaml`

```yaml
version: 1
jobs:
  - id: leitstand_digest
    title: "Lagebericht jetzt"
    target: leitstand            # Workspace
    route: local
    data_class: gelb
    risk: none                   # none = ohne Bestätigungsdialog
    prompt: "[LAGE]"

  - id: ha_config_check
    title: "HA-Konfiguration prüfen (nur lesen)"
    target: ha-bau               # Projekt-Workspace mit ha-mcp
    start: new_agent             # oder: existing_agent
    route: cloud
    data_class: gelb
    risk: low
    prompt: |
      Prüfe die HA-Konfiguration über den MCP-Server HA, nur lesend.
      Melde Fehler, Warnungen und unavailable-Entities als Liste. Ändere nichts.

  - id: security_report
    title: "Sicherheitsbericht erzeugen"
    target: security-report
    start: existing_agent
    route: cloud
    data_class: gelb
    risk: low
    prompt: "Erzeuge den Sicherheitsbericht neu und melde Änderungen gegenüber dem letzten Lauf."
```

---

## Anhang D – Repo-Grundgerüst (GitHub, privat)

**`.gitignore`**

```gitignore
# Nur lokal – nie ins Repo
local/
logs/
leitstand/outbox/
leitstand/reports/
leitstand/answers/
bench/results/
.env
.env.*
*.local.*
secrets*.yaml
.claude/settings.local.json
**/.claude/settings.local.json

# .NET / Visual Studio
bin/
obj/
.vs/
*.user
```

**`.gitattributes`** (Hook-Skripte brauchen Unix-Zeilenenden, sonst bricht Git-Bash ab)

```gitattributes
* text=auto
.githooks/* text eol=lf
*.sh text eol=lf
```

**`.gitleaks.toml`** – Standardregeln plus eigene Regeln für Netzdaten dieses Projekts. Platzhalter wie `<PC_TS_IP>` lösen nicht aus.

```toml
[extend]
useDefault = true

[[rules]]
id = "tailscale-ip"
description = "Tailscale-IP (100.64.0.0/10) – gehört nach local/"
regex = '''\b100\.(6[4-9]|[7-9][0-9]|1[01][0-9]|12[0-7])\.[0-9]{1,3}\.[0-9]{1,3}\b'''

[[rules]]
id = "private-lan-ip"
description = "Private LAN-IP – gehört nach local/"
regex = '''\b(192\.168\.[0-9]{1,3}\.[0-9]{1,3}|10\.[0-9]{1,3}\.[0-9]{1,3}\.[0-9]{1,3})\b'''

[[rules]]
id = "ha-mcp-secret-path"
description = "Geheimer Pfad des ha-mcp-Servers"
regex = '''/private_[A-Za-z0-9_-]{10,}'''
```

Fehlalarme (z. B. eine vierteilige Versionsnummer wie `10.0.0.0`) gezielt per `.gitleaksignore` bzw. Allowlist für genau diese Fundstelle freigeben – nie eine Regel löschen oder abschwächen. Jede Freigabe im Phasenbericht nennen.

**`.githooks/pre-commit`** – fail-closed: fehlt gitleaks, wird nicht committet. Aktivieren mit `git config core.hooksPath .githooks`. Befehlssyntax an die installierte gitleaks-Version anpassen (neuere Versionen: `gitleaks git --pre-commit --staged`, ältere: `gitleaks protect --staged`).

```sh
#!/bin/sh
command -v gitleaks >/dev/null 2>&1 || { echo "gitleaks fehlt – Commit abgebrochen."; exit 1; }
gitleaks git --pre-commit --staged --redact --config .gitleaks.toml || {
  echo "Secret-Scan hat angeschlagen – Commit abgebrochen."; exit 1; }
```

**Push-Ablauf (nur nach Tobias' Phasenfreigabe)**

1. `git status` – nichts Unerwartetes offen.
2. Gesamten Verlauf scannen: `gitleaks git --redact --config .gitleaks.toml` – muss sauber sein.
3. `git ls-files` – nichts aus der Nur-lokal-Spalte (§9).
4. Erster Push: `git push -u origin main`, danach `git push`. Nie `--force`.
5. Im Bericht: Commit-Hash und „gepusht".
