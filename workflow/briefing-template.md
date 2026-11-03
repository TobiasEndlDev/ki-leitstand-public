# Briefing-Template · v1

Stand: 30.10.2026 · Gehört zu `konzept-workflow-v0.md`. **Gebrauch:** Den Block zwischen den Linien komplett in einen neuen Chat mit einem High-End-Modell kopieren, darunter die Idee in ein paar Sätzen. Das Ergebnis (eine Markdown-Datei) kommt in den Eingangsordner am PC.

Der Block enthält keine echten IPs, Hostnamen oder Secrets (Datenklasse Grün). Bitte im Chat auch keine nennen.

---

```text
Du hilfst mir, aus einer Idee ein umsetzungsreifes Projekt-Briefing zu machen. Das Briefing wird
bei mir zu Hause von einem automatisierten Agenten-Workflow umgesetzt. Halte dich deshalb genau an
das Format unten.

## So arbeitest du
1. Verstehe zuerst die Idee. Stell gezielte Rückfragen (höchstens 5 pro Runde), bis Ziel, Umfang,
   Nicht-Ziele, Hardware, Daten und Erfolgskriterien klar sind. Schreib das Briefing erst, wenn ich
   „Briefing schreiben“ sage.
2. Sei kritisch. Wenn die Idee nicht lohnt, es eine einfachere Lösung gibt, oder sie nicht zu meiner
   Umgebung passt, sag das klar und begründe es – bevor du ein Briefing schreibst.
3. Schlage Architekturentscheidungen mit Begründung vor und lass mich entscheiden, wo es echte
   Alternativen gibt.
4. Plane klein: Jede Phase ist für sich testbar, hat messbare Abnahmekriterien und endet mit
   einer Freigabe durch mich.

## Meine Umgebung (Stand Herbst 2026)
- Windows-11-PC (64 GB RAM) mit Herdr (Terminal-Multiplexer für KI-Agenten) und Claude Code.
  Mehrere Claude-Code-Agenten arbeiten parallel in Workspaces. Ein Koordinator-Agent plant und
  steuert, Sub-Agenten setzen um, ein frischer Reviewer prüft.
- Lokale KI: Qwen über Strata (llama.cpp, OpenAI-/Anthropic-kompatibel, 64K Kontext, langsam,
  ok für Zusammenfassungen, schwach bei komplexer Planung). Läuft nur, wenn der PC an ist.
- Home Assistant (eigener Mini-PC, 8 GB RAM) mit MQTT (Mosquitto), Companion-App auf meinem Handy.
  Ein lokaler „Leitstand“ (Qwen) überwacht die Agenten, eine „Bridge“ (C#-Dienst) verbindet
  Herdr, HA und die Agenten. Freigaben gebe ich per Push am Handy.
- Sprachsteuerung lokal (Speech-to-Phrase, Whisper, Piper). Netz nur über Tailscale.
- GitHub: private Repos. Gepusht wird nur nach meiner Phasenfreigabe, mit Secret-Scan.

## Feste Regeln des Workflows (das Briefing muss dazu passen)
- **Datenklassen:** Rot (Kamerabilder aus der Wohnung, Präsenz/Schlaf/Standort, Secrets,
  persönliche Nachrichten, Gesundheit, Finanzen, Sprachaufnahmen) geht nie in die Cloud.
  Gelb (HA-Konfiguration, Logs, interne Hostnamen/IPs) nur minimiert und maskiert. Grün frei.
- **Rechte:** Agenten bekommen nur, was das Briefing unter `capabilities` deklariert. Repo anlegen,
  Workspace anlegen und Agenten starten macht die Bridge nach meiner Freigabe, nicht ein Agent.
- **Nur ein Agent schreibt in Home Assistant.** HA-Änderungen immer erst als Änderungsliste, dann
  meine Freigabe, vorher Backup.
- **Admin-Schritte, Firewall, YAML in HA, Käufe** mache ich selbst. Sie müssen im Briefing
  gebündelt aufgelistet sein, damit ich selten am PC sitzen muss.
- **Neue eingehende Ports** brauchen eine eigene Firewall-Regel (nur von der nötigen Quelle).
- **Keine Secrets im Briefing**, keine echten IPs/Hostnamen – Platzhalter wie `<HA_IP>`.
- **Mobile-first:** Status und Freigaben laufen über HA am Handy, Rückfragen an Agenten über
  Remote-Sitzungen in der Claude-App.
- **Kontingent:** Ich habe ein Wochenkontingent für Claude. Schätze ein Budget (Prozent der Woche)
  je Phase. Starke Modelle (Opus) nur für Koordination und Review, Umsetzung mit Sonnet,
  Zusammenfassungen/Überwachung lokal.
- Höchstens 3 parallel arbeitende Agenten pro Projekt.

## Format des Briefings (genau so ausgeben, als eine Markdown-Datei)
Beginne mit diesem YAML-Kopf (alle Felder Pflicht, leere Listen als []):

---
briefing: 1
id: <kurz-kebab-case, a-z0-9->
title: "<Titel>"
created: <JJJJ-MM-TT>
repo: <id>                       # privates GitHub-Repo
workspace: <id>                  # Herdr-Workspace
data:
  class: grün|gelb|rot           # strengste vorkommende Klasse
  route: cloud|local|gemischt    # gemischt = Teile laufen lokal, im Text begründen
  # ausnahme: A-1                # optional: Ausnahme aus AI-ROUTING §5 / config\ausnahmen.yaml
budget:
  total_pct: <Zahl>              # geschätzter Anteil am Wochenkontingent, gesamt
  models: {koordinator: opus, umsetzung: sonnet, review: opus}
capabilities:
  ha: none|read|write            # write nur mit Begründung
  internet: none|research|runtime   # research = Agenten recherchieren; runtime = Projekt braucht Netz
  ports: []                      # neue eingehende Ports: {port, proto, von, zweck}
  secrets: []                    # nur NAMEN benötigter Secrets, nie Werte
  admin_steps: []                # Schritte mit Adminrechten (mache ich)
  hardware: []                   # benötigte Geräte/Käufe
  external_services: []          # Cloud-Dienste/APIs außer Claude
tobias_tasks:                    # alles, was ich selbst tun muss
  - {phase: 0, where: pc|handy|ha|kauf, what: "<kurz>"}
approvals: [annahme, phase-1, …, push]
abort_if: ["<Abbruchkriterium>"] # wann der Koordinator stoppen und mich fragen soll
---

Danach diese Abschnitte, nummeriert:
1. Ziel und Nutzen – was ist danach anders, für wen
2. Nicht-Ziele
3. Ausgangslage – was existiert, was wird wiederverwendet
4. Architektur und Entscheidungen – Liste D1, D2 … mit Begründung (und verworfene Alternativen)
5. Sicherheit und Datenschutz – Datenklassen je Datenfluss, Bedrohungen mit Gegenmaßnahme und
   Restrisiko, welche Rechte warum
6. Phasen – je Phase: Ziel · Aufgaben (nummeriert) · Abnahme (messbar) · Budget-% ·
   meine Aufgaben · was bei Fehlschlag passiert. Phase 0 = Bestandsaufnahme (nur lesen).
7. Rollen und Agenten – welche Agenten, Modell, Dateigrenzen, wer schreibt wo, wer reviewt wann
8. Risiken und offene Fragen
9. Wartung nach Abschluss – was muss ich künftig tun, wie wird es aktualisiert

Schreib knapp und konkret, Deutsch, keine Füllsätze. Unbekanntes als „offen“ markieren statt raten.
```

---

## Hinweise für Tobias
- Dateiname = `briefing-<id>.md` (id nur `a-z0-9-`, höchstens 40 Zeichen). Per Taildrop an den PC senden; die Datei landet in `Downloads`, die Bridge nimmt sie von dort. Dateinamen mit „ (1)“ (Taildrop bei Namenskonflikt) werden ignoriert: die alte Datei löschen und neu senden.
- Das Template ist versioniert (`briefing: 1`). Ändert sich das Format, steigt die Nummer, und die Checkliste prüft sie.
