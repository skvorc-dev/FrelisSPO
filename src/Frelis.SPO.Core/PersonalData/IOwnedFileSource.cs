using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Providers;

namespace Frelis.SPO.Core.PersonalData;

/// <summary>
/// Seam for listing files owned by a data subject during a snapshot export (card P1.F17.3a). Empty until file storage (F5d) lands.
/// </summary>
internal interface IOwnedFileSource
{
    ValueTask<IReadOnlyList<OwnedFileReference>> ListAsync(bool async, ISpoConnection connection, EntityId subjectRoot, SpoKeyValue key, CancellationToken cancellationToken);
}

/// <summary>Default empty file source used until file storage (F5d) is implemented.</summary>
internal sealed class EmptyOwnedFileSource : IOwnedFileSource
{
    public static readonly EmptyOwnedFileSource Instance = new();

    private EmptyOwnedFileSource() { }

    public ValueTask<IReadOnlyList<OwnedFileReference>> ListAsync(bool async, ISpoConnection connection, EntityId subjectRoot, SpoKeyValue key, CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<OwnedFileReference>>([]);
}
