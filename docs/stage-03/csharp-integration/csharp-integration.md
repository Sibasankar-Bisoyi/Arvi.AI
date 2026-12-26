# Stage 3 Step 2 | C# integration

The desktop sends chat requests to Ollama through the application-level IChatResponseService and ILLMClient contracts. The existing projects remain in their physical locations and the solution groups them under /src/. Arvi.AI owns HTTP, Ollama wire DTOs, model discovery and health. Arvi.Application owns conversation-to-request mapping. WPF owns the local model selector, connection display, and Stop command.

The starting model is qwen2.5:1.5b-instruct-q4_K_M with 2,048 context tokens, temperature 0 and seed 42, as measured in [Step 1](../../Stage3-RuntimeSetup/runtime-selection.md). The desktop uses a 256-token output cap because the 64-token benchmark cap truncated some coding and reasoning responses. There is no persistent per-conversation model setting. Chat keeps the user's selection for the current session and lets the user choose another installed model if the default is missing.

Chat verifies local availability before writing the user message. It reads recent messages from the existing SQLite persistence service and sends at most 20 completed messages and 8,000 UTF-16 code units. The prompt limit is 4,000 code units. WPF batches updates to a temporary preview, attached to the originating conversation. It persists an assistant message once a completion record arrives and the conversation still owns the request. The temporary preview is discarded if the request fails or is stopped. The user message remains when it was already stored. Database failures and inference failures have separate messages. No SQLite transaction is held during inference.

One local send can run at a time across conversations. Switching conversations leaves generation attached to its origin. Stop can cancel that generation while another conversation is open. Load and Unload are disabled during inference. The health loop starts asynchronously, refreshes every 30 seconds by default, and stops on shutdown. Chat and Diagnostics can refresh manually and share the same probe guard.

See the [API and configuration notes](ollama-api-integration.md), [security review](security-review.md), and [testing report](testing-report.md).
