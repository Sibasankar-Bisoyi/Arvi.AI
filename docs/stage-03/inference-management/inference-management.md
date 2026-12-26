# Inference management

Chat persists the user message and retrieves a bounded recent history using the existing repositories. Arvi.Application resolves the model and prompt, builds the context, and submits an immutable snapshot to IInferenceScheduler. A single scheduler worker streams through ILLMClient to Ollama. WPF continues to batch preview updates and saves the assistant message only after successful completion. Changing settings has no effect on an accepted request. SQLite has no transaction open while the request is queued or streaming.

Open **Settings > AI Models** for model settings, prompt templates, and scheduler statistics. The editor displays installed models and saved profiles for models that are unavailable. Unavailable profiles are preserved. In Chat, select any installed local model for that session. The saved default supplies the initial selection. There is no automatic substitution when the selected model disappears.

The shipped fallback remains the measured Qwen2.5 1.5B instruct Q4_K_M tag, with 2,048 context tokens, 256 output tokens, temperature 0, seed 42, and 120 seconds of keep-alive. A saved per-model profile overrides that model's generation defaults. An explicit model prompt overrides the persisted global prompt; otherwise the global default starts as Default Assistant. The prompt editor can create, update, restore a built-in to its shipped text, delete eligible user prompts, or make a template the global default. Required built-ins, the current global default and model references protect templates from deletion. Settings drafts stay in the editor until saved or discarded, and navigation asks before leaving with changes.

- [Scheduler and context](inference-scheduler.md)
- [Database migration and protection](database-migration-report.md)
- [Offline verification](offline-verification-report.md)
- [Performance observations](performance-report.md)
- [Security review](security-review.md)
