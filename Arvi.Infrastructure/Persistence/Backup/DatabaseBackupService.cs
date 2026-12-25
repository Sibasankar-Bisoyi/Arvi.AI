using System.Diagnostics;
using Arvi.Application.Interfaces;
using Arvi.Infrastructure.Configuration;
using Microsoft.EntityFrameworkCore;

namespace Arvi.Infrastructure.Persistence.Backup;

internal sealed class DatabaseBackupService(DatabasePathProvider paths, IDatabaseOperationCoordinator coordinator,
    DatabaseReadiness readiness, DatabaseManagementHooks hooks, DatabaseOptions options) : IDatabaseBackupService
{
    internal string[] KnownMigrations
    {
        get
        {
            var builder = new DbContextOptionsBuilder<ArviDbContext>();
            SqliteDatabase.Configure(builder, paths.Resolve(), new DatabaseOptions());
            using var db = new ArviDbContext(builder.Options);
            return db.Database.GetMigrations().ToArray();
        }
    }
    public string BackupDirectory => Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(paths.Resolve()))!, "Backups");

    internal void Prepare()
    {
        LocalStoragePath.RejectReparsePoints(BackupDirectory);
        Directory.CreateDirectory(BackupDirectory);
        LocalStoragePath.RejectReparsePoints(BackupDirectory);
    }

    public Task<BackupMetadata> CreateAsync(BackupKind kind, CancellationToken token = default) =>
        Task.Run(async () =>
        {
            using var lease = await coordinator.EnterAsync(true, token);
            readiness.RequireReady();
            return CreateCore(kind, token);
        }, token);

    internal BackupMetadata CreateCore(BackupKind kind, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Prepare();
        var watch = Stopwatch.StartNew();
        var id = Guid.NewGuid();
        var name = $"arvi-{kind}-{DateTimeOffset.UtcNow:yyyyMMddTHHmmssfffZ}-{id:N}.db";
        var target = Path.Combine(BackupDirectory, name);
        var staging = target + ".tmp";
        try
        {
            var source = paths.Resolve();
            var required = new FileInfo(source).Length + (File.Exists(source + "-wal") ? new FileInfo(source + "-wal").Length : 0) + 1048576;
            if (new DriveInfo(Path.GetPathRoot(BackupDirectory)!).AvailableFreeSpace < required)
                throw new IOException("Additional free space is required for the backup.");
            DatabaseFiles.Snapshot(source, staging);
            var migrations = DatabaseFiles.Inspect(staging, KnownMigrations);
            token.ThrowIfCancellationRequested();
            var metadata = new BackupMetadata(id, kind, name, DateTimeOffset.UtcNow, new FileInfo(staging).Length,
                DatabaseFiles.Hash(staging), options.ApplicationVersion,
                migrations, true, watch.Elapsed);
            using (var flush = new FileStream(staging, FileMode.Open, FileAccess.Write, FileShare.None)) flush.Flush(true);
            hooks.BeforeBackupPublication();
            token.ThrowIfCancellationRequested();
            File.Move(staging, target);
            // A database without its final metadata remains an unpublished artifact.
            DatabaseFiles.AtomicJson(target + ".json", metadata);
            return metadata;
        }
        finally { File.Delete(staging); }
    }

    public Task<IReadOnlyList<BackupMetadata>> ListAsync(CancellationToken token = default) => Task.Run(() => ListCore(token), token);

    internal IReadOnlyList<BackupMetadata> ListCore(CancellationToken token)
    {
        Prepare();
        RecoverCatalog(token);
        var list = new List<BackupMetadata>();
        foreach (var entry in Directory.EnumerateFiles(BackupDirectory, "arvi-*.db.json").Take(2000))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var item = DatabaseFiles.ReadJson<BackupMetadata>(entry);
                if (item is null || !item.Verified || !Enum.IsDefined(item.Kind) || item.Id == Guid.Empty ||
                    item.Sha256 is null || item.Sha256.Length != 64 || item.Migrations is null ||
                    string.IsNullOrWhiteSpace(item.Filename) || item.Filename.Length > 180 ||
                    !item.Filename.StartsWith($"arvi-{item.Kind}-", StringComparison.Ordinal) ||
                    Path.GetFileName(item.Filename) != item.Filename || !item.Filename.EndsWith($"-{item.Id:N}.db", StringComparison.Ordinal) ||
                    Path.GetFileName(entry) != item.Filename + ".json")
                    continue;
                var file = Path.Combine(BackupDirectory, item.Filename);
                DatabaseFiles.Validate(file);
                if (new FileInfo(file).Length == item.Size) list.Add(item);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException) { }
        }
        return list.OrderByDescending(item => item.CreatedAtUtc).ToArray();
    }

    private void RecoverCatalog(CancellationToken token)
    {
        var naming = new System.Text.RegularExpressions.Regex(
            @"\Aarvi-(Manual|Automatic|PreMigration|PreRestore|Recovery)-\d{8}T\d{9}Z-([a-f0-9]{32})\.db\z",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant |
            System.Text.RegularExpressions.RegexOptions.NonBacktracking);
        foreach (var file in Directory.EnumerateFiles(BackupDirectory, "arvi-*.db").Take(2000))
        {
            token.ThrowIfCancellationRequested();
            if (File.Exists(file + ".json")) continue;
            var match = naming.Match(Path.GetFileName(file));
            if (!match.Success) continue;
            try
            {
                DatabaseFiles.Validate(file);
                var migrations = DatabaseFiles.Inspect(file, KnownMigrations);
                var entry = new BackupMetadata(Guid.ParseExact(match.Groups[2].Value, "N"),
                    Enum.Parse<BackupKind>(match.Groups[1].Value), Path.GetFileName(file),
                    File.GetLastWriteTimeUtc(file), new FileInfo(file).Length, DatabaseFiles.Hash(file),
                    "Unknown", migrations, true, TimeSpan.Zero);
                DatabaseFiles.AtomicJson(file + ".json", entry);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
            {
                // Invalid or locked orphan files stay unpublished for manual review.
            }
        }
    }
    internal BackupMetadata Resolve(Guid id) => ListCore(CancellationToken.None).SingleOrDefault(item => item.Id == id)
        ?? throw new IOException("The selected managed backup is unavailable.");

    internal string Verify(BackupMetadata metadata)
    {
        var file = Path.Combine(BackupDirectory, metadata.Filename);
        DatabaseFiles.Validate(file);
        if (!string.Equals(DatabaseFiles.Hash(file), metadata.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The backup checksum does not match its catalog entry.");
        DatabaseFiles.Inspect(file, KnownMigrations);
        return file;
    }

    public Task DeleteAsync(Guid id, CancellationToken token = default) => Task.Run(async () =>
    {
        using var lease = await coordinator.EnterAsync(true, token);
        DeleteCore(Resolve(id));
    }, token);

    internal void DeleteCore(BackupMetadata metadata)
    {
        var file = Verify(metadata);
        LocalStoragePath.RejectReparsePoints(file + ".json");
        File.Delete(file);
        File.Delete(file + ".json");
    }
}
