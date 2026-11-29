using System.Net.Sockets;
using Azure;
using Azure.Messaging.ServiceBus;
using Messentra.Features.Explorer.Messages;
using Messentra.Infrastructure.AzureServiceBus.Factories;
using ServiceBusMessage = Messentra.Features.Explorer.Messages.ServiceBusMessage;

namespace Messentra.Infrastructure.AzureServiceBus;

public abstract class AzureServiceBusProviderBase(IAzureServiceBusClientFactory clientFactory)
{
    protected async Task ExecuteWithClientRecovery(
        ConnectionInfo info,
        Func<ServiceBusClient, Task> operation,
        CancellationToken cancellationToken)
    {
        await ExecuteWithClientRecovery(
            info,
            async client =>
            {
                await operation(client);
                return true;
            },
            cancellationToken);
    }

    protected async Task<TResult> ExecuteWithClientRecovery<TResult>(
        ConnectionInfo info,
        Func<ServiceBusClient, Task<TResult>> operation,
        CancellationToken cancellationToken)
    {
        var client = await GetClient(info, cancellationToken);

        try
        {
            return await operation(client);
        }
        catch (Exception ex) when (ShouldInvalidateClient(ex))
        {
            await InvalidateClient(info);
            throw;
        }
    }

    protected async Task<ServiceBusClient> GetClient(ConnectionInfo info, CancellationToken cancellationToken) =>
        info switch
        {
            ConnectionInfo.ConnectionString cs => await clientFactory.CreateClient(cs.Value, cancellationToken),
            ConnectionInfo.ManagedIdentity mi => await clientFactory.CreateClient(
                mi.FullyQualifiedNamespace,
                mi.TenantId,
                mi.ClientId,
                cancellationToken),
            _ => throw new InvalidOperationException("Invalid connection info type")
        };

    // For failures that are handled inside an operation (so ExecuteWithClientRecovery never sees them),
    // apply the same recovery policy: drop the cached client when the failure means it is unusable.
    protected async Task InvalidateClientIfNeeded(ConnectionInfo info, Exception ex)
    {
        if (ShouldInvalidateClient(ex))
            await InvalidateClient(info);
    }

    private Task InvalidateClient(ConnectionInfo info) =>
        info switch
        {
            ConnectionInfo.ConnectionString cs => clientFactory.InvalidateClient(cs.Value),
            ConnectionInfo.ManagedIdentity mi => clientFactory.InvalidateClient(
                mi.FullyQualifiedNamespace,
                mi.TenantId,
                mi.ClientId),
            _ => throw new InvalidOperationException("Invalid connection info type")
        };

    private static bool ShouldInvalidateClient(Exception ex)
    {
        return ex switch
        {
            UnauthorizedAccessException => true,
            ServiceBusException serviceBusException => !serviceBusException.IsTransient,
            RequestFailedException requestFailedException => requestFailedException.Status is 401 or 403,
            SocketException or IOException or HttpRequestException => true,
            TimeoutException => false,
            _ => ex.InnerException is not null && ShouldInvalidateClient(ex.InnerException)
        };
    }
    
    protected static ServiceBusReceiveMode GetReceiveMode(FetchMessagesOptions options) =>
        options switch
        {
            { Mode: FetchMode.Peek } => ServiceBusReceiveMode.PeekLock,
            { Mode: FetchMode.Receive, ReceiveMode: FetchReceiveMode.PeekLock } => ServiceBusReceiveMode.PeekLock,
            { Mode: FetchMode.Receive, ReceiveMode: FetchReceiveMode.ReceiveAndDelete } => ServiceBusReceiveMode
                .ReceiveAndDelete,
            _ => throw new InvalidOperationException("Invalid fetch messages mode")
        };

    // In ReceiveAndDelete mode the broker deletes every received batch immediately, so when a later
    // receive fails the messages received so far must still be returned - otherwise they are lost.
    protected static bool IsAlreadyDeletedFromBroker(
        FetchMessagesOptions options,
        IReadOnlyCollection<ServiceBusReceivedMessage> receivedMessages) =>
        options is { Mode: FetchMode.Receive, ReceiveMode: FetchReceiveMode.ReceiveAndDelete } &&
        receivedMessages.Count > 0;

    protected static ServiceBusMessage Map(
        FetchMessagesOptions options,
        ServiceBusReceiver receiver,
        ServiceBusReceivedMessage message)
    {
        var brokerProperties = new BrokerProperties(
            message.MessageId,
            message.SequenceNumber,
            message.CorrelationId,
            message.SessionId,
            message.ReplyToSessionId,
            message.EnqueuedTime.UtcDateTime,
            message.ScheduledEnqueueTime.UtcDateTime,
            message.TimeToLive,
            message.LockedUntil.UtcDateTime,
            message.ExpiresAt.UtcDateTime,
            message.DeliveryCount,
            message.Subject,
            message.To,
            message.ReplyTo,
            message.PartitionKey,
            message.ContentType,
            message.DeadLetterReason,
            message.DeadLetterErrorDescription,
            message.DeadLetterSource);
        var messageDto = new MessageDto(
            MessageBody.FromBytes(message.Body),
            brokerProperties,
            message.ApplicationProperties);

        return options switch
        {
            { Mode: FetchMode.Peek } => new ServiceBusMessage(messageDto,
                new AzureServiceBusMessagePeekContext()),
            { Mode: FetchMode.Receive, ReceiveMode: FetchReceiveMode.PeekLock } => new ServiceBusMessage(messageDto,
                new AzureServiceBusMessagePeekLockContext(receiver, message)),
            { Mode: FetchMode.Receive, ReceiveMode: FetchReceiveMode.ReceiveAndDelete } => new ServiceBusMessage(
                messageDto, new AzureServiceBusMessageReceiveAndDeleteContext()),
            _ => throw new ArgumentOutOfRangeException(nameof(options), options, null)
        };
    }
}

