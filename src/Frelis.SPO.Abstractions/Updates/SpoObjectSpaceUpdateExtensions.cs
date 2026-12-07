using System.Linq.Expressions;
using System.Runtime.Versioning;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;

namespace Frelis.SPO.Abstractions.Updates;

/// <summary>Helpers for seeders (D-187).</summary>
public static class SpoObjectSpaceUpdateExtensions
{
    /// <summary>Returns the object that matches <paramref name="filter"/>, or creates one and calls <paramref name="init"/> on it.</summary>
    /// <typeparam name="T">The persistent class.</typeparam>
    /// <param name="space">The ObjectSpace, normally the system ObjectSpace of a seeder.</param>
    /// <param name="filter">What finds the object; the same filter should hold for the object <paramref name="init"/> makes.</param>
    /// <param name="init">Sets the properties of a new object; it is not called when the object exists.</param>
    /// <returns>The found or the new object; a new object is saved when the ObjectSpace commits (a seeder's ObjectSpace commits at its end).</returns>
    [UnsupportedOSPlatform("browser")]
    public static T FindOrCreate<T>(this ISpoObjectSpace space, Expression<Func<T, bool>> filter, Action<T> init) where T : SPOLiteObject
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(init);
        if (space.FindObject(filter) is { } found)
            return found;
        var created = space.CreateObject<T>();
        init(created);
        return created;
    }
}
