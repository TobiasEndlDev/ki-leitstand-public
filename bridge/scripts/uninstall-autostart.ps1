#Requires -Version 5.1
<#
.SYNOPSIS
  Entfernt die Aufgabe \ki-leitstand\herdr-ha-bridge (und optional die veröffentlichte Bridge).

.DESCRIPTION
  Stoppt die laufende Aufgabe und hebt die Registrierung auf. Konfiguration (%APPDATA%\herdr-ha-bridge)
  und Logs (%LOCALAPPDATA%\herdr-ha-bridge\logs) bleiben erhalten, außer mit -Purge.
  Die Anmeldeinformation herdr-ha-bridge/mqtt wird nie angefasst (bei Bedarf: cmdkey /delete:herdr-ha-bridge/mqtt).

  Hinweis: Stop-ScheduledTask beendet den Prozess hart. Der Broker setzt dann per LWT
  herdr/bridge/availability = offline (spätestens nach ca. 45 s).

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File bridge\scripts\uninstall-autostart.ps1
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File bridge\scripts\uninstall-autostart.ps1 -RemoveApp
#>
[CmdletBinding()]
param(
    [switch]$RemoveApp,
    [switch]$Purge
)

$ErrorActionPreference = 'Stop'
$TaskName = 'herdr-ha-bridge'
$TaskPath = '\ki-leitstand\'
$AppDir = Join-Path $env:LOCALAPPDATA 'herdr-ha-bridge\app'

$task = Get-ScheduledTask -TaskName $TaskName -TaskPath $TaskPath -ErrorAction SilentlyContinue
if ($task) {
    if ($task.State -eq 'Running') {
        Stop-ScheduledTask -TaskName $TaskName -TaskPath $TaskPath
        Write-Host 'Aufgabe gestoppt.'
    }
    try {
        Unregister-ScheduledTask -TaskName $TaskName -TaskPath $TaskPath -Confirm:$false
        Write-Host "Aufgabe $TaskPath$TaskName entfernt."
    } catch [Microsoft.Management.Infrastructure.CimException] {
        Write-Error 'ADMIN-SCHRITT: Entfernen verweigert. Skript in einer PowerShell "Als Administrator" erneut ausführen.'
        exit 1
    }
} else {
    Write-Host 'Aufgabe nicht vorhanden.'
}

# Falls die Bridge manuell läuft: nur Prozesse aus dem App-Ordner beenden.
Get-Process -Name 'herdr-ha-bridge' -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -and $_.Path.StartsWith($AppDir, [StringComparison]::OrdinalIgnoreCase) } |
    ForEach-Object { Stop-Process -Id $_.Id -Confirm:$false; Write-Host "Prozess $($_.Id) beendet." }

if ($RemoveApp -or $Purge) {
    if (Test-Path $AppDir) {
        Remove-Item -Recurse -Force $AppDir -Confirm:$false
        Write-Host "Entfernt: $AppDir"
    }
}
if ($Purge) {
    foreach ($dir in @((Join-Path $env:APPDATA 'herdr-ha-bridge'), (Join-Path $env:LOCALAPPDATA 'herdr-ha-bridge'))) {
        if (Test-Path $dir) {
            Remove-Item -Recurse -Force $dir -Confirm:$false
            Write-Host "Entfernt: $dir"
        }
    }
}
