# Unsafe code

Unsafe code is allowed and used deliberately. `Directory.Build.props` enables `AllowUnsafeBlocks` and the `updated-memory-safety-rules` compiler feature for every project.

## Which rules apply

Under the updated rules, `unsafe` on a member requires an unsafe context at its call sites, but doesn't establish one in its body. Use an `unsafe { }` block or `unsafe(expression)` for operations that need one:

- pointer dereferences and function pointer calls
- calls to members marked `unsafe`, which include most of `Unsafe` and `MemoryMarshal`, and `GC.AllocateUninitializedArray`
- a `stackalloc` without an initializer in a member with `[SkipLocalsInit]`

Neither syntax costs anything at run time. Pointer types in signatures and taking the address of a method don't need an unsafe context.

## Which members to mark

A safe member establishes that its operations access valid memory and never read uninitialized memory. A broken logical invariant alone doesn't justify `unsafe`. It becomes a safety concern when an unchecked operation depends on it.

- **Check at the boundary.** Establish preconditions in a safe entry point, and mark the helpers that rely on them instead of repeating the checks. A precondition has to hold for every access that it protects.
- **Mark members that depend on unchecked preconditions.** If a member can't establish that an access is valid, its caller has to.
- **Keep marked members private.** Prefer private members and local functions. Use an internal one only when callers in other types establish the preconditions.
- **Keep a safe signature where possible.** If a member already has a valid result for an input that the unchecked operation can't handle, such as an empty span, handle that input instead of giving the caller an obligation.

A precondition has to remain valid until the unchecked operation finishes. Account for mutable state, other threads, and the lifetime of the storage. Repeating a check isn't enough if the state can still change between the check and the use.

Document what the caller has to guarantee in a `/// <safety>` section, after `<remarks>` and before `<typeparam>`. A marked local function uses a `// Safety contract:` comment instead.

## Unsafe expressions and blocks

Keep an unsafe context as narrow as it can be without obscuring the code. Prefer `unsafe(expression)` for a single operation. Use an `unsafe { }` block when several related operations share a justification, or when separate expressions would obscure the code.

```csharp
// SAFETY: 0 <= index < text.Length, because of the loop's condition, and start refers to the first character of text.
if (unsafe(Unsafe.Add(ref start, index)) == '[')
```

An unsafe expression also works where a block can't, such as in a constructor initializer or an exception filter. Its context ends at the closing parenthesis, so operations and conversions around it aren't part of it.

When assigning a `stackalloc` span from inside a block to a local outside it, declare the local `scoped`. An unsafe context turns some ref-safety errors into warnings, so resolve those warnings as if they were errors.

## `// SAFETY:` comments

Start every unsafe block with a `// SAFETY:` comment, and put one immediately before each statement that contains an unsafe expression.

Explain why the operation is valid. Name the check, the invariant, or the caller's contract that makes it so, instead of describing the operation. Revisit the comment when the code that it relies on changes. Keep an intentional unchecked operation if its safety requirements are established. If a guarantee isn't sufficient, fix it instead of documenting it as sufficient.

Express ranges in plain English or as C# comparisons, such as "from `start` up to, but not including, `end`" or `0 <= index < span.Length`. Don't use mathematical interval notation, or the terms "half-open interval" and "half-open range".

## Extern members

Every `extern` member has to be marked `safe` or `unsafe`, including those with `[UnsafeAccessor]` or `[LibraryImport]`. Mark one `safe` only if its declaration matches the real member and no caller can make it access invalid memory. Otherwise, mark it `unsafe` and document what its caller has to guarantee.

For private members of other libraries, prefer `[UnsafeAccessor]` to reflection. The runtime checks the signature when it binds an accessor, and throws an exception if nothing matches. For Roslyn, every accessor belongs in `RoslynInternals`, with a compatibility test and a documented result for when the member is gone.

## Native code and borrowed memory

Respect the documented input contracts of native APIs, even when their managed declarations say nothing about memory safety. When the behavior outside a documented range is unspecified, the caller needs a safety contract unless safety can be established in another way.

Borrowed memory is only valid for as long as the API that lends it says. Keep references and spans within that lifetime, and establish their bounds before accessing them.

## Generated code

A source generator writes code into projects that can have other settings than this repository. Generate code that doesn't need an unsafe context, or generate a checked alternative for projects that don't allow unsafe code. Where generated code does need an unsafe context, it has to include one that satisfies the rules of the project that it's added to.
