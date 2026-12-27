# Stage 5 Step 3 speech recognition

## Engine decision

The initial adapter uses Sherpa-ONNX 1.13.8 with the English Whisper tiny.en INT8 export and two CPU threads. It reuses the Windows x64 native runtime already used for keyword spotting and VAD. Sherpa offers both offline and streaming recognizers. This adapter uses its offline recognizer for completed commands. Whisper.cpp also supports quantized Whisper models, CPU and optional GPU backends, and .NET integration through Whisper.net with a separate native runtime. The current choice is provisional pending a same-audio benchmark of both engines and a higher-capacity model such as Whisper base.en. [Sherpa models](https://k2-fsa.github.io/sherpa/onnx/pretrained_models/) · [Whisper.cpp](https://github.com/ggml-org/whisper.cpp) · [Whisper.net](https://github.com/sandrohanea/whisper.net)

Sherpa-ONNX uses Apache-2.0. OpenAI releases the Whisper code and model weights under MIT. Retain applicable license notices if redistributing the engine or model. [Sherpa license](https://github.com/k2-fsa/sherpa-onnx/blob/master/LICENSE) · [Whisper release and license](https://github.com/openai/whisper#license)

## Installation and use

Download the official archive during setup and extract the files below into `%LOCALAPPDATA%/Arvi.AI/Models/SpeechRecognition`. The downloaded archive measured SHA-256 `2BD6CF965C8BB3E068EF9FA2191387EE63A9DFA2A4E37582A8109641C20005DD`. The adapter validates exact sizes and SHA-256 digests against the manifest in `SherpaSpeechToTextService`. The files total 103,627,191 bytes. [Official tiny.en archive](https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-whisper-tiny.en.tar.bz2)

- `tiny.en-encoder.int8.onnx`
- `tiny.en-decoder.int8.onnx`
- `tiny.en-tokens.txt`

In Settings, authorize the microphone, enable wake detection, then select **Test speech recognition**. Say “Hey Arvi”, speak a command, and wait for silence. The test displays the recognized text and timing, then ends. Start another test to resume wake detection. Stop, mute, permission changes, and closing Settings cancel the test through its existing microphone lifecycle.

The adapter takes an in-memory, normalized PCM16 segment up to 30 seconds. It serializes native resource use and rejects overlapping requests. Sherpa's synchronous decode runs to completion once entered. Cancellation suppresses delivery and keeps the inference slot occupied until native cleanup is safe. Runtime acquisition, audio files, transcript persistence and Ollama submission are outside this test path.

## Acceptance procedure

Use consented or appropriately licensed audio with reference transcripts. Keep tuning and test speakers separate. Include Indian English speakers at several distances and noise levels, conversational questions, short commands, names, numbers and dates, and software terms. Compare all models on the same audio. Lowercase and normalize punctuation and whitespace, define a consistent number policy, then report substitutions, deletions and insertions divided by reference words across the corpus. Record exact-match commands, empty results, per-clip latency and real-time factor.

During a Windows acceptance run, repeat with Light and Dark themes, cancellation during decode, mute, revocation, endpoint hot-plug, active default-device switching, restart and shutdown. Exercise 100 lifecycles, including cancellation, during a 30-minute run. Record cold and warm timings for 1, 3, 5, 10 and 30 second clips, CPU, memory, frame drops and resource release. With authorized network isolation, repeat recognition while preserving loopback and monitor outbound connections.

The pre-change regression run passed 160 tests with four opt-in tests skipped. VSTest diagnostics reproduced Windows socket error 10013 on loopback in the sandbox. The approved run succeeded with the standard timeout. Representative human accuracy, comparative benchmarks, physical microphone STT acceptance and disconnected-network verification remain open.

The actual model recognized the expected words “weather update” on two passes of a 7.02-second synthetic fixture. Debug timings were 1.03 seconds cold including model load, and 0.41 seconds warm, for real-time factors of approximately 0.15 and 0.06. These measurements describe this single fixture and test host. No corpus WER or memory-soak result is available.
