# Usage: .\scripts\Measure-LLMInference.ps1 -Model qwen3:4b -Mode Auto -Context 2048 -OutputDirectory artifacts/qwen
param(
    [Parameter(Mandatory)][string]$Model,
    [ValidateSet('CPU','Auto')][string]$Mode = 'Auto',
    [ValidateRange(512,32768)][int[]]$Context = @(2048,4096),
    [ValidateRange(3,10)][int]$Runs = 3,
    [ValidateRange(1,65535)][int]$Port = 11434,
    [string]$OutputDirectory = 'artifacts/llm',
    [switch]$Smoke
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/OllamaLocal.ps1"
$prompts = [ordered]@{
    Conversation = 'Greet a new teammate and ask one friendly question.'
    Instruction = 'List exactly two benefits of walking. Use two bullets and no introduction.'
    Reasoning = 'A box holds 12 pens. Three are removed and five are added. How many remain? Explain briefly.'
    CSharp = 'Write a C# method that returns true for even integers, including negatives.'
    Summary = 'Summarize in one sentence: A library moved its Saturday opening from 10 to 9. Sunday hours stayed the same. The change starts next week.'
    Json = 'Return a JSON object with string name Ada and boolean active true.'
    MultiTurn = 'What color did I choose?'
}
function Get-HealthSample {
    $os = Get-CimInstance Win32_OperatingSystem -ErrorAction SilentlyContinue
    $gpu = $null
    if ($nvidia) {
        $fields = @(& $nvidia.Source -i 0 --query-gpu=memory.used,utilization.gpu,temperature.gpu --format=csv,noheader,nounits 2>$null) -split ',\s*'
        if ($LASTEXITCODE -eq 0 -and $fields.Count -eq 3 -and $fields[2] -match '^\d+$') {
            $gpu = @{ deviceVramMiB = [int]$fields[0]; deviceUtilizationPct = [int]$fields[1]; temperatureC = [int]$fields[2] }
        }
    }
    if (($os -and $os.FreePhysicalMemory -lt 768MB / 1KB) -or ($gpu -and $gpu.temperatureC -ge 85)) {
        throw 'Stopped due to low available RAM or high GPU temperature.'
    }
    $children = Get-CimInstance Win32_Process -Filter "ParentProcessId = $OllamaProcessId" -ErrorAction SilentlyContinue
    $cpuSampleTicks = [Diagnostics.Stopwatch]::GetTimestamp()
    $processes = @(Get-Process -Id (@($OllamaProcessId) + @($children | Select-Object -ExpandProperty ProcessId)) -ErrorAction SilentlyContinue)
    $cpuByPid = @{}
    foreach ($process in $processes) {
        if ($null -ne $process.CPU) { $cpuByPid[$process.Id] = $process.CPU }
    }
    @{
        freeRamKiB = $os.FreePhysicalMemory
        largestOllamaProcessPeakWorkingSetBytes = ($processes | Measure-Object PeakWorkingSet64 -Maximum).Maximum
        cpuByPid = $cpuByPid
        cpuSampleTicks = $cpuSampleTicks
        gpu = $gpu
    }
}
function Clear-BenchmarkModel {
    $null = Invoke-LocalOllama /api/generate @{ model = $Model; keep_alive = 0; stream = $false }
    if ((Invoke-LocalOllama /api/ps).models | Where-Object name -EQ $Model) { throw 'Model remained loaded after unload.' }
}
$nvidia = Get-Command nvidia-smi -ErrorAction SilentlyContinue
$rows = [Collections.Generic.List[object]]::new()
$failure = $null
$scenario = 'startup'
$ownsLoad = $false
try {
    Connect-LocalOllama $Port
    $entry = Get-CachedOllamaModel $Model
    $version = (Invoke-LocalOllama /api/version).version
    if ((Invoke-LocalOllama /api/ps).models) { throw 'Wait until the runtime has no loaded models before benchmarking.' }
    $ownsLoad = $true
    if ($Smoke) { $keys = @('Conversation') } else { $keys = $prompts.Keys }
    foreach ($ctx in $Context) {
        foreach ($key in $keys) {
            $messages = @(@{role='user';content=$prompts[$key]})
            if ($key -eq 'MultiTurn') {
                $messages = @(@{role='user';content='I chose blue.'}, @{role='assistant';content='I will remember blue.'}) + $messages
            }
            $options = @{num_ctx=$ctx; num_predict=64; temperature=0; seed=42}
            if ($Mode -eq 'CPU') { $options.num_gpu = 0 }
            $body = @{model=$Model;messages=$messages;stream=$true;think=$false;keep_alive='2m';options=$options}
            if ($key -eq 'Json') { $body.format = 'json' }
            for ($run = 1; $run -le $Runs; $run++) {
                Clear-BenchmarkModel
                foreach ($state in @('Cold','Warm')) {
                    $scenario = "context=$ctx prompt=$key state=$state repeat=$run"
                    $before = Get-HealthSample
                    $result = Invoke-LocalOllama /api/chat $body -Stream
                    $after = Get-HealthSample
                    $loaded = (Invoke-LocalOllama /api/ps).models | Where-Object name -EQ $Model
                    $final = $result.Final
                    $rows.Add([pscustomobject]@{
                        Context=$ctx; Case=$key; State=$state; Run=$run
                        FirstContentMs=$result.FirstContentMs; WallMs=$result.WallMs
                        LoadMs=$final.load_duration / 1e6; RuntimeMs=$final.total_duration / 1e6
                        PromptMs=$final.prompt_eval_duration / 1e6; PromptTokens=$final.prompt_eval_count
                        PromptTokensPerSecond=$(if ($final.prompt_eval_duration -gt 0) { 1e9 * $final.prompt_eval_count / $final.prompt_eval_duration })
                        GeneratedTokens=$final.eval_count
                        TokensPerSecond=$(if ($final.eval_duration -gt 0) { 1e9 * $final.eval_count / $final.eval_duration })
                        LoadedVramBytes=$loaded.size_vram; LoadedBytes=$loaded.size
                        Backend=$(if ($loaded.size_vram -gt 0) { 'GPU offload' } elseif ($null -ne $loaded.size_vram) { 'CPU' })
                        RuntimeCpuPct=$(if ($after.cpuByPid.Count) {
                            $seconds = 0.0
                            foreach ($processId in $after.cpuByPid.Keys) {
                                $seconds += [Math]::Max(0, $after.cpuByPid[$processId] - $before.cpuByPid[$processId])
                            }
                            $sampleSeconds = ($after.cpuSampleTicks - $before.cpuSampleTicks) / [Diagnostics.Stopwatch]::Frequency
                            100 * $seconds / $sampleSeconds / [Environment]::ProcessorCount
                        }
                        )
                        ProcessPeakWorkingSetBytes=$after.largestOllamaProcessPeakWorkingSetBytes
                        GpuBefore=$before.gpu; GpuAfter=$after.gpu; Response=$result.Text; DoneReason=$final.done_reason
                    })
                    if (!$loaded -or ($Mode -eq 'CPU' -and $null -eq $loaded.size_vram) -or ($Mode -eq 'CPU' -and $loaded.size_vram -gt 0)) { throw 'Backend or model residency verification failed.' }
                }
            }
        }
    }
} catch { $failure = "During ${scenario}: $($_.Exception.Message)" }
finally {
    if ($ownsLoad) {
        try { Clear-BenchmarkModel } catch { $failure = "$failure Cleanup: $($_.Exception.Message)" }
    }
    if ($OllamaClient) { $OllamaClient.Dispose() }
}
function Get-Median($Values) {
    $sorted = @($Values | Sort-Object)
    $middle = [int][Math]::Floor($sorted.Count / 2)
    if ($sorted.Count % 2) { return $sorted[$middle] }
    ($sorted[$middle - 1] + $sorted[$middle]) / 2
}
$null = New-Item -ItemType Directory -Path $OutputDirectory -Force
$summary = @($rows | Group-Object Context,Case,State | ForEach-Object {
    $group = $_.Group
    $speed = $group.TokensPerSecond | Where-Object { $null -ne $_ }
    [pscustomobject]@{
        Scenario=$_.Name; Runs=$group.Count
        MedianFirstContentMs=Get-Median $group.FirstContentMs
        MinFirstContentMs=($group.FirstContentMs | Measure-Object -Minimum).Minimum
        MaxFirstContentMs=($group.FirstContentMs | Measure-Object -Maximum).Maximum
        MedianLoadMs=Get-Median $group.LoadMs
        MedianWallMs=Get-Median $group.WallMs
        MedianTokensPerSecond=$(if ($speed) { Get-Median $speed })
        MinTokensPerSecond=($speed | Measure-Object -Minimum).Minimum
        MaxTokensPerSecond=($speed | Measure-Object -Maximum).Maximum
    }
})
@{Model=$entry; Version=$version; Mode=$Mode; Failure=$failure; Settings=@{Temperature=0;Seed=42;OutputLimit=64;ThinkingRequested=$false}; Runs=$rows.ToArray(); Summary=$summary} |
    ConvertTo-Json -Depth 12 | Set-Content (Join-Path $OutputDirectory benchmark-results.json) -Encoding UTF8
@(
    "# $Model / $Mode"
    "Failure: $failure"
    'TTFT measures first visible content. Cold runs unload the model, but OS disk caching can persist.'
    'GPU samples are device-wide snapshots. Peak VRAM was not measured. RAM peak is a process lifetime high-water mark.'
    ($summary | Format-Table -AutoSize | Out-String -Width 220)
) | Set-Content (Join-Path $OutputDirectory benchmark-report.md) -Encoding UTF8
if ($failure) { throw $failure }
$summary
