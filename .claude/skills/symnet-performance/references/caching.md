# Caching

Cache deliberately. A loaded solution already takes a lot of memory, and everything that is cached adds to it for as long as the server runs.

## Before adding a cache

- Check whether Roslyn already keeps the value. Asking for it again can be cheap.
- Compare the time that it saves in later queries with the memory that it keeps. The benchmarks report both.
- Prefer information that doesn't depend on the question, such as facts about a document or a project. Later queries can use it whatever they ask for. Results for one symbol are rarely needed twice.

## Ownership and lifetime

Keep what is derived from a solution in `LoadedSolution`, or in an object that it owns. Its snapshot never changes, so nothing has to be invalidated, and a reload discards everything together.

Never keep symbols, syntax trees, compilations, or anything else from Roslyn in a static field or in an object that outlives the solution. A single reference can keep a whole discarded solution in memory. The result of a query must not refer to them either.

Static fields are for data that is the same for every solution, such as a set of characters to search for.

## Invalidation

A cache that belongs to a loaded solution needs no eviction and no expiry, so don't add a framework cache for it. Files that change on disk don't invalidate it either. Answers describe the snapshot, and only a reload replaces that.

Caches on disk and persistent indexes are out of scope without the user's approval.
