# Disconnect external networking manually, start Ollama, then run:
# .\scripts\Test-OfflineInference.ps1 -Model qwen3:4b -ExternalNetworkDisconnected
param([Parameter(Mandatory)][string]$Model, [int]$Port = 11434, [switch]$ExternalNetworkDisconnected)
$ErrorActionPreference = 'Stop'
if (!$ExternalNetworkDisconnected) { throw 'Disconnect external networking before running this test.' }
$routes = @(Get-NetRoute -ErrorAction Stop | Where-Object DestinationPrefix -In '0.0.0.0/0','::/0')
if ($routes) { throw 'A default IPv4 or IPv6 route still exists. Check active network adapters.' }
& "$PSScriptRoot/Test-OllamaRuntime.ps1" -Port $Port -Model $Model
'Offline smoke checks passed with operator-confirmed isolation and no default route.'
