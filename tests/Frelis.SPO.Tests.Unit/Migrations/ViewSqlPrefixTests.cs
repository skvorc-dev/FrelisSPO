using Frelis.SPO.Core.Migrations;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Migrations;

public sealed class ViewSqlPrefixTests
{
    [Theory]
    [InlineData("SELECT 1 FROM {prefix}A", "SELECT 1 FROM app_A")]
    [InlineData("SELECT 1 FROM \"{prefix}A\"", "SELECT 1 FROM \"app_A\"")]
    [InlineData("SELECT [it's], 1 FROM [dbo].[{prefix}A]", "SELECT [it's], 1 FROM [dbo].[app_A]")]
    [InlineData("SELECT '{prefix}', 'it''s {prefix}' FROM {prefix}A", "SELECT '{prefix}', 'it''s {prefix}' FROM app_A")]
    [InlineData("SELECT $${prefix}$$, $t$it's $$ {prefix}$t$ FROM {prefix}A", "SELECT $${prefix}$$, $t$it's $$ {prefix}$t$ FROM app_A")]
    [InlineData("SELECT E'it\\'s {prefix}' FROM {prefix}A", "SELECT E'it\\'s {prefix}' FROM app_A")]
    [InlineData("SELECT ARRAY['{prefix}'] FROM {prefix}A", "SELECT ARRAY['{prefix}'] FROM app_A")]
    [InlineData("SELECT /* customer's\nlabel */ '{prefix}' FROM {prefix}A", "SELECT /* customer's\nlabel */ '{prefix}' FROM app_A")]
    [InlineData("SELECT /* ' /* inner */ ' {prefix} */ '{prefix}' FROM {prefix}A", "SELECT /* ' /* inner */ ' {prefix} */ '{prefix}' FROM app_A")]
    [InlineData("SELECT /* opens /* once */ '{prefix}' FROM {prefix}A", "SELECT /* opens /* once */ '{prefix}' FROM app_A")]
    [InlineData("SELECT 1 -- customer's label\nFROM {prefix}A", "SELECT 1 -- customer's label\nFROM app_A")]
    public void OnlyNamesTakeThePrefix(string select, string expected) => Assert.Equal(expected, ViewSqlPrefix.Expand(select, "app_"));
}
