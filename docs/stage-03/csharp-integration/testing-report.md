# Testing report

| Step | Evidence |
| --- | --- |
| 3.2.1 | Runtime-independent client, messages, model and health contracts, metrics, and typed errors |
| 3.2.2 | Named loopback HTTP client with typed Ollama payloads and bounded responses |
| 3.2.3 | Nonblocking health monitor and manual refresh covered by deterministic tests. WPF showed a real outage, disabled Send, and recovered automatically once the test server started. |
| 3.2.4 | Live discovery confirmed Qwen2.5 1.5B, Gemma 3 4B and Qwen3 4B |
| 3.2.5 | Live load/unload passed on the temporary server, with residency verified through /api/ps |
| 3.2.6 | Live non-streaming request passed |
| 3.2.7 | Live stream passed, WPF displayed incremental text, and isolated SQLite history survived restart |
| 3.2.8 | Live stream cancellation and next-request recovery passed. Timeouts and partial disposal covered by deterministic tests |
| 3.2.9 | Fake transport tests covered malformed JSON, empty inventory, missing model, connection failure, redirects and unsafe addresses |

Baseline Debug run passed all 90 existing tests. The final Debug and Release builds passed with zero warnings or errors. Both configurations passed 110 deterministic tests, including 18 local client/health cases and 92 existing and new desktop/persistence cases. The Release live test passed separately against a temporary Ollama 0.40.26 process on 127.0.0.1:11435 with cloud features disabled. It measured 1,016 ms to first visible content and 110.6 tokens/s on a warm recovery prompt submitted immediately after cancellation. Step 1 reported 28 ms to first content and 82.7 tokens/s for the warm GPU median. The single recovery request used a different prompt and followed cancellation, so the figures cannot establish an integration overhead. WPF processed 36 timer callbacks spaced at 100 ms during a live send. The visible window stopped cleanly, and a fresh process reloaded the two saved messages from the same isolated profile.

The host remained online and the existing tray runtime configuration was preserved. Manual theme, tray, and virtualization walkthroughs were not repeated. Existing automated tests passed those covered code paths. There were no application version or database schema changes.

## Reproduce

From the repository root:

```powershell
dotnet test Arvi.AI.slnx -c Debug --filter 'TestCategory!=LiveOllama'
dotnet test Arvi.AI.slnx -c Release --filter 'TestCategory!=LiveOllama'
$env:ARVI_OLLAMA_LIVE = '1'
$env:ARVI_OLLAMA_URL = 'http://127.0.0.1:11435'
dotnet test tests/Arvi.AI.Tests -c Release --filter TestCategory=LiveOllama
```

For live tests, start a separate cloud-disabled instance with the cached model initially unloaded. The test uses the existing cache and temporarily loads and unloads only the specified model. See the [Step 1 runbook](../../Stage3-RuntimeSetup/runtime-evaluation.md).

For disconnected acceptance, use an interactive Windows session where network disconnection will leave the operator in control. Disconnect Wi-Fi, Ethernet and VPN, check that the host has no external route, and start the dedicated cloud-disabled server. Set Ollama__BaseAddress to http://127.0.0.1:11435 and launch the desktop. In Chat, verify availability, select the default model, send a prompt, observe progress, stop a second response, and send another. Close and reopen Arvi against the same isolated profile and verify the two completed exchanges. Use the dedicated server controls to stop and restart Ollama; verify the status and Send recover. Close both programs and restore connectivity after recording the result. Also exercise light and dark themes, scroll a long conversation, and confirm tray show/hide and exit.

Decision: CONDITIONAL PASS. Finish disconnected acceptance and confirm cloud disablement for the production runtime before Stage 3 Step 3.
