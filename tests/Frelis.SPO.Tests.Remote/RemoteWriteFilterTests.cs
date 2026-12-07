using System.Globalization;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Remote;

/// <summary>
/// The write filter decides over the wire as strictly as locally (card P1.F26.24): every write a local ObjectSpace refuses with the row filter
/// (SPO1168) is refused remotely with the same code, and a write the filter of its operation hides is never saved remotely, whatever the client
/// held. The server checks the row as stored, because the values a client loaded do not travel: where the row was hidden after the client loaded it
/// (SQL that keeps the version, an unversioned class), a local ObjectSpace finds no row (the concurrency error or row missing) and a remote one
/// answers SPO1168; both write nothing.
/// </summary>
/// <remarks>Derive it with the provider's <see cref="RemoteFixture"/>; each case runs on a local and a remote ObjectSpace over the same database.</remarks>
public abstract class RemoteWriteFilterTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private ProviderDatabase Local => Db is RemoteDatabase remote ? remote.Inner : throw new InvalidOperationException("Derive the remote write filter tests with a RemoteFixture.");

    private SpoModel Filtered(SpoOperation operation) =>
        new SpoModelBuilder().AddModule<HierarchyKeyedWriteModule>().UseQueryFilter(new HierarchyKeyedWriteFilterTests.Rules([operation])).Build(NewProvider());

    private string Row(Guid id) => $"\"Id\" = {Db.GuidLiteral(id)}";

    // Seeded over the wire: the served model creates its request log with the schema, which a local model then finds as an extra table.
    private (Guid Firm, Guid Memo) Seed()
    {
        using var space = Db.OpenObjectSpace(new SpoModelBuilder().AddModule<HierarchyKeyedWriteModule>().Build(NewProvider()));
        var firm = space.CreateObject<HkFirm>();
        (firm.Name, firm.Region, firm.Rating) = ("f1", "open", 10);
        var memo = space.CreateObject<HkMemo>();
        (memo.Title, memo.Rank) = ("m1", 5);
        space.CommitChanges();
        return (firm.Id, memo.Id);
    }

    private string State(Guid firm, Guid memo) => string.Join('|',
        Db.Scalar($"SELECT \"Name\" FROM \"HkParty\" WHERE {Row(firm)}"),
        Convert.ToString(Db.Scalar($"SELECT \"Rating\" FROM \"HkFirm\" WHERE {Row(firm)}"), CultureInfo.InvariantCulture),
        Convert.ToString(Db.Scalar($"SELECT \"IsDeleted\" FROM \"HkParty\" WHERE {Row(firm)}"), CultureInfo.InvariantCulture),
        Convert.ToString(Db.Scalar($"SELECT \"Rank\" FROM \"HkMemo\" WHERE {Row(memo)}"), CultureInfo.InvariantCulture),
        Convert.ToString(Db.Scalar($"SELECT count(*) FROM \"HkNote\" WHERE {Row(memo)}"), CultureInfo.InvariantCulture));

    // One write on a fresh seed, run by the space's side; the hide runs before or after the object is loaded. Returns the failure (null when
    // saved) and whether the database changed.
    private (Exception? Failure, bool Changed) Run(bool remote, SpoOperation operation, string hide, bool hideAfterLoad, Action<ISpoObjectSpace, Guid, Guid> write)
    {
        var (firm, memo) = Seed();
        var model = Filtered(operation);
        using var space = remote ? Db.OpenObjectSpace(model) : Local.OpenObjectSpace(model);
        if (!hideAfterLoad)
            Db.Execute(string.Format(CultureInfo.InvariantCulture, hide, Row(firm), Row(memo)));
        var loadedFirm = space.GetObjectByKey<HkFirm>(firm)!;
        var loadedMemo = space.GetObjectByKey<HkMemo>(memo)!;
        if (hideAfterLoad)
            Db.Execute(string.Format(CultureInfo.InvariantCulture, hide, Row(firm), Row(memo)));
        var before = State(firm, memo);
        write(space, loadedFirm.Id, loadedMemo.Id);
        var failure = Record.Exception(space.CommitChanges);
        return (failure, State(firm, memo) != before);
    }

    public static TheoryData<string, int, string, string> Writes() => new()
    {
        { "update of a firm the firms' rule hides", (int)SpoOperation.Update, "UPDATE \"HkFirm\" SET \"Rating\" = 99 WHERE {0}", "rename firm" },
        { "update of a firm the organisations' rule hides", (int)SpoOperation.Update, "UPDATE \"HkOrg\" SET \"Region\" = 'closed' WHERE {0}", "rate firm" },
        { "update of a firm the root's rule hides", (int)SpoOperation.Update, "UPDATE \"HkParty\" SET \"Name\" = 'X-hidden' WHERE {0}", "rate firm" },
        { "update of an unversioned memo", (int)SpoOperation.Update, "UPDATE \"HkMemo\" SET \"Rank\" = 99 WHERE {1}", "rank memo" },
        { "soft delete of a hidden firm", (int)SpoOperation.Delete, "UPDATE \"HkFirm\" SET \"Rating\" = 99 WHERE {0}", "delete firm" },
        { "hard delete of a hidden memo", (int)SpoOperation.Delete, "UPDATE \"HkMemo\" SET \"Rank\" = 99 WHERE {1}", "delete memo" },
    };

    private static Action<ISpoObjectSpace, Guid, Guid> Write(string name) => name switch
    {
        "rename firm" => (s, firm, _) => s.GetObjectByKey<HkFirm>(firm)!.Name = "renamed",
        "rate firm" => (s, firm, _) => s.GetObjectByKey<HkFirm>(firm)!.Rating = 20,
        "rank memo" => (s, _, memo) => s.GetObjectByKey<HkMemo>(memo)!.Rank = 6,
        "delete firm" => (s, firm, _) => s.Delete(s.GetObjectByKey<HkFirm>(firm)!),
        _ => (s, _, memo) => s.Delete(s.GetObjectByKey<HkMemo>(memo)!),
    };

    [ConformanceTheory]
    [MemberData(nameof(Writes))]
    public void AWriteTheLocalFilterDeniesIsDeniedRemotelyWithTheSameCode(string name, int operation, string hide, string write)
    {
        var local = Run(remote: false, (SpoOperation)operation, hide, hideAfterLoad: false, Write(write));
        var remote = Run(remote: true, (SpoOperation)operation, hide, hideAfterLoad: false, Write(write));

        Assert.True(local.Failure is SpoAccessDeniedException { Code: SpoAccessDeniedException.ErrorCode }, name + " locally: " + local.Failure);
        Assert.True(remote.Failure is SpoAccessDeniedException { Code: SpoAccessDeniedException.ErrorCode }, name + " remotely: " + remote.Failure);
        Assert.False(local.Changed, name);
        Assert.False(remote.Changed, name);
    }

    [ConformanceTheory]
    [MemberData(nameof(Writes))]
    public void AWriteOfARowHiddenAfterTheLoadIsNeverSavedRemotely(string name, int operation, string hide, string write)
    {
        var local = Run(remote: false, (SpoOperation)operation, hide, hideAfterLoad: true, Write(write));
        var remote = Run(remote: true, (SpoOperation)operation, hide, hideAfterLoad: true, Write(write));

        // Locally the in-memory check passes on the object as loaded and the keyed statement finds no row; the server checks the row as stored.
        Assert.True(local.Failure is SpoConcurrencyException or SpoObjectSpaceException { Code: SpoObjectSpaceException.RowMissing }, name + " locally: " + local.Failure);
        Assert.True(remote.Failure is SpoAccessDeniedException { Code: SpoAccessDeniedException.ErrorCode }, name + " remotely: " + remote.Failure);
        Assert.False(local.Changed, name);
        Assert.False(remote.Changed, name);
    }

    [ConformanceFact]
    public void AWriteTheFilterLetsThroughIsSavedOnBothSides()
    {
        foreach (var remote in new[] { false, true })
        {
            var (failure, changed) = Run(remote, SpoOperation.Update, "UPDATE \"HkFirm\" SET \"Rating\" = 10 WHERE {0}", hideAfterLoad: false, Write("rename firm"));
            Assert.Null(failure);
            Assert.True(changed);
        }
    }
}
