using System.Globalization;
using Frelis.SPO.Core.Data;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

public sealed class SqliteValueMessageTests
{
    [Fact]
    public void NonUtcDateTimeMessageIsLocalized()
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo("de");
            Assert.Contains("nicht UTC", SpoValueException.DateTimeNotUtc("T", "C").Message);
            CultureInfo.CurrentUICulture = new CultureInfo("ja-JP");
            Assert.Contains("not UTC", SpoValueException.DateTimeNotUtc("T", "C").Message);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
