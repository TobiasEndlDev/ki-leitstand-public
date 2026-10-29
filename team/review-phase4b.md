# Auftrag Reviewer – Nachprüfung Phase 4b

Von: Koordinator · Stand: 29.10.2026 · Rolle: Prompt **P5** in `prompts-lokale-ki-v1.md`. Du hast an diesem System nicht mitgebaut und den ersten Review nicht geschrieben.

## Ziel

Prüfen, ob die Befunde aus `review/phase4.md` behoben sind. Stufe jeden Befund (H-1, H-2, M-1 a–h, M-2, N-1 bis N-5) neu ein: **behoben**, **teilweise** (Rest mit neuer Stufe) oder **offen**. Suche dabei auch nach neuen Umgehungen der Hochrisiko-Liste (approval-v1 §11.2).

## Unterlagen

- `review/phase4.md` (Befunde), `contracts/approval-v1.md` **v1.1 (§11)**, `contracts/mqtt-v1.md` **v1.2 (§14.7)**
- `bridge/`, `tests/bridge/` (insb. `ReviewPhase4RiskTests.cs`), `team/bridge-phase4b-done.md`, `team/ha-phase4b-changes.md`, `team/ha-phase4b-done.md`
- Beleg vom Koordinator (29.10.2026, 07:10 UTC): echte Freigabe mit neuem Format. `sensor.agents_pending_approvals` zeigt die Freigabe **ohne** `nonce`. Push mit Aktions-IDs `HERDR_ALLOW_<id>_<nonce>` → „Einmal erlauben“ → `allowed`, Befehl ausgeführt (Audit `%LOCALAPPDATA%\herdr-ha-bridge\audit\audit-2026-10.jsonl`, nur lesen)
- Tobias' globale Claude-Code-Einstellungen enthalten `permissions.ask` für `mcp__HA__ha_call_service` und `mcp__HA__ha_bulk_control` (vom Koordinator geprüft; die Datei selbst nicht lesen)
- Job-Katalog liegt jetzt unter `%APPDATA%\herdr-ha-bridge\jobs.yaml` (lesen erlaubt)
- HA über den MCP-Server `HA` **nur lesend**. Beachte: `ha_call_service` fragt jetzt am Terminal, also nicht verwenden

## Grenzen

Wie `team/review-phase4.md` (nichts ändern, nie gegen echte Agenten, eigene Test-Session oder Unit-Werkzeuge, keine Secrets). Bekannt und nicht neu zu melden: M-3 (falscher MQTT-Benutzer) wird heute Abend mit Tobias getestet; die globale Hook-Registrierung erfolgt erst nach deinem Bericht.

## Ergebnis

`review/phase4b.md`: Tabelle je Befund (alt → neu, Beleg), neue Befunde mit Stufe, Liste „nicht geprüft“. Committen (nur diese Datei, `main`, nicht pushen), Zug beenden.
