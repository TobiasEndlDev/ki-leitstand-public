<#
.SYNOPSIS
  Misst Strata (OpenAI-kompatibel, /v1/chat/completions): Zeit bis zur ersten Ausgabe (TTFT),
  Ausgabe-Tokens/s für Prompts mit ~2K, ~8K, ~32K Tokens, eine Folgefrage im selben Chat und
  zwei gleichzeitige Anfragen (Warteschlangeneffekt).

.DESCRIPTION
  - Der API-Key wird zur Laufzeit aus der Benutzerumgebung gelesen (STRATA_API_KEY) und nie ausgegeben.
  - Jeder Prompt beginnt mit einer Zufallskennung, damit kein Prompt-Cache greift (außer bei der Folgefrage).
  - TTFT = Zeit vom Absenden bis zum ersten gestreamten Token (Antwort oder Denkschritt), clientseitig gemessen.
  - Ergebnisse: bench/results/<Zeitstempel>.json und .md (bench/results/ ist nicht versioniert).
  - Windows PowerShell 5.1 kompatibel.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\bench\strata-bench.ps1
  powershell -ExecutionPolicy Bypass -File .\bench\strata-bench.ps1 -Sizes 2000,8000 -SkipParallel
#>
[CmdletBinding()]
param(
    [string]$BaseUrl = 'http://127.0.0.1:8080',
    [int[]]$Sizes = @(2000, 8000, 32000),
    [int]$MaxTokens = 256,
    [int]$TimeoutSec = 600,
    [switch]$SkipFollowUp,
    [switch]$SkipParallel,
    [string]$OutDir = ''
)

$ErrorActionPreference = 'Stop'
# PowerShell 5.1 kennt $PSScriptRoot in Parameter-Standardwerten noch nicht
if (-not $OutDir) { $OutDir = Join-Path (Split-Path -Parent $MyInvocation.MyCommand.Path) 'results' }

# --- Hilfsfunktionen -------------------------------------------------------------------------

function Get-StrataKey {
    # Nur aus der Benutzerumgebung lesen – damit Herdr nicht neu gestartet werden muss. Nie ausgeben.
    $k = [Environment]::GetEnvironmentVariable('STRATA_API_KEY', 'User')
    if ([string]::IsNullOrWhiteSpace($k)) { return $null }
    return $k
}

function New-FillerPrompt([int]$approxTokens, [string]$nonce) {
    # Deutscher Fülltext mit laufenden Nummern; gemessen ~2 Zeichen je Token (Qwen-Tokenizer, Zahlen + Deutsch).
    # Die tatsächliche Tokenzahl meldet der Server (usage.prompt_tokens).
    $sb = New-Object System.Text.StringBuilder
    [void]$sb.AppendLine("Kennung $nonce. Lies das folgende Protokoll und beantworte danach die Frage.")
    $i = 0
    while ($sb.Length -lt ($approxTokens * 2)) {
        $i++
        [void]$sb.AppendLine("Eintrag $i ($nonce): Sensor $($i % 37) meldet $([math]::Round(18 + ($i % 70) / 10, 1)) Grad, Zustand $('ok','warm','kalt','unbekannt')[$i % 4], geprüft um $('{0:00}:{1:00}' -f ($i % 24), ($i % 60)).")
    }
    [void]$sb.AppendLine("Frage: Fasse in drei kurzen Sätzen zusammen, welche Zustände im Protokoll vorkommen.")
    return $sb.ToString()
}

function Invoke-StrataStream {
    param(
        [Parameter(Mandatory)] [object[]]$Messages,
        [string]$Model,
        [string]$Key,
        [string]$Url,
        [int]$MaxTok,
        [int]$Timeout
    )
    $body = @{
        model          = $Model
        messages       = $Messages
        max_tokens     = $MaxTok
        temperature    = 0.2
        stream         = $true
        stream_options = @{ include_usage = $true }
    } | ConvertTo-Json -Depth 10 -Compress
    $bytes = [Text.Encoding]::UTF8.GetBytes($body)

    $req = [System.Net.HttpWebRequest]::Create("$Url/v1/chat/completions")
    $req.Method = 'POST'
    $req.ContentType = 'application/json; charset=utf-8'
    $req.Timeout = $Timeout * 1000
    $req.ReadWriteTimeout = $Timeout * 1000
    $req.Proxy = $null
    if ($Key) { $req.Headers.Add('Authorization', "Bearer $Key") }

    $sw = [Diagnostics.Stopwatch]::StartNew()
    $stream = $req.GetRequestStream(); $stream.Write($bytes, 0, $bytes.Length); $stream.Close()

    $ttft = $null; $chunks = 0; $text = New-Object System.Text.StringBuilder
    $usage = $null; $timings = $null; $finish = $null
    $resp = $req.GetResponse()
    $reader = New-Object System.IO.StreamReader($resp.GetResponseStream(), [Text.Encoding]::UTF8)
    try {
        while (-not $reader.EndOfStream) {
            $line = $reader.ReadLine()
            if (-not $line.StartsWith('data:')) { continue }
            $data = $line.Substring(5).Trim()
            if ($data -eq '[DONE]') { break }
            $obj = $data | ConvertFrom-Json
            if ($obj.usage) { $usage = $obj.usage }
            if ($obj.timings) { $timings = $obj.timings }
            foreach ($c in @($obj.choices)) {
                if (-not $c) { continue }
                $d = $c.delta
                $piece = $null
                if ($d.content) { $piece = $d.content } elseif ($d.reasoning_content) { $piece = $d.reasoning_content } elseif ($d.reasoning) { $piece = $d.reasoning }
                if ($piece) {
                    if ($null -eq $ttft) { $ttft = $sw.Elapsed.TotalSeconds }
                    $chunks++
                    if ($d.content) { [void]$text.Append($d.content) }
                }
                if ($c.finish_reason) { $finish = $c.finish_reason }
            }
        }
    } finally { $reader.Close(); $resp.Close() }
    $total = $sw.Elapsed.TotalSeconds

    $outTok = if ($usage -and $usage.completion_tokens) { [int]$usage.completion_tokens } else { $chunks }
    $genSec = if ($null -ne $ttft) { $total - $ttft } else { $null }
    [pscustomobject]@{
        ttft_s         = if ($null -ne $ttft) { [math]::Round($ttft, 3) } else { $null }
        total_s        = [math]::Round($total, 3)
        prompt_tokens  = if ($usage) { $usage.prompt_tokens } else { $null }
        output_tokens  = $outTok
        tok_per_s      = if ($genSec -and $genSec -gt 0 -and $outTok -gt 1) { [math]::Round(($outTok - 1) / $genSec, 1) } else { $null }
        server_timings = $timings
        finish_reason  = $finish
        answer         = $text.ToString()
    }
}

function Get-Memory {
    $os = Get-CimInstance Win32_OperatingSystem
    $vram = $null
    try { $vram = (& nvidia-smi --query-gpu=memory.used,memory.total --format=csv,noheader,nounits) -join ' ' } catch { }
    [pscustomobject]@{
        ram_free_gb  = [math]::Round($os.FreePhysicalMemory / 1MB, 1)
        ram_total_gb = [math]::Round($os.TotalVisibleMemorySize / 1MB, 1)
        vram_mib     = $vram
    }
}

# --- Ablauf ----------------------------------------------------------------------------------

$key = Get-StrataKey
$headers = @{}
if ($key) { $headers['Authorization'] = "Bearer $key" }

try { $health = Invoke-RestMethod "$BaseUrl/health" -TimeoutSec 10 } catch { throw "Strata nicht erreichbar unter $BaseUrl ($($_.Exception.Message))" }
$models = Invoke-RestMethod "$BaseUrl/v1/models" -Headers $headers -TimeoutSec 10
$model = $models.data[0].id
Write-Host "Strata: $model, Kontext $($health.max_context), Key $(if ($key) {'gesetzt'} else {'nicht gesetzt'})"

$result = [ordered]@{
    started    = (Get-Date).ToString('s')
    base_url   = $BaseUrl
    model      = $model
    context    = $health.max_context
    max_tokens = $MaxTokens
    memory_before = Get-Memory
    runs       = @()
    follow_up  = $null
    parallel   = $null
}

function Invoke-FollowUp($msgs, $answer) {
    # Folgefrage im selben Chat: gleicher Verlauf + Antwort + kurze Frage → Prompt-Cache sollte greifen.
    # Läuft direkt nach dem Bezugslauf, damit kein anderer Prompt den Cache (1 Slot) überschreibt.
    $m = @($msgs) + @(@{ role = 'assistant'; content = $(if ($answer) { $answer } else { 'OK.' }) }, @{ role = 'user'; content = 'Und welcher Zustand kommt am häufigsten vor? Ein Satz.' })
    Write-Host "  Folgefrage ..." -NoNewline
    $f = Invoke-StrataStream -Messages $m -Model $model -Key $key -Url $BaseUrl -MaxTok 128 -Timeout $TimeoutSec
    Write-Host " TTFT $($f.ttft_s) s, Prompt $($f.prompt_tokens) Tokens"
    return [pscustomobject]@{ ttft_s = $f.ttft_s; total_s = $f.total_s; prompt_tokens = $f.prompt_tokens; tok_per_s = $f.tok_per_s; server_timings = $f.server_timings }
}

# Bezugslauf für die Folgefrage: 8K, sonst der erste Lauf
$followRef = if ($Sizes -contains 8000) { 8000 } else { $Sizes[0] }
foreach ($size in $Sizes) {
    if ($health.max_context -and $size -gt ($health.max_context - $MaxTokens - 512)) {
        Write-Host "  ~$size Tokens: übersprungen (Kontext $($health.max_context) zu klein)"
        continue
    }
    $nonce = [guid]::NewGuid().ToString('N').Substring(0, 12)
    $msgs = @(@{ role = 'user'; content = (New-FillerPrompt $size $nonce) })
    Write-Host "  ~$size Tokens ..." -NoNewline
    $r = Invoke-StrataStream -Messages $msgs -Model $model -Key $key -Url $BaseUrl -MaxTok $MaxTokens -Timeout $TimeoutSec
    Write-Host " TTFT $($r.ttft_s) s, $($r.tok_per_s) tok/s, Prompt $($r.prompt_tokens) Tokens"
    $result.runs += [pscustomobject]@{ target_tokens = $size; ttft_s = $r.ttft_s; total_s = $r.total_s; prompt_tokens = $r.prompt_tokens; output_tokens = $r.output_tokens; tok_per_s = $r.tok_per_s; finish_reason = $r.finish_reason; server_timings = $r.server_timings }
    if (-not $SkipFollowUp -and $size -eq $followRef) { $result.follow_up = Invoke-FollowUp $msgs $r.answer }
}

if (-not $SkipParallel) {
    # Zwei gleichzeitige ~2K-Anfragen. Strata bedient standardmäßig einen Request zur Zeit → die zweite wartet.
    Write-Host "  2 gleichzeitige Anfragen ..." -NoNewline
    $fnDef = ${function:Invoke-StrataStream}.ToString()
    $fillDef = ${function:New-FillerPrompt}.ToString()
    $startAt = (Get-Date).ToUniversalTime().AddSeconds(8).Ticks
    $jobs = 1..2 | ForEach-Object {
        Start-Job -ArgumentList $fnDef, $fillDef, $startAt, $model, $BaseUrl, $MaxTokens, $TimeoutSec, $_ -ScriptBlock {
            param($fnDef, $fillDef, $startAt, $model, $url, $maxTok, $timeout, $n)
            $ErrorActionPreference = 'Stop'
            Set-Item function:Invoke-StrataStream ([scriptblock]::Create($fnDef))
            Set-Item function:New-FillerPrompt ([scriptblock]::Create($fillDef))
            $key = [Environment]::GetEnvironmentVariable('STRATA_API_KEY', 'User')
            if ([string]::IsNullOrWhiteSpace($key)) { $key = $null }
            $msgs = @(@{ role = 'user'; content = (New-FillerPrompt 2000 ([guid]::NewGuid().ToString('N').Substring(0, 12))) })
            while ((Get-Date).ToUniversalTime().Ticks -lt $startAt) { Start-Sleep -Milliseconds 20 }
            $r = Invoke-StrataStream -Messages $msgs -Model $model -Key $key -Url $url -MaxTok $maxTok -Timeout $timeout
            [pscustomobject]@{ request = $n; ttft_s = $r.ttft_s; total_s = $r.total_s; prompt_tokens = $r.prompt_tokens; tok_per_s = $r.tok_per_s }
        }
    }
    $par = $jobs | Wait-Job | Receive-Job | Select-Object request, ttft_s, total_s, prompt_tokens, tok_per_s
    $jobs | Remove-Job -Force
    Write-Host (" " + (($par | ForEach-Object { "#$($_.request): TTFT $($_.ttft_s) s, gesamt $($_.total_s) s" }) -join ' | '))
    $result.parallel = @($par)
}

$result.memory_after = Get-Memory
$result.finished = (Get-Date).ToString('s')

# --- Ausgabe ---------------------------------------------------------------------------------
New-Item -ItemType Directory -Force $OutDir | Out-Null
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$jsonPath = Join-Path $OutDir "$stamp.json"
$mdPath = Join-Path $OutDir "$stamp.md"
[IO.File]::WriteAllText($jsonPath, ($result | ConvertTo-Json -Depth 8), (New-Object Text.UTF8Encoding($false)))

$md = New-Object System.Text.StringBuilder
[void]$md.AppendLine("# Strata-Messung $stamp")
[void]$md.AppendLine("")
[void]$md.AppendLine("Modell ``$model``, Kontext $($result.context), max_tokens $MaxTokens, Endpunkt ``/v1/chat/completions`` (Stream).")
[void]$md.AppendLine("")
[void]$md.AppendLine("| Prompt (Ziel) | Prompt-Tokens | TTFT s | Ausgabe tok/s | gesamt s |")
[void]$md.AppendLine("|---:|---:|---:|---:|---:|")
foreach ($r in $result.runs) { [void]$md.AppendLine("| ~$($r.target_tokens) | $($r.prompt_tokens) | $($r.ttft_s) | $($r.tok_per_s) | $($r.total_s) |") }
if ($result.follow_up) { [void]$md.AppendLine("| Folgefrage | $($result.follow_up.prompt_tokens) | $($result.follow_up.ttft_s) | $($result.follow_up.tok_per_s) | $($result.follow_up.total_s) |") }
if ($result.parallel) {
    [void]$md.AppendLine("")
    [void]$md.AppendLine("**Zwei gleichzeitige ~2K-Anfragen:** " + (($result.parallel | ForEach-Object { "#$($_.request) TTFT $($_.ttft_s) s / gesamt $($_.total_s) s" }) -join ' · '))
}
[void]$md.AppendLine("")
[void]$md.AppendLine("RAM frei vorher/nachher: $($result.memory_before.ram_free_gb) / $($result.memory_after.ram_free_gb) GB von $($result.memory_before.ram_total_gb) GB · VRAM (MiB benutzt, gesamt): $($result.memory_after.vram_mib)")
[IO.File]::WriteAllText($mdPath, $md.ToString(), (New-Object Text.UTF8Encoding($false)))

Write-Host "Ergebnisse: $mdPath"
