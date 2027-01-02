# JIT code generation

These rules describe how RyuJIT compiles span loops, calls with structs, static interface members, and throw helpers. They are one compiler's behavior, which changes between .NET releases, so confirm a claim with the disassembly of the method instead of reasoning it out. That includes whether a call is inlined, whether a bounds check is gone, and whether a change made any difference. The rules were measured on 2026-12-31 and 2027-01-01 with .NET 11.0.1 on Windows x64, both in isolated `FullOpts` code and in `Tier1` code with a profile. They hold in both unless they say otherwise. That profile came from small test loops in which rare paths were almost never or never taken, not from the server.

## Choose which code to look at

The JIT compiles the same method differently under different conditions, so decide first which code the question is about:

| | Isolated `FullOpts` | `Tier1` with dynamic PGO |
|---|---|---|
| What it is | One fully optimized compilation, without a profile | What a warmed-up server runs, optimized with a profile that the runtime collected while the code ran |
| Use it to | Compare two variants of a method, check whether a bounds check is gone, or find out why a call isn't inlined | Explain a benchmark result, or find out what a change does to the code that the server runs |
| What it can't show | Anything that depends on a profile, such as inlining by call frequency, guarded devirtualization, and the placement of rarely executed code | The code that a different workload would get |

Don't draw conclusions about the server from a configuration that it doesn't run in:

- A finding from `FullOpts` is about code without a profile. Confirm it in `Tier1` code from a representative workload before claiming that the server has the same problem or benefits from a fix.
- A profile describes the workload that it came from. One from the generated stress solution, or from a loop over a single converter, doesn't represent ordinary queries.
- Code that only runs a few times, such as when a solution is loaded, may never reach `Tier1`. Neither kind of listing describes it then.
- Fewer instructions or bytes don't prove that code is faster. Only a benchmark does.
- When reporting a listing, name its tier, whether it had a profile, the runtime version, and the architecture.

## Isolated code with JitLens

JitLens is the preferred tool for isolated `FullOpts` code. It is optional and not part of this repository. The `JITLENS_PATH` environment variable contains the path of its script. If it isn't set, use a benchmark run as described below.

```powershell
& $env:JITLENS_PATH SolutionQueries FindCandidates -Target SymNet/SymNet.csproj -Inlines -OutFile .temp/dumps/
```

- It builds the project in Release, and compiles the methods in a process of its own without running them.
- `-Inlines` also records each inlining decision, with the JIT's reason for every call that it didn't inline.
- `-OutFile` keeps the listings in a folder that Git ignores. Without it, they are saved outside this repository. Another run moves the previous version to a `prev` folder, for comparison.
- Code that uses static fields can contain initialization checks that a warmed-up server no longer has. `-InitStatics` shows it without them, but runs the static constructor of the type.
- A small method is usually inlined into its callers, and doesn't exist on its own in the server. Inspect a caller to see what it costs there.
- `Get-Help $env:JITLENS_PATH -Full` explains every parameter.

JitLens can't show `Tier1` code with a profile, because it never runs the method.

## Code from a benchmark run

The normal runtime can write the disassembly of a method to a file while a benchmark runs. This is the way to get `Tier1` code with a profile, and the alternative to JitLens for `FullOpts` code.

```powershell
dotnet build SymNet.Benchmarks -c Release
$env:DOTNET_JitDisasm = '*SolutionQueries:FindCandidates'
$env:DOTNET_JitStdOutFile = '<full path of the output file>'
& 'SymNet.Benchmarks/bin/Release/<target framework>/SymNet.Benchmarks.exe' stress --unresolved
```

- Run the built program directly. With `dotnet run`, the variables also apply to the SDK. Remove them afterwards.
- Start the pattern with `*`, because the name of a type includes its namespace. If nothing matches, there is no file.
- To get `Tier1` code for a representative workload, replace `stress` with the path of a real solution that the user has authorized. For a JSON converter, `serialization loop <strategy>` takes a few seconds.
- Read the last listing that says `Tier1`. The ones before it are from before the runtime optimized the method. If there is none, the method didn't run often enough.
- Check the header of that listing too. `optimized using ... PGO` means that it had a profile. `No PGO data` means that it didn't, and then it's no more representative than `FullOpts`.
- To get `FullOpts` code instead, also set `DOTNET_TieredCompilation` to `0`. For a construct that SymNet doesn't contain, use a throwaway project outside the repository that passes each method to `RuntimeHelpers.PrepareMethod`.

## Span loops

Start with an ordinary loop up to the length of the span that it indexes. The JIT removes the bounds check, and the index costs nothing extra. The rest of this section is for loops over several spans, or with an index that the JIT can't prove to be in range, and only when measurements show that the loop matters.

Three costs are easy to miss in such a loop:

1. The Windows x64 calling convention passes `Span<T>` and `ReadOnlySpan<T>` parameters by reference. A write in the loop could change them as far as the JIT knows, so deriving a reference from a parameter in the loop loads its pointer again every time.
2. An `int` index in `Unsafe.Add` costs a sign extension (`movsxd`) in each iteration.
3. Too many values that stay in use make the JIT keep some of them on the stack instead of in registers.

The fixes:

- Get each span's reference once, at the top of the method, and keep it in a `ref` local. Below that, pass helpers the reference and a length instead of the span.
- Use `nuint` for the loop variable and for an index into a lookup table.
- To move through rows or segments, advance an offset and form the reference where it is used. Don't advance the reference itself, so that it never points past the end of the buffer.

## Inlining

Leave small private helpers to the JIT. It inlines them and specializes them for constant arguments. `NoInlining` on a helper that runs in every iteration replaces that with a call each time, and the values of the loop have to survive each call. The method gets smaller, but that doesn't mean that less code runs.

Consider moving a rarely executed branch into a `NoInlining` helper when measurements show that this improves the code of the common path. Don't keep such a restriction only because it helped on an earlier runtime version.

## Structs passed by reference

Don't pass a struct or another local that a loop uses by `ref`, `in`, or `out` to a callee that isn't inlined. Taking its address makes the JIT keep it on the stack in the whole method, so every use loads or stores it, even on paths that never make the call. Give a rarely called helper the separate values instead, and use what it returns. A callee that is inlined is exempt, because no call needs the address then.

## Static interface members

Declare a `static abstract` or `static virtual` member in an interface without type parameters if generic code uses it in every call. An interface with type parameters can derive from that one and add the members that need them.

All reference types share one compilation of a generic method. If `TQuery` is constrained to `IQuery<TResult>` and `TResult` is a reference type, the JIT doesn't resolve a static member such as `TQuery.IsSlow`, even though `TQuery` is a struct. Every call looks the member up and calls it through a pointer, and the branches that depend on it stay. It makes no difference whether the struct implements the member itself or the interface does. If the member comes from an interface without type parameters, the JIT treats a constant one as a constant and removes the branches.

Instance members don't have this problem. A call through a type parameter that is constrained to structs is direct, can be inlined, and doesn't box the struct.

## Throw helpers

Don't mark a helper that only throws as `NoInlining`. The JIT finds out that a call never returns by reading the helper's IL when it considers inlining it, and `NoInlining` stops it from doing that. It ignores `[DoesNotReturn]`, which is for the C# compiler.

Without `NoInlining`, the helper still isn't inlined, but its call moves behind the method's `ret`, and the JIT knows that the check holds after it. With `NoInlining`, the JIT expects the call to return. Values that are used later have to survive it, which costs every call of the method, and a bounds check that the helper's condition makes unnecessary comes back. Without a profile, the call also stays on the common path. A profile moves it away, but the other costs remain.

- **The size of the helper rarely matters.** The JIT doesn't read the IL of a helper above a size limit, which has the same effect as `NoInlining`. With a profile, the limit is roughly 1,000 bytes of IL, so even a long interpolated message fits. Don't restructure a helper for the server because of it. Without a profile, the limit is roughly 130 bytes, which an interpolated message with about six values exceeds. Only for code that never gets a profile, such as a method with `AggressiveOptimization`, build such a message in a method of its own that returns it.
- **Exception: a guard method that returns nothing and runs as a call of its own.** `NoInlining` on its throw helper makes it smaller, because the guard can jump to the helper and doesn't need a stack frame. That has no effect if the guard itself is marked `NoInlining`, and a guard that returns a value gets larger instead. If the guard is inlined, look at its caller to decide.
- **In generic code, keep the type parameter out of the throw path.** All reference types share one compilation. A generic helper or a `typeof(T)` makes it store the generic context on the stack in every call, including those that don't throw. Call a helper that isn't generic.
