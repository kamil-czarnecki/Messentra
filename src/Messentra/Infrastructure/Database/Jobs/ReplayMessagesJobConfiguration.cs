using Messentra.Features.Jobs.ReplayMessages;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Messentra.Infrastructure.Database.Jobs;

public sealed class ReplayMessagesJobConfiguration : IEntityTypeConfiguration<ReplayMessagesJob>
{
    public void Configure(EntityTypeBuilder<ReplayMessagesJob> builder)
    {
        builder.Ignore(x => x.Input);
        builder.Ignore(x => x.Output);
    }
}