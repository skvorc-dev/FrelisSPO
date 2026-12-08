using System.Collections.Concurrent;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Core.Model;
using Frelis.SPO.MiddleTier;

namespace Frelis.SPO.Tests.MiddleTier;

[SpoEntity("01a9b6c0-3f21-7c4d-8e5a-2b7d9f1c0a11")]
public partial class MtInvoice : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Number { get => GetPropertyValue(nameof(Number), ref field); set => SetPropertyValue(nameof(Number), ref field, value); } = "";
}

[SpoEntity("01a9b6c0-3f21-7c4d-8e5a-2b7d9f1c0a12")]
public partial class MtCountry : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

/// <summary>
/// A commit test entity (card P1.F26.9): a sequential number, the stamps, version and soft delete of <see cref="SPOBaseObject"/>, and hooks that a
/// test steers by the order's name: <c>reject…</c> is rejected, <c>after-fail…</c> fails after the commit, and a name in <see cref="Gates"/> waits in
/// <c>OnSaving</c>, before the transaction, until the test releases it. <c>OnSavingServer</c> sets <see cref="Note"/>; <c>OnSaved</c> of a
/// <c>touch-saved…</c> order changes it again after the commit (and <c>touch-saved-fail…</c> then fails).
/// </summary>
[SpoEntity("01a9b6c0-3f21-7c4d-8e5a-2b7d9f1c0a14")]
public partial class MtOrder : SPOBaseObject
{
    /// <summary>Per order name: set when the hook is entered, and the gate it waits on.</summary>
    public static readonly ConcurrentDictionary<string, (ManualResetEventSlim Entered, ManualResetEventSlim Release)> Gates = new(StringComparer.Ordinal);

    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoSequential] public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
    [SpoField(3)] public string Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); } = "";

    protected override void OnSaving(SpoSavingContext save)
    {
        if (Name.StartsWith("reject", StringComparison.Ordinal))
            save.Reject("MT01", "Rejected by the test hook.", nameof(Name));
        if (Gates.TryGetValue(Name, out var gate))
        {
            gate.Entered.Set();
            gate.Release.Wait(TimeSpan.FromSeconds(30));
        }
    }

    protected override void OnSavingServer(SpoSavingContext save) => Note = "server:" + Name;

    protected override void OnSaved()
    {
        // Card P1.F26.20: a change after the commit, which a request never commits.
        if (Name.StartsWith("touch-saved", StringComparison.Ordinal))
            Note = "changed in OnSaved";
        if (Name.StartsWith("after-fail", StringComparison.Ordinal) || Name.StartsWith("touch-saved-fail", StringComparison.Ordinal))
            throw new InvalidOperationException("The test's OnSaved fails after the commit.");
    }
}

/// <summary>A sale with its lines, for the row budget of loads and includes (card P1.F26.19).</summary>
[SpoEntity("01a9b6c0-3f21-7c4d-8e5a-2b7d9f1c0a15")]
public partial class MtSale : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => GetPropertyValue(nameof(Name), ref field); set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("MtSale-Lines")] public partial SpoCollection<MtSaleLine> Lines { get; }
}

[SpoEntity("01a9b6c0-3f21-7c4d-8e5a-2b7d9f1c0a16")]
public partial class MtSaleLine : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Product { get => field; set => SetPropertyValue(nameof(Product), ref field, value); } = "";
    [SpoField(2), SpoAssociation("MtSale-Lines")] public partial MtSale? Sale { get; set; }
}

/// <summary>
/// A company-owned class of the company-mode model (card P1.F26.19). A new ledger named <c>spawn:N</c> creates N entries in its server-side
/// <c>OnSaving</c>, which come back as created rows of the commit answer.
/// </summary>
[SpoCompanyOwned]
[SpoEntity("01a9b6c0-3f21-7c4d-8e5a-2b7d9f1c0a17")]
public partial class MtLedger : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoHook(SpoHookSide.Server)]
    protected override void OnSaving(SpoSavingContext save)
    {
        if (!save.IsNew || !Name.StartsWith("spawn:", StringComparison.Ordinal))
            return;
        for (var i = 0; i < int.Parse(Name.AsSpan(6), System.Globalization.CultureInfo.InvariantCulture); i++)
            save.Space.CreateObject<MtLedgerEntry>().Text = "entry " + i;
    }
}

[SpoCompanyOwned]
[SpoEntity("01a9b6c0-3f21-7c4d-8e5a-2b7d9f1c0a18")]
public partial class MtLedgerEntry : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
}

/// <summary>
/// An owner for the commit route's cascade checks (card P1.F26.20): with soft delete, owning pages and files (<c>[SpoAggregated]</c>); files are the
/// base of a hierarchy with images below it.
/// </summary>
[SpoEntity("01a9b6c0-3f21-7c4d-8e5a-2b7d9f1c0a20")]
public partial class MtFolder : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("MtFolder-Pages"), SpoAggregated] public partial SpoCollection<MtPage> Pages { get; }

    [SpoAssociation("MtFolder-Files"), SpoAggregated] public partial SpoCollection<MtFile> Files { get; }
}

[SpoEntity("01a9b6c0-3f21-7c4d-8e5a-2b7d9f1c0a21")]
public partial class MtPage : SPOBaseObject
{
    [SpoField(1)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
    [SpoField(2), SpoAssociation("MtFolder-Pages")] public partial MtFolder? Folder { get; set; }
}

[SpoEntity("01a9b6c0-3f21-7c4d-8e5a-2b7d9f1c0a22")]
public partial class MtFile : SPOBaseObject
{
    [SpoField(1)] public string Path { get => field; set => SetPropertyValue(nameof(Path), ref field, value); } = "";
    [SpoField(2), SpoAssociation("MtFolder-Files")] public partial MtFolder? Folder { get; set; }
}

[SpoEntity("01a9b6c0-3f21-7c4d-8e5a-2b7d9f1c0a23"), SpoMapInheritance(SpoInheritance.ParentTable)]
public partial class MtImage : MtFile
{
    [SpoField(3)] public int Width { get => field; set => SetPropertyValue(nameof(Width), ref field, value); }
}

/// <summary>The root of an own-table hierarchy, for the answer to a reference to a row of another class (card P1.F26.28).</summary>
[SpoEntity("01a9b6c0-3f21-7c4d-8e5a-2b7d9f1c0a27")]
public partial class MtDoc : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
}

[SpoEntity("01a9b6c0-3f21-7c4d-8e5a-2b7d9f1c0a28"), SpoMapInheritance(SpoInheritance.OwnTable)]
public partial class MtMemo : MtDoc
{
    [SpoField(2)] public string Body { get => field; set => SetPropertyValue(nameof(Body), ref field, value); } = "";

    [SpoAssociation("MtShot-Image")] public partial SpoCollection<MtShot> Shots { get; }
}

/// <summary>A reference typed to the derived class MtMemo.</summary>
[SpoEntity("01a9b6c0-3f21-7c4d-8e5a-2b7d9f1c0a26")]
public partial class MtShot : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoAssociation("MtShot-Image")] public partial MtMemo? Image { get; set; }

    // A server hook that reads the reference of a shot named read-image and records what it found (card P1.F26.37).
    protected override void OnSavingServer(SpoSavingContext save)
    {
        if (Name == "read-image")
            Name = Image is null ? "image-null" : "image-found";
    }
}

/// <summary>A class without soft delete whose rows tickets refer to: deleting one with a ticket is SPO1110 (card P1.F26.20).</summary>
[SpoEntity("01a9b6c0-3f21-7c4d-8e5a-2b7d9f1c0a24")]
public partial class MtClient : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("MtTicket-Client")] public partial SpoCollection<MtTicket> Tickets { get; }
}

[SpoEntity("01a9b6c0-3f21-7c4d-8e5a-2b7d9f1c0a25")]
public partial class MtTicket : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Subject { get => field; set => SetPropertyValue(nameof(Subject), ref field, value); } = "";
    [SpoField(2), SpoAssociation("MtTicket-Client")] public partial MtClient? Client { get; set; }
}

/// <summary>The classes of the cascade and referrer model (card P1.F26.20).</summary>
public sealed class MiddleTierCascadeModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [MtFolder.SpoMetadata, MtPage.SpoMetadata, MtFile.SpoMetadata, MtImage.SpoMetadata, MtClient.SpoMetadata, MtTicket.SpoMetadata, MtDoc.SpoMetadata, MtMemo.SpoMetadata, MtShot.SpoMetadata];
}

/// <summary>An entity class that is not in the served model.</summary>
[SpoEntity("01a9b6c0-3f21-7c4d-8e5a-2b7d9f1c0a13")]
public partial class MtStranger : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

public sealed class MiddleTierModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [MtInvoice.SpoMetadata, MtCountry.SpoMetadata, MtOrder.SpoMetadata, MtSale.SpoMetadata, MtSaleLine.SpoMetadata];
}

/// <summary>The classes of the company-mode model.</summary>
public sealed class MiddleTierCompanyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [MtLedger.SpoMetadata, MtLedgerEntry.SpoMetadata, MtCountry.SpoMetadata];
}

internal static class MiddleTierModel
{
    public static readonly Guid InvoiceId = MtInvoice.SpoMetadata.Id.Value;
    public static readonly Guid CountryId = MtCountry.SpoMetadata.Id.Value;
    public static readonly Guid StrangerId = MtStranger.SpoMetadata.Id.Value;
    public static readonly Guid OrderId = MtOrder.SpoMetadata.Id.Value;
    public static readonly Guid SaleId = MtSale.SpoMetadata.Id.Value;
    public static readonly Guid SaleLineId = MtSaleLine.SpoMetadata.Id.Value;
    public static readonly Guid LedgerId = MtLedger.SpoMetadata.Id.Value;
    public static readonly Guid LedgerEntryId = MtLedgerEntry.SpoMetadata.Id.Value;
    public static readonly Guid FolderId = MtFolder.SpoMetadata.Id.Value;
    public static readonly Guid ShotId = MtShot.SpoMetadata.Id.Value;
    public static readonly Guid PageId = MtPage.SpoMetadata.Id.Value;
    public static readonly Guid FileId = MtFile.SpoMetadata.Id.Value;
    public static readonly Guid ImageId = MtImage.SpoMetadata.Id.Value;
    public static readonly Guid ClientId = MtClient.SpoMetadata.Id.Value;
    public static readonly Guid TicketId = MtTicket.SpoMetadata.Id.Value;

    /// <summary>The served model; with the request log unless a startup test leaves it out, on the given clock or the system's.</summary>
    public static SpoModelDefinition Definition(bool requestLog = true, TimeProvider? clock = null, Frelis.SPO.Core.Diagnostics.ISpoTrace? trace = null)
    {
        var builder = new SpoModelBuilder().AddModule<MiddleTierModule>();
        if (trace is not null)
            builder.UseTrace(trace);
        if (requestLog)
            builder.UseMiddleTierRequestLog();
        if (clock is not null)
            builder.UseTimeProvider(clock);
        return builder.Define();
    }

    /// <summary>A company-mode model of company-owned ledgers, with the request log and an optional trace.</summary>
    public static SpoModelDefinition CompanyDefinition(Frelis.SPO.Core.Diagnostics.ISpoTrace? trace = null)
    {
        var builder = new SpoModelBuilder().AddModule<MiddleTierCompanyModule>().UseCompanyMode().UseMiddleTierRequestLog();
        if (trace is not null)
            builder.UseTrace(trace);
        return builder.Define();
    }

    /// <summary>The cascade and referrer model, with the request log (card P1.F26.20).</summary>
    public static SpoModelDefinition CascadeDefinition() =>
        new SpoModelBuilder().AddModule<MiddleTierCascadeModule>().UseMiddleTierRequestLog().Define();

    /// <summary>A tenant-mode model of the default classes, with the request log.</summary>
    public static SpoModelDefinition TenantDefinition() =>
        new SpoModelBuilder().AddModule<MiddleTierModule>().UseTenantMode().UseMiddleTierRequestLog().Define();
}
