using Messentra.Features.Explorer.Messages;

namespace Messentra.Features.Explorer.Summary;

/// <summary>Context for messages shown read-only from a summary: they are peeked, so nothing can be settled.</summary>
public sealed class ReadOnlyMessageContext : IServiceBusMessageContext
{
    public static readonly ReadOnlyMessageContext Instance = new();

    public Task Complete(CancellationToken cancellationToken) => throw ReadOnly();
    public Task Abandon(CancellationToken cancellationToken) => throw ReadOnly();
    public Task DeadLetter(CancellationToken cancellationToken) => throw ReadOnly();

    private static NotSupportedException ReadOnly() => new("Messages shown from a summary are read-only.");
}
