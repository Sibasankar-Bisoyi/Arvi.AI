namespace Arvi.Infrastructure.Configuration;

public class AtomicFileWriter
{
    // A replacement can keep the original at a backup or archive path.
    // Pass null when the existing backup must remain untouched.
    public async Task WriteAsync(string destination, ReadOnlyMemory<byte> contents, bool replaceExisting,
                                 string? originalPath, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(destination)!;
        var temporary = Path.Combine(directory, $"settings.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                                                     FileShare.None, 4096, FileOptions.Asynchronous))
            {
                await stream.WriteAsync(contents, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            Commit(temporary, destination, replaceExisting, originalPath, cancellationToken);
        }
        finally
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Best-effort cleanup. Preserve the original save result.
            }
        }
    }

    protected virtual void Commit(string temporary, string destination, bool replaceExisting,
                                  string? originalPath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (replaceExisting)
            File.Replace(temporary, destination, originalPath);
        else
            File.Move(temporary, destination);
    }
}
