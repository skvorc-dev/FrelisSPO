using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>
/// Is told after a commit that changed rows of a type marked <see cref="SpoSecurityRelevantAttribute"/> (D-88, card P1.F10.10;
/// experimental, D-64), for example to drop cached permissions.
/// </summary>
/// <remarks>
/// Registered with <c>SpoDataLayerOptions.UseSecurityChangeSink</c>. Called once per commit (or per transaction block) that inserted,
/// updated, deleted, restored or purged at least one object of a marked type, after the transaction committed and before the
/// <c>OnSaved</c> and <c>OnDeleted</c> hooks; never for a failed or cancelled commit, never inside an open transaction block. A sink that
/// throws does not undo the commit: its exception joins the other after-commit failures in <c>SpoAfterCommitException</c>. A sink must
/// not call the ObjectSpace. Changes to many-to-many link rows alone do not call it.
/// </remarks>
public interface ISpoSecurityChangeSink
{
    /// <summary>Rows of <paramref name="types"/> changed in <paramref name="tenantId"/>.</summary>
    /// <param name="tenantId">The tenant of the ObjectSpace that committed, or null for a model without tenant mode.</param>
    /// <param name="types">The marked types the commit changed, each once, in the order the commit first wrote them.</param>
    void SecurityDataChanged(Guid? tenantId, IReadOnlyList<EntityMetadata> types);
}
