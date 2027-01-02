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

Each asynchronous method that a call goes through allocates, even if it only forwards a result or translates an exception. One that completes synchronously allocates the task for its result, unless the runtime has a cached one. One that has to wait allocates an object that holds both the task and the method's state. Avoid methods that are only there to pass something on:

- Handle exceptions, and release what a call holds, in a method that awaits the operation anyway.
- Return the task of another method directly if nothing has to happen after it completes. Keep the method `async` if it can throw before that, because the caller would otherwise get the exception from the call instead of from the task.
- A lambda that captures variables allocates a closure and a delegate each time. When a shared method runs different operations, pass it the arguments separately for a static lambda. If that would add another layer, or the method needs to know more about the operation, use a struct that implements an interface, through a constrained type parameter.

`System.Threading.Lock` and the `lock` statement can't be held across an `await`. Use an `AsyncGate` where the protected code is asynchronous:

- Start the `try` block right after the wait, and leave the gate in its `finally` block. A caller whose wait was canceled never got in, so it must not leave. One that got in and doesn't leave keeps everyone else out.
- It lets one caller in at a time, in the order of arrival, with a wait that can be canceled. Where something needs more than that, such as several callers at once, a timeout, or a synchronous wait, use a `SemaphoreSlim` instead of extending it.
- Its source lists the rules that keep it correct. A change to it has to preserve them, and needs tests that fail without each part that prevents a race.

## Shared state

Before choosing between one `System.Threading.Lock` and a `System.Collections.Concurrent` collection, consider contention, how often the state is touched, and the cost of taking the lock. Finding one of them in the codebase doesn't make it the right choice for another case.

State that is derived from a loaded solution often needs neither. The solution never changes, so threads that compute the same value at once get equal results, and it doesn't matter whose is kept. Publish such a value with a single write of a complete, immutable object, so that no thread can see part of it.
