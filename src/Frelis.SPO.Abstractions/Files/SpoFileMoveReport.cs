namespace Frelis.SPO.Abstractions.Files;

/// <summary>What a move of file content did (D-90, card P1.F5d.5b).</summary>
/// <remarks>Experimental (D-64).</remarks>
/// <param name="Moved">The files whose rows name the new store now.</param>
/// <param name="Errors">The files that were not moved, by id and reason; their rows are unchanged.</param>
public sealed record SpoFileMoveReport(int Moved, IReadOnlyList<string> Errors);
