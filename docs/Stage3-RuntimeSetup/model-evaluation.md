# Model evaluation

The local tags below came from the Ollama API. Registry sizes are rounded, and context metadata describes model limits rather than a measured working context on this host.

| Model tag | Parameters and weights | License and context | Evaluation role |
| --- | --- | --- | --- |
| [qwen3:4b](https://ollama.com/library/qwen3:4b) | 4.02B Q4_K_M, 2.50 GB | Apache 2.0, local API reports 262,144, while the upstream architecture config lists 40,960 position embeddings | Primary text candidate for chat, coding, reasoning and structured output |
| [gemma3:4b](https://ollama.com/library/gemma3:4b) | 3.88B Q4_K_M, 3.35 GB including vision components | Gemma terms, local API reports 131,072 maximum | Cached alternative for conversation and summarization, with less VRAM headroom |
| [qwen2.5:1.5b-instruct-q4_K_M](https://ollama.com/library/qwen2.5:1.5b-instruct-q4_K_M) | 1.54B Q4_K_M, 986 MB | Apache 2.0, see [publisher model card](https://huggingface.co/Qwen/Qwen2.5-1.5B-Instruct) for the 32K context | Smaller CPU and low-memory candidate. Test reasoning and coding quality before adopting |
| [llama3.2:3b-instruct-q4_K_M](https://ollama.com/library/llama3.2:3b-instruct-q4_K_M) | 3.21B Q4_K_M, 2.0 GB | Llama 3.2 Community License and AUP, advertised 128K | Smaller footprint alternative if terms suit intended use |
| [qwen2.5:3b-instruct-q4_K_M](https://ollama.com/library/qwen2.5:3b-instruct-q4_K_M) | 3.09B Q4_K_M, 1.9 GB | Qwen Research License | Excluded from the first round because the other Qwen tags offer simpler licensing |

[Phi-3 Mini 4K Q4_K_M](https://ollama.com/library/phi3:3.8b-mini-4k-instruct-q4_K_M) is another text-only candidate for coding and reasoning, with a shorter 4K context and an [MIT-licensed upstream model](https://huggingface.co/microsoft/Phi-3-mini-4k-instruct). Its larger weights make it less attractive than the 1.5B model for the low-memory CPU trial.

For Qwen3 4B, a BF16 KV cache estimate with 36 layers, eight KV heads and head width 128 is 288 MiB at 2,048 tokens or 576 MiB at 4,096 tokens for a single sequence, before allocator rounding, using the [publisher configuration](https://huggingface.co/Qwen/Qwen3-4B/blob/main/config.json). Add weights, compute buffers and driver overhead. A planning allowance of 0.3 to 0.8 GiB for buffers and overhead puts the 2,048-token case at roughly 2.9 to 3.4 GiB before other GPU use. Budget several GiB separately for Windows and active apps. Gemma's larger package makes offload more sensitive to other GPU use. Actual residency must come from the runtime and driver.

Review generated answers against these criteria. Conversation should greet and ask one question. Instruction following requires exactly two bullets. Reasoning should return 14 pens. C# should correctly handle negative even numbers. Summary should retain the new Saturday opening and effective date. JSON must parse and contain both typed fields. Multi-turn should recall blue. A 64-token limit can truncate a correct response and should be considered when interpreting quality. Qwen thinking is requested off for comparability. When enabled, hidden reasoning can consume generation tokens and time before visible content.

The approved `qwen2.5:1.5b-instruct-q4_K_M` pull completed with Ollama digest verification. The local tag reports 986,061,892 bytes and manifest digest `65ec06548149b04c096a120e4a6da9d4017ea809c91734ea5631e89f96ddc57b`. The show endpoint confirmed GGUF, qwen2, 1.5B, Q4_K_M, 32,768 context and Apache 2.0 license text. The model is stored outside the source tree.

Qwen3 completed 42 requests on the cloud-disabled server. JSON was valid in the reviewed sample. With the same 64-token output budget and think=false request, six of the seven sampled prompt types began with visible deliberation and reached the output limit. This makes early content and throughput poor proxies for useful answer latency on this tag and runner. The result applies to this configuration and budget.

Qwen2.5 1.5B correctly handled the greeting, exact bullet count, structured JSON and color recall across the GPU test repeats. The reasoning and C# tasks ran into the 64-token limit before delivering an answer. The summary omitted the effective date and phrased the opening time ambiguously. Treat the model as a responsive local baseline for short tasks. Its accuracy on summarization and longer coding or reasoning responses remains a limitation. Recheck any larger output budget separately because it changes latency and comparability.
