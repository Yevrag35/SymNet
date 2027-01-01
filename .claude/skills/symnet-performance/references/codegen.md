# JIT code generation

These rules describe how RyuJIT compiles span loops, calls with structs, and throw helpers. They are one compiler's behavior, which changes between .NET releases, so confirm a claim with the disassembly of the method instead of reasoning it out. That includes whether a call is inlined, whether a bounds check is gone, and whether a change made any difference. Unless a rule says otherwise, it was measured on 2026-12-31 with .NET 11.0.1 on Windows x64.

## Look at the code

The normal runtime can write the disassembly of a method to a file:

```powershell
dotnet build SymNet.Benchmarks -c Release
$env:DOTNET_JitDisasm = '*SolutionQueries:FindCandidates'
$env:DOTNET_JitStdOutFile = '<full path of the output file>'
& 'SymNet.Benchmarks/bin/Release/<target framework>/SymNet.Benchmarks.exe' stress --unresolved
```

- Run the built program directly. With `dotnet run`, the variables also apply to the SDK. Remove them afterwards.
- Start the pattern with `*`, because the name of a type includes its namespace. If nothing matches, there is no file.
- Read the last listing that says `Tier1`. The ones before it are from before the runtime optimized the method. If there is none, the method didn't run often enough.
- For a JSON converter, `serialization loop <strategy>` runs one for long enough, and takes a few seconds.
- `DOTNET_TieredCompilation=0` gives a single `FullOpts` listing. That is useful for comparing two variants in a throwaway project outside the repository, but it has no profile data, so the server runs different code.

## Span loops

Start with an ordinary loop up to the length of the span that it indexes. The JIT removes the bounds check, and the index costs nothing extra. The rest of this section is for loops over several spans, or with an index that the JIT can't prove to be in range, and only when measurements show that the loop matters.

Three costs are easy to miss in such a loop:

1. The Windows x64 calling convention passes `Span<T>` and `ReadOnlySpan<T>` parameters by reference. A write in the loop could change them as far as the JIT knows, so deriving a reference from a parameter in the loop loads its pointer again every time.
2. An `int` index in `Unsafe.Add` costs a sign extension (`movsxd`) in each iteration.
3. Too many values that stay in use make the JIT keep some of them on the stack instead of in registers. (Measured in July 2026 on .NET 10.)

The fixes:

- Get each span's reference once, at the top of the method, and keep it in a `ref` local. Below that, pass helpers the reference and a length instead of the span.
- Use `nuint` for the loop variable and for an index into a lookup table.
- To move through rows or segments, advance an offset and form the reference where it is used. Don't advance the reference itself, so that it never points past the end of the buffer.

## Inlining

Leave small private helpers to the JIT. It inlines them and specializes them for constant arguments. `NoInlining` on a helper that runs in every iteration replaces that with a call each time, and doesn't relieve the registers of the loop. Fewer values in use do. A smaller total size doesn't mean that the code that usually runs is smaller. (Measured 2026-07-09 on .NET 10.)

Consider moving a rarely executed branch into a `NoInlining` helper when measurements show that this improves the code of the common path. Don't keep such a restriction only because it helped on an earlier runtime version.

## Structs passed by reference

Don't pass a struct or another local that a loop uses by `ref`, `in`, or `out` to a callee that isn't inlined. Taking its address makes the JIT keep it on the stack in the whole method, so every use loads or stores it, even on paths that never make the call. Give a rarely called helper the separate values instead, and use what it returns. A callee that is inlined is exempt, because no call needs the address then.

## Throw helpers

Don't mark a helper that only throws as `NoInlining`. The JIT finds out that a call never returns by reading the helper's IL when it considers inlining it, and `NoInlining` stops it from doing that. It ignores `[DoesNotReturn]`, which is for the C# compiler.

Without `NoInlining`, the helper still isn't inlined, but its call moves behind the method's `ret`, and the JIT knows that the check holds after it. With `NoInlining`, the JIT expects the call to return. The call stays on the common path, values have to survive it, and a bounds check that the helper's condition makes unnecessary comes back.

- **Keep the helper small.** The JIT doesn't read the IL of a helper that is too large to inline, which has the same effect as `NoInlining`. An interpolated message with three values still fits, but one with nine doesn't. Build a long message in a method of its own that returns it.
- **Exception: a guard method that returns nothing and runs as a call of its own.** `NoInlining` on its throw helper makes it smaller, because the guard can jump to the helper and doesn't need a stack frame. A guard that returns a value gets larger instead. If the guard is inlined, look at its caller to decide.
- **In generic code, keep the type parameter out of the throw path.** All reference types share one compilation. A generic helper or a `typeof(T)` makes it store the generic context on the stack in every call, including those that don't throw. Call a helper that isn't generic.
