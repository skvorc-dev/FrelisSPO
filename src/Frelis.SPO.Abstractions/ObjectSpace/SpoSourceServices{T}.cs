using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Query;

namespace Frelis.SPO.Abstractions.ObjectSpace;

// What a request needs of the library, which lives in Core (card P1.F5b.11).
internal abstract class SpoSourceServices<T> where T : SPOLiteObject
{
    public abstract T CreateItem();

    public abstract Func<T, bool> Predicate(SpoFilter filter, ISpoExecutionContext context);

    public abstract Exception Unsupported(string what);
}
