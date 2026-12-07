using System.Globalization;
using Frelis.SPO.Core.Data;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Localization;

public sealed class ValueMessageTests
{
    [Fact]
    public void TextContainsNulMessageIsLocalized()
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo("en");
            var en = SpoValueException.TextContainsNul("T", "C");
            Assert.Equal("SPO1026", en.Code);
            Assert.Contains("NUL character", en.Message);

            CultureInfo.CurrentUICulture = new CultureInfo("de");
            Assert.Contains("NUL-Zeichen", SpoValueException.TextContainsNul("T", "C").Message);

            CultureInfo.CurrentUICulture = new CultureInfo("hr");
            Assert.Contains("NUL znak", SpoValueException.TextContainsNul("T", "C").Message);

            CultureInfo.CurrentUICulture = new CultureInfo("es");
            Assert.Contains("carácter NUL", SpoValueException.TextContainsNul("T", "C").Message);

            CultureInfo.CurrentUICulture = new CultureInfo("ja-JP"); // fallback to en
            Assert.Contains("NUL character", SpoValueException.TextContainsNul("T", "C").Message);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
