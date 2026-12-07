using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;

namespace Frelis.SPO.Security;

/// <summary>The security tables of a model with an external identity (D-149): the rule tables only, no user, assignment or sign-in table.</summary>
internal sealed class SecurityExternalModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => SecurityStreams.RuleEntities();

    public string Stream => SecurityStreams.Security;
}
