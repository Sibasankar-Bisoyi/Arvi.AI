# Stage 3 performance observations

Release measurements, 2026-12-26, Ollama 0.40.26 and qwen2.5:1.5b-instruct-q4_K_M on the assessed RTX 2050 host. The cloud-disabled diagnostic server was bound to loopback. These short probes differ from the Step 1 fixed workloads and are not a controlled before/after comparison.

| Observation | Measured value |
| --- | --- |
| First window visible, fresh WPF profile | 2,636 ms from dispatcher startup |
| First window visible, restarted profile | 2,326 ms from dispatcher startup |
| WPF initial / peak sampled private memory | 161 MiB / 243 MiB |
| Dispatcher activity during two chat sends | 36 callbacks scheduled at 100 ms |
| Temporary Ollama server plus child processes | About 2.05 GiB maximum sampled private memory during the live runtime test |
| Scheduler request waiting behind the cancelled request | 4,507 ms |
| Two subsequent warm requests, queue time | 0 ms each |
| Those warm requests, first content from start of read | 75 ms and 80 ms |
| Those warm requests, scheduler execution | 101 ms and 107 ms |
| Those warm requests, runtime generation | 116 and 117 tokens/s |

Step 1 measured a different seven-prompt workload at 2,048 context tokens with an 82.7 tokens/s warm GPU median and 28 ms to first visible content. Step 3's short prompts often returned only a few tokens and used a warmed model. The scheduler measurements include adapter work and cannot isolate scheduler overhead.

The desktop smoke used 512 context tokens and a 64-token output reserve. Its system plus user estimate was 127 versus 35 reported prompt tokens on the first turn. With one retained turn the estimate was 212 versus 58 reported tokens. Ollama reported 3,619 ms cold and 80 ms warm for those two requests. Model load time accounted for 3,402 ms of the cold request. This spot check illustrates conservative budgeting without establishing an exact tokenizer.

The test verified several inference requests and model unload via running-model inventory. Peak VRAM, idle CPU, long-duration retention trends, isolated context construction cost and cancellation-to-resource-release time were not measured. A retained model during configured keep-alive is distinct from app process memory.

In a second Release desktop run, a longer third prompt increased the estimate to 301 tokens. The context manager excluded both previous turns, Ollama reported 57 prompt tokens, and restart still restored all three complete exchanges. The dispatcher processed 44 callbacks while those three sends were in progress.
