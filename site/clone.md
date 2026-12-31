# Clone an object

<!-- spo-feature: objectspace_clone -->
Available since `0.1.0-alpha.5`. Current pre-release: `0.1.0-alpha.10`.

**Experimental.** `Clone` and `CloneAsync` create a new tracked instance of the source's concrete class in the same ObjectSpace. The source must be tracked and live. The copy and its new owned objects are saved by the next commit.

```csharp
var copy = await space.CloneAsync(invoice, cancellationToken: cancellationToken);
copy.Number = nextDisplayNumber;
await space.CommitChangesAsync(cancellationToken);
```

- Ordinary readable values are copied. Byte arrays are copied to independent storage. A property marked `[SpoNotCloned]` keeps its new-object value.
- An owned reference or collection produces new copies of its objects. An ordinary reference keeps its target. A many-to-many association copies its links to the existing targets.
- With soft delete, what a collection hides is not copied: a soft-deleted owned child, and a many-to-many link to a soft-deleted target, which a later `Restore` does not add to the copy. An ordinary reference to a soft-deleted target is kept. An owned reference to a soft-deleted object refuses the call (`SPO1634`) and creates nothing (`SoftDeletedTargetTests`).
- The usual new-object key policy applies. The source's key, version, audit stamps, sequential numbers, and tenant or company values are excluded. Tenant and company rules apply when the new objects are saved.
- A `SpoFile` or `SpoImage` property gets its own file ID and an independent content copy. The next commit assigns that file to the clone.
- A protected value is copied only if `new SpoCloneOptions { IncludeProtected = true }` is passed and the caller can read the field. Erased values are excluded.
- New instances run `AfterConstruction` as they do with `CreateObject`. Deleting or discarding a new copy uses the same ObjectSpace operations as for any other new object.

### File and image properties

Clone reads and stages the content through the [files API](files.md). A protected file property requires `IncludeProtected = true` and read access. The clone's commit encrypts that content using the copy's owner and the applicable subject or privacy key. If a file cannot be read or staged, Clone discards the objects it created during the call.

A local ObjectSpace can copy a file whose content is staged or already stored. A middle-tier ObjectSpace reads stored content through the file route and uploads the copy for the next commit. Attachment collections require explicit file copies.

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

`CloneAsync` can load the source's owned and linked objects even when the data layer uses explicit loading. It also works with a middle-tier ObjectSpace. The middle tier uses its ordinary read, file and commit routes. A source containing an eligible unloaded delayed property requires the provider's delayed-load support.
