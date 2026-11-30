namespace NServiceBus.Transport.SqlServer.AcceptanceTests;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.Linq;
using System.Threading.Tasks;
using AcceptanceTesting;
using AcceptanceTesting.Customization;
using NServiceBus.AcceptanceTests;
using NServiceBus.AcceptanceTests.EndpointTemplates;
using NUnit.Framework;

public class When_collecting_receive_metrics : NServiceBusAcceptanceTest
{
    [Test]
    public async Task Receive_attempts_are_recorded_on_the_endpoint_meter()
    {
        var queuePrefix = Conventions.EndpointNamingConvention(typeof(Endpoint)) + "@";
        var attempts = new ConcurrentQueue<(object MeterScope, IReadOnlyDictionary<string, object> Tags)>();

        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == "NServiceBus.Transport.SqlServer" && instrument.Name == "nservicebus.transport.sqlserver.receive.attempts")
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, _, tags, _) =>
        {
            var tagsByKey = tags.ToArray().ToDictionary(tag => tag.Key, tag => tag.Value);
            if (tagsByKey.TryGetValue("messaging.destination.name", out var queue) && ((string)queue).StartsWith(queuePrefix, StringComparison.Ordinal))
            {
                attempts.Enqueue((instrument.Meter.Scope, tagsByKey));
            }
        });
        listener.Start();

        await Scenario.Define<Context>()
            .WithEndpoint<Endpoint>(b => b.When(session => session.SendLocal(new MyMessage())))
            .Done(c => c.WasCalled)
            .Run();

        var receivedMessages = attempts.Where(attempt => Equals(attempt.Tags["nservicebus.transport.sqlserver.receive.result"], "message")).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(receivedMessages, Is.Not.Empty);
            Assert.That(receivedMessages.Select(attempt => attempt.MeterScope), Is.All.InstanceOf<IMeterFactory>(), "the meter should come from the endpoint's meter factory");
        });
    }

    class Context : ScenarioContext
    {
        public bool WasCalled { get; set; }
    }

    class Endpoint : EndpointConfigurationBuilder
    {
        public Endpoint() => EndpointSetup<DefaultServer>();

        public class MyMessageHandler(Context scenarioContext) : IHandleMessages<MyMessage>
        {
            public Task Handle(MyMessage message, IMessageHandlerContext context)
            {
                scenarioContext.WasCalled = true;
                return Task.CompletedTask;
            }
        }
    }

    public class MyMessage : IMessage;
}
