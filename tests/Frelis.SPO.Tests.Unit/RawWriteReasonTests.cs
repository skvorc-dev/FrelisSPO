using Frelis.SPO.Core.Audit;
using Xunit;

namespace Frelis.SPO.Tests.Unit;

/// <summary>The reason of a <c>RawWrite</c> audit entry (card P1.CR.18): the tables are named whole or the write does not run.</summary>
public sealed class RawWriteReasonTests
{
    [Fact]
    public void TablesThatFitTheReasonAreAcceptedAndReadBack()
    {
        string[] tables = ["a_table", "b_table"];
        Assert.True(AuditEntryBuilder.RawWriteTablesFit(tables));
        var reason = AuditEntryBuilder.RawWriteReason(tables, 5, "0123456789abcdef", "why");
        Assert.Equal(tables, AuditEntryBuilder.RawWriteTables(reason));
        Assert.True(AuditEntryBuilder.RawWriteNamesTable(reason, "b_table"));
        Assert.False(AuditEntryBuilder.RawWriteNamesTable(reason, "c_table"));
    }

    [Fact]
    public void TablesThatCouldNotBeRecordedWholeAreNotAccepted()
    {
        var tables = Enumerable.Range(0, 20).Select(static i => new string((char)('a' + i), 60)).ToList();
        Assert.False(AuditEntryBuilder.RawWriteTablesFit(tables));
        // The longest list that fits is stored whole, the row count and the hash with it.
        var fitting = tables.Take(15).ToList();
        Assert.True(AuditEntryBuilder.RawWriteTablesFit(fitting));
        var reason = AuditEntryBuilder.RawWriteReason(fitting, int.MaxValue, "0123456789abcdef", null);
        Assert.True(reason.Length <= Frelis.SPO.Core.Audit.AuditTables.ReasonLength);
        Assert.Equal(fitting, AuditEntryBuilder.RawWriteTables(reason));
    }

    [Fact]
    public void AnEntryThatLostItsEndCountsForEveryTable()
    {
        // What an older cut text looks like: no row count after the list. It cannot prove which tables it named.
        var cut = "raw-write: tables=" + string.Join(',', Enumerable.Range(0, 30).Select(static i => new string('t', 40) + i));
        Assert.True(AuditEntryBuilder.RawWriteNamesTable(cut, "any_other_table"));
        Assert.Empty(AuditEntryBuilder.RawWriteTables(cut));
        Assert.False(AuditEntryBuilder.RawWriteNamesTable("something else", "any_other_table"));
    }
}
