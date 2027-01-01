# Threading

## Where concurrency belongs

`SolutionHost` runs queries, checks for changed files, and reloads one at a time, so nothing disposes or replaces a solution while a query uses it. Parallel work belongs inside a query, and has to finish before the query returns. A task that outlives its query can use a solution that was already disposed.

## Parallel work

- Use `Parallel.For` for synchronous work and `Parallel.ForEachAsync` for asynchronous work. Pass the query's cancellation token to both.
- Work that waits for the file system needs a limit of its own, based on measurements. More threads gain little there, and take processor time from a build that runs at the same time.
- Parallel work finishes in no particular order. Sort what it found before returning it, and before applying a limit, so that the same question always gets the same answer.
- Compare it with the sequential version on a small solution as well as a large one. Starting parallel work has a cost of its own.

## Asynchronous code

Use `ConfigureAwait(false)` on every await in `SymNet.Analysis` and `SymNet.Mcp`. That code can't know whether its host has a synchronization context.

`System.Threading.Lock` and the `lock` statement can't be held across an `await`. Use a `SemaphoreSlim` where the protected code is asynchronous.

## Shared state

Before choosing between one `System.Threading.Lock` and a `System.Collections.Concurrent` collection, consider contention, how often the state is touched, and the cost of taking the lock. Finding one of them in the codebase doesn't make it the right choice for another case.

State that is derived from a loaded solution often needs neither. The solution never changes, so threads that compute the same value at once get equal results, and it doesn't matter whose is kept. Publish such a value with a single write of a complete, immutable object, so that no thread can see part of it.
