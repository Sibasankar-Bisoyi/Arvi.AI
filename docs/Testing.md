# Testing

The existing MSTest project is under `tests/Arvi.Chat.Tests`. It covers conversation and reply operations, configuration failure injection and recovery, theme replacement and resources, startup registration with a mocked registry, named-pipe activation, and local logs. WPF-specific resource tests run in STA. Temporary profiles keep real preferences, conversations, and logs out of automation.

```powershell
dotnet restore Arvi.AI.slnx --force -p:NuGetAudit=true -p:NuGetAuditMode=all
dotnet test Arvi.AI.slnx -c Debug
dotnet test Arvi.AI.slnx -c Release
```

Use `--artifacts-path` with a temporary absolute directory if a running app has locked the ordinary build output. Use a test profile for startup recovery, log cleanup, and fault injection. Mock registry writes. Avoid memory dumps containing private data.

For manual validation, visit all modules, exercise keyboard and mouse navigation in a Diagnostics dropdown and both scrollbar orientations, and resize down to the shell minimum. Repeat in Dark, Light, and System. On supported displays verify title-bar dragging, double-click, edge resizing, work area, monitor disconnect, and DPI scaling. Test tray actions, deployed startup registration, Windows sign-in, visible and hidden shutdown, clipboard actions, and dialogs. Record the exact operations performed.

For endurance, run an isolated Release session for at least 15 minutes on Dashboard and again in the tray. Record process working set, private bytes, cumulative CPU, threads, handles, and log bytes at start and finish. Close the instance normally after each measurement.

Database management integration tests cover populated backup/restore, WAL, integrity, retention, catalog reconstruction, corruption, denied directories, cross-process exclusion and injected durable-boundary failures. All files are under unique temporary profiles. UI smoke testing requires a separate profile to avoid replacing real user data. See [Stage 2 validation](Stage2-Validation.md).
