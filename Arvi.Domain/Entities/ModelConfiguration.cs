namespace Arvi.Domain.Entities;

public sealed record ModelConfiguration
{
    public Guid Id { get; init; }
    public string Provider { get; init; } = "ollama";
    public string Model { get; init; } = "";
    public string? Digest { get; init; }
    public string DisplayName { get; init; } = "";
    public bool IsDefault { get; init; }
    public int ContextLength { get; init; } = 2048;
    public double Temperature { get; init; }
    public double TopP { get; init; } = 0.9;
    public int TopK { get; init; } = 40;
    public int MaxOutputTokens { get; init; } = 256;
    public double RepeatPenalty { get; init; } = 1.1;
    public int KeepAliveSeconds { get; init; } = 120;
    public int TimeoutSeconds { get; init; } = 300;
    public bool Reasoning { get; init; }
    public Guid? TemplateId { get; init; }
    public DateTime CreatedUtc { get; init; }
    public DateTime UpdatedUtc { get; init; }
}
