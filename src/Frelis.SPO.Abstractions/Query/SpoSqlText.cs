namespace Frelis.SPO.Abstractions.Query;

/// <summary>The SQL a query would run, with its parameters as names and types, from <c>ToSqlString</c> (card P1.F18.8, D-105 (3)).</summary>
/// <remarks>
/// <para>
/// The text is the statement the provider would send for the query, built by the same pipeline as execution (tenant and company scope, soft
/// delete, global filters, query filters), with parameter markers only: <b>no value is ever in the text</b>, and none in <see cref="Parameters"/>
/// unless <c>ToSqlString(includeValues: true)</c> asked for the redacted values on a data layer that switched them on,
/// so otherwise a filter value typed by a user cannot show up. Nothing was opened or executed to make it.
/// </para>
/// <para>
/// <b>For diagnostics only.</b> The text names tables and columns of the model and the scope conditions of the context, so keep it out of
/// responses to callers who must not see the model. It is not an input for raw SQL execution: the markers are bound by the provider, and a
/// copy of the text with values pasted in is a hand-built statement (SPO0077). Includes and other follow-up statements are not part of it.
/// Experimental (D-64).
/// </para>
/// </remarks>
public sealed class SpoSqlText
{
    internal SpoSqlText(string text, IReadOnlyList<SpoSqlTextParameter> parameters)
    {
        Text = text;
        Parameters = parameters;
    }

    /// <summary>The SQL text with parameter markers.</summary>
    public string Text { get; }

    /// <summary>The parameters in marker order: names and types only.</summary>
    public IReadOnlyList<SpoSqlTextParameter> Parameters { get; }

    /// <summary>The SQL text; the same as <see cref="Text"/>.</summary>
    public override string ToString() => Text;
}
