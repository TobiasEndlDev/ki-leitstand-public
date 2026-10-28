# Fragen Bridge-Entwickler → Koordinator – Phase 4

Stand: 28.10.2026 · Umsetzung ist fertig (`team/bridge-phase4-done.md`); die Fragen ändern nichts am Gelieferten, außer wo vermerkt.

**Q-1 Vertrauensdialog bei `new_agent` (Befund, wichtig).** Startet Claude Code in einem noch nicht vertrauten Ordner, zeigt es „Do you trust this folder?“. Herdr meldet nach `agent.start` trotzdem `idle`/bereit; `agent.prompt` tippt dann in den Dialog, Enter wählt die Vorauswahl „No, exit“ → Claude endet (live in `p4probe`). Ungefährlich, aber der Auftrag scheitert still (`cmd_result ok`, kein Agent). Vorschläge: (a) Betriebsregel: workdir jedes Jobs vorab einmal mit `claude` öffnen und vertrauen (keine Codeänderung); (b) zusätzlich `agent.read` (lesend) in die Allowlist, Bridge prüft vor dem Prompt auf den Dialog und lehnt mit `job_precondition "Ordner nicht vertraut"` ab (Vertragsänderung §14.5). Welche Variante?

**Q-2 `blocked` während der Rückfrage.** In der Test-Pane (5 Spalten breit) meldete Herdr während Claudes Berechtigungsdialog `idle`. Damit erkennt die Bridge `terminal` für Hochrisiko-Hinweise nicht (Rückfall: `expired` nach 30 min). Bitte am echten, normal breiten Agenten gegenprüfen; falls auch dort `idle`: zusätzliches Kriterium festlegen (z. B. Hinweis → `terminal`, sobald der Agent danach `working` meldet).

**Q-3 Rate-Limit für Nicht-Entscheidungen.** Umgesetzt: 1 Kommando/s je Aktion (agent_stop, job_run, local_ai_mode). Passt das, oder andere Werte (z. B. local_ai_mode 1/30 s)?

**Q-4 Hochrisiko – gleichwertige Schreibweisen** (bereits im Code, alle konservativ = „hoch“): `git push -d`, `git push origin :ref`, `git push --mirror`, `git branch -d` (wegen „Groß-/Kleinschreibung egal“), Alias `ri`, `secrets*.yml`, `powershell -EncodedCommand` wird dekodiert und geprüft (nicht dekodierbar → unklar), Befehle in `bash -c`/`cmd /c`/`powershell -Command`/`$(…)` werden rekursiv geprüft. Die Bridge stuft außerdem gekürzte Eingaben (ein String ≥ 2000 Zeichen nach der Hook-Kürzung) als „unklar“ ein, weil sie den Rest nicht sieht. Bitte in §5 übernehmen oder streichen.

**Q-5 `expired` vs. `already_resolved`.** Umgesetzt: Freigaben, die durch Fristablauf beendet wurden, beantwortet die Bridge (nach der Nonce-Prüfung) mit `expired`; nur echte Entscheidungen/Abbrüche ergeben `already_resolved`. Sonst gäbe es `expired` praktisch nie. OK?

**Q-6 `clock_skew_s` aus `homeassistant/status`.** Die Nutzlast ist nur `online`/`offline` (kein Zeitstempel, MQTT 3.1.1 hat keinen). Umgesetzt: nur aus `ts` schema-gültiger Kommandos, sonst `null`. OK?

**Q-7 Pane-IDs über Herdr-Sessions.** Der Hook sendet `HERDR_PANE_ID`; Pane-IDs gibt es je Session. Ein Agent in einer anderen Herdr-Session mit gleicher Pane-ID würde dem falschen Agenten der Session `default` zugeordnet (Push zeigt falsches Label; Entscheidung wirkt trotzdem nur auf den fragenden Hook). Vorschlag v1.1: Hook sendet zusätzlich `herdr_socket_path`, Bridge antwortet `no_decision`, wenn er nicht zu ihrem Socket passt.

**Q-8 Neustart der Bridge.** Offene Freigaben und request_ids liegen nur im Speicher. Nach einem Neustart endet jeder wartende Hook ohne Entscheidung (sicher), Replay-Schutz für Kommandos danach nur über das 300-s-Fenster (z. B. ein wiederholtes `agent_stop` = eine weitere Esc). Reicht das, oder request_ids persistieren?
