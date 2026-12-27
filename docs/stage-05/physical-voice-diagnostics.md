# Physical microphone and wake-word verification

## Findings

The saved Windows profile selected **Headset (Rockerz 255 Pro+)** by endpoint ID, with microphone access enabled, mute off, and wake sensitivity set to High. At the first inventory check Windows reported the headset as not present and the Intel array as the active multimedia default. Rockerz later reappeared, became the multimedia default, and was measured separately. An unavailable named input prevents voice startup. The earlier session had already entered the listening state. Its logs cover capture start and stop only, so the cause of those missed utterances remains unknown.

The Release-code probes explicitly opened each endpoint through the production WASAPI adapter, converter, queue and Sherpa detector. Each probe measured six seconds of ambient input at Medium sensitivity. The program retained aggregate counters only. No prompted human utterances were observed.

| Metric | Intel Smart Sound microphone array | Rockerz 255 Pro+ headset |
| --- | ---: | ---: |
| Windows mix format | 48,000 Hz, stereo, 32-bit IEEE float | 16,000 Hz, mono, 32-bit IEEE float |
| WASAPI callbacks, including empty callbacks | 599 | 736 |
| Input bytes | 2,300,160 | 384,000 |
| 20 ms PCM16 mono 16 kHz frames produced / consumed | 299 / 299 | 300 / 300 |
| Frames passed to Sherpa / completed native decodes | 298 / 18 | 300 / 18 |
| Dropped input packets / PCM frames / observed sequence gaps | 0 / 0 / 0 | 0 / 0 / 0 |
| Pending input packets / PCM frames at shutdown | 0 / 0 | 0 / 0 |
| Capture RMS / maximum peak, percent of full scale | 0.0657% / 0.6622% | 0.3399% / 8.4015% |
| Frames below 0.1% RMS | 289 / 299 (96.7%) | 276 / 300 (92.0%) |
| Wake detections / VAD speech segments / STT / chat | 0 / 0 / 0 / 0 | 0 / 0 / 0 / 0 |

The Intel run counted one frame at the capture reader during cancellation before the detector consumed it. The gap counter represents discontinuities observed from software queue sequences. NAudio's `DataAvailable` API in the installed version exposes the byte count and payload. Driver discontinuity flags and device positions fall outside these measurements. [NAudio 2.3.0 capture implementation](https://raw.githubusercontent.com/naudio/NAudio/v2.3.0/NAudio.Wasapi/WasapiCapture.cs)

The original normalized fixtures hand 640-byte PCM16 frames directly to the detector session. Physical input traverses WASAPI callbacks, a bounded native queue, float-to-PCM16 conversion, another bounded queue, and a single reader before the detector. The Intel path additionally downmixes and resamples. Rockerz starts at the required sample rate and channel count. Sherpa receives each signed PCM16 sample divided by 32,768, in the expected range of −1 to just below +1. The real-model suite also routes a known fixture through both measured native formats to exercise the conversion before inference. Those fixture runs exercise software behavior with a known signal.

## Wake model

The installed model files under `%LOCALAPPDATA%\Arvi.AI\Models\Voice` matched their pinned SHA-256 values. The Zipformer 3M 2025-12-20 setup uses chunk-16 INT8 encoder and joiner files, a chunk-16 float decoder and the verified `tokens.txt`. The managed binding defaults to 16,000 Hz, 80 Mel bins, four active paths, one trailing blank and a boost score of 1.0. The native result exposed by the managed binding contains the detected keyword label. A per-utterance detection confidence is unavailable through this binding. [Sherpa model documentation](https://k2-fsa.github.io/sherpa/onnx/kws/pretrained_models/index.html)

The app passes two lines in memory as its keyword configuration. The first sequence maps to vocabulary IDs `36 32 4 56 67 40` and the second to `36 32 4 56 67 41`. The release lexicon lists `HEY HH EY1` and has no exact `ARVI` entry. The pronunciation of the name is defined by the app's phoneme alternatives. [Sherpa keyword configuration](https://k2-fsa.github.io/sherpa/onnx/kws/index.html#keywords-file)

```text
HH EY1 AA1 R V IY0 @HEY_ARVI
HH EY1 AA1 R V IY1 @HEY_ARVI
```

Low, Medium and High load thresholds of 0.40, 0.25 and 0.15, respectively. There are no per-keyword overrides. A sensitivity edit stops production listening. The next explicit start loads the new preference and opens a detector with that threshold. Each 20 ms frame feeds the online stream, and every successful readiness check runs a native decode and reads the result. The detector resets after a match and on audio discontinuity. Prior synthetic comparisons detected two of three positive clips on Low and three of three on Medium and High. The similar-sounding negative triggered at all three settings, and the unrelated negative triggered at none. That is evidence against lowering thresholds on the basis of the original symptom.

## Changes

- Fixed the indefinite wait for PCM frames during wake listening. The session now closes after three seconds without another frame and identifies whether WASAPI supplied bytes or audio stopped before the detector. A stalled capture also clears the live level reading.
- Added **Voice diagnostics** in Chat and Microphone Settings. It shows the selected input and native format, capture state, callbacks, byte and frame counts, queue depths, drops, gaps, current and session levels, the silent-frame share, wake readiness, sensitivity, native inferences, detections, speech boundaries, transcription requests, chat submission attempts, and the last sanitized error. Capture counts are for the current or last capture. Chat pipeline counts accumulate from **Start listening** until **Stop listening**. Chat refreshes at 4 Hz while its diagnostics are expanded, and the existing Settings meter refreshes tests at 10 Hz.
- Added **Test speech recognition directly** using the existing capture, VAD and Whisper services. It waits up to five seconds for speech, collects up to ten seconds once speech is confirmed, and stops capture before verification and transcription. Both Settings transcription tests enforce app microphone permission, mute and the saved production speaker policy. **Stop speech recognition** cancels the test. Recognized text stays in the Settings view until a new test or leaving Settings. Audio stays in memory, and the result is displayed locally.
- The physical probes established delivery to Sherpa on both devices with the pinned model and its existing pronunciations and thresholds. Human wake accuracy remains open.

### Files changed

| Area | Files |
| --- | --- |
| Capture and metrics | `Arvi.Windows/Audio/MicrophoneCaptureService.cs`, `Arvi.Windows/Audio/NAudioDeviceService.cs`, `Arvi.Domain/Audio/AudioModels.cs` |
| Pipeline and model | `Arvi.Application/Services/Voice/VoiceDetectionSession.cs`, `VoiceAssistantService.cs`, `VoicePipelineDiagnostics.cs`, `SpeakerVerificationService.cs`, `Arvi.Application/Abstractions/Audio/VoiceContracts.cs`, `Arvi.AI/Voice/SherpaVoiceDetectionModels.cs` |
| WPF | `Arvi.Desktop/ViewModels/ChatViewModel.VoiceAssistant.cs`, `MicrophoneSettingsViewModel.cs`, `MicrophoneSettingsViewModel.Voice.cs`, `MicrophoneSettingsViewModel.Speaker.cs`, `VoiceDiagnosticsDisplay.cs`, `Arvi.Desktop/Views/ChatView.xaml`, `ChatView.xaml.cs`, `MicrophoneSettingsView.xaml` |
| Verification | `tests/Arvi.Chat.Tests/Audio/AudioInfrastructureTests.cs`, `tests/Arvi.Chat.Tests/Voice/VoiceDetectionTests.cs`, `VoiceModelIntegrationTests.cs`, this report |

## Verification results

| Check | Result |
| --- | --- |
| Debug and Release builds | Both succeeded with zero warnings and errors. |
| Regression suites | 188 passed in Debug and 188 passed in Release, with zero failures. |
| Release opt-ins | 12 passed. The runs covered the installed assets, both measured native audio format conversions, real wake/VAD, Whisper, CAM++, Kokoro, zero-volume WASAPI and cloud-disabled loopback Ollama. |
| Release WPF with physical Rockerz capture | Chat showed 8,732 produced, consumed and processed PCM frames and 545 native decode calls at High, with zero drops or sequence gaps. Its snapshot captured a 4.57% session peak and 99.4% frames below 0.1% RMS. A restart showed a 4.45% live peak. The Settings meter was present, and the direct test processed physical PCM frames with zero wake frames and ended on cancellation. Explicit Chat stop/restart completed. Live inferences were observed after opening the detector at both Medium and High, and the saved preference was restored to High. |
| Direct speech with real VAD and Whisper | The command-only portion of the existing synthetic fixture produced one 3.10-second segment and the expected words, with one STT request, zero wake frames and zero chat submissions. Direct mode consumes the first complete utterance, so the in-memory fixture input began after its separately spoken wake phrase and pause. |
| Release WPF with a known synthetic fixture | Two full turns completed through wake, VAD, Whisper, dedicated Ollama, Kokoro and zero-volume WASAPI. One conversation held four ordered persisted messages. Six playback requests completed, the app rearmed, and explicit stop ended the session. |

Aggregate probe output, Release WPF observations and test reports are under `artifacts/physical-voice`. The WPF fixture used an isolated profile. The Windows user profile supplied the real-device settings and installed models for the physical runs. The earlier sandboxed regression attempt could not connect VSTest to its local test hosts. The final runs completed with local loopback access.

## Manual acceptance

1. Start `Arvi.Desktop\bin\Release\net10.0-windows\Arvi.Desktop.exe` on the Windows desktop. Open **Settings → Microphone**, select the Intel array by name, enable access, unmute, and expand **Voice diagnostics**. With **Test microphone** running, speak normally and verify that the input meter responds and the callback, byte, produced and consumed counters advance. Stop the microphone test.
2. Select **Test speech recognition directly**. After “Speak now, then pause,” say a short test sentence and pause. Inspect the recognized text locally. Confirm speech start and end and one STT request. Repeat and press **Stop speech recognition** mid-test. Check that capture stops. Do not copy the recognized text into the trial record.
3. In Settings, select **Medium** wake sensitivity. In Chat, choose a local Ollama model, expand **Voice assistant** and **Voice diagnostics**, enable voice mode and spoken replies, then select **Start listening**. At a safe output volume, say “Hey Arvi” with your usual pronunciation. After the speech prompt, ask a short question and pause. Observe the detection, VAD, STT and chat counts, the streamed reply, and audible playback.
4. After the app returns to wake listening, ask a second question that depends on the first answer. Check that the next capture stays off during processing and playback, and confirm **Stop listening** followed by another explicit **Start listening**.
5. Make three quiet-room wake attempts per condition at each sensitivity. Use normal, faster and slower speech and typical Indian English pronunciation where available. Test the Intel array at roughly 25 cm and 1 m and Rockerz in its normal wearing position and slightly farther from the mouth. Stop between setting changes, select **High**, and restart explicitly. Confirm the new sensitivity appears beside the ready detector. Record endpoint, distance, sensitivity, speaking condition, attempts, detections, VAD/STT outcomes, chat and playback outcomes, and aggregate levels and counts.
6. For a missed wake, check whether incoming bytes, consumed frames and inference counts still advance. Repeat the direct test on that endpoint. This distinguishes a wake miss with working STT from a capture or speech-processing failure. Leave a stopped session at the end of the trial.

**Acceptance is blocked on a hands-on human session.** The participant could not access the Release window. Human wake detection, pronunciation coverage, physical STT accuracy, and audible replies remain open. Work stayed within Stage 5.
