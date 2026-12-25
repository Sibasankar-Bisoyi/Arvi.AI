# Stage 2.1 database foundation

Arvi.AI creates a local SQLite database at `%LOCALAPPDATA%\Arvi.AI\Data\arvi.db`. The database includes the Stage 2.1 baseline plus the Stage 2.2 conversation, message, and settings tables. Application version remains 0.1.0.

## Architecture and startup

- Application defines `IDatabaseInitializer` and the provider-neutral initialization result. Domain and Application have no EF Core dependency.
- Infrastructure contains `ArviDbContext`, the SQLite options and connection interceptor, the initializer, migrations, and an internal repository operation helper.
- Desktop registers the database foundation in the existing Generic Host. During startup the initializer schedules database work off the WPF Dispatcher before persisted settings and theme are applied. Desktop diagnostics shows the result and elapsed initialization time. Shutdown requests cancellation and observes the work within the existing shutdown budget.
- Initialization validates the path, creates the Data directory as needed, opens a short-lived context, enables WAL, applies EF migrations, and checks the effective PRAGMAs. Concurrent initialization requests share the successful result. Failed attempts can be retried through the initializer. Repository access remains gated until initialization succeeds.

## Dependencies and effective settings

`Directory.Packages.props` centrally manages package versions. `Microsoft.EntityFrameworkCore.Sqlite` and design-time-only `Microsoft.EntityFrameworkCore.Design` are pinned to **10.0.16**. The repository-local `dotnet-ef` manifest uses **10.0.16**.

| Setting | Default |
| --- | --- |
| Connection mode | `ReadWriteCreate` |
| Pooling | Enabled |
| Cache | Default |
| SQLite command/default timeout | 30 seconds |
| Initializer deadline | 60 seconds, with cooperative cancellation |
| Journal mode | `WAL` |
| Foreign keys | `ON` |
| Busy timeout | 30,000 ms |
| Synchronous | `FULL` |

WAL is persistent database state set by initialization. The connection interceptor reapplies connection-local foreign-key, busy-timeout and synchronous settings on each EF open, including pooled opens. It also checks the connection target before opening.

## Migrations

Run these commands from the repository root in PowerShell. Choose a fresh temporary directory for each verification run.

```powershell
dotnet tool restore
dotnet ef --version
$database = Join-Path ([IO.Path]::GetTempPath()) ("Arvi-Migrations-" + [Guid]::NewGuid() + "\arvi.db")

dotnet ef migrations list --project Arvi.Infrastructure --startup-project Arvi.Infrastructure --context ArviDbContext -- --database $database
dotnet ef database update --project Arvi.Infrastructure --startup-project Arvi.Infrastructure --context ArviDbContext -- --database $database
dotnet ef migrations has-pending-model-changes --project Arvi.Infrastructure --startup-project Arvi.Infrastructure --context ArviDbContext -- --database $database
```

To scaffold a future migration, use the following form after adding the intended entity mappings.

```powershell
dotnet ef migrations add YourMigrationName --project Arvi.Infrastructure --startup-project Arvi.Infrastructure --context ArviDbContext --output-dir Persistence/Migrations -- --database $database
```

The design-time factory requires an explicit absolute temporary `.db` path. Infrastructure also rejects a connection override to a different file. Apply schema changes with migrations. Keep the migration, designer, and model snapshot together in source control.

## Repository conventions

Future Conversation, Message, and UserSettings repository contracts belong in Application. Return materialized domain values or application DTOs. Infrastructure implementations can inject the scoped `DatabaseSession`, which uses the registered `IDbContextFactory<ArviDbContext>`. Each independent operation owns a fresh context. Pass the cancellation token through all calls and use the transaction helper for grouped writes. Save changes explicitly and materialize results before the delegate completes. Keep queries, EF types, and transactions inside Infrastructure. The helper dispatches SQLite work off the UI thread because the provider's async APIs can execute synchronous I/O.

## Tests and security

Run `dotnet test Arvi.AI.slnx` for all tests or pass `--filter FullyQualifiedName~DatabaseFoundationTests` for the SQLite integration suite. Tests use unique temporary profiles and clear the matching connection pools before removing database files and sidecars. They cover creation, migration history, effective PRAGMAs, context disposal, repeated and concurrent initialization, restart reuse, denied directories, lock handling, cancellation, and corrupt-file preservation.

SQLite runs locally without credentials or a database server. Resolved paths reject network locations, traversal, reparse points on the target path or SQLite sidecars, and target overrides. These are path-based checks and have the same concurrent filesystem limits as Stage 1 settings. Standard SQLite does not encrypt files at rest. Use the account's filesystem protections and evaluate encryption separately before storing sensitive data. Future repositories should use LINQ or parameterized SQL for data values. The foundation's SQL consists of constant PRAGMAs and a validated integer timeout.

The initializer never deletes or recreates a failed database. SQLite calls already blocked in native I/O cannot always be interrupted immediately. An abandoned EF migration lock can require operator intervention. Database management now includes backup and migration recovery. See [Database management](DatabaseManagement.md). [EF Core SQLite migration limitations](https://learn.microsoft.com/ef/core/providers/sqlite/limitations)


## Stage 2.2 schema and workflow

- Conversations contain a GUID, title, UTC creation, update and latest-message timestamps, archive and manual-title flags, and the next message sequence. Recent history uses the archive/update/ID index and defaults to pages of 50.
- Messages use the existing provider-neutral ChatMessage record with User, Assistant and System roles and Pending, Completed, Failed and Cancelled statuses. The required conversation foreign key cascades on permanent deletion. The unique conversation/sequence index supports cursor pagination. Message pages default to 50.
- UserSettings stores a key, string value and last UTC update. The application validates and serializes the typed preference snapshot under one key. Selection metadata uses a separate key.

Message insertion allocates the next sequence and updates the conversation in one SQLite transaction. Replaying a message ID with the same conversation, role and content returns the committed message. The Chat workflow commits the user message before invoking the assistant and commits successful replies separately. It captures the original conversation during asynchronous generation. Failed or cancelled assistant attempts leave the user entry and produce no fabricated assistant row. In-progress generation and drafts are session-only.

The settings migration reads the existing JSON using Stage 1 validation. It uses a valid backup when appropriate, retains the files, verifies reads within its transaction, and records completion atomically with the import. Existing SQLite values take precedence. Failed imports can retry, and defaults shown while settings are unavailable do not overwrite stored preferences. JSON configuration files remain legacy inputs only.

SQLite stores local data without encryption at rest. Permanent deletion cascades but does not guarantee forensic erasure. Backup, restore and interrupted migration recovery are provided by the Stage 2.3 management services.

Validation applied `20261225155032_AddInitialDatabaseModules` to both a fresh database and an existing Stage 2.1 database. SQLite query plans used `IX_Conversations_IsArchived_UpdatedAt_Id` for recent conversations and `IX_Messages_ConversationId_SequenceNumber` for message pages. A Release integration sample completed eight concurrent assistant-message writes in 116.3 ms. This is one isolated local sample, not an end-to-end latency target.
