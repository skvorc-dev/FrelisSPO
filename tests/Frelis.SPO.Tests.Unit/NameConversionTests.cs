using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Schema;
using Xunit;

namespace Frelis.SPO.Tests.Unit;

public sealed class NameConversionTests
{
    [Theory]
    [InlineData("Id", "id")]
    [InlineData("IsDeleted", "is_deleted")]
    [InlineData("LastPlayed", "last_played")]
    [InlineData("DurationMs", "duration_ms")]
    [InlineData("HTTPServer", "http_server")]
    [InlineData("Url2Fa", "url2_fa")]
    [InlineData("ABC", "abc")]
    [InlineData("Name", "name")]
    public void SnakeCaseFollowsTheConvention(string clrName, string expected) =>
        Assert.Equal(expected, NameConversion.Apply(clrName, SpoNamingConvention.SnakeCase));

    [Theory]
    [InlineData("LastPlayed")]
    [InlineData("HTTPServer")]
    public void NoneKeepsTheClrName(string clrName) =>
        Assert.Equal(clrName, NameConversion.Apply(clrName, SpoNamingConvention.None));

    [Theory]
    [InlineData("Id", "id")]
    [InlineData("IsDeleted", "isdeleted")]
    [InlineData("LastPlayed", "lastplayed")]
    [InlineData("DurationMs", "durationms")]
    [InlineData("HTTPServer", "httpserver")]
    [InlineData("Url2Fa", "url2fa")]
    [InlineData("ABC", "abc")]
    [InlineData("Name", "name")]
    public void LowerCaseFollowsTheConvention(string clrName, string expected) =>
        Assert.Equal(expected, NameConversion.Apply(clrName, SpoNamingConvention.LowerCase));
}
