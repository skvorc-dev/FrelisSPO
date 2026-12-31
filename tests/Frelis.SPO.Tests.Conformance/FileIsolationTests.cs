using System.Text;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("5a2e9c17-4b80-4d36-9f21-8c7d3e6a1b01")]
public partial class FiFiltered : SPOBaseObject
{
    [SpoField(1)] public bool Closed { get => field; set => SetPropertyValue(nameof(Closed), ref field, value); }

    [SpoField(2), SpoAssociation("FiFiltered-Photo")] public partial SpoImage? Photo { get; set; }

    [SpoGlobalFilter("open")]
    public static SpoFilter OpenOnly { get; } = SpoFilter.FromLambda<FiFiltered>(x => !x.Closed);
}

public sealed class FiFilteredModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [FiFiltered.SpoMetadata];
}

[SpoEntity("5a2e9c17-4b80-4d36-9f21-8c7d3e6a1b02")]
[SpoCompanyOwned]
public partial class FiCompany : SPOBaseObject
{
    [SpoField(1), SpoAssociation("FiCompany-Photo")] public partial SpoImage? Photo { get; set; }
}

public sealed class FiCompanyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [FiCompany.SpoMetadata];
}

/// <summary>
/// Card P1.F5d.8 (D-90): a file row carries none of its owner's rules, so a declared restriction on an owner is refused with the model, a
/// rule of the context refuses a direct read before any statement, and the tenant isolates files as it isolates every table.
/// </summary>
public abstract class FileIsolationTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly FcStore store = new();

    private sealed class OnlyMine : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && type.ClrName == FoCard.SpoMetadata.ClrName && context.UserId == "limited"
                ? SpoFilter.FromLambda<FoCard>(x => x.Name == "mine")
                : null;
    }

    private sealed class HideName : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            context.UserId == "limited" && type.ClrName == FoCard.SpoMetadata.ClrName && field.Number == 1 && operation == SpoOperation.Read
                ? SpoFieldGrant.Denied
                : SpoFieldGrant.Granted;
    }

    private SpoModel Model(Action<SpoModelBuilder>? configure = null, bool tenants = false)
    {
        var builder = new SpoModelBuilder().AddModule<FoModule>().UseFileStorage<FcStores>(f => f.AddDatabase(FcStores.Main).Default(FcStores.Main));
        if (tenants)
            builder.UseTenantMode();
        configure?.Invoke(builder);
        var model = builder.Build(NewProvider());
        using (var connection = OpenConnection())
            connection.EnsureSchema(model.Schema, SpoSchemaMode.CreateOrCheck);
        return model;
    }

    private ISpoObjectSpace As(SpoModel model, string user, Guid tenant = default) =>
        Db.OpenObjectSpace(model, new SpoObjectSpaceOptions
        {
            Context = SpoExecutionContext.Create(b =>
            {
                b.UserId = user;
                if (tenant != default)
                    b.TenantId = tenant;
            }),
        });

    private static async Task<(Guid Card, Guid Photo)> Saved(ISpoObjectSpace space)
    {
        var card = space.CreateObject<FoCard>();
        card.Name = "mine";
        card.Photo = await SpoImage.FromStreamAsync(space, new MemoryStream(Png()), "a.png");
        await space.CommitChangesAsync();
        return (card.Id, card.Photo.Id);
    }

    private static byte[] Png() => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, .. "IHDR"u8, 0, 0, 0, 1, 0, 0, 0, 1, 8, 2, 0, 0, 0];

    [ConformanceFact]
    public void AnOwnerWithAGlobalFilterOrOwnersOfBothKindsInCompanyModeAreRefusedWithTheModel()
    {
        static string Refused(SpoModelBuilder builder, Frelis.SPO.Abstractions.Providers.ISpoProvider provider) =>
            Assert.Throws<SpoModelException>(() => builder.Build(provider)).Code;

        Assert.Equal(SpoModelException.FileOwnerFiltered, Refused(new SpoModelBuilder().AddModule<FiFilteredModule>().UseFileStorage<FcStores>(), NewProvider()));
        // Card P1.F5d.12: one file table serves every owner, so it is company-owned for all of them or for none.
        Assert.Equal(SpoModelException.FileOwnerCompanyOwned,
            Refused(new SpoModelBuilder().AddModule<FiCompanyModule>().AddModule<FoModule>().UseCompanyMode().UseFileStorage<FcStores>(), NewProvider()));
        // Either kind alone is fine.
        new SpoModelBuilder().AddModule<FiCompanyModule>().UseCompanyMode().UseFileStorage<FcStores>().Build(NewProvider());
        new SpoModelBuilder().AddModule<FoModule>().UseCompanyMode().UseFileStorage<FcStores>().Build(NewProvider());
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARuleOnAnOwnerRefusesADirectReadOfItsFilesAndNotTheReadThroughIt(bool field)
    {
        var model = Model(b =>
        {
            if (field)
                b.UseFieldAccess(new HideName());
            else
                b.UseQueryFilter(new OnlyMine());
        });
        Guid card, photo;
        using (var space = As(model, "all"))
            (card, photo) = await Saved(space);

        using (var all = As(model, "all"))
            Assert.NotNull(all.GetObjectByKey<SpoImage>(photo));
        using var limited = As(model, "limited");
        foreach (var direct in new Action[]
        {
            () => limited.GetObjectByKey<SpoImage>(photo),
            () => limited.Query<SpoImage>().ToList(),
            () => limited.Query<SpoImage>().Count(),
            () => limited.Query<SpoImage>().Any(x => x.Id == photo),
            () => limited.FindObject<SpoImage>(x => x.Id == photo),
            () => limited.Query<SpoImage>().ExecuteUpdate(s => s.Set(x => x.FileName, "taken.png")),
        })
            Assert.Equal(SpoObjectSpaceException.FileReadRestricted, Assert.Throws<SpoObjectSpaceException>(direct).Code);
        var owner = limited.GetObjectByKey<FoCard>(card)!;
        Assert.Equal("a.png", owner.Photo!.FileName);
    }

    private sealed class OwnerWriteRule : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Update && type.ClrName == FoCard.SpoMetadata.ClrName && context.UserId == "limited"
                ? SpoFilter.FromLambda<FoCard>(x => x.Name == "editable")
                : null;
    }

    [ConformanceFact]
    public async Task ReplacingAFileRequiresPermissionToUpdateItsOwner()
    {
        var model = Model(b => b.UseQueryFilter(new OwnerWriteRule()));
        Guid cardId, originalPhoto;
        using (var seed = As(model, "editor"))
            (cardId, originalPhoto) = await Saved(seed);

        using (var limited = As(model, "limited"))
        {
            var card = limited.GetObjectByKey<FoCard>(cardId)!;
            card.Photo = await SpoImage.FromStreamAsync(limited, new MemoryStream(Png()), "replacement.png");
            var denied = await Assert.ThrowsAsync<SpoAccessDeniedException>(() => limited.CommitChangesAsync());
            Assert.Equal((SpoWriteOperation.Update, SpoAccessDeniedException.RowFilter), (denied.Operation, denied.ReasonCode));
        }

        Guid newPhoto;
        using (var editor = As(model, "editor"))
        {
            var card = editor.GetObjectByKey<FoCard>(cardId)!;
            Assert.Equal(originalPhoto, card.Photo!.Id);
            Assert.Equal("a.png", card.Photo.FileName);
            var replacement = await SpoImage.FromStreamAsync(editor, new MemoryStream(Png()), "replacement.png");
            card.Photo = replacement;
            await editor.CommitChangesAsync();
            newPhoto = replacement.Id;
        }

        using var reader = As(model, "editor");
        var stored = reader.GetObjectByKey<FoCard>(cardId)!.Photo!;
        Assert.NotEqual(originalPhoto, stored.Id);
        Assert.Equal(newPhoto, stored.Id);
        Assert.Equal("replacement.png", stored.FileName);
    }

    private sealed class Sink : ISpoServerChangeSink
    {
        public List<SpoServerChanges> Received { get; } = [];

        public void ServerChanged(SpoServerChanges changes) => Received.Add(changes);
    }

    [ConformanceFact]
    public async Task TheServerChangeOfANewFileListsItsStoreAndItsOwner()
    {
        var sink = new Sink();
        var model = Model(b => b.UseServerChangeSink(sink));
        using var space = As(model, "a");

        await Saved(space);

        var entry = Assert.Single(Assert.Single(sink.Received).Entries, static e => e.EntityId == SpoImage.SpoMetadata.Id.Value);
        var names = entry.Fields.Select(f => SpoImage.SpoMetadata.Properties.Single(p => p.Number == f.Field).ClrName).ToList();
        foreach (var expected in new[] { "Store", "OwnerType", "OwnerId", "OwnerField" })
            Assert.Contains(expected, names);
        Assert.Equal("Main", entry.Fields.Single(f => f.Field == 5).Value);
    }

    [ConformanceFact]
    public async Task AnotherTenantSeesNeitherTheFileNorItsContent()
    {
        var model = Model(tenants: true);
        var (one, two) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        Guid photo;
        using (var space = As(model, "a", one))
            (_, photo) = await Saved(space);

        Assert.Contains(model.Schema.Tables, static t => t.Name == "spo_image" && t.Columns.Any(static c => c.Name.Contains("tenant", StringComparison.OrdinalIgnoreCase)));
        Assert.Contains(model.Schema.Tables, static t => t.Name == "spo_image_content" && t.Columns.Any(static c => c.Name.Contains("tenant", StringComparison.OrdinalIgnoreCase)));
        // One owner per file inside a tenant: the index leads with the tenant.
        Assert.Contains(model.Schema.Tables.Single(static t => t.Name == "spo_image").Indexes,
            static i => i.IsUnique && i.Columns.Count == 4 && i.Columns[0].Contains("tenant", StringComparison.OrdinalIgnoreCase));
        using (var other = As(model, "b", two))
        {
            Assert.Null(other.GetObjectByKey<SpoImage>(photo));
            Assert.Empty(other.Query<SpoImage>().ToList());
        }
        using var own = As(model, "a", one);
        var mine = own.GetObjectByKey<SpoImage>(photo)!;
        await mine.VerifyAsync();
    }

    private static readonly Guid CompanyA = new("0195f3a0-0000-7000-8000-0000000000ca");
    private static readonly Guid CompanyB = new("0195f3a0-0000-7000-8000-0000000000cb");
    private static readonly Guid CompanyTenant = new("0195f3a0-0000-7000-8000-00000000000a");

    private SpoModel CompanyModel(bool tenants)
    {
        var builder = new SpoModelBuilder().AddModule<FiCompanyModule>().UseCompanyMode()
            .UseFileStorage<FcStores>(f => f.AddDatabase(FcStores.Main).Default(FcStores.Main));
        if (tenants)
            builder.UseTenantMode();
        var model = builder.Build(NewProvider());
        using (var connection = OpenConnection())
            connection.EnsureSchema(model.Schema, SpoSchemaMode.CreateOrCheck);
        return model;
    }

    // An ObjectSpace whose current company is the first; the others are active too.
    private ISpoObjectSpace InCompany(SpoModel model, Guid current, params Guid[] alsoActive) =>
        Db.OpenObjectSpace(model, SpoExecutionContext.Create(b =>
        {
            if (model.TenantMode)
                b.TenantId = CompanyTenant;
            b.CurrentCompanyId = current;
            foreach (var company in alsoActive)
                b.ActiveCompanyIds.Add(company);
        }));

    private static async Task<(Guid Owner, Guid Photo)> SavedForCompany(ISpoObjectSpace space, string name = "a.png")
    {
        var owner = space.CreateObject<FiCompany>();
        owner.Photo = await SpoImage.FromStreamAsync(space, new MemoryStream(Png()), name);
        await space.CommitChangesAsync();
        return (owner.Id, owner.Photo.Id);
    }

    private int Rows(string table, string where) => Convert.ToInt32(Db.Scalar($"SELECT COUNT(*) FROM \"{table}\" WHERE {where}"), System.Globalization.CultureInfo.InvariantCulture);

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFileAndItsPiecesTakeTheCompanyOfTheirOwner(bool tenants)
    {
        var model = CompanyModel(tenants);
        using (var space = InCompany(model, CompanyA))
            await SavedForCompany(space);
        using (var space = InCompany(model, CompanyB))
            await SavedForCompany(space, "b.png");

        Assert.Equal(1, Rows("spo_image", $"\"FileName\" = 'a.png' AND \"CompanyId\" = {Db.GuidLiteral(CompanyA)}"));
        Assert.Equal(1, Rows("spo_image", $"\"FileName\" = 'b.png' AND \"CompanyId\" = {Db.GuidLiteral(CompanyB)}"));
        Assert.Equal(1, Rows("spo_image_content", $"\"CompanyId\" = {Db.GuidLiteral(CompanyA)}"));
        Assert.Equal(1, Rows("spo_image_content", $"\"CompanyId\" = {Db.GuidLiteral(CompanyB)}"));
    }

    [ConformanceFact]
    public async Task AFileOfCompanyAIsNotSeenWhileTheCurrentCompanyIsBButThroughItsOwnerItIs()
    {
        var model = CompanyModel(tenants: false);
        Guid owner, photo;
        using (var space = InCompany(model, CompanyA))
            (owner, photo) = await SavedForCompany(space);

        using (var other = InCompany(model, CompanyB))
        {
            Assert.Null(other.GetObjectByKey<SpoImage>(photo));
            Assert.Null(other.FindObject<SpoImage>(x => x.Id == photo));
            Assert.Empty(other.Query<SpoImage>().ToList());
            Assert.Equal(0, other.Query<SpoImage>().Count());
            Assert.False(other.Query<SpoImage>().Any(x => x.Id == photo));
            Assert.Equal(0, other.Query<SpoImage>().ExecuteUpdate(s => s.Set(x => x.FileName, "taken.png")));
            Assert.Null(other.GetObjectByKey<FiCompany>(owner));
        }
        Assert.Equal(1, Rows("spo_image", "\"FileName\" = 'a.png'"));
        // Company A is active too: the owner is seen, and its file through it, with content.
        using var both = InCompany(model, CompanyB, CompanyA);
        var seen = both.GetObjectByKey<FiCompany>(owner)!;
        Assert.Equal("a.png", seen.Photo!.FileName);
        await seen.Photo.VerifyAsync();
        using var content = await seen.Photo.OpenReadAsync();
        Assert.Equal(Png().Length, content.Length);
    }

    [ConformanceFact]
    public async Task ANewFileOfAnOwnerOfAnotherActiveCompanyHasTheCompanyOfTheOwner()
    {
        var model = CompanyModel(tenants: false);
        Guid owner;
        using (var space = InCompany(model, CompanyA))
            (owner, _) = await SavedForCompany(space);

        using (var space = InCompany(model, CompanyB, CompanyA))
        {
            var card = space.GetObjectByKey<FiCompany>(owner)!;
            card.Photo = await SpoImage.FromStreamAsync(space, new MemoryStream(Png()), "new.png");
            await space.CommitChangesAsync();
        }

        Assert.Equal(1, Rows("spo_image", $"\"FileName\" = 'new.png' AND \"CompanyId\" = {Db.GuidLiteral(CompanyA)}"));
        Assert.Equal(0, Rows("spo_image", $"\"CompanyId\" = {Db.GuidLiteral(CompanyB)}"));
        Assert.Equal(0, Rows("spo_image_content", $"\"CompanyId\" = {Db.GuidLiteral(CompanyB)}"));
    }
}
