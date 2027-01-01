# Choosing a buffer

## No buffer first

The best buffer is no buffer. Before choosing one, check whether the source can be read directly, or whether values can be computed as they're consumed. That removes the allocation or the rental, the `try`/`finally` that guards it, and the bounds checks on the buffer.

- Roslyn can already have the data in the right form. `SourceText.ToString()` returns the existing string for a file of normal size, but creates a new one for a large file. `FindCandidates` in `SolutionQueries-UnresolvedUses.cs` therefore only rents a buffer for large files.
- When a query returns a limited number of results, let that limit decide the size of the buffer, not the number of matches. `SelectFirst` in `SolutionQueries-References.cs` does.

## Temporary buffers

When you do need a temporary buffer, use the first of these that fits:

1. **Synchronous, and usually small:** `RentedBuffer<T>`, which is on the stack up to a threshold, and rented above that.

   ```csharp
   using RentedBuffer<char> buffer = length <= MAX_STACKALLOC ? new(stackalloc char[length]) : new(length);
   ```

   The threshold is a constant of the type or the method. Allocate the exact length on the stack, not the threshold, and never allocate on the stack in a loop.
2. **Always large, needed as an array, or needed across an `await`:** `PooledBuffer<T>`, which always rents.

   ```csharp
   using PooledBuffer<char> buffer = new(text.Length);
   text.CopyTo(0, buffer.Array, 0, buffer.Length);
   ```

   A span can't cross an `await`, so get `Span` again after it, or pass `Memory`. Use `Array` only for an API that accepts nothing else, and tell it the `Length`, because the array can be longer.
3. **Kept after the method returns:** allocate an array of the exact length. Don't rent memory that becomes part of a result.

Both types are in `SymNet.Buffers`. Use them instead of `ArrayPool<T>`, so that no code can forget to return an array, to leave out its additional elements, or to clear references. The shared pool outlives every loaded solution, so an array that isn't cleared can keep the symbols and syntax trees of a discarded one in memory.

## Ownership

Owning a pooled buffer never allocates. `PooledBuffer<T>` and `RentedBuffer<T>` are structs by design, so don't turn them into classes, and don't add an ownership object or a reference count. What a class would guarantee is a convention instead:

- **One variable owns a buffer**, and is the only one that is disposed. Create the buffer in a `using` declaration, and give other code its `Span`, `Memory`, or `Array`.
- **Never copy the owner.** A copy doesn't find out when the array is returned. Disposing both returns it twice, and the pool can then lend the same array to two users at once. Disposing the same variable twice is safe.
- **Watch for hidden copies.** `Dispose` works on a copy when it is called on a `readonly` field, on an `in` parameter, or after a conversion to `IDisposable`.
- **If a method has to get the owner itself, pass it by `ref`.** A `using` variable can't be passed that way, so dispose that one in a `finally`.
- **Nothing uses the memory after the owner is disposed**, including spans and memories over it. The compiler only stops a span from leaving the method if the buffer can be on the stack, or if the `RentedBuffer<T>` variable is `scoped`.
- **The memory isn't empty at the start.** A rented array contains what its previous user left in it.

## Building strings

- Use an interpolated string or `string.Concat` for a few parts.
- Use `string.Create` when the final length is known and the content is computed.
- Use one `StringBuilder` when the number of parts isn't known in advance.
- Don't build a string only to compare, sort, or look something up by it. Use the values that it would be made of.
