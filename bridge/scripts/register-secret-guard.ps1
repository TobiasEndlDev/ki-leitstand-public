#Requires -Version 5.1
<#
.SYNOPSIS
  Registriert (oder entfernt) den Hook herdr-secret-guard (UserPromptSubmit) in %USERPROFILE%\.claude\settings.json (contracts/secret-guard.md §1).

.DESCRIPTION
  NICHT ohne Tobias' OK ausführen (secret-guard v1 §1).

  - Ergänzt hooks.UserPromptSubmit um genau einen Eintrag (ohne matcher): type command, timeout 10,
    command = Pfad zu herdr-secret-guard.exe. Der eigene Eintrag wird am GENAUEN Befehl (Pfad) erkannt,
    nicht per Teilstring (approval-v1 §11.3); ein vorhandener eigener Eintrag wird ersetzt (idempotent).
  - Alles andere bleibt inhaltlich unverändert (z. B. der SessionStart-Hook der Herdr-Integration).
    Hinweis: Die Datei wird einheitlich mit 2 Leerzeichen eingerückt neu geschrieben; der Diff zeigt das.
  - Legt vorher eine Sicherung an (settings.json.bak-JJJJMMTT-HHMMSS) und zeigt den Diff.
  - BRICHT AB, wenn es weitere UserPromptSubmit-Hooks gibt (wie approval-v1 §11.3).
  - -Unregister entfernt nur den Eintrag mit genau diesem Befehl.
  Vorher prüft der Koordinator die settings*.json der Workspaces (Projekt-, lokale Einstellungen) auf
  fremde UserPromptSubmit-Hooks – dieses Skript sieht nur die angegebene Datei.
  Die JSON-Bearbeitung macht herdr-secret-guard.exe selbst (--settings-add/--settings-remove), weil
  ConvertTo-Json in Windows PowerShell 5.1 Strukturen verändern kann.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File bridge\scripts\register-secret-guard.ps1
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File bridge\scripts\register-secret-guard.ps1 -Unregister
#>
[CmdletBinding()]
param(
    [switch]$Unregister,
    [string]$Exe = (Join-Path $env:LOCALAPPDATA 'herdr-ha-bridge\hook\herdr-secret-guard.exe'),
    [string]$Settings = (Join-Path $env:USERPROFILE '.claude\settings.json'),
    [switch]$Yes
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path $Exe)) {
    throw "herdr-secret-guard.exe nicht gefunden: $Exe (zuerst install-autostart.ps1 bzw. -Update ausführen)"
}

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$tmp = Join-Path ([IO.Path]::GetTempPath()) "claude-settings-$stamp.json"

if ($Unregister) {
    & $Exe --settings-remove $Settings $tmp $Exe
} else {
    & $Exe --settings-add $Settings $tmp $Exe
}
if ($LASTEXITCODE -eq 3) {
    Write-Error 'ABBRUCH: weitere UserPromptSubmit-Hooks in der settings.json (siehe oben). Nichts geändert. Erst klären.'
    exit 3
}
if ($LASTEXITCODE -ne 0) { throw "herdr-secret-guard meldet Fehler (Exit $LASTEXITCODE)" }

Write-Host "Änderung an $Settings :"
$git = Get-Command git -ErrorAction SilentlyContinue
if ($git -and (Test-Path $Settings)) {
    & git --no-pager diff --no-index -- $Settings $tmp
} elseif (Test-Path $Settings) {
    Compare-Object (Get-Content $Settings) (Get-Content $tmp) | Format-Table -AutoSize
} else {
    Get-Content $tmp
}

if (-not $Yes) {
    $answer = Read-Host 'Übernehmen? (j/n)'
    if ($answer -notin @('j', 'J', 'y', 'Y')) {
        Remove-Item $tmp
        Write-Host 'Abgebrochen, nichts geändert.'
        exit 0
    }
}

if (Test-Path $Settings) {
    $backup = "$Settings.bak-$stamp"
    Copy-Item $Settings $backup
    Write-Host "Sicherung: $backup"
}
Move-Item -Force $tmp $Settings
Write-Host ($(if ($Unregister) { 'herdr-secret-guard entfernt.' } else { 'herdr-secret-guard registriert (wirkt in neu gestarteten Claude-Code-Sitzungen; der Leitstand mit --setting-sources project ist nicht betroffen).' }))
Write-Host "Rückweg: Sicherung zurückkopieren oder dieses Skript mit -Unregister."
