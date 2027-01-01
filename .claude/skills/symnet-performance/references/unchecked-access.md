# Unchecked access

Some .NET members expose the storage of a collection, and some skip the checks that normally protect it. Both avoid copies and repeated lookups, and both leave something for the caller to guarantee.

## Choosing a member

Use the first of these that meets the need:

1. **Checked access by reference**, such as `ImmutableArray<T>.ItemRef` or the indexer of a span. It avoids copying a large struct and still checks the index.
2. **A class that exposes the storage of a specific collection**, such as `CollectionsMarshal` or `ImmutableCollectionsMarshal`. It communicates intent, and the spans and arrays that it returns check their own bounds.
3. **`Unsafe` and `MemoryMarshal`**, when measurements show that the first two aren't enough. Most of these members need an unsafe context.

The compiler doesn't require an unsafe context for everything that has a contract. `CollectionsMarshal` and `ImmutableCollectionsMarshal` can be called from safe code, but misusing them still gives wrong results.

## Contracts of exposed storage

Exposing storage isn't interchangeable with copying it. Respect aliasing, lifetime, and invalidation:

- Don't add or remove items while a span over a `List<T>`, or a reference into a `Dictionary<TKey, TValue>`, is in use. A change can move the items to new storage, and writes to the old one are lost. Finish with a reference from `GetValueRefOrAddDefault` before calling anything that can change the same dictionary.
- Never write to the array behind an `ImmutableArray<T>` that came from Roslyn or that other code can see. Everything that holds the immutable array shares it.
- When changing the size of a collection directly, as with `CollectionsMarshal.SetCount`, assign every new element before anything reads it.

## Keep what the type guarantees

- `MemoryMarshal.GetReference` returns a writable reference even for a `ReadOnlySpan<T>`. Store it in a `ref readonly` local. Where a writable reference is necessary, make the conversion explicit with `Unsafe.AsRef` and justify it.
- `Span<T>.CopyTo` handles overlapping ranges, and keeps the garbage collector informed about copied references. Don't replace it with a raw byte copy unless the replacement is shown to preserve both.
- When replacing a checked operation, preserve the width of the index, the generic constraints, and whether the reference is writable.

## Dropping a bounds check

Removing a bounds check removes a validation. It isn't another spelling of the same operation.

- Look at the disassembly first. The JIT already removes many checks, such as the one in a loop up to the length of the span that it indexes.
- Evaluate each access independently. Bypassing a check elsewhere in a method doesn't justify removing another one.
- Establish the precondition through control flow before the access, not through a comment. An empty span has no first element, so handle it before reading through its reference. Taking the reference without reading it is valid.
