using System.Globalization;

namespace Arvi.Infrastructure.Logging;

public static class DiagnosticFormatting
{
    public static string Elapsed(TimeSpan value) =>
        FormattableString.Invariant($"{value.Ticks / TimeSpan.TicksPerHour:00}:{value.Minutes:00}:{value.Seconds:00}");

    public static string Duration(TimeSpan? value, CultureInfo? culture = null) =>
        value is { } duration ? duration.TotalSeconds.ToString("N2", culture ?? CultureInfo.CurrentCulture) + " s" : "Unknown";

    public static string Bytes(long bytes, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        if (bytes < 1024)
            return bytes.ToString("N0", culture) + " B";
        if (bytes < 1024L * 1024)
            return (bytes / 1024d).ToString("N1", culture) + " KiB";
        if (bytes < 1024L * 1024 * 1024)
            return (bytes / (1024d * 1024)).ToString("N1", culture) + " MiB";
        return (bytes / (1024d * 1024 * 1024)).ToString("N1", culture) + " GiB";
    }
}
