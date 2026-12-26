# Benchmark report

Run from the repository root against an idle local Ollama instance. The utility unloads only its selected model and checks for existing residency before beginning. Use a dedicated process for repeatable results. Run each mode serially to avoid interference.

```powershell
.\scripts\Measure-LLMInference.ps1 -Model qwen2.5:1.5b-instruct-q4_K_M -Mode CPU -Context 2048,4096 -OutputDirectory artifacts/cpu
.\scripts\Measure-LLMInference.ps1 -Model qwen2.5:1.5b-instruct-q4_K_M -Mode Auto -Context 2048,4096 -OutputDirectory artifacts/auto
```

A cold request follows an explicit model unload. It can still benefit from the OS page cache. A warm request follows immediately with the same model and prompt. This measures the benefit of model residency and can also include prompt cache effects. Time to first token is measured at the first visible streamed content. Ollama provides prompt, generation and loading counters. VRAM residency comes from /api/ps.

GPU utilization and memory snapshots are device-wide and sampled before and after requests. They can miss all activity during short requests. Peak VRAM is not measured. Process working set is a lifetime high-water mark for the largest observed Ollama process, rather than aggregate peak host RAM. Compare alongside runtime residency, and treat CPU utilization as an approximation based on process CPU deltas. The utility stops after a detected health threshold or failed request and preserves completed rows. The health checks use 768 MiB free physical memory and 85 C on the observed NVIDIA adapter, and do not continuously sample during inference.

## Pilot and failures

The first Qwen3 automatic run on the existing server timed out before yielding a complete sample. Retained as a failure in benchmark-results.json. A fresh cloud-disabled server successfully generated with this cached model.

The downloaded Qwen2.5 1.5B model completed three cold and three warm conversation requests in each mode at 2,048 context tokens. CPU-only residency was 0 VRAM bytes. Automatic mode reported up to 1,054 MiB of model VRAM residency.

| Pilot mode | Cold median first content | Warm median first content | Cold median generation | Warm median generation |
| --- | ---: | ---: | ---: | ---: |
| CPU | 1,919 ms | 57 ms | 28.8 tok/s | 31.8 tok/s |
| Automatic | 5,075 ms | 38 ms | 42.0 tok/s | 80.6 tok/s |

The pilots overlapped other local diagnostics. The slowest automatic cold request took 46.9 seconds to produce content, so these pilot rates are useful for determining feasibility only. Pilot CPU usage and process working set covered the Ollama frontend process and could omit its separate inference runner. Later collector revisions include the server's direct child processes when Windows CIM permits that measurement.

Qwen3 completed 42 requests at 2,048 tokens on the fresh cloud-disabled process. Conversation medians were 7.13 s cold and 88 ms warm to first visible content, with 23.5 and 22.6 generated tokens/s respectively. Ollama reported about 2.17 GiB in VRAM out of 3.01 GiB of model residency. Thirty-six responses reached the 64-token cap after producing visible deliberation. Only the six JSON-format requests ended normally. This makes the Qwen3 throughput figure unsuitable as a direct measure of useful answer latency.

## Isolated Qwen2.5 run

The seven-prompt suite uses three cold and three warm repetitions per mode at 2,048 tokens for 42 measured requests per backend. Cross-prompt medians summarize those observations. The per-prompt medians and ranges are in benchmark-results.json.

The GPU run reported 1,054 MiB VRAM residency for the model throughout. The largest observed child-process lifetime working-set peak was about 662 MiB. The sampled GPU values describe the device at the sample boundary and can miss the peak. Some warm CPU utilization readings were zero at the process timing resolution.

| Backend | State | Median load | Median first content | Median request | Median generation | Generation range |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| RTX 2050 GPU | Cold | 3,202 ms | 3,338 ms | 3,652 ms | 75.4 tok/s | 50.3 to 78.7 |
| RTX 2050 GPU | Warm | 7 ms | 28 ms | 303 ms | 82.7 tok/s | 78.8 to 99.7 |
| CPU only | Cold | 1,317 ms | 1,554 ms | 2,260 ms | 34.1 tok/s | 31.3 to 41.7 |
| CPU only | Warm | 4 ms | 46 ms | 753 ms | 34.3 tok/s | 32.0 to 40.7 |

All 84 measured requests completed. CPU-only model residency was about 1.04 GiB with zero VRAM. The largest observed CPU runner lifetime working-set peak was about 1.06 GiB. The CPU-only run had a faster cold start, while GPU offload was faster for sustained interaction. The CPU utilization estimate uses process CPU accounting and request wall time. Short requests can produce outliers above 100% in the stored trace because samples straddle the measured HTTP request. Treat CPU utilization and driver snapshots as diagnostics. Additional context lengths and standalone llama.cpp performance were not measured.
The current utility normalizes CPU accounting over the process-sample interval to reduce this bias. Published traces retain the original observations.
