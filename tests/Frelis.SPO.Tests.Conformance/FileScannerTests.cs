using System.Text;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A test scanner that does what it is told, and counts.</summary>
public sealed class FcScanner : ISpoSyncFileScanner
{
    public Func<string, SpoFileScanResult> Answer { get; set; } = static _ => SpoFileScanResult.Clean;

    public bool Hangs { get; set; }

    public int Scans { get; private set; }

    public SpoFileScanResult Scan(Stream content, SpoFileScanContext file)
    {
        Scans++;
        Assert.False(content.CanWrite);
        using var reader = new StreamReader(content, leaveOpen: true);
        return Answer(reader.ReadToEnd());
    }

    public Task<SpoFileScanResult> ScanAsync(Stream content, SpoFileScanContext file, CancellationToken cancellationToken) =>
        Hangs ? new TaskCompletionSource<SpoFileScanResult>().Task : Task.FromResult(Scan(content, file));
}

/// <summary>Card P1.F5d.6 (D-90): new content is scanned while it is taken in, and a refusal, a failure or a hang keeps it out.</summary>
public abstract class FileScannerTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly FcStore store = new();
    private readonly FcScanner scanner = new();

    private SpoModel Model()
    {
        var model = new SpoModelBuilder().AddModule<FoModule>()
            .UseFileStorage<FcStores>(f => f.Add(FcStores.Main, store).Add(FcStores.Other, new FcStore()).Default(FcStores.Main).UseScanner(scanner))
            .Build(NewProvider());
        using (var connection = OpenConnection())
            connection.EnsureSchema(model.Schema, SpoSchemaMode.CreateOrCheck);
        return model;
    }

    private static MemoryStream Bytes(string text) => new(Encoding.UTF8.GetBytes(text));

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARefusalAndAFailureKeepTheContentOutAndSayNothingOfIt(bool async)
    {
        var model = Model();
        using var space = Open(model);
        Task<SpoFile> Take() => async ? SpoFile.FromStreamAsync(space, Bytes("secret words"), "a.txt") : Task.FromResult(SpoFile.FromStream(space, Bytes("secret words"), "a.txt"));

        scanner.Answer = static _ => SpoFileScanResult.Rejected("virus.test-1");
        var refused = await Assert.ThrowsAsync<SpoFileRejectedException>(Take);
        scanner.Answer = static text => throw new InvalidOperationException("cannot read " + text);
        var failed = await Assert.ThrowsAsync<SpoFileRejectedException>(Take);

        Assert.Equal((SpoFileRejection.RefusedByScanner, "virus.test-1", "SPO1627"), (refused.Reason, refused.ScanReason, refused.Code));
        Assert.Equal((SpoFileRejection.ScannerFailed, "SPO1628"), (failed.Reason, failed.Code));
        // A scanner that answers nothing is not one that said yes.
        scanner.Answer = static _ => null!;
        var silent = await Assert.ThrowsAsync<SpoFileRejectedException>(Take);

        Assert.Equal(SpoFileRejection.ScannerFailed, silent.Reason);
        Assert.DoesNotContain("secret", failed.ToString(), StringComparison.Ordinal);
        Assert.Empty(space.ModifiedObjects);
        await space.CommitChangesAsync();
        Assert.Equal((0, 0), (store.Content.Count, store.Writes));
    }

    [ConformanceFact]
    public async Task AScannerThatNeverAnswersIsEndedByTheCallTimeout()
    {
        var model = Model();
        scanner.Hangs = true;
        using var space = Db.OpenObjectSpace(model, new SpoObjectSpaceOptions { Timeout = TimeSpan.FromMilliseconds(200) });

        await Assert.ThrowsAnyAsync<Exception>(() => SpoFile.FromStreamAsync(space, Bytes("x"), "a.txt")).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Empty(space.ModifiedObjects);
        await space.CommitChangesAsync();
        Assert.Equal((0, 0), (store.Content.Count, store.Writes));
        scanner.Hangs = false;
        Assert.NotNull(await SpoFile.FromStreamAsync(space, Bytes("x"), "a.txt")); // the ObjectSpace is not left busy
    }

    [ConformanceFact]
    public async Task ACopyAndAMoveDoNotScanAgain()
    {
        var model = Model();
        using var space = Open(model);
        var card = space.CreateObject<FoCard>();
        card.Name = "card";
        var file = await SpoFileBase.CreateFromStreamAsync<FoAttachment>(space, Bytes("once"), "a.txt", CancellationToken.None);
        file.Card = card;
        await space.CommitChangesAsync();

        var copy = await file.CopyAsync(space);
        copy.Card = card;
        await space.CommitChangesAsync();

        Assert.Equal(1, scanner.Scans);
    }
}
