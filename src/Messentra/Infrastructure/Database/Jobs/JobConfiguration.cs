using System.Security.Cryptography;
using System.Text.Json;
using Messentra.Domain;
using Messentra.Features.Jobs.ExportMessages;
using Messentra.Features.Jobs.ExportSelectedMessages;
using Messentra.Features.Jobs.ImportMessages;
using Messentra.Features.Jobs.ReplayMessages;
using Messentra.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using DatabaseJsonSerializerOptions = Messentra.Infrastructure.Database.JsonSerializerOptions;

namespace Messentra.Infrastructure.Database.Jobs;

public sealed class JobConfiguration : IEntityTypeConfiguration<Job>
{
    public void Configure(EntityTypeBuilder<Job> builder)
    {
        builder.ToTable("Jobs");
        
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedOnAdd();
        builder.Property("Type").HasMaxLength(100).IsRequired();
        builder
            .HasDiscriminator<string>("Type")
            .HasValue<ExportMessagesJob>("ExportMessagesJob")
            .HasValue<ImportMessagesJob>("ImportMessagesJob")
            .HasValue<ExportSelectedMessagesJob>("ExportSelectedMessagesJob")
            .HasValue<ReplayMessagesJob>("ReplayMessagesJob");
        builder.Property(x => x.Label).HasMaxLength(200).IsRequired();
        // Job input carries the ConnectionConfig (incl. connection strings), so protect it like the Connections table
        builder.Property<string?>("InputRaw")
            .HasConversion(
                v => v == null ? null : ConnectionStringProtection.Protect(v),
                v => v == null ? null : UnprotectInput(v));
        // Replay output lists the handled sequence numbers, so it isn't length-limited either
        builder.Property("OutputRaw");
        builder.Property(x => x.Status).HasConversion<EnumToStringConverter<JobStatus>>().HasMaxLength(50).IsRequired();
        builder.Property(x => x.StageProgress)
            .HasConversion(
                v => System.Text.Json.JsonSerializer.Serialize(v, DatabaseJsonSerializerOptions.Default),
                v => System.Text.Json.JsonSerializer.Deserialize<StageProgress>(v, DatabaseJsonSerializerOptions.Default)!)
            .IsRequired()
            .HasMaxLength(1000);
        builder.Property(x => x.CurrentStageIndex).HasDefaultValue(0).IsRequired();
        builder.Property(x => x.RetryCount).IsRequired();
        builder.Property(x => x.MaxRetries).IsRequired();
        builder.Property(x => x.LastError).HasMaxLength(1000);
        builder.Property(x => x.CreatedAt).IsRequired();
        builder.Property(x => x.UpdatedAt).IsRequired();
        builder.Property(x => x.StartedAt);
        builder.Property(x => x.CompletedAt);

        builder.Ignore(x => x.Stages);
        builder.Ignore("ProgressReporter");
    }

    private static string? UnprotectInput(string value)
    {
        try
        {
            return ConnectionStringProtection.Unprotect(value);
        }
        catch (CryptographicException)
        {
            // Plain-text JSON: a job created before input protection was introduced.
            // Anything else is protected input that can no longer be read (lost key or corrupted value):
            // treat it as missing so the job can still be deleted and cleaned up instead of failing to load.
            return IsJson(value) ? value : null;
        }
    }

    private static bool IsJson(string value)
    {
        try
        {
            using var _ = JsonDocument.Parse(value);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}