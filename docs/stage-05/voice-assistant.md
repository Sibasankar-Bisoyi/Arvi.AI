# Stage 5 Step 6 voice assistant

## Enable and test

Install the local wake-word, VAD, STT and optional speaker and TTS assets using the Stage 5 setup guides. Select an installed model in Chat and verify loopback Ollama is available. Authorize and unmute the microphone in Settings. To speak replies, enable and save speech output there, then select **Speak replies** in Chat. Enable speaker filtering only after enrolling a compatible profile and saving the speaker preference.

In Chat, expand **Voice assistant**, enable voice mode, then select **Start listening**. Saving this preference does not start capture after restart. Say “Hey Arvi,” then speak a question. The accepted transcription enters the active conversation through the same persisted turn as typed chat. **Cancel interaction** stops the current operation and permits another wake after cooldown. **Stop listening** ends the whole session. Hiding or minimizing the window, changing the microphone, revoking access or muting it also ends the session. Start again explicitly.

## Ownership and state

`VoiceAssistantService` admits one session and one interaction at a time. It validates the saved microphone authorization, chosen device, wake/VAD/STT assets, local chat readiness and enabled optional capabilities. The Settings diagnostics and the production session exclude one another. The existing detection session owns microphone capture and closes it before producing a command for verification or transcription. The next detection session opens a fresh capture stream with fresh wake and VAD state after processing, playback completion and cooldown. This is half-duplex with UI interruption.

The ordered interaction stages are waiting, listening, optional verification, transcription, generation, optional speaking, and cooldown. The transition guard rejects out-of-order stage updates. An interaction ID, cancellation scope and sequenced status prevent a previous session's callbacks from overriding a newer state. The orb gives speaking precedence over concurrent generation and uses the existing animation and theme infrastructure. Typed chat retains its normal animation while a voice session waits. Device notifications conservatively stop the session. Native STT, CAM++ and TTS work may finish before disposal after cancellation. The desktop retains its existing shared 10-second shutdown observation budget. That budget limits how long shutdown waits and does not bound native inference latency.

Enabled speaker filtering fails closed if the model, profile or match is unavailable. A match is a similarity signal. Synthetic or replayed speech can match. With filtering disabled, the UI indicates nearby speakers can activate voice mode. Voice commands reach only the existing chat path. Transcript and generated text follow existing conversation persistence rules. The voice coordinator adds no recording, biometric export, command execution, or external service.

## Streaming speech and fallback

Chat admits voice and typed turns through the same busy guard and pins the selected conversation at submission. A typed turn in progress continues. Recognized speech is passed as input without replacing a typed draft. Existing context budgets and interrupted-message persistence still apply.

Streaming reply snapshots feed a 32-slot text channel with an 8,192 UTF-16 code unit cap. Sentence normalization keeps the original displayed answer separate. The synthesis worker and playback share the existing one-slot audio channel. If the text channel fills, output exceeds the cap, or synthesis or playback fails, pending audio stops and the text turn continues. A failed or interrupted chat turn cancels speech. Audio never determines whether chat persistence succeeds.

## Measured fixture results

The full local fixture used synthetic PCM input, real Sherpa keyword spotting and Silero segmentation, real Whisper STT, actual cloud-disabled loopback Ollama, real Kokoro and default WASAPI at zero volume. It used a fixture chat delegate and left optional speaker verification disabled. The deterministic tests cover speaker acceptance and rejection through a controlled adapter, while CAM++ and protected profile storage are exercised separately.

One Release run reached wake at 1.60 s, transcription at 1.68 s, generation at 2.74 s, the first playback request at 15.31 s, and playback completion/cooldown at 19.44 s from session start. The fixture fed PCM without physical timing. Playback request time is a software timestamp, and zero volume provides no audible latency evidence.

At speed 1.0× using the same short text and two CPU threads on the Intel i5-12500H host, Kokoro took 6.346 s cold and 4.879 s warm for roughly 2.66 s of audio, a warm real-time factor of 1.83. The Piper Amy low candidate took 1.312 s to initialize, 0.164 s for first synthesis and 0.153 s warm for 3.231 s of audio, a warm factor of 0.047. Kokoro stays selected. Amy low was used for a local timing comparison, and equal-text listening quality and exact weight/dataset redistribution terms need review before adoption. [Sherpa Piper conversion documentation](https://github.com/k2-fsa/sherpa/blob/master/docs/source/onnx/tts/piper.rst) · [Amy low model card](https://huggingface.co/rhasspy/piper-voices/blob/main/en/en_US/amy/low/MODEL_CARD)

The measured Kokoro warm factor is above the proposed 1.0 gate. The full run also leaves the first-audible-speech and 250 ms audible Stop targets unverified. The text-first fallback protects the conversation while the synthesis performance gate remains open.

The pre-change Release regression passed 174 tests. Debug and Release builds each succeeded with zero warnings/errors. The regression suites each passed 178, failed zero and skipped four opt-in tests. Both local Ollama opt-ins, the live voice fixture and the TTS comparison passed in dedicated runs. The controlled tests exercised 100 successive capture-to-playback sessions and both accepted and rejected speaker paths. WPF verified voice preference saving, denial without microphone consent, the error orb, Light/Dark, hide/restore and existing chat/restart behavior. NuGet reported no known vulnerable packages from the configured sources. No package or database schema changes were required.

## Consolidated outstanding verification

- **Capture and wake/VAD** — physical hot-plug, active default endpoint switching, Windows privacy-denial behavior, human wake/VAD accuracy, and environments with noise or varied distance.
- **STT** — physical WPF acceptance, Indian English recognition and corpus WER, controlled whisper.cpp comparison, native lifecycle and sustained profiling.
- **TTS** — human speakers and headphones, quality and Indian English voice comparison, endpoint changes, audible Stop latency, native lifecycle and memory soak, and the responsiveness gate.
- **Speaker filtering** — human enrollment and representative threshold calibration, acoustic replay, broader synthesis/replay coverage and sustained resource usage.
- **Complete voice mode** — physical human conversation with audible output, consecutive conversations, cancellation and device events under real hardware, a sustained 30-minute test and separate process CPU/working-set, queue, handle, underrun and dropped-frame profiling. Repeat in an authorized disconnected environment with local loopback intact.

For physical acceptance, run with an authorized microphone and safe audible output. Ask a short question after “Hey Arvi,” verify the transcript and response in the selected conversation, then wait through playback and cooldown. Repeat with a second contextual question, speaker filtering enabled and disabled, a consenting non-enrolled speaker, and an authorized replay. Cancel once during generation and once during playback. Exercise mute, access revocation, default endpoints, tray hide/restore and restart. Record acoustic timing separately from software events.
