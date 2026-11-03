<#
.SYNOPSIS
  Richtet die Ordner und festen Dateien fuer die Briefing-Annahme ein (Vertrag workflow-v1, Abschnitt 10).
.DESCRIPTION
  - legt Ordner unter <Root> an
  - kopiert Prompt und Checkliste nach <BridgeDir>\workflow (ueberschreibt)
  - schreibt config\annahme-settings.json, projects.yaml, config\workflow.yaml nur, wenn sie fehlen
  Keine Adminrechte, keine Aufgabenplanung. Mit -WhatIf werden nur Aktionen angezeigt.
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$Root = (Join-Path $env:USERPROFILE 'ki-workflow'),
    [string]$BridgeDir = (Join-Path $env:APPDATA 'herdr-ha-bridge')
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$wf = Join-Path $repo 'workflow'

$quellen = @{
    prompt    = Join-Path $wf 'prompts\briefing_neu.md'
    checkliste = Join-Path $wf 'briefing-checkliste.md'
    settings  = Join-Path $wf 'config\annahme-settings.template.json'
    projects  = Join-Path $wf 'templates\projects.v0.yaml'
    workflow  = Join-Path $wf 'templates\workflow.yaml'
}
foreach ($k in $quellen.Keys) {
    if (-not (Test-Path -LiteralPath $quellen[$k])) { throw "Quelle fehlt: $($quellen[$k])" }
}

function Sichere-Ordner([string]$pfad) {
    if (-not (Test-Path -LiteralPath $pfad)) {
        if ($PSCmdlet.ShouldProcess($pfad, 'Ordner anlegen')) {
            New-Item -ItemType Directory -Path $pfad | Out-Null
        }
    }
}

function Kopiere([string]$von, [string]$nach, [bool]$ueberschreiben) {
    $da = Test-Path -LiteralPath $nach
    if ($da -and -not $ueberschreiben) { Write-Host "vorhanden, unveraendert: $nach"; return }
    $aktion = if ($da) { 'Datei ueberschreiben' } else { 'Datei anlegen' }
    if ($PSCmdlet.ShouldProcess($nach, $aktion)) {
        Copy-Item -LiteralPath $von -Destination $nach -Force
    }
}

# Ordner (Vertrag Abschnitt 2)
foreach ($d in @('', 'eingang', 'eingang\.abgelehnt', 'projects', 'config', 'usage')) {
    Sichere-Ordner (Join-Path $Root $d).TrimEnd('\')
}
$feste = Join-Path $BridgeDir 'workflow'
Sichere-Ordner $feste
Sichere-Ordner (Join-Path $feste 'prompts')

# Feste Dateien der Bridge (werden ueberschrieben)
Kopiere $quellen.prompt     (Join-Path $feste 'prompts\briefing_neu.md') $true
Kopiere $quellen.checkliste (Join-Path $feste 'briefing-checkliste.md') $true

# Settings der Annahme-Sitzung: Vorlage mit echtem Pfad, nur wenn fehlend
$settingsZiel = Join-Path $Root 'config\annahme-settings.json'
if (Test-Path -LiteralPath $settingsZiel) {
    Write-Host "vorhanden, unveraendert: $settingsZiel"
} elseif ($PSCmdlet.ShouldProcess($settingsZiel, 'Datei anlegen (aus Vorlage)')) {
    $text = [IO.File]::ReadAllText($quellen.settings)
    $text = $text.Replace('{{WORKFLOW_ROOT}}', $Root.Replace('\', '/'))
    [IO.File]::WriteAllText($settingsZiel, $text, (New-Object Text.UTF8Encoding($false)))
}

# Register und Schwellen: nur wenn fehlend
Kopiere $quellen.projects (Join-Path $Root 'projects.yaml') $false
Kopiere $quellen.workflow (Join-Path $Root 'config\workflow.yaml') $false
