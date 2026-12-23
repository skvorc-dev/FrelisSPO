using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Hosting;
using Xunit;

namespace Frelis.SPO.Tests.Hosting;

/// <summary>The logger events of card P1.F23.1: frozen ids, categories, levels, the commit lines and the raw statement text rule.</summary>
public sealed class LoggerEventTests
{
    private const string Marker = "MARKER7C2D";

    private static ServiceProvider Services(TempDatabase db, LogCapture capture, bool logRuntimeSql = false) =>
        new ServiceCollection()
            .AddLogging(l => l.SetMinimumLevel(LogLevel.Trace).AddProvider(capture))
            .AddSpo(HostingModel.Definition(), o =>
            {
                (o.Database, o.ConnectionString) = ("sqlite", db.ConnectionString);
                if (logRuntimeSql)
                    o.DataLayer.LogRuntimeSqlText();
            })
            .BuildServiceProvider();

    private static ISpoObjectSpace Open(ServiceProvider provider) => provider.GetRequiredService<ISpoObjectSpaceFactory>().CreateObjectSpace();

    [Fact]
    public void TheGoldenListEqualsTheIdsAndNamesInCode() => CompareGolden();

    [Fact]
    public void ADeclaredDefaultDifferenceIsLoggedAsADiagnosticsWarning()
    {
        var capture = new LogCapture();
        using var factory = LoggerFactory.Create(builder => builder.AddProvider(capture));
        new SpoLoggerTrace(factory).Message(SpoTraceEvent.ColumnDefaultDiffers, "The default on Item.Score differs.");

        var warning = Assert.Single(capture.Lines);
        Assert.Equal((2700, LogLevel.Warning, "Frelis.SPO.Diagnostics"), (warning.Id.Id, warning.Level, warning.Category));
    }

    private static void CompareGolden([CallerFilePath] string source = "")
    {
        // A change to an id or a name fails here: update EventIds.golden.txt with a public API compatibility note (ids are never reused).
        var golden = File.ReadAllLines(Path.Combine(Path.GetDirectoryName(source)!, "EventIds.golden.txt"));
        var code = Enum.GetValues<SpoTraceEvent>().OrderBy(e => (int)e).Select(e => $"{(int)e} {e}");

        Assert.Equal(golden, code);
    }

    [Fact]
    public void AScriptedRunWritesTheExpectedEventsAtTheExpectedLevelsAndCategories()
    {
        using var db = new TempDatabase(Marker);
        var capture = new LogCapture();
        using (var provider = Services(db, capture))
        {
            var id = Guid.CreateVersion7();
            using (var space = Open(provider))
            {
                space.CreateObject<HsNote>(id).Text = Marker;
                space.CreateObject<HsNote>().Text = Marker;
                space.CommitChanges();
                Assert.Single(space.Query<HsNote>().Where(n => n.Id == id).ToList());
            }
            using (var space = Open(provider))
            {
                space.CreateObject<HsNote>(id).Text = Marker; // the same key: the insert fails
                Assert.ThrowsAny<Exception>(space.CommitChanges);
            }
            using (var space = Open(provider))
                space.CreateObject<HsNote>(); // dispose with changes
        }

        var lines = capture.Lines.ToList();
        var done = Assert.Single(lines, l => l.Id.Id == (int)SpoTraceEvent.CommitFinished);
        Assert.Equal((LogLevel.Information, "Frelis.SPO.Commit"), (done.Level, done.Category));
        Assert.StartsWith("Commit wrote 2 inserted, 0 updated, 0 deleted, 0 restored, 0 purged in ", done.Text, StringComparison.Ordinal);

        var failed = Assert.Single(lines, l => l.Id.Id == (int)SpoTraceEvent.CommitFailed);
        Assert.Equal((LogLevel.Error, "Frelis.SPO.Commit"), (failed.Level, failed.Category));
        Assert.Contains("phase Writing", failed.Text, StringComparison.Ordinal);
        Assert.Contains("SPO1028", failed.Text, StringComparison.Ordinal);

        Assert.Contains(lines, l => l.Id.Id == (int)SpoTraceEvent.CommandFinish && l.Level == LogLevel.Debug && l.Category == "Frelis.SPO.Command" && l.Text.StartsWith("Insert ", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Id.Id == (int)SpoTraceEvent.CommandFinish && l.Level == LogLevel.Debug && l.Category == "Frelis.SPO.Query" && l.Text.StartsWith("Query ", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Id.Id == (int)SpoTraceEvent.CommandFinish && l.Category == "Frelis.SPO.Schema");
        Assert.Contains(lines, l => l.Id.Id == (int)SpoTraceEvent.CommandFailed && l.Level == LogLevel.Error && l.Category == "Frelis.SPO.Command");
        // The space of the failed commit is also disposed with its pending object, so two spaces report discarded changes.
        var discarded = lines.Where(l => l.Id.Id == (int)SpoTraceEvent.ChangesDiscarded).ToList();
        Assert.Equal(2, discarded.Count);
        Assert.All(discarded, l => Assert.Equal((LogLevel.Warning, "Frelis.SPO.Diagnostics"), (l.Level, l.Category)));
        Assert.All(lines, l => Assert.StartsWith("Frelis.SPO.", l.Category, StringComparison.Ordinal));
    }

    // Card P1.F16.3c: roots stored in the database as they are warn at every start; a server key keeps the log quiet.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RootKeysInTheDatabaseWithoutAServerKeyWarnAtStartOnly(bool withServerKey)
    {
        // Log messages are translated; this test reads the English text.
        var previous = System.Globalization.CultureInfo.CurrentUICulture;
        System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.InvariantCulture;
        try
        {
            using var db = new TempDatabase(Marker);
            var capture = new LogCapture();
            var definition = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<HostingModule>().UseKeyTable().Define();
            using (var provider = new ServiceCollection()
                .AddLogging(l => l.SetMinimumLevel(LogLevel.Trace).AddProvider(capture))
                .AddSpo(definition, o =>
                {
                    (o.Database, o.ConnectionString) = ("sqlite", db.ConnectionString);
                    o.UseTenantKeys(Frelis.SPO.Core.Protection.SpoTenantKeys.StoredInDatabase(withServerKey ? new byte[32] : (ReadOnlyMemory<byte>?)null));
                })
                .BuildServiceProvider())
            {
                for (var i = 0; i < 2; i++)
                {
                    using var space = Open(provider);
                    _ = space.Query<HsNote>().ToList();
                }
            }

            var warnings = capture.Lines.Where(l => l.Id.Id == (int)SpoTraceEvent.TenantKeysUnprotected).ToList();
            if (withServerKey)
            {
                Assert.Empty(warnings);
                return;
            }
            var warning = Assert.Single(warnings);
            Assert.Equal((LogLevel.Warning, "Frelis.SPO.Security"), (warning.Level, warning.Category));
            Assert.Contains("server key", warning.Text, StringComparison.Ordinal);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void TheCommandLineNamesTheParametersAndTypesNeverTheirValues()
    {
        using var db = new TempDatabase(Marker);
        var capture = new LogCapture();
        using (var provider = Services(db, capture))
        using (var space = Open(provider))
        {
            space.CreateObject<HsNote>().Text = Marker;
            space.CommitChanges();
        }

        var insert = capture.Lines.First(l => l.Id.Id == (int)SpoTraceEvent.CommandFinish && l.Text.StartsWith("Insert ", StringComparison.Ordinal));
        Assert.Contains("Parameters: ", insert.Text, StringComparison.Ordinal);
        Assert.Contains(":String", insert.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void NoEventOfAFailedCommitCarriesAValueAKeyOrTheDriversText()
    {
        using var db = new TempDatabase(Marker);
        var capture = new LogCapture();
        var id = Guid.CreateVersion7();
        using (var provider = Services(db, capture))
        {
            using (var space = Open(provider))
            {
                space.CreateObject<HsNote>(id).Text = Marker;
                space.CommitChanges();
            }
            using (var space = Open(provider))
            {
                space.CreateObject<HsNote>(id).Text = Marker + "-again";
                Assert.Throws<SpoUniqueViolationException>(space.CommitChanges);
            }
        }

        Assert.DoesNotContain(capture.Lines, l => l.Text.Contains(Marker, StringComparison.Ordinal) || l.Text.Contains(id.ToString(), StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(capture.Lines, l => l.Text.Contains("UNIQUE constraint", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ARawStringStatementShowsItsHashAndLengthOnly()
    {
        using var db = new TempDatabase(Marker);
        var capture = new LogCapture();
        using (var provider = Services(db, capture))
        using (var space = Open(provider))
            Assert.Equal(1, space.SqlQuery<int>($"SELECT 1 /* {Marker}-text */", new SpoSqlParameters()).ToList().Single());

        var line = Assert.Single(capture.Lines, l => l.Id.Id == (int)SpoTraceEvent.CommandFinish && l.Text.StartsWith("Raw raw", StringComparison.Ordinal));
        Assert.Contains("runtime SQL text withheld: hash ", line.Text, StringComparison.Ordinal);
        Assert.Contains(" characters", line.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(capture.Lines, l => l.Text.Contains(Marker, StringComparison.Ordinal));
    }

    [Fact]
    public void ARawStringStatementShowsItsTextWhenTheLayerOptsIn()
    {
        using var db = new TempDatabase(Marker);
        var capture = new LogCapture();
        using (var provider = Services(db, capture, logRuntimeSql: true))
        using (var space = Open(provider))
            Assert.Equal(1, space.SqlQuery<int>($"SELECT 1 /* {Marker}-text */", new SpoSqlParameters()).ToList().Single());

        var line = Assert.Single(capture.Lines, l => l.Id.Id == (int)SpoTraceEvent.CommandFinish && l.Text.StartsWith("Raw raw", StringComparison.Ordinal));
        Assert.Contains(Marker + "-text", line.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void AnInterpolatedRawStatementShowsItsLiteralTextAndNeverItsValues()
    {
        using var db = new TempDatabase(Marker);
        var capture = new LogCapture();
        using (var provider = Services(db, capture))
        using (var space = Open(provider))
        {
            var value = Marker + "-value";
            Assert.Equal(1, space.SqlQuery<int>($"SELECT 1 /* literal-part */ WHERE {value} = {value}").ToList().Single());
        }

        var line = Assert.Single(capture.Lines, l => l.Id.Id == (int)SpoTraceEvent.CommandFinish && l.Text.StartsWith("Raw raw", StringComparison.Ordinal));
        Assert.Contains("literal-part", line.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(capture.Lines, l => l.Text.Contains(Marker, StringComparison.Ordinal));
    }
}
