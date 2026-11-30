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

public class When_collecting_metrics : NServiceBusAcceptanceTest
{
    [Test]
    public async Task Receives_are_recorded_on_the_endpoint_meter_with_the_configuration_tags()
    {
        using var measurements = new EndpointMeasurements(Conventions.EndpointNamingConvention(typeof(Endpoint)));

        await Scenario.Define<Context>()
            .WithEndpoint<Endpoint>(b => b.When(session => session.SendLocal(new MyMessage())))
            .Done(c => c.WasCalled)
            .Run();

        var receivedMessages = measurements.Recorded(ReceiveDuration, (ReceiveResultTag, "message"));
        Assert.Multiple(() =>
        {
            Assert.That(receivedMessages, Is.Not.Empty);
            Assert.That(receivedMessages.Select(measurement => measurement.MeterScope), Is.All.InstanceOf<IMeterFactory>(), "the meter should come from the endpoint's meter factory");
            Assert.That(receivedMessages.Select(measurement => measurement.MeterTags["nservicebus.transport.sql.receive.anchoring"]), Is.All.EqualTo("enabled"));
            Assert.That(receivedMessages.Select(measurement => measurement.MeterTags["nservicebus.transport.sql.delayed_delivery.mover"]), Is.All.EqualTo("single"));
        });
    }

    [Test]
    public async Task Delayed_message_moves_are_recorded_on_the_endpoint_meter()
    {
        using var measurements = new EndpointMeasurements(Conventions.EndpointNamingConvention(typeof(Endpoint)));

        await Scenario.Define<Context>()
            .WithEndpoint<Endpoint>(b => b.When(session =>
            {
                var options = new SendOptions();
                options.DelayDeliveryWith(TimeSpan.FromSeconds(1));
                options.RouteToThisEndpoint();
                return session.Send(new MyMessage(), options);
            }))
            .Done(c => c.WasCalled)
            .Run();

        var completedMoves = measurements.Recorded(MoveDuration, (MoveResultTag, "drained"));
        Assert.Multiple(() =>
        {
            Assert.That(completedMoves, Is.Not.Empty);
            Assert.That(completedMoves.Select(measurement => measurement.MeterScope), Is.All.InstanceOf<IMeterFactory>(), "the meter should come from the endpoint's meter factory");
            Assert.That(measurements.Recorded(Lag), Has.Count.EqualTo(completedMoves.Count), "every completed move should record the lag");
            Assert.That(measurements.Recorded(MovedMessages).Sum(measurement => measurement.Value), Is.GreaterThanOrEqualTo(1), "the moved delayed message should be counted");
        });
    }

    const string ReceiveDuration = "nservicebus.transport.sqlserver.receive.duration";
    const string ReceiveResultTag = "nservicebus.transport.sql.receive.result";
    const string MoveDuration = "nservicebus.transport.sqlserver.delayed_delivery.move.duration";
    const string MoveResultTag = "nservicebus.transport.sql.delayed_delivery.move.result";
    const string Lag = "nservicebus.transport.sqlserver.delayed_delivery.lag";
    const string MovedMessages = "nservicebus.transport.sqlserver.delayed_delivery.moved_messages";

    /// <summary>
    /// Collects the transport's measurements for one endpoint's input queue, so fixtures that run in parallel do not interfere.
    /// </summary>
    sealed class EndpointMeasurements : IDisposable
    {
        public EndpointMeasurements(string endpointName)
        {
            var queuePrefix = endpointName + "@";

            listener.InstrumentPublished = (instrument, meterListener) =>
            {
                if (instrument.Meter.Name == "NServiceBus.Transport.SqlServer")
                {
                    meterListener.EnableMeasurementEvents(instrument);
                }
            };
            listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => Add(instrument, value, tags, queuePrefix));
            listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => Add(instrument, value, tags, queuePrefix));
            listener.Start();
        }

        public IReadOnlyList<Measurement> Recorded(string instrumentName, params (string Key, object Value)[] tags) =>
            [.. measurements.Where(measurement => measurement.Instrument == instrumentName && tags.All(tag => measurement.Tags.TryGetValue(tag.Key, out var value) && Equals(value, tag.Value)))];

        public void Dispose() => listener.Dispose();

        void Add(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object>> tags, string queuePrefix)
        {
            var tagsByKey = tags.ToArray().ToDictionary(tag => tag.Key, tag => tag.Value);
            if (tagsByKey.TryGetValue("messaging.destination.name", out var queue) && ((string)queue).StartsWith(queuePrefix, StringComparison.Ordinal))
            {
                var meterTags = (instrument.Meter.Tags ?? []).ToDictionary(tag => tag.Key, tag => tag.Value);
                measurements.Enqueue(new Measurement(instrument.Name, instrument.Meter.Scope, tagsByKey, meterTags, value));
            }
        }

        readonly MeterListener listener = new();
        readonly ConcurrentQueue<Measurement> measurements = new();

        public record Measurement(string Instrument, object MeterScope, IReadOnlyDictionary<string, object> Tags, IReadOnlyDictionary<string, object> MeterTags, double Value);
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
