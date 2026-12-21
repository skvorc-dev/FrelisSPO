# Logging, spans and metrics

<!-- spo-feature: diagnostics -->
Available since `0.1.0-alpha.5`. Current pre-release: `0.1.0-alpha.6`.

**Experimental.** The API may still change before the developer preview ([API stability](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/api-stability.md)).

Frelis SPO says what it does on three channels. Each costs one check while nobody listens, and none of them needs a package of Frelis SPO's
beyond what you already reference: the logger, the tracer and the metrics exporter are your application's.

| Channel | What it is | How to listen |
|---|---|---|
| Trace and logger | `ISpoTrace` in `Frelis.SPO.Core.Diagnostics`; with `Frelis.SPO.Hosting` and an `ILoggerFactory` it writes to loggers under `Frelis.SPO` | `SpoModelBuilder.UseTrace(trace)`, or `AddSpo(...)` in a host with logging |
| Spans | the `ActivitySource` named `Frelis.SPO` | add the source to a tracer: `AddSource(SpoActivities.SourceName)` |
| Metrics | the `Meter` named `Frelis.SPO` | add the meter to a metrics pipeline: `AddMeter(SpoMetrics.MeterName)` |

A .NET listener can subscribe directly to Frelis SPO spans. In an OpenTelemetry pipeline, register `SpoActivities.SourceName` with `AddSource` and `SpoMetrics.MeterName` with `AddMeter`.

```csharp
using var listener = new ActivityListener
{
    ShouldListenTo = source => source.Name == SpoActivities.SourceName,
    Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
    ActivityStopped = activity => Console.WriteLine(activity.DisplayName),
};
ActivitySource.AddActivityListener(listener);
```

```json
// The logger, in appsettings.json:
{ "Logging": { "LogLevel": { "Frelis.SPO.Command": "Debug", "Frelis.SPO.Commit": "Information" } } }
```

## What is never shown

No event, log line, span or measurement carries a connection string, a file path of a SQLite database, a database's error text or an exception's
message: any of them may quote a value. A failure is named by Frelis SPO's error code and the exception's type. SQL text has parameter markers
only. A tag of a metric is never a key, a value or SQL text.

For unexpected request failures, the middle tier logs exception types and stack traces, including each branch of an aggregate exception.
It records the first recognized Frelis SPO code in that order, including codes for invalid data returned by a provider.

Parameter **values** appear only after a data layer opts in with `LogParameterValues()`. It logs one warning at startup.
A statement can show an ordinary field's value beside a redacted protected, audit-excluded, masked or security-relevant
field. Binary values such as file content stay redacted. A value with no modeled field link, such as a paging argument,
also stays redacted. For raw SQL, `SpoSql.Loggable(value)` authorizes that one argument. Displayed strings longer than
256 characters are cut with a marker. Treat these logs as holding data. The layer shows the hash and length of a raw
SQL string unless `LogRuntimeSqlText()` is enabled.

## Events

The numbers are stable: a number is never reused or given another meaning. They are the logger event ids too. A statement's lines go to the
category of its kind: `Frelis.SPO.Query` (get, query, load), `Frelis.SPO.Schema` (schema statements), `Frelis.SPO.Command` (the rest).

<!-- events:start -->
| Id | Event | Level | Category |
|---|---|---|---|
| 1000 | `CommandStart` | Trace | by statement |
| 1001 | `FirstRow` | Trace | by statement |
| 1002 | `CommandFinish` | Debug | by statement |
| 1003 | `CommandFailed` | Error | by statement |
| 1100 | `CommitFinished` | Information | `Frelis.SPO.Commit` |
| 1101 | `CommitFailed` | Error | `Frelis.SPO.Commit` |
| 1900 | `TraceFailed` | Warning | `Frelis.SPO.Diagnostics` |
| 2000 | `ChangesDiscarded` | Warning | `Frelis.SPO.Diagnostics` |
| 2100 | `RawUnfiltered` | Information | `Frelis.SPO.Diagnostics` |
| 2200 | `SecurityRoleUnknown` | Information | `Frelis.SPO.Security` |
| 2201 | `SecurityRuleBroken` | Information | `Frelis.SPO.Security` |
| 2202 | `SecurityChangeSinkFailed` | Warning | `Frelis.SPO.Security` |
| 2300 | `TenantKeysUnprotected` | Warning | `Frelis.SPO.Security` |
| 2400 | `RepeatedStatement` | Warning | `Frelis.SPO.Diagnostics` |
| 2401 | `SlowStatement` | Warning | `Frelis.SPO.Diagnostics` |
| 2402 | `ParameterValuesLogged` | Warning | `Frelis.SPO.Diagnostics` |
| 2403 | `RetryAttempt` | Warning | `Frelis.SPO.Diagnostics` |
| 2500 | `ViewUnrestricted` | Information | `Frelis.SPO.Diagnostics` |
| 2600 | `FileContentNotDeleted` | Information | `Frelis.SPO.Diagnostics` |
| 2700 | `ColumnDefaultDiffers` | Warning | `Frelis.SPO.Diagnostics` |
<!-- events:end -->

`SecurityChangeSinkFailed` (2202) is on main, ships with `0.1.0-alpha.7`. It reports a failure after the security data was saved: in a security-change callback, or in a `Committed` handler of the host during sign-in. An ordinary `CommitChanges` reports such a failure as `SpoAfterCommitException` instead.

A command event also says whether the statement cache had the statement, or the translated plan of its query (`SpoTraceCommand.CacheHit`;
null when nothing was looked up).

## Spans

One span for each outermost call that touches the database, and under it one `spo.statement` span per statement where the data layer asks
(`UseStatementSpans`; by default on for SQLite and off for PostgreSQL and SQL Server, whose drivers have their own). A nested or
non-persistent ObjectSpace writes nothing and has no span.

<!-- spans:start -->
| Span | For |
|---|---|
| `spo.commit` | `CommitChanges` |
| `spo.query` | a query, `FindObject`, an enumeration |
| `spo.load` | `Load` and `LoadDelayed` |
| `spo.get` | `GetObjectByKey`, `GetObjectsByKey`, `GetForUpdate` |
| `spo.migrate` | a migration or update run |
| `spo.bulk` | `ExecuteUpdate` and `ExecuteDelete` |
| `spo.raw` | `ExecuteSql` and `SqlQuery` |
| `spo.statement` | one statement |
<!-- spans:end -->

Tags follow the OpenTelemetry database conventions where one exists. A failed span has the error status and `error.type`; an exception is
recorded by type and code only. `db.namespace` names a server database, never a SQLite file.

<!-- tags:start -->
| Tag or event | Meaning |
|---|---|
| `db.system.name` | `sqlite`, `postgresql` or `microsoft.sql_server` |
| `db.namespace` | the database, on a server |
| `db.operation.name` | the statement's verb |
| `db.collection.name` | the table |
| `db.query.text` | the SQL text, with parameter markers |
| `spo.entity` | the class |
| `spo.rows` | the rows read or written |
| `spo.objects.inserted` | objects a commit inserted |
| `spo.objects.updated` | objects a commit updated |
| `spo.objects.deleted` | objects a commit deleted |
| `spo.datalayer` | a named data layer |
| `error.type` | Frelis SPO's error code, or the exception's type |
| `exception` | the event of a failure |
| `exception.type` | the exception's type |
| `spo.error.code` | Frelis SPO's error code |
| `db.query.parameter.` | the prefix of one parameter value, only with values switched on, redacted |
| `spo.retry` | the event of one retry after a transient error, with `spo.retry.attempt` and `spo.error.code` |
<!-- tags:end -->

## Instruments

Tags are `db.system.name`, `spo.datalayer` (a named layer), `spo.entity` (a class, or the association of a link table) and `spo.operation`.
A failed commit or statement is not measured by the duration histograms. Other applications of the same process share the meter.

<!-- instruments:start -->
| Instrument | Unit | Kind | Tags | What |
|---|---|---|---|---|
| `spo.commit.duration` | `s` | histogram | system, layer | the time of a commit |
| `spo.query.duration` | `s` | histogram | system, layer, entity, operation | a reading statement to its last row |
| `spo.command.duration` | `s` | histogram | system, layer, entity, operation | any statement |
| `spo.commit.objects` | `{object}` | counter | system, layer, operation | objects a commit wrote |
| `spo.retry.attempts` | `{attempt}` | counter | system, layer | retries after a transient error (`RetryOnTransientError`) |
| `spo.lock.timeouts` | `{timeout}` | counter | system, layer | calls that gave up waiting for a lock |
| `spo.concurrency.conflicts` | `{conflict}` | counter | system, layer, entity | commits refused because a row changed meanwhile |
| `spo.objectspace.open` | `{objectspace}` | up-down counter | system, layer | open ObjectSpaces |
| `spo.cache.hits` | `{lookup}` | counter | none | statement or query plan found |
| `spo.cache.misses` | `{lookup}` | counter | none | looked up and not found |
| `spo.cache.uncacheable` | `{statement}` | counter | none | statements that cannot be cached |
| `spo.cache.evictions` | `{entry}` | counter | none | entries pushed out by newer ones |
| `spo.batch.executed` | `{batch}` | counter | system, layer, entity, operation | statements or batches of several rows |
| `spo.batch.rows` | `{row}` | histogram | system, layer, entity, operation | rows of each of them |
| `spo.batch.reruns` | `{rerun}` | counter | system, layer, entity, operation | failed batches written again row by row to name the row |
| `spo.batch.reruns.passed` | `{rerun}` | counter | system, layer, entity, operation | re-runs in which every row passed: the commit was refused |
| `spo.batch.fallbacks` | `{row}` | counter | system, layer, entity, operation | rows written one at a time because they cannot be batched |
<!-- instruments:end -->

## Warnings that find slow code

- **Slow statement** (2401): a statement slower than `SlowStatementThreshold` (1 second by default; zero switches it off). It is said once for
  a statement text and then at every tenth run. Without a trace nothing is timed.
- **Repeated statement** (2400): one ObjectSpace ran the same reading statement more often than `RepeatedStatementThreshold` (10 by default;
  0 switches it off): the usual sign of loading related objects one at a time. The line names the association or delayed property when known.

Both name the entity and the SQL text without values. The options are listed in [Configuration](configuration.md#diagnostics-options).

Source: `TraceTests`, `ActivityTests`, `MetricsTests`, `SlowStatementTests`, `RepeatedStatementWarningTests`, `ValueLoggingTests`,
`LoggerEventTests`, `LoggerTraceTests`, `DiagnosticsReferenceTests` (the tables above against the code's lists).
