using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Frelis.SPO.Generators;
using Frelis.SPO.Abstractions.Data;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

public sealed class ViewGenerationTests
{
    internal const string Source = """
        using System;
        using System.Linq;
        using Frelis.SPO.Abstractions.Entities;
        using Frelis.SPO.Abstractions.Metadata;

        [SpoEntity("41258a00-0000-4000-8000-000000000001")]
        public partial class Invoice : SPOBaseObject
        {
            [SpoField(1)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = null!;
            [SpoField(2)] public decimal? Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
            [SpoField(3)] public Status Status { get => field; set => SetPropertyValue(nameof(Status), ref field, value); }
        }
        public enum Status { Open, Closed }

        [SpoView("41258a00-0000-4000-8000-000000000002")]
        public partial class OpenInvoice : SPOBaseView, ISpoView<OpenInvoice>
        {
            private const string Prefix = "INV";
            public partial decimal? Amount { get; init; }
            public partial string Code { get; init; }
            public static IQueryable<OpenInvoice> Define(ISpoViewSource source) =>
                source.Query<Invoice>().Where(row => row.Status == Status.Open && row.Code.StartsWith(Prefix))
                    .Select(row => new OpenInvoice { Id = row.Id, Amount = row.Amount, Code = row.Code });
        }

        [SpoView("41258a00-0000-4000-8000-000000000003", Name = "invoice_by_code", ViewPrefix = "ignored_")]
        public partial class InvoiceByCode : SPOBaseView<string>, ISpoView<InvoiceByCode>
        {
            public partial Status Status { get; init; }
            public static IQueryable<InvoiceByCode> Define(ISpoViewSource source)
            {
                return source.Query<Invoice>().Select(row => new InvoiceByCode { Id = row.Code, Status = row.Status });
            }
        }

        [SpoView("41258a00-0000-4000-8000-000000000004")]
        public partial class InvoiceTotals : SPOBaseView<string>, ISpoView<InvoiceTotals>
        {
            public partial int Count { get; init; }
            public partial decimal Total { get; init; }
            public static IQueryable<InvoiceTotals> Define(ISpoViewSource source) =>
                source.Query<Invoice>().GroupBy(row => row.Code)
                    .Select(group => new InvoiceTotals { Id = group.Key, Count = group.Count(), Total = group.Sum(row => row.Amount ?? 0m) });
        }
        """;

    [Fact]
    public void PlainViewEmitsMetadataAndReadsNullableAndRequiredSlots()
    {
        var (assembly, sources) = Build();
        var metadata = Metadata(assembly, "OpenInvoice");
        Assert.Equal(new Guid("41258a00-0000-4000-8000-000000000002"), metadata.Id.Value);
        Assert.Equal(new (string, Type, bool)[] { ("Id", typeof(Guid), false), ("Amount", typeof(decimal), true), ("Code", typeof(string), false) },
            metadata.Properties);
        Assert.Null(metadata.Name);
        var id = new Guid("41258a00-0000-4000-8000-000000000005");
        var row = metadata.Read(new TestReader(id, null, "INV1"));
        Assert.Equal(id, Assert.IsAssignableFrom<SPOBaseView>(row).Id);
        Assert.Null(row.GetType().GetProperty("Amount")?.GetValue(row));
        Assert.Equal("INV1", row.GetType().GetProperty("Code")?.GetValue(row));
        Assert.IsAssignableFrom<MethodCallExpression>(metadata.Define(new EmptyViewSource()).Expression);
        Assert.DoesNotContain("Reflection", sources, StringComparison.Ordinal);
        Assert.DoesNotContain("GetProperty", sources, StringComparison.Ordinal);
        Assert.Contains("GetGuid(0)", sources, StringComparison.Ordinal);
        Assert.Contains("IsNull(1) ? null : reader.GetDecimal(1)", sources, StringComparison.Ordinal);
    }

    [Fact]
    public void StringKeyAndEnumUseTypedReaders()
    {
        var (assembly, sources) = Build();
        var metadata = Metadata(assembly, "InvoiceByCode");
        Assert.Equal("invoice_by_code", metadata.Name);
        Assert.Equal("ignored_", metadata.ViewPrefix);
        Assert.Equal(("Id", typeof(string), false), metadata.Properties[0]);
        Assert.Contains("Id = reader.GetString(0)", sources, StringComparison.Ordinal);
        Assert.Contains("Status = reader.GetEnum<global::Status>(1)", sources, StringComparison.Ordinal);
        Assert.Equal("INV2", Assert.IsAssignableFrom<SPOBaseView<string>>(metadata.Read(new TestReader("INV2", 0))).Id);
    }

    [Fact]
    public void GroupedViewKeepsTheDefiningExpressionAndReadsAggregates()
    {
        var (assembly, _) = Build();
        var metadata = Metadata(assembly, "InvoiceTotals");
        var select = Assert.IsAssignableFrom<MethodCallExpression>(metadata.Define(new EmptyViewSource()).Expression);
        var groupBy = Assert.IsAssignableFrom<MethodCallExpression>(select.Arguments[0]);
        Assert.Equal("GroupBy", groupBy.Method.Name);
        var row = metadata.Read(new TestReader("INV3", 2, 123m));
        Assert.Equal("INV3", Assert.IsAssignableFrom<SPOBaseView<string>>(row).Id);
        Assert.Equal(2, row.GetType().GetProperty("Count")?.GetValue(row));
        Assert.Equal(123m, row.GetType().GetProperty("Total")?.GetValue(row));
    }

    [Fact]
    public void UnrelatedSourceDoesNotInvalidateViewModels()
    {
        var options = new CSharpParseOptions(LanguageVersion.Latest);
        var compilation = GeneratorHarness.CreateCompilation(CSharpSyntaxTree.ParseText(Source, options));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new SpoMetadataGenerator().AsSourceGenerator()],
            parseOptions: options,
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));
        driver = driver.RunGenerators(compilation);
        driver = driver.RunGenerators(compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText("public class Unrelated { }", options)));

        var outputs = driver.GetRunResult().Results[0].TrackedSteps[SpoMetadataGenerator.ViewTrackingName].SelectMany(step => step.Outputs).ToArray();
        Assert.Equal(3, outputs.Length);
        Assert.All(outputs, output => Assert.True(output.Reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged));
    }

    private static (Assembly, string) Build()
    {
        var name = "ViewTests_" + Guid.NewGuid().ToString("N");
        var result = GeneratorHarness.RunAs(name, [], Source);
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Empty(result.Output.GetDiagnostics().Where(d => d.Severity is DiagnosticSeverity.Warning or DiagnosticSeverity.Error));
        using var stream = new MemoryStream();
        var emitted = result.Output.Emit(stream);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        stream.Position = 0;
        var assembly = AssemblyLoadContext.Default.LoadFromStream(stream);
        return (assembly, string.Join("\n", result.GeneratedTrees.Where(t => t.FilePath.EndsWith(".SpoView.g.cs", StringComparison.Ordinal))));
    }

    private static ViewMetadata Metadata(Assembly assembly, string name) =>
        Assert.IsType<ViewMetadata>(assembly.GetType(name)?.GetProperty("SpoMetadata")?.GetValue(null));

    private sealed class EmptyViewSource : ISpoViewSource
    {
        public IQueryable<T> Query<T>() where T : class => Array.Empty<T>().AsQueryable();
    }

    private sealed class TestReader(params object?[] slots) : ISpoRowReader
    {
        public bool IsPresent(int slot) => slot < slots.Length;
        public bool IsNull(int slot) => slots[slot] is null;
        public Guid GetGuid(int slot) => Read<Guid>(slot);
        public short GetInt16(int slot) => Read<short>(slot);
        public int GetInt32(int slot) => Read<int>(slot);
        public long GetInt64(int slot) => Read<long>(slot);
        public double GetDouble(int slot) => Read<double>(slot);
        public float GetSingle(int slot) => Read<float>(slot);
        public decimal GetDecimal(int slot) => Read<decimal>(slot);
        public bool GetBoolean(int slot) => Read<bool>(slot);
        public byte GetByte(int slot) => Read<byte>(slot);
        public DateTime GetDateTime(int slot) => Read<DateTime>(slot);
        public DateTimeOffset GetDateTimeOffset(int slot) => Read<DateTimeOffset>(slot);
        public DateOnly GetDateOnly(int slot) => Read<DateOnly>(slot);
        public TimeOnly GetTimeOnly(int slot) => Read<TimeOnly>(slot);
        public string GetString(int slot) => Read<string>(slot);
        public byte[] GetBytes(int slot) => Read<byte[]>(slot);
        public TEnum GetEnum<TEnum>(int slot) where TEnum : struct, Enum => (TEnum)Enum.ToObject(typeof(TEnum), Read<int>(slot));

        private T Read<T>(int slot) => Assert.IsType<T>(slots[slot]);
    }
}
