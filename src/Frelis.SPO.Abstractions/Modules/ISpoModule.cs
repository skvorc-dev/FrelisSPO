using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Abstractions.Modules;

/// <summary>An application module that contributes entities and view declarations to a model (D-36).</summary>
/// <remarks>Modules are registered explicitly with <c>SpoModelBuilder.AddModule</c>; there is no assembly scanning.</remarks>
public interface ISpoModule
{
    /// <summary>The entities this module contributes.</summary>
    IEnumerable<EntityMetadata> Entities { get; }

    /// <summary>The view declarations this module contributes for model validation.</summary>
    IEnumerable<ViewMetadata> Views => [];

    /// <summary>The ID of this module's migration stream (D-68); the default is the module type's full name.</summary>
    /// <remarks>Set once and never changed: it is stored in the migration history. Override it to keep a stable name when the type moves.</remarks>
    string Stream => GetType().FullName ?? GetType().Name;

    /// <summary>The migration streams this module's views or entities depend on (card P1.F19.5b, D-100). Experimental (D-64).</summary>
    IEnumerable<string> DependsOnStreams => [];

    /// <summary>The update scripts of this module, declared by hand (no scan); see <see cref="Updates.ISpoUpdateScript"/> (D-187).</summary>
    /// <remarks>Modules are updated in registration order, so a module that depends on another registers after it.</remarks>
    IEnumerable<Updates.ISpoUpdateScript> UpdateScripts => [];

    /// <summary>The seeders of this module, declared by hand (no scan); see <see cref="Updates.ISpoSeeder"/> (D-187).</summary>
    IEnumerable<Updates.ISpoSeeder> Seeders => [];
}
