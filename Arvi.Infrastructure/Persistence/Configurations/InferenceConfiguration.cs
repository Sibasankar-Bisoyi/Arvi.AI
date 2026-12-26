using Arvi.Application.Services.Prompts;
using Arvi.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Arvi.Infrastructure.Persistence.Configurations;

internal sealed class ModelConfigurationMapping : IEntityTypeConfiguration<ModelConfiguration>
{
    public void Configure(EntityTypeBuilder<ModelConfiguration> builder)
    {
        builder.ToTable("ModelConfigurations");
        builder.HasKey(model => model.Id);
        builder.HasIndex(model => new { model.Provider, model.Model }).IsUnique();
        builder.HasIndex(model => model.IsDefault).IsUnique().HasFilter("IsDefault = 1");
        builder.Property(model => model.Provider).HasMaxLength(24);
        builder.Property(model => model.Model).HasMaxLength(160);
        builder.Property(model => model.Digest).HasMaxLength(128);
        builder.Property(model => model.DisplayName).HasMaxLength(120);
        builder.HasOne<PromptTemplate>().WithMany().HasForeignKey(model => model.TemplateId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class PromptTemplateMapping : IEntityTypeConfiguration<PromptTemplate>
{
    public void Configure(EntityTypeBuilder<PromptTemplate> builder)
    {
        builder.ToTable("PromptTemplates");
        builder.HasKey(template => template.Id);
        builder.Property(template => template.Name).HasMaxLength(80).UseCollation("NOCASE");
        builder.Property(template => template.Content).HasMaxLength(4000);
        builder.HasIndex(template => template.Name).IsUnique();
        builder.HasData(BuiltInPrompts.All);
    }
}
