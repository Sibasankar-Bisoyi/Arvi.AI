# Desktop voice model setup

The desktop resolves voice assets from Windows Local Application Data under `Arvi.AI/Models`. The executable directory contains the native runtime and does not determine the model location. Debug, Release, Visual Studio and launches from other working directories use the same Windows-user model root. The fixture environment variables are test inputs. The desktop does not use them.

## Runtime repair

The incident occurred because the Windows-user model directory was absent while the model files existed in workspace fixture directories. Release was launched from the Windows temporary directory and verified all five installed models through the real Settings interface. Its native runtime load probe passed and the wake-word and synthesis buttons were enabled with the existing preferences. Model installation does not restore or create an enrolled speaker profile.

- Installer and documentation: `scripts/Install-LocalVoiceModels.ps1` and this guide.
- Manifest-based diagnostics: `Arvi.AI/Voice/VoiceModelDiagnostics.cs` and the four Sherpa adapter files in `Arvi.AI/Voice`.
- Readiness and Settings wiring: `VoiceAssistantService.cs`, `App.xaml.cs`, `MicrophoneSettingsViewModel.cs` and `MicrophoneSettingsViewModel.Voice.cs`.
- UI: `MicrophoneSettingsView.xaml` and the shared button opacity resource in `ChatStyles.xaml`.
- Verification: `VoiceModelIntegrationTests.cs` covers unavailable files and the opt-in installed Windows-user path. The WPF smoke also checked Light/Dark and two window sizes with consent off in an isolated profile.

From the repository, run `./scripts/Install-LocalVoiceModels.ps1` to copy the existing local fixture model bundles. Alternatively, install the assets from the Stage 5 setup guides into the folders below. The installer preserves existing model folders and does not copy recordings, SQLite data or profiles. The app verifies pinned files at runtime.

| Folder | Models |
|---|---|
| `Voice` | Hey Arvi Zipformer and Silero VAD |
| `SpeechRecognition` | Whisper tiny.en INT8 |
| `SpeechSynthesis` | Kokoro English INT8 and its complete pronunciation data |
| `SpeakerVerification` | CAM++ |

1. Open **Settings → Microphone → Check local voice models**. Inspect the resolved location, required-file results and Sherpa runtime line. Restore the affected official bundle if files are missing or invalid.
2. Choose an available microphone. Authorize access and unmute it explicitly. Use **Test microphone** for the meter, then stop the test. Enable wake-word testing, select **Test wake word** and say “Hey Arvi,” then speak a short command. Stop the test before starting another audio session.
3. Enable speech output and select **Test voice** at a safe volume. Select **Save speech preferences** to reuse the preference in Chat.
4. Speaker verification is optional. A compatible profile requires explicit enrollment under the current Windows user. If enabled, an unavailable or incompatible profile blocks voice mode. Use the speaker Settings controls to save the policy.
5. In Chat, choose an installed local Ollama model. Expand **Voice assistant**, enable voice mode, optionally enable spoken replies, and select **Start listening**. Say “Hey Arvi,” ask a question, and verify the resulting chat turn. Select **Cancel interaction** or **Stop listening** as needed. Restarting the app requires another explicit start.
