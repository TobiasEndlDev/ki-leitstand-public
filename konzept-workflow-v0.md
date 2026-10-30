# Konzept „Briefing-Workflow“ und neues Leitstand-Dashboard · v0 (Entwurf)

Stand: 30.10.2026 · Ergebnis des Gesprächs Tobias ↔ Koordinator nach Abschluss von Phase 6. **Noch nicht beauftragt.** Start frühestens Montag 02.11.2026 (Kontingent). Dient als Grundlage für das erste Briefing im neuen Format.

## 1. Ziel
Tobias erarbeitet mit einem High-End-Modell anhand eines festen Templates ein Briefing (1 Datei = 1 Projekt). Er kopiert es in einen Eingangsordner am PC. Alles Weitere läuft möglichst mobil (HA-Push, Remote-Sitzungen in der Claude-App): Prüfung, Freigabe, Bereitstellung, Umsetzung, Phasenfreigaben, Push.

## 2. Entscheidungen (Tobias, 30.10.2026: „Machen wir so“)
1. **Rechte liegen in der Bridge, nicht beim Koordinator.** Der Koordinator liest fremde Inhalte (Briefings), plant und schreibt einen strukturierten Bereitstellungsplan (Repo, Workspace, Agenten, Modelle, Ordner). Die Bridge prüft ihn gegen eine Allowlist (z. B. `gh repo create --private`, Workspaces nur unter `Projekte\`, keine Admin-Schritte). Tobias gibt einmal per Push frei. Die Bridge führt aus (Code, Audit). Grundsatz §8 Nr. 1 bleibt gewahrt.
2. **Kein dauerhaft laufender Cloud-Koordinator.**
   - Leitstand (Qwen, lokal) = Nachtwächter, läuft dauernd.
   - Koordinator (Claude) = Bauleiter auf Abruf. Die Bridge weckt ihn bei Ereignissen (neues Briefing, Phase fertig, Blockade, Eskalation des Leitstands).
   - Jeder Einsatz startet frisch, liest den Zustand aus Dateien, erledigt eine Sache, schreibt den Zustand zurück und endet.
3. **Gedächtnis in Dateien:** je Projekt `STATE.md` (Phase, offene Punkte, Entscheidungen), dazu ein globales Register `projects.yaml` (Projekte, Ports, Ressourcen, Budgets, HA-Schreibsperre).
4. **Flache Hierarchie:** Annahme neuer Briefings und Arbeit im Projekt sind Aufgaben desselben Koordinator-Typs. Projekte stimmen sich über das Register ab, nicht durch Gespräche zwischen Agenten. „Nur ein Agent schreibt in HA“ wird zu einer Sperre im Register, die die Bridge durchsetzt.
5. **Briefing-Template** mit maschinenlesbarem Kopf:
   - Projekt-ID, Repo, Workspace
   - Fähigkeiten (HA lesen/schreiben, Netz, Ports, Secrets, Admin). Was nicht deklariert ist, ist verboten.
   - `route`/`data_class`
   - Token-Budget und Modell je Rolle
   - Tobias' PC-Aufgaben gebündelt und vorab aufgelistet
   - feste Freigabepunkte (Annahme, Phase, Push)
   - Briefings ohne diese Angaben fallen durch die Prüfung.

## 3. Reihenfolge (Vorschlag)
1. Briefing-Template und Prüf-Checkliste (Text, günstig)
2. Eingangsordner und Annahme: Bridge erkennt die Datei, prüft den Kopf, weckt den Koordinator zum Review. Push „Neues Projekt … · Risiko · Budget“.
3. Bereitstellung über die Bridge (Allowlist)
4. Ereignisgesteuertes Wecken, `STATE.md` und Register
5. Projektansicht im Dashboard (§4, Reiter „Projekte“)

## 4. Neues Dashboard „Leitstand“
Entscheidungen Tobias (30.10.2026): **eigenes Dashboard in der Seitenleiste**. **Mushroom darf über HACS dazukommen.** Bubble Card und auto-entities sind vorhanden.

**Prinzipien:**
- Handlungsbedarf zuerst. Ist nichts zu tun, steht oben eine grüne Zeile.
- Projekte statt Agenten.
- Aktionen am Objekt (Pop-up), keine globalen Dropdowns.
- Systemzustand als Chips.
- Veraltetes ist grau und trägt eine Altersangabe.
- Freigaben bleiben im Push, das Dashboard zeigt sie nur an.
- Farben: 🟠 wartet auf dich · 🔵 arbeitet · 🟢 ok · 🔴 Fehler · ⚪ unbekannt/veraltet.

**Reiter:**
1. **Jetzt**
   - Chips: Brücke, KI mit Modus per Tippen, Leitstand, Budget.
   - „Braucht dich“: Freigaben, neue Briefings, Phasenfreigaben, Rückfragen am Terminal mit Taste „Am Handy öffnen“ zur Remote-Control-URL, PC-Aufgaben.
   - Projektkarten mit Phase und Fortschritt.
   - Lage des Leitstands mit Altersangabe, Frage-Feld und Senden in einer Zeile.
2. **Projekte:** Liste, Pop-up mit Phasen-Zeitleiste, nächstem Freigabepunkt, Agenten (Stopp, Am Handy öffnen), Tobias-Aufgaben als Checkliste, Budget, Links.
3. **Agenten und Aufträge:** Agenten nach Projekt gruppiert, Klartext-Namen, Pop-up mit Stopp und Am Handy öffnen. Aufträge als Karten mit „Starten“ und Bestätigung, nicht Verfügbares grau mit Grund.
4. **System:** Bridge mit Watchdog-Neustarts, lokale KI, Leitstand-Sitzung, Schutzschichten (Freigabe-Hook, Secret-Sperre, Ask-Regeln), letzte Audit-Ereignisse, blinde Flecken.

**Auf der Startseite des Haus-Dashboards:** nur ein Chip „🟠 n warten“, der ins Leitstand-Dashboard führt. Die alte Subview `agents` entfällt danach.

**Neu nötig:**
- Bridge: `herdr/state/projects`, Sammel-Sensor „braucht dich“, Remote-Control-URL je Agent (die Bridge schaltet RC für Job-Agenten ein, Allowlist-Erweiterung).
- Budget-Quelle prüfen (Statuszeile von Claude Code? sonst Schätzung aus Sitzungskosten oder weglassen).
- Leitstand-Regel: Die Kurzfassung beginnt mit einer Statusaussage für das Handy, keine Selbstgespräche.

**Quick-Win vor dem Workflow** (mit heutigen Daten): Reiter Jetzt, Agenten und Aufträge sowie System, Aktionen an den Agenten, Chips, Lage mit Altersangabe.

## 5. Befunde aus dem Betrieb (für die nächste Bridge-Runde)
- **Kontext des Leitstands läuft voll** (30.10.2026, 19:44): Nach einem Tag mit Auslösern hatte die Sitzung 69k Tokens. Strata erlaubt 65.536. Antwort: `API Error 400 … exceeds the context window`, keine automatische Verdichtung. Behoben durch `/clear`. **Dauerhafte Lösung:** Die Bridge leert den Leitstand vor jedem Auslöser oder nach n Auslösern (`/clear` als zusätzlich erlaubte Eingabe an die Leitstand-Pane, Allowlist §15.5). Das passt zum Grundsatz „jeder Einsatz frisch, Zustand in Dateien“. Bis dahin: Kontext des Leitstands bei Bedarf von Hand leeren.
- Stilles Ende der Bridge (30.10., 05:54): Ursache offen, der Watchdog fängt es ab.
- Der Dashboard-Pfad ist `/ki-leitstand/…` (HA verlangt einen Bindestrich im URL-Pfad).
