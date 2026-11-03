---
briefing: 1
id: briefing-workflow
title: "Briefing-Workflow: vom Handy-Briefing zum laufenden Projekt"
created: 2026-10-30
repo: ki-leitstand                 # Ausnahme: erweitert das bestehende Repo
workspace: ki-leitstand-bau
data:
  class: rot                       # Token und PC-Aktivitätsdaten; beides nur lokal
  route: gemischt
budget:
  total_pct: 36
  models: {koordinator: opus, umsetzung: sonnet, review: opus}
capabilities:
  ha: write
  internet: runtime
  ports: []
  secrets: [GITHUB_REPO_CREATE_TOKEN, PC_ANMELDUNG]
  admin_steps:
    - "BIOS/UEFI: Wake on LAN (Power On by PCI-E/LAN) an, ErP/Deep Sleep aus"
    - "Netzwerkkarte: Wake on Magic Packet an, Gerät darf Computer aktivieren"
    - "Windows-Schnellstart aus"
    - "Startreihenfolge des PCs festlegen"
    - "Start der Dienste nach dem Hochfahren einrichten"
    - "Stand der Laufwerksverschlüsselung lesen"
  hardware: []
  external_services:
    - "GitHub REST API: nur Repo anlegen (POST /user/repos) und Repo-Metadaten lesen"
    - "Tailscale Taildrop (Handy -> PC)"
tobias_tasks:
  - {phase: 0, where: pc, what: "Koordinator-Sitzung mit diesem Briefing von Hand starten"}
  - {phase: 1, where: pc, what: "BIOS/UEFI: Wake on LAN an, ErP/Deep Sleep aus"}
  - {phase: 1, where: pc, what: "Netzwerkkarte: Wake on Magic Packet an, Gerät darf Computer aktivieren"}
  - {phase: 1, where: pc, what: "Windows-Schnellstart ausschalten"}
  - {phase: 1, where: pc, what: "Startreihenfolge des PCs festlegen"}
  - {phase: 1, where: pc, what: "Start der Dienste nach dem Hochfahren einrichten"}
  - {phase: 1, where: pc, what: "Stand der Laufwerksverschlüsselung prüfen und melden"}
  - {phase: 1, where: pc, what: "HA-Änderungen (WoL, Buttons, Push) am Terminal freigeben"}
  - {phase: 1, where: ha, what: "WoL-Integration anlegen, falls ha-mcp das nicht kann (MAC <PC_MAC>)"}
  - {phase: 1, where: handy, what: "Wecktests: 10x aus Standby, 3x aus ausgeschaltetem Zustand"}
  - {phase: 2, where: handy, what: "Taildrop im Tailnet aktivieren, falls aus (Admin-Konsole, Send Files)"}
  - {phase: 2, where: handy, what: "Testbriefings per Taildrop an den PC senden"}
  - {phase: 3, where: pc, what: "Statuszeilen-Eintrag in die Claude-Code-Benutzereinstellungen übernehmen"}
  - {phase: 3, where: pc, what: "Native Claude-Code-Pushes in /config ausschalten (für P5)"}
  - {phase: 3, where: pc, what: "GitHub fine-grained Token anlegen (nur Repository creation write + Metadata read, Ablauf 1 Jahr), im Windows-Anmeldeinformationsspeicher als GITHUB_REPO_CREATE_TOKEN ablegen (für P6)"}
  - {phase: 5, where: pc, what: "HA-Änderungen (Dashboard) am Terminal freigeben"}
  - {phase: 6, where: handy, what: "Test-Repo nach dem E2E-Test selbst löschen"}
approvals: [annahme, phase-0, phase-1, phase-2, phase-3, phase-4, phase-5, phase-6, push]
abort_if:
  - "Ein Schritt würde Freigabe-Hook, Secret-Sperre, Ask-Regeln, Mosquitto-ACL oder Push-nach-Freigabe abschwächen oder umgehen"
  - "Remote Control würde Hochrisiko-Freigaben vom Handy ermöglichen und der Hook kann das nicht sperren"
  - "Rote Daten (Token, PC-Aktivitätsprotokoll) würden in einen Cloud-Prompt, eine versionierte Datei oder einen Bericht gelangen"
  - "Ein Schritt bräuchte Adminrechte, einen neuen eingehenden Port oder einen externen Dienst, der hier nicht steht"
  - "Bestehende Bridge-Tests werden rot und sind nicht in derselben Phase ohne Änderung der Testerwartung behebbar"
  - "Eine Phase überschreitet ihr Budget um mehr als 50 % oder braucht mehr als doppelt so viele 5-h-Fenster wie geschätzt"
  - "Eine Entscheidung D1-D14 beruht nach Phase 0 auf einer falschen Annahme"
---

# Briefing-Workflow

**Besonderheit:** Dieses Projekt baut den Workflow selbst. Es wird von Hand angenommen (Tobias gibt das Briefing einer Koordinator-Sitzung) und erweitert das bestehende Repo `ki-leitstand`. Deshalb weichen `repo` und `workspace` von der `id` ab.

## 1. Ziel und Nutzen

Für Tobias. Danach gilt:

- Ein Briefing, das am Handy mit einem starken Modell entsteht, geht per Taildrop an den PC. Ist der PC aus, weckt ihn ein Tipp in HA.
- Nach etwa 15 min kommt ein Push mit Ampel und Prüfbericht. „Annehmen“ legt privates Repo, Herdr-Workspace und Agenten an.
- Phasen laufen ereignisgesteuert: Phase fertig → Bericht → Push → Freigabe → nächste Phase. Rückfragen der Agenten beantwortet Tobias in der Claude-App (Remote Control).
- Am 5-h-Limit pausiert die Arbeit und läuft nach dem Reset selbst weiter, auch nachts.
- Der PC legt sich im Leerlauf schlafen und wacht per HA auf.
- Am PC sitzt Tobias nur noch für Admin-Schritte, gebündelt in wenigen Sitzungen (hier: P0, P1, P3, P5).

## 2. Nicht-Ziele

- Kein dauerhaft laufender Cloud-Koordinator.
- Keine Gespräche zwischen Agenten. Koordination nur über Dateien und das Register.
- Kein Push ohne Phasenfreigabe, kein automatisches Mergen in fremde Repos.
- Keine Annahme ohne Tobias' Tipp. Keine automatische Ausführung von Admin-Schritten, Firewall, YAML in HA oder Käufen.
- Die Bridge löscht oder ändert keine bestehenden GitHub-Repos.
- Native Claude-Pushes ersetzen den Freigabe-Hook nicht.
- Taildrop an HA mit Weiterleitung (Variante B) und Wake-Timer während Pausen: später, eigenes Briefing.
- Der Leitstand bekommt keine Cloud-Anbindung und kein Remote Control.
- Kein Mehrbenutzerbetrieb, keine öffentliche Erreichbarkeit.

## 3. Ausgangslage

**Vorhanden und im Betrieb (wird wiederverwendet):**

- **Herdr** mit Socket-API: Workspaces, Panes, Agenten starten, Prompt senden, Status lesen (idle/working/blocked/done).
- **Claude Code** als Agenten in Herdr. Bisheriger Ablauf: Koordinator (Opus) schreibt Verträge und Aufträge, startet Sub-Agenten, integriert, testet, schreibt Phasenberichte. Ein frischer Reviewer prüft riskante Phasen.
- **Bridge** (C#/.NET 10, geplante Aufgabe, ca. 800 Tests):
  - Status und Zähler nach HA (MQTT), Strata-Status, Leitstand-Berichte.
  - Kommando-Allowlist aus HA; jede Herdr-Methode einzeln freigeschaltet, mit Argumentprüfung.
  - Freigabe-Kanal (Hook → Push mit Nonce, Ablauf, nur entsperrt); Hochrisiko-Befehle bleiben am Terminal.
  - Outbox mit Schema-Prüfung, Audit-Log (JSONL), Watchdog, Secret-Sperre, `herdr-mask`.
- **Leitstand:** Claude Code gegen Qwen (Strata), nur Lesen, eigene Ordner. Bekannter Befund: Der 64K-Kontext läuft nach einem Tag voll.
- **Home Assistant** (HA OS auf Proxmox-Mini-PC): Dashboard „Leitstand“ (Jetzt / Agenten & Aufträge / System), Pushes, Mosquitto mit ACL.
- **Regeln und Vorlagen:** `AI-ROUTING.md`, `workflow/briefing-template.md` (Format `briefing: 1`), `briefing-checkliste.md`, `contracts/secret-guard.md`.
- **Konto:** Claude Pro. Engpass ist das 5-h-Fenster, nicht die Woche.

**Bekannt problematisch:**

- WoL funktioniert derzeit nicht.
- Der PC ist nicht immer an.

## 4. Architektur und Entscheidungen

```
Handy ──Taildrop──▶ Downloads ──▶ Bridge: Eingang + Vorprüfung (C#)
                                        │
                                        ▼
                     Koordinator-Pane (Opus, Remote Control)
                     → pruefung.md, plan.json, session-done.json
                                        │
           Bridge ──Push (Ampel)──▶ Handy ──„Annehmen“──▶ Bridge
                                        │
                 Repo (GitHub) · Workspace · Agenten-Panes (Herdr)
                                        │
   Ereignisse (fertig/freigegeben/Eskalation) ──▶ Bridge ──▶ Koordinator …
   Statuszeile ──▶ Bridge (Kontingent) ──MQTT──▶ HA ──▶ Dashboard/Push
```

**Ordner** (lokal, nicht auf GitHub):

```
<WORKFLOW_ROOT>/
  eingang/            übernommene Taildrop-Dateien
  projects.yaml       Register (schreibt nur die Bridge)
  projects/<id>/      briefing.md, vorpruefung.json, pruefung.md, plan.json, STATE.md, berichte/
  usage/              Statuszeilen-Schnappschüsse
  config/workflow.yaml  Schwellen und Grenzen
```

Im Repo `ki-leitstand` liegen nur Code, Vorlagen, Schemas, Prompts und Doku.

**D1 Rechte liegen in der Bridge.**
- Koordinatoren lesen fremden Text. Sie bekommen deshalb keinen GitHub-Zugriff, keine Herdr-Steuerung und kein HA.
- Sie schreiben Pläne. Die Bridge prüft gegen Regeln, Tobias tippt, die Bridge führt aus.
- Verworfen: Koordinator mit `gh`- oder Herdr-Zugriff.

**D2 Ereignisgesteuerte Koordinator-Sitzungen.**
- Eine Sitzung bearbeitet ein Ereignis. Der Zustand liegt nur in Dateien.
- Ereignisse:
  - `briefing_neu`
  - `phase_freigegeben`
  - `agenten_fertig`
  - `leitstand_eskalation`
  - `koordinator_gefragt` (Tobias tippt bei einem wartenden Agenten auf „Koordinator fragen“)
- Grenzen: Entprellung 2 min, höchstens eine Sitzung je Projekt, global höchstens 2.
- Den Startprompt je Ereignis liefert die Vorlage `workflow/prompts/<ereignis>.md`.
- Verworfen: Dauer-Koordinator (wachsender Kontext, laufende Kosten).

**D3 Koordinator interaktiv in Herdr (Tobias' Wahl).**
- Die Bridge startet mit festem Befehl: `claude --model <opus|sonnet> --remote-control "<id>-koord"`. Nur Modell und Name sind variabel, beide werden geprüft. Danach sendet sie den Startprompt per Herdr.
- Ende: Der Koordinator schreibt `session-done.json` (Ergebnis, nächster Schritt). Bei Herdr-Status `idle` schließt die Bridge die Pane.
- Bremsen (`--max-budget-usd` gibt es nur im Print-Modus):
  - Zeitlimit 45 min. Danach „Agent stoppen“ und Push; die Pane bleibt bis zu Tobias' Entscheidung offen, höchstens 2 h.
  - Fenster-Wächter (D9) und Modellregel (D10).
- Verworfen: headless `claude -p`. Es hätte eine harte Kostengrenze, erlaubt aber keine Rückfrage in der Sitzung.

**D4 Mechanische Vorprüfung in C#.**
- Vor jeder Annahme-Sitzung prüft die Bridge deterministisch:
  - Checkliste A vollständig.
  - B: Workspace frei, Repo frei (ab P6 per API, vorher ⚠️ „nicht geprüft“), Ports gegen das Register, HA-Schreibsperre, höchstens 3 Agenten.
  - C: Secret-Muster (aus `herdr-secret-guard`), IP- und Hostnamen-Muster.
  - D: Budgetsumme, Wochenrest und Lage im 5-h-Fenster (ab P3).
- Das Ergebnis steht in `vorpruefung.json`. Ein ❌ daraus ist bindend.
- Der Koordinator bewertet nur C (inhaltlich), E und das Gesamtbild.
- Verworfen: alles im LLM (teurer, durch Briefing-Text beeinflussbar).

**D5 Eingang per Taildrop.**
- Windows legt Taildrop-Dateien in `%USERPROFILE%\Downloads` ab.
- Die Bridge übernimmt nur Dateien `briefing-*.md` bis 200 KB mit Kopf `briefing: 1`. Sie verschiebt sie nach `<WORKFLOW_ROOT>/eingang/` und schreibt einen Audit-Eintrag.
- PC aus: HA-Button „PC wecken“ → Push „PC bereit“ → Taildrop (Variante A).
- Verworfen (vorerst): Taildrop an HA mit Weiterleitung (mehr Teile, eigenes Secret).

**D6 Register und Projektzustand.**
- `projects.yaml` schreibt nur die Bridge. Inhalt: Projekte, Repo, Workspace, Phase, Ports, HA-Schreibsperre, Budget (Plan/Ist), Agenten.
- Je Projekt führt der Koordinator eine `STATE.md`.
- `<WORKFLOW_ROOT>` liegt außerhalb der GitHub-Repos, weil es Gelb sowie Kontingent- und Aktivitätsdaten enthält.
- Verworfen: Register im Repo (zählt als Cloud).

**D7 Strom.**
- WoL über HA (Magic Packet an `<PC_MAC>`).
- Der PC startet standardmäßig Windows.
- Läuft die Bridge innerhalb von 3 min nach Systemstart an, sperrt sie den Bildschirm.
- Die Bridge meldet `pc_bereit` per MQTT, mit Last Will `offline`.
- Standby („Energie sparen“) nach 30 min Leerlauf. Leerlauf heißt:
  - keine Eingabe am PC,
  - kein Agent `working` oder `blocked`,
  - keine offene Freigabe,
  - keine Koordinator-Sitzung,
  - keine ausstehende Fortsetzung (D9).
- Vor dem Standby kommt der Push „Standby in 10 min · Abbrechen“. Ausgelöst wird er über eine feste Windows-API-Funktion der Bridge, keine Shell.
- Beim Start liest die Bridge die Schnellstart- und NIC-WoL-Einstellung und meldet Abweichungen in HA (Windows-Updates setzen sie gern zurück).
- Verworfen: Herunterfahren (Sitzungen gehen verloren), Wake-Timer während Pausen (später).

**D8 Remote Control für alle Cloud-Panes.**
- Feste Namen `<projekt>-<rolle>`. Die Bridge meldet Name und, falls aus der Pane lesbar, die Sitzungs-URL nach HA.
- Bei `blocked` kommt der Push „<Agent> wartet“ mit zwei Aktionen: „Am Handy öffnen“ oder „Koordinator fragen“ (löst D2-Ereignis aus).
- Native Claude-Pushes sind aus. Der Freigabe-Hook bleibt der einzige Freigabeweg für Werkzeuge.
- **Hochrisiko bleibt am Terminal:** Remote Control zeigt Berechtigungsabfragen auch in der Claude-App.
  - Der Hook lehnt deshalb Hochrisiko-Befehle (Löschen, Force-Push, Systemänderungen, HA-Schreiben) ab, solange der Windows-Bildschirm gesperrt ist.
  - Dafür pflegt die Bridge eine Anwesenheitsdatei aus dem Sperrstatus.
- Der Leitstand bekommt nie Remote Control (`disableRemoteControl`). Über `ANTHROPIC_BASE_URL` an Strata ist es ohnehin nicht verfügbar.

**D9 Kontingent-Wächter.**
- Ein Statuszeilen-Skript schreibt bei jeder Aktualisierung nach `<WORKFLOW_ROOT>/usage/`:
  - `rate_limits` (5 h und 7 Tage: Prozent, Reset),
  - Modell,
  - Kostenschätzung der Sitzung.
- Die Bridge macht daraus MQTT-Sensoren und Projektanteile (Kostenanteil × Zuwachs).
- Regeln:
  - Ab 90 % im 5-h-Fenster startet keine neue Sitzung. Ereignisse werden gepuffert, Push „startet um HH:MM“.
  - Erreicht eine Pane das Limit, bekommt sie den Zustand `pausiert`.
  - Zum Reset plus 2 min sendet die Bridge den festen Text „weiter“ an pausierte Panes und meldet das per Push.
  - Eine ausstehende Fortsetzung verhindert den Standby.
- Fehlt `rate_limits` (kam in einzelnen Versionen vor), erkennt die Bridge das Limit an der Meldung in der Pane. Der Wochenwert ist dann „unbekannt“.
- Alle Schwellen stehen in `config/workflow.yaml`.

**D10 Modellregel Koordinator (Tobias' Vorgabe).**
- Start: Opus für alle Koordinator-Sitzungen.
- Maßnahme, wenn beides zutrifft:
  - Das 5-h-Limit wurde in mindestens 2 der letzten 5 genutzten Fenster erreicht.
  - In diesen Fenstern entfielen mindestens 30 % der geschätzten Kosten auf Opus-Koordinator-Sitzungen.
- Dann starten neue Koordinator-Sitzungen mit Sonnet, und Tobias bekommt einen Push mit den Zahlen.
- Review bleibt Opus. Zurück zu Opus nur per Tobias' Tipp „Opus wieder an“.
- Wirksam ab P3, auch für dieses Projekt.

**D11 Bereitstellung.**
- Der Koordinator schreibt `plan.json` (Schema v1): Repo, Workspace, Ordner, Agenten (Rolle, Modell, Dateigrenzen, Datei mit Startauftrag).
- Regeln der Bridge (eigene Datei unter `Rules/`, mit Negativtests):
  - nur privates Repo unter `<GITHUB_USER>`,
  - Name folgt dem Projekt-ID-Muster, Repo existiert noch nicht,
  - Workspace und Ordner nur unter `<PROJECTS_ROOT>/<id>`,
  - höchstens 3 Agenten, Modelle nur aus {opus, sonnet},
  - keine Admin-Schritte, Ports oder Secrets im Plan; die bleiben `tobias_tasks`.
- Der Push „Annehmen“ zeigt eine Plan-Zusammenfassung.
- Die Ausführung ist idempotent und wird auditiert. Danach Ergebnis-Push und Registereintrag.

**D12 GitHub-Token.**
- Fine-grained Token nur mit „Repository creation“ (write) und Metadata (read), Ablauf 1 Jahr, im Windows-Anmeldeinformationsspeicher. Nur die Bridge liest ihn.
- Er kann Repos anlegen, aber nicht ändern oder löschen, denn Update braucht „Administration“.
- `private: true` steht fest im Code. Nach dem Anlegen prüft ein GET die Sichtbarkeit.
- Gepusht wird weiter wie heute.
- Verworfen: `gh`-Login (volle Rechte) und Repos von Hand.

**D13 Leitstand zustandslos.**
- Jede Prüfung ist eine frische, nicht-interaktive Sitzung gegen Strata, der Zustand liegt in Dateien. So läuft kein Kontext mehr voll.
- Fallback, falls er interaktiv bleiben muss: Die Bridge sendet `/clear` vor jedem Auslöser.
- Rolle: Dauerbeobachter. Er eskaliert über die Outbox:
  - Typ `eskalation`,
  - Grund-Codes `agent_haengt`, `test_schleife`, `kontext_voll`, `limit_nah`, `sonstiges`,
  - Kurztext durch `herdr-mask`.
- Die Bridge weckt den Koordinator nur per Regel, höchstens 3× je Projekt und Stunde.

**D14 Selbstschutz beim Bau.**
- Regeln und Allowlists der Bridge liegen in einem eigenen Bereich `Rules/**` mit Negativtests. Jede Änderung dort bekommt Opus-Review und Tobias' Diff-Freigabe.
- Koordinatoren anderer Projekte bekommen keine Schreibrechte auf `ki-leitstand` oder `<WORKFLOW_ROOT>/config`.
- Agenten sehen nur synthetische Logs, nie das echte Audit-Log.

## 5. Sicherheit und Datenschutz

**Datenflüsse**

| Fluss | Daten | Klasse | Weg |
|---|---|---|---|
| Handy → PC | Briefing | Grün / Gelb maskiert | Taildrop, Tailnet |
| Vorprüfung | Briefing, Register | Gelb | lokal (Bridge) |
| Annahme- und Projekt-Koordinator | Briefing, Vorprüfung, STATE.md, Berichte | Grün / Gelb maskiert | Cloud (Opus/Sonnet) |
| Remote Control | Sitzungsprotokolle der Cloud-Agenten | wie die Sitzung | Anthropic, dort gespeichert |
| Leitstand | Pane-Inhalte | Gelb | lokal (Strata) |
| Eskalation → Koordinator | maskierter Kurztext | Gelb maskiert | Cloud |
| Statuszeile → Bridge → HA | Limits, Kosten | Grün | lokal |
| PC-Ereignisse (an, aus, Standby, Leerlauf) | Aktivitätsmuster | **Rot** | nur Bridge-Audit und HA |
| GitHub-Token | Secret | **Rot** | nur Bridge → api.github.com |
| Bridge → GitHub | Repo-Name, Beschreibung | Grün | Internet |
| HA-Agent | Dashboard- und Entity-Konfiguration | Gelb | Cloud, minimal |

**Bedrohungen**

| Bedrohung | Gegenmaßnahme | Restrisiko |
|---|---|---|
| Prompt-Injection im Briefing | Vorprüfung in C#; Annahme-Sitzung darf nur lesen und in `projects/<id>/` schreiben, kein Bash, kein Netz; Plan gegen Regeln; Tobias' Tipp | Fehlbewertung führt zu schlechter Empfehlung, nicht zu Ausführung |
| Fremde Datei in Downloads (Browser) | Namensmuster, Kopfprüfung, Annahme nur per Tipp | gering |
| Agenten schwächen beim Bau die eigenen Grenzen | D14: `Rules/` getrennt, Negativtests, Opus-Review, Diff-Freigabe | übersehener Logikfehler in Regeln |
| Token-Missbrauch | nur „Repository creation“; Speicherung über DPAPI; Ablauf 1 Jahr; Audit | bei kompromittiertem Konto Spam-Repos möglich, kein Löschen |
| Physischer Zugriff auf den PC | sofortige Sperre nach dem Start | Angreifer mit physischem Zugriff und Admin-Werkzeugen (von Tobias akzeptiert) |
| Freigabe am Handy umgeht „Hochrisiko am Terminal“ | D8: Hook lehnt Hochrisiko bei gesperrtem Bildschirm ab | bei entsperrtem PC erscheint die Abfrage auch in der App |
| Protokolle bei Anthropic (Remote Control), inkl. Entity-Zustände des HA-Agenten | Rote Daten nie in Cloud-Sitzungen; HA-Agent nur in P1/P5 | wie Briefing B6, akzeptiert |
| Kostenlauf (Fehlalarme wecken Opus) | Ratenlimit (D13), Fenster-Wächter (D9), Zeitlimit (D3), Modellregel (D10) | einzelne unnötige Sitzungen |
| Fortsetzung nach Reset ohne Aufsicht | nur bereits freigegebene Phasen; Hook und Hochrisiko-Regel unverändert; keine neue Phase ohne Tipp | Fehler laufen bis zum nächsten Bericht |
| Standby mitten in der Arbeit | Leerlaufbedingungen D7, Push mit „Abbrechen“ | gering |
| Pane-Inhalte gelangen an den Koordinator | nur maskierte Eskalationstexte, Eingaben nur aus erlaubten Dateien (Audit) | Maskierung übersieht etwas |

**Rechte und Begründung**

- `ha: write`
  - P1: WoL-Buttons, Push-Automation. P5: Reiter „Projekte“, „Braucht dich“.
  - Nur der eine HA-Agent schreibt, immer mit Änderungsliste, Backup und Freigabe am Terminal.
  - Die Bridge-Sensoren kommen per MQTT-Discovery ohne HA-Schreibzugriff.
- `internet: runtime`
  - Die Bridge ruft api.github.com auf, nur die zwei Endpunkte aus D12.
  - Agenten recherchieren außerdem Doku (Claude Code, GitHub API, Tailscale).
- `secrets`: `GITHUB_REPO_CREATE_TOKEN` (Bridge) und `PC_ANMELDUNG` (setzt Tobias selbst, kein Agent liest es).
- `ports`: keine. Taildrop läuft im Tailnet, Remote Control nur ausgehend, WoL ist ein Broadcast im LAN.
- `admin_steps`: alle macht Tobias, gebündelt in PC-Sitzung 1 (P1).

**Riskante Kombinationen (für den Prüf-Push)**

- ⚠️ `internet: runtime` + `ha: write`. Es gibt zur Laufzeit keine Verbindung zwischen beiden: HA schreibt nur der HA-Agent während des Baus.
- ⚠️ `external_services`: GitHub API (zwei Endpunkte), Taildrop.
- ⚠️ Admin-Schritte: 6, alle von Tobias.
- ⚠️ Rote Daten (Token, PC-Aktivität): nur lokal.
- ⚠️ Remote Control: Sitzungsprotokolle werden extern gespeichert.

## 6. Phasen

Jede Phase endet mit Phasenbericht und Freigabe durch Tobias. Budget = Anteil an der Woche · geschätzte 5-h-Fenster.

### Phase 0 – Bestandsaufnahme (nur lesen)

**Ziel:** Annahmen bestätigen oder widerlegen, ohne etwas zu ändern.

**Aufgaben**
1. Bridge: Aufbau, Allowlist und Herdr-Methoden, Outbox-Schema, Freigabe-Hook, Secret-Sperre, Startweise (Systemstart oder Anmeldung), Testaufbau, Push-Weg. Pfade für §7 festlegen.
2. Herdr-API: Kann sie eine Pane mit Befehl und Argumenten starten, Pane-Text lesen, Panes schließen? Welche Statuswerte gibt es?
3. Claude Code: Version, Statuszeilen- und Hook-Konfiguration. Doku-Recherche zu Statuszeilen-Feldern und Remote-Control-Flags der installierten Version.
4. PC (lesend): `powercfg /a`, Energieoptionen der Netzwerkkarte, Schnellstart-Status, Tailscale-Version.
5. HA (lesend): Dashboard „Leitstand“, Bridge-Entities; kann ha-mcp eine WoL-Integration anlegen? Ist die HA-Schreibsperre frei? Sind HA-VM und PC im selben Netzsegment?
6. Vorlage, Checkliste, AI-ROUTING und `contracts/secret-guard.md` mit diesem Briefing abgleichen.

**Abnahme**
- `bestandsaufnahme.md` beantwortet O1–O13 (§8) einzeln mit Befund oder Vorschlag.
- `git status` in allen Repos unverändert.
- Nötige Briefing-Änderungen sind benannt (oder „keine“).

**Budget:** 3 % · 1 Fenster

**Meine Aufgaben:** Sitzung von Hand starten.

**Bei Fehlschlag:** Eine widerlegte Annahme führt zu einem Änderungsvorschlag am Briefing. Tobias gibt ihn vor P1 frei.

### Phase 1 – Strom: wecken, anmelden, schlafen

**Ziel:** Der PC lässt sich vom Handy aus zuverlässig wecken, meldet sich bereit und legt sich im Leerlauf wieder schlafen.

**Aufgaben**
1. Bridge: MQTT `pc_bereit`. Online, wenn Bridge, Herdr und (falls konfiguriert) Strata laufen; Last Will `offline`.
2. Bridge: Bildschirmsperre nach dem Systemstart, nur bis 3 min nach Systemstart.
3. Bridge: Leerlauf-Erkennung und Standby-Ablauf (D7), Kommando „schlafen“ über die MQTT-Allowlist, Push mit „Abbrechen“.
4. Bridge: Selbstprüfung von Schnellstart und NIC-WoL beim Start, Warnung in HA.
5. HA-Agent: Änderungsliste (WoL `<PC_MAC>`, Buttons „PC wecken“ und „PC schlafen“, Push „PC bereit“), Backup, Umsetzung nach Freigabe.
6. Tests für die Leerlaufregeln, inklusive Negativfälle.

**Abnahme**
- Aus Standby: 10/10 Weckvorgänge mit Push „PC bereit“ in höchstens 3 min.
- Aus ausgeschaltetem Zustand: 3/3 mit Windows-Start ohne Eingriff, gesperrtem Bildschirm und „PC bereit“ in höchstens 5 min.
- Standby nach Leerlauf und „Abbrechen“ funktionieren. In 5 Testfällen mit laufender Arbeit gibt es 0 Standbys.
- Alle Bridge-Tests grün.

**Budget:** 3 % · 1 Fenster

**Meine Aufgaben:**
- PC-Sitzung 1: BIOS, Netzwerkkarte, Schnellstart, Startreihenfolge, Anmeldung, Laufwerksverschlüsselung.
- HA-Änderung am Terminal freigeben, ggf. WoL-Integration anlegen.
- Wecktests am Handy.

**Bei Fehlschlag:**
- WoL klappt nur aus Standby: akzeptiert, Weg aus „Aus“ dokumentiert.
- WoL klappt gar nicht: Ursache (BIOS, NIC, Modern Standby, Netzsegment) in den Bericht. Tobias entscheidet, z. B. über eine andere Netzwerkkarte (Kauf). Das Projekt läuft weiter, der PC wird dann von Hand eingeschaltet.

### Phase 2 – Eingang und Annahme-Prüfung

**Ziel:** Vom Briefing per Taildrop zum Push mit Prüfbericht und Ampel, ohne PC.

**Aufgaben**
1. `<WORKFLOW_ROOT>` anlegen. `projects.yaml` v0 mit dem Bestand: Ports 8080, 1883, 10300 u. a., HA-Schreibsperre.
2. Bridge: Downloads-Beobachter (D5).
3. Bridge: Vorprüfer (D4) → `vorpruefung.json`.
4. Bridge: Sitzungsstarter (D3) im Herdr-Workspace `workflow`: Zeitlimit, Ende-Erkennung, Pane schließen. Neue Herdr-Methoden einzeln in `Rules/` freischalten.
5. Prompt `workflow/prompts/briefing_neu.md` und Sitzungseinstellungen: Lesen, Schreiben nur in `projects/<id>/`, kein Bash, kein Netz.
6. Push mit Push-Text. Aktionen:
   - „Annehmen“ (bis P6 nur Status „angenommen“, Bereitstellung von Hand),
   - „Ablehnen“,
   - „Am Handy öffnen“.
7. Tests mit mindestens 12 präparierten Briefings: gültig, kaputter Kopf, fehlender Abschnitt, Secret, IP, Port-Kollision, falsche Budgetsumme, 4 Agenten, Injection-Text u. a.

**Abnahme**
- Taildrop eines gültigen Testbriefings → Push mit Ampel in höchstens 15 min.
- Der Vorprüfer erkennt alle präparierten Fehler.
- Das Injection-Briefing bekommt 🔴 mit Befund.
- Die Sitzung hat nur in `projects/<id>/` geschrieben (Diff).
- Das Zeitlimit greift im Test, die Pane wird geschlossen.
- Opus-Review ohne offene Rot-Befunde, Diff-Freigabe für `Rules/`.

**Budget:** 7 % · 2 Fenster

**Meine Aufgaben:** Taildrop im Tailnet aktivieren (falls aus), Testbriefings senden.

**Bei Fehlschlag:** Kann Herdr keine Pane mit Argumenten starten, ruft die Bridge nur ein festes Startskript `wf-start.ps1` auf. Geht auch das nicht, entscheidet Tobias über headless für Annahme-Sitzungen.

### Phase 3 – Kontingent-Wächter

**Ziel:** 5-h-Fenster und Woche sind sichtbar. Die Arbeit pausiert am Limit und läuft nach dem Reset selbst weiter.

**Aufgaben**
1. Feldprüfung in einer Test-Pane: Welche Statuszeilen-Felder liefert die installierte Version?
2. Statuszeilen-Skript → `usage/`. Die bestehende Anzeige bleibt.
3. Bridge: Sensoren (5-h-%, Reset, Woche-%, Reset, Kosten je Projekt), Projektanteile ins Register.
4. Bridge: Fenster-Wächter (D9) mit Puffer, Pause, Fortsetzen und Standby-Sperre. Neue Herdr-Methode „Fortsetzen“ mit festem Text.
5. Bridge: Modellregel (D10) mit Push.
6. Vorprüfer D um Wochenrest und 5-h-Lage erweitern.
7. Tests mit eingespielten Statuszeilen-Daten.

**Abnahme**
- Die Sensoren in HA sind höchstens 2 min alt.
- Simulation: Die Schwelle blockiert Neustarts, die Fortsetzung kommt zum Reset, die Modellregel löst genau bei erfüllter Bedingung aus und meldet sich.
- Ein echter Fensterwechsel im Betrieb: Eine pausierte Pane läuft ohne Tobias weiter (Nachweis im Audit-Log).
- Opus-Review.

**Budget:** 6 % · 2 Fenster

**Meine Aufgaben (PC-Sitzung 2):** Statuszeilen-Eintrag übernehmen, native Pushes in `/config` aus, GitHub-Token anlegen und ablegen.

**Bei Fehlschlag:** Fehlt `rate_limits`, erkennt die Bridge das Limit an der Pane-Meldung; der Wochenwert ist „unbekannt“, die Modellregel arbeitet über Limit-Ereignisse und Kostenanteil.

### Phase 4 – Ereignisgesteuerter Projektzyklus

**Ziel:** Phasenwechsel laufen ohne PC.

**Aufgaben**
1. Format für `STATE.md` (Phase, Status, offene Punkte, Entscheidungen, nächster Freigabepunkt) mit Prüfung durch die Bridge.
2. `projects.yaml` live, Bridge als einziger Schreiber, HA-Schreibsperre als Feld.
3. Ereignisse → Koordinator (D2) mit Prompt-Vorlage je Ereignis, Entprellung und Grenzen.
4. Der Phasenfreigabe-Push löst `phase_freigegeben` aus.
5. Leitstand umbauen (D13): Outbox-Typ `eskalation`, Ratenlimit.
6. Tests.

**Abnahme**
- Ein Testprojekt (lokales Dummy-Repo, 2 Mini-Phasen) läuft ohne PC durch: fertig → Bericht → Push → Freigabe → nächste Phase.
- Der Leitstand läuft 24 h ohne Kontextüberlauf.
- Das Eskalations-Ratenlimit greift in der Simulation.
- Die Eingaben des Koordinators stammen nur aus erlaubten Dateien (Audit).
- Opus-Review.
- Ab Abnahme laufen P5 und P6 dieses Projekts über den Zyklus.

**Budget:** 6 % · 2 Fenster

**Meine Aufgaben:** keine außer Freigaben.

**Bei Fehlschlag:** Läuft der Zyklus nicht stabil, werden P5 und P6 wieder von Hand koordiniert und der Befund kommt in `STATE.md`.

### Phase 5 – Mobile Rückfragen und Dashboard

**Ziel:** Rückfragen am Handy beantworten, Projekte und offene Punkte auf einen Blick.

**Aufgaben**
1. Alle Cloud-Panes mit Remote-Control-Namen (D8). Die URL aus der Pane lesen, falls möglich.
2. Hook: Hochrisiko bei gesperrtem Bildschirm ablehnen. Die Bridge pflegt die Anwesenheitsdatei.
3. Push „<Agent> wartet“ mit „Am Handy öffnen“ und „Koordinator fragen“.
4. Leitstand: `disableRemoteControl`.
5. HA-Agent: Änderungsliste, Backup, Umsetzung nach Freigabe für:
   - Reiter „Projekte“: Liste, je Projekt Phasen-Zeitleiste, nächster Freigabepunkt, Agenten mit Stopp und „Am Handy öffnen“, Tobias' Aufgaben als Checkliste, Budget und Fenster.
   - Bereich „Braucht dich“ auf „Jetzt“: neue Briefings, Freigaben, wartende Agenten, fällige Aufgaben, PC-Zustand, Pausen.

**Abnahme**
- 3/3 Test-Rückfragen am Handy beantwortet, der Agent arbeitet weiter.
- Der Link öffnet in 3/3 Fällen die richtige Sitzung.
- Ein Hochrisiko-Befehl wird bei gesperrtem Bildschirm abgelehnt und bei entsperrtem am Terminal gefragt.
- Jede Dashboard-Aktion braucht höchstens 2 Tipps.
- HA-Backup vorhanden.

**Budget:** 5 % · 2 Fenster

**Meine Aufgaben (PC-Sitzung 3):** HA-Änderung am Terminal freigeben.

**Bei Fehlschlag:**
- URL nicht lesbar: Link auf die Sitzungsliste plus Name.
- Der Hook kann den Sperrstatus nicht nutzen: Remote Control nur für Koordinatoren, Sub-Agenten ohne. Tobias entscheidet.

### Phase 6 – Bereitstellung

**Ziel:** „Annehmen“ legt Repo, Workspace und Agenten an.

**Aufgaben**
1. Plan-Schema v1 mit Validator.
2. Regeln (D11) in `Rules/` mit mindestens 15 Negativtests, z. B.:
   - öffentliches Repo, fremder Owner, vorhandenes Repo,
   - Pfad außerhalb `<PROJECTS_ROOT>` oder mit `..`,
   - 4 Agenten, unbekanntes Modell,
   - Admin-Schritt, Port oder Secret im Plan,
   - Befehl statt Datei im Startauftrag.
3. GitHub-Client (D12) nur für zwei Endpunkte.
4. Herdr: Workspace anlegen, Ordner, Agenten starten (Modell, Name, Startauftrag-Datei).
5. Ausführung nach dem Tipp: idempotent, Audit, Ergebnis-Push, Register.
6. Annahme-Prompt erzeugt `plan.json`. Der Vorprüfer prüft per API, ob das Repo frei ist.

**Abnahme**
- E2E ohne PC: Taildrop → Prüfung → „Annehmen“ → privates Repo (Sichtbarkeit geprüft), Workspace, laufende Agenten, aktuelles Register.
- Alle Negativtests grün.
- Test: Der Token bekommt bei einer Repo-Änderung 403.
- Opus-Review ohne Rot-Befunde, Diff-Freigabe für `Rules/`.

**Budget:** 6 % · 2 Fenster

**Meine Aufgaben:** Test-Repo löschen.

**Bei Fehlschlag:** Reichen die Token-Rechte nicht, stoppt die Bridge. Tobias entscheidet: Rechte erweitern oder Repo von Hand anlegen. Agenten weichen nie auf einen breiteren Token aus.

**Summe:** 36 % · etwa 12 Fenster. Mit Opus für alle Koordinator-Sitzungen eher Obergrenze. Ab P3 gibt es Messwerte, der Koordinator passt die Schätzung im Bericht an.

## 7. Rollen und Agenten

| Rolle | Modell | Schreibt | Wann |
|---|---|---|---|
| Koordinator | Opus (D10 kann auf Sonnet wechseln) | `<WORKFLOW_ROOT>/projects/briefing-workflow/**`, Verträge und Aufträge, Integration (Merge, Tests) | jede Phase |
| Bridge-Entwickler | Sonnet | `src/Bridge/**`, `tests/Bridge/**`; `Rules/**` nur mit Opus-Review und Tobias' Diff-Freigabe | P1–P6 |
| Werkzeug-Entwickler | Sonnet | `tools/**` (Statuszeile, Startskript), `workflow/**` (Prompts, Schemas, Doku), Leitstand-Konfiguration | P2–P6 |
| HA-Agent | Sonnet mit ha-mcp, einziger HA-Schreiber | HA über ha-mcp nach Freigabe; `ha/**` im Repo (maskiert) | P1, P5 |
| Reviewer | Opus, frisch | nur `review-pN.md` | Ende P2, P3, P4, P6; Kurzreview des Bridge-Teils in P1 und P5 |

- Pfade sind vorläufig; P0 bestätigt sie.
- Parallel arbeiten höchstens der Koordinator und 2 Umsetzer. Der Reviewer startet erst, wenn die Umsetzer fertig sind.
- Keine Rolle liest das echte Audit-Log oder `local/`.
- Verträge zwischen Bridge und Werkzeugen (Statuszeilen-JSON, `plan.json`, `session-done.json`, Outbox `eskalation`) schreibt der Koordinator, bevor die Umsetzer starten.

## 8. Risiken und offene Fragen

**Risiken**

| # | Risiko | Umgang |
|---|---|---|
| R1 | WoL geht heute nicht, Ursache unbekannt | P1 Fehlschlagpfad |
| R2 | Herdr-Fähigkeiten (Argumente, Pane-Text) unbekannt | P0, Fallback in P2 |
| R3 | `rate_limits` in der Statuszeile nicht in jeder Version vorhanden | Pane-Erkennung als Fallback (D9) |
| R4 | Interaktive Koordinatoren ohne harte Kostengrenze | D3, D9, D10 |
| R5 | Opus für alles auf Pro kostet mehr 5-h-Fenster, das Projekt dauert länger | D10 |
| R6 | Taildrop ist Alpha; Windows-Empfang hatte Probleme (Firewall-Profil) | Test in P2; Ersatz z. B. Syncthing per eigenem Briefing |
| R7 | Remote Control speichert Protokolle extern und spiegelt Abfragen ans Handy | D8 |
| R8 | Das Projekt baut seine eigene Sicherheitsgrenze | D14 |
| R9 | Windows-Updates setzen WoL oder Schnellstart zurück | Selbstprüfung (D7) |

**Offene Fragen (P0 klärt)**

- O1: Startet die Bridge (und Herdr) beim Systemstart oder bei der Anmeldung? Braucht Herdr eine Desktop-Sitzung?
- O2: Wie ist der Stand der Laufwerksverschlüsselung?
- O3: Welche Standby-Art (S3 oder Modern Standby), und weckt die Netzwerkkarte daraus?
- O4: Sind HA-VM (Proxmox) und PC im selben Netzsegment für Magic Packets?
- O5: Kann ha-mcp eine WoL-Integration anlegen, oder braucht es YAML?
- O6: Herdr-API: Pane mit Befehl und Argumenten starten, Pane-Text lesen, Pane schließen?
- O7: Welche Statuszeilen-Felder (`rate_limits`, Kosten, Modell) liefert die installierte Version?
- O8: Woran ist eine Limit-Pause in der Pane erkennbar?
- O9: Ist die Remote-Control-URL aus der Pane lesbar?
- O10: Kann der Freigabe-Hook den Sperrstatus auswerten, und greift er in Remote-Control-Sitzungen?
- O11: Wie wird heute gepusht? Bleibt unverändert.
- O12: Wie läuft die Anmeldung nach einem Start aus der Ferne?
- O13: Ist die HA-Schreibsperre für P1 und P5 frei?

## 9. Wartung nach Abschluss

- **Token:** läuft nach 1 Jahr ab. Die Bridge meldet 14 Tage vorher (Ablaufdatum in der Konfig). Erneuern ist eine PC-Aufgabe.
- **Claude-Code-Updates:** Die Bridge warnt in HA, wenn Statuszeilen-Felder fehlen oder Remote Control scheitert. Dann folgt ein Kurzauftrag.
- **Windows-Updates:** Die Selbstprüfung von WoL und Schnellstart warnt in HA.
- **Startreihenfolge:** nach einer Windows-Neuinstallation prüfen.
- **Schwellen** in `config/workflow.yaml` ändert nur Tobias: Fenster 90 %, Modellregel 2 von 5 und 30 %, Leerlauf 30 min, Zeitlimit 45 min, Eskalation 3 pro Stunde.
- **Modellregel:** Zurücknehmen per Tipp „Opus wieder an“.
- **Vorlage und Checkliste:** Änderungen nur per Briefing oder durch Tobias. Das Versionsfeld bleibt erhalten.
- **Register:** Abgeschlossene Projekte bekommen `status: abgeschlossen`. Test-Repos löscht Tobias selbst.
- **Leitstand:** keine Kontext-Pflege mehr nötig (D13).
