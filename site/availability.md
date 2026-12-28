# Availability check and monitor

<!-- spo-feature: availability_monitor -->
Available since `0.1.0-alpha.5`. Current pre-release: `0.1.0-alpha.10`.

**Experimental.** The API may still change before the developer preview ([API stability](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/api-stability.md)).

A data layer on PostgreSQL or SQL Server can be checked at any time, and watched while the application runs. SQLite is a local file: it
always reports available and is never watched.

## Check now

```csharp
SpoAvailabilityResult result = await factory.CheckAvailabilityAsync();          // the default layer
SpoAvailabilityResult archive = await factory.CheckAvailabilityAsync("archive", cancellationToken);

if (!result.IsAvailable)
    Console.WriteLine($"{result.ErrorCode} after {result.Elapsed}");            // SPO1350
```

The check opens a pooled connection and runs `SELECT 1` with a short timeout (5 seconds). It never touches the schema. A server that
cannot be reached is a **result**, never an exception; cancelling the token throws `OperationCanceledException`. A check that is
already running for the layer is shared, so there is one check in flight per layer.

## Watch

```csharp
var monitor = factory.Availability();                  // or factory.Availability("archive")
monitor.Changed += (_, e) =>
{
    // e.State: Available, Retrying or Unavailable; e.Attempt of e.Tries; e.NextTry; e.ErrorCode; e.LastSuccess
};
monitor.Start();                                       // returns at once; the first check runs in the background
```

To wait for the initial check and its retries, call `await monitor.StartAndWaitAsync(cancellationToken)` and use the
returned state. The monitor continues watching after the call completes. Cancelling the wait stops the monitor if that
call started it. An already-running monitor keeps watching.

| Step | What happens |
|------|--------------|
| Available | One check every 120 seconds. |
| A check fails | `Changed` at once: `Retrying`, attempt 1 of 3, next try in 10 seconds. |
| Retries | After 10, 20 and 30 seconds; `Changed` before each try (attempt 2 of 3, 3 of 3). |
| The third retry fails | `Changed` with `Unavailable`. The monitor keeps checking every 120 seconds, without further events. |
| Any success | One `Changed` with `Available`. |

Real calls count too, once the monitor is started: an ObjectSpace whose connection cannot be opened because the server is unreachable
starts the retries at once, and a successful open while `Retrying` or `Unavailable` makes the state `Available`. A connection handed out
from the pool proves little and a failure in the middle of a call is not seen, so the next check corrects the state.

- **Threads.** `Changed` is raised on a thread of the monitor, one event at a time and in order, never on the thread of a database call
  and never while the monitor holds a lock. Keep the handler short; an exception in a handler is ignored.
- **No idle cost.** Nothing runs until `Start()` or `StartAndWaitAsync()`. There is no timer when nothing is watched; disposing the factory stops the monitors.
  `monitor.Stop()` stops one, and `Start()` starts it again.
- **No connection detail.** Results, events and exceptions hold the error code only (`SPO1350`), never a connection string, a host name
  or the driver's message.

## Configure

Everything is set in code, per layer:

```csharp
SpoDataLayers.Create(d => d.Default(definition, o =>
{
    o.UsePostgreSql(dataSource);
    o.Availability.CheckInterval = TimeSpan.FromSeconds(60);
    o.Availability.RetryDelays = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15)];   // two tries
    o.Availability.CheckTimeout = TimeSpan.FromSeconds(3);
    // Each of these times is at most 49 days; a longer one throws ArgumentOutOfRangeException.
    // o.Availability.Enabled = false;      // turns the monitor off
    // o.Availability.TimeProvider = fake;  // a clock for tests
}));
```

`RetryDelays` copies the delays you assign and returns a read-only list. Assign a new list to change the schedule.

With `AddSpo`, the same options are `SpoHostingOptions.Availability`.

## At start

A **generic host** (`AddSpo`) runs the check and the retries of every PostgreSQL or SQL Server layer before it starts, then activates the
layers. A database that still does not answer after the last retry fails `Host.StartAsync` with `SPO1351`, so a container or service
manager restarts the application. Cancelling the start stops the waits. The monitors keep watching while the host runs.

An **application without a host** (a desktop or mobile client) starts anyway and follows the monitor: call `factory.Availability().Start()`
and show its state. A client of a [middle tier](middle-tier.md#ping-and-availability) has the same two calls, answered by the server's anonymous
ping route.
