using Arvi.Application.Interfaces;
using Arvi.Infrastructure.Configuration;

namespace Arvi.Infrastructure.Persistence.Maintenance;

internal sealed class DatabaseOperationCoordinator(DatabasePathProvider paths) : IDatabaseOperationCoordinator
{
    public async ValueTask<IDisposable> EnterAsync(bool exclusive, CancellationToken token = default)
    {
        var path = paths.Resolve() + ".maintenance";
        LocalStoragePath.RejectReparsePoints(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // All cooperating processes hold shared file handles for the whole connection lifetime.
        if (!File.Exists(path))
        {
            try { using var create = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite); }
            catch (IOException) when (File.Exists(path)) { }
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        while (true)
        {
            timeout.Token.ThrowIfCancellationRequested();
            LocalStoragePath.RejectReparsePoints(path);
            try
            {
                return new FileStream(path, FileMode.Open, exclusive ? FileAccess.ReadWrite : FileAccess.Read,
                    exclusive ? FileShare.None : FileShare.Read);
            }
            catch (IOException) { await Task.Delay(50, timeout.Token).ConfigureAwait(false); }
        }
    }
}
