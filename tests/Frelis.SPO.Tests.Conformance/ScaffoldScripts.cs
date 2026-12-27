using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// The scaffolder without a database (card P1.F9.4b): the scripts of the golden files, which the provider test projects compare, and the
/// checks every provider's script must pass. The model has the application prefix <c>app_</c>, so the scripts show it on tables and on
/// index names of the convention, while the C# names have none (D-56).
/// </summary>
public static class ScaffoldScripts
{
    private const string Prefix = "app_";

    /// <summary>The scaffold of a golden case for <paramref name="provider"/>, release 1 to release 2 (the whole model for <c>create</c>).</summary>
    public static SpoMigrationScaffoldResult Run(string name, ISpoProvider provider)
    {
        var before = ScaffoldCases.Before(name);
        var previous = before is null ? null : Scaffold(before, provider, null, 1).Snapshot;
        var result = Scaffold(ScaffoldCases.Current(), provider, previous, before is null ? 1 : 2);
        Assert.Empty(result.Refused);
        // The same model gives the same text on every run.
        var again = Scaffold(ScaffoldCases.Current(), provider, previous, before is null ? 1 : 2);
        Assert.Equal((result.MigrationCode, result.Script, result.Snapshot), (again.MigrationCode, again.Script, again.Snapshot));
        return result;
    }

    /// <summary>The company-mode cases (card P1.F10.5b): the golden names of <see cref="Company"/>.</summary>
    public static readonly string[] CompanyCases = ["company-create", "company-new-tables", "company-new-tables-tenant"];

    /// <summary>
    /// The scaffold of a company-mode case for <paramref name="provider"/>: <c>company-create</c> creates the whole model in tenant and
    /// company mode; <c>company-new-tables</c> adds the order and branch tables to a first release in company mode, and
    /// <c>company-new-tables-tenant</c> does the same in tenant and company mode.
    /// </summary>
    public static SpoMigrationScaffoldResult Company(string name, ISpoProvider provider)
    {
        SpoModelBuilder Full() => new SpoModelBuilder().AddModule<CompanySchemaModule>().UseCompanyMode();
        SpoModelBuilder First() => new SpoModelBuilder().AddModule<CompanyFirstReleaseModule>().UseCompanyMode();
        var result = name switch
        {
            "company-create" => Scaffold(Full().UseTenantMode(), provider, null, 1),
            "company-new-tables" => Scaffold(Full(), provider, Scaffold(First(), provider, null, 1).Snapshot, 2),
            "company-new-tables-tenant" => Scaffold(Full().UseTenantMode(), provider, Scaffold(First().UseTenantMode(), provider, null, 1).Snapshot, 2),
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };
        Assert.Empty(result.Refused);
        return result;
    }

    /// <summary>The hierarchy cases (card P1.F2b.3): the golden names of <see cref="Hierarchy"/>.</summary>
    public static readonly string[] HierarchyCases = ["hierarchy-create", "hierarchy-first-derived"];

    /// <summary>
    /// The scaffold of a hierarchy case for <paramref name="provider"/>: <c>hierarchy-create</c> creates the mixed chain (a root with a
    /// parent-table class, an own table and a parent-table class stored in it); <c>hierarchy-first-derived</c> adds the first derived class to a
    /// root that is there, which adds the type column with the root's id as the default for existing rows.
    /// </summary>
    public static SpoMigrationScaffoldResult Hierarchy(string name, ISpoProvider provider)
    {
        var result = name switch
        {
            "hierarchy-create" => Scaffold(new SpoModelBuilder().AddModule<HierarchySchemaModule>(), provider, null, 1),
            "hierarchy-first-derived" => Scaffold(new SpoModelBuilder().AddModule<HierarchySecondReleaseModule>(), provider,
                Scaffold(new SpoModelBuilder().AddModule<HierarchyFirstReleaseModule>(), provider, null, 1).Snapshot, 2),
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };
        Assert.Empty(result.Refused);
        return result;
    }

    /// <summary>The company switch cases (card P1.F10.5c-1, D-159): the golden names of <see cref="CompanySwitch"/>.</summary>
    public static readonly string[] CompanySwitchCases = ["company-mark", "company-unmark"];

    /// <summary>
    /// The scaffold of a company switch in tenant mode: <c>company-mark</c> goes from the classes shared, without company mode, to the
    /// company-owned model (the counter table's column on, then the mark); <c>company-unmark</c> goes back (the unmark, then the column off).
    /// </summary>
    public static SpoMigrationScaffoldResult CompanySwitch(string name, ISpoProvider provider)
    {
        SpoModelBuilder Owned() => new SpoModelBuilder().AddModule<CompanySchemaModule>().UseCompanyMode().UseTenantMode();
        SpoModelBuilder Shared() => new SpoModelBuilder().AddModule<CompanySchemaTestsPlainModule>().UseTenantMode();
        var result = name switch
        {
            "company-mark" => Scaffold(Owned(), provider, Scaffold(Shared(), provider, null, 1).Snapshot, 2),
            "company-unmark" => Scaffold(Shared(), provider, Scaffold(Owned(), provider, null, 1).Snapshot, 2),
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };
        Assert.Empty(result.Refused);
        return result;
    }


    /// <summary>The switches of a model with a view: the golden names of <see cref="ViewSwitch"/>.</summary>
    public static readonly string[] ViewSwitchCases = ["view-tenant-on", "view-tenant-off", "view-company-mark", "view-company-unmark"];

    /// <summary>The scaffold of a tenant or company switch of a model whose view reads a class the switch rebuilds.</summary>
    public static SpoMigrationScaffoldResult ViewSwitch(string name, ISpoProvider provider)
    {
        SpoModelBuilder Owned() => new SpoModelBuilder().AddModule<CompanyViewModule>().UseCompanyMode().UseTenantMode();
        SpoModelBuilder Shared() => new SpoModelBuilder().AddModule<CompanyPlainViewModule>();
        // Without the application prefix of the other cases.
        SpoMigrationScaffoldResult Step(SpoModelBuilder builder, string? previous, long version) => SpoMigrationScaffolder.Scaffold(builder.Define(), provider,
            previous, new SpoMigrationScaffoldOptions { Version = version, Name = version == 1 ? "Initial" : "Change", Namespace = "Sample.Migrations" });
        SpoMigrationScaffoldResult Change(SpoModelBuilder from, SpoModelBuilder to) => Step(to, Step(from, null, 1).Snapshot, 2);
        var result = name switch
        {
            "view-tenant-on" => Change(Shared(), Shared().UseTenantMode()),
            "view-tenant-off" => Change(Shared().UseTenantMode(), Shared()),
            "view-company-mark" => Change(Shared().UseTenantMode(), Owned()),
            "view-company-unmark" => Change(Owned(), Shared().UseTenantMode()),
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };
        Assert.Empty(result.Refused);
        return result;
    }

    /// <summary>Scaffolds a prefixed view with reference joins after its tables already exist.</summary>
    public static SpoMigrationScaffoldResult PrefixedView(ISpoProvider provider, bool tenant = false)
    {
        var before = new SpoModelBuilder().AddModule<VmReferenceTablesModule>();
        var after = new SpoModelBuilder().AddModule<VmReferenceViewModule>();
        if (tenant)
        {
            before.UseTenantMode();
            after.UseTenantMode();
        }
        var result = Scaffold(after, provider, Scaffold(before, provider, null, 1).Snapshot, 2);
        Assert.Empty(result.Refused);
        Assert.Equal(SpoMigrationOperationKind.CreateView, Assert.Single(result.Operations).Kind);
        return result;
    }

    /// <summary>A company mark with a reference that has no foreign key: the golden names of <see cref="SuppressedReference"/>.</summary>
    public static readonly string[] SuppressedReferenceCases = ["suppressed-reference-new-table", "suppressed-reference-added"];

    /// <summary>The scaffold of a migration whose reference index is created behind the company switch.</summary>
    public static SpoMigrationScaffoldResult SuppressedReference(string name, ISpoProvider provider)
    {
        SpoModelBuilder Builder(SrRelease release)
        {
            SrModule.Next.Value = release;
            return new SpoModelBuilder().AddModule<SrModule>().UseCompanyMode();
        }

        var after = new SrRelease(ForeignKey: false, SourceOwned: true);
        var before = name switch
        {
            "suppressed-reference-new-table" => new SrRelease(ForeignKey: false, Source: false),
            "suppressed-reference-added" => new SrRelease(ForeignKey: false, Reference: false),
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };
        var previous = Scaffold(Builder(before), provider, null, 1).Snapshot;
        var result = Scaffold(Builder(after), provider, previous, 2);
        Assert.Empty(result.Refused);
        return result;
    }

    /// <summary>
    /// The first migration of a model in tenant and company mode adds the foreign keys of the tables it creates before it turns tenant
    /// mode on, so the switch rebuilds them with the tenant column, behind the keys they refer to; a foreign key added after the switch
    /// would refer to a key the table no longer has, which PostgreSQL and SQL Server refuse (card P1.F10.5b).
    /// </summary>
    public static void ForeignKeysAreAddedBeforeTheTenantSwitch(ISpoProvider provider)
    {
        var lines = Company("company-create", provider).Script.Split('\n');
        var foreignKeys = lines.Select((line, at) => (line, at)).Where(static l => l.line.Contains(" FOREIGN KEY ", StringComparison.Ordinal)).ToList();
        var tenantSwitch = Array.FindIndex(lines, static l => l.StartsWith("-- EnableTenantMode", StringComparison.Ordinal));
        Assert.NotEmpty(foreignKeys);
        Assert.True(tenantSwitch >= 0);
        Assert.All(foreignKeys, key => Assert.True(key.at < tenantSwitch, "Added after the tenant switch: " + key.line));
    }

    private static SpoMigrationScaffoldResult Scaffold(SpoModelBuilder builder, ISpoProvider provider, string? previous, long version) =>
        SpoMigrationScaffolder.Scaffold(builder.UseTablePrefix(Prefix).Define(), provider, previous,
            new SpoMigrationScaffoldOptions { Version = version, Name = version == 1 ? "Initial" : "Change", Namespace = "Sample.Migrations" });

    /// <summary>
    /// Hostile names in a previous snapshot (quotes, semicolons, comments) never reach the C# or the script: the snapshot is refused
    /// (SPO1143). A model cannot carry such a name at all, since every name is a validated identifier.
    /// </summary>
    public static void HostileNamesInAPreviousSnapshotAreRefused(ISpoProvider provider)
    {
        var valid = Scaffold(ScaffoldCases.Before("add-property")!, provider, null, 1).Snapshot;
        Assert.Contains("\"table\":\"ScNote\"", valid, StringComparison.Ordinal);
        Assert.Contains("\"column\":\"Code\"", valid, StringComparison.Ordinal);
        string[] hostile = ["Sc\\\"Note", "ScNote\\\"; DROP TABLE ScShelf; --", "ScNote; DROP TABLE ScShelf", "ScNote -- x", "ScNote/* x */", "Sc'Note", "Sc]Note", "Sc`Note"];
        foreach (var name in hostile)
        {
            foreach (var json in new[]
            {
                valid.Replace("\"table\":\"ScNote\"", "\"table\":\"" + name + "\"", StringComparison.Ordinal),
                valid.Replace("\"column\":\"Code\"", "\"column\":\"" + name + "\"", StringComparison.Ordinal),
            })
            {
                var error = Assert.Throws<SpoModelException>(() => SpoMigrationScaffolder.Scaffold(ScaffoldCases.Current().UseTablePrefix(Prefix).Define(), provider, json,
                    new SpoMigrationScaffoldOptions { Version = 2, Name = "Change" }));
                Assert.Equal(SpoModelException.ScaffoldSnapshotInvalid, error.Code);
                Assert.DoesNotContain("DROP", error.Message, StringComparison.Ordinal);
            }
        }
        // Not JSON, another format, and a field number that refers to nothing are refused the same way.
        foreach (var json in new[] { "not json", "{}", valid.Replace("\"primaryKey\":[", "\"primaryKey\":[99,", StringComparison.Ordinal) })
            Assert.Equal(SpoModelException.ScaffoldSnapshotInvalid, Assert.Throws<SpoModelException>(() => SpoMigrationScaffolder.Scaffold(
                ScaffoldCases.Current().Define(), provider, json, new SpoMigrationScaffoldOptions { Version = 2, Name = "Change" })).Code);
    }

    /// <summary>Table and column names that are SQL keywords appear quoted in the provider's way, and nowhere bare.</summary>
    public static void KeywordNamesAreQuoted(ISpoProvider provider, string quotedTable, string quotedColumn)
    {
        var script = Run("create", provider).Script;
        Assert.Contains(quotedTable, script, StringComparison.Ordinal);
        Assert.Contains(quotedColumn, script, StringComparison.Ordinal);
        Assert.DoesNotContain(" app_Order ", script, StringComparison.Ordinal);
        Assert.DoesNotContain(" Select ", script, StringComparison.Ordinal);
    }
}
