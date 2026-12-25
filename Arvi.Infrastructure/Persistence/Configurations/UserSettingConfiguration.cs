using Arvi.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Arvi.Infrastructure.Persistence.Configurations;

internal sealed class UserSettingConfiguration : IEntityTypeConfiguration<UserSetting>
{
    public void Configure(EntityTypeBuilder<UserSetting> builder)
    {
        builder.ToTable("UserSettings");
        builder.HasKey(setting => setting.Key);
        builder.Property(setting => setting.Key).HasMaxLength(128);
        builder.Property(setting => setting.Value).HasMaxLength(65536).IsRequired();
        builder.Property(setting => setting.UpdatedAtUtc).HasConversion(value => value.Ticks,
            ticks => new DateTime(ticks, DateTimeKind.Utc));
    }
}
