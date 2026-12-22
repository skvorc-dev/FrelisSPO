using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000000d71"), SpoDataSubject]
public partial class BpsPerson : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoGdpr] public string Email { get => field; set => SetPropertyValue(nameof(Email), ref field, value); } = "";
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000000d72")]
public partial class BpsDoc : SPOBaseObject
{
    [SpoField(1)] public string Plain { get => field; set => SetPropertyValue(nameof(Plain), ref field, value); } = "";
    [SpoField(2)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
    [SpoField(3)] public byte[]? PlainBytes { get => field; set => SetPropertyValue(nameof(PlainBytes), ref field, value); }
    [SpoField(4), SpoGdpr] public string Personal { get => field; set => SetPropertyValue(nameof(Personal), ref field, value); } = "";
    [SpoField(5), SpoPrivacy] public string? Secret { get => field; set => SetPropertyValue(nameof(Secret), ref field, value); }
    [SpoField(6), SpoPrivacy] public int Pay { get => field; set => SetPropertyValue(nameof(Pay), ref field, value); }
    [SpoField(7), SpoPrivacy] public int? Bonus { get => field; set => SetPropertyValue(nameof(Bonus), ref field, value); }
    [SpoField(8), SpoPrivacy] public byte[]? Blob { get => field; set => SetPropertyValue(nameof(Blob), ref field, value); }
    [SpoField(9), SpoAssociation("BpsDoc-Person")] public partial BpsPerson? Person { get; set; }
}

public sealed class BpsModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [BpsPerson.SpoMetadata, BpsDoc.SpoMetadata];
}

/// <summary>
/// An encrypted value is never read by the right side of a bulk assignment: it would copy the stored ciphertext, or a value computed from
/// it, into another column. Every form of the right side is <c>SPO1013</c> naming the property, before any statement.
/// </summary>
public abstract class BulkProtectedSourceTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string Marker = "MARKER-bulk-source-4b1d";

    private static readonly byte[] RootKey = [.. Enumerable.Range(23, 32).Select(static i => (byte)i)];

    private readonly RecordingTrace trace = new();

    private sealed class FixedRoot : ISpoTenantKeyProvider
    {
        public byte[]? GetRootKey(Guid tenantId) => (byte[])RootKey.Clone();

        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) => ValueTask.FromResult(GetRootKey(tenantId));
    }

    private ISpoObjectSpace Seeded()
    {
        var model = new SpoModelBuilder().AddModule<BpsModule>().UseTablePrefix("bps_").UseTrace(trace)
            .UseTenantKeys(new FixedRoot(), TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(10)).Build(NewProvider());
        using (var seed = Open(model))
        {
            var person = seed.CreateObject<BpsPerson>();
            (person.Name, person.Email) = ("p", Marker);
            var doc = seed.CreateObject<BpsDoc>();
            (doc.Plain, doc.Number, doc.PlainBytes, doc.Personal, doc.Secret, doc.Pay, doc.Bonus, doc.Blob, doc.Person) =
                ("plain", 5, [1], Marker, Marker, 7, 8, [2], person);
            seed.CommitChanges();
        }
        return Open(model);
    }

    private void Refused(ISpoObjectSpace space, string property, Func<SpoSetBuilder<BpsDoc>, SpoSetBuilder<BpsDoc>> set)
    {
        trace.Clear();
        var failure = Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<BpsDoc>().ExecuteUpdate(set));
        Assert.Equal("SPO1013", failure.Code);
        Assert.Contains("'" + property + "'", failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Marker, failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(trace.Entries, static e => e.Command is { } command && command.Sql.Contains("UPDATE", StringComparison.Ordinal));
    }

    [ConformanceFact]
    public void ADirectProtectedMemberIsRefused()
    {
        using var space = Seeded();
        Refused(space, "Personal", s => s.Set(x => x.Plain, x => x.Personal));
        Refused(space, "Secret", s => s.Set(x => x.Plain, x => x.Secret!));
        Refused(space, "Pay", s => s.Set(x => x.Number, x => x.Pay));
        Refused(space, "Bonus", s => s.Set(x => x.Number, x => x.Bonus!.Value));
        Refused(space, "Blob", s => s.Set(x => x.PlainBytes, x => x.Blob));
        var doc = Assert.Single(space.Query<BpsDoc>().ToList());
        Assert.Equal(("plain", 5), (doc.Plain, doc.Number));
        Assert.Equal([1], doc.PlainBytes);
    }

    [ConformanceFact]
    public void EveryFormThatReadsAProtectedMemberIsRefused()
    {
        using var space = Seeded();
        Refused(space, "Secret", s => s.Set(x => x.Plain, x => x.Secret ?? "none"));
        Refused(space, "Secret", s => s.Set(x => x.Plain, x => x.Plain ?? x.Secret!));
        Refused(space, "Personal", s => s.Set(x => x.Plain, x => x.Plain + x.Personal));
        Refused(space, "Personal", s => s.Set(x => x.Plain, x => x.Personal.ToUpper()));
        Refused(space, "Personal", s => s.Set(x => x.Plain, x => x.Personal.Substring(1, 2)));
        Refused(space, "Personal", s => s.Set(x => x.Plain, x => string.Concat(x.Plain, x.Personal)));
        Refused(space, "Secret", s => s.Set(x => x.Plain, x => (string)(object)x.Secret!));
        Refused(space, "Secret", s => s.Set(x => x.Plain, x => x.Number > 0 ? x.Secret! : x.Plain));
        Refused(space, "Secret", s => s.Set(x => x.Plain, x => x.Secret == null ? "a" : "b"));
        Refused(space, "Pay", s => s.Set(x => x.Number, x => x.Number + x.Pay));
        Refused(space, "Pay", s => s.Set(x => x.Number, x => x.Pay - 1));
        Refused(space, "Pay", s => s.Set(x => x.Number, x => x.Number * x.Pay));
        Refused(space, "Pay", s => s.Set(x => x.Number, x => (int)(long)x.Pay));
        Refused(space, "Bonus", s => s.Set(x => x.Number, x => x.Bonus ?? 0));
        Refused(space, "Bonus", s => s.Set(x => x.Number, x => x.Bonus.GetValueOrDefault()));
        Refused(space, "Personal", s => s.Set(x => x.Number, x => x.Personal.Length));
        Refused(space, "Person.Email", s => s.Set(x => x.Plain, x => x.Person!.Email));
        Refused(space, "Person.Email", s => s.Set(x => x.Plain, x => x.Person!.Name + x.Person.Email));
        // Also behind an assignment that is fine on its own: nothing is written.
        Refused(space, "Secret", s => s.Set(x => x.Number, 9).Set(x => x.Plain, x => x.Secret!));
        Assert.Equal(("plain", 5), space.Query<BpsDoc>().ToList().Select(static d => (d.Plain, d.Number)).Single());
    }

    [ConformanceFact]
    public void APlainSourceAndAValueHeldByTheApplicationAreStillAssigned()
    {
        using var space = Seeded();
        var held = Assert.Single(space.Query<BpsDoc>().ToList());
        Assert.Equal(1, space.Query<BpsDoc>().ExecuteUpdate(s => s.Set(x => x.Number, x => x.Number + 1).Set(x => x.Plain, x => held.Secret!)));
        var doc = Assert.Single(space.Query<BpsDoc>().ToList());
        space.ReloadObject(doc);
        Assert.Equal((6, Marker), (doc.Number, doc.Plain));
    }

    [ConformanceFact]
    public void TheNameOfAFileWithEncryptedContentIsRefused()
    {
        var model = new SpoModelBuilder().AddModule<PfcModule>().UseTenantMode().UseTrace(trace)
            .UseFileStorage<PfcStores>(static f => f.AddDatabase(PfcStores.Base).Default(PfcStores.Base))
            .UseTenantKeys(new FixedRoot(), TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(10)).Build(NewProvider());
        using var space = Db.OpenObjectSpace(model, SpoExecutionContext.Create(static b => (b.UserId, b.TenantId) = ("alice", Guid.CreateVersion7())));
        trace.Clear();
        void Refused(Action update, string property)
        {
            var failure = Assert.Throws<SpoQueryNotSupportedException>(update);
            Assert.Equal("SPO1013", failure.Code);
            Assert.Contains("'" + property + "'", failure.Message, StringComparison.Ordinal);
        }

        Refused(() => space.Query<SpoFile>().ExecuteUpdate(s => s.Set(f => f.MimeType, f => f.FileName)), "FileName");
        Refused(() => space.Query<PfcPerson>().ExecuteUpdate(s => s.Set(x => x.Name, x => x.Passport!.FileName)), "Passport.FileName");
        Assert.DoesNotContain(trace.Entries, static e => e.Command is { } command && command.Sql.Contains("UPDATE", StringComparison.Ordinal));
    }
}
