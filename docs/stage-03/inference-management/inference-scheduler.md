# Scheduler and context

| Setting | Default and behavior |
| --- | --- |
| Active heavyweight operations | 1 across generation and explicit residency changes |
| Waiting requests | 10, maximum configurable value 20 |
| Queue policy | FIFO, reject overflow, no automatic retry |
| Queue deadline | 120 seconds |
| Execution deadline | 300 seconds by default, captured from the selected model profile |
| Streaming buffer | 16 chunks per active stream, producer waits for the reader |
| Reader backpressure deadline | 10 seconds for a full buffer |

Queue timeout and backpressure may be changed via the InferenceScheduler configuration section. The persisted queue capacity overrides its host fallback. Capacity reductions apply to future admissions and leave existing waiters in order. An idle slot is reserved for the first admitted request and is counted independently from waiting entries. Load/unload commands are accepted only when idle and use the same worker. Health and discovery are independent read-only calls.

Each accepted job has a request ID, a single consumer, running/terminal states, and an independent completion task. Cancellation or expiry removes waiting entries so their slots can be reused. The worker also checks for expiration before promotion. Disposing a reader cancels unfinished work. A full buffer times out rather than silently losing data. Terminal completion remains readable even without a stream consumer. Shutdown rejects new requests, cancels active and waiting work, and joins the worker. Cancellation is cooperative with the client and cannot guarantee immediate release of Ollama resources. Unrelated clients can still access the shared runtime.

Context assembly uses the smaller of configured context and runtime-reported context, if supplied by inventory. It reserves output, per-message overhead and a margin of at least 128 before placing the system prompt and current user message. It adds recent adjacent completed user/assistant pairs in order, up to ten pairs and a 48-message read. A message larger than the mandatory budget is rejected. Context trimming leaves the stored history intact, and the current user message is included once.

The estimate charges one token per UTF-8 byte, sixteen more per message, and a fixed/proportional margin. This is deliberately conservative for multilingual text and code. Exact model tokenization and template expansion remain runtime concerns; the estimate cannot guarantee the runtime will never truncate. Safe diagnostics record estimated prompt tokens, included turns, context size, runtime token counts and durations. The desktop caps rendered reply text separately.
