using Messentra.Features.Explorer.Messages;

namespace Messentra.Features.Explorer.Summary;

/// <param name="EntityPath">Queue name, or "topic/subscriptions/subscription" for a subscription.</param>
public sealed record SummaryKey(string ConnectionName, string EntityPath, SubQueue SubQueue);
