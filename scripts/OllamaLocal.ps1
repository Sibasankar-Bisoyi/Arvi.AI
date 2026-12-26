function Connect-LocalOllama([int]$Port) {
    $listeners = @(netstat -ano -p tcp | ForEach-Object {
        if ($_ -match "^\s*TCP\s+(\S+:${Port})\s+\S+\s+LISTENING\s+(\d+)\s*$") {
            [pscustomobject]@{ Address = $Matches[1]; ProcessId = [int]$Matches[2] }
        }
    })
    if (!$listeners -or @($listeners | Where-Object Address -NotIn "127.0.0.1:$Port","[::1]:$Port").Count) {
        throw "Expected only loopback listeners on port $Port."
    }
    foreach ($listener in $listeners) {
        if ((Get-Process -Id $listener.ProcessId).ProcessName -ne 'ollama') { throw 'Listener is not Ollama.' }
    }
    $script:OllamaProcessId = ($listeners | Where-Object Address -EQ "127.0.0.1:$Port").ProcessId
    if (!$OllamaProcessId) { throw "No IPv4 loopback listener on port $Port." }
    Add-Type -AssemblyName System.Net.Http
    $handler = [Net.Http.HttpClientHandler]::new()
    $handler.UseProxy = $false
    $handler.AllowAutoRedirect = $false
    $script:OllamaClient = [Net.Http.HttpClient]::new($handler)
    $script:OllamaClient.BaseAddress = [uri]"http://127.0.0.1:$Port"
}

function Invoke-LocalOllama([string]$Path, [hashtable]$Body, [switch]$Stream) {
    $method = [Net.Http.HttpMethod]::Get
    if ($Body) { $method = [Net.Http.HttpMethod]::Post }
    $request = [Net.Http.HttpRequestMessage]::new($method, $Path)
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $timeout = [Threading.CancellationTokenSource]::new(120000)
    try {
        if ($Body) {
            $request.Content = [Net.Http.StringContent]::new(($Body | ConvertTo-Json -Depth 10 -Compress), [Text.Encoding]::UTF8, 'application/json')
        }
        $mode = [Net.Http.HttpCompletionOption]::ResponseContentRead
        if ($Stream) { $mode = [Net.Http.HttpCompletionOption]::ResponseHeadersRead }
        $response = $OllamaClient.SendAsync($request, $mode, $timeout.Token).GetAwaiter().GetResult()
        try {
            $null = $response.EnsureSuccessStatusCode()
            if (!$Stream) { return ($response.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json) }
            $reader = [IO.StreamReader]::new($response.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
            $answer = [Text.StringBuilder]::new()
            $first = $null
            try {
                while ($true) {
                    $pending = $reader.ReadLineAsync()
                    if (!$pending.Wait([Math]::Max(1, 120000 - $clock.ElapsedMilliseconds))) { throw 'Stream timed out.' }
                    $line = $pending.GetAwaiter().GetResult()
                    if ($null -eq $line) { break }
                    $chunk = ConvertFrom-Json -InputObject $line
                    if ($chunk.error) { throw $chunk.error }
                    if ($chunk.message.content) {
                        if ($null -eq $first) { $first = $clock.Elapsed.TotalMilliseconds }
                        $null = $answer.Append($chunk.message.content)
                    }
                    if ($chunk.done) {
                        if (!$answer.Length) { throw 'Stream returned no visible response.' }
                        return [pscustomobject]@{ Final = $chunk; FirstContentMs = $first; WallMs = $clock.Elapsed.TotalMilliseconds; Text = $answer.ToString() }
                    }
                }
                throw 'Stream ended before its completion event.'
            } finally { $reader.Dispose() }
        } finally { $response.Dispose() }
    } finally { $timeout.Dispose(); $request.Dispose() }
}

function Get-CachedOllamaModel([string]$Model) {
    $entry = (Invoke-LocalOllama /api/tags).models | Where-Object name -EQ $Model
    if (!$entry -or $entry.details.format -ne 'gguf' -or $Model -match 'cloud') {
        throw "Exact local GGUF model tag is unavailable: $Model"
    }
    $entry
}
