using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Arvi.Domain.Entities;

public sealed record Conversation(Guid Id, string Title, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt,
                                  bool IsTitleManuallySet, ImmutableArray<ChatMessage> Messages)
{
    public bool IsArchived { get; init; }
    public DateTimeOffset? LastMessageAt { get; init; }

    public const string DefaultTitle = "New conversation";
    public const int ManualTitleLimit = 100;
    private const int AutomaticTitleLimit = 40;

    public static string TitleFromMessage(string message)
    {
        var title = Regex.Replace(message.Trim(), @"\s+", " ");
        var characters = StringInfo.ParseCombiningCharacters(title);
        return characters.Length <= AutomaticTitleLimit
            ? title
            : title[..characters[AutomaticTitleLimit - 1]].TrimEnd() + "…";
    }

    public static bool IsValidTitle(string? title) =>
        !string.IsNullOrWhiteSpace(title) && title.Trim().Length <= ManualTitleLimit;
}
