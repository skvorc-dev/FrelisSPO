namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Which lifecycle hooks, in which form (sync or async), an entity class overrides (D-78).</summary>
/// <remarks>
/// One bit per overridable hook method of the entity root, named after the method. The generator ORs the bits over the class and its
/// parents in the same compilation and records the result in <see cref="EntityMetadata.Hooks"/>, so a commit can skip a class without
/// hooks and detect an override of only the async form without reflection. Experimental (D-64).
/// </remarks>
[Flags]
public enum SpoHookMask
{
    /// <summary>No hook is overridden.</summary>
    None = 0,

    /// <summary><c>AfterConstruction</c>.</summary>
    AfterConstruction = 1 << 0,

    /// <summary><c>OnSaving</c>.</summary>
    OnSaving = 1 << 1,

    /// <summary><c>OnSavingAsync</c>.</summary>
    OnSavingAsync = 1 << 2,

    /// <summary><c>OnSavingServer</c>.</summary>
    OnSavingServer = 1 << 3,

    /// <summary><c>OnSavingServerAsync</c>.</summary>
    OnSavingServerAsync = 1 << 4,

    /// <summary><c>OnSaved</c>.</summary>
    OnSaved = 1 << 5,

    /// <summary><c>OnSavedAsync</c>.</summary>
    OnSavedAsync = 1 << 6,

    /// <summary><c>OnDeleting</c>.</summary>
    OnDeleting = 1 << 7,

    /// <summary><c>OnDeletingAsync</c>.</summary>
    OnDeletingAsync = 1 << 8,

    /// <summary><c>OnDeleted</c>.</summary>
    OnDeleted = 1 << 9,

    /// <summary><c>OnDeletedAsync</c>.</summary>
    OnDeletedAsync = 1 << 10,

    /// <summary><c>OnLoading</c>.</summary>
    OnLoading = 1 << 11,

    /// <summary><c>OnLoaded</c>.</summary>
    OnLoaded = 1 << 12,

    /// <summary><c>OnChanged</c>, the setter's hook: the setter calls it only for a class with this bit.</summary>
    OnChanged = 1 << 13,

    /// <summary><c>OnChanging</c>, the setter's hook before a value is stored: the setter calls it only for a class with this bit.</summary>
    OnChanging = 1 << 14,
}
