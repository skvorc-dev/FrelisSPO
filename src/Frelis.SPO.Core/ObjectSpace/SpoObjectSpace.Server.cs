using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

internal sealed partial class SpoObjectSpace
{
    /// <summary>How to open one more connection like this ObjectSpace's, when it was opened by the model (card P1.F18.7a); null for a data layer's own opener.</summary>
    internal ISpoConnectionOpener? SiblingOpener { get; init; }

    /// <summary>The opener this ObjectSpace was made with: the data layer's, a child's lend of its root's connection, or none.</summary>
    private ISpoConnectionOpener? ConnectionSource => opener;

    /// <summary>
    /// A second ObjectSpace on the same model, context and options with its own connection, for a server-mode collection (card P1.F18.7a):
    /// the user's ObjectSpace is never busy because a grid scrolls, and its identity map never grows.
    /// </summary>
    /// <remarks>It never releases the data layer's lease: that belongs to this ObjectSpace. Dispose the sibling before this one.</remarks>
    internal SpoObjectSpace CreateReader()
    {
        RefuseRemote("CreateServerCollection");
        ObjectDisposedException.ThrowIf(disposed, this);
        // A nested or linked ObjectSpace has no connection of its own: the reader opens its own on the root's data layer, with this ObjectSpace's
        // context (card P1.F5b.7). What the child holds in memory is not in it: rows are read-only, and the child's GetObject finds its own copy.
        var root = RootSpace;
        var source = root.ConnectionSource ?? root.SiblingOpener ?? throw new InvalidOperationException(CoreMessages.ServerCollectionNoConnectionSource);
        return new SpoObjectSpace(model, null, Context, options, new NoReleaseOpener(source), IsSystem, SystemReason) { IsBrowserHost = IsBrowserHost };
    }

    private sealed class NoReleaseOpener(ISpoConnectionOpener inner) : ISpoConnectionOpener
    {
        public ISpoConnection Open() => inner.Open();

        public ValueTask<ISpoConnection> OpenAsync(CancellationToken cancellationToken) => inner.OpenAsync(cancellationToken);

        public void Release()
        {
        }
    }
}
