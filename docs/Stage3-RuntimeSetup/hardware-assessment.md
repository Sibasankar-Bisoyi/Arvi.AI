# Hardware assessment

Measured on the development host on 2026-12-26 using Inspect-Hardware.ps1 with Windows CIM, the processor and OS registry, .NET DriveInfo and NVIDIA SMI.

| Resource | Observation |
| --- | --- |
| Windows | 26H2, build 26300.10251, x64 |
| CPU | GenuineIntel Core i5-12500H, 12 physical cores and 16 logical processors |
| CPU instruction flags | Windows reports SSE4.2, AVX and AVX2. AVX-512F and NEON were not reported. Measured with [IsProcessorFeaturePresent](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-isprocessorfeaturepresent) |
| RAM | 15.67 GiB usable, 2.53 GiB available at the sample |
| NVIDIA GPU | GeForce RTX 2050, driver 591.74, compute capability 8.6, 4,096 MiB dedicated VRAM, 3,965 MiB free |
| Intel GPU | Iris Xe, driver 32.0.101.5542. Dedicated VRAM, shared memory and inference backend availability unknown |
| Disk | C: approximately 247 GiB free, D: approximately 49.6 GiB free |
| Runtime tools | Ollama and .NET present. No llama-server or llama-bench found on PATH |

The NVIDIA device is the primary acceleration target. Start with 1.5B to 4B Q4_K_M weights and a 2,048-token context. Available RAM was low relative to the installed total. Close memory-intensive applications before CPU runs and avoid concurrent loaded models. Reassess actual residency as context grows.
