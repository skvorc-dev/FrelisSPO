namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Leaves a plain persistent field out of the export of its person (D-94).</summary>
/// <remarks>
/// <para>The export of a person includes every stored field of the person's row that is not confidential; this attribute removes one that is neither
/// <see cref="SpoGdprAttribute"/> nor <see cref="SpoPrivacyAttribute"/>. A protected personal field uses <see cref="SpoGdprAttribute.ExportExclude"/>.
/// It is the application's responsibility to decide that leaving a field out is lawful.</para>
/// <para>Only on a plain persistent field of a data subject, a reusable base class, a <see cref="SpoSecurityRelevantAttribute"/> class or its derived classes, or a field explicitly marked <see cref="SpoSecretAttribute"/> (SPO0179). This allows an inherited exclusion if an application derives a data-subject user class. Experimental (D-64).</para>
/// </remarks>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class SpoExportExcludeAttribute : Attribute;
