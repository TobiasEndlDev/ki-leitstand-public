#Requires -Version 5.1
# Startet die Leitstand-Sitzung (Briefing Phase 5, Prompt R1): Claude Code gegen Strata auf 127.0.0.1.
# Die Variablen gelten nur für diesen Prozess – nie global setzen (Guardrail 5).
# Der Key kommt aus der Benutzerumgebung STRATA_API_KEY und wird nie ausgegeben.
param([string]$BaseUrl = 'http://127.0.0.1:8080')
$ErrorActionPreference = 'Stop'

$key = [Environment]::GetEnvironmentVariable('STRATA_API_KEY', 'User')
if (-not $key) { throw 'STRATA_API_KEY fehlt in der Benutzerumgebung.' }

$env:ANTHROPIC_BASE_URL = $BaseUrl
$env:ANTHROPIC_AUTH_TOKEN = $key
Remove-Item Env:ANTHROPIC_API_KEY -ErrorAction SilentlyContinue
$env:CLAUDE_CODE_MAX_CONTEXT_TOKENS = '65536'          # = Strata-Kontext (Preset IQ2_XS 64K)
$env:CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC = '1'    # keine Telemetrie/Updates aus dieser Sitzung
$env:DISABLE_AUTOUPDATER = '1'
Remove-Variable key

Set-Location $PSScriptRoot
# dontAsk: nur Erlaubtes läuft, alles andere wird abgelehnt. Keine MCP-Server (kein ha-mcp).
# Nur die nötigen Werkzeuge: spart ~25k Tokens Kontext (Strata-Fenster 64K, Claude Code verdichtet hier nicht von selbst).
claude --permission-mode dontAsk --strict-mcp-config --setting-sources project --tools "Bash,Read,Write,Edit,Glob,Grep"
