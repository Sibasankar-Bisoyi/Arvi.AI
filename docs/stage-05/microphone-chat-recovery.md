# Chat voice microphone recovery

## Findings

The Windows-user settings database was read without modifying the profile. Microphone access was on, mute was off, and the app was configured for the named Rockerz 255 Pro+ headset. Wake testing, Chat voice mode and spoken replies were enabled. Speaker verification was off.

| Capture endpoint | Windows state during inspection | Multimedia default |
|---|---|---|
| Headset (Rockerz 255 Pro+) `{0.0.1.00000000}.{435c87f7-b1bf-4a7a-8f08-aacca3be8f47}` | Active and explicitly saved | Yes |
| Microphone Array (Intel Smart Sound) `{0.0.1.00000000}.{069ea79d-e997-470b-884d-c07cb8057b52}` | Active | No |
| Realtek microphone endpoints | One not present and one unplugged | No |
| Realtek stereo mix endpoints | One not present and one disabled | No |

Chat subscribed to the general endpoint inventory change event and cancelled its whole session on every notification. Windows sends this event for property updates and unrelated endpoints as well as actual device changes. That cancellation path emitted “Voice listening stopped. Start explicitly to resume.” The notification path explains that status without requiring loss of the configured microphone. The exact Windows notification associated with the user's earlier run was not recorded. The earlier unavailable message is distinct and is consistent with a named Bluetooth endpoint being disconnected at the time.

## Repair

The capture service continues checking the actual endpoint while it owns the microphone. Chat resolves the saved endpoint before allowing startup and checks it again before opening or rearming. A named selection stays named when the Windows default changes. If the selection follows Windows default, a change to the resolved default ends the voice run with a restart message. A disconnected named endpoint never falls back to another input. Capture failures identify permission denial, an unavailable device, an exclusive-use conflict or an initialization failure. The voice state distinguishes synthesis from playback. Changes are in `VoiceAssistantService.cs`, `MicrophoneCaptureService.cs`, `ChatViewModel.VoiceAssistant.cs` and `VoiceModelIntegrationTests.cs`.

## Manual acceptance

1. Restart the current desktop on the rebuilt Release binary. In **Settings → Microphone**, refresh the device list and select the intended input by name or explicitly choose the Windows default. Confirm consent is on and mute is off.
2. Open **Test microphone**, speak into the intended device, confirm the meter moves, then stop the test. Run and stop **Test wake word** separately.
3. In **Chat**, select an installed Ollama model, enable voice mode and select **Start listening**. Wait for **Listening for Hey Arvi** before speaking. Say “Hey Arvi,” then a short question. Observe transcription, streaming text, synthesis and audible output at an authorized volume. Wait for wake listening to return. Test **Stop listening** and an explicit restart.
4. With the headset selected by name, disconnect it and verify the error without an automatic switch to the Intel microphone. Reconnect it and start again. Repeat with Windows default selected and change the Windows Multimedia default. Confirm a restart is required after a real default change.

Physical speech, Bluetooth disconnection and audible playback require hands-on verification. A synthetic WPF fixture can verify the production chat and real model path without opening a physical microphone.

## Verification

Debug and Release built with zero warnings and errors. Each regression run passed 189 tests, with zero failed and four opt-ins skipped. Both Ollama and both voice opt-ins passed separately. The isolated Release WPF fixture completed two production chat turns and verified four ordered SQLite messages, six muted playback requests, rearming and explicit stop. The fixture used synthetic microphone input. A separate WPF smoke verified consent denial, Light/Dark and hide/restore. The final regression rerun also passed capture cleanup after default endpoint loss. The existing desktop process was left running, so restart it to load the fix.
