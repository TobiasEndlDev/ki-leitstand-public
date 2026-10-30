# Projektbeschreibung für das erste Briefing: „Briefing-Workflow“

Stand: 30.10.2026 · Zum Einfügen in den Chat **nach** dem Template-Block aus `workflow/briefing-template.md`. Datenklasse Grün/Gelb (keine IPs, Hostnamen, Secrets). Den Teil zwischen den Linien kopieren.

---

```text
## Meine Idee: Briefing-Workflow (Projekt-ID-Vorschlag: briefing-workflow)

Ich möchte neue Software- und Smart-Home-Projekte künftig so starten: Ich erarbeite mit einem
High-End-Modell (wie mit dir jetzt) ein Briefing nach diesem Template, kopiere die Datei in einen
Eingangsordner am PC, und ab da läuft alles möglichst automatisch und mobil (Handy) weiter:
Prüfung, meine Freigabe, Anlegen von Repo/Workspace/Agenten, Umsetzung in Phasen, meine
Phasenfreigaben, Push. Ich will möglichst selten am PC sitzen müssen.

Besonderheit: Dieses erste Projekt baut den Workflow selbst. Es wird deshalb noch von Hand
angenommen (ich gebe das Briefing einer Koordinator-Sitzung) und erweitert das bestehende Repo
„ki-leitstand“ statt ein neues anzulegen (repo: ki-leitstand, workspace: ki-leitstand-bau).

### Was es schon gibt (fertig, getestet, im Betrieb)
- **Herdr** (Terminal-Multiplexer für KI-Agenten) mit Socket-API: Workspaces, Panes, Agenten
  starten, Prompt senden, Status lesen (idle/working/blocked/done).
- **Claude Code** als Agenten in Herdr-Workspaces. Bisheriger Ablauf: ein Koordinator-Agent
  (Opus) schreibt Verträge und Aufträge, startet Sub-Agenten, integriert, testet, schreibt
  Phasenberichte und wartet auf meine Freigabe; ein frischer Reviewer prüft riskante Phasen.
- **Bridge** (C#/.NET 10, läuft als geplante Aufgabe, ~800 Tests): verbindet Herdr, Home Assistant
  (MQTT) und die Agenten. Kann heute:
  - Agentenstatus und Zähler nach HA melden, Strata-Status, Leitstand-Berichte.
  - Kommandos aus HA ausführen, aber nur aus einer festen Allowlist: Freigabe entscheiden,
    Agent stoppen, Auftrag aus einem Katalog (jobs.yaml) starten, Leitstand fragen, lokale KI an/aus.
    Jede Herdr-Methode ist im Code einzeln freigeschaltet, mit Argumentprüfung.
  - **Freigabe-Kanal:** Claude-Code-Hook fängt Werkzeug-Rückfragen ab → Push aufs Handy mit
    „Einmal erlauben“/„Ablehnen“ (einmalige Nonce, Ablauf, nur entsperrt). Hochrisiko-Befehle
    (Löschen, Force-Push, Systemänderungen, HA-Schreibzugriffe) bleiben am Terminal.
  - **Outbox:** Der lokale Leitstand legt Vorschläge als JSON-Dateien ab; die Bridge prüft sie
    gegen ein Schema und macht daraus Freigaben; erst mein Tippen führt aus.
  - Audit-Log (JSONL), Watchdog-Neustart, Secret-Sperre (Hook blockiert Prompts mit Secrets),
    Masken-Werkzeug für Logs.
- **Leitstand:** Claude Code gegen ein lokales Qwen-Modell (Strata), nur lesende Rechte, schreibt
  Berichte/Antworten/Vorschläge in eigene Ordner. Läuft dauerhaft, kostet kein Claude-Kontingent,
  ist aber schwach im Planen. Bekannter Befund: Sein Kontext (64K) läuft nach einem Tag voll; er
  sollte vor jedem Auslöser geleert werden.
- **Home Assistant:** Dashboard „Leitstand“ (mobile-first) mit Reitern Jetzt / Agenten & Aufträge /
  System; Pushes an mein Handy; Mosquitto mit ACL.
- **Regeln:** AI-ROUTING (Datenklassen Rot/Gelb/Grün), nur ein Agent schreibt in HA, Push nur
  nach Phasenfreigabe mit Secret-Scan, Admin-Schritte mache ich selbst.

### Was ich mit dem Koordinator schon entschieden habe
1. **Rechte liegen in der Bridge, nicht beim Koordinator.** Der Koordinator liest fremde Texte
   (Briefings) und darf deshalb nichts Privilegiertes selbst tun. Er schreibt einen
   strukturierten Bereitstellungsplan (Repo, Workspace, Agenten mit Modell, Ordner). Die Bridge
   prüft ihn gegen eine Allowlist (z. B. nur private Repos, Workspaces nur unter dem
   Projektordner, keine Admin-Schritte), ich gebe einmal per Push frei, die Bridge führt aus.
2. **Kein dauerhaft laufender Cloud-Koordinator.** Die Bridge weckt eine frische
   Koordinator-Sitzung bei Ereignissen (neues Briefing, Phase fertig, Agent blockiert, Leitstand
   eskaliert). Jede Sitzung liest den Zustand aus Dateien, erledigt eine Sache, schreibt zurück,
   endet. Der lokale Leitstand ist der Dauerbeobachter.
3. **Gedächtnis in Dateien:** je Projekt eine STATE.md (Phase, offene Punkte, Entscheidungen) und
   ein globales Register projects.yaml (Projekte, Ports, Ressourcen, Budgets, HA-Schreibsperre).
4. **Flache Hierarchie:** Annahme und Projektarbeit sind Aufgaben desselben Koordinator-Typs.
   Projekte koordinieren sich über das Register, nicht durch Agenten-Gespräche.
5. **Briefing-Template** (das du gerade benutzt) mit maschinenlesbarem Kopf; eine Prüf-Checkliste
   für die Annahme (Format, Kompatibilität, Sicherheit, Budget, Sinnhaftigkeit → Ampel + Push).
6. **Dashboard:** neuer Reiter „Projekte“ (Liste; je Projekt Phasen-Zeitleiste, nächster
   Freigabepunkt, Agenten mit Stopp und „Am Handy öffnen“, meine Aufgaben als Checkliste,
   Budget). Auf „Jetzt“ ein Bereich „Braucht dich“ für neue Briefings, Phasenfreigaben,
   Rückfragen am Terminal (mit Link in die Remote-Sitzung der Claude-App).

### Was offen ist (bitte mit mir klären)
- Wie die Bridge die Koordinator-Sitzung startet und beendet (Claude Code interaktiv in Herdr
  vs. nicht-interaktiv), wie lange eine Sitzung leben darf, wie Kosten pro Sitzung begrenzt werden.
- Wie Rückfragen eines Agenten am Terminal mobil beantwortbar werden (Bridge schaltet Remote
  Control für Agenten ein und meldet die Sitzungs-URL nach HA?).
- Budget-Messung: Claude Code zeigt das Wochenkontingent nicht direkt – woher kommt eine
  verlässliche Zahl (oder Schätzung) pro Projekt?
- GitHub: Wie bekommt die Bridge minimal nötige Rechte zum Anlegen privater Repos, ohne ein
  allmächtiges Token?
- Wie der Leitstand vor Auslösern geleert wird und welche Rolle er im Workflow spielt
  (Eskalation an den Koordinator? Vorschläge?).
- Reihenfolge der Phasen so, dass jede Phase allein nützt (z. B. zuerst Eingangsordner +
  Prüfung + Push, dann Bereitstellung, dann ereignisgesteuerte Koordinator-Sitzungen, dann
  Dashboard-Reiter „Projekte“).

### Rahmen
- Kontingent: knapp; bitte realistisch schätzen und kleine Phasen. Opus nur für Koordination und
  Review, Umsetzung mit Sonnet.
- Ich bin Entwickler (C#, .NET), arbeite gern präzise; HA-Änderungen immer mit Änderungsliste.
```

---

## Ablauf für Tobias
1. Neuen Chat mit einem High-End-Modell öffnen.
2. Den Block aus `workflow/briefing-template.md` einfügen, darunter den Block oben, absenden.
3. Rückfragen beantworten und Entscheidungen treffen. Wenn alles klar ist: „Briefing schreiben“.
4. Ergebnis als `briefing-workflow.md` speichern. Weil es den Eingangsordner noch nicht gibt, kommt die Datei nach `ki-leitstand/workflow/eingang/`. Danach eine Koordinator-Sitzung starten mit: „Prüfe `workflow/eingang/briefing-workflow.md` nach `workflow/briefing-checkliste.md`.“
