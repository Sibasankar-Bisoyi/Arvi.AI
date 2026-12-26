# Runtime evaluation

Ollama 0.40.26 was detected and the executable and API reported the same version. Windows reported an Ollama listener at 127.0.0.1:11434. The existing runtime was already active and its model store was on C: outside the source tree. The existing startup log reported cloud features enabled. The utilities restrict calls to the loopback service with redirects and proxies disabled, and require an exact cached GGUF model for generation. Local loopback does not authenticate other local clients.

If Ollama is absent, download the official Windows installer after approval. The installation is normally per user. See [Ollama for Windows](https://docs.ollama.com/windows). To preserve an existing app process and configuration, launch a separate diagnostic process from a fresh PowerShell console using the following process-only settings. Use the real model store if the existing installation has a custom location.

```powershell
$env:OLLAMA_HOST = '127.0.0.1:11435'
$env:OLLAMA_NO_CLOUD = '1'
ollama serve
```

Check the startup log for cloud disabled true. In a second shell run Test-OllamaRuntime.ps1 -Port 11435 with the exact cached model tag. Stop the server with Ctrl+C, verify the socket closes, and repeat startup and the API check. See the [Ollama local FAQ](https://docs.ollama.com/faq) for configuration and model storage.

| Criterion | Ollama | llama.cpp |
| --- | --- | --- |
| Windows and acceleration | Native desktop package and automatic backend selection | Windows binaries or source build with CPU, CUDA and other backend options |
| Format and models | Registry pull, manifests, model tags, and GGUF import | Direct GGUF files and explicit compatibility, provenance and version management |
| HTTP and streaming | Native JSON and NDJSON APIs | llama-server supports streaming and OpenAI-compatible chat APIs |
| Resource controls | Automatic offload, context and keep-alive options | Explicit layer offload, threads, context, cache and server options |
| Deployment and development | Simpler model lifecycle and setup for this phase | Additional binary/backend choices and packaging work, more control for future portability and tuning |
| Runtime license | MIT | MIT |

Keep llama.cpp as a future fallback for direct GGUF control and backend tuning. This comparison is documentation based. A fair run requires identical GGUF weights, template, context, offload, sampling, output limit and prompt. Compare with a prebuilt llama-server when available. There is no standalone comparison run here. See [llama.cpp](https://github.com/ggml-org/llama.cpp) and [Ollama's runtime license](https://github.com/ollama/ollama/blob/main/LICENSE).

Observed on the separate process: both starts returned Ollama 0.40.26 and logged cloud disabled true. The listener disappeared on shutdown. The restarted process returned HTTP 200 for all six API endpoints, including a basic Qwen3 generation and three successive streamed chat requests. Ollama selected the NVIDIA CUDA backend (compute capability 8.6), and its logs reported that it skipped the integrated Vulkan GPU by default. This check ran with the host online.

The downloaded Qwen2.5 tag also passed the cloud-disabled smoke test in a temporary Ollama process bound to 127.0.0.1:11436, including three successive streamed requests. The external network remained connected.
The installed Ollama package spawned its bundled llama-server runner for these tests. This is an Ollama-managed engine and does not provide an independent llama.cpp result.

For normal use, keep 127.0.0.1:11434. When ready to switch, exit the existing Ollama instance from its tray menu, check that port 11434 is free, then start a fresh process with OLLAMA_HOST=127.0.0.1:11434 and OLLAMA_NO_CLOUD=1 as above. Recheck the startup log and the listener after any restart. The existing tray instance remains configured as it was before this evaluation. Prefer the process-level settings until a persistent configuration change has been approved.
