namespace NServiceBus.Transport.PostgreSql;

using NServiceBus.Transport.Sql.Shared;

class PostgreSqlConstants : ISqlConstants
{
    public string PurgeText { get; set; } = "DELETE FROM {0}";

    public string SendText { get; set; } = @"
INSERT INTO {0} (
    Id,
    Expires,
    Headers,
    Body)
VALUES (
    @Id,
    (now() AT TIME ZONE 'UTC') + (@TimeToBeReceivedMs || ' ms')::INTERVAL,
    @Headers,
    @Body);";

    public string StoreDelayedMessageText { get; set; } = @"
WITH params (DueDate) as (
   values (timestamptz (now() AT TIME ZONE 'UTC') + (@DueAfterDays || ' days ')::INTERVAL + (@DueAfterHours || ' hours ')::INTERVAL + (@DueAfterMinutes || ' mins ')::INTERVAL + (@DueAfterSeconds || ' s ')::INTERVAL + (@DueAfterMilliseconds || ' ms')::INTERVAL)
)
INSERT INTO {0} (
    Headers,
    Body,
    Due)
SELECT @Headers, @Body, DueDate
FROM params;";

    //HINT: this query should no use USING as this can cause multiple rows to be returned event with LIMIT 1 applied.
    //      https://stackoverflow.com/questions/75755863/limit-1-not-respected-when-used-with-for-update-skip-locked-in-postgres-14
    //      https://dba.stackexchange.com/questions/69471/postgres-update-limit-1/69497#69497
    public string ReceiveText { get; set; } = @"
DELETE FROM {0} rs
WHERE rs.id = (SELECT id FROM {0} WHERE Seq > @Anchor ORDER BY Seq LIMIT 1 FOR UPDATE SKIP LOCKED)
RETURNING rs.id,
        CASE WHEN Expires IS NULL
        THEN 0
        WHEN Expires > now() AT TIME ZONE 'UTC' THEN 0 ELSE 1
        END Expired,
        rs.Headers, rs.Body, rs.Seq::bigint;
";

    // One statement, so it can count the moved rows. Its snapshot still contains them, so the next-due query excludes them.
    public string MoveDueDelayedMessageText { get; set; } = @"
WITH moved AS (
    DELETE FROM {0} WHERE id IN (
        SELECT id FROM {0} WHERE {0}.Due < now() AT TIME ZONE 'UTC' LIMIT @BatchSize)
    RETURNING id, headers, body),
ins AS (
    INSERT INTO {1} (id, expires, headers, body)
    SELECT id, NULL, headers, body FROM moved)
SELECT now() AT TIME ZONE 'UTC' AS UtcNow,
       (SELECT Due FROM {0}
        WHERE id NOT IN (SELECT id FROM moved)
        ORDER BY Due LIMIT 1 FOR UPDATE SKIP LOCKED) AS NextDue,
       NULL::boolean AS LockAcquired,
       (SELECT count(*) FROM moved)::int AS MovedMessages";

    // Elects a single mover via a transaction-scoped advisory lock, avoiding contention between scaled-out instances.
    // PostgreSQL has no conditional batches, so by default every step filters on the lock result
    // The uncorrelated scalar subquery allows PostgreSQL to use
    // an InitPlan, evaluating the lock result once. Since the
    // predicate does not depend on the rows being modified,
    // PostgreSQL can implement it as a One-Time Filter,
    // skipping the underlying operation when the lock was not acquired.
    public string MoveDueDelayedMessageWithLockText { get; set; } = @"
WITH mover AS MATERIALIZED (
    SELECT pg_try_advisory_xact_lock(@MoverLockKey) AS acquired),
moved AS (
    DELETE FROM {0} WHERE id IN (
        SELECT id FROM {0}
        WHERE (SELECT acquired FROM mover) AND Due < now() AT TIME ZONE 'UTC'
        LIMIT @BatchSize)
    RETURNING id, headers, body),
ins AS (
    INSERT INTO {1} (id, expires, headers, body)
    SELECT id, NULL, headers, body FROM moved)
SELECT now() AT TIME ZONE 'UTC' AS UtcNow,
       next.Due AS NextDue,
       mover.acquired AS LockAcquired,
       (SELECT count(*) FROM moved)::int AS MovedMessages
FROM mover
LEFT JOIN LATERAL (
    SELECT Due FROM {0}
    WHERE mover.acquired AND id NOT IN (SELECT id FROM moved)
    ORDER BY Due LIMIT 1) next ON true";

    public string PeekText { get; set; } = @"
WITH lowest AS (SELECT seq FROM {0} WHERE seq > @Anchor ORDER BY seq ASC LIMIT 1 FOR UPDATE SKIP LOCKED),
highest AS (SELECT seq FROM {0} WHERE seq > @Anchor ORDER BY seq DESC LIMIT 1 FOR UPDATE SKIP LOCKED)
SELECT COALESCE(cast((SELECT seq FROM highest) - (SELECT seq FROM lowest) + 1 AS int), 0),
COALESCE((SELECT seq FROM lowest), 0)::bigint;";

    public string AddMessageBodyStringColumn { get; set; } = @"
DO $$
BEGIN

IF NOT EXISTS (
   SELECT FROM information_schema.tables 
   WHERE  table_schema = '{0}'
   AND    table_name   = '{1}'
   )
THEN
    RETURN;
END IF;

IF EXISTS (
    SELECT FROM information_schema.columns 
    WHERE  table_schema = '{0}'
    AND table_name='{1}' 
    AND column_name='bodystring'
    )
THEN
    RETURN;
END IF;

PERFORM pg_advisory_xact_lock('{2}');

IF EXISTS (
    SELECT FROM information_schema.columns 
    WHERE  table_schema = '{0}'
    AND table_name='{1}' 
    AND column_name='bodystring'
    )
THEN
    
    RETURN;
END IF;

ALTER TABLE {0}.""{1}""
ADD BodyString text GENERATED ALWAYS AS (encode(Body, 'escape')) STORED;

END
$$";

    public string CreateQueueText { get; set; } = @"
CREATE TABLE IF NOT EXISTS {0} (
    Id uuid NOT NULL PRIMARY KEY,
    Expires TIMESTAMP,
    Headers TEXT NOT NULL,
    Body BYTEA,
    Seq serial NOT NULL UNIQUE
);
";

    public string CreateDelayedMessageStoreText { get; set; } = @"
CREATE TABLE IF NOT EXISTS {0} (
    Id uuid NOT NULL DEFAULT gen_random_uuid() PRIMARY KEY, 
    Headers text NOT NULL,
    Body bytea,
    Due timestamptz NOT NULL
) WITH (fillfactor=100);

CREATE INDEX IF NOT EXISTS  ""{1}_Due"" on {0}(Due);
";

    //HINT: https://stackoverflow.com/questions/1766046/postgresql-create-table-if-not-exists
    public string CreateSubscriptionTableText { get; set; } = @"
CREATE TABLE IF NOT EXISTS {0} (
    QueueAddress VARCHAR(200) NOT NULL,
    Endpoint VARCHAR(200) NOT NULL,
    Topic VARCHAR(200) NOT NULL,
    PRIMARY KEY
    (
        Endpoint,
        Topic
    )
) WITH (fillfactor=100)
";

    public string SubscribeAllText { get; set; } = @"
INSERT INTO {0} AS target
(
    QueueAddress,
    Topic,
    Endpoint
)
SELECT @QueueAddress, Topic, @Endpoint
FROM (VALUES {1}) AS topics (Topic)
ORDER BY Topic
ON CONFLICT (Endpoint, Topic) DO UPDATE SET QueueAddress = EXCLUDED.QueueAddress
WHERE target.QueueAddress <> EXCLUDED.QueueAddress
;";

    public string GetSubscribersText { get; set; } = @"
SELECT DISTINCT QueueAddress
FROM {0}
WHERE Topic IN ({1})
";

    public string UnsubscribeText { get; set; } = @"
DELETE FROM {0}
WHERE
    Endpoint = @Endpoint and
    Topic = @Topic";
}