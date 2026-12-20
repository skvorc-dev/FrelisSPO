namespace Frelis.SPO.Tooling;

/// <summary>Reports every catalog item omitted or not represented in the generated model.</summary>
public sealed class ScaffoldReport
{
    internal ScaffoldReport(IReadOnlyList<ScaffoldIssue> issues) => Issues = Array.AsReadOnly(issues.ToArray());

    /// <summary>The issues in stable catalog order.</summary>
    public IReadOnlyList<ScaffoldIssue> Issues { get; }
}
