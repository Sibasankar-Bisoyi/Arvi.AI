# Runtime selection

Status: conditional pass. Use Ollama 0.40.26 with Qwen2.5 1.5B Instruct Q4_K_M as the provisional configuration. Acceptance requires a disconnected smoke test. Start evaluation with one loaded model, 2,048 context tokens, a 64-token generation limit for the benchmark, temperature 0, seed 42 and thinking disabled where applicable. Compare explicit num_gpu=0 with automatic acceleration, verified against /api/ps.

Apply security, offline operation and applicable license terms as gates. For eligible models use quality (30%), performance (25%), memory efficiency (20%), stability (15%) and compatibility/licensing (10%). Score against the seven benchmark prompts, then review median latency and throughput, memory headroom, and failed runs. Unknown measurements receive no comparative score. Keep llama.cpp as an alternate runtime for a later evaluation.

## Disconnected verification

Schedule an interactive Windows session where temporarily disconnecting Wi-Fi, Ethernet and VPN will leave the operator in control. Confirm there are no other network paths or proxies available to the runtime. Shut down the diagnostic server before disconnecting. Start a new cloud-disabled process as described in runtime-evaluation.md, checking its log and loopback binding, with the previously verified model store. Run:

```powershell
.\scripts\Test-OfflineInference.ps1 -Port 11435 -Model qwen2.5:1.5b-instruct-q4_K_M -ExternalNetworkDisconnected
```

The script requires an explicit operator assertion and checks that IPv4 and IPv6 default routes are absent. It checks the model inventory, metadata, basic generation and three completed streamed chat requests. Verify shutdown and restart while still disconnected, then close the diagnostic server and restore connectivity. Keep the output and note how isolation was established. The development session kept its network connection.

## Repository verification

The solution has seven projects including the MSTest project. Arvi.Desktop composes WPF, application contracts, Windows services, the simulated responder and EF Core SQLite persistence. The tracked changes are documentation, PowerShell utilities and Git ignore patterns. No version, dependency, schema or application integration changes were needed. Use an isolated Windows profile for a manual desktop UI smoke test because startup uses LocalApplicationData for real application data.

The sandboxed baseline Debug build succeeded, but VSTest timed out connecting to its testhost. Debug and Release builds completed without warnings or errors.

With testhost loopback and named-pipe access, Debug and Release each passed all 90 automated tests. This covers existing chat, settings, lifecycle and SQLite persistence/management behavior. The initial testhost failure also occurred in Release inside the sandbox.
The Release WPF window opened successfully in an isolated temporary profile through the existing App constructor and normal application startup. The regression suite covered Stage 1 and Stage 2 code paths. The interactive workflows were not manually replayed.

| Step | Evidence |
| --- | --- |
| 3.1.1 | Windows, CPU, RAM, both adapters, NVIDIA VRAM and disk measured |
| 3.1.2 | Existing executable/API inspected and temporary cloud-disabled lifecycle verified |
| 3.1.3 | Documentation-based llama.cpp comparison completed |
| 3.1.4 | Cached and registry candidates reviewed for fit and license |
| 3.1.5 | Approved pull completed and the model passed metadata and smoke checks |
| 3.1.6 | See benchmark report for CPU/GPU coverage and failures |
| 3.1.7 | Provisional selection only until disconnected verification |

| Configuration | Value |
| --- | --- |
| Runtime | Ollama 0.40.26, local loopback, cloud features disabled |
| Exact tag | qwen2.5:1.5b-instruct-q4_K_M |
| Manifest digest | 65ec06548149b04c096a120e4a6da9d4017ea809c91734ea5631e89f96ddc57b |
| Family and size | Qwen2.5 text instruction model, 1.54B upstream parameters, 986,061,892 downloaded bytes |
| Quantization and license | Q4_K_M, Apache 2.0 |
| Recommended initial context | 2,048 tokens, one active model |
| Compute | Automatic NVIDIA offload for warm throughput, explicit num_gpu=0 fallback |
| Verified | Local loading, one basic generation, repeated streamed chat, and measured CPU/GPU pilot inference |
| Pending | Network-disconnected startup and inference and final security check for the production process |

Qwen2.5 led the two measured models on the fixed-budget quality checks (30%) and GPU generation throughput (25%). It had lower runtime model residency and VRAM use (20%). Both completed the isolated GPU runs, and Qwen3 also had a failed run on the pre-existing server (15%). Both packages expose local GGUF inference and Apache 2.0 model terms (10%). The measurements justify an initial choice within this evaluation scope. The eligibility gate for fully disconnected operation remains pending. The remaining candidates were reviewed from metadata and were not included in the measured comparison.

The measured choice is strongest for warm interactive use on this host. Qwen2.5 achieved median warm throughput of 82.7 tok/s on the GPU and 34.3 tok/s on CPU with 1.03 GiB GPU model residency or 1.04 GiB CPU model residency. Use CPU mode when VRAM is constrained or short cold starts take precedence. Treat the 64-token limit as a benchmark setting. Coding and reasoning requests need a separate quality check at a longer limit.

Decision: CONDITIONAL PASS. Complete the disconnected verification and check the intended long-running server's cloud-disable setting before proceeding to Stage 3, Step 2.
