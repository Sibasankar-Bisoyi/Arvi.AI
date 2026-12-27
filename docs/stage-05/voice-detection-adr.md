# ADR: Offline wake-word and VAD runtime

## Decision

Use Sherpa-ONNX keyword spotting with the official bilingual zh-en Zipformer 3M keyword model and Silero VAD, loaded from the local Arvi.AI voice-model directory. The application owns capture, bounded buffering, cancellation and persistence of preferences. Audio is held in memory and is never written by the production detector.

## Rationale

Sherpa-ONNX has a maintained .NET binding and supports keyword spotting and Silero VAD in one local runtime. The selected model archive is Apache-2.0 according to the upstream maintainer. Porcupine was not selected because it requires a vendor access key and its custom wake-word distribution has different licensing constraints. openWakeWord was not selected because the available workflow is Python-oriented and its bundled models do not provide a suitable Hey Arvi model.

References: [Sherpa C# API](https://github.com/k2-fsa/sherpa/blob/master/docs/source/onnx/csharp-api/index.rst), [Sherpa keyword models](https://github.com/k2-fsa/sherpa-onnx/blob/master/docs/source/onnx/kws/pretrained_models/index.rst), [Sherpa license clarification](https://github.com/k2-fsa/sherpa-onnx/issues/3802), [Silero VAD](https://github.com/snakers4/silero-vad), [openWakeWord](https://github.com/dscripka/openWakeWord/blob/main/README.md).

## Boundaries and recovery

The session requires explicit microphone enablement, uses a bounded 300 ms pre-roll, 250 ms minimum speech segment, 800 ms silence timeout, 30 second maximum and one second wake cooldown. Cancellation, mute, device loss, permission failure, model failure and shutdown clear buffers and stop the capture worker. Wake detection does not start automatically and no STT or TTS feature is included in this step.

