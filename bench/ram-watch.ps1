<#
.SYNOPSIS
  Beobachtet RAM, Auslagerung und Strata-Speicher über eine feste Dauer (Standard 60 min, alle 60 s).
  Ergebnis: bench/results/ram-<Zeitstempel>.csv (nicht versioniert). Windows PowerShell 5.1.
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\bench\ram-watch.ps1 -Minutes 60
#>
param(
    [int]$Minutes = 60,
    [int]$IntervalSec = 60,
    [string]$OutDir = ''
)
$ErrorActionPreference = 'Stop'
if (-not $OutDir) { $OutDir = Join-Path (Split-Path -Parent $MyInvocation.MyCommand.Path) 'results' }
New-Item -ItemType Directory -Force $OutDir | Out-Null
$csv = Join-Path $OutDir ("ram-{0}.csv" -f (Get-Date -Format 'yyyyMMdd-HHmmss'))
'zeit;ram_frei_gb;commit_gb;commit_limit_gb;pagefile_mb;strata_ws_gb;strata_commit_gb;vram_mib;claude_prozesse' | Out-File $csv -Encoding utf8

$end = (Get-Date).AddMinutes($Minutes)
while ((Get-Date) -lt $end) {
    $os = Get-CimInstance Win32_OperatingSystem
    $pf = (Get-CimInstance Win32_PageFileUsage | Measure-Object CurrentUsage -Sum).Sum
    $s = Get-Process strata -ErrorAction SilentlyContinue
    $vram = try { (& nvidia-smi --query-gpu=memory.used --format=csv,noheader,nounits) -join '' } catch { '' }
    $claude = @(Get-Process claude -ErrorAction SilentlyContinue).Count
    '{0};{1};{2};{3};{4};{5};{6};{7};{8}' -f (Get-Date -Format 's'),
        [math]::Round($os.FreePhysicalMemory / 1MB, 2),
        [math]::Round(($os.TotalVirtualMemorySize - $os.FreeVirtualMemory) / 1MB, 2),
        [math]::Round($os.TotalVirtualMemorySize / 1MB, 2),
        $pf,
        $(if ($s) { [math]::Round(($s | Measure-Object WorkingSet64 -Sum).Sum / 1GB, 2) } else { '' }),
        $(if ($s) { [math]::Round(($s | Measure-Object PrivateMemorySize64 -Sum).Sum / 1GB, 2) } else { '' }),
        $vram, $claude | Out-File $csv -Append -Encoding utf8
    Start-Sleep -Seconds $IntervalSec
}
Write-Host "Ergebnis: $csv"
