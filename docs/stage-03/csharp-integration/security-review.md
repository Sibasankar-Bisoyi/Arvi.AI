# Security review

The factory disables proxying, redirects, cookies and automatic HTTP client logging. The configured base address must be a literal IPv4 or IPv6 loopback endpoint using HTTP, with no credentials, path, query or fragment. API paths are internal constants. The client checks exact local GGUF inventory before inference or lifecycle operations, excludes recognizable cloud models and remote metadata, and does not call pull, delete, cloud, or tool APIs. Run the server with OLLAMA_NO_CLOUD=1 as documented in [Step 1](../../Stage3-RuntimeSetup/runtime-evaluation.md). The application does not modify the server configuration. The server operator must verify listeners and cloud settings independently.

Loopback has no client authentication. Other local processes may access the server or alter model residency. Explicit unload affects the selected model across users of that server. Use a separate diagnostic instance for testing. The application never unloads arbitrary models or manages the Ollama process. The restored chat database holds normal conversation text under the existing Stage 2 storage policy.

Runtime details and raw exception bodies are excluded from chat errors. Logs contain local lifecycle status, error categories, and timings, not prompt text, replies or reasoning. WPF uses text bindings for generated output. Inference cannot execute commands or tools.
