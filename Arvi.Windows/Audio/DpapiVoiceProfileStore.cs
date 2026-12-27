using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Arvi.Application.Abstractions.Audio;
using Arvi.Application.Interfaces;

namespace Arvi.Windows.Audio;

[SupportedOSPlatform("windows")]
public sealed class DpapiVoiceProfileStore(IApplicationPaths paths) : IVoiceProfileStore
{
    private static readonly byte[] Purpose = "Arvi.AI/SpeakerVerification/Profile/v1"u8.ToArray();

    public Task<float[]?> LoadAsync(string model, int dimension, CancellationToken token) => Task.Run(() =>
    {
        var path = ProfilePath();
        var info = new FileInfo(path);
        if (!info.Exists) return null;
        if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException("Invalid voice profile path.");
        using var stream = info.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is <= 0 or > 8192) throw new InvalidDataException("Invalid voice profile size.");
        var encrypted = new byte[(int)stream.Length];
        stream.ReadExactly(encrypted);
        token.ThrowIfCancellationRequested();
        var clear = ProtectedData.Unprotect(encrypted, Purpose, DataProtectionScope.CurrentUser);
        try
        {
            token.ThrowIfCancellationRequested();
            var header = Header(model, dimension);
            if (clear.Length != header.Length + dimension * sizeof(float) || !clear.AsSpan().StartsWith(header))
                return null;
            return MemoryMarshal.Cast<byte, float>(clear.AsSpan(header.Length)).ToArray();
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }, token);

    public Task SaveAsync(string model, float[] template, bool replace, CancellationToken token) => Task.Run(() =>
    {
        var header = Header(model, template.Length);
        var clear = new byte[header.Length + template.Length * sizeof(float)];
        byte[] encrypted;
        try
        {
            header.CopyTo(clear, 0);
            MemoryMarshal.AsBytes(template.AsSpan()).CopyTo(clear.AsSpan(header.Length));
            encrypted = ProtectedData.Protect(clear, Purpose, DataProtectionScope.CurrentUser);
        }
        finally { CryptographicOperations.ZeroMemory(clear); }

        token.ThrowIfCancellationRequested();
        var path = ProfilePath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        path = ProfilePath();
        var pending = path + "." + Guid.NewGuid().ToString("N") + ".pending";
        try
        {
            using (var file = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(encrypted);
                file.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(pending, path, overwrite: replace);
        }
        finally { File.Delete(pending); }
    }, token);

    public Task DeleteAsync(CancellationToken token) => Task.Run(() =>
    {
        var path = ProfilePath();
        token.ThrowIfCancellationRequested();
        File.Delete(path);
    }, token);

    private static byte[] Header(string model, int dimension)
    {
        if (model.Length is 0 or > 128 || dimension is <= 0 or > 1024)
            throw new ArgumentException("Unsupported voice profile format.");
        return Encoding.UTF8.GetBytes($"ArviVoiceProfile/1/{dimension}/{model}\n");
    }

    private string ProfilePath()
    {
        if (!Path.IsPathFullyQualified(paths.DataDirectory)) throw new InvalidDataException("Invalid profile root.");
        var folder = Path.Combine(paths.DataDirectory, "Biometrics");
        foreach (var directory in new[] { paths.DataDirectory, folder })
            if (Directory.Exists(directory) && File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("Invalid voice profile directory.");
        return Path.Combine(folder, "primary.dpapi");
    }
}
