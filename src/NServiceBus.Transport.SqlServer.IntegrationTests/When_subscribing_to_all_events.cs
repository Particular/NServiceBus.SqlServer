namespace NServiceBus.Transport.SqlServer.IntegrationTests;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using NUnit.Framework;
using Sql.Shared;

public class When_subscribing_to_all_events
{
    [Test]
    public async Task Inserts_every_topic_across_statements()
    {
        var topics = Enumerable.Range(0, SubscriptionTable.MaxTopicsPerSubscribeAll + 500).Select(i => $"Namespace.Events.Event{i}").ToArray();

        await subscriptionTable.SubscribeAll("Endpoint", "endpoint@[dbo]@[nservicebus]", topics, CancellationToken);

        var rows = await ReadRows(CancellationToken);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(rows.Select(r => r.Topic), Is.EquivalentTo(topics));
            Assert.That(rows.Select(r => r.QueueAddress).Distinct(), Is.EqualTo(["endpoint@[dbo]@[nservicebus]"]));
        }
    }

    [Test]
    public async Task Repoints_rows_of_the_endpoint_to_its_current_queue_address()
    {
        await subscriptionTable.SubscribeAll("Endpoint", "old-address", ["Events.A", "Events.B"], CancellationToken);
        await subscriptionTable.SubscribeAll("OtherEndpoint", "other-address", ["Events.A"], CancellationToken);

        await subscriptionTable.SubscribeAll("Endpoint", "new-address", ["Events.A", "Events.B", "Events.C"], CancellationToken);

        var rows = await ReadRows(CancellationToken);
        Assert.That(rows, Is.EquivalentTo([
            ("Endpoint", "Events.A", "new-address"),
            ("Endpoint", "Events.B", "new-address"),
            ("Endpoint", "Events.C", "new-address"),
            ("OtherEndpoint", "Events.A", "other-address")
        ]));
    }

    async Task<List<(string Endpoint, string Topic, string QueueAddress)>> ReadRows(CancellationToken cancellationToken)
    {
        await using var connection = (SqlConnection)await dbConnectionFactory.OpenNewConnection(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT Endpoint, Topic, QueueAddress FROM {tableName.QuotedQualifiedName}";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var rows = new List<(string, string, string)>();
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        }

        return rows;
    }

    [SetUp]
    public async Task Prepare()
    {
        var connectionString = Environment.GetEnvironmentVariable("SqlServerTransportConnectionString") ?? @"Data Source=.\SQLEXPRESS;Initial Catalog=nservicebus;Integrated Security=True;TrustServerCertificate=true";
        dbConnectionFactory = new SqlServerDbConnectionFactory(connectionString);
        tableName = new SubscriptionTableName("SubscribeAllTests").Qualify("dbo", "nservicebus");

        await new SubscriptionTableCreator(sqlConstants, tableName, dbConnectionFactory).CreateIfNecessary(CancellationToken);

        await using var connection = (SqlConnection)await dbConnectionFactory.OpenNewConnection(CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"DELETE FROM {tableName.QuotedQualifiedName}";
        await command.ExecuteNonQueryAsync(CancellationToken);

        subscriptionTable = new SubscriptionTable(sqlConstants, tableName.QuotedQualifiedName, dbConnectionFactory);
    }

    static CancellationToken CancellationToken => TestContext.CurrentContext.CancellationToken;

    readonly SqlServerConstants sqlConstants = new();
    SqlServerDbConnectionFactory dbConnectionFactory;
    QualifiedSubscriptionTableName tableName;
    SubscriptionTable subscriptionTable;
}