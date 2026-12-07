namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Marks an entity class whose objects are persons: the data subjects personal data belongs to (D-93).</summary>
/// <remarks>
/// <para>Only on a <see cref="SpoEntityAttribute"/> class (SPO0115 otherwise); a class that derives from one is a data subject too.
/// The metadata records it as <see cref="EntityMetadata.IsDataSubject"/>.</para>
/// <para>The fields marked <see cref="SpoGdprAttribute"/> find their person through it. Whether every such value needs a person at
/// save time is a model-wide setting, <c>UsePersonalData(o =&gt; o.SubjectRequired(bool))</c>, true by default.</para>
/// <para>The attribute alone, with no protected field, changes nothing. Experimental (D-64).</para>
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = true)]
public sealed class SpoDataSubjectAttribute : Attribute;
