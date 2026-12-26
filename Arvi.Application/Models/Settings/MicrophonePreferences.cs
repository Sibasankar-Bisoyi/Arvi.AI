namespace Arvi.Application.Models.Settings;

public sealed record MicrophonePreferences(bool Enabled = false, bool Muted = false, string? EndpointId = null)
{
    public bool IsValid => EndpointId is null ||
        (EndpointId.Length is > 0 and <= 512 && !string.IsNullOrWhiteSpace(EndpointId) && !EndpointId.Any(char.IsControl));
}
