using Arvi.Application.Interfaces;

namespace Arvi.Infrastructure.Configuration;

public sealed class ApplicationPathProvider : IApplicationPaths
{
    public string DataDirectory { get; } = ResolveDataDirectory();

    private static string ResolveDataDirectory()
    {
        var localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.IsPathFullyQualified(localData) ? Path.Combine(localData, "Arvi.AI") : "";
    }
}
