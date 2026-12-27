namespace Frelis.SPO.Core.Model;

/// <summary>Creates the security service of the registered model definition. The security package registers it, so that a host that does not know the
/// package can ask for the service at startup; a registered service is otherwise only created when something resolves it.</summary>
internal interface ISpoSecurityStarter
{
    /// <summary>Creates the service when it does not exist yet.</summary>
    void Start();
}
