namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Masks a property's values in the audit trail (D-92, card P1.F15.1): stored encrypted under the audit key alongside a masked hint (e.g. <c>****1234</c>).</summary>
/// <remarks>Experimental (D-64). Cannot be combined with <see cref="SpoAuditExcludeAttribute"/> (<c>SPO0128</c>); redundant on a <c>[SpoGdpr]</c> or <c>[SpoPrivacy]</c> property (<c>SPO0129</c>).</remarks>
[AttributeUsage(AttributeTargets.Property, Inherited = false, AllowMultiple = false)]
public sealed class SpoAuditMaskAttribute : Attribute;
