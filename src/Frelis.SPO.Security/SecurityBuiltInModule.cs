using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;

namespace Frelis.SPO.Security;

/// <summary>The security tables of a model with built-in users, including company links, role assignments and external logins.</summary>
internal sealed class SecurityBuiltInModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [.. SecurityStreams.RuleEntities(), .. SecurityStreams.UserEntities()];

    public string Stream => SecurityStreams.Security;
}
