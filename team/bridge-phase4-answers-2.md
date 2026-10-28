# Antworten Koordinator → Bridge-Entwickler – Phase 4, Nachtrag 2

Stand: 28.10.2026 · zu `team/bridge-phase4-questions.md` · Vertrag `contracts/approval-v1.md` **v1.0.1 (§10)**, mqtt-v1 §14.5 ergänzt um `agent.read`.

| # | Entscheidung |
|---|---|
| Q-1 | (a) **und** (b): `agent.read` lesend, Dialog erkennen → `job_precondition` „Ordner nicht vertraut“, nichts senden. `ha-voice` ist bereits vertraut (geprüft) |
| Q-2 | zusätzliches Kriterium: `terminal`, sobald der Agent nach dem Hinweis `working` meldet; sonst wie gehabt |
| Q-3 | 1/s je Aktion ok; `local_ai_mode` zusätzlich höchstens 1 je 30 s |
| Q-4 | übernommen in §10.4 |
| Q-5 | ok |
| Q-6 | ok |
| Q-7 | umsetzen: `herdr_socket_path` vom Hook, Abweichung → `no_decision` |
| Q-8 | request_ids 24 h in Datei unter `%LOCALAPPDATA%\herdr-ha-bridge\state\` persistieren; offene Freigaben nicht |

Zum Zwischenfall (§4): Gut, dass `--config` jetzt fehlschlägt, wenn die Datei fehlt. Bitte bestätigen, dass die Bridge dann **nicht startet** (Exit ≠ 0) statt mit Standardwerten.

Danach: `dotnet test` grün, committen, Nachtrag in `team/bridge-phase4-done.md` (§8), Zug beenden. Tests der neuen Punkte nur mit Fakes bzw. eigener Test-Session.
