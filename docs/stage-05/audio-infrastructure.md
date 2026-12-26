# Stage 5 microphone infrastructure

Domain defines audio metadata and frame ownership. Application defines the capture and device contracts and stores a validated microphone preference in the existing SQLite user settings. Arvi.Windows uses WASAPI shared mode and NAudio's WDL sinc resampler. The Settings page operates one capture service and consumes test audio solely to drive a peak meter.

Windows exposes capture endpoints by their stable IDs. The default option follows the Windows multimedia recording endpoint on each explicit start. An unavailable saved endpoint remains selected. Removing the active endpoint or changing the Windows default during a default-device test ends the session. The next explicit test resolves the current choice.

The WASAPI callback copies the valid packet bytes into a queue of at most 16 packets, capped at 256 KiB per packet. The worker decodes and downmixes native PCM16/24/32 or float32, resamples when needed, and publishes signed little-endian PCM16 mono at 16 kHz. Default frames are 20 ms, 320 samples and 640 bytes. The normalized queue retains at most 50 frames by default. Both queues drop the oldest item under pressure. A sequence gap or a discontinuity flag identifies missing audio. A raw gap also resets incomplete frame and resampler state. The consumer owns each delivered frame through its read-only memory. The service clears queued input and output when a session ends. Consumers should discard any copies they retained after stopping.

Access defaults off. Saved permission or unmuting never starts capture. Microphone testing stops when leaving or hiding its Settings view, muting, revoking access, changing the selection, or shutting down. The diagnostic summary includes state and queue counters. SQLite stores microphone preferences. Audio samples stay in memory within the local test path. Diagnostic output contains only state and queue counters.

## Manual verification

1. Open Settings > Microphone. Confirm that a fresh profile has access off and cannot start a test. Turn access on and confirm the microphone still reads inactive.
2. Select **Default system microphone**, choose **Test microphone**, and speak. Check the input meter. Choose **Stop microphone test** and confirm the meter drops to zero.
3. Start another test and mute it, then unmute. Confirm that unmuting leaves it inactive. Repeat with access revocation, a selection change, closing the app, and hiding the Settings window to the tray.
4. Connect a USB or Bluetooth microphone. Check that it appears, select it by name, and test it. Disconnect it during capture and check that the saved choice remains unavailable. Reconnect it and explicitly start a fresh test. With the default option selected, change the Windows default during capture and verify that it stops.
5. In Windows Settings > Privacy & security > Microphone, disable desktop-app access on a test machine. Retest and confirm a clear permission or device status with no active capture. Restore the previous Windows permission afterward.
6. Restart Arvi.AI and confirm that permission, mute and endpoint preferences restore without activating the microphone. Repeat the UI checks with Light and Dark.
