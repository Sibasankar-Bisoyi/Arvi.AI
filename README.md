# Arvi.AI

Arvi.AI is an offline Windows desktop assistant. Version **0.1.0** includes the Stage 1 desktop foundation and the Stage 2.1 SQLite base schema. Chat uses simulated replies and keeps conversations in memory for the current session.

The desktop uses WPF, C#, CommunityToolkit.Mvvm, the .NET Generic Host, and Serilog. Install a .NET SDK that supports .NET 10 and the Windows Desktop Runtime. Visual Studio is optional.

```powershell
dotnet restore Arvi.AI.slnx
dotnet build Arvi.AI.slnx -c Release
dotnet run --project Arvi.Desktop -c Release
dotnet test Arvi.AI.slnx -c Release
```

Dashboard, Chat, and Settings are implemented. Agents, Memory, and Documents are placeholders. Settings cover appearance, Chat, tray behavior, startup registration, and local diagnostics. Actual inference, document processing, persistent chat storage, and telemetry are outside Stage 1.

- [Architecture](docs/Architecture.md)
- [Database foundation](docs/Database.md)
- [Configuration](docs/Configuration.md)
- [Security review](docs/Security.md)
- [Testing](docs/Testing.md)
- [Performance](docs/Performance.md)
- [Stage 1 validation](docs/Stage1-Validation.md)
