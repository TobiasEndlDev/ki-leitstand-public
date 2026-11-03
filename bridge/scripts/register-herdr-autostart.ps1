#Requires -Version 5.1
<#
.SYNOPSIS
  Startet Herdr nach der Anmeldung: Windows-Aufgabe \ki-leitstand\herdr-autostart.

.DESCRIPTION
  Nach Autologon startet die Bridge, Herdr aber nicht; dann bleibt pc_ready aus. Diese Aufgabe startet Herdr wie
  Tobias von Hand: ein minimiertes Fenster mit "herdr" (der Client startet selbst "herdr.exe server" und stellt
  die Sitzungen wieder her).

  Trigger: bei Anmeldung dieses Benutzers, 10 s Verzögerung, interaktiv, RunLevel Limited.
  Aktion (fester Text, kein Parameter, kein Netz): "herdr status server" fragen; nur wenn der Server nicht
  "status: running" meldet, wird gestartet:  cmd.exe /c start "herdr" /min cmd.exe /k herdr
  So entsteht kein zweiter Client, wenn Herdr schon läuft. Ist herdr nicht auffindbar, gilt das als "nicht running"
  und der Start zeigt den Fehler im Fenster.

  Das Skript registriert NICHT von selbst: ohne -Register passiert nichts außer der Ausgabe.
  -WhatIf zeigt, was registriert würde, und ändert nichts. -Unregister entfernt die Aufgabe.

  Adminrechte: voraussichtlich nicht nötig (Aufgabe nur für den eigenen Benutzer, Trigger mit -User, RunLevel Limited;
  wie install-autostart.ps1). Meldet Windows "Zugriff verweigert", ist das ein ADMIN-SCHRITT: Skript dann in einer
  PowerShell "Als Administrator" erneut ausführen (die Aufgabe läuft trotzdem im Benutzerkonto).

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File bridge\scripts\register-herdr-autostart.ps1 -WhatIf
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File bridge\scripts\register-herdr-autostart.ps1 -Register
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File bridge\scripts\register-herdr-autostart.ps1 -Unregister
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [switch]$Register,
    [switch]$Unregister
)

$ErrorActionPreference = 'Stop'

$TaskName = 'herdr-autostart'
$TaskPath = '\ki-leitstand\'

# Fester Text (einfache Anführungszeichen: kein $ wird hier ausgewertet). Das Anführungszeichen für den Fenstertitel
# kommt über [char]34, weil der ganze Text selbst in Anführungszeichen als -Command übergeben wird.
$Inline = @'
$s = (& herdr status server 2>&1 | Out-String); if ($s -notmatch '(?m)^\s*status:\s*running\s*$') { $q = [char]34; Start-Process -FilePath cmd.exe -WindowStyle Hidden -ArgumentList ('/c start ' + $q + 'herdr' + $q + ' /min cmd.exe /k herdr') }
'@
$Inline = $Inline.Trim()
$Arguments = '-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -Command "' + $Inline + '"'

if ($Unregister) {
    if ($PSCmdlet.ShouldProcess("$TaskPath$TaskName", 'Aufgabe entfernen')) {
        Unregister-ScheduledTask -TaskName $TaskName -TaskPath $TaskPath -Confirm:$false
        Write-Host "Aufgabe $TaskPath$TaskName entfernt."
    }
    exit 0
}

$userId = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
Write-Host "Aufgabe:   $TaskPath$TaskName"
Write-Host "Trigger:   bei Anmeldung von $userId, +10 s"
Write-Host "Aktion:    powershell.exe $Arguments"

if (-not $Register -and -not $WhatIfPreference) {
    Write-Host ''
    Write-Host 'Nichts registriert. Mit -Register registrieren, mit -WhatIf nur anzeigen.'
    exit 0
}

if ($PSCmdlet.ShouldProcess("$TaskPath$TaskName", 'Aufgabe registrieren')) {
    $action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument $Arguments
    $trigger = New-ScheduledTaskTrigger -AtLogOn -User $userId
    $trigger.Delay = 'PT10S'
    $principal = New-ScheduledTaskPrincipal -UserId $userId -LogonType Interactive -RunLevel Limited
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
        -ExecutionTimeLimit (New-TimeSpan -Minutes 1) -MultipleInstances IgnoreNew
    try {
        Register-ScheduledTask -TaskName $TaskName -TaskPath $TaskPath -Action $action -Trigger $trigger `
            -Principal $principal -Settings $settings -Force `
            -Description 'Startet Herdr nach der Anmeldung (minimiertes Fenster), nur wenn der Herdr-Server nicht läuft' | Out-Null
    } catch [Microsoft.Management.Infrastructure.CimException] {
        if ($_.Exception.Message -match 'Zugriff|Access') {
            Write-Error 'ADMIN-SCHRITT: Registrieren wurde verweigert. Skript in einer PowerShell "Als Administrator" erneut ausführen.'
            exit 1
        }
        throw
    }
    Write-Host "Aufgabe $TaskPath$TaskName registriert."
}
