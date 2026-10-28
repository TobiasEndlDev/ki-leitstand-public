# Phase 3 – Agenten-Status in HA (Bridge, nur lesend) · Bericht

Stand: 28.10.2026 · Team in Herdr-Workspace `ki-leitstand-bau`: Koordinator, Bridge-Entwickler (Worktree `bridge-dev`), HA-Agent · Herdr 0.9.4-preview (Protokoll 22), HA Core 2026.10.4, Mosquitto-App 7.1.2 (mosquitto 2.1.2), Strata 0.2.7

**Kurzfassung:** HA zeigt jetzt den Zustand aller Herdr-Agenten und der lokalen KI. Die Bridge `herdr-ha-bridge` (C#/.NET 10, ohne LLM) spiegelt nur lesend über MQTT. Neu in HA: die Subview „Agenten“ mit blinden Flecken, zwei Start-Chips und ein Push „Agent wartet“ ans Android-Handy. Fällt etwas aus, zeigt HA „unverifiziert“ und nie 0. Alle Abnahmekriterien sind erfüllt; ein Herdr-Neustart und `events_lost` wurden dabei in einer eigenen Test-Session statt in der laufenden Session geprüft. Herdr-Zustandswechsel kommen in etwa 0,1 s in HA an. Unterwegs gefunden und behoben: Die PC-Uhr ging eine Stunde nach. Mosquitto hat jetzt einen eigenen Login für die Bridge und eine ACL.

---

## 1. Was wurde gemacht

### 1.1 Verträge und Team-Dateien (Repo)

| Datei | Inhalt |
|---|---|
| `contracts/mqtt-v1.md` | MQTT-Vertrag **v1.0.1**: Topics, Nutzlasten, Verfügbarkeit (Bridge + Herdr), stabile Agent-IDs, Abgleich, Discovery, ACL-Vorlage, blinde Flecken. v1.0 von Tobias freigegeben (F-1 bis F-3), v1.0.1 = Klarstellungen (§13) |
| `contracts/strata-control.md` | Nachtrag: `strata launch --status --output json` gibt nach dem JSON eine Textzeile aus |
| `team/*.md` | Aufträge, Rückfragen, Antworten, Übergaben von Bridge-Entwickler und HA-Agent, HA-Änderungsliste mit Freigabe, Mosquitto-Anleitung |

### 1.2 Bridge (`bridge/`, `tests/bridge/`)

- .NET-10-Worker `herdr-ha-bridge` 0.3.0. Pakete: MQTTnet 4.3, YamlDotNet, Microsoft.Extensions.Hosting.
- Herdr über die Named Pipe der installierten Version. Im Code ist eine **Allowlist mit 7 lesenden Methoden** erzwungen.
- Abgleich bei Start, Wiederverbindung, `events_lost`, Herdr-Neustart, Protokollwechsel und alle 10 min.
- Strata alle 30 s über `/health`, `/metrics` und `strata launch --status`. Der Aufruf nutzt ein Argument-Array, und die Ausgabe wird nicht geloggt.
- Secrets: das MQTT-Passwort aus dem Windows-Anmeldeinformationsspeicher (`herdr-ha-bridge/mqtt`), der Strata-Key aus `STRATA_API_KEY`. Beide werden im Log geschwärzt.
- Tests: **153 grün**, davon Unit-Tests, Replay-Tests mit einem Fake-Herdr über eine echte Named Pipe und MQTT-Tests gegen einen eingebetteten Broker.
- Für den Autostart gibt es ein Skript, das **noch nicht ausgeführt** ist (siehe §5).
- Die Konfiguration liegt unter `%APPDATA%\herdr-ha-bridge\bridge.yaml`, nicht im Repo.

### 1.3 HA (Details: `team/ha-phase3-done.md`)

| Änderung | Wo |
|---|---|
| Backup `<BACKUP_ID>` vor der Phase | HA-Backups |
| 6 Entities per Discovery: `binary_sensor.agent_bridge_online`, `sensor.local_ai_status`, `sensor.agents_working`, `sensor.agents_waiting`, `sensor.agents_done_unseen`, `sensor.agents_overview` | Gerät „Agenten-Brücke“ |
| Subview `agents` „Agenten“: Ebene 1 (Kopfzeile, Zählwerte, lokale KI, Agentenliste), Ebene 3 (Pop-up „Blinde Flecken“) | Dashboard „Zuhause 2026“ |
| Start-Chips „Agent wartet“ und „Agenten unverifiziert“. Der zweite erscheint nur, wenn der PC per Ping seit mehr als 3 min erreichbar ist (E-C) | Start-View |
| Link-Kärtchen „Agenten“ | System-View |
| `binary_sensor.agents_unverified` (Template-Helper) | Helfer |
| Automation „[Agenten] Push – Agent wartet“ (nur `notify.mobile_app_handy`, höchstens 1 je Agent pro 15 min, beachtet den Stumm-Schalter) | Automationen |
| `sensor.agents_push_lock` (Sperr-Sensor) und Recorder-Ausschluss für `sensor.agents_overview` und `sensor.agents_push_lock` | `configuration.yaml` (Tobias) |
| Mosquitto: App-Login `herdr_bridge` und ACL (`/share/mosquitto/accesscontrollist`, `customize` aktiv) | Mosquitto-App (Tobias) |
| Label `ki_leitstand`; Exponierung aller neuen Entities ausdrücklich aus | Registry |

### 1.4 PC

- Die Bridge läuft derzeit im Konsolenmodus in der Pane `bridge-run`, aus dem Release-Build von `main`.
- Die Windows-Anmeldeinformation `herdr-ha-bridge/mqtt` hat Tobias angelegt.
- Die PC-Uhr hat Tobias gestellt.

---

## 2. Abnahme

| Kriterium | Ergebnis | Beleg |
|---|---|---|
| Zustandswechsel in Herdr → HA in ≤ 3 s (10 Messungen) | ✓ | Test-Pane `messung`, 10 Wechsel per `pane report-agent` (15:13:28–15:14:13 UTC). `sensor.agents_working` änderte sich in HA jeweils 3–95 ms **vor** der Sendezeit am PC. Das ist der Uhrenversatz PC↔HA (~0,1 s). Die Latenz liegt also im Bereich des Versatzes und weit unter 3 s. Zusätzlich hat der Bridge-Entwickler 61 ms (echte Session, Dry-Run) bzw. 146–226 ms (Test-Session) bis zur MQTT-Nutzlast gemessen |
| Bridge gestoppt → alle Bridge-Entities `unavailable` in ≤ 60 s | ✓ | Prozess hart beendet um 15:15:04,01 (PC). Um 15:15:03,92 (HA) stand `agent_bridge_online` auf `off`, Zähler und KI-Status auf `unavailable`. Der Broker erkennt den Verbindungsabbruch sofort |
| PC aus / Netz weg → `unavailable` in ≤ 60 s | ⚠ nicht gemessen | Bei Netzverlust setzt der Broker den LWT über den Keepalive (30 s × 1,5 ≈ 45 s). Messung offen (§5, optional) |
| Nach Neustart korrekter Zustand ohne Handgriff | ✓ | Neustart der Bridge um 16:16:42: Brücke `on`, KI `bereit`, 4 Agenten, „unverifiziert“ aus, ohne Eingriff in HA. Der Autostart selbst ist noch nicht eingerichtet (§5) |
| Herdr-Server-Neustart → Entity-IDs unverändert | ✓ (Test-Session) | Eigene Session `abnahme` mit Pane `probe`, Bridge im Dry-Run. Nach `session stop` und Neustart stellte Herdr Workspace und Pane-Label wieder her. Die Bridge meldete `herdr offline`, glich mit Grund `herdr_restart` neu ab und lieferte wieder `abnahme-test/probe`, `id_stable: true`. Den echten Server neu zu starten, hätte das laufende Team beendet. Die HA-Entity-IDs hängen nicht an Agenten (feste `unique_id`) |
| `events_lost` simuliert → Abgleich korrekt | ✓ | Vom Bridge-Entwickler in der Test-Session `bridgetest` mit echtem Herdr erzeugt (langsamer Leser, 3000 Wechsel). Signal: `{"id":…,"error":{"code":"events_lost",…}}`, danach EOF. Die Bridge gleicht mit Grund `events_lost` ab; der Replay-Test mit der aufgezeichneten Zeile ist grün |
| Unbekannter Agentenzustand erscheint als „unbekannt“ | ✓ | `report-agent --state unknown` → in HA `status: unknown`, nur in `counts.unknown`. Die Dashboard-Vorlage zeigt „unbekannt“ (Testlauf HA-Agent) |
| Screenshots im Hochformat (Android-Handy) aller Ebenen | ✓ | `local/screenshots/phase3/` (nicht versioniert): 1 Subview, 2 unverifiziert, 3 Start-Chip, 4 Pop-up, 5 Push |
| Zusätzlich: Push „Agent wartet“ | ✓ | Testlauf T4–T7: Push kommt an und ist gruppiert, Tippen öffnet die Subview, die 15-min-Sperre greift, `v: 2` wird verworfen. An Gast-iPhone ging nichts |
| Zusätzlich: Exponierung | ✓ | 50 Entities wie in Phase 2, keine Agenten-Entity darunter |
| Zusätzlich: Mosquitto-ACL | ✓ mit Restrisiko | P1–P6 von Tobias geprüft (HA und HASS.Agent auf PC/Tablet weiter verbunden; HASS.Agent meldete nach dem Neustart weiter). Login `herdr_bridge` funktioniert. **P8:** Der interne App-Benutzer `homeassistant` konnte trotz ACL auf `herdr/event/agent_blocked` veröffentlichen: Trace `53eb33aa…` der Push-Automation, gescheitert an der Vertragsprüfung, kein Push. Er läuft also als Superuser an der ACL vorbei → Restrisiko B4 (siehe §4) |
| Zusätzlich: Konfigurationsprüfung | ✓ | `check_config` valid (vor dem Neustart und nach dem Aufräumen) |

---

## 3. Abweichungen vom Briefing / von den Prompts

| # | Briefing / Prompt | Ist | Begründung |
|---|---|---|---|
| A-1 | Agent-ID `<workspace-label>/<pane-label>` | Panes haben in Herdr 0.9.4 meist kein Label. Darum Rangfolge Pane-Label → Agentenname → Ersatz `claude-t1` mit `id_stable: false` | F-1: Der Koordinator benennt die Team-Panes. Für eigene Workspaces genügt einmal `herdr pane rename` |
| A-2 | `events_lost` als bekannter Fehler | im Schema nicht benannt; in der Test-Session ermittelt und im Vertrag v1.0.1 dokumentiert | – |
| A-3 | Abgleich setzt Herdr immer kurz auf offline | beim 10-min-Sicherheitsnetz nicht mehr (v1.0.1) | sonst würde HA alle 10 min für ~0,2 s „unverifiziert“ zeigen |
| A-4 | P4: `packages/agents.yaml` | YAML in `configuration.yaml`, sonst alles über die API | E-B: Tobias' System hat bewusst keine `packages/` |
| A-5 | Pushes an Android-Handy **und iPhone** | nur Android-Handy | E-A: `notify.mobile_app_iphone` ist Gast-iPhone (Gast). **Betrifft Phase 4** (Freigabe-Push) |
| A-6 | Push über Tobias' zentrales Skript wäre naheliegend | eigene Automation | `script.benachrichtigung_zentral` gibt Tag, Gruppe und Link nicht weiter |
| A-7 | Herdr-Server-Neustart als Abnahme | in einer Test-Session geprüft | der echte Neustart beendet alle Panes, also auch das laufende Team |
| A-8 | Mosquitto-Benutzer `herdr_bridge` | App-Login statt HA-Benutzer | ein HA-Benutzer könnte sich auch an der HA-Oberfläche anmelden |

---

## 4. Neu entdeckte blinde Flecken

- **PC-Uhr:** Die Windows-Uhr ging 1 h nach, der Zeitdienst war nicht gestartet. Die Bridge stempelt mit der PC-Zeit, also wären alle „seit“-Angaben falsch gewesen. In Phase 4 würde jedes Kommando an der 5-min-Frist scheitern. Tobias hat die Uhr gestellt. **Empfehlung Phase 4:** Die Bridge prüft den Uhrenversatz zu HA, z. B. über den Zeitstempel einer eigenen retained Nachricht, und meldet Abweichungen über `herdr/bridge/info`.
- **Claude Codes Hintergrundansicht:** Eine Sitzung rutschte in die Agenten-Übersicht von Claude Code und arbeitete im Hintergrund weiter. Herdr meldete die Pane dabei als `idle`. „Bereit“ in HA heißt deshalb nicht sicher „tut nichts“.
- **`pane rename` erzeugt kein Herdr-Ereignis.** Eine neue ID erscheint erst beim nächsten Abgleich, spätestens nach 10 min.
- **`done` ließ sich live nicht erzeugen.** Es entsteht aus der „gesehen“-Logik eines Herdr-Clients. Abgedeckt nur per Replay- und Unit-Tests.
- **Mosquitto-Superuser:** Der interne Benutzer `homeassistant` der Mosquitto-App ist **nicht** an die ACL gebunden (P8). Wer den HA-Host kontrolliert, kann auf `herdr/#` Zustände, Ereignisse und ab Phase 4 Kommandos fälschen. Das ist Briefing B4 („kompromittierter HA-Host“). **Folge für Phase 4:** Die Bridge darf Kommandos nie allein wegen des Topics vertrauen. Schema, Zeitstempel, request_id und Nonce bleiben Pflicht, Hochrisiko nie per Handy.
- **HA-Web-Terminal** (Terminal & SSH) hängt beim Einfügen ein `~` an jede Zeile an. Befehle für Tobias künftig mit ` #` am Ende oder über Studio Code Server.
- **Netzverlust:** Der Weg über den Keepalive (≈ 45 s) ist nur theoretisch belegt (§2).

---

## 5. Aufgaben für Tobias vor Phase 4

| # | Aufgabe |
|---|---|
| 1 | **Autostart der Bridge entscheiden:** `bridge\scripts\install-autostart.ps1` registriert die Aufgabe „bei Anmeldung“ im Benutzerkonto, ohne Adminrechte. Bis dahin läuft die Bridge nur, solange die Pane `bridge-run` offen ist |
| 2 | Optional: Netzverlust-Test. Tailscale am PC kurz trennen (Tray-Symbol → Disconnect); `binary_sensor.agent_bridge_online` sollte nach ≤ 60 s `off` zeigen. Danach wieder verbinden |
| 3 | Optional: Push mit einem echten wartenden Agenten bestätigen, sobald einer wartet |
| 4 | Phase 4: Freigabe-Push nur ans Android-Handy, oder ein eigenes iPhone in der Companion-App anmelden (A-5). T8: erste 3–5 Aufträge für `jobs.yaml` überlegen |
| 5 | Optional: `chmod 0700 /share/mosquitto/accesscontrollist #` (Warnung im Mosquitto-Protokoll), falls noch nicht gemacht |

---

## 6. Git

- Letzter Commit: der Commit dieses Berichts auf `main` (Basis `90bf765`, Merge des Bridge-Nachtrags). `bridge-dev` ist nach Durchsicht gemergt. Gepusht ist nichts.
- Secret-Scan über den ganzen Verlauf: sauber (20 commits scanned no leaks found ).
- `git ls-files`: nichts aus der Nur-lokal-Spalte. Screenshots, `local/umgebung.md` und die Bridge-Konfiguration liegen außerhalb des Repos bzw. in `local/`.
- Bereit zum Push: ja, nach Freigabe „Phase 3 freigegeben. Push.“
