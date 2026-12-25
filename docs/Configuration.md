# Configuration

Settings are stored at `%LOCALAPPDATA%\Arvi.AI\Configuration\settings.json`. Version 1 includes General, Appearance, Chat and Logging. A missing optional Logging section receives defaults.

| Section | Default |
| --- | --- |
| General | Launch at startup, minimize to tray, and close to tray are off |
| Appearance | Dark |
| Chat | Enter sends, timestamps off, auto-scroll on |
| Logging | Local files on, Information, 30 days, 10 MiB per file, 60 files |

Settings reads are limited to 1 MiB and JSON depth 24. The service validates values before persistence, flushes a temporary file in the same directory, and atomically replaces the primary file. It retains the previous valid configuration in `settings.json.bak`. Invalid configurations can be archived and recovered from the backup. Unsupported newer or oversized configurations are preserved.

Save applies committed preferences. Cancel restores saved values and Reset stages defaults. Theme preview is the exception to commit-only updates. Log severity updates immediately after saving; file enablement and retention changes apply after restart. Windows startup registration requires a supported deployed executable and a deliberate save.
