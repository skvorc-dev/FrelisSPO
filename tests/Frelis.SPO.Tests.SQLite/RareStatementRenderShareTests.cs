using System.Diagnostics;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SQLite.Data;
using Frelis.SPO.Tests.Conformance;
using Xunit;
using Xunit.Abstractions;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>
/// Report-only measure of card P1.F6.3d: the share of rendering in a call of each rare statement kind (hard delete or purge, link row insert and delete,
/// lock read, number counter) on SQLite. It runs only with the environment variable <c>SPO_MEASURE_RARE=1</c>; the numbers are in docs/benchmarks.md.
/// </summary>
public sealed class RareStatementRenderShareTests(SqliteFixture fixture, ITestOutputHelper output) : ConformanceTests(fixture), IClassFixture<SqliteFixture>
{
    [Fact]
    public void Measure()
    {
        if (Environment.GetEnvironmentVariable("SPO_MEASURE_RARE") != "1")
            return;
        var model = new SpoModelBuilder().AddModule<BatchedInsertModule>().AddModule<HierarchyCounterModule>().Build(NewProvider());
        using var connection = OpenConnection();
        connection.EnsureSchema(model.Schema, SpoSchemaMode.CreateOrCheck);
        var row = model.Schema.Tables.First(t => t.Name == "BiRow");
        var doc = model.Schema.Tables.First(t => t.Name == "HnDocument");
        var counters = model.SequenceCounters!;
        var renderer = SqliteSpoConnection.Renderer;
        const int n = 20_000;

        double Time(Action a)
        {
            for (var i = 0; i < 2_000; i++) a();
            var sw = Stopwatch.StartNew();
            for (var i = 0; i < n; i++) a();
            return sw.Elapsed.TotalMilliseconds * 1000 / n;
        }

        using var tx = connection.BeginTransaction();
        var id = 0;
        var keyCol = row.Columns[0];
        var insertCall = Time(() =>
        {
            id++;
            connection.Insert(tx, row, [id, "n", 1]);
            connection.Delete(tx, row, new SpoKeyValue(id));
        });
        var insertRender = Time(() => renderer.Insert(row, [(object)1, "n", 1]));
        var deleteRender = Time(() => renderer.Delete(row, [(keyCol, (object)1)], null));
        var readCall = Time(() => ((IRowLockConnection)connection).ReadRowLocked(row, new SpoKeyValue(1), SpoLockMode.Exclusive, default));
        var readRender = Time(() => renderer.ReadRow(row, [(keyCol, (object)1)]));
        output.WriteLine($"insert+delete call {insertCall:F1} us (render insert {insertRender:F1}, delete {deleteRender:F1})");
        output.WriteLine($"lock read call {readCall:F1} us (render {readRender:F1})");

        var at = 0;
        var request = new SpoNumberRequest(counters, doc, "Number", [], Guid.NewGuid(), 1, "", 1);
        var numberCall = Time(() => connection.TakeNumbers(tx, request));
        var key = new (SchemaColumn, object)[] { (counters.Columns[at], Guid.NewGuid()), (counters.Columns[at + 1], 1), (counters.Columns[at + 2], "") };
        var numberRender = Time(() => renderer.TakeNumbers(counters, key, counters.Columns[at + 3], 1L, doc, doc.Columns.First(c => c.Name == "Number"), []));
        output.WriteLine($"numbers call {numberCall:F1} us (render {numberRender:F1})");
    }
}
