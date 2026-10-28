#Requires -Version 5.1
<#
.SYNOPSIS
  Registriert (oder entfernt) den Hook herdr-approve in %USERPROFILE%\.claude\settings.json (approval-v1 §4).

.DESCRIPTION
  NICHT ohne Tobias' OK ausführen (F-7: Registrierung erst nach dem Review).

  - Ergänzt hooks.PermissionRequest um genau einen Eintrag: matcher "*", type command, timeout 360,
    command = Pfad zu herdr-approve.exe. Ein vorhandener herdr-approve-Eintrag wird ersetzt (idempotent).
  - Alles andere bleibt inhaltlich unverändert (z. B. der SessionStart-Hook der Herdr-Integration).
    Hinweis: Die Datei wird einheitlich mit 2 Leerzeichen eingerückt neu geschrieben; der Diff zeigt das.
  - Legt vorher eine Sicherung an (settings.json.bak-JJJJMMTT-HHMMSS) und zeigt den Diff.
  - Warnt, wenn es weitere PermissionRequest-Hooks gibt (ein zweiter erlaubender Hook wäre ein Befund).
  - -Unregister entfernt nur den herdr-approve-Eintrag.
  Die JSON-Bearbeitung macht herdr-approve.exe selbst (--settings-add/--settings-remove), weil
  ConvertTo-Json in Windows PowerShell 5.1 Strukturen verändern kann.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File bridge\scripts\register-approve-hook.ps1
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File bridge\scripts\register-approve-hook.ps1 -Unregister
#>
[CmdletBinding()]
param(
    [switch]$Unregister,
    [string]$Exe = (Join-Path $env:LOCALAPPDATA 'herdr-ha-bridge\hook\herdr-approve.exe'),
    [string]$Settings = (Join-Path $env:USERPROFILE '.claude\settings.json'),
    [switch]$Yes
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path $Exe)) {
    throw "herdr-approve.exe nicht gefunden: $Exe (zuerst install-autostart.ps1 bzw. -Update ausführen)"
}

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$tmp = Join-Path ([IO.Path]::GetTempPath()) "claude-settings-$stamp.json"

if ($Unregister) {
    & $Exe --settings-remove $Settings $tmp
} else {
    & $Exe --settings-add $Settings $tmp $Exe
}
if ($LASTEXITCODE -ne 0) { throw "herdr-approve meldet Fehler (Exit $LASTEXITCODE)" }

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
Write-Host ($(if ($Unregister) { 'herdr-approve-Hook entfernt.' } else { 'herdr-approve-Hook registriert (wirkt in neu gestarteten Claude-Code-Sitzungen).' }))
Write-Host "Rückweg: Sicherung zurückkopieren oder dieses Skript mit -Unregister."
