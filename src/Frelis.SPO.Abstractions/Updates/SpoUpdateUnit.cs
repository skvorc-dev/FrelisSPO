namespace Frelis.SPO.Abstractions.Updates;

/// <summary>One tenant, or one company of a tenant, that an update script runs for (D-187): what the application's scope source returns.</summary>
/// <param name="TenantId">The tenant, or null in a model without tenant mode.</param>
/// <param name="CompanyId">The company, or null in a model without company mode.</param>
public readonly record struct SpoUpdateUnit(Guid? TenantId, Guid? CompanyId = null);
