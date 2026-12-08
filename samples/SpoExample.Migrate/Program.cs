using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Hosting;
using SpoExample.Module;

// The one supported way to migrate without a middle tier: an explicit step the application runs at install, at upgrade or
// as its own command, never at ordinary startup. The application's normal start uses SchemaMode RequireCurrent and refuses an old
// database; this step brings the database up to date.
var configuration = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json")
    .Build();

var definition = new SpoModelBuilder().AddModule<SampleModule>().Define();
await using var services = new ServiceCollection().AddSpo(definition, configuration).BuildServiceProvider();
var factory = services.GetRequiredService<ISpoObjectSpaceFactory>();

var before = await factory.GetMigrationStatusAsync();
Print("Before", before);

switch (before.State)
{
    case SpoMigrationState.Current:
        Console.WriteLine("Nothing pending: the database is current.");
        return 0;
    case SpoMigrationState.Empty or SpoMigrationState.Pending:
        Console.WriteLine(before.State == SpoMigrationState.Empty ? "Installing the schema..." : "Applying the pending migrations...");
        // SQLite releases its temporary update lock file when this call exits.
        await factory.MigrateAsync();
        var after = await factory.GetMigrationStatusAsync();
        Print("After", after);
        return after.State == SpoMigrationState.Current ? 0 : 1;
    default:
        // Not under migrations, newer than this application, a changed migration: a person decides, the step changes nothing.
        Console.Error.WriteLine($"Not migrated: the database is {before.State}.");
        return 1;
}

static void Print(string when, SpoMigrationStatus status)
{
    Console.WriteLine($"{when}: {status.State}");
    foreach (var stream in status.Streams)
        Console.WriteLine($"  stream {stream.Stream}: at {stream.CurrentVersion?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"}, latest {stream.LatestVersion}, pending {stream.PendingCount}");
}
