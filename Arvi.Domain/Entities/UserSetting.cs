namespace Arvi.Domain.Entities;

public sealed class UserSetting
{
    public required string Key { get; init; }
    public required string Value { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}
