namespace NServiceBus.Transport.Sql.Shared
{
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Extensibility;
    using NServiceBus.Unicast.Messages;

    class SubscriptionManager(ISubscriptionStore subscriptionStore, string endpointName, string localAddress) : ISubscriptionManager
    {
        public Task SubscribeAll(MessageMetadata[] eventTypes, ContextBag context, CancellationToken cancellationToken = default) => subscriptionStore.SubscribeAll(endpointName, localAddress, [.. eventTypes.Select(et => et.MessageType)], cancellationToken);

        public Task Unsubscribe(MessageMetadata eventType, ContextBag context, CancellationToken cancellationToken = default) => subscriptionStore.Unsubscribe(endpointName, eventType.MessageType, cancellationToken);
    }
}