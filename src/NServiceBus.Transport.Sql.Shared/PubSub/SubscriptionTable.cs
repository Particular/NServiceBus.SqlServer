namespace NServiceBus.Transport.Sql.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Data;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using System.Transactions;

    class SubscriptionTable(ISqlConstants sqlConstants, string qualifiedTableName, DbConnectionFactory connectionFactory)
    {
        internal static void AddTopicParameters(IDbCommand command, string[] topics)
        {
            for (var i = 0; i < topics.Length; i++)
            {
                command.AddParameter($"Topic_{i}", DbType.String, topics[i], StringParameterSize);
            }
        }

        internal static void PrepareSubscribeAllCommand(IDbCommand command, string commandFormatText, string qualifiedTableName, string endpointName, string queueAddress, string[] topics)
        {
            var rows = string.Join(", ", Enumerable.Range(0, topics.Length).Select(i => $"(@Topic_{i})"));
            command.CommandText = string.Format(commandFormatText, qualifiedTableName, rows);
            command.AddParameter("Endpoint", DbType.String, endpointName, StringParameterSize);
            command.AddParameter("QueueAddress", DbType.String, queueAddress, StringParameterSize);
            AddTopicParameters(command, topics);
        }

        // The largest fixed nvarchar size. Longer values are truncated, which cannot match or fit a stored value (the columns hold 200 characters).
        const int StringParameterSize = 4000;

        // Cap at 2000 to steer clear of SQL Server's 2,100 parameter limit.
        internal const int MaxTopicsPerSubscribeAll = 2000;

        string unsubscribeCommand = string.Format(sqlConstants.UnsubscribeText, qualifiedTableName);

        public async Task SubscribeAll(string endpointName, string queueAddress, string[] topics, CancellationToken cancellationToken = default)
        {
            var distinctTopics = topics.Distinct(StringComparer.Ordinal).ToArray();
            if (distinctTopics.Length is 0)
            {
                return;
            }

            using (new TransactionScope(TransactionScopeOption.Suppress, TransactionScopeAsyncFlowOption.Enabled))
            {
                var connection = await connectionFactory.OpenNewConnection(cancellationToken).ConfigureAwait(false);
                await using var connectionDisposer = connection.ConfigureAwait(false);

                foreach (var chunk in distinctTopics.Chunk(MaxTopicsPerSubscribeAll))
                {
                    var command = connection.CreateCommand();
                    await using var commandDisposer = command.ConfigureAwait(false);
                    PrepareSubscribeAllCommand(command, sqlConstants.SubscribeAllText, qualifiedTableName, endpointName, queueAddress, chunk);

                    await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }

        public async Task Unsubscribe(string endpointName, string topic, CancellationToken cancellationToken = default)
        {
            using (new TransactionScope(TransactionScopeOption.Suppress, TransactionScopeAsyncFlowOption.Enabled))
            {
                var connection = await connectionFactory.OpenNewConnection(cancellationToken).ConfigureAwait(false);
                await using var connectionDisposer = connection.ConfigureAwait(false);
                var command = connection.CreateCommand();
                await using var commandDisposer = command.ConfigureAwait(false);
                command.CommandText = unsubscribeCommand;
                command.AddParameter("Endpoint", DbType.String, endpointName);
                command.AddParameter("Topic", DbType.String, topic);

                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        public async Task<List<string>> GetSubscribers(string[] topics, CancellationToken cancellationToken = default)
        {
            var results = new List<string>();

            var argumentsList = string.Join(", ", Enumerable.Range(0, topics.Length).Select(i => $"@Topic_{i}"));
            var getSubscribersCommand = string.Format(sqlConstants.GetSubscribersText, qualifiedTableName, argumentsList);

            using (new TransactionScope(TransactionScopeOption.Suppress, TransactionScopeAsyncFlowOption.Enabled))
            {
                var connection = await connectionFactory.OpenNewConnection(cancellationToken).ConfigureAwait(false);
                await using var connectionDisposer = connection.ConfigureAwait(false);
                var command = connection.CreateCommand();
                await using var commandDisposer = command.ConfigureAwait(false);
                command.CommandText = getSubscribersCommand;
                AddTopicParameters(command, topics);

                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        results.Add(reader.GetString(0));
                    }
                }

                return results;
            }
        }
    }
}