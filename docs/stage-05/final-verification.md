# Stage 5 final verification

## Baseline and scope

The baseline was a clean working tree and 178 passed, zero failed and four opt-ins skipped in each Debug and Release configuration. The two Ollama tests ran separately and passed. The existing complete voice fixture used a test callback that called `ILLMClient.StreamAsync` directly. It exercised local generation but bypassed the application's chat orchestration and SQLite message persistence.

A separate Release WPF harness used fixture microphone input, actual keyword/VAD/STT and TTS, local Ollama, and muted WASAPI. The harness bound its submit and validation callbacks to the application's existing `ChatViewModel` methods. Those methods used the production `ChatPersistenceService`, inference scheduler, selected model, and conversation repositories. Two accepted commands produced one conversation with exactly two ordered user/assistant pairs, 29 streaming preview callbacks and six playback requests. Both capture-to-processing handoffs reported the microphone stopped. SQLite read-only `integrity_check` returned `ok` and `foreign_key_check` returned no rows for that profile. This fixture proves production submission and persistence with simulated input. It does not measure human input or audibility.

The two-turn run used cloud-disabled Ollama 0.40.26 and the existing `qwen2.5:1.5b-instruct-q4_K_M` app defaults of 2,048 context tokens, 256 maximum output tokens, temperature 0 and 120-second keepalive. The local runner's allocation may differ from the request context. From test start, the first frame fixture reached wake at 3.329 s, transcription at 3.573 s, generation at 4.493 s, first playback request at 21.838 s and cooldown at 46.012 s. The second reached transcription at 47.962 s, generation at 48.268 s, first playback request at 56.980 s and cooldown at 81.124 s. The app returned to listening after both turns and stopped explicitly at 82.647 s. The software intervals from transcription to playback request were 18.265 s and 9.018 s. The synthetic source feeds frames without real-time pacing, so those values do not establish acoustic end-of-speech latency.

On the Intel Core i5-12500H and Windows build 26300, that isolated WPF run sampled app working set of 305,274,880 bytes at baseline, a maximum of 1,303,674,880 bytes at stage boundaries, and 1,289,367,552 bytes immediately after stopping. Post-stop private bytes were 1,272,090,624 and the managed heap estimate was 15,702,080 bytes. The desktop's total CPU counter was 121,266 ms at the final sample, inclusive of setup. Model caching and the absence of post-idle sampling in this run preclude a leak conclusion. The figures exclude Ollama.

## Original implementation checklist

All IDs have implementation in the workspace. The evidence column identifies the applicable test level or remaining acceptance condition.

| ID | Implementation and evidence |
|---|---|
| 5.1.1 | NAudio 2.3.0 resolves in both configurations. |
| 5.1.2 | Windows endpoint enumeration and stable IDs. Physical hot-plug remains open. |
| 5.1.3 | WASAPI capture with explicit start. Physical end-to-end acceptance remains open. |
| 5.1.4 | Bounded capture queues and discontinuity tests. |
| 5.1.5 | Tested PCM conversion and resampling. |
| 5.1.6 | SQLite microphone settings and mute. OS privacy denial and hardware switching remain open. |
| 5.2.1 | Evaluation documented in the wake/VAD ADR. |
| 5.2.2 | Sherpa keyword integration exercised with real model. |
| 5.2.3 | Hey Arvi exercised using synthetic fixtures. Human accuracy remains open. |
| 5.2.4 | Sensitivity settings and controlled tests. Human sensitivity evaluation remains open. |
| 5.2.5 | Real Silero VAD exercised. |
| 5.2.6 | Segmentation and speech-boundary tests. Human boundary accuracy remains open. |
| 5.2.7 | Controlled initial, silence and maximum-duration timeout tests. |
| 5.3.1 | Sherpa and whisper.cpp comparison documented. Controlled comparative run remains open. |
| 5.3.2 | Pinned Whisper tiny.en INT8 assets verified. |
| 5.3.3 | Application STT service contract. |
| 5.3.4 | Real Sherpa CPU STT adapter exercised. |
| 5.3.5 | Fixture speech transcribed and accepted through production chat. |
| 5.3.6 | WER procedure documented. Consented Indian English corpus remains open. |
| 5.3.7 | Tested cancellation suppression with safe native cleanup. |
| 5.4.1 | Kokoro and Piper Amy Low compared. Licensing and listening approval remain open. |
| 5.4.2 | Separate synthesis and playback contracts. |
| 5.4.3 | Real Kokoro offline synthesis exercised. Responsiveness remains open. |
| 5.4.4 | WASAPI completion and Stop tested at zero volume. Audibility remains open. |
| 5.4.5 | Sentence segmentation, bounded speech queue and streamed normalization tests. |
| 5.4.6 | Playback and synthesis cancellation tests. Audible Stop remains open. |
| 5.4.7 | Speed and volume validation and SQLite persistence. |
| 5.5.1 | CAM++ selected and compared through documented alternatives. |
| 5.5.2 | Application speaker verification contract. |
| 5.5.3 | Synthetic five-sample enrollment and replacement tests. Human enrollment remains open. |
| 5.5.4 | Pinned 192-dimensional CAM++ extraction exercised. |
| 5.5.5 | CurrentUser DPAPI, atomic replacement, deletion and corruption tests. |
| 5.5.6 | Cosine decision exercised. The 0.65 threshold remains provisional. |
| 5.5.7 | Synthetic rejection and digital replay evaluated. Acoustic replay remains open. |
| 5.6.1 | Voice assistant service coordinates capture, chat and speech. |
| 5.6.2 | State guard and controlled lifecycle tests. |
| 5.6.3 | Real wake detection from the fixture capture owner. |
| 5.6.4 | Real VAD segment to Whisper STT. |
| 5.6.5 | Real transcript through the production WPF chat submission and SQLite path. |
| 5.6.6 | Streamed production reply to real TTS and muted WASAPI. |
| 5.6.7 | Capture stopped before processing and playback. Acoustic self-trigger remains open. |
| 5.6.8 | Orb and Light/Dark WPF smoke coverage. Exhaustive visual and scaling review remains open. |
| 5.6.9 | Consecutive production-chat fixture turns verified. Physical interaction remains open. |

## Changes and security

The streamed normalizer could detach the prefix of a URL when its scheme spanned chunks. A focused test reproduced the issue. Unfinished text now remains raw until subsequent chunks can complete the construct. The fix is confined to speech text preparation. Displayed and persisted assistant text is unchanged.

A second test reproduced a sentence-ending quote extending a chunk beyond the 240-character synthesis cap. The boundary scan now stops at the same cap used by the engine adapter and falls back to the existing length-safe split. No engine, model, package, application version, schema or voice preference changed.

A third controlled test reproduced an initialization race. Cancel before the interaction token existed could still lead to microphone arming. Cancel now targets the session's readiness token when no interaction is active. The final controlled tests also exercised enabled filtering with an unavailable profile or a faulted verifier. Neither path transcribed or submitted the command. A transcription adapter that returned after cancellation produced no chat submission. The changes are in `SpeechTextBuffer.cs`, `VoiceAssistantService.cs`, `SpeechSynthesisTests.cs` and `VoiceModelIntegrationTests.cs`. Repeatable fixture and profiling harnesses are under the ignored `artifacts/stage5-final` directory. There are no new production files.

The tested voice path uses local model files, intended loopback Ollama, transient audio buffers, explicit microphone consent and existing chat validation. The voice command carries no OS action capability. Model checks pin exact production assets. Speaker filtering fails closed and the profile remains in the separate DPAPI CurrentUser file, outside SQLite and its backups. This protection does not stop a malicious process under the same account. Synthetic scores and digital replay from Step 5.5 remain applicable to the identical model and threshold and do not establish human accuracy or liveness. Neither the present loopback fixture nor a source review proves disconnected-network operation.

The synthetic transcript marker was absent from the inspected WPF diagnostic log. Accepted turns were present in the test database as intended. The direct and transitive NuGet audit found no known advisories from NuGet.org and the configured SDK package source. This does not audit the native runtime binaries or prove absence of vulnerabilities. Windows user privileges, tampered or replayed audio, and system backups remain residual risk surfaces.

An additional production-chat run enabled real CAM++ verification against an isolated DPAPI profile enrolled from five existing synthetic fixtures. The command reached verification at 2.756 s, transcription at 2.837 s, and the first muted playback request at 20.633 s. SQLite held exactly one completed user/assistant pair. The original synthetic replay score remains a separate demonstration that the similarity filter provides no liveness check.

A separate composite fixture retained a known wake lead-in, then substituted command audio from the other local synthetic voice, with low-energy gaps removed so that the segment reached speaker comparison. CAM++ returned `NotMatched`. The state trace contained no transcription stage, the harness observed no chat or playback callback, and the isolated profile had no conversation. An earlier untrimmed variant did not reach a valid comparison and is excluded from the speaker rejection count.

An isolated production Chat Stop fixture cancelled after the first streamed preview. The repository contained exactly one accepted user message and one cancelled assistant reply, and playback never started.

The five synthetic wake fixtures were also replayed at each configured sensitivity. Low activated on two of three positive clips. Medium and High activated on all three. The similar-sounding negative clip activated at all three sensitivities. The unrelated negative clip activated at none. Detected positive offsets were 1,420 or 1,740 ms on the fixture clock including 600 ms of prepended silence. The real VAD test produced a 3.08-second command segment. These observations are not human sensitivity, VAD boundary error, or false wakes per hour. Evidence is in `wake-sensitivity.csv` and the regression TRX files.

## Native profile and voice model decision

Release profiling used Sherpa-ONNX 1.13.8 on the same i5-12500H host at 1.0×. The same profiling process loaded and disposed the engines sequentially, so later initialization and memory samples include previous allocator and OS cache activity. The TTS profile covered a greeting, a short technical explanation, and a longer date/time/SDK prompt. Kokoro had two warm repeats per prompt and thread count, so p95 is omitted. Piper had 33 warm repeats per prompt. These are synthesis measurements using the native runtime. They do not score voice quality, audible start, audible interruption or underruns.

| Model and CPU threads | Warm median ms, short / medium / long | Warm median RTF, short / medium / long | Worst observed warm ms |
|---|---:|---:|---:|
| Kokoro INT8, 2 | 4,216 / 8,738 / 11,362 | 1.908 / 1.371 / 1.228 | 11,387 |
| Kokoro INT8, 4 | 3,592 / 8,487 / 9,876 | 1.626 / 1.331 / 1.067 | 10,007 |
| Piper Amy Low, 2 | 125 / 310 / 440 | 0.048 / 0.044 / 0.045 | 546 |

Piper p95 was 149 / 355 / 510 ms. Model initialization measured 2,186 ms for Kokoro at two threads, 1,298 ms at four threads after previous model activity, and 1,329 ms for Piper. Four threads did not reach the real-time goal and had a slower maximum on the medium prompt. The isolated measurements do not establish a latency win under Ollama contention. Retain the existing thread configuration and Kokoro default for controlled development until a qualified faster voice is available.

Piper Amy Low was loaded from the Sherpa release bundle `vits-piper-en_US-amy-low.tar.bz2` with archive SHA-256 `C70F5284A09A7FD4ED203B39B2FF51CAC1432B422B852EB647B481DADE3CF639`. Its ONNX file SHA-256 was `8275B02C37C4CE6483B26A91704807E6DE0C3F0BF8068E5D3B3598AB0DA4253E`. The bundle uses local eSpeak-NG pronunciation data. The low-voice model card points to Mimic 3 for dataset terms and reports fine-tuning from Ryan Low. The publisher's thread does not resolve the exact voice-specific license. Other Amy conversions or repository-wide license labels are insufficient for this release asset. Keep Piper in evaluation until the exact weight rights, attribution and any applicable downstream obligations are reviewed and actual human listening is approved. [Piper Amy Low model card](https://huggingface.co/rhasspy/piper-voices/blob/main/en/en_US/amy/low/MODEL_CARD) · [Voice-license discussion](https://huggingface.co/rhasspy/piper-voices/discussions/53) · [Kokoro v0.19 release](https://huggingface.co/hexgrad/kLegacy/blob/main/v0.19/demo/HEARME.txt)

The native profile completed 102 Piper candidate generations, 18 Kokoro generations and 100 Whisper fixture transcriptions. Whisper's warm median was 302 ms for 5.215 s of input, p95 333 ms, maximum 415 ms and median RTF 0.058. A separate fixture-only WER calculation lowercased the known synthetic reference and hypothesis and retained Unicode letter/number tokens. It measured one edit over 12 reference words. This single synthetic measurement does not estimate human or Indian English WER. The profiler's working set after a two-second pause following disposal was 66–71 MB after Kokoro, 62 MB after Piper and 68 MB after Whisper. CPU, working set, private bytes, managed heap, thread count, handles and GC counters were sampled in `artifacts/stage5-final/profile.csv`. The profile does not establish sustained behavior or the absence of leaks.

Peak working-set samples during that run were approximately 685 MB for two-thread Kokoro, 691 MB for four-thread Kokoro, 374 MB for Piper and 324 MB for Whisper. Maximum per-call CPU rates, with 100% representing one logical processor, were approximately 200%, 398%, 219% and 313% respectively. These estimates use process CPU deltas divided by call wall time. They are not host utilization or per-model native allocation measurements.

## Outstanding acceptance register

| Source | Requirement | Evidence and current limit | Severity / final acceptance | Manual or follow-up procedure |
|---|---|---|---|---|
| 5.1 | Microphone hot-plug and reconnection | Controlled endpoint-loss tests. Hardware was not disconnected. | High / blocking | During consented capture, unplug and reconnect USB and Bluetooth endpoints. Require explicit restart. |
| 5.1 | Default microphone switching | Read-only default discovery and controlled endpoint tests. | High / blocking | Change multimedia default in Windows mid-capture and confirm stop without alternate-device capture. |
| 5.1 | OS microphone denial and restoration | Application consent denial tested. OS privacy settings were untouched. | High / blocking | In an authorized profile deny and restore desktop microphone access. Confirm explicit restart and clear failure state. |
| 5.2 | Human wake accuracy | Synthetic sensitivity sweep showed one similar-phrase activation and a Low-setting miss. | High / blocking | Use consented held-out speakers, similar phrases, quiet and noisy rooms. Count misses and false wakes per hour. |
| 5.2 | Human VAD accuracy | Real Silero fixture and controlled boundary tests. | Medium / blocking | Score speech-start/end errors against manually annotated reference boundaries. |
| 5.3 | Physical microphone STT | Native STT completed fixture audio only. | High / blocking | Speak short and long commands through selected endpoints and compare text with reference. |
| 5.3 | Indian English and corpus WER | One synthetic 12-word probe. No human corpus. | High / blocking | Use consented reference transcripts with Indian English and technical vocabulary. Report normalized word edits and trial counts. |
| 5.3 | Controlled whisper.cpp comparison | Prior runtime evaluation and Sherpa measurements. | Medium / open | Compare equivalent model sizes on the same corpus and host; record WER, latency and working set. |
| 5.3 | STT-specific WPF interaction | Voice readiness and consent UI smoke. | Medium / open | Exercise STT test, mute, errors, and transcript display with authorized speech. |
| 5.3 | Native STT operation count | 100 real model transcriptions with numeric process samples. | Medium / verified for fixture | Repeat on multiple durations and with actual authorized input to extend coverage. |
| 5.4 | Physical speaker listening | Muted Windows endpoint only. | High / blocking | Listen at authorized safe volume through speakers and verify completion and quality. |
| 5.4 | Physical headphone listening | Muted Windows endpoint only. | High / blocking | Repeat the safe-volume checklist with wired and Bluetooth headphones. |
| 5.4 | Comparative listening and Indian English voice | Objective same-text comparison only. | High / blocking for promotion | Review names, dates, .NET vocabulary and representative prompts with consenting listeners. |
| 5.4 | Piper Amy Low licensing | Model card and published discussion do not establish exact distribution rights. | High / blocking for promotion | Obtain checkpoint-specific terms and attribution requirements before bundling or changing production defaults. |
| 5.4/5.6 | TTS responsiveness | Kokoro's warm median RTF exceeds 1.0 for all tested prompts. | High / blocking | Qualify a faster voice, then measure first audible reply and RTF with concurrent Ollama. |
| 5.4 | Output-device switching and loss | Completion, Stop and restart with muted default endpoint. | High / blocking | Switch and disconnect actual output mid-playback. Confirm cleanup, recovery and volume safety. |
| 5.4 | Audible Stop latency | Muted completion and cancellation do not measure acoustic output. | High / blocking | Measure time from Stop to audible silence with authorized output. |
| 5.4 | Native TTS lifecycle | Repeated Kokoro, 102 candidate Piper generations and production fixture playback. | Medium / scoped | Repeat varied scripts with audible endpoint and verify underruns and post-idle resources. |
| 5.5 | Physical human enrollment | Five-sample synthetic enrollment produced a DPAPI profile. | High / blocking | Enroll a consented human, repeat across sessions, and test replacement, deletion and restart. |
| 5.5 | Human threshold, false acceptance and false rejection | Synthetic match, reject and digital replay. Threshold 0.65 remains provisional. | High / blocking | Use distinct enrollment, calibration and held-out speakers; report distributions, FAR and FRR with counts. |
| 5.5 | Acoustic replay | Exact digital replay matched. No acoustic test. | High / blocking | Replay a consented sample at different safe volumes and distances. Record results as a similarity-filter limitation. |
| 5.6 | Physical end-to-end conversation | Two ordered production SQLite fixture turns and one actual CAM++-filtered fixture turn. | High / blocking | Ask consecutive questions through a real microphone and verify audible answers, context and safe cancellation. |
| 5.6 | Acoustic self-trigger | Capture stopped throughout fixture speech. | High / blocking | Speak responses containing Hey Arvi at a safe authorized volume and verify no self-activation during or after cooldown. |
| 5.6 | Disconnected operation | Cloud-disabled loopback and sampled process sockets only. | High / blocking | Use an authorized isolated Windows environment, preserve loopback, then repeat voice, settings, restart and database checks. |
| 5.6 | Sustained CPU and memory | Production fixture resource samples and isolated native profiles. | High / scoped | Compare separate desktop and Ollama resource samples, warm and post-stop, on physical input and output. |
| 5.1/5.2 | Physical start/stop cycles and uninterrupted idle listening | Earlier Stage 5.2 log has a sampling gap. Synthetic-only scope selected for final testing. | High / blocking | On explicit consent, run 100 endpoint start/stop cycles and a 30-minute idle listening test with bounded counters and no audio files. |
| 5.6 | Production chat orchestration with local models | Production WPF/persistence methods, actual models, SQLite integrity and muted WASAPI exercised. | High / verified for fixture | Repeat physically with ordinary controls, cancel, concurrent typed input and restart. |
| 5.7 | Full keyboard, contrast and multi-DPI acceptance | Light/Dark, two resize sizes and 120-DPI smoke. | Medium / open | Test supported DPI scales, keyboard focus, long labels and accessible state announcements. |

The [voice assistant guide](voice-assistant.md) has the setup and feature-by-feature physical acceptance sequence. Use a disposable test profile and no personal recordings or plaintext embeddings in evidence artifacts.

Read-only Windows discovery found six capture endpoint records, one active endpoint and an available default endpoint. The microphone Settings view kept capture off, and the Light/Dark resize smoke passed at two window sizes at the host's 120 DPI. A separate WPF smoke verified voice preference persistence, denial, orb error status and hide/restore. These checks do not open a real endpoint or establish contrast, keyboard or multi-DPI coverage. The operator selected synthetic-only verification for this phase.

Prior-stage acceptance remains governed by [Stage 1 validation](../Stage1-Validation.md), [Stage 2 validation](../Stage2-Validation.md) and the [Stage 3 final report](../stage-03/stage-03-final-report.md). This pass does not close deployed startup/sign-in, destructive storage recovery, larger datasets, prior shell endurance, disconnected Ollama or broader Stage 4 physical UI/scaling obligations.

## Final review checklist

| Task | Evidence and limit |
|---|---|
| 5.7.1 Code quality | Reviewed functional and ownership boundaries across all six Stage 5 steps. Reproduced and fixed two speech-buffer defects. |
| 5.7.2 TTS | Repeated same-text native comparison and CPU thread experiment. Kokoro missed the warm RTF target. Piper remains evaluation-only. |
| 5.7.3 Integration | Real production chat and SQLite runs with local synthetic audio, real models and muted WASAPI. Real CAM++ was exercised in the enabled run. |
| 5.7.4 Hardware | Muted Windows endpoint tests and prior capture evidence. Physical device matrix and audible output remain open. |
| 5.7.5 Wake/VAD/STT accuracy | Synthetic sign-off only. Human WER, end-point accuracy and accent coverage remain open. |
| 5.7.6 Biometric review | Real CAM++ plus DPAPI replacement, corruption, compatibility and deletion tests. Human calibration and acoustic replay remain open. |
| 5.7.7 Security and offline | Reviewed consent, fail-closed filtering, local paths, logging and protected storage. Audit and sampled loopback checks do not establish disconnected operation. |
| 5.7.8 Latency | Release native and integrated milestones measured. Audible targets remain unverified. |
| 5.7.9 Resources | Native process counters and production fixture samples available. Figures are staged by workload and do not certify hardware or absence of resource leaks. |
| 5.7.10 UI and orb | Consent-denied, themes and hide/restore smoke. Exhaustive visual, resize, accessibility and DPI verification remain open. |
| 5.7.11 Recovery and stress | Existing 100 controlled voice lifecycles, real speaker lifecycle evidence, invalid profile and cancellation regressions. Per-phase acoustic/device stress remains open. |
| 5.7.12 Regression | Debug/Release, local models, Ollama, SQLite integrity and dependency audit. Physical and offline acceptance gates remain open. |

## Reproducing the fixture checks

Use the isolated workspace harnesses in `artifacts/stage5-final`. From the repository root, `./artifacts/stage5-final/run-production.ps1` starts a private cloud-disabled Ollama listener on 11435 after checking that the port is unused. Use `-Speaker` for the real CAM++ fixture and `-SoakSeconds 1800` for the production-path sustained workload. The runs use only existing synthetic WAVs, fixture capture, real local models and zero-volume WASAPI. Separate app and Ollama runner samples record counters without text or audio. The harness creates only isolated application profiles and closes its own Ollama server.

Run `dotnet run --project artifacts/stage5-final/profile/profile.csproj -c Release` for the numeric native inference profile, or set `ARVI_WAKE_ONLY=1` / `ARVI_WER_ONLY=1` for the corresponding synthetic metric only. The profile uses existing locally installed artifacts and does not download models. The TRX reports are under `artifacts/stage5-final/test-results`. Running the opt-in voice tests requires the dedicated local model paths and an available loopback Ollama model as described in the [voice assistant guide](voice-assistant.md).

## Sustained run and final disposition

The production-path synthetic soak completed in 1,821.30 seconds (30 minutes 21 seconds) and exited successfully. It exercised 52 turns in one conversation, 753 streaming previews, and 156 Kokoro playback requests through zero-volume WASAPI. The microphone capture fixture stopped during processing and playback. Final SQLite verification returned `integrity_check=ok`, zero rows from `foreign_key_check`, and exactly 52 completed user messages and 52 completed assistant messages. This soak used the two speech-buffer fixes. The subsequently discovered initialization-cancellation defect was verified separately on the final build.

The desktop resource CSV contains 365 samples with a maximum 5.03-second gap. Sampled working set started at 288 MB, peaked at 1,285 MB and ended at 976 MB. Private bytes peaked at 1,314 MB, managed heap at 31.4 MB, threads at 33 and handles at 848. Desktop CPU averaged 142.49% and peaked at 207.27% of one logical processor over the sampling intervals. The separate state-boundary observations sampled a 1,291 MB working-set peak. Ollama server and model runner each had 79 process samples, with private-byte peaks of 118 MB and 2,068 MB respectively. None of these sampled established connections was non-loopback. The host remained connected. These results cover one synthetic workload and immediate stop, so extended post-stop recovery, physical idle listening, underruns and unobserved transient connections remain outside the measured scope.

The final Debug and Release builds each reported zero warnings and errors. Each full suite passed 184 tests with zero failures and four opt-ins skipped. Both Ollama opt-ins and both voice opt-ins passed separately. Git whitespace checks passed. No production model, dependency or schema changed.

**CONDITIONAL PASS.** The production voice path is functional under synthetic input with muted output. Human and hardware acceptance, acoustic replay and self-trigger, audible latency and Stop, representative Indian English accuracy, TTS responsiveness, and fully disconnected operation still block production sign-off. Stage 6 has not started.
