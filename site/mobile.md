# SQLite in a .NET MAUI app

<!-- spo-feature: sqlite_file_safety, middle_tier, trimming_aot -->
Available since `0.1.0-alpha.4.2`. Current pre-release: `0.1.0-alpha.10`.

Use local SQLite when the app needs data on one Android or iOS device and must keep working without a connection.
The examples use the Frelis SPO Core and SQLite provider packages from [First steps](first-steps.md) and a model
definition that registers your app's entities. The platform checks cover small native smoke apps. The .NET MAUI
host and its application lifecycle are outside those checks.

## Put the database in the app data directory

At startup, pass `Microsoft.Maui.Storage.FileSystem.Current.AppDataDirectory` to the factory helper below.
Rebuild the path each time the app starts. Use the app data directory for a database the app must keep, since
the operating system can clear the cache directory. If you ship a seed database with the app, copy it to the
writable directory before opening it for the first time. [MAUI file system helpers](https://learn.microsoft.com/en-us/dotnet/maui/platform-integration/storage/file-system-helpers?view=net-maui-10.0)

```csharp
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SQLite;
using Microsoft.Data.Sqlite;

static ISpoObjectSpaceFactory CreateLocalFactory(string appDataDirectory, SpoModelDefinition definition)
{
    Directory.CreateDirectory(appDataDirectory);
    var connectionString = new SqliteConnectionStringBuilder
    {
        DataSource = Path.Combine(appDataDirectory, "app.db"),
    }.ToString();

    return SpoDataLayers.Create(layers => layers.Default(definition, sqlite =>
    {
        sqlite.UseSqlite(connectionString);
        sqlite.SchemaMode = SpoSchemaMode.RequireCurrent;
    }));
}
```

Keep the factory for the app's lifetime and dispose it when the app closes. Open and dispose an ObjectSpace
for each editing or reading session. Await each operation before starting the next one on that ObjectSpace.
Use asynchronous database calls, as the mobile SQLite smoke apps do. Keep large reads off the UI path and
page lists. The platform checks do not measure UI responsiveness.

## Install and migrate on the device

Register and ship your migrations with the model. At installation or after an app update, check the database
status before opening the normal editing flow. Back up an existing database before changing it, using the
SQLite backup procedure in [Shipping an app on SQLite](shipping-sqlite-apps.md#the-update-flow).
Keep ObjectSpaces closed during the update. The following code runs in the app's migration step after that backup.

```csharp
var status = await factory.GetMigrationStatusAsync(cancellationToken: cancellationToken);
if (status.State is SpoMigrationState.Empty or SpoMigrationState.Pending)
    await factory.MigrateAsync(cancellationToken: cancellationToken);
```

Check the status again after migration and open the normal app flow when it is current. If migration fails,
keep the editing flow closed and retain the backup. Ordinary startup with `RequireCurrent` refuses an old
schema without applying migrations. A fresh install with migrations uses the same explicit migration step.
See [Migrations](migrations.md) for registering the initial schema and later changes. Migrating a device's
existing data is an app-level test separate from the mobile checksum runs.

## Trimming and Native AOT

| Target | Checked in this repository |
| --- | --- |
| Android | Trimmed Release on an `android-x64` emulator at API level 36. The local SQLite scenario uses async calls. |
| iOS | Advisory Native AOT check on an arm64 iOS simulator. The native app verifies that dynamic code is unavailable and runs the same SQLite scenario. |
| Android middle-tier sample | Separate build script with an optional AOT build. Running it on a phone is a manual step. |

Use generated metadata and typed queries in trimmed builds. Build your own app for each target you ship and
verify the complete startup and update flow with your entity model and actual devices. See the exact scenarios
and settings in [Trimming and Native AOT](aot.md#android-and-webassembly-smoke-checks) and [Platforms](platforms.md).

## Offline data and the middle tier

A local SQLite ObjectSpace can work with its own data while the device is offline. A remote ObjectSpace uses the
middle tier's HTTP API, and its reads and saves require a reachable server. Use the async API for the mobile
middle-tier client, where synchronous database calls produce `SPO1091`.

If the app uses both, keep the local database and the remote factory separate. An app that caches shared data
or lets users edit it offline must define its own cache, upload queue, and conflict handling. Frelis SPO does
not supply offline synchronization between the device database and the middle tier. Keep the database password
on the server and use the server's permissions for shared data. See [Middle tier](middle-tier.md).

The SQLite file and its backup are readable by anyone who can read the files. Use the platform's storage controls
for sensitive content. For database backup, connection pools and SQLite file limits, see
[Shipping an app on SQLite](shipping-sqlite-apps.md).
