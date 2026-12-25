using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security;
using Arvi.Application.Interfaces;

namespace Arvi.Desktop.Services;

public interface IDataFolderService
{
    bool TryOpen();
}

public sealed class DataFolderService(IApplicationPaths paths) : IDataFolderService
{
    public bool TryOpen()
    {
        try
        {
            if (!Path.IsPathFullyQualified(paths.DataDirectory))
                return false;

            Directory.CreateDirectory(paths.DataDirectory);
            using var folder = Process.Start(new ProcessStartInfo(paths.DataDirectory) { UseShellExecute = true });
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                          SecurityException or Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }
}
