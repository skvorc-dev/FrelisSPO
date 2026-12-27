using System.Globalization;
using System.Text;
using System.Text.Json;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001841"), SpoDataSubject]
public partial class ExportFileSubject : SPOBaseObject
{
    [SpoField(1), SpoAssociation("ExportFileSubject-File")] public partial SpoFile? File { get; set; }
    [SpoField(2), SpoAssociation("ExportFileSubject-Passport"), SpoGdpr] public partial SpoFile? Passport { get; set; }
    [SpoField(3), SpoAssociation("ExportFileSubject-Photo")] public partial SpoImage? Photo { get; set; }
    [SpoField(4), SpoAssociation("ExportFileSubject-Excluded"), SpoGdpr(ExportExclude = true)] public partial SpoFile? Excluded { get; set; }
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001843")]
public partial class ExportFileCase : SPOBaseObject
{
    [SpoField(1), SpoAssociation("ExportFileSubject-Cases")] public partial ExportFileSubject? Subject { get; set; }
    [SpoField(2), SpoGdpr] public string Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); } = null!;
    [SpoField(3), SpoAssociation("ExportFileCase-Scan"), SpoGdpr] public partial SpoFile? Scan { get; set; }
}

[SpoEntity("019b5c00-0004-7000-8000-000000000004")]
public partial class ExportFileOnlyDoc : SPOBaseObject
{
    [SpoField(1), SpoAssociation("ExportFileSubject-FileOnlyDocs")] public partial ExportFileSubject? Subject { get; set; }
    [SpoField(2), SpoAssociation("ExportFileOnlyDoc-Document"), SpoGdpr] public partial SpoFile? Document { get; set; }
    [SpoField(3)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}

[SpoEntity("019b5c00-0005-7000-8000-000000000005")]
public partial class ExportFileExcludedDoc : SPOBaseObject
{
    [SpoField(1), SpoAssociation("ExportFileSubject-ExcludedDocs")] public partial ExportFileSubject? Subject { get; set; }
    [SpoField(2), SpoAssociation("ExportFileExcludedDoc-Secret"), SpoGdpr(ExportExclude = true)] public partial SpoFile? Secret { get; set; }
}

public sealed class ExportFileSubjectModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
    [
        ExportFileSubject.SpoMetadata,
        ExportFileCase.SpoMetadata,
        ExportFileOnlyDoc.SpoMetadata,
        ExportFileExcludedDoc.SpoMetadata,
    ];
}

public abstract class SubjectExportExtensionTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private enum Stores { Database, Disk }

    private sealed class FixedRoot : ISpoTenantKeyProvider
    {
        public byte[]? GetRootKey(Guid tenantId) => [.. Enumerable.Range(32, 32).Select(value => (byte)value)];

        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(GetRootKey(tenantId));
    }

    private sealed class DenyPassport : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata entity, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            entity.Id == ExportFileSubject.SpoMetadata.Id && field.Number == 2 && operation == SpoOperation.Read
                ? SpoFieldGrant.Denied
                : SpoFieldGrant.Granted;
    }

    private ISpoObjectSpaceFactory FileFactory(bool denyPassport = false, string? disk = null)
    {
        var builder = new SpoModelBuilder().AddModule<ExportFileSubjectModule>().UseFileStorage<Stores>(files =>
        {
            if (disk is null)
                files.AddDatabase(Stores.Database).Default(Stores.Database);
            else
                files.AddFileSystem(Stores.Disk, disk).Default(Stores.Disk).MaxSize(64L * 1024 * 1024);
        });
        if (denyPassport)
            builder.UseFieldAccess(new DenyPassport());
        return Db.CreateFactory(builder.Define(), options =>
        {
            options.AllowSystemObjectSpace = true;
            options.UseTenantKeys(new FixedRoot());
        });
    }

    private static MemoryStream Bytes(string text) => new(Encoding.UTF8.GetBytes(text));

    [ConformanceFact]
    public async Task ExportsFileAndImageMetadataAndStreamsOnlyGrantedContent()
    {
        using var factory = FileFactory(denyPassport: true);
        using var system = factory.CreateSystemObjectSpace("test file metadata");
        var subject = system.CreateObject<ExportFileSubject>();
        subject.File = SpoFile.FromStream(system, Bytes("Readable file"), "file.txt");
        subject.Passport = SpoFile.FromStream(system, Bytes("Withheld passport"), "passport.txt");
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAACklEQVR4nGNgAAAAAgABSK+kcQAAAABJRU5ErkJggg==");
        subject.Photo = SpoImage.FromStream(system, new MemoryStream(png), "photo.png");
        system.CommitChanges();
        var key = new SpoKeyValue(subject.Id);

        var handle = await system.PersonalData.ExportSubjectAsync<ExportFileSubject>(key, new() { MaxFileBytes = 0 });
        using var metadata = new MemoryStream();
        await handle.WriteJsonAsync(metadata);
        using var metadataJson = JsonDocument.Parse(metadata.ToArray());
        var metadataFiles = FilesByMember(metadataJson);
        Assert.Equal(3, metadataFiles.Count);
        Assert.All(metadataFiles.Values, file => Assert.False(file.TryGetProperty("content", out _)));
        Assert.True(metadataFiles[nameof(ExportFileSubject.Passport)].GetProperty("withheld").GetBoolean());
        Assert.Equal(string.Empty, metadataFiles[nameof(ExportFileSubject.Passport)].GetProperty("name").GetString());
        Assert.Equal(1, metadataFiles[nameof(ExportFileSubject.Photo)].GetProperty("width").GetInt32());

        using var data = new MemoryStream();
        await system.PersonalData.ExportSubjectAsync<ExportFileSubject>(key, new() { IncludeFiles = true }, data, CancellationToken.None);
        using var json = JsonDocument.Parse(data.ToArray());
        var files = FilesByMember(json);
        Assert.True(files[nameof(ExportFileSubject.Passport)].GetProperty("withheld").GetBoolean());
        Assert.Equal(string.Empty, files[nameof(ExportFileSubject.Passport)].GetProperty("name").GetString());
        Assert.False(files[nameof(ExportFileSubject.Passport)].TryGetProperty("content", out _));
        Assert.Equal("Readable file", Encoding.UTF8.GetString(Content(files[nameof(ExportFileSubject.File)])));
        Assert.Equal(png, Content(files[nameof(ExportFileSubject.Photo)]));
        Assert.Equal("image/png", files[nameof(ExportFileSubject.Photo)].GetProperty("mimeType").GetString());
    }

    [ConformanceFact]
    [EnglishMessages]
    public async Task AnOwnedPersonalFileIsDecryptedOnlyForTheStreamAndBudgetFailureWritesNothing()
    {
        using var factory = FileFactory();
        using var system = factory.CreateSystemObjectSpace("test protected bytes");
        var subject = system.CreateObject<ExportFileSubject>();
        subject.Passport = SpoFile.FromStream(system, Bytes("Passport bytes"), "passport.txt");
        subject.File = SpoFile.FromStream(system, Bytes("Second file"), "another.txt");
        system.CommitChanges();
        var key = new SpoKeyValue(subject.Id);

        var handleError = await Assert.ThrowsAsync<SpoObjectSpaceException>(() =>
            system.PersonalData.ExportSubjectAsync<ExportFileSubject>(key, new() { IncludeFiles = true }));
        Assert.Equal(SpoObjectSpaceException.SubjectExportNeedsStream, handleError.Code);
        Assert.Contains("stream", handleError.Message, StringComparison.OrdinalIgnoreCase);

        using var output = new MemoryStream();
        var limitError = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => system.PersonalData.ExportSubjectAsync<ExportFileSubject>(
            key, new() { IncludeFiles = true, MaxFileBytes = "Passport bytes".Length }, output, CancellationToken.None));
        Assert.Equal(SpoObjectSpaceException.SubjectExportFileLimit, limitError.Code);
        Assert.Equal(0, output.Length);

        system.PersonalData.ExportSubject<ExportFileSubject>(key, new() { IncludeFiles = true }, output);
        using var result = JsonDocument.Parse(output.ToArray());
        var file = FilesByMember(result)[nameof(ExportFileSubject.Passport)];
        Assert.False(file.GetProperty("withheld").GetBoolean());
        Assert.Equal("passport.txt", file.GetProperty("name").GetString());
        Assert.Equal("Passport bytes", Encoding.UTF8.GetString(Content(file)));

        await system.PersonalData.EraseSubjectAsync<ExportFileSubject>(key, "erasure test");
        using var erased = new MemoryStream();
        await system.PersonalData.ExportSubjectAsync<ExportFileSubject>(key, new() { IncludeFiles = true }, erased, CancellationToken.None);
        using var erasedJson = JsonDocument.Parse(erased.ToArray());
        var withheld = FilesByMember(erasedJson)[nameof(ExportFileSubject.Passport)];
        Assert.True(withheld.GetProperty("withheld").GetBoolean());
        Assert.Equal(string.Empty, withheld.GetProperty("name").GetString());
        Assert.False(withheld.TryGetProperty("content", out _));
    }

    [ConformanceFact]
    public void RelatedRowsSupplyFilesOnlyForTheirOwnSubject()
    {
        using var factory = FileFactory();
        using var system = factory.CreateSystemObjectSpace("test related file");
        var subject = system.CreateObject<ExportFileSubject>();
        var ownCase = system.CreateObject<ExportFileCase>();
        ownCase.Subject = subject;
        ownCase.Note = "own case";
        ownCase.Scan = SpoFile.FromStream(system, Bytes("Own scan"), "scan.txt");
        var foreignCase = system.CreateObject<ExportFileCase>();
        foreignCase.Subject = system.CreateObject<ExportFileSubject>();
        foreignCase.Note = "another case";
        foreignCase.Scan = SpoFile.FromStream(system, Bytes("Foreign scan"), "foreign.txt");
        system.CommitChanges();

        using var output = new MemoryStream();
        system.PersonalData.ExportSubject<ExportFileSubject>(new SpoKeyValue(subject.Id), new() { IncludeFiles = true }, output);
        using var json = JsonDocument.Parse(output.ToArray());
        var file = Assert.Single(json.RootElement.GetProperty("files").EnumerateArray());
        Assert.Equal(ownCase.Id.ToString("D"), file.GetProperty("owner").GetProperty("key").GetString());
        Assert.Equal("Own scan", Encoding.UTF8.GetString(Content(file)));
    }

    [ConformanceFact]
    public async Task MaximumReadKeyCapKeepsTheExportedSubjectsAuditKey()
    {
        var definition = new SpoModelBuilder().AddModule<SeModule>()
            .UseAudit(SpoAuditLevel.Reads, audit => audit.NoSeals().ReadKeyCap(int.MaxValue)).Define();
        using var factory = Db.CreateFactory(definition, options =>
        {
            options.AllowSystemObjectSpace = true;
            options.UseTenantKeys(new FixedRoot());
        });
        using var system = factory.CreateSystemObjectSpace("export a subject");
        var subject = system.CreateObject<SeCustomer>();
        system.CommitChanges();
        _ = await system.PersonalData.ExportSubjectAsync<SeCustomer>(new SpoKeyValue(subject.Id));

        var count = Db.Scalar($"SELECT COUNT(*) FROM \"{AuditTables.ReadKeyName}\" k JOIN \"{AuditTables.ReadName}\" r ON k.\"read_id\" = r.\"id\" WHERE r.\"filter_text\" = 'privacy-export'");
        Assert.Equal(1, Convert.ToInt32(count, CultureInfo.InvariantCulture));
    }

    [ConformanceFact]
    public async Task ExportLogsItsReasonAndReturnsOnlyBoundedReadHistoryForTheSubject()
    {
        var definition = new SpoModelBuilder().AddModule<SeModule>().UseAudit(SpoAuditLevel.Reads, audit => audit.NoSeals()).Define();
        using var factory = Db.CreateFactory(definition, options =>
        {
            options.AllowSystemObjectSpace = true;
            options.UseTenantKeys(new FixedRoot());
        });
        SpoKeyValue key;
        SpoKeyValue unrelated;
        using (var setup = factory.CreateSystemObjectSpace("set up reads"))
        {
            var subject = setup.CreateObject<SeCustomer>();
            var other = setup.CreateObject<SeCustomer>();
            setup.CommitChanges();
            key = new SpoKeyValue(subject.Id);
            unrelated = new SpoKeyValue(other.Id);
        }
        foreach (var actor in new[] { "earlier reader", "later reader", "second reader" })
        {
            using var read = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = SpoExecutionContext.Create(b => b.UserId = actor) });
            Assert.NotNull(read.GetObjectByKey<SeCustomer>(key));
        }
        using (var read = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = SpoExecutionContext.Create(b => b.UserId = "unrelated reader") }))
            Assert.NotNull(read.GetObjectByKey<SeCustomer>(unrelated));

        using var system = factory.CreateSystemObjectSpace("subject request 123");
        var export = await system.PersonalData.ExportSubjectAsync<SeCustomer>(key, new() { IncludeReads = true, MaxRows = 1 });
        using var output = new MemoryStream();
        await export.WriteJsonAsync(output);
        using var json = JsonDocument.Parse(output.ToArray());
        var reads = json.RootElement.GetProperty("reads");
        var entry = Assert.Single(reads.EnumerateArray());
        Assert.Contains(entry.GetProperty("actor").GetString(), new[] { "earlier reader", "later reader", "second reader" });
        Assert.True(json.RootElement.GetProperty("readsTruncated").GetBoolean());

        var latest = system.GetObjectByKey<SeCustomer>(key)!;
        var audit = Assert.Single(system.Audit.ForObject(latest), entry => entry.Kind == SpoAuditKind.PrivacyExport);
        Assert.Equal("subject request 123", audit.Reason);
        Assert.Equal(((Guid)key.ValueAt(0)!).ToString("D"), audit.EntityKey);

        using var normal = new MemoryStream();
        system.PersonalData.ExportSubject<SeCustomer>(key, null, normal);
        using var metadata = JsonDocument.Parse(normal.ToArray());
        Assert.False(metadata.RootElement.TryGetProperty("reads", out _));
        Assert.False(metadata.RootElement.TryGetProperty("readsTruncated", out _));
    }

    protected void CheckLargeExportMemory()
    {
        const int length = 50 * 1024 * 1024;
        var root = Path.Combine(Path.GetTempPath(), "spo-export-" + SpoGuid.NewVersion7(TimeProvider.System).ToString("N"));
        try
        {
            using var factory = FileFactory(disk: root);
            using var system = factory.CreateSystemObjectSpace("check bounded export");
            var subject = system.CreateObject<ExportFileSubject>();
            subject.File = SpoFile.FromStream(system, new RepeatedContent(length), "large.dat");
            system.CommitChanges();

            var key = new SpoKeyValue(subject.Id);
            using var sink = new CountingDestination();
            var options = new SpoSubjectExportOptions { IncludeFiles = true };
            system.PersonalData.ExportSubject<ExportFileSubject>(key).WriteJson(Stream.Null);
            var before = GC.GetAllocatedBytesForCurrentThread();
            system.PersonalData.ExportSubject<ExportFileSubject>(key, options, sink);
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.True(sink.Length >= ((length + 2L) / 3) * 4);
            Assert.InRange(sink.LargestWrite, 1, 128 * 1024);
            Assert.True(allocated < 4 * 1024 * 1024, $"Streaming allocated {allocated:N0} bytes on its caller thread.");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExportsPersonalFileOfFileOnlyRelatedClassAndExcludesExportExcludedFile(bool useAsync)
    {
        using var factory = FileFactory();
        using var system = factory.CreateSystemObjectSpace("test file-only related export");
        var subject = system.CreateObject<ExportFileSubject>();
        subject.Excluded = SpoFile.FromStream(system, Bytes("Excluded subject file"), "excluded.txt");
        var doc = system.CreateObject<ExportFileOnlyDoc>();
        doc.Subject = subject;
        doc.Label = "attachment-only";
        doc.Document = SpoFile.FromStream(system, Bytes("Related personal document"), "related.txt");
        var excluded = system.CreateObject<ExportFileExcludedDoc>();
        excluded.Subject = subject;
        excluded.Secret = SpoFile.FromStream(system, Bytes("Excluded file"), "secret.txt");
        system.CommitChanges();
        var key = new SpoKeyValue(subject.Id);

        // Without IncludeFiles: file-only related row is in related and its file metadata is in files (no content); excluded file stays out.
        using var metaStream = new MemoryStream();
        if (useAsync)
        {
            var handle = await system.PersonalData.ExportSubjectAsync<ExportFileSubject>(key, new() { IncludeFiles = false });
            await handle.WriteJsonAsync(metaStream);
        }
        else
        {
            var handle = system.PersonalData.ExportSubject<ExportFileSubject>(key, new() { IncludeFiles = false });
            handle.WriteJson(metaStream);
        }
        using var metaJson = JsonDocument.Parse(metaStream.ToArray());
        var metaRows = metaJson.RootElement.GetProperty("rows").EnumerateArray().ToList();
        Assert.Contains(metaRows, r => r.GetProperty("type").GetString() == ExportFileOnlyDoc.SpoMetadata.ClrName
            && r.GetProperty("key").GetString() == doc.Id.ToString("D"));
        Assert.DoesNotContain(metaRows, r => r.GetProperty("type").GetString() == ExportFileExcludedDoc.SpoMetadata.ClrName);
        var metaFiles = FilesByMember(metaJson);
        Assert.True(metaFiles.ContainsKey(nameof(ExportFileOnlyDoc.Document)));
        Assert.False(metaFiles.ContainsKey(nameof(ExportFileExcludedDoc.Secret)));
        Assert.False(metaFiles.ContainsKey(nameof(ExportFileSubject.Excluded)));
        Assert.Equal("related.txt", metaFiles[nameof(ExportFileOnlyDoc.Document)].GetProperty("name").GetString());
        Assert.False(metaFiles[nameof(ExportFileOnlyDoc.Document)].GetProperty("withheld").GetBoolean());
        Assert.False(metaFiles[nameof(ExportFileOnlyDoc.Document)].TryGetProperty("content", out _));

        // With IncludeFiles: file content bytes are included and decrypted; excluded file still stays out.
        using var dataStream = new MemoryStream();
        if (useAsync)
            await system.PersonalData.ExportSubjectAsync<ExportFileSubject>(key, new() { IncludeFiles = true }, dataStream, CancellationToken.None);
        else
            system.PersonalData.ExportSubject<ExportFileSubject>(key, new() { IncludeFiles = true }, dataStream);
        using var dataJson = JsonDocument.Parse(dataStream.ToArray());
        var dataFiles = FilesByMember(dataJson);
        Assert.True(dataFiles.ContainsKey(nameof(ExportFileOnlyDoc.Document)));
        Assert.False(dataFiles.ContainsKey(nameof(ExportFileExcludedDoc.Secret)));
        Assert.False(dataFiles.ContainsKey(nameof(ExportFileSubject.Excluded)));
        Assert.Equal("Related personal document", Encoding.UTF8.GetString(Content(dataFiles[nameof(ExportFileOnlyDoc.Document)])));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExportsRelatedFileEvenWhenItsRowHasAnUnattributableValue(bool useAsync)
    {
        using var factory = FileFactory();
        using var system = factory.CreateSystemObjectSpace("test mixed related export");
        var subject = system.CreateObject<ExportFileSubject>();
        var ownCase = system.CreateObject<ExportFileCase>();
        ownCase.Subject = subject;
        ownCase.Note = "current note";
        ownCase.Scan = SpoFile.FromStream(system, Bytes("Attributable scan"), "current.txt");
        var otherCase = system.CreateObject<ExportFileCase>();
        otherCase.Subject = system.CreateObject<ExportFileSubject>();
        otherCase.Note = "unrelated note";
        system.CommitChanges();

        // Model a legacy value without the row's current subject attribution. Only the scalar is unrelated.
        Db.Execute($"""
            UPDATE "ExportFileCase" SET "Note" = (SELECT "Note" FROM "ExportFileCase" WHERE "Id" = {Db.GuidLiteral(otherCase.Id)})
            WHERE "Id" = {Db.GuidLiteral(ownCase.Id)}
            """);

        using var output = new MemoryStream();
        var key = new SpoKeyValue(subject.Id);
        if (useAsync)
            await system.PersonalData.ExportSubjectAsync<ExportFileSubject>(key, new() { IncludeFiles = true }, output, CancellationToken.None);
        else
            system.PersonalData.ExportSubject<ExportFileSubject>(key, new() { IncludeFiles = true }, output);
        using var json = JsonDocument.Parse(output.ToArray());
        var file = Assert.Single(json.RootElement.GetProperty("files").EnumerateArray());
        Assert.Equal(ownCase.Id.ToString("D"), file.GetProperty("owner").GetProperty("key").GetString());
        Assert.Equal("Attributable scan", Encoding.UTF8.GetString(Content(file)));
        var exportedCase = Assert.Single(json.RootElement.GetProperty("rows").EnumerateArray(),
            row => row.GetProperty("key").GetString() == ownCase.Id.ToString("D"));
        Assert.DoesNotContain(exportedCase.GetProperty("fields").EnumerateArray(),
            field => field.GetProperty("name").GetString() == nameof(ExportFileCase.Note));
    }

    private static Dictionary<string, JsonElement> FilesByMember(JsonDocument result) =>
        result.RootElement.GetProperty("files").EnumerateArray().ToDictionary(file => file.GetProperty("member").GetString()!, StringComparer.Ordinal);

    private static byte[] Content(JsonElement file) =>
        [.. file.GetProperty("content").EnumerateArray().SelectMany(chunk => chunk.GetBytesFromBase64())];

    private sealed class RepeatedContent(int length) : Stream
    {
        private int remaining = length;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length { get; } = length;
        public override long Position { get => Length - remaining; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var count = Math.Min(remaining, buffer.Length);
            buffer[..count].Clear();
            remaining -= count;
            return count;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class CountingDestination : Stream
    {
        private long bytes;
        public int LargestWrite { get; private set; }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => bytes;
        public override long Position { get => bytes; set => throw new NotSupportedException(); }

        public override void Write(byte[] buffer, int offset, int count)
        {
            bytes += count;
            LargestWrite = Math.Max(LargestWrite, count);
        }

        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
