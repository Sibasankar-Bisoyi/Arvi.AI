using Arvi.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Arvi.Infrastructure.Persistence.Configurations;

internal sealed class ConversationConfiguration : IEntityTypeConfiguration<ConversationRow>
{
    public void Configure(EntityTypeBuilder<ConversationRow> builder)
    {
        builder.ToTable("Conversations", table => table.HasCheckConstraint("CK_Conversation_Title", "length(trim(Title)) BETWEEN 1 AND 100"));
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Title).HasMaxLength(Conversation.ManualTitleLimit).IsRequired();
        builder.Property(row => row.CreatedAt).HasConversion<long>(value => value.UtcTicks, ticks => new DateTimeOffset(ticks, TimeSpan.Zero));
        builder.Property(row => row.UpdatedAt).HasConversion<long>(value => value.UtcTicks, ticks => new DateTimeOffset(ticks, TimeSpan.Zero));
        builder.Property(row => row.LastMessageAt).HasConversion<long>(value => value!.Value.UtcTicks, ticks => new DateTimeOffset(ticks, TimeSpan.Zero));
        builder.HasIndex(row => new { row.IsArchived, row.UpdatedAt, row.Id });
        builder.HasMany(row => row.Messages).WithOne().HasForeignKey(message => message.ConversationId)
            .IsRequired().OnDelete(DeleteBehavior.Cascade);
    }
}
