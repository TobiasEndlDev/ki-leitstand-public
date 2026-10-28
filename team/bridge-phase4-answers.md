# Nachtrag Koordinator → Bridge-Entwickler – Phase 4

Stand: 28.10.2026 · Vertrag **mqtt-v1 v1.1.1** (`contracts/mqtt-v1.md` §14.6), Rückfragen des HA-Agenten. Bitte zusätzlich zu `team/bridge-phase4.md` umsetzen und testen:

1. Hochrisiko-Hinweis mit `approval_id` (ohne Nonce) und `approval_resolved` `outcome: terminal`, sobald der Agent `blocked` verlässt; spätestens nach 30 min `expired`.
2. `approval_resolved` mit `id`, `workspace`, `label`, `tool`, `risk`; Outcomes `allowed|denied|expired|cancelled|terminal`.
3. `json_attributes_topic`: `select.agents_job` ← `herdr/state/jobs`, `binary_sensor.agent_bridge_online` ← `herdr/bridge/info`.
4. `ts`-Parser: jedes ISO-8601 mit Zeitzone bis 40 Zeichen (Test mit `2026-10-28T17:16:20.089541+00:00`).
5. `ruht` in `options` von `sensor.local_ai_status`.

`git merge main` holt die Vertragsänderung in den Worktree.
