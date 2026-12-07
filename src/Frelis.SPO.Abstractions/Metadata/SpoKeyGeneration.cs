namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Who assigns the <c>Id</c> of an entity (<see cref="EntityMetadata.KeyGeneration"/>, D-135).</summary>
/// <remarks>Experimental (D-64).</remarks>
public enum SpoKeyGeneration
{
    /// <summary>The application assigns the key; an empty <c>Guid</c> key is filled by FrankenSPO.</summary>
    Application,

    /// <summary>The database generates the key at insert (<see cref="SpoDatabaseKeyAttribute"/>).</summary>
    Database,
}
