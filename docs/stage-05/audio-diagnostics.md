# Stage 5.7.1 audio diagnostics

## Using Audio Diagnostics

Open **Settings → Microphone → Audio Diagnostics**. Select the intended endpoint, enable microphone access, and unmute it. Stop any active Chat voice session or Settings audio test. Start recording explicitly, speak, and select **Stop recording**, or wait for the 30-second cap. The recording status stays visible with the section collapsed.

- **Play original audio** uses the captured WASAPI mix format. **Play normalized audio** uses the 16 kHz mono PCM16 stream at the speech wrappers. Both use the Windows default playback endpoint and the same preview gain.
- **Test wake-word detection** opens a fresh Sherpa stream with the current sensitivity. Detection timestamps mark when Sherpa returned the keyword. They do not estimate acoustic onset. **Test VAD** shows the bounded speech segments and signal levels, including retained pre-roll.
- **Test speech recognition** sends the contiguous normalized audio to Whisper independently of KWS and VAD. With saved speaker filtering enabled, the application verifies each contiguous span first. The recording diagnostic creates no chat turn. Timestamp ranges identify span or segment boundaries. The installed bindings used here expose no confidence score for these replay results.
- **Cancel operation** stops playback or a replay test. **Delete recording** clears both byte buffers and the displayed results. Starting a new recording replaces the previous one.

Replay runs as fast as the local model can accept frames. Its timestamps come from the recorded PCM frame sequence and its processing time comes from the wall clock. Gaps trigger the wrappers' normal reset or span boundary. Native packet loss may have an unknown duration.

## Engineering findings

| Boundary | Finding |
| --- | --- |
| WASAPI callback | The adapter identifies Float32 from the format encoding, validates block alignment and forwards `BytesRecorded`. Capture copies just that byte range before NAudio can reuse its buffer. Named endpoints retain their identity. See [NAudioDeviceService.cs](../../Arvi.Windows/Audio/NAudioDeviceService.cs#L129) and [MicrophoneCaptureService.cs](../../Arvi.Windows/Audio/MicrophoneCaptureService.cs#L488). |
| PCM conversion | The converter retains fragmented native samples, clamps finite input values, averages channels, resamples when needed, and rounds once to PCM16. KWS, VAD and Whisper divide PCM16 by 32,768 once at each model boundary. A 25%-amplitude Float32 sine in 137-byte fragments returned 25.0000% peak and 17.6776% RMS in 50 frames. See [AudioFormatConverter.cs](../../Arvi.Windows/Audio/AudioFormatConverter.cs#L39), [SherpaVoiceDetectionModels.cs](../../Arvi.AI/Voice/SherpaVoiceDetectionModels.cs#L138), and [SherpaSpeechToTextService.cs](../../Arvi.AI/Voice/SherpaSpeechToTextService.cs#L64). |
| Queues and coverage | The native recording taps before the bounded raw queue. The normalized recording uses the capture session's only PCM consumer and preserves frame order, sequence numbers and discontinuity markers. The raw and normalized durations can differ due to drops, buffering and partial frames at stop. Gap counts cover software discontinuities, since the NAudio callback used here exposes payload and byte count without native packet flags. See [BoundedAudioBuffer.cs](../../Arvi.Windows/Audio/BoundedAudioBuffer.cs#L15) and [MicrophoneCaptureService.cs](../../Arvi.Windows/Audio/MicrophoneCaptureService.cs#L82). |
| Wake-to-VAD handoff | After wake, the existing pipeline retains at most ten frames (200 ms) as segment pre-roll and marks them non-speech. Silero first receives the next frame. A command contained inside the wake lookback cannot establish VAD onset. Silero receives 512-sample windows at 16 kHz. The app only counts a speech start after 13 VAD-positive 20 ms frames. A controlled clock reproduced the reported 301-frame difference with 251 frames sent to VAD, 50 skipped during cooldown, and zero starts or faults. It also reproduced zero starts with 12 positive frames. This establishes possible integration failure modes. The cause of the human recording remains open. See [VoiceDetectionSession.cs](../../Arvi.Application/Services/Voice/VoiceDetectionSession.cs#L171), [SpeechSegmenter.cs](../../Arvi.Application/Services/Voice/SpeechSegmenter.cs#L8), and [SherpaVoiceDetectionModels.cs](../../Arvi.AI/Voice/SherpaVoiceDetectionModels.cs#L187). |
| Level snapshots | The capture-wide peak is a running maximum, so 15.54% can persist across snapshots while cumulative RMS changes. Recorded RMS and peak are reported relative to full scale. The diagnostics count samples at or above the positive rail or at or below the negative rail, invalid Float32 values, and complete 20 ms windows below 0.1% RMS. Segment metrics describe the normalized audio actually retained for each VAD segment. See [MicrophoneCaptureService.cs](../../Arvi.Windows/Audio/MicrophoneCaptureService.cs#L437) and [AudioDiagnosticReplay.cs](../../Arvi.Application/Services/Voice/AudioDiagnosticReplay.cs#L114). |

### Keyword configuration

Sherpa-ONNX 1.13.8 opens the pinned Zipformer chunk-16 encoder, decoder and joiner with the verified vocabulary. The application supplies the following UTF-8 text in memory. The installed vocabulary maps it to `36 32 4 56 67 40` and `36 32 4 56 67 41`. Low, Medium and High respectively use 0.40, 0.25 and 0.15. The binding default boost score is 1.0. Arvi explicitly resets after an accepted match or an input gap. See [SherpaVoiceDetectionModels.cs](../../Arvi.AI/Voice/SherpaVoiceDetectionModels.cs#L12).

```text
HH EY1 AA1 R V IY0 @HEY_ARVI
HH EY1 AA1 R V IY1 @HEY_ARVI
```

The upstream issue describes loss of encoder context when an automatic trailing-blank reset lands near keyword onset. The linked PR was open when checked and proposes preserving encoder state for that internal reset. The local sweep uses High sensitivity, the existing synthetic phrase, fresh production wrappers, continuous 20 ms frames and 0–3.2 seconds of added silence in 50 ms steps. [Issue #3990](https://github.com/k2-fsa/sherpa-onnx/issues/3990) · [PR #3994](https://github.com/k2-fsa/sherpa-onnx/pull/3994)

The installed build detected **57 of 65** trials. Misses occurred with **1,300–1,450 ms** and **2,900–3,050 ms** of added silence, in 50 ms increments. The two clusters are exactly 1,600 ms apart. This reproduces a timing-dependent miss in the installed pipeline that matches the reported reset period. The experiment did not inspect native reset events and cannot attribute the user's particular human misses to that mechanism. The fixture's own lead-in remains part of the input.

## Privacy and resource limits

Recordings require the explicit Start command and the existing app and Windows microphone permissions. Capture, playback and tests use the existing ownership checks. The current native and PCM buffers are bounded to 30 seconds. They are cleared on delete, replacement, a microphone preference change, minimizing the window, or leaving the settings view. Diagnostic processing remains local and provides no export control. Raw audio and replay transcript text stay out of logs, SQLite and backups. The endpoint follows the explicit app selection. The opted-in **Windows default** input is resolved at start.

The buffer profile retained 2.88 MB of payload at 16 kHz mono Float32, 12.48 MB at 48 kHz stereo Float32 and 185.28 MB at the maximum accepted 192 kHz eight-channel Float32 format. The temporary profile used generated zero buffers, checked the 30-second length cap, then disposed and collected each recording. Managed memory returned within 18 KB of baseline. This measures the recording buffers, apart from model allocations and WPF process memory.

## Changed files

| Area | Files |
| --- | --- |
| Recording and replay | `Arvi.Application/Abstractions/Audio/AudioDiagnosticRecording.cs`, `Arvi.Application/Services/Voice/AudioDiagnosticReplay.cs` |
| Windows audio | `Arvi.Windows/Audio/MicrophoneCaptureService.cs`, `Arvi.Windows/Audio/NAudioSpeechPlayback.cs` |
| Settings | `Arvi.Desktop/ViewModels/MicrophoneSettingsViewModel.AudioDiagnostics.cs`, `MicrophoneSettingsViewModel.cs`, `MicrophoneSettingsViewModel.Speaker.cs`, `MicrophoneSettingsViewModel.SpeechOutput.cs`, `Arvi.Desktop/Views/MicrophoneSettingsView.xaml`, `MicrophoneSettingsView.xaml.cs` |
| Verification | `tests/Arvi.Chat.Tests/Audio/AudioInfrastructureTests.cs`, `tests/Arvi.Chat.Tests/Voice/VoiceModelIntegrationTests.cs`, `SpeechSynthesisTests.cs`, and this report |

## Verification

Debug and Release each built with zero warnings and errors and passed all 191 regular tests. Six Release opt-ins passed, including independent wake, Silero and Whisper replay, the offset sweep, and original Float32 and normalized PCM16 WASAPI output using zero-valued samples. The Release WPF smoke check loaded Audio Diagnostics with capture permission off, verified that its audio controls were disabled, and switched between Light and Dark at two window sizes. It opened no capture endpoint. Verification logs and the buffer profile are under `artifacts/stage571`. The controlled timing and synthetic sine audit output is in `artifacts/voice-phase1/probe.txt`. Human capture and audible playback require the manual test.

## Manual Windows test

Perform these checks with consenting speakers and a comfortable playback volume. Record endpoint, sensitivity, added silence, speaking condition, wake detections, VAD boundaries, STT outcome and aggregate signal levels. Keep audio and transcript contents in the app unless separate consent is obtained.

1. **Capture and playback.** Select the Intel array by name. Capture five seconds of quiet followed by “Hey Arvi” and “The weather is clear today.” Pause and stop. Play original and normalized audio and compare intelligibility and levels. Run all three model replays on the same recording. Repeat on Rockerz. Try Stop, Delete, mute, navigation away and minimizing in separate short trials. Let one recording reach its cap.
2. **Wake.** Make 50 attempts per microphone, 25 each at Medium and High. At each sensitivity make five attempts in each condition: ordinary pace, fast pace, slow pace, farther from the mic, and quiet speech. Use the participant’s usual pronunciation. Include lead-ins near 1.4 and 3.0 seconds, plus trials well outside those intervals. Record the planned timing for each miss. Replay the same in-memory captures at both settings before deleting them.
3. **Direct speech.** Test 30 sentences total, 15 per microphone. Include five short requests, five requests containing local names or numbers, and five longer sentences with a natural pause. Log whether a valid VAD segment appears and whether Whisper recognized the requested words.
4. **Full conversations.** Run 20 two-turn conversations, ten per microphone, using the existing Chat voice path and local Ollama. For a baseline, wait for the wake acknowledgement before asking a question. Separately try an immediate command, a command beginning after five seconds, and wake with no command. Record wake, VAD, STT, Chat and audible playback outcomes, plus rearm and explicit stop.
5. **False accepts.** Run the existing wake test for two hours total, one hour per microphone at High. Split each hour into 15-minute intervals of room quiet, ordinary speech, similar-sounding phrases, and typical background noise. Omit the exact wake phrase during these intervals. Count false accepts and time actually spent wake-listening. Stop the session at the end.

The next step is to collect those results before selecting a microphone, threshold, model reset workaround or dependency change.
