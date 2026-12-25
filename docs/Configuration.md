# Configuration

Settings are stored in the local SQLite database under the `application.preferences.v1` key. Version 1 includes General, Appearance, Chat and Logging. A missing optional Logging section receives defaults.

| Section | Default |
| --- | --- |
| General | Launch at startup, minimize to tray, and close to tray are off |
| Appearance | Dark |
| Chat | Enter sends, timestamps off, auto-scroll on |
| Logging | Local files on, Information, 30 days, 10 MiB per file, 60 files |

On first launch with Stage 2.2, the application imports valid legacy `Configuration\settings.json` preferences or its valid backup. The read-only import reuses the Stage 1 path, 1 MiB, JSON depth and validation checks. SQLite records import completion in the same transaction as the preference snapshot and preserves both legacy files. Existing SQLite preference values take precedence. Invalid or unsupported legacy data remains untouched and saving is blocked when preferences cannot be loaded.

Save applies committed preferences. Cancel restores saved values and Reset stages defaults. Theme preview is the exception to commit-only updates. Log severity updates immediately after saving; file enablement and retention changes apply after restart. Windows startup registration requires a supported deployed executable and a deliberate save.
