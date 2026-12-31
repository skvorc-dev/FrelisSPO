using System.Globalization;
using Xunit;

namespace Frelis.SPO.Tests.Unit;

/// <summary>
/// Reports the culture and time zone the test process really runs under. The CI leg that runs the suites under a
/// non-English culture and a non-UTC zone sets <c>SPO_CULTURE_PROOF</c> to a file path and compares the file with
/// the expected line, so a setting that does not reach the process fails the leg instead of passing by accident.
/// </summary>
public sealed class CultureLegTests
{
    [Fact]
    public void ReportsTheCultureAndTimeZoneOfTheTestProcess()
    {
        var expectedCulture = Environment.GetEnvironmentVariable("LC_ALL") switch
        {
            "hr_HR.UTF-8" => "hr-HR",
            "tr_TR.UTF-8" => "tr-TR",
            _ => null,
        };
        if (expectedCulture is not null)
            Assert.Equal(expectedCulture, CultureInfo.CurrentCulture.Name);

        var zone = TimeZoneInfo.Local;
        var line = string.Create(CultureInfo.InvariantCulture,
            $"culture={CultureInfo.CurrentCulture.Name} decimal={1.5m.ToString(CultureInfo.CurrentCulture)} zone={zone.Id} offsets={zone.GetUtcOffset(new DateTime(2026, 1, 15)).TotalMinutes}/{zone.GetUtcOffset(new DateTime(2026, 7, 15)).TotalMinutes}");

        var path = Environment.GetEnvironmentVariable("SPO_CULTURE_PROOF");
        if (!string.IsNullOrEmpty(path))
        {
            File.WriteAllText(path, line + "\n");
        }

        Assert.StartsWith("culture=", line, StringComparison.Ordinal);
    }
}
