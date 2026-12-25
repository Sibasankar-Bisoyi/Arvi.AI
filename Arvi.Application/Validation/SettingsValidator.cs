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

        return Enum.IsDefined(settings.Appearance.Theme) ? null : "Select a supported theme.";
    }
}
