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

## Final stabilization comparison

Same host, Release WPF build, cloud-disabled Ollama 0.40.26, qwen2.5:1.5b-instruct-q4_K_M at 2,048 context and a 256-token output cap, freshly initialized test profile and 20 sequential short fruit-name prompts per side. The harness opened Settings, captured theme images, then sent five requests per conversation and sampled process counters. The first request was cold in Ollama and the next 19 were warm. These are one before/after run per version. The final run also captured minimum-size images, sampled Ollama processes, and ran three cancellation cycles, so system load and startup conditions differ.

| Metric | Baseline | Final | Interpretation |
| --- | ---: | ---: | --- |
| First visible window, fresh profile | 9,979 ms | 2,572 ms | Single starts with uncontrolled OS cache and startup load |
| Early idle CPU | 51.4% of one logical CPU | 52.3% of one logical CPU | Three seconds immediately after theme captures, not long-run idle |
| Early idle app private memory | 190.7 MiB | 241.2 MiB | Final captured additional layouts before sampling |
| App private memory after 20 requests and settling | 258.1 MiB | 257.5 MiB | Similar for this short run |
| App private memory after first model unload | 258.4 MiB | 256.4 MiB | Model resides in Ollama, so this is not a model-memory measurement |
| Cold model load, Ollama report | 3,371 ms | 4,833 ms | One cold load per side |
| Cold full desktop send to completion | 3,966 ms | 5,388 ms | Includes storage and runtime |
| Warm median Ollama response duration | 75 ms | 71 ms | 19 requests per side |
| Warm median prompt evaluation throughput | about 4,414 tok/s | about 4,375 tok/s | Derived from integer millisecond log fields |
| Warm median generation throughput | about 95.2 tok/s | about 93.8 tok/s | Very short generated answers |
| Warm median desktop send duration | Not directly timed | 180 ms | Baseline median interval between sends was 152 ms, a different measurement |
| Warm desktop first visible content median | Not measured | 119 ms | 19 requests |
| Cancellation to desktop Send recovery | Not measured | 9, 9, and 13 ms | Local UI completion, not GPU release time |
| Peak sampled Ollama private memory | Not measured in this baseline | 2.06 GiB | Server plus direct children |
| Peak sampled device VRAM | Not measured in this baseline | 1,197 MiB | Device-wide NVIDIA sample |
| Context construction, scheduler overhead, database query and shutdown duration | Not isolated | Not isolated | No comparison claimed |

The scheduler now avoids allocating two cancellation sources for every chunk when the channel can accept the chunk immediately. The timed backpressure path remains in use when the channel is full. Unchanged settings status no longer triggers binding updates on every UI timer tick. The measurements do not establish a throughput or startup improvement attributable to either change. The higher final cold-load time and slightly lower warm throughput were observed once with extra profiling; sustained regression was not established.

A subsequent capture-only restart of the isolated profiled database reached the visible window in 2,229 ms. No equivalent baseline restart was collected under the same harness. Using the same interval between completed sends on each side gives warm medians of 152 ms before and 185 ms after. The final harness recorded first-content timestamps and sampled runtime processes in parallel, while runtime-only duration moved from 75 to 71 ms. These two short runs cannot separate integration behavior from instrumentation and workload variation.
