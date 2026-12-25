using Arvi.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Arvi.Infrastructure.Persistence.Configurations;

internal sealed class MessageConfiguration : IEntityTypeConfiguration<ChatMessage>
{
    public void Configure(EntityTypeBuilder<ChatMessage> builder)
    {
        builder.ToTable("Messages", table =>
        {
            table.HasCheckConstraint("CK_Message_Sequence", "SequenceNumber > 0");
            table.HasCheckConstraint("CK_Message_Role", "Role IN (0, 1, 2)");
            table.HasCheckConstraint("CK_Message_Status", "Status IN (0, 1, 2, 3)");
            table.HasCheckConstraint("CK_Message_Content", "length(Content) BETWEEN 1 AND 262144");
        });
        builder.HasKey(message => message.Id);
        builder.Property(message => message.Content).HasMaxLength(262144).IsRequired();
        builder.Property(message => message.CreatedAt).HasConversion<long>(value => value.UtcTicks, ticks => new DateTimeOffset(ticks, TimeSpan.Zero));
        builder.HasIndex(message => new { message.ConversationId, message.SequenceNumber }).IsUnique();
    }
}
