using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Abstractions.Updates;

namespace Frelis.SPO.Tests.SQLite;

// The model of an application that ships and is updated (card P1.F9.10). The classes are the newest release; an older release is their
// metadata without what it did not have yet (the ClrName of a property finds its slot, so the same classes write an older database).

/// <summary>A country every company of the tenant shares.</summary>
[SpoEntity("1f0d6b84-5a2e-4c71-9a3b-7d2e8c4a9001")]
public partial class AlCountry : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(60)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

/// <summary>A company's customer: a unique code, money, a reference, and the columns later releases add.</summary>
[SpoCompanyOwned]
[SpoEntity("1f0d6b84-5a2e-4c71-9a3b-7d2e8c4a9002")]
[SpoIndex(nameof(Code), Unique = true)]
public partial class AlCustomer : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = "";

    // Release 5 renames the column from "Name" and keeps the property and its field number.
    [SpoField(2), SpoMaxLength(80), SpoColumn("DisplayName")] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoField(3), SpoPrecision(18, 2)] public decimal CreditLimit { get => field; set => SetPropertyValue(nameof(CreditLimit), ref field, value); }

    [SpoField(4), SpoAssociation("AlCustomer-Country")] public partial AlCountry? Country { get; set; }

    // Release 2, with a default for the rows that are there.
    [SpoField(5)] public int Rating { get => field; set => SetPropertyValue(nameof(Rating), ref field, value); }

    // Release 6, filled by an update script.
    [SpoField(6), SpoMaxLength(80)] public string? SearchName { get => field; set => SetPropertyValue(nameof(SearchName), ref field, value); }
}

/// <summary>An invoice with a gap-free number per company and year.</summary>
[SpoCompanyOwned]
[SpoEntity("1f0d6b84-5a2e-4c71-9a3b-7d2e8c4a9003")]
[SpoIndex(nameof(Year))]
public partial class AlInvoice : SPOBaseObject
{
    [SpoField(1), SpoAssociation("AlInvoice-Customer")] public partial AlCustomer? Customer { get; set; }

    [SpoField(2)] public int Year { get => field; set => SetPropertyValue(nameof(Year), ref field, value); }

    [SpoField(3), SpoSequential(SeriesBy = new[] { nameof(Year) })] public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }

    [SpoField(4), SpoPrecision(18, 2)] public decimal Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }
}

/// <summary>A table release 3 adds, with a reference to an invoice.</summary>
[SpoCompanyOwned]
[SpoEntity("1f0d6b84-5a2e-4c71-9a3b-7d2e8c4a9004")]
public partial class AlPayment : SPOBaseObject
{
    [SpoField(1), SpoAssociation("AlPayment-Invoice")] public partial AlInvoice? Invoice { get; set; }

    [SpoField(2), SpoPrecision(18, 2)] public decimal Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }

    [SpoField(3), SpoMaxLength(20)] public string Method { get => field; set => SetPropertyValue(nameof(Method), ref field, value); } = "";
}

/// <summary>The releases of the application.</summary>
internal static class AlRelease
{
    /// <summary>The newest release; it has an update script and no migration.</summary>
    public const int Last = 7;

    /// <summary>The version of the newest migration a release ships: release 7 changes data only.</summary>
    public static long Version(int release) => Math.Min(release, 6);

    public static IEnumerable<EntityMetadata> Entities(int release)
    {
        yield return AlCountry.SpoMetadata;
        yield return Customer(release);
        yield return release >= 4 ? AlInvoice.SpoMetadata : Copy(AlInvoice.SpoMetadata, static p => p, withIndexes: false);
        if (release >= 3)
            yield return AlPayment.SpoMetadata;
    }

    private static EntityMetadata Customer(int release) => Copy(AlCustomer.SpoMetadata, p => p.ClrName switch
    {
        nameof(AlCustomer.Rating) when release < 2 => null,
        nameof(AlCustomer.SearchName) when release < 6 => null,
        nameof(AlCustomer.Code) when release < 5 => With(p, maxLength: 20),
        nameof(AlCustomer.Name) when release < 5 => With(p, column: "Name"),
        _ => p,
    });

    private static PropertyMetadata With(PropertyMetadata p, int? maxLength = null, string? column = null) =>
        new(p.Number, p.ClrName, p.ClrType, p.IsNullable, p.EnumUnderlyingType, p.GetValue, p.SetValue, p.EnumMembers, column ?? p.ColumnName)
        {
            Precision = p.Precision,
            Scale = p.Scale,
            MaxLength = maxLength ?? p.MaxLength,
            Sequential = p.Sequential,
            ReferencedType = p.ReferencedType,
        };

    private static EntityMetadata Copy(EntityMetadata m, Func<PropertyMetadata, PropertyMetadata?> change, bool withIndexes = true) =>
        new(m.Id, m.ClrName, m.Properties.Select(change).OfType<PropertyMetadata>(), m.CreateInstance, m.TableName, m.BaseObject, m.TablePrefix)
        {
            Associations = m.Associations,
            Indexes = withIndexes ? m.Indexes : [],
            CompanyOwned = m.CompanyOwned,
            Hooks = m.Hooks,
            HookSides = m.HookSides,
        };
}

/// <summary>What the update scripts of the releases share: a place to interrupt them, and a record of their runs.</summary>
internal static class AlScripts
{
    /// <summary>Called at the end of a script, inside its transaction; a test throws here, or copies the files as a killed process leaves them.</summary>
    public static readonly AsyncLocal<Action<string>?> Interrupt = new();

    public const string TrimNames = "r5-trim-names";
    public const string SearchNames = "r6-search-names";
    public const string RaiseLimits = "r7-raise-limits";

    public static IEnumerable<ISpoUpdateScript> Of(int release)
    {
        if (release >= 5)
            yield return new TrimNamesScript();
        if (release >= 6)
            yield return new SearchNamesScript();
        if (release >= 7)
            yield return new RaiseLimitsScript();
    }

    private static void Done(string id) => Interrupt.Value?.Invoke(id);

    // Before the rename: the old column name is still there, so raw SQL (a system ObjectSpace; the unit is named in the statement).
    private sealed class TrimNamesScript : ISpoUpdateScript
    {
        public string Id => TrimNames;

        public string Description => "Trims customer names.";

        public int Order => 1;

        public SpoUpdatePhase Phase => SpoUpdatePhase.BeforeSchema;

        public void Run(SpoUpdateContext context)
        {
            context.ObjectSpace.ExecuteSql(
                $"UPDATE \"AlCustomer\" SET \"Name\" = trim(\"Name\") WHERE \"TenantId\" = {context.TenantId!.Value} AND \"CompanyId\" = {context.CompanyId!.Value}",
                new SpoSqlWriteOptions { AcceptUnfiltered = true, Reason = "Update script before a rename." });
            Done(Id);
        }
    }

    private sealed class SearchNamesScript : ISpoUpdateScript
    {
        public string Id => SearchNames;

        public string Description => "Fills the search name.";

        public int Order => 1;

        public SpoUpdatePhase Phase => SpoUpdatePhase.AfterSchema;

        public void Run(SpoUpdateContext context)
        {
            foreach (var customer in context.ObjectSpace.Query<AlCustomer>().ToList())
                customer.SearchName = customer.Name.ToUpperInvariant();
            context.ObjectSpace.CommitChanges();
            Done(Id);
        }
    }

    // Not idempotent on purpose: a second run is visible in the data.
    private sealed class RaiseLimitsScript : ISpoUpdateScript
    {
        public string Id => RaiseLimits;

        public string Description => "Raises every credit limit by one.";

        public int Order => 2;

        public SpoUpdatePhase Phase => SpoUpdatePhase.AfterSchema;

        public void Run(SpoUpdateContext context)
        {
            foreach (var customer in context.ObjectSpace.Query<AlCustomer>().ToList())
                customer.CreditLimit += 1.00m;
            context.ObjectSpace.CommitChanges();
            Done(Id);
        }
    }
}

// One module class per release, as one binary per release has one; all of them keep the application's one migration stream.
internal abstract class AlReleaseModule(int release) : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => AlRelease.Entities(release);

    public string Stream => "app";

    public IEnumerable<ISpoUpdateScript> UpdateScripts => AlScripts.Of(release);
}

internal sealed class AlRelease1Module() : AlReleaseModule(1);

internal sealed class AlRelease2Module() : AlReleaseModule(2);

internal sealed class AlRelease3Module() : AlReleaseModule(3);

internal sealed class AlRelease4Module() : AlReleaseModule(4);

internal sealed class AlRelease5Module() : AlReleaseModule(5);

internal sealed class AlRelease6Module() : AlReleaseModule(6);

internal sealed class AlRelease7Module() : AlReleaseModule(7);
