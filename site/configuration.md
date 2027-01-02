# Configuration

<!-- spo-feature: data_layer_configuration -->
Available since `0.1.0-alpha.3`. Current pre-release: `0.1.0-alpha.11`.

A data layer can be set up from `IConfiguration`, such as `appsettings.json` or environment variables, through the
`Frelis.SPO.Hosting` package. It can also be set up in code; see [Data layers](data-layers.md).

**Experimental.** The API may still change before the developer preview ([API stability](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/api-stability.md)).

## One full example

```json
{
  "ConnectionStrings": {
    "Main": "Host=db;Database=app;Username=app"
  },
  "Spo": {
    "Mode": "Direct",
    "Database": "postgresql",
    "ConnectionStringName": "Main",
    "SchemaMode": "RequireCurrent",
    "LockWait": "00:00:05",
    "ExplicitLoading": false,
    "Options": {
      "SchemaChangeCounter": "true"
    },
    "Archive": {
      "Database": "sqlite",
      "ConnectionString": "Data Source=archive.db"
    }
  }
}
```

```csharp
var definition = new SpoModelBuilder().AddModule<CustomerModule>().AddModule<ArchiveModule>().Define();
services.AddSpo(definition, configuration);                                              // section "Spo"
services.AddSpo("archive", definition.Subset<ArchiveModule>(), configuration);           // section "Spo:archive"
```

## Keys

Keys ignore case. A value that is empty counts as not set.

| Key | Values | Meaning |
|---|---|---|
| `Mode` | `Direct` | The layer talks to the database. `AddSpo` refuses `Remote` (`SPO1137`). For a remote client, register `AddSpoMiddleTierClient` as shown in [Middle tier](middle-tier.md#set-up-the-client). |
| `Database` | `sqlite`, `postgresql`, `sqlserver` | The provider, by the key its package registers. If you choose no provider in code, set this key. An unknown provider gives `SPO1133`. It names the setting and lists the registered provider keys. |
| `ConnectionString` | text | Given to the provider as it is. |
| `ConnectionStringName` | a name | A name in the configuration's `ConnectionStrings` section. A name that is not there is `SPO1140`. Set either this or `ConnectionString`; setting both is `SPO1139`. |
| `SchemaMode` | `CreateOrCheck`, `CheckOnly`, `Migrate`, `RequireCurrent` | How the layer treats the database when it activates ([Migrations](migrations.md)). |
| `LockWait` | `[d.]hh:mm:ss[.fffffff]` | How long a transaction waits for a lock, from 0 to 24.20:31:23.647. The time part is required: `10` alone would mean ten days, so it is refused. |
| `ExplicitLoading` | `true`, `false` | `true` turns lazy loading off for the layer's ObjectSpaces. |
| `AllowSystemObjectSpace` | `true`, `false` | `true` lets the host create system ObjectSpaces on the layer; `false` is the default and `CreateSystemObjectSpace` is then `SPO1131`. |
| `MaxPageSize` | whole number, 1 or more | The largest page size of `ToPage` and `ToPageAfter` (1000 by default). |
| `Cursor:Keys` | list of base64 keys | The keys that sign `ToPageAfter` cursors: 1 to 8 keys of 32 to 1024 bytes, no two the same. The first signs, every one verifies, so to rotate put the new key first and keep the old one until its cursors are gone. Keep them in a secret store. A bad key is `SPO1138` and the message never shows it. Without keys one random key lives in the process, and cursors then stop working after a restart. |
| `Options` | a section | The provider's own settings, passed to its factory. SQLite takes `PoolConnections` (`true` by default). PostgreSQL takes `SchemaChangeCounter` (`false` by default), `MaintenanceDatabase` (`postgres` by default), and the non-negative integer `MaxAutoPrepare` (50 by default, 0 to disable). SQL Server takes no additional settings here. An unknown provider setting is `SPO1135`. `Options:ConnectionString` counts as a connection string too, so setting it together with `ConnectionString` is `SPO1139`. |

A value that cannot be read is `SPO1138`. The message names the key and the expected format, never the value.

## Tenant keys

The section `Keys` of a layer chooses where the root keys of the tenants come from, for fields marked `[SpoGdpr]` or `[SpoPrivacy]` ([Personal-data fields](personal-data.md)). In code the same is `UseTenantKeys(provider)`.

| Key | Values | Meaning |
|---|---|---|
| `Keys:Provider` | `Configuration` (default), `Database` | `Configuration` reads the root keys from this section, at every use, so a reload is followed. `Database` keeps them in the table `spo_tenant_keys`. Another value is `SPO1138`. |
| `Keys:Root` | base64 text of 32 bytes | The root key without tenant mode. Only with `Configuration`. |
| `Keys:Tenants:<tenant id>` | base64 text of 32 bytes | The root key of one tenant. Only with `Configuration`. |
| `Keys:ServerKey` | base64 text of 32 bytes | With `Database`: wraps the roots stored in the database. Without it they are stored as they are and a warning is logged at every start. |

A root key is a secret: keep it in a secret store or an environment variable, never in a file in the repository. **A lost root key means lost data.** Text that is not base64 or not 32 bytes is as good as no key for that tenant. No message shows a key.

## File settings

The section `Files` of a layer shapes the file tables and the limits of files ([Files and images](files.md)). It is read only by the
`AddSpo` overloads that take a `SpoModelBuilder` instead of a definition made earlier, because some keys change the tables and so must be read before the model is defined.
Another overload refuses the section with `SPO1136`: a definition made earlier cannot take it, and nothing is ignored silently. A model without `UseFileStorage` refuses it too.

| Key | Values | Meaning |
|---|---|---|
| `Files:SoftDelete:File`, `Files:SoftDelete:Image` | `true`, `false` | Soft delete of the `SpoFile` or `SpoImage` family. |
| `Files:Versioning:File`, `Files:Versioning:Image` | `true`, `false` | The row version of the family. |
| `Files:MaxSize` | `500`, `64KB`, `20MB`, `1GB` | The largest content of any file. |
| `Files:MaxPixels` | whole number of at least 1 | The most pixels an image may declare. |
| `Files:AllowedTypes` | list of media types, or one | `application/pdf`, or a family as `image/*`. |
| `Files:StagingRoot` | a full folder path | Where large content waits until the commit. |
| `Files:Stores:<name>:Root` | a full folder path | A file-system store for the member `<name>` of the application's store enum, unless the code registered that member. |

The order of precedence is the code of `UseFileStorage`, then the configuration, then the model-wide `UseSoftDelete` and `UseVersioning`: a switch, the staging folder or a store that the code set is not changed by the configuration. Limits only add up, so the stricter of the code and the configuration holds. A value that cannot be read is `SPO1138`, an unknown key, or a store name that is not in the enum, is `SPO1136`.

## The unknown-key rule

Every key in a layer's section must be one of the keys above, at any depth. A typo, or a value nested where a plain value belongs,
is `SPO1136`, and `SpoConfigurationException.Key` holds the full path. The check runs when the factory is first resolved, not
when `AddSpo` is called, because a section can hold the sections of named layers that are registered later. A section that
belongs to no registered layer is an unknown key.

## Connection strings are never logged

No Frelis SPO message, log line, trace event or exception contains a connection string or any part of one. That includes values
from configuration. A driver failure while a layer opens is `SPO1132`: it names the layer, the setting and the type of the driver's
exception, and the driver's exception stays as `InnerException`. Keep the connection string itself in a secret store, an
environment variable or user secrets, and refer to it with `ConnectionStringName`.

## Speed options

Set in code per data layer (`SpoDataLayerOptions`); a value left `null` takes the definition's. See [Speed](performance.md).

| Option | Default | What |
|---|---|---|
| `StatementCacheSize` | 1 024 | shapes kept per partition of the layer's statement cache; 0 switches it off |
| `BatchSize` | 100 on PostgreSQL and SQL Server, 1 on SQLite | the most rows of one statement of a commit; 1 writes row by row |

## Code after configuration

In code, prefer `SpoHostingOptions.DataLayer` for data-layer settings. `SchemaMode`, `LockWait`, `ExplicitLoading`,
`Availability` and `MaxPageSize` on `SpoHostingOptions` address the same settings on `DataLayer`. The last
assignment wins, whichever path it uses. Both `Availability` paths return the same options instance.

Each `AddSpo` overload takes an optional `configure` callback that runs after the section is read and can change anything:

```csharp
services.AddSpo(definition, configuration, configure: o =>
{
    o.LockWait = TimeSpan.FromSeconds(2);
    o.UseScopeContext(sp => sp.GetRequiredService<MyExecutionContext>());
});
```

To choose the provider in code, set `o.Database = null` and call one of the provider's `Use…` extensions, for example
`o.DataLayer.UsePostgreSql(dataSource)`. Choosing a provider both ways is an error that names the layer.
When a layer has no `Database` key, any top-level connection string or provider options left over from configuration
are ignored. Where Warning logging is enabled, the factory logs one warning for that layer with the ignored setting names. A connection string
chosen by `ConnectionStringName` appears there as `ConnectionString`.

Source: `ConfigurationReaderTests` and `AddSpoTests` (Hosting tests).

## Diagnostics options

Set in code, on the model definition (`SpoModelBuilder.Use…`) or per data layer (`SpoDataLayerOptions`); see [Logging, spans and metrics](diagnostics.md).

| Option | Default | What |
|---|---|---|
| `UseTrace(trace)` | none (with `AddSpo` in a host with logging: the logger) | every statement and commit to your `ISpoTrace` |
| `StatementSpans` | on for SQLite, off for PostgreSQL and SQL Server | a span per statement under the operation's span |
| `SlowStatementThreshold` | 1 second | warns about a slower statement; zero switches it off |
| `RepeatedStatementThreshold` | 10 | warns about a statement one ObjectSpace repeats more often; 0 switches it off |
| `LogRuntimeSqlText()` | off | shows the text of raw statements built as a `string` |
| `LogParameterValues()` | off | shows parameter values, redacted; one warning is logged |
