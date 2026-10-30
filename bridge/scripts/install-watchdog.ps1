#Requires -Version 5.1
<#
.SYNOPSIS
  Richtet einen Watchdog für herdr-ha-bridge ein (oder entfernt ihn): eine zweite geplante Aufgabe prüft alle 5 Minuten,
  ob die Aufgabe \ki-leitstand\herdr-ha-bridge läuft, und startet sie sonst neu.

.DESCRIPTION
  Anlass: Am 30.10.2026 endete die Bridge um 05:54 still (kein Fehler im Log, kein Absturz-Ereignis). Die Neustart-Regel
  der Aufgabe greift nur bei einem fehlgeschlagenen Start, nicht bei einem stillen Ende.
  - Läuft im eigenen Benutzerkonto, ohne Adminrechte, nur solange Tobias angemeldet ist.
  - Kein sichtbares Fenster (conhost --headless).
  - Jeder Neustart wird in %LOCALAPPDATA%\herdr-ha-bridge\logs\watchdog.log protokolliert.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File bridge\scripts\install-watchdog.ps1
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File bridge\scripts\install-watchdog.ps1 -Unregister
#>
[CmdletBinding()]
param([switch]$Unregister)

$ErrorActionPreference = 'Stop'
$taskPath = '\ki-leitstand\'
$taskName = 'herdr-ha-bridge-watchdog'
$dir = Join-Path $env:LOCALAPPDATA 'herdr-ha-bridge'
$check = Join-Path $dir 'watchdog.ps1'

if ($Unregister) {
    Unregister-ScheduledTask -TaskPath $taskPath -TaskName $taskName -Confirm:$false -ErrorAction SilentlyContinue
    Remove-Item $check -ErrorAction SilentlyContinue
    Write-Host 'Watchdog entfernt.'
    return
}

$body = @'
$t = Get-ScheduledTask -TaskPath '\ki-leitstand\' -TaskName 'herdr-ha-bridge' -ErrorAction SilentlyContinue
if ($t -and $t.State -ne 'Running' -and $t.State -ne 'Disabled') {
    Start-ScheduledTask -TaskPath '\ki-leitstand\' -TaskName 'herdr-ha-bridge'
    $log = Join-Path $env:LOCALAPPDATA 'herdr-ha-bridge\logs\watchdog.log'
    Add-Content -Path $log -Value ('{0:o} Bridge lief nicht (Zustand {1}), neu gestartet' -f (Get-Date).ToUniversalTime(), $t.State)
}
'@
New-Item -ItemType Directory -Force (Join-Path $dir 'logs') | Out-Null
[IO.File]::WriteAllText($check, $body, (New-Object Text.UTF8Encoding $true))

$action = New-ScheduledTaskAction -Execute 'conhost.exe' `
    -Argument "--headless powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File `"$check`""
$trigger = New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(1) -RepetitionInterval (New-TimeSpan -Minutes 5)
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
    -ExecutionTimeLimit (New-TimeSpan -Minutes 2) -MultipleInstances IgnoreNew
$principal = New-ScheduledTaskPrincipal -UserId $env:USERNAME -LogonType Interactive -RunLevel Limited

Register-ScheduledTask -TaskPath $taskPath -TaskName $taskName -Action $action -Trigger $trigger `
    -Settings $settings -Principal $principal -Description 'Startet herdr-ha-bridge neu, falls sie nicht läuft (alle 5 min).' -Force | Out-Null
Write-Host "Watchdog eingerichtet: $taskPath$taskName (alle 5 min). Log bei Neustart: $dir\logs\watchdog.log"
Write-Host 'Rückweg: dieses Skript mit -Unregister.'
