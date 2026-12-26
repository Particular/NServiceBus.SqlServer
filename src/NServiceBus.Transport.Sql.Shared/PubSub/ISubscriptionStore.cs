namespace NServiceBus.Transport.Sql.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics.CodeAnalysis;
    using System.Threading;
    using System.Threading.Tasks;

    interface ISubscriptionStore
    {
        Task<List<string>> GetSubscribers([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.Interfaces)] Type eventType, CancellationToken cancellationToken = default);
        Task Subscribe(string endpointName, string endpointAddress, Type eventType, CancellationToken cancellationToken = default);
        Task Unsubscribe(string endpointName, Type eventType, CancellationToken cancellationToken = default);
    }
}