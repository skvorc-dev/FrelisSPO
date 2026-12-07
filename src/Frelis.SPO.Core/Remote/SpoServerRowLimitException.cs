namespace Frelis.SPO.Core.Remote;

/// <summary>
/// Thrown by a server read entry when an answer would carry more rows than its budget: the query's own rows, or the rows of its loads and includes
/// counted with them (card P1.F26.19). The middle tier answers it with the limit error for <c>MaxPageSize</c> (SPO1210).
/// </summary>
/// <remarks>Internal and without a message: it never reaches a local caller, and the envelope carries only the code and the limit's name.</remarks>
internal sealed class SpoServerRowLimitException : Exception
{
}
