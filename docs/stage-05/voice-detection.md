# Stage 5 Step 2: Wake-word and VAD

The feature detects **Hey Arvi** locally, then emits one bounded in-memory `SpeechSegment` for a future transcription step. Settings are disabled by default and are persisted through the existing SQLite settings repository. Model files are read from `%LOCALAPPDATA%\Arvi.AI\Models\Voice` and are verified by exact filename, size and SHA-256 before native loading.

## Model installation

Download the official Sherpa keyword archive and `silero_vad.onnx` from the Sherpa-ONNX release page during development. Verify the archive SHA-256 as `68447F4FBC67E70EEE3A93961F36E81E98F47AEF73CE7E7CA00885C6CD3616A6` and the VAD file SHA-256 as `9E2449E1087496D8D4CABA907F23E0BD3F78D91FA552479BB9C23AC09CBB1FD6`. Extract only the five files reported by the model readiness screen into the voice model directory. Production does not download models or contact a network service.

## Tuning and privacy

Sensitivity maps to conservative, balanced and responsive keyword thresholds. Silence timeout, maximum segment length, minimum speech duration and pre-roll are validated preferences. A decoder look-back is limited to recent frame references, and all emitted PCM is copied into an owned segment. The detector does not log audio, transcript content or raw model paths beyond readiness errors.

## Verification evidence

The deterministic suite covers lifecycle, cooldown, timeout, cancellation, ownership, boundaries and concurrent-run protection. Opt-in model tests exercised the real keyword and Silero models with local PCM fixtures, including positive and negative fixtures, and the end-to-end detector produced a bounded segment. A WPF harness completed a 30-minute microphone listening soak with zero buffer drops and zero ambient wake events. The soak process ended cleanly and recorded baseline, peak and post-stop working-set/private-memory samples in `artifacts/stage5-voice/soak.csv`.

The fixture results are pronunciation and pipeline checks only. They are not a claim of broad Indian-English accuracy. A human evaluation should record true wake attempts, false wakes per hour, speech-start latency, end-of-speech latency and missed commands across speakers and noise conditions.

## Manual test protocol

Enable the microphone explicitly, select each sensitivity, speak “Hey Arvi” followed by a short command, then remain silent. Repeat with similar phrases, unrelated speech, music and background noise. Confirm that mute, cancellation, device removal, permission denial and application shutdown return to an idle state without retaining audio. Repeat after restart and verify that preferences persist while no segment is restored.

## Limitations

The repository test environment cannot prove OS privacy-denial behavior, physical hot-plug recovery, Windows default-device switching during capture, or a true internet-disconnected run while retaining loopback Ollama access. Those checks remain outstanding. No broad accuracy benchmark or 30-minute Ollama memory attribution was fabricated.

