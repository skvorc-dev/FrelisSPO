using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Xml.Linq;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Core.Model;
using Npgsql;
using Frelis.SPO.Provider.PostgreSQL;
using Frelis.SPO.Provider.SQLite;

// The generator and the IDE actions ship together with their translations, without Roslyn workspace runtime dependencies.
var packages = Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>()
    .First(a => a.Key == "PackagesDirectory").Value!;
var corePackage = Directory.GetFiles(packages, "Frelis.SPO.Core.*.nupkg").Single();
using (var archive = ZipFile.OpenRead(corePackage))
{
    const string analyzerPath = "analyzers/dotnet/cs";
    foreach (var name in new[] { "Frelis.SPO.Generators", "Frelis.SPO.CodeFixes" })
    {
        var paths = new[] { $"{analyzerPath}/{name}.dll", $"{analyzerPath}/de/{name}.resources.dll",
            $"{analyzerPath}/hr/{name}.resources.dll", $"{analyzerPath}/es/{name}.resources.dll" };
        foreach (var path in paths)
            if (archive.GetEntry(path) is null)
            {
                Console.Error.WriteLine($"Package smoke test failed: {path} is missing from the Core package.");
                return 1;
            }
    }

    using var nuspec = archive.Entries.Single(entry => entry.Name.EndsWith(".nuspec", StringComparison.Ordinal)).Open();
    if (XDocument.Load(nuspec).Descendants().Any(element => element.Name.LocalName == "dependency"
        && element.Attribute("id")?.Value is { } id
        && (id.StartsWith("Microsoft.CodeAnalysis", StringComparison.Ordinal) || id.StartsWith("System.Composition", StringComparison.Ordinal))))
    {
        Console.Error.WriteLine("Package smoke test failed: IDE dependencies leaked into the Core package.");
        return 1;
    }
}

// A shared in-memory database lives as long as one connection is open, so the first ObjectSpace keeps it alive.
const string ConnectionString = "Data Source=FrankenSmoke;Mode=Memory;Cache=Shared";

var model = new SpoModelBuilder().AddModule<SmokeModule>().Build(new SqliteProvider());

using var writer = model.OpenObjectSpace(ConnectionString);
var note = writer.CreateObject<Note>("smoke-note");
note.Text = "smoke";
writer.CommitChanges();

// A second ObjectSpace has an empty identity map, so GetObjectByKey reads the row from the database.
using var reader = model.OpenObjectSpace(ConnectionString);
var loaded = reader.GetObjectByKey<Note>(note.Id);
if (loaded?.Text != "smoke")
{
    Console.Error.WriteLine("Package smoke test failed: the row was not read back.");
    return 1;
}

Console.WriteLine("Package smoke test passed (SQLite): one row written and read through the packages.");

// Both provider packages registered their keys through the generated initializer (P1.F9.2); an unknown key lists them, sorted.
try
{
    using var unknown = SpoDataLayers.Create(d => d.Default(new SpoModelBuilder().AddModule<SmokeModule>().Define(),
        o => o.UseProvider("nosuch", Frelis.SPO.Abstractions.Providers.SpoProviderSettings.FromConnectionString(ConnectionString))));
    Console.Error.WriteLine("Package smoke test failed: an unknown provider key was accepted.");
    return 1;
}
catch (SpoModelException error) when (error.Code == SpoModelException.UnknownProviderKey)
{
    if (!error.Message.Contains("postgresql, sqlite", StringComparison.Ordinal))
    {
        Console.Error.WriteLine("Package smoke test failed: the unknown-key error does not list postgresql, sqlite.");
        return 1;
    }
}

Console.WriteLine("Package smoke test passed (provider keys): postgresql and sqlite are registered.");

// The id registry ships wired through the package (card P1.F2c-2.1a): build/Frelis.SPO.Core.props in the Core package adds the
// registry file (SpoIdRegistryPath overrides where it is looked for) and makes SpoIdRegistry visible to the compiler. A
// malformed file is the one thing this wiring can show, so a tiny consumer is built against the freshly packed packages.
using (var archive = ZipFile.OpenRead(corePackage))
{
    if (!archive.Entries.Any(e => e.FullName == "build/Frelis.SPO.Core.props"))
    {
        Console.Error.WriteLine("Package smoke test failed: build/Frelis.SPO.Core.props is not in the Core package.");
        return 1;
    }
}

var registryVersion = Path.GetFileName(corePackage)["Frelis.SPO.Core.".Length..^".nupkg".Length];
var consumer = Path.Combine(Path.GetTempPath(), "spo-registry-smoke-" + Guid.NewGuid().ToString("N"));
try
{
    Directory.CreateDirectory(Path.Combine(consumer, "Registry"));
    // A registry in a subfolder is not found by walking up from the project folder: only SpoIdRegistryPath makes the compiler read it.
    File.WriteAllText(Path.Combine(consumer, "Registry", "spo-ids.json"), "{\"version\":2,\"records\":[]}");
    File.WriteAllText(Path.Combine(consumer, "nuget.config"), $$"""
        <?xml version="1.0" encoding="utf-8"?>
        <configuration>
          <packageSources>
            <clear />
            <add key="artifacts" value="{{packages}}" />
            <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
          </packageSources>
          <packageSourceMapping>
            <packageSource key="artifacts">
              <package pattern="Frelis.SPO.*" />
            </packageSource>
            <packageSource key="nuget.org">
              <package pattern="*" />
            </packageSource>
          </packageSourceMapping>
        </configuration>
        """);
    File.WriteAllText(Path.Combine(consumer, "SmokeRegistry.csproj"), $$"""
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net10.0</TargetFramework>
            <Nullable>enable</Nullable>
            <ImplicitUsings>enable</ImplicitUsings>
          </PropertyGroup>
          <ItemGroup>
            <PackageReference Include="Frelis.SPO.Core" Version="{{registryVersion}}" />
          </ItemGroup>
        </Project>
        """);
    File.WriteAllText(Path.Combine(consumer, "SmokeRegistry.cs"), "namespace SmokeRegistry;\n");

    // No property: the file in the subfolder is not found, so nothing is read (mode Off).
    var plain = BuildConsumer(consumer);
    if (plain.Code != 0 || plain.Text.Contains("SPO0097", StringComparison.Ordinal))
    {
        Console.Error.WriteLine($"Package smoke test failed: without the path override the registry must not be read, exit {plain.Code}.");
        return 1;
    }

    // The override makes the file an additional file; no SpoIdRegistry set: the default mode is Warn, so one warning, build green.
    var warned = BuildConsumer(consumer, "SpoIdRegistryPath=Registry/spo-ids.json");
    if (warned.Code != 0 || !warned.Text.Contains("warning SPO0097", StringComparison.Ordinal))
    {
        Console.Error.WriteLine($"Package smoke test failed: a found registry with no mode must be one warning SPO0097, exit {warned.Code}.");
        return 1;
    }

    // Off silences the file.
    var off = BuildConsumer(consumer, "SpoIdRegistryPath=Registry/spo-ids.json", "SpoIdRegistry=Off");
    if (off.Code != 0 || off.Text.Contains("SPO0097", StringComparison.Ordinal))
    {
        Console.Error.WriteLine($"Package smoke test failed: SpoIdRegistry=Off must read no registry, exit {off.Code}.");
        return 1;
    }

    // Enforce makes the same diagnostic an error, so the build fails.
    var enforced = BuildConsumer(consumer, "SpoIdRegistryPath=Registry/spo-ids.json", "SpoIdRegistry=Enforce");
    if (enforced.Code == 0 || !enforced.Text.Contains("error SPO0097", StringComparison.Ordinal))
    {
        Console.Error.WriteLine($"Package smoke test failed: SpoIdRegistry=Enforce must fail the build with error SPO0097, exit {enforced.Code}.");
        return 1;
    }
    Console.WriteLine("Package smoke test passed (registry): the props finds the file, the override works, Warn warns and Enforce errors.");
}
finally
{
    try { Directory.Delete(consumer, true); } catch (IOException) { }
}

// Builds the consumer in its folder with MSBuild properties on the command line; the text carries the build log.
static (int Code, string Text) BuildConsumer(string folder, params string[] properties)
{
    var start = new ProcessStartInfo("dotnet", "build --nologo " + string.Join(" ", properties.Select(property => "-p:" + property)))
    {
        WorkingDirectory = folder,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
    };
    using var process = Process.Start(start)!;
    var error = process.StandardError.ReadToEndAsync();
    var text = process.StandardOutput.ReadToEnd() + error.Result;
    process.WaitForExit();
    return (process.ExitCode, text);
}


// The PostgreSQL provider is checked only when a server is given (FRANKENSPO_PG); a throwaway table prefix keeps the run apart from other data.
var pg = Environment.GetEnvironmentVariable("FRANKENSPO_PG");
if (string.IsNullOrWhiteSpace(pg))
{
    Console.WriteLine("PostgreSQL package smoke test skipped: set FRANKENSPO_PG to a connection string to run it.");
    return 0;
}

var prefix = "pkgsmoke_" + Guid.NewGuid().ToString("N")[..8] + "_";
await using var dataSource = NpgsqlDataSource.Create(pg);
try
{
    var pgModel = new SpoModelBuilder().UseTablePrefix(prefix).AddModule<SmokeModule>().Build(new PostgreSqlProvider(dataSource));
    using var pgWriter = pgModel.OpenObjectSpace();
    var pgNote = pgWriter.CreateObject<Note>("smoke-note");
    pgNote.Text = "smoke";
    pgWriter.CommitChanges();

    using var pgReader = pgModel.OpenObjectSpace();
    if (pgReader.GetObjectByKey<Note>(pgNote.Id)?.Text != "smoke")
    {
        Console.Error.WriteLine("Package smoke test failed: the PostgreSQL row was not read back.");
        return 1;
    }

    Console.WriteLine("Package smoke test passed (PostgreSQL): one row written and read through the packages.");
    return 0;
}
finally
{
    await using var cleanup = await dataSource.OpenConnectionAsync();
    await using var tables = new NpgsqlCommand("SELECT table_name FROM information_schema.tables WHERE table_schema = current_schema() AND starts_with(table_name, @p)", cleanup);
    tables.Parameters.AddWithValue("p", prefix);
    var names = new List<string>();
    await using (var rows = await tables.ExecuteReaderAsync())
        while (await rows.ReadAsync())
            names.Add(rows.GetString(0));
    foreach (var name in names)
    {
        await using var drop = new NpgsqlCommand("DROP TABLE IF EXISTS " + new NpgsqlCommandBuilder().QuoteIdentifier(name), cleanup);
        await drop.ExecuteNonQueryAsync();
    }
}

[SpoEntity("4d0c1f8e-2a6b-4c3d-9e7f-5a1b2c3d4e61")]
public partial class Note : SPOObject<string>
{
    [SpoField(2)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
}

public sealed class SmokeModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [Note.SpoMetadata];
}
