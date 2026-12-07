using System.Diagnostics;
using Frelis.SPO.Core.Diagnostics;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>The rule that shows one parameter value (card P1.F23.4, D-190), on a real driver command.</summary>
public sealed class ValueRedactionTests
{
    private const string Marker = "MARKER-rule-77d0";
    private static readonly ValueRedaction Rule = new(["App.Plain"], ["t_secret"]);

    private static SqliteCommand Command(string sql, string name, object value)
    {
        var command = new SqliteCommand(sql);
        command.Parameters.AddWithValue(name, value);
        return command;
    }

    [Theory]
    [InlineData("App.Plain", "SELECT * FROM \"t_plain\" WHERE \"c\" = @p0", true)]
    [InlineData("App.Plain", "SELECT * FROM \"t_plain\" JOIN \"t_secret\" ON 1 WHERE \"c\" = @p0", false)]
    [InlineData("App.Plain", "SELECT * FROM [T_SECRET] WHERE [c] = @p0", false)]
    [InlineData("App.Plain", "SELECT * FROM \"t_secret_other\" WHERE \"c\" = @p0", true)]
    [InlineData("App.Other", "SELECT * FROM \"t_plain\" WHERE \"c\" = @p0", false)]
    [InlineData(null, "SELECT * FROM \"t_plain\" WHERE \"c\" = @p0", false)]
    public void TextIsShownOnlyForAKnownCleanClassAndNoSensitiveTable(string? entity, string sql, bool shown)
    {
        using var command = Command(sql, "@p0", Marker);

        var value = Assert.Single(Rule.Describe(SpoTraceOperation.Query, entity, command));

        Assert.Equal(shown ? "'" + Marker + "'" : ValueRedaction.Redacted, value);
    }

    [Fact]
    public void AViewOverASensitiveTableOrOverSuchAViewShowsNoText()
    {
        var rule = new ValueRedaction(["App.Outer", "App.Inner", "App.Plain"], ["t_secret"]);
        Assert.True(rule.ShowsText("App.Outer", "SELECT * FROM \"v_outer\""));

        rule.JudgeViews(
        [
            ("App.Outer", "v_outer", "SELECT * FROM \"v_inner\""),
            ("App.Inner", "v_inner", "SELECT * FROM \"t_secret\""),
            ("App.Plain", "v_plain", "SELECT * FROM \"t_plain\""),
        ]);

        Assert.False(rule.ShowsText("App.Outer", "SELECT * FROM \"v_outer\""));
        Assert.False(rule.ShowsText("App.Inner", "SELECT * FROM \"v_inner\""));
        Assert.True(rule.ShowsText("App.Plain", "SELECT * FROM \"v_plain\""));
    }

    [Theory]
    [InlineData("@Loggable")]
    [InlineData("@password=' OR 1=1 --")]
    [InlineData("@p0\r\nfake log line")]
    public void AHostileParameterNameStaysAName(string name)
    {
        using var hidden = Command("SELECT @x", name, Marker);
        Assert.Equal(ValueRedaction.Redacted, Assert.Single(Rule.Describe(SpoTraceOperation.Raw, "raw", hidden)));
        using var sensitive = Command("SELECT * FROM \"t_secret\"", name, Marker);
        Assert.Equal(ValueRedaction.Redacted, Assert.Single(Rule.Describe(SpoTraceOperation.Query, "App.Plain", sensitive)));

        using var span = new Activity("test") { IsAllDataRequested = true };
        SpoActivities.AddParameters(span, sensitive, [ValueRedaction.Redacted]);

        var tag = Assert.Single(span.TagObjects);
        Assert.StartsWith(SpoActivities.DbQueryParameter, tag.Key, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', tag.Key);
        Assert.Equal(ValueRedaction.Redacted, tag.Value);
    }

    [Fact]
    public void BinaryAndUnknownTypesAreRedactedAndTextCannotForgeALine()
    {
        Assert.Equal(ValueRedaction.Redacted, ValueRedaction.Show(new byte[] { 1 }, text: true, raw: false));
        Assert.Equal(ValueRedaction.Redacted, ValueRedaction.Show(new byte[16], text: true, raw: false));
        Assert.Equal(ValueRedaction.Redacted, ValueRedaction.Show(new Uri("https://example.test/" + Marker), text: true, raw: false));
        Assert.Equal("NULL", ValueRedaction.Show(DBNull.Value, text: false, raw: true));
        Assert.Equal(@"'a\u000a\u2028b'", ValueRedaction.Show("a\n\u2028b", text: true, raw: false));
        Assert.Equal("[1, 2]", ValueRedaction.Show(new[] { 1, 2 }, text: false, raw: false));
        Assert.Equal($"[{ValueRedaction.Redacted}]", ValueRedaction.Show(new[] { Marker }, text: false, raw: false));
        Assert.Equal($"[{ValueRedaction.Redacted}]", ValueRedaction.Show(new[] { new byte[] { 1 } }, text: true, raw: false));
    }

    [Theory]
    [InlineData(256, false)]
    [InlineData(257, true)]
    public void ATextOverTheLimitIsCutWithAMarker(int length, bool cut)
    {
        var shown = ValueRedaction.Show(new string('a', length), text: true, raw: false);

        Assert.Equal(cut ? $"'{new string('a', 256)}<cut: {length} characters>'" : $"'{new string('a', length)}'", shown);
    }

    [Fact]
    public void ACutNeverSplitsASurrogatePair()
    {
        var shown = ValueRedaction.Show(new string('a', 255) + "\U0001F600" + "tail", text: true, raw: false);

        Assert.StartsWith("'" + new string('a', 255) + "<cut:", shown, StringComparison.Ordinal);
    }
}
