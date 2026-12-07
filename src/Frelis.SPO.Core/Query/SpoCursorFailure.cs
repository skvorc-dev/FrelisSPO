namespace Frelis.SPO.Core.Query;

/// <summary>Why <c>ToPageAfter</c> refused a cursor, or could not issue one (card P1.F18.4).</summary>
public enum SpoCursorFailure
{
    /// <summary>The cursor is malformed, was changed, or was not signed by this application (bad length, text, version, signature or content). SPO1282.</summary>
    Invalid,

    /// <summary>The cursor was signed with a key this application no longer has (a removed or process-local key). SPO1283.</summary>
    Expired,

    /// <summary>The cursor is genuine but belongs to another query: other filter, order, entity, tenant or company. SPO1284.</summary>
    NotThisQuery,

    /// <summary>The next cursor cannot be issued: the last row's key values do not fit a cursor of at most 1 024 characters. SPO1285.</summary>
    NotIssuable,
}
