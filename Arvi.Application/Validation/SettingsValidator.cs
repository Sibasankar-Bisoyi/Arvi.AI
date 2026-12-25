using Arvi.Application.Models.Settings;

namespace Arvi.Application.Validation;

public sealed class SettingsValidator
{
    public string? Validate(AppSettings settings)
    {
        if (settings.SchemaVersion != AppSettings.CurrentSchemaVersion)
            return "This settings version is unsupported.";

        if (settings.General is null || settings.Appearance is null || settings.Chat is null)
            return "The settings file must contain General, Appearance, and Chat sections.";

        if (!Enum.IsDefined(settings.Appearance.Theme))
            return "Select a supported theme.";

        var logging = settings.Logging;
        if (logging is null || !Enum.IsDefined(logging.MinimumLevel) || logging.RetentionDays is < 1 or > 90 ||
            logging.MaxFileSizeBytes is < 1048576 or > 52428800 || logging.MaxRetainedFiles is < 1 or > 100 ||
            logging.MaxFileSizeBytes * logging.MaxRetainedFiles > 600L * 1024 * 1024)
            return "Logging settings must use a supported level and fit within the 600 MiB storage budget.";

        return null;
    }
}
