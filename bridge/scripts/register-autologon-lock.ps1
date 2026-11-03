#Requires -Version 5.1
<#
.SYNOPSIS
  Schicht 1 der Sperre nach Autologon (power-v1 §9): Windows-Aufgabe \ki-leitstand\sperre-nach-autologon.

.DESCRIPTION
  Registriert eine Aufgabe mit Trigger "bei Anmeldung" dieses Benutzers (interaktiv, eingeschränkte Rechte).
  Die Aktion sperrt die Arbeitsstation NUR, wenn AutoAdminLogon = 1 UND der PC vor weniger als 5 Minuten
  gestartet ist (Systemlaufzeit). Eine manuelle Anmeldung nach langer Laufzeit sperrt nicht.
  Der Aufgabentext ist fest (kein Parameter, keine Benutzereingabe). Die Aufgabe ist Windows, nicht die Bridge:
  rundll32.exe user32.dll,LockWorkStation ist hier erlaubt.

  Das Skript registriert NICHT von selbst: ohne -Register passiert nichts außer der Ausgabe.
  -WhatIf zeigt, was registriert würde, und ändert nichts.

  Adminrechte: voraussichtlich nicht nötig (Aufgabe nur für den eigenen Benutzer, Trigger mit -User, RunLevel Limited;
  wie install-autostart.ps1). Meldet Windows "Zugriff verweigert", ist das ein ADMIN-SCHRITT: Skript dann in einer
  PowerShell "Als Administrator" erneut ausführen (die Aufgabe läuft trotzdem im Benutzerkonto).
  Das Skript liest nur den Registrywert AutoAdminLogon (kein Kennwort, DefaultPassword wird nie gelesen).

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File bridge\scripts\register-autologon-lock.ps1 -WhatIf
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File bridge\scripts\register-autologon-lock.ps1 -Register
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File bridge\scripts\register-autologon-lock.ps1 -Unregister
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [switch]$Register,
    [switch]$Unregister
)

$ErrorActionPreference = 'Stop'

$TaskName = 'sperre-nach-autologon'
$TaskPath = '\ki-leitstand\'

# Fester Text: Sperren nur bei AutoAdminLogon = 1 und Systemlaufzeit < 5 min (TickCount64 in ms).
$Inline = "if (((Get-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon' -Name AutoAdminLogon -ErrorAction SilentlyContinue).AutoAdminLogon -eq '1') -and ([Environment]::TickCount64 -lt 300000)) { & rundll32.exe user32.dll,LockWorkStation }"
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
Write-Host "Trigger:   bei Anmeldung von $userId"
Write-Host "Aktion:    powershell.exe $Arguments"

if (-not $Register -and -not $WhatIfPreference) {
    Write-Host ''
    Write-Host 'Nichts registriert. Mit -Register registrieren, mit -WhatIf nur anzeigen.'
    exit 0
}

if ($PSCmdlet.ShouldProcess("$TaskPath$TaskName", 'Aufgabe registrieren')) {
    $action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument $Arguments
    $trigger = New-ScheduledTaskTrigger -AtLogOn -User $userId
    $principal = New-ScheduledTaskPrincipal -UserId $userId -LogonType Interactive -RunLevel Limited
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
        -ExecutionTimeLimit (New-TimeSpan -Minutes 1) -MultipleInstances IgnoreNew
    try {
        Register-ScheduledTask -TaskName $TaskName -TaskPath $TaskPath -Action $action -Trigger $trigger `
            -Principal $principal -Settings $settings -Force `
            -Description 'Sperrt die Sitzung nach Autologon (AutoAdminLogon = 1, Systemlaufzeit < 5 min). Schicht 1, power-v1 §9' | Out-Null
    } catch [Microsoft.Management.Infrastructure.CimException] {
        if ($_.Exception.Message -match 'Zugriff|Access') {
            Write-Error 'ADMIN-SCHRITT: Registrieren wurde verweigert. Skript in einer PowerShell "Als Administrator" erneut ausführen.'
            exit 1
        }
        throw
    }
    Write-Host "Aufgabe $TaskPath$TaskName registriert."
}
