using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Hosting;
using Xunit;

namespace Frelis.SPO.Tests.Hosting;

/// <summary>Parameter values through the logger bridge (card P1.F23.4, D-190): only after <c>LogParameterValues</c>, with one warning at startup.</summary>
public sealed class LoggerValueTests
{
    private const string Marker = "MARKER8B31";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ValuesReachTheLogOnlyWithTheSwitch(bool values)
    {
        using var db = new TempDatabase();
        var capture = new LogCapture();
        using (var provider = new ServiceCollection()
            .AddLogging(l => l.SetMinimumLevel(LogLevel.Trace).AddProvider(capture))
            .AddSpo(HostingModel.Definition(), o =>
            {
                (o.Database, o.ConnectionString) = ("sqlite", db.ConnectionString);
                if (values)
                    o.DataLayer.LogParameterValues();
            })
            .BuildServiceProvider())
        {
            for (var i = 0; i < 2; i++)
            {
                using var space = provider.GetRequiredService<ISpoObjectSpaceFactory>().CreateObjectSpace();
                space.CreateObject<HsNote>().Text = Marker;
                space.CommitChanges();
            }
        }

        var warnings = capture.Lines.Where(l => l.Id.Id == (int)SpoTraceEvent.ParameterValuesLogged).ToList();
        if (!values)
        {
            Assert.Empty(warnings);
            Assert.DoesNotContain(capture.Lines, l => l.Text.Contains(Marker, StringComparison.Ordinal));
            return;
        }
        var warning = Assert.Single(warnings);
        Assert.Equal((LogLevel.Warning, SpoLoggerTrace.DiagnosticsCategory), (warning.Level, warning.Category));
        Assert.Contains(capture.Lines, l => l.Id.Id == (int)SpoTraceEvent.CommandFinish && l.Level == LogLevel.Debug && l.Text.Contains("='" + Marker + "'", StringComparison.Ordinal));
    }
}
