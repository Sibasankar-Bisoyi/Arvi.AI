using Arvi.Application.Interfaces;
using Arvi.Infrastructure.Configuration;

namespace Arvi.Infrastructure.Persistence;

internal sealed class DatabasePathProvider
{
    private readonly Func<string> _resolve;

    public DatabasePathProvider(IApplicationPaths paths) : this(() =>
    {
        if (!Path.IsPathFullyQualified(paths.DataDirectory))
            throw new IOException("The local application data directory is unavailable.");

        return Path.Combine(paths.DataDirectory, "Data", "arvi.db");
    }) { }

    private DatabasePathProvider(Func<string> resolve) => _resolve = resolve;

    public static DatabasePathProvider ForDesignTime(string databaseFile)
    {
        var file = Validate(databaseFile);
        var tempDirectory = Path.GetFullPath(Path.GetTempPath());
        var relativePath = Path.GetRelativePath(tempDirectory, file);
        if (Path.IsPathRooted(relativePath) || relativePath == ".." ||
            relativePath.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new IOException("Design-time database commands require an explicit .db file under the system temporary directory.");

        return new DatabasePathProvider(() => file);
    }

    public string Resolve() => Validate(_resolve());

    public string Prepare()
    {
        var file = Resolve();
        CheckFiles(file);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        CheckFiles(file);
        return file;
    }

    public static void CheckFiles(string file)
    {
        foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
        {
            var path = file + suffix;
            LocalStoragePath.RejectReparsePoints(path);

            if (Directory.Exists(path))
                throw new IOException("A database file location refers to a directory.");
        }
    }

    private static string Validate(string file)
    {
        if (!Path.IsPathFullyQualified(file) ||
            file.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Any(segment => segment is ".." or ".") ||
            !string.Equals(Path.GetExtension(file), ".db", StringComparison.OrdinalIgnoreCase))
            throw new IOException("The database path must be an absolute local .db file path.");

        var fullPath = Path.GetFullPath(file);
        var root = Path.GetPathRoot(fullPath)!;
        if (OperatingSystem.IsWindows() &&
            (root.Length != 3 || fullPath[root.Length..].Contains(':') ||
             new DriveInfo(root).DriveType == DriveType.Network ||
             fullPath[root.Length..].Split(Path.DirectorySeparatorChar).Any(segment => segment.EndsWith(' ') || segment.EndsWith('.'))))
            throw new IOException("The database path uses an unsupported Windows location.");

        return fullPath;
    }
}
