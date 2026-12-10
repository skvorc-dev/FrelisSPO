using System.Diagnostics;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Sql;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>The rule that shows one parameter value (card P1.F23.4, D-190), on a real driver command.</summary>
public sealed class ValueRedactionTests
{
    private const string Marker = "MARKER-rule-77d0";
    private static readonly ValueRedaction Rule = new();

    private static SqliteCommand Command(string sql, string name, object value)
    {
        var command = new SqliteCommand(sql);
        command.Parameters.AddWithValue(name, value);
        return command;
    }

    [Fact]
    public void TheSameValueIsRedactedOrShownAccordingToItsOwnParameterField()
    {
        using var lease = ValueMarks.Lease();
        using var command = Command("SELECT @p0, @p1, @p2", "@p0", Marker);
        command.Parameters.AddWithValue("@p1", Marker);
        command.Parameters.AddWithValue("@p2", Marker);
        var field = new PropertyMetadata(1, "Text", typeof(string), isNullable: false);
        ParameterField.Bind(command, [new(field, true), new(field, false), null]);

        Assert.Equal([ValueRedaction.Redacted, "'" + Marker + "'", ValueRedaction.Redacted], Rule.Describe(SpoTraceOperation.Query, command));
        ParameterField.Bind(command, fields: null);
        Assert.All(Rule.Describe(SpoTraceOperation.Query, command), value => Assert.Equal(ValueRedaction.Redacted, value));
    }

    [Fact]
    public void AuthorizingARawArgumentDoesNotAuthorizeAnotherSlotHoldingTheSameValue()
    {
        using var lease = ValueMarks.Lease();
        using var command = Command("SELECT @p0, @p1", "@p0", Marker);
        command.Parameters.AddWithValue("@p1", Marker);
        ParameterField.Bind(command, [ParameterField.LoggableRaw, null]);

        Assert.Equal(["'" + Marker + "'", ValueRedaction.Redacted], Rule.Describe(SpoTraceOperation.Raw, command));
        Assert.All(Rule.Describe(SpoTraceOperation.Query, command), value => Assert.Equal(ValueRedaction.Redacted, value));
    }

    [Fact]
    public void AParameterWithoutAFieldStaysRedactedRegardlessOfItsValueType()
    {
        using var command = Command("SELECT @p0, @p1, @p2", "@p0", 918273);
        command.Parameters.AddWithValue("@p1", Guid.CreateVersion7());
        command.Parameters.AddWithValue("@p2", DBNull.Value);
        Assert.All(Rule.Describe(SpoTraceOperation.Query, command), value => Assert.Equal(ValueRedaction.Redacted, value));
    }

    [Theory]
    [InlineData("@Loggable")]
    [InlineData("@password=' OR 1=1 --")]
    [InlineData("@p0\r\nfake log line")]
    public void AHostileParameterNameStaysAName(string name)
    {
        using var hidden = Command("SELECT @x", name, Marker);
        Assert.Equal(ValueRedaction.Redacted, Assert.Single(Rule.Describe(SpoTraceOperation.Raw, hidden)));
        using var sensitive = Command("SELECT * FROM \"t_secret\"", name, Marker);
        Assert.Equal(ValueRedaction.Redacted, Assert.Single(Rule.Describe(SpoTraceOperation.Query, sensitive)));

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
        Assert.Equal(ValueRedaction.Redacted, ValueRedaction.Show(new byte[] { 1 }));
        Assert.Equal(ValueRedaction.Redacted, ValueRedaction.Show(new byte[16]));
        Assert.Equal(ValueRedaction.Redacted, ValueRedaction.Show(new Uri("https://example.test/" + Marker)));
        Assert.Equal("NULL", ValueRedaction.Show(DBNull.Value));
        Assert.Equal(@"'a\u000a\u2028b'", ValueRedaction.Show("a\n\u2028b"));
        Assert.Equal("[1, 2]", ValueRedaction.Show(new[] { 1, 2 }));
        Assert.Equal($"[{ValueRedaction.Redacted}]", ValueRedaction.Show(new[] { new byte[] { 1 } }));
    }

    [Theory]
    [InlineData(256, false)]
    [InlineData(257, true)]
    public void ATextOverTheLimitIsCutWithAMarker(int length, bool cut)
    {
        var shown = ValueRedaction.Show(new string('a', length));

        Assert.Equal(cut ? $"'{new string('a', 256)}<cut: {length} characters>'" : $"'{new string('a', length)}'", shown);
    }

    [Fact]
    public void ACutNeverSplitsASurrogatePair()
    {
        var shown = ValueRedaction.Show(new string('a', 255) + "\U0001F600" + "tail");

        Assert.StartsWith("'" + new string('a', 255) + "<cut:", shown, StringComparison.Ordinal);
    }
}
