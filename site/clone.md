# Clone an object

<!-- spo-feature: objectspace_clone -->
Planned, not released yet

`Clone` and `CloneAsync` create a new tracked instance of the source's concrete class in the same ObjectSpace. The source must be tracked and live. The copy and its new owned objects are saved by the next commit.

```csharp
var copy = await space.CloneAsync(invoice, cancellationToken: cancellationToken);
copy.Number = nextDisplayNumber;
await space.CommitChangesAsync(cancellationToken);
```

- Ordinary readable values are copied. Byte arrays are copied to independent storage. A property marked `[SpoNotCloned]` keeps its new-object value.
- An owned reference or collection produces new copies of its objects. An ordinary reference keeps its target. A many-to-many association copies its links to the existing targets.
- The usual new-object key policy applies. The source's key, version, audit stamps, sequential numbers, and tenant or company values are excluded. Tenant and company rules apply when the new objects are saved.
- `SpoFile` and `SpoImage` properties are left empty because one property owns each file. A file can be copied explicitly through the [files API](files.md).
- A protected value is copied only if `new SpoCloneOptions { IncludeProtected = true }` is passed and the caller can read the field. Erased values are excluded.
- New instances run `AfterConstruction` as they do with `CreateObject`. Deleting or discarding a new copy uses the same ObjectSpace operations as for any other new object.

### Application-assigned keys

Set `SpoCloneOptions.KeyFactory` when the graph contains objects with application-assigned string or numeric keys. The callback receives the source object being copied and returns the new key in the exact CLR type used by that class. It runs once per application-assigned object, starting with the root. The remaining calls follow the graph's traversal order, so a child callback can use a key selected for its parent. Generated keys use the usual new-object policy.

```csharp
var copy = await space.CloneAsync(order, new SpoCloneOptions
{
    KeyFactory = source => source switch
    {
        ImportedOrder original => original.Id + "-copy",
        ImportedLine original => original.Id + "-copy",
        _ => throw new InvalidOperationException(),
    },
});
```

A missing callback, a null result, or a result of the wrong type produces `SPO1635` before Clone creates any copies. A duplicate key fails when you commit the copies.

`CloneAsync` can load the source's owned and linked objects even when the data layer uses explicit loading. It also works with a middle-tier ObjectSpace. A remote ObjectSpace uses the server's ordinary read and commit routes. A source containing an eligible unloaded delayed property requires the provider's delayed-load support.
