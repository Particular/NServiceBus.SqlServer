namespace NServiceBus.Transport.Sql.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics.CodeAnalysis;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;

    class PolymorphicSubscriptionStore(SubscriptionTable subscriptionTable) : ISubscriptionStore
    {
        public Task<List<string>> GetSubscribers([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.Interfaces)] Type eventType, CancellationToken cancellationToken = default)
        {
            var topics = GetTopics(eventType);
            return subscriptionTable.GetSubscribers([.. topics], cancellationToken);
        }

        public Task Subscribe(string endpointName, string endpointAddress, Type eventType, CancellationToken cancellationToken = default) => subscriptionTable.Subscribe(endpointName, endpointAddress, TopicName.From(eventType), cancellationToken);

        public Task Unsubscribe(string endpointName, Type eventType, CancellationToken cancellationToken = default) => subscriptionTable.Unsubscribe(endpointName, TopicName.From(eventType), cancellationToken);

        IEnumerable<string> GetTopics([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.Interfaces)] Type messageType) =>
            // TODO: Current implementation static no-closure optimization in order to gain trimmability certainty - revisit later
            eventTypeToTopicListMap.GetOrAdd(messageType, _ => GenerateTopics(messageType));

        static string[] GenerateTopics([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.Interfaces)] Type messageType) =>
        [
            .. GenerateMessageHierarchy(messageType)
                .Select(TopicName.From)
        ];

        static IEnumerable<Type> GenerateMessageHierarchy([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.Interfaces)] Type messageType)
        {
            var t = messageType;
            while (t != null)
            {
                yield return t;
                t = t.BaseType;
            }
            foreach (var iface in messageType.GetInterfaces())
            {
                yield return iface;
            }
        }

        ConcurrentDictionary<Type, string[]> eventTypeToTopicListMap = new ConcurrentDictionary<Type, string[]>();
    }
}