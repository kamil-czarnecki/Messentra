using Mediator;
using Messentra.Domain;
using Messentra.Features.Explorer.Messages;
using Messentra.Infrastructure.Database;
using Microsoft.EntityFrameworkCore;

namespace Messentra.Features.Jobs.ReplayMessages.CreateReplayMessagesJob;

public sealed class CreateReplayMessagesJobCommandHandler(IDbContextFactory<MessentraDbContext> dbContextFactory)
    : ICommandHandler<CreateReplayMessagesJobCommand, JobListItem>
{
    public async ValueTask<JobListItem> Handle(CreateReplayMessagesJobCommand command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        if (request.SequenceNumbers.Count == 0)
            throw new InvalidOperationException("Cannot create a replay job without messages to replay.");
        if (request.Source.SubQueue != SubQueue.DeadLetter)
            throw new InvalidOperationException("Replay is only supported from a dead-letter queue.");

        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var job = new ReplayMessagesJob
        {
            Label = $"ReplayMessagesJob-{EntityName(request.Source)}-{request.RowTitle}",
            Input = request,
            CreatedAt = DateTime.UtcNow,
            MaxRetries = 3
        };

        await dbContext.Set<Job>().AddAsync(job, cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);

        return JobListItem.FromJob(job);
    }

    private static string EntityName(ResourceTarget target) =>
        target switch
        {
            ResourceTarget.Queue queue => queue.QueueName,
            ResourceTarget.TopicSubscription subscription => $"{subscription.TopicName}/{subscription.SubscriptionName}",
            _ => "unknown"
        };
}
