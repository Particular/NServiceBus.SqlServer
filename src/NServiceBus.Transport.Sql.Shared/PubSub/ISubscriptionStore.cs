namespace NServiceBus.Transport.Sql.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;

    interface ISubscriptionStore
    {
        Task<List<string>> GetSubscribers(Type eventType, CancellationToken cancellationToken = default);
        Task SubscribeAll(string endpointName, string endpointAddress, Type[] eventTypes, CancellationToken cancellationToken = default);
        Task Unsubscribe(string endpointName, Type eventType, CancellationToken cancellationToken = default);
    }
}