using Frelis.SPO.Core.Remote;

namespace Frelis.SPO.MiddleTier.Pipeline;

/// <summary>The exposed entities by id with their operations, resolved from the model once when the routes are mapped (D-164).</summary>
internal sealed class RemoteAllowlist(IReadOnlyDictionary<Guid, SpoRemoteAccess> entities)
{
    private readonly IReadOnlyList<(Guid EntityId, int AccessMask)> exposed =
        entities.Where(static kv => kv.Value != SpoRemoteAccess.None).Select(static kv => (kv.Key, (int)kv.Value)).ToList();

    public IReadOnlyList<(Guid EntityId, int AccessMask)> Exposed => exposed;

    public bool Allows(Guid entity, SpoRemoteAccess access) => entities.TryGetValue(entity, out var allowed) && (allowed & access) == access;

    /// <summary>Whether the entity is exposed for any operation: only then may an error name it (card P1.F26.22).</summary>
    public bool Exposes(Guid entity) => entities.TryGetValue(entity, out var allowed) && allowed != SpoRemoteAccess.None;

    /// <exception cref="RemoteError">The entity is not exposed for the operation, or not in the model (SPO1215).</exception>
    public void Require(Guid entity, SpoRemoteAccess access)
    {
        if (!Allows(entity, access))
            throw RemoteError.NotExposed(entity);
    }

    /// <summary>
    /// Checks the entity each request names directly. Card P1.F26.8 adds every entity a read touches (includes, paths, derived types, link
    /// ends); the rows of a commit answer are checked by the commit operation (card P1.F26.9).
    /// </summary>
    public void RequireNamed(object body)
    {
        switch (body)
        {
            case SpoRemoteGet get: Require(get.Entity, SpoRemoteAccess.Read); break;
            case SpoRemoteFileRequest file: Require(file.Entity, SpoRemoteAccess.Read); break;
            case SpoRemoteUploadRequest upload: Require(upload.Entity, SpoRemoteAccess.Create); break;
            case SpoRemoteQueryRead query: Require(query.Query.Entity, SpoRemoteAccess.Read); break;
            case SpoRemoteLoad load: Require(load.Entity, SpoRemoteAccess.Read); break;
            case SpoRemoteRefresh refresh: Require(refresh.Entity, SpoRemoteAccess.Read); break;
            case SpoRemoteScalar scalar: Require(scalar.Query.Entity, SpoRemoteAccess.Read); break;
            case SpoChangeSet set:
                foreach (var entry in set.Entries)
                    Require(entry.Entity, entry switch
                    {
                        SpoChangeInsert => SpoRemoteAccess.Create,
                        SpoChangeDelete => SpoRemoteAccess.Delete,
                        _ => SpoRemoteAccess.Update,
                    });
                break;
        }
    }
}
