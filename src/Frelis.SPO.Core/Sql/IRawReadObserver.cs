namespace Frelis.SPO.Core.Sql;

/// <summary>What one raw SQL read reports (D-136, card P1.F21.3a): the tables the caller named, whether the read was an accepted unfiltered one and why, a hash of the text, the rows read. Never the text and never a value.</summary>
internal sealed record RawReadReport(IReadOnlyList<string>? Tables, bool Unfiltered, string? Reason, string StatementHash, int Rows);

/// <summary>The internal report point of raw reads; the audit step uses it later (card P1.F21.3a).</summary>
internal interface IRawReadObserver
{
    void RawRead(RawReadReport report);
}
