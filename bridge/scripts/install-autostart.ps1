#Requires -Version 5.1
<#
.SYNOPSIS
  Richtet herdr-ha-bridge als Aufgabe "bei Anmeldung" im eigenen Benutzerkonto ein (ohne Adminrechte).

.DESCRIPTION
  1. Veröffentlicht die Bridge nach %LOCALAPPDATA%\herdr-ha-bridge\app (dotnet publish, Release).
  2. Legt %APPDATA%\herdr-ha-bridge\bridge.yaml aus der Beispieldatei an, falls sie fehlt (danach anpassen!).
  3. Registriert die Aufgabe \ki-leitstand\herdr-ha-bridge: Trigger "bei Anmeldung" dieses Benutzers,
     interaktiv, eingeschränkte Rechte, Neustart bei Fehler, keine Laufzeitbegrenzung, nur eine Instanz.
  Die Aufgabe wird NICHT gestartet, außer mit -StartNow.

  Adminrechte: nicht nötig, solange die Aufgabe nur für den eigenen Benutzer gilt. Meldet Windows
  "Zugriff verweigert", ist das ein ADMIN-SCHRITT: dieses Skript dann in einer PowerShell
  "Als Administrator" ausführen (die Aufgabe läuft trotzdem im Benutzerkonto, nicht als Admin).

  Secrets: Das Skript liest oder schreibt keine Secrets. Es prüft nur, ob die Anmeldeinformation
  herdr-ha-bridge/mqtt existiert (cmdkey /list zeigt keine Kennwörter).

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File bridge\scripts\install-autostart.ps1
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File bridge\scripts\install-autostart.ps1 -StartNow
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File bridge\scripts\install-autostart.ps1 -Update

  -Update (Phase 4): laufende Aufgabe stoppen, Bridge und Hook neu veröffentlichen, Aufgabe starten.
  bridge.yaml und die Aufgabe selbst bleiben unverändert. Ein gerade wartender Hook verliert dabei seine
  Freigabe (Claude Code fragt dann normal im Terminal). Der Hook herdr-approve landet in
  %LOCALAPPDATA%\herdr-ha-bridge\hook und wird NICHT registriert (dafür register-approve-hook.ps1).
#>
[CmdletBinding()]
param(
    [switch]$StartNow,
    [switch]$SkipPublish,
    [switch]$Update
)

$ErrorActionPreference = 'Stop'

$TaskName = 'herdr-ha-bridge'
$TaskPath = '\ki-leitstand\'
$AppDir = Join-Path $env:LOCALAPPDATA 'herdr-ha-bridge\app'
$ConfigDir = Join-Path $env:APPDATA 'herdr-ha-bridge'
$ConfigFile = Join-Path $ConfigDir 'bridge.yaml'
$Exe = Join-Path $AppDir 'herdr-ha-bridge.exe'
$HookDir = Join-Path $env:LOCALAPPDATA 'herdr-ha-bridge\hook'

$RepoBridge = Split-Path -Parent $PSScriptRoot           # ...\bridge
$Project = Join-Path $RepoBridge 'src\HerdrBridge\HerdrBridge.csproj'
$HookProject = Join-Path $RepoBridge 'src\HerdrApprove\HerdrApprove.csproj'
# Phase 6 (contracts/secret-guard.md): herdr-secret-guard und herdr-mask ebenfalls nach $HookDir, NICHT registriert
$GuardProjects = @((Join-Path $RepoBridge 'src\HerdrSecretGuard\HerdrSecretGuard.csproj'), (Join-Path $RepoBridge 'src\HerdrMask\HerdrMask.csproj'))
$Example = Join-Path $RepoBridge 'bridge.example.yaml'

# Update: stoppen → veröffentlichen → starten, Konfiguration und Aufgabe unverändert
if ($Update) {
    $task = Get-ScheduledTask -TaskName $TaskName -TaskPath $TaskPath -ErrorAction SilentlyContinue
    if (-not $task) { throw "Aufgabe $TaskPath$TaskName nicht gefunden - zuerst ohne -Update installieren." }
    if ($task.State -eq 'Running') {
        Write-Host 'Stoppe laufende Bridge ...'
        Stop-ScheduledTask -TaskName $TaskName -TaskPath $TaskPath
        for ($i = 0; $i -lt 20 -and (Get-ScheduledTask -TaskName $TaskName -TaskPath $TaskPath).State -eq 'Running'; $i++) { Start-Sleep -Milliseconds 500 }
    }
    & dotnet publish $Project -c Release -o $AppDir --nologo
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish (Bridge) fehlgeschlagen (Exit $LASTEXITCODE) - Aufgabe ist gestoppt, alte Version mit Start-ScheduledTask wieder starten." }
    & dotnet publish $HookProject -c Release -o $HookDir --nologo
    if ($LASTEXITCODE -ne 0) { Write-Warning "Hook nicht veröffentlicht (Exit $LASTEXITCODE) - evtl. wartet gerade ein Hook (Datei gesperrt). Später mit -Update wiederholen." }
    foreach ($p in $GuardProjects) {
        & dotnet publish $p -c Release -o $HookDir --nologo
        if ($LASTEXITCODE -ne 0) { Write-Warning "$p nicht veröffentlicht (Exit $LASTEXITCODE) - evtl. Datei gesperrt. Später mit -Update wiederholen." }
    }
    # mqtt-v1 §14.7.2: Katalog nur aus %APPDATA%\herdr-ha-bridge\jobs.yaml (vom Koordinator nach Durchsicht kopiert)
    $JobsFile = Join-Path $ConfigDir 'jobs.yaml'
    if (-not (Test-Path $JobsFile)) {
        Write-Warning "Kein Auftragskatalog: $JobsFile fehlt. Nach Durchsicht aus dem Repo kopieren, dann Bridge neu starten."
    }
    if (Select-String -Path $ConfigFile -Pattern '^\s+path:\s*\S' -Quiet) {
        Write-Warning "bridge.yaml setzt einen Pfad (jobs.path?) - der Katalog soll aus $JobsFile kommen (Review M-2). Bitte prüfen."
    }
    Start-ScheduledTask -TaskName $TaskName -TaskPath $TaskPath
    Write-Host "Update fertig, Aufgabe gestartet. Log: $(Join-Path $env:LOCALAPPDATA 'herdr-ha-bridge\logs\herdr-ha-bridge.log')"
    exit 0
}

# 1. Veröffentlichen
if (-not $SkipPublish) {
    Write-Host "Veröffentliche Bridge nach $AppDir ..."
    $running = Get-ScheduledTask -TaskName $TaskName -TaskPath $TaskPath -ErrorAction SilentlyContinue
    if ($running -and $running.State -eq 'Running') {
        Write-Host 'Laufende Aufgabe wird für das Update gestoppt.'
        Stop-ScheduledTask -TaskName $TaskName -TaskPath $TaskPath
        Start-Sleep -Seconds 2
    }
    & dotnet publish $Project -c Release -o $AppDir --nologo
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish fehlgeschlagen (Exit $LASTEXITCODE)" }
    & dotnet publish $HookProject -c Release -o $HookDir --nologo
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish (Hook) fehlgeschlagen (Exit $LASTEXITCODE)" }
    foreach ($p in $GuardProjects) {
        & dotnet publish $p -c Release -o $HookDir --nologo
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish ($p) fehlgeschlagen (Exit $LASTEXITCODE)" }
    }
}
if (-not (Test-Path $Exe)) { throw "Programm nicht gefunden: $Exe" }

# 2. Konfiguration
if (-not (Test-Path $ConfigFile)) {
    New-Item -ItemType Directory -Force -Path $ConfigDir | Out-Null
    Copy-Item $Example $ConfigFile
    Write-Warning "Konfiguration angelegt: $ConfigFile - Platzhalter <HA_TS_IP> und <STRATA_PORT> ersetzen, sonst startet die Bridge nicht."
} else {
    Write-Host "Konfiguration vorhanden: $ConfigFile"
}
if ((Get-Content $ConfigFile -Raw) -match '<[A-Z_]+>') {
    Write-Warning 'bridge.yaml enthält noch Platzhalter.'
}

# Secret-Prüfung ohne Werte
$cred = & cmdkey.exe /list:herdr-ha-bridge/mqtt 2>$null | Out-String
if ($cred -notmatch 'herdr-ha-bridge/mqtt') {
    Write-Warning 'Anmeldeinformation herdr-ha-bridge/mqtt fehlt. Anlegen (Kennwort wird abgefragt, nicht im Verlauf):'
    Write-Host  '  cmdkey /generic:herdr-ha-bridge/mqtt /user:herdr_bridge /pass'
}
if (-not [Environment]::GetEnvironmentVariable('STRATA_API_KEY', 'User')) {
    Write-Warning 'Benutzer-Umgebungsvariable STRATA_API_KEY fehlt: local_ai meldet dann "unbekannt" (detail no_key).'
}

# 3. Aufgabe registrieren
$userId = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
$action = New-ScheduledTaskAction -Execute $Exe -WorkingDirectory $AppDir
$trigger = New-ScheduledTaskTrigger -AtLogOn -User $userId
$trigger.Delay = 'PT30S'   # Herdr und Tailscale Zeit zum Starten geben
$principal = New-ScheduledTaskPrincipal -UserId $userId -LogonType Interactive -RunLevel Limited
$settings = New-ScheduledTaskSettingsSet `
    -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
    -ExecutionTimeLimit ([TimeSpan]::Zero) `
    -RestartCount 5 -RestartInterval (New-TimeSpan -Minutes 1) `
    -MultipleInstances IgnoreNew `
    -StartWhenAvailable

try {
    Register-ScheduledTask -TaskName $TaskName -TaskPath $TaskPath -Action $action -Trigger $trigger `
        -Principal $principal -Settings $settings -Force `
        -Description 'herdr-ha-bridge: spiegelt Herdr-Agenten und Strata nach MQTT, Kommandos und Freigaben (Phase 4)' | Out-Null
} catch [Microsoft.Management.Infrastructure.CimException] {
    if ($_.Exception.Message -match 'Zugriff|Access') {
        Write-Error 'ADMIN-SCHRITT: Registrieren der Aufgabe wurde verweigert. Skript in einer PowerShell "Als Administrator" erneut ausführen (mit -SkipPublish).'
        exit 1
    }
    throw
}
Write-Host "Aufgabe $TaskPath$TaskName registriert (bei Anmeldung von $userId, +30 s)."

if ($StartNow) {
    Start-ScheduledTask -TaskName $TaskName -TaskPath $TaskPath
    Write-Host 'Aufgabe gestartet.'
}

Write-Host ''
Write-Host "Logs:    $(Join-Path $env:LOCALAPPDATA 'herdr-ha-bridge\logs\herdr-ha-bridge.log')"
Write-Host "Start:   Start-ScheduledTask -TaskPath '$TaskPath' -TaskName '$TaskName'"
Write-Host "Stopp:   Stop-ScheduledTask  -TaskPath '$TaskPath' -TaskName '$TaskName'"
Write-Host "Status:  Get-ScheduledTask   -TaskPath '$TaskPath' -TaskName '$TaskName' | Get-ScheduledTaskInfo"
