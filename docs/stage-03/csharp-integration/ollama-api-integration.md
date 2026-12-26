# Ollama endpoints and configuration

The named HttpClient uses Microsoft.Extensions.Http and System.Text.Json. It uses Ollama's [chat API](https://docs.ollama.com/api/chat), [installed model API](https://docs.ollama.com/api/tags), and [running model API](https://docs.ollama.com/api/ps) along with version, show, and generate.

| Operation | Endpoint | Default timeout |
| --- | --- | ---: |
| Health | GET /api/version | 3 s |
| Installed, loaded, metadata | GET /api/tags, GET /api/ps, POST /api/show | 10 s per request |
| Load | POST /api/generate with an empty prompt and keep_alive | 120 s |
| Unload | POST /api/generate with keep_alive 0 | 30 s |
| Chat | POST /api/chat with stream true or false | 300 s |
| Streaming first visible content | Chat request and response body | 120 s |
| Streaming inactivity | Each bounded record read | 60 s |

Use the existing Generic Host configuration. For example, set Ollama__BaseAddress to http://127.0.0.1:11435 before launching the desktop against the temporary diagnostic server. The default is http://127.0.0.1:11434. The matching Ollama configuration keys are BaseAddress, DefaultModel, PollSeconds, HealthSeconds, DiscoverySeconds, LoadSeconds, UnloadSeconds, FirstContentSeconds, InactivitySeconds, InferenceSeconds, KeepAliveSeconds, Temperature, ContextLength, MaxOutputTokens, MaxRequestBytes, MaxResponseBytes and MaxRecordChars. Defaults are defined in OllamaOptions. Default keep-alive is 120 seconds. Invalid configuration is rejected at composition.

The reader bounds each NDJSON record and the total body. Empty records are skipped. Malformed, interrupted, and error streams fail without persisting an assistant message. Metrics are mapped from nanoseconds to TimeSpan and include token counts when supplied. A length-limited final record is a completed request; its finish reason is recorded in diagnostics logging. Ollama's separate thinking field is exposed on the runtime-independent stream chunk and ignored by the desktop. A runtime that places deliberation in content cannot be distinguished from normal answer text by the client. Thinking is requested off by default.

Stop and app shutdown cancel in-flight HTTP work; deadlines result in a distinct structured timeout. The application does not retry responses. Runtime memory release may lag cancellation, and model residency depends on server keep-alive and other clients.
