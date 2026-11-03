#Requires -Version 5.1
<#
.SYNOPSIS
  Schicht 1 der Sperre nach Autologon (power-v1 §9): Windows-Aufgabe \ki-leitstand\sperre-nach-autologon.

.DESCRIPTION
  Registriert eine Aufgabe mit Trigger "bei Anmeldung" dieses Benutzers (interaktiv, eingeschränkte Rechte).
  Die Aktion sperrt die Arbeitsstation NUR, wenn AutoAdminLogon = 1 UND der PC vor weniger als 5 Minuten
  gestartet ist (Systemlaufzeit aus LastBootUpTime; nicht lesbar = sperren, fail-safe). Eine manuelle Anmeldung nach langer Laufzeit sperrt nicht.
  Der Aufgabentext ist fest (kein Parameter, keine Benutzereingabe). Die Aufgabe ist Windows, nicht die Bridge:
  rundll32.exe user32.dll,LockWorkStation ist hier erlaubt.

  Das Skript registriert NICHT von selbst: ohne -Register passiert nichts außer der Ausgabe.
  -WhatIf zeigt, was registriert würde, und ändert nichts.
  -Check wertet nur die Bedingung aus (ohne Sperrzeile) und gibt True/False aus.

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
    [switch]$Unregister,
    [switch]$Check
)

$ErrorActionPreference = 'Stop'

$TaskName = 'sperre-nach-autologon'
$TaskPath = '\ki-leitstand\'

# Fester Text (einfache Anführungszeichen: kein $ wird hier ausgewertet). Windows PowerShell 5.1 hat kein
# [Environment]::TickCount64; die Systemlaufzeit kommt aus Win32_OperatingSystem.LastBootUpTime.
# FAIL-SAFE: Ist die Laufzeit nicht lesbar, gilt die Bedingung als erfüllt und es wird gesperrt.
# Ist AutoAdminLogon nicht lesbar oder nicht 1, wird nicht gesperrt (kein Autologon).
$Condition = @'
((Get-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon' -Name AutoAdminLogon -ErrorAction SilentlyContinue).AutoAdminLogon -eq '1') -and (($up = try { (Get-Date) - (Get-CimInstance -ClassName Win32_OperatingSystem -ErrorAction Stop).LastBootUpTime } catch { $null }) -eq $null -or $up.TotalMinutes -lt 5)
'@
$Condition = $Condition.Trim()
$Inline = 'if (' + $Condition + ') { & rundll32.exe user32.dll,LockWorkStation }'
$Arguments = '-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -Command "' + $Inline + '"'

if ($Check) {
    # Nur den Bedingungsausdruck auswerten (in Windows PowerShell 5.1, wie die Aufgabe), die Sperrzeile wird NICHT ausgeführt.
    $result = & powershell.exe -NoProfile -NonInteractive -Command $Condition
    Write-Host "Bedingung (True = die Aufgabe würde jetzt sperren): $result"
    exit 0
}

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
