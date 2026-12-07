namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Excludes a property's old and new values from the audit trail (D-92, card P1.F15.1): the log records that the field changed and stores no value.</summary>
/// <remarks>Experimental (D-64). Cannot be combined with <see cref="SpoAuditMaskAttribute"/> on the same property (<c>SPO0128</c>).</remarks>
[AttributeUsage(AttributeTargets.Property, Inherited = false, AllowMultiple = false)]
public sealed class SpoAuditExcludeAttribute : Attribute;
