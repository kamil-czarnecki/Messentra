using Mediator;

namespace Messentra.Features.Jobs.ReplayMessages.CreateReplayMessagesJob;

public sealed record CreateReplayMessagesJobCommand(ReplayMessagesJobRequest Request) : ICommand<JobListItem>;
