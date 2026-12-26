# Usage: .\scripts\Test-OllamaRuntime.ps1 [-Port 11434] [-Model qwen3:4b]
param([ValidateRange(1,65535)][int]$Port = 11434, [string]$Model)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/OllamaLocal.ps1"
try {
    Connect-LocalOllama $Port
    $version = Invoke-LocalOllama /api/version
    $inventory = Invoke-LocalOllama /api/tags
    $running = Invoke-LocalOllama /api/ps
    $report = [ordered]@{ Version=$version.version; Models=@($inventory.models); Loaded=@($running.models) }
    if ($Model) {
        $report.TestedModel = Get-CachedOllamaModel $Model
        $metadata = Invoke-LocalOllama /api/show @{ model = $Model }
        $report.Metadata = $metadata.details
        $options = @{ num_ctx = 2048; num_predict = 40; temperature = 0 }
        $basic = Invoke-LocalOllama /api/generate @{ model = $Model; prompt = 'Say hello in one short sentence.'; stream = $false; think = $false; options = $options }
        if (!$basic.done -or !$basic.response) { throw 'Basic generation failed.' }
        $report.Generate = $basic.response
        $report.Streams = @(1..3 | ForEach-Object {
            Invoke-LocalOllama /api/chat @{
                model = $Model; stream = $true; think = $false; options = $options
                messages = @(@{ role = 'user'; content = 'Name a fruit in one sentence.' })
            } -Stream | Select-Object FirstContentMs,WallMs,Text
        })
    }
    [pscustomobject]$report
} finally { if ($OllamaClient) { $OllamaClient.Dispose() } }
