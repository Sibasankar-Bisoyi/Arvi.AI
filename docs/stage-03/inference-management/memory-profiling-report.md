# Stage 3 memory and resource profiling

Measurements use separate processes and a new isolated SQLite profile. See the [performance comparison](performance-report.md) for the workload and limitations. All rates are sampled observations and do not establish leak freedom.

| Final app phase | Private memory | Working set | Estimated managed heap | Threads | Handles |
| --- | ---: | ---: | ---: | ---: | ---: |
| Window visible | 164.0 MiB | 263.9 MiB | 10.4 MiB | 28 | 727 |
| Early idle after captures | 241.2 MiB | 359.8 MiB | 9.6 MiB | 30 | 745 |
| After 20 sequential replies | 251.9 MiB | 381.1 MiB | 14.4 MiB | 31 | 755 |
| After settling and switching Settings/Chat | 257.6 MiB | 391.4 MiB | 14.5 MiB | 31 | 756 |
| After three load/cancel/unload cycles | 252.4 MiB | 390.3 MiB | 12.7 MiB | 27 | 752 |

The maximum sampled application private memory was 257.7 MiB. Five-request blocks switched conversations and the harness revisited the settings page three times. During cancellation cycles, the app stopped before the assistant reply completed, returned control to Chat, and explicitly unloaded the selected model on the temporary runtime. Thread, handle and private-memory samples fell again after the final cycle; there was no monotonic increase within this run. Managed heap values come from GC.GetTotalMemory without forcing collection.

The isolated Ollama server and children sampled about 107 MiB private and 82 MiB working set before model load, with peak sampled values of 2.06 GiB private, 740 MiB working set and 1,197 MiB device VRAM. One settled unload sample was about 115 MiB private with no device VRAM in use. The final sample still included an exiting child and 69 MiB device VRAM, so it does not establish final settled residency. No original server process was terminated. The sampler did not capture an isolated allocation rate or a long-duration retention curve. No critical leak was observed in this finite workload.
