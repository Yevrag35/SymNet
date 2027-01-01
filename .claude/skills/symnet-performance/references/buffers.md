# Choosing a buffer

## No buffer first

The best buffer is no buffer. Before choosing one, check whether the source can be read directly, or whether values can be computed as they're consumed. That removes the allocation or the rental, the `try`/`finally` that guards it, and the bounds checks on the buffer.

- Roslyn can already have the data in the right form. `SourceText.ToString()` returns the existing string for a file of normal size, but creates a new one for a large file. `FindCandidates` in `SolutionQueries-UnresolvedUses.cs` therefore only rents a buffer for large files.
- When a query returns a limited number of results, let that limit decide the size of the buffer, not the number of matches. `SelectFirst` in `SolutionQueries-References.cs` does.

## Temporary buffers

When you do need a temporary buffer, use the first of these that fits:

1. **Synchronous, and usually small:** allocate it on the stack up to a threshold, and rent it above that.

   ```csharp
   char[]? rented = null;
   Span<char> buffer = length <= MAX_STACKALLOC
       ? stackalloc char[length]
       : rented = ArrayPool<char>.Shared.Rent(length);
   try
   {
       // A rented array can be longer than requested.
       buffer = buffer[..length];
       // ...
   }
   finally
   {
       if (rented is not null)
       {
           ArrayPool<char>.Shared.Return(rented);
       }
   }
   ```

   The threshold is a constant of the type or the method. Allocate the exact length on the stack, not the threshold, and never allocate on the stack in a loop.
2. **Always large, or needed across an `await`:** rent an array with `ArrayPool<T>.Shared` and return it in a `finally`. A span can't cross an `await`, so keep the array and create the span again after it, or pass a `Memory<T>`.
3. **Kept after the method returns:** allocate an array of the exact length. Don't rent memory that becomes part of a result.

## Rented arrays

- A rented array has one owner, which returns it exactly once. Nothing may use the array, or a span or `Memory<T>` over it, after that.
- If the elements are or contain references, return the array with `clearArray: true`. The shared pool outlives every loaded solution, so an array that isn't cleared can keep the symbols and syntax trees of a discarded one in memory.

## Building strings

- Use an interpolated string or `string.Concat` for a few parts.
- Use `string.Create` when the final length is known and the content is computed.
- Use one `StringBuilder` when the number of parts isn't known in advance.
- Don't build a string only to compare, sort, or look something up by it. Use the values that it would be made of.
