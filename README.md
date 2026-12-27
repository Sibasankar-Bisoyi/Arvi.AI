# Arvi.AI

Arvi.AI is an offline Windows desktop assistant. Version **0.1.0** includes the Stage 1 desktop foundation and Stage 2 local SQLite persistence and database management. Chat streams replies from local Ollama and restores conversation history across restarts.

The desktop uses WPF, C#, CommunityToolkit.Mvvm, the .NET Generic Host, and Serilog. Install a .NET SDK that supports .NET 10 and the Windows Desktop Runtime. Visual Studio is optional.

See the [complete Windows setup guide](SETUP.md) for prerequisites, local model downloads, build instructions, and first-run checks.

```powershell
dotnet restore Arvi.AI.slnx
dotnet build Arvi.AI.slnx -c Release
dotnet run --project Arvi.Desktop -c Release
dotnet test Arvi.AI.slnx -c Release
```

Dashboard, Chat, and Settings are implemented. Agents, Memory, and Documents are placeholders. Settings cover appearance, Chat, tray behavior, startup registration, and local diagnostics. Start Ollama and select an installed local model in Chat to generate replies.

- [Architecture](docs/Architecture.md)
- [Database foundation](docs/Database.md)
- [Database management](docs/DatabaseManagement.md)
- [Final Stage 2 validation](docs/Stage2-Validation.md)
- [Configuration](docs/Configuration.md)
- [Security review](docs/Security.md)
- [Testing](docs/Testing.md)
- [Performance](docs/Performance.md)
- [Stage 1 validation](docs/Stage1-Validation.md)
- [Local Ollama integration](docs/stage-03/csharp-integration/csharp-integration.md)
- [Inference management and Stage 3 verification](docs/stage-03/stage-03-final-report.md)
