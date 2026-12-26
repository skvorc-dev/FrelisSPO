using System.Globalization;
using System.Text;
using System.Text.Json;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.PersonalData;
using Xunit;

namespace Frelis.SPO.Tests.Unit.PersonalData;

public sealed class SubjectExportJsonWriterTests
{
    private static SubjectExportContent SampleContent()
    {
        var exportedAt = new DateTimeOffset(2026, 11, 28, 12, 34, 56, TimeSpan.Zero);
        return new SubjectExportContent(
            "Sample.Customer",
            "019ab5e2-7c00-7d1e-9f00-000000000001",
            exportedAt,
            new SubjectStateInfo("active", null),
            [
                new ExportRow(
                    "Sample.Customer",
                    "019ab5e2-7c00-7d1e-9f00-000000000001",
                    "subject",
                    [],
                    [
                        new ExportField(1, "Amount", "plain", 1234.56m, false, null, null, null, null),
                        new ExportField(2, "Ratio", "plain", 3.5d, false, null, null, null, null),
                        new ExportField(3, "CreatedOn", "plain", new DateOnly(2026, 3, 15), false, null, null, null, null),
                        new ExportField(4, "CreatedAt", "plain", new DateTime(2026, 3, 15, 8, 30, 0, DateTimeKind.Utc), false, null, null, null, null),
                        new ExportField(5, "Count", "plain", 9876543210L, false, null, null, null, null),
                        new ExportField(6, "Flag", "plain", true, false, null, null, null, null),
                        new ExportField(7, "Email", "personal", "ada@example.test", false, null, "contact", "Contract", new RetentionInfo("P5Y", "attribute")),
                        new ExportField(8, "Address", "reference", null, false, new ExportEntityRef("Sample.Address", "addr-1"), null, null, null),
                    ]),
            ],
            [
                new ExportLink("Customer-Tags", new ExportEntityRef("Sample.Customer", "019ab5e2-7c00-7d1e-9f00-000000000001"), new ExportEntityRef("Sample.Tag", "tag-1")),
            ],
            [
                new ExportReference("Sample.Approval", "app-1", "Approver"),
            ]);
    }

    [Fact]
    public async Task CanonicalFormsAreCultureIndependentUnderDeDeAndHrHr()
    {
        var content = SampleContent();
        byte[] invariantBytes = await SerializeUnderCultureAsync(content, CultureInfo.InvariantCulture);
        byte[] deBytes = await SerializeUnderCultureAsync(content, new CultureInfo("de-DE"));
        byte[] hrBytes = await SerializeUnderCultureAsync(content, new CultureInfo("hr-HR"));

        // No UTF-8 BOM
        Assert.False(invariantBytes.Length >= 3 && invariantBytes[0] == 0xEF && invariantBytes[1] == 0xBB && invariantBytes[2] == 0xBF);
        Assert.Equal(invariantBytes, deBytes);
        Assert.Equal(invariantBytes, hrBytes);

        using var doc = JsonDocument.Parse(invariantBytes);
        Assert.Equal("frelis.spo.subject-export", doc.RootElement.GetProperty("format").GetString());
        Assert.Equal(1, doc.RootElement.GetProperty("version").GetInt32());
        var fields = doc.RootElement.GetProperty("rows")[0].GetProperty("fields");
        Assert.Equal("1234.56", fields[0].GetProperty("value").GetString());
        Assert.Equal(3.5d, fields[1].GetProperty("value").GetDouble());
        Assert.Equal("2026-03-15", fields[2].GetProperty("value").GetString());
        Assert.Equal("9876543210", fields[4].GetProperty("value").GetString());
    }

    [Fact]
    public void HostileTextIsEscapedInJson()
    {
        const string hostile = "quote:\" slash:\\ newline:\n tab:\t script:<script>alert(1)</script> emoji:🔒";
        var content = new SubjectExportContent(
            "Sample.Customer",
            "k\"1",
            new DateTimeOffset(2026, 11, 28, 0, 0, 0, TimeSpan.Zero),
            new SubjectStateInfo("active", null),
            [
                new ExportRow("Sample.Customer", "k\"1", "subject", [], [new ExportField(1, "Bio", "personal", hostile, false, null, null, null, null)]),
            ],
            [],
            []);

        using var ms = new MemoryStream();
        SubjectExportJsonWriter.Write(ms, content);
        using var doc = JsonDocument.Parse(ms.ToArray());
        Assert.Equal(hostile, doc.RootElement.GetProperty("rows")[0].GetProperty("fields")[0].GetProperty("value").GetString());
        Assert.Equal("k\"1", doc.RootElement.GetProperty("subject").GetProperty("key").GetString());
    }

    [Fact]
    public async Task AllocationIsIndependentOfRowCount()
    {
        var small = BuildManyRows(1_000);
        var large = BuildManyRows(10_000);

        // Until the runtime has optimized the code, writing a text can allocate on some processors. That ends by itself; an
        // allocation of the writer for each row would not. The runtime waits with it while other tests still start new code, so the
        // limit is longer than the whole test run takes.
        var (allocSmall, allocLarge) = (0L, 0L);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            allocSmall = Allocated(small);
            allocLarge = Allocated(large);
            if (Math.Abs(allocLarge - allocSmall) < 64 * 1024)
                break;
            await Task.Delay(100);
        }
        while (watch.Elapsed < TimeSpan.FromMinutes(2));

        Assert.True(Math.Abs(allocLarge - allocSmall) < 64 * 1024,
            $"Expected streaming allocation delta < 64 KB, got small={allocSmall} B, large={allocLarge} B.");
    }

    private static long Allocated(SubjectExportContent content)
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        SubjectExportJsonWriter.Write(Stream.Null, content);
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    [Fact]
    public void OptionsValidationEnforcesMaxRowsBounds()
    {
        Assert.Equal(SpoSubjectExportOptions.DefaultMaxRows, new SpoSubjectExportOptions().MaxRows);
        Assert.Equal(1, new SpoSubjectExportOptions { MaxRows = 1 }.MaxRows);
        Assert.Equal(10_000_000, new SpoSubjectExportOptions { MaxRows = 10_000_000 }.MaxRows);
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpoSubjectExportOptions { MaxRows = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpoSubjectExportOptions { MaxRows = -5 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpoSubjectExportOptions { MaxRows = 10_000_001 });
    }

    private static async Task<byte[]> SerializeUnderCultureAsync(SubjectExportContent content, CultureInfo culture)
    {
        var prev = CultureInfo.CurrentCulture;
        var prevUi = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;
            using var ms = new MemoryStream();
            await SubjectExportJsonWriter.WriteAsync(ms, content);
            return ms.ToArray();
        }
        finally
        {
            CultureInfo.CurrentCulture = prev;
            CultureInfo.CurrentUICulture = prevUi;
        }
    }

    private static SubjectExportContent BuildManyRows(int count)
    {
        var rows = new List<ExportRow>(count);
        var sharedPaths = new[] { "Invoice.Customer" };
        var sharedFields = new[]
        {
            new ExportField(1, "Note", "personal", "constant-note-text", false, null, "shipping", "Contract", null),
        };
        for (var i = 0; i < count; i++)
            rows.Add(new ExportRow("Sample.Line", "row-key", "related", sharedPaths, sharedFields));
        return new SubjectExportContent(
            "Sample.Customer",
            "subj-1",
            new DateTimeOffset(2026, 11, 28, 0, 0, 0, TimeSpan.Zero),
            new SubjectStateInfo("active", null),
            rows,
            [],
            []);
    }
}
