namespace Arvi.Domain.Entities;

public sealed record PromptTemplate(Guid Id, string Name, string Content, bool BuiltIn);
