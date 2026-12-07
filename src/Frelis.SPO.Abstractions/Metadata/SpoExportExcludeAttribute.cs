namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Leaves a plain persistent field of a data-subject class out of the export of its person (D-94).</summary>
/// <remarks>
/// <para>The export of a person includes every stored field of the person's row that is not confidential; this attribute removes one that is neither
/// <see cref="SpoGdprAttribute"/> nor <see cref="SpoPrivacyAttribute"/>. A protected personal field uses <see cref="SpoGdprAttribute.ExportExclude"/>.
/// It is the application's responsibility to decide that leaving a field out is lawful.</para>
/// <para>Only on a persistent field of a class that is a data subject (<see cref="SpoDataSubjectAttribute"/>, SPO0179). Experimental (D-64).</para>
/// </remarks>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class SpoExportExcludeAttribute : Attribute;
