# Unchecked access

Some .NET members expose the storage of a collection, and some skip the checks that normally protect it. Both avoid copies and repeated lookups, and both leave something for the caller to guarantee.

## Choosing a member

Use the first of these that meets the need:

1. **Checked access by reference**, such as `ImmutableArray<T>.ItemRef` or the indexer of a span. It avoids copying a large struct and still checks the index.
2. **A class that exposes the storage of a specific collection**, such as `CollectionsMarshal` or `ImmutableCollectionsMarshal`. It communicates intent, and the spans and arrays that it returns check their own bounds.
3. **`SpanMarshal` in `SymNet.Buffers`**, when measurements show that the first two aren't enough. `Ref` and `UnsafeSlice` skip the check, but keep a read-only span read-only, and Debug builds assert their preconditions.
4. **`Unsafe` and `MemoryMarshal`**, for what `SpanMarshal` doesn't cover, such as a loop that advances from one reference. Most of these members need an unsafe context, and a Debug build doesn't assert their preconditions.

The compiler doesn't require an unsafe context for everything that has a contract. `CollectionsMarshal` and `ImmutableCollectionsMarshal` can be called from safe code, but misusing them still gives wrong results.

## Contracts of exposed storage

Exposing storage isn't interchangeable with copying it. Respect aliasing, lifetime, and invalidation:

- Don't add or remove items while a span over a `List<T>`, or a reference into a `Dictionary<TKey, TValue>`, is in use. A change can move the items to new storage, and writes to the old one are lost. Finish with a reference from `GetValueRefOrAddDefault` before calling anything that can change the same dictionary.
- Never write to the array behind an `ImmutableArray<T>` that came from Roslyn or that other code can see. Everything that holds the immutable array shares it.
- When changing the size of a collection directly, as with `CollectionsMarshal.SetCount`, assign every new element before anything reads it.

## Struct collections and interfaces

A collection that is a struct, such as `ImmutableArray<T>`, is boxed whenever it is converted to an interface. That allocates 24 bytes each time, and the call doesn't always show it:

- A parameter such as `IEnumerable<T>` boxes the array, and so does every LINQ method that `ImmutableArrayExtensions` has no overload for.
- `ImmutableArray<T>.Contains(item, comparer)` boxes it inside .NET, to call an extension method for `IImmutableList<T>`. `array.IndexOf(item, comparer)` is that extension method. `Contains(item)`, without a comparer, doesn't box (.NET 11.0.1, 2027-01-01).

Search the span instead. `array.AsSpan().Contains(item, comparer)` finds the same items without an allocation, and treats a `default` array as an empty one.

Confirm it in the real caller, not in a small test. If the JIT inlines the call, it can put the box on the stack, so a test can report no allocations for code that allocates in the server.

Avoiding the box doesn't make a repeated search cheap. To look for many items in the same collection, put it in a set once.

## Keep what the type guarantees

- `MemoryMarshal.GetReference` returns a writable reference even for a `ReadOnlySpan<T>`. `SpanMarshal.Ref` returns a read-only one, so writing through it doesn't compile.
- `Unsafe.Add` doesn't accept a read-only reference. Where a loop has to advance from one, convert it once with `Unsafe.AsRef`, where the loop gets the reference, and say in the `// SAFETY:` comment that nothing writes through it:

  ```csharp
  // SAFETY: The check above returned for an empty text, so it has a first character. Nothing writes through start.
  ref char start = ref unsafe(Unsafe.AsRef(in text.Ref()));
  ```

- A span from `MemoryMarshal.CreateSpan` or `CreateReadOnlySpan` can outlive the stack memory that it refers to, without an error or a warning. `UnsafeSlice` keeps the lifetime of the original span. Call it in an `unsafe(expression)`, because the compiler only warns about a span that lives too long in an `unsafe { }` block.
- `Span<T>.CopyTo` handles overlapping ranges, and keeps the garbage collector informed about copied references. Don't replace it with a raw byte copy unless the replacement is shown to preserve both.
- When replacing a checked operation, preserve the width of the index, the generic constraints, and whether the reference is writable.

## Dropping a bounds check

Removing a bounds check removes a validation. It isn't another spelling of the same operation.

- Look at the disassembly first. The JIT already removes many checks, such as the one in a loop up to the length of the span that it indexes.
- Evaluate each access independently. Bypassing a check elsewhere in a method doesn't justify removing another one.
- Establish the precondition through control flow before the access, not through a comment. An assertion doesn't establish it either, because a Release build doesn't have it. Its purpose is to make a test fail, so test the limits of the precondition.
- An empty span has no first element, so handle it before calling `SpanMarshal.Ref`. Only `MemoryMarshal.GetReference` is valid for an empty span, as long as nothing reads through the reference.
