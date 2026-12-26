using System.Security.Cryptography;
using System.Text.Json;
using Arvi.Infrastructure.Configuration;
using Microsoft.Data.Sqlite;

namespace Arvi.Infrastructure.Persistence.Backup;

internal static class DatabaseFiles
{
    public static void Validate(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal))
            throw new IOException("Choose an absolute local database path.");
        LocalStoragePath.RejectReparsePoints(path);
        DatabasePathProvider.CheckFiles(path);
    }

    public static void AtomicJson<T>(string path, T value)
    {
        LocalStoragePath.RejectReparsePoints(path);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, value);
                stream.Flush(true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    public static T? ReadJson<T>(string path)
    {
        LocalStoragePath.RejectReparsePoints(path);
        using var stream = File.OpenRead(path);
        if (stream.Length > 65536) throw new IOException("Management metadata exceeds its limit.");
        return JsonSerializer.Deserialize<T>(stream, new JsonSerializerOptions { MaxDepth = 16 });
    }

    public static string Hash(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    public static SqliteConnection Open(string path, bool readOnly)
    {
        Validate(path);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWrite,
            Pooling = false, ForeignKeys = true, DefaultTimeout = 5
        }.ToString());
        try { connection.Open(); return connection; }
        catch { connection.Dispose(); throw; }
    }

    public static object? Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 5;
        return command.ExecuteScalar();
    }

    public static string[] Inspect(string path, string[] known, bool full = true)
    {
        using var db = Open(path, true);
        var result = Scalar(db, full ? "PRAGMA integrity_check;" : "PRAGMA quick_check;") as string;
        if (result != "ok") throw new InvalidDataException("Database integrity verification failed.");
        using (var check = db.CreateCommand())
        {
            check.CommandText = "PRAGMA foreign_key_check;";
            using var reader = check.ExecuteReader();
            if (reader.Read()) throw new InvalidDataException("Database relationships failed integrity verification.");
        }
        using var history = db.CreateCommand();
        history.CommandText = "SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId";
        using var rows = history.ExecuteReader();
        var migrations = new List<string>();
        while (rows.Read()) migrations.Add(rows.GetString(0));
        if (migrations.Count == 0 || !migrations.SequenceEqual(known.Take(migrations.Count)))
            throw new InvalidDataException("This database schema is incompatible with this version of Arvi.AI.");
        if (migrations.Count >= 2)
        {
            var required = new Dictionary<string, string[]>
            {
                ["Conversations"] = ["Id", "Title", "CreatedAt", "UpdatedAt", "LastMessageAt", "IsArchived", "IsTitleManuallySet", "NextSequence"],
                ["Messages"] = ["Id", "ConversationId", "Role", "Content", "CreatedAt", "SequenceNumber", "Status"],
                ["UserSettings"] = ["Key", "Value", "UpdatedAtUtc"]
            };
            if (migrations.Any(id => id.EndsWith("_InferenceSettings", StringComparison.Ordinal)))
            {
                required["PromptTemplates"] = ["Id", "Name", "Content", "BuiltIn"];
                required["ModelConfigurations"] = ["Id", "Provider", "Model", "Digest", "DisplayName", "IsDefault",
                    "ContextLength", "Temperature", "TopP", "TopK", "MaxOutputTokens", "RepeatPenalty",
                    "KeepAliveSeconds", "TimeoutSeconds", "Reasoning", "TemplateId", "CreatedUtc", "UpdatedUtc"];
            }
            foreach (var (table, columns) in required)
            {
                using var shape = db.CreateCommand();
                shape.CommandText = $"SELECT * FROM \"{table}\" LIMIT 0";
                using var shapeReader = shape.ExecuteReader();
                var actual = Enumerable.Range(0, shapeReader.FieldCount).Select(shapeReader.GetName).ToArray();
                if (columns.Except(actual, StringComparer.Ordinal).Any())
                    throw new InvalidDataException("The Arvi.AI database schema is incomplete.");
            }
        }
        return migrations.ToArray();
    }

    public static void Snapshot(string source, string destination)
    {
        Validate(source);
        Validate(destination);
        using var input = Open(source, true);
        using var output = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = destination, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false, DefaultTimeout = 5 }.ToString());
        output.Open();
        input.BackupDatabase(output);
        Scalar(output, "PRAGMA journal_mode=DELETE;");
    }
}
