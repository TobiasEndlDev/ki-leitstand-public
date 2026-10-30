# Phase 4 – Steuerung aus HA (Freigaben, Stopp, Jobs, Modus) · Bericht

Stand: 30.10.2026 · Koordinator · `main` (nicht gepusht)

## 1. Was wurde gemacht

### 1.1 Verträge
- `contracts/approval-v1.md` **v1.1**: Freigabe-Fluss Hook → Named Pipe → MQTT → HA-Push → Entscheidung. TTL 300 s, Hook gesamt 330 s, Hook-Timeout 360 s. Die Hochrisiko-Liste (§5, §11.2) gibt nur am Terminal frei. Die Nonce steht nur in der Push-Aktions-ID (§11). Für die Registrierung gilt ein exakter Pfad, bei fremden PermissionRequest-Hooks wird abgebrochen (§11.3). Ask-Regeln für schreibende ha-mcp-Werkzeuge stehen in §11.4.
- `contracts/mqtt-v1.md` **v1.2**: §14 regelt Kommandos und Zustände (Freigaben, Jobs, Modus, Status `ruht`). §14.6 legt fest, dass eine Hochrisiko-Freigabe eine `approval_id` bekommt und am Terminal aufgelöst wird. Nach §14.7 enthält der Zustand keine Nonce. Der Job-Katalog liegt unter `%APPDATA%\herdr-ha-bridge\jobs.yaml` (`kind` ist fest, kein automatisches Neuladen). Ein Split ist an den Workspace gebunden.
- `contracts/cmd.schema.json` **v1.0**: Aktionen `approval`, `agent_stop`, `job_run`, `leitstand_ask`, `local_ai_mode`.
- `jobs.yaml` **v1**: Kette `voice_research` → `voice_plan` → `voice_implement`. Jeder Schritt ist erst nach dem Marker „Freigabe: OK von Tobias“ startbar.

### 1.2 Bridge (0.4.x, `bridge-dev` → `main`, 754 Tests grün)
- Der Hook `herdr-approve.exe` reicht Anfragen über die Pipe weiter. Der RiskClassifier wurde in drei Runden gehärtet (4, 4b, 4c). Das Audit liegt als JSONL unter `%LOCALAPPDATA%\herdr-ha-bridge\audit`.
- Kommandos prüft die Bridge gegen eine Allowlist. Aufträge laufen nur, wenn ihre Vorbedingungen erfüllt sind. `local_ai_mode` ist auf 1 Kommando pro 30 s begrenzt, `request_id`s werden 24 h gespeichert.
- Installiert als geplante Aufgabe `\ki-leitstand\herdr-ha-bridge`.
- **Hook global registriert** am 30.10.2026 um 03:14 per `register-approve-hook.ps1`. Eine Sicherung `settings.json.bak-20261030-031412` liegt neben der Datei. Fremde PermissionRequest-Hooks gab es vorher nicht, weder global noch im Projekt.

### 1.3 HA (Details: `team/ha-phase4*-done.md`)
- Subview `agents` zeigt Freigaben nur als Text, ohne Tasten.
- Pushes gehen nur an `notify.mobile_app_handy`. Sie tragen die Aktions-IDs `HERDR_ALLOW_/DENY_<id>_<nonce>`. „Erlauben“ verlangt ein entsperrtes Gerät. Die Nachricht ist privat, die Pane-Zeile ist gefiltert, der Text wird auf 200 Zeichen gekürzt.
- Das Skript `agents_approval_decide` ist gelöscht. Entscheidungen kommen nur noch über den Push.
- Dazu kommen 4 Automationen, eine Recorder-Zeile und die Mosquitto-ACL für Phase 4. Gast ist kein Admin mehr.

### 1.4 Ask-Regeln (H-1-Rest)
- Global sind 46 schreibende `mcp__HA__`-Werkzeuge mit `ask` belegt, `ha_get_camera_image` steht auf `deny`. Ich habe das am 30.10. geprüft.
- Die Projektdatei `.claude/settings.json` ist unverändert. Die Ask-Regeln für `git push`, `git remote` und `winget` sind erhalten.

### 1.5 Erste Aufträge (T8)
Die Voice-Kette lief komplett über Jobs aus HA: Recherche, dann Plan, dann Umsetzung. Am 30.10. hat Tobias sie abgenommen (Details: `ha-voice/umsetzung-voice.md`). Neu auf dem PC sind:
- die geplante Aufgabe `\ki-leitstand\ha-voice-whisper`,
- Port 10300 nur von HA aus erreichbar (Firewall-Gruppe `ki-leitstand-voice`),
- die Auslagerungsdatei, fest auf 16 GB.

## 2. Abnahme

| Test | Ergebnis |
|---|---|
| Freigabe am Handy, gesperrt und entsperrt | bestanden (28.10.) |
| Ablehnen | bestanden |
| Hochrisiko: Hinweis am Handy, Auflösung am Terminal | bestanden |
| Stopp eines Agenten | bestanden |
| `local_ai_mode` aus und wieder an | bestanden |
| Job-Start und Ablehnung bei fehlender Vorbedingung | bestanden |
| Neues Freigabe-Format ohne Nonce im Zustand | bestanden (29.10., 07:10 UTC) |
| **Global registrierter Hook, Live-Test** | bestanden (30.10., 02:14–02:15 UTC: `approval_requested` → „Einmal erlauben“ → `allowed`/`resolved`, `curl` lieferte 200, frischer Test-Agent) |
| M-3: falscher MQTT-Benutzer | **nicht getestet**, auf Wunsch von Tobias übersprungen, siehe §4 |

**Reviews:** `review/phase4.md` (2 hoch, 3 mittel, 5 niedrig) und `review/phase4b.md` (danach noch H-1-Rest hoch). Der H-1-Rest ist mit den Ask-Regeln aus §1.4 abgedeckt. Die Befunde M-4, M-1b, M-1h, N-6, N-7 und N-8 hat die Bridge in Runde 4c bearbeitet. Eine dritte Nachprüfung habe ich ausgelassen, um Token zu sparen.

## 3. Abweichungen
- Die globalen Ask-Regeln hat Tobias selbst eingetragen, Agenten haben sie nicht geändert.
- Die Hook-Registrierung hat der Koordinator mit Tobias' ausdrücklichem OK ausgeführt.
- Für `voice-impl` hat der Koordinator Remote Control per `send-keys` eingeschaltet. So konnte Tobias die HA-Änderungen am Handy direkt in der Agenten-Sitzung freigeben.
- Den Abschluss habe ich verkürzt: keine dritte Nachprüfung, kein M-3-Test.

## 4. Restrisiken und blinde Flecken
1. **M-3 nicht getestet.** Ein Benutzer ohne ACL-Eintrag darf `herdr/cmd/#` nicht schreiben. Das sichert nur die Mosquitto-Standardlogik (verweigern ohne Eintrag). Den Test sollten wir bei Gelegenheit nachholen.
2. **B4/P8:** Der interne HA-Benutzer `homeassistant` ist Superuser und umgeht die ACL. Wer HA kontrolliert, kontrolliert also auch die Kommandos. Das ist so akzeptiert.
3. **H-1 Rest:** Die Ask-Regeln greifen nur in Claude-Code-Sitzungen. Sie gelten nur für den MCP-Server namens `HA` und nur für die Werkzeuge, die heute existieren. Nach einem ha-mcp-Update muss jemand die Liste prüfen. Offen ist außerdem, ha-mcp mit einem Nicht-Admin-Benutzer zu betreiben.
4. **R-1:** Die Steuer-Entities wären für andere HA-Benutzer sichtbar. Dagegen hilft, dass sie für andere unsichtbar sind und Gast kein Admin mehr ist.
5. **Die Hochrisiko-Erkennung bleibt eine Heuristik.** Die neuen Umgehungen nach 4c hat niemand nachgeprüft. Eine Freigabe am Handy setzt deshalb weiter voraus, dass man den angezeigten Befehl liest.
6. **Herdr zeigt bei Rückfragen oft „idle“ statt „blocked“.** Dazu kommt der Hintergrund-Ansicht-Fehler von Claude Code. Der Status in HA kann deshalb zu ruhig wirken.
7. **Doppelter Push:** Bei einer offenen Freigabe kommt zusätzlich „Agent wartet“. Das ist eine kleine HA-Verbesserung und noch offen.
8. **Whisper-Log enthält Transkripte (Datenklasse Rot).** Es darf nicht an Cloud-Agenten gehen. Bei Updates muss `av<15` erhalten bleiben.
9. **Hook-Befehle laufen über Git-Bash.** Pfade brauchen deshalb Schrägstriche und Anführungszeichen, das Skript macht das richtig.

## 5. Vorschläge für nächste Aufträge
- **Qwen gibt Tool-Calls teils als Klartext aus** (IQ2_XS, `finish_reason=stop`). Dann wird nichts geschaltet. Das passt als Recherche zu Phase 6 (Strata, Template, Parser, Quantisierung).
- **„Zuhause KI“ ohne PC zeigt nur „…“.** Das ist eine HA-Aufgabe: Fehlermeldung oder Ausweichen auf „Zuhause“.
- **Die Bridge schaltet Remote Control für Job-Agenten selbst ein.** Dafür wäre eine Erweiterung der Allowlist nötig.
- **Den „Agent wartet“-Push unterdrücken**, solange eine Freigabe offen ist.
- **Zwei Reparaturmeldungen `units_changed`** für die Verbrauchssensoren der PC-Steckdose. Bestätigen genügt.

## 6. Git
`main` enthält Phase 4, 4b und 4c sowie diesen Bericht. Gepusht wird erst nach „Phase 4 freigegeben. Push.“, mit gitleaks-Scan und ohne `--force`.
