namespace Frelis.SPO.Abstractions.Exceptions;

/// <summary>File content cannot be stored or read (D-90, card P1.F5d.3).</summary>
/// <remarks>Experimental (D-64). The message names a store, never a file name or content.</remarks>
public sealed class SpoFileStoreException : Exception
{
    /// <summary>A row names a store that is not registered, so its content cannot be opened.</summary>
    public const string UnknownStore = "SPO1614";

    /// <summary>The content a store took or holds is not what it was given.</summary>
    public const string ContentMismatch = "SPO1615";

    /// <summary>The model has no file store, so no content can be taken in.</summary>
    public const string NoStore = "SPO1617";

    /// <summary>A synchronous call reached a store that has no synchronous form.</summary>
    public const string NoSynchronousForm = "SPO1618";

    /// <summary>The content of a file that is not committed yet was asked for.</summary>
    public const string ContentNotStored = "SPO1619";

    /// <summary>A path of the file-system store runs through a link, so nothing is read or written there.</summary>
    public const string UnsafePath = "SPO1625";

    internal SpoFileStoreException(string code, string store, string message)
        : base(message)
    {
        Code = code;
        Store = store;
    }

    /// <summary>The stable error code, one of the constants of this class.</summary>
    public string Code { get; }

    /// <summary>The name of the store, or an empty text when the error is not about one.</summary>
    public string Store { get; }
}
