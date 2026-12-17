namespace NServiceBus.Transport.PostgreSql.TransportTests;

using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Npgsql;
using NUnit.Framework;
using Sql.Shared;

public class When_subscribing_to_all_events
{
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
        await using var connection = await OpenConnection(cancellationToken);
        await using var command = new NpgsqlCommand($"SELECT Endpoint, Topic, QueueAddress FROM {tableName.QuotedQualifiedName}", connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var rows = new List<(string, string, string)>();
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        }

        return rows;
    }

    static async Task<NpgsqlConnection> OpenConnection(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(ConfigurePostgreSqlTransportInfrastructure.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    [SetUp]
    public async Task Prepare()
    {
        var connectionFactory = new PostgreSqlDbConnectionFactory(ConfigurePostgreSqlTransportInfrastructure.ConnectionString);
        tableName = new SubscriptionTableName("SubscribeAllTests").Qualify("public");

        await new SubscriptionTableCreator(sqlConstants, tableName, connectionFactory).CreateIfNecessary(CancellationToken);

        await using (var connection = await OpenConnection(CancellationToken))
        await using (var command = new NpgsqlCommand($"DELETE FROM {tableName.QuotedQualifiedName}", connection))
        {
            await command.ExecuteNonQueryAsync(CancellationToken);
        }

        subscriptionTable = new SubscriptionTable(sqlConstants, tableName.QuotedQualifiedName, connectionFactory);
    }

    static CancellationToken CancellationToken => TestContext.CurrentContext.CancellationToken;

    readonly PostgreSqlConstants sqlConstants = new();
    QualifiedSubscriptionTableName tableName;
    SubscriptionTable subscriptionTable;
}
