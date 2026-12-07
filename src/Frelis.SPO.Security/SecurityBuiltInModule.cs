using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;

namespace Frelis.SPO.Security;

/// <summary>The security tables of a model with built-in users: the rule tables and, before the sign-in cards, users, user companies and role assignments.</summary>
internal sealed class SecurityBuiltInModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [.. SecurityStreams.RuleEntities(), .. SecurityStreams.UserEntities()];

    public string Stream => SecurityStreams.Security;
}
