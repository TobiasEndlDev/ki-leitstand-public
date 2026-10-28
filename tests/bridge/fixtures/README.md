# Fixtures für Replay-Tests

Aufgenommen am 28.10.2026 aus Herdr 0.9.4-preview.2026-10-14 (Protokoll 22), **nur lesend**
(`session.snapshot`, `events.subscribe`). Bereinigt: Workspace-/Pane-Namen, Titel, Pfade (`cwd`),
Terminal-IDs durch neutrale Werte ersetzt; Worktree-Angaben entfernt. Keine Pane-Inhalte.

| Datei | Inhalt |
|---|---|
| `snapshot-start.json` | `snapshot`-Objekt aus der Antwort auf `session.snapshot` (Struktur wie aufgenommen) |
| `events-live.ndjson` | Ereigniszeilen wie auf dem Abo-Stream (`pane.agent_status_changed`) |
| `events-lost.ndjson` | Fehlerzeile, mit der Herdr ein überlaufenes Abo beendet (`$ID` = Abo-Anfrage-ID); aufgenommen in der Test-Session `bridgetest` |
