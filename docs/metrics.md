# Transport metrics

The SQL Server and PostgreSQL transports record metrics for two questions that NServiceBus Core metrics cannot answer. Do receive anchoring and its sweeps work as intended? Does the delayed-message mover keep up? Each instrument supports a choice an operator makes: change `QueuePeekerOptions.HeadSweepInterval` or `DelayedDeliveryOptions.BatchSize`, or set one of the AppContext switches. Core records message processing, so the transport does not record it again.

The [anchored receive decision](decisions/2026-11-27-anchored-receive.md) defines the receive terms used here: highest received row version, sweep, sweep anchor, head sweep, and stranded row.

## Meter

Each transport records on its own meter, created through the endpoint's `IMeterFactory`. A raw transport without a service provider creates and disposes its own meter.

| Transport | Meter name | Instrument prefix |
|---|---|---|
| SQL Server | `NServiceBus.Transport.SqlServer` | `nservicebus.transport.sqlserver.` |
| PostgreSQL | `NServiceBus.Transport.PostgreSql` | `nservicebus.transport.postgresql.` |

The meter version is `1.0.0`. Instrument names, units, tag keys, and tag values are stable. A change that breaks them requires a new major meter version. Bucket boundaries are advice and not part of this promise. They can change without a new major meter version, and an application can fix them with a metric view. The values `none` for the receive anchor, `disabled` for anchoring, and `independent` for the mover exist only for the `Receiving.DisableAnchoring` and `DelayedDelivery.UseIndependentMovers` switches. They disappear when the next major version of the transport removes those switches.

Instrument names carry the package prefix, so they match the meter. Custom tag keys start with `nservicebus.transport.sql.` in both transports, so one filter or grouping works for both. The `sql` segment names the family of both SQL transports, not SQL Server alone. It keeps these keys out of the namespace that other transports would share: anchoring, sweeps, and the mover are concepts of the SQL transports only.

A key uses the `nservicebus.transport.sql.` prefix when both transports emit it with the same meaning, which holds for keys recorded by the shared code. A key that only one transport emits uses that transport's instrument prefix, such as `nservicebus.transport.postgresql.`. If one transport changes the meaning of a shared key, that transport moves the key to its own prefix, which is a breaking change to its meter.

## Configuration as meter tags

Measurements alone do not show which switches and settings an instance runs with. The transport adds them to the meter as tags, which exporters send as instrumentation scope attributes. The values are fixed for the lifetime of the meter, so they add no series to a measurement. The OpenTelemetry Prometheus compatibility specification maps scope attributes to `otel_scope_<key>` labels, so a configuration change starts new series.

| Meter tag | Value |
|---|---|
| `nservicebus.transport.sql.receive.anchoring` | `enabled`, or `disabled` when the `Receiving.DisableAnchoring` switch is set |
| `nservicebus.transport.sql.head_sweep_interval` | `HeadSweepInterval` in seconds, after the 1 second minimum |
| `nservicebus.transport.sql.peek_delay` | `QueuePeekerOptions.Delay` in seconds |
| `nservicebus.transport.sql.delayed_delivery.mover` | `single`, or `independent` when the `DelayedDelivery.UseIndependentMovers` switch is set; absent without native delayed delivery |
| `nservicebus.transport.sql.delayed_delivery.batch_size` | the batch size the mover uses; absent without native delayed delivery |

The transport sorts the meter tags by key. The .NET 10 `DefaultMeterFactory` can return an existing meter for an unsorted tag list that differs from it in one value ([dotnet/runtime#132178](https://github.com/dotnet/runtime/pull/132178)). A second endpoint in the same process would then report the first endpoint's settings. Sorted lists compare correctly.

## Instruments

| Instrument | Type, unit | Tags |
|---|---|---|
| `receive.duration` | histogram, `s` | `messaging.destination.name`, `nservicebus.transport.sql.receive.anchor`, `nservicebus.transport.sql.receive.result` |
| `sweep.requests` | counter, `{request}` | `messaging.destination.name`, `nservicebus.transport.sql.sweep.trigger` |
| `sweep.stranded_messages` | counter, `{message}` | `messaging.destination.name`, `nservicebus.transport.sql.sweep.trigger` |
| `delayed_delivery.move.duration` | histogram, `s` | `messaging.destination.name`, and either `nservicebus.transport.sql.delayed_delivery.move.result` or `error.type` |
| `delayed_delivery.lag` | histogram, `s` | `messaging.destination.name` |
| `delayed_delivery.moved_messages` | counter, `{message}` | `messaging.destination.name` |

| Tag | Values |
|---|---|
| `messaging.destination.name` | the transport address of the receive queue; for the mover, the input queue that due messages move to |
| `nservicebus.transport.sql.receive.anchor` | `highest_received`, `sweep`, or `none` when anchoring is disabled |
| `nservicebus.transport.sql.receive.result` | `message`, `empty` |
| `nservicebus.transport.sql.sweep.trigger` | `rollback`, `peek`, `head_sweep_interval` |
| `nservicebus.transport.sql.delayed_delivery.move.result` | `drained`, `batch_full`, `lock_not_acquired` |
| `error.type` | the full name of the exception type, such as `Microsoft.Data.SqlClient.SqlException`, `Npgsql.NpgsqlException`, or `System.TimeoutException` |

The values of `messaging.destination.name` come from the endpoint configuration. Apart from that tag, `error.type` is the only tag without a fixed set of values.

### Receive duration

The transport times `TryReceive` in `ReceiveAttempt`: preparing the command, the query with its network round trip, and reading the row. Contention between competing receivers shows as slower receive queries, which a count of attempts cannot show. The histogram count is the number of receives that completed. A failed or canceled receive records nothing. The buckets are the semantic conventions' boundaries for database client operations, from 1 ms to 10 s.

The anchor tag records where the query sought from, read with the sweep generation before the query starts. A sweep that a later request lowers or that another receive ends while the query runs does not change the tag. The `none` value keeps receives with anchoring disabled from looking like anchored receives.

### Sweeps

`sweep.requests` counts every request, including one that does not lower the sweep anchor, such as a rollback during a head sweep. Each request increments the sweep generation, so it affects which receives count as sweep receives.

`sweep.stranded_messages` counts rows that a sweep receive found behind the receiver's highest received row version. Only a receive that read the current sweep generation counts. The trigger is that of the request that set the current sweep anchor, so the counter shows which mechanism recovered the rows. A later request that does not lower the anchor leaves the trigger unchanged. The row is stranded only from this receiver's view: another instance may have received past it.

Head sweeps start only when the receive loop gets a processing slot. An idle queue records no `head_sweep_interval` sweeps. After an empty peek, the next peek reads from the head. If it finds a row behind the highest received row version, it requests a `peek` sweep.

### Delayed message moves

The move statements return the number of rows they moved and always return one row, also when the delayed table is empty. A move that takes the full batch is recorded as `batch_full`, and a smaller one as `drained`. A failed move carries `error.type` instead of a result. `lock_not_acquired` is expected on every instance except the one holding the mover lock.

The lag is the time that the earliest due row the query observed had been due. The queries skip locked rows, with `READPAST` on SQL Server and `SKIP LOCKED` on PostgreSQL, so a lag of zero does not prove that no due row is left. The lag also cannot replace `batch_full`. On SQL Server, the next due time comes from a statement after the move, with a new `GETUTCDATE()`. Rows that become due between the two statements show a lag of a few milliseconds, even after a move that took everything. PostgreSQL uses the transaction's `now()` for both.

The mover finds rows that other instances store only on its next attempt. After a move that finds no delayed message, the next attempt backs off exponentially, up to 60 seconds. On PostgreSQL, the next due time comes from the snapshot of the move statement, so a row that another instance commits during the move is also found only on that attempt.

The lag is a histogram, not a gauge. After the mover lock moves to another instance, a gauge on the previous holder would keep exporting its last value. The bucket at 0 separates moves that observed no due message from moves that fell behind. The buckets extend to 3600 s.

The move duration starts after the connection opens, so waiting for a pooled connection does not count. It covers the statement and its network round trips. Without the mover lock, it also covers `BEGIN` and `COMMIT`, because the row locks last that long. A failure to open the connection records no move. The move duration uses Core's short-duration buckets, from 5 ms to 10 s.

## Seeding

A backend does not know a counter until the counter records a value. At startup, the transport records 0 for each counter series, the approach Core takes for its own counters ([Particular/NServiceBus#8045](https://github.com/Particular/NServiceBus/pull/8045)). No setting turns the seeding off.

- `sweep.requests` and `sweep.stranded_messages`: one series per receive address and trigger, only when anchoring is enabled.
- `delayed_delivery.moved_messages`: one series for the input queue, only with native delayed delivery.

The seeded series have the same tags as the real measurements, because every tag of these counters has a fixed set of values. Real measurements therefore add to an existing series. Histograms and `error.type` are not seeded, for the reasons given in Core's pull request. A meter listener that subscribes after the endpoint starts misses the seed values.

## Correlating with NServiceBus Core metrics

Core tags its metrics with `nservicebus.queue`, the base address of the endpoint queue. The transport's `messaging.destination.name` is the canonical transport address:

| Transport | Format | Example |
|---|---|---|
| SQL Server | table, `@`, bracketed schema, `@`, bracketed catalog | `Sales@[dbo]@[nservicebus]` |
| PostgreSQL | quoted schema, `.`, quoted table | `"public"."Sales"` |

A query that correlates the two must extract the table name, for example with `label_replace` in PromQL. The transport builds the table name from the base address, the qualifier, and the discriminator. It equals Core's `nservicebus.queue` only when the address has no qualifier or discriminator. Core reports the discriminator separately as `nservicebus.discriminator`.

## Related

- [Anchored receive](decisions/2026-11-27-anchored-receive.md): why receives seek past the queue head, and how sweeps recover stranded rows
- [#1830](https://github.com/Particular/NServiceBus.SqlServer/pull/1830): why one mover per delayed-message table moves due messages
