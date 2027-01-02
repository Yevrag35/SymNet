---
name: symnet-performance
description: Performance-first, allocation-aware engineering for SymNet. Use when designing, implementing, reviewing, optimizing, or benchmarking C# code.
---

# Performance-first design in SymNet

SymNet is built **performance-first and allocation-aware**. Understand the purpose and performance characteristics of an implementation before replacing it with an allocating or higher-level equivalent.

## Performance by Design

Performance considerations are part of initial implementation design. Evaluate them before selecting data structures, algorithms, APIs, ownership models and intermediate representations.

- Consider expected cardinality, access patterns, allocation behavior, data lifetime, computational complexity and worst-case growth.
- Determine when data actually needs to be materialized. Avoid creating intermediate representations that subsequent operations may discard.
- Evaluate existing repository utilities before implementing equivalent functionality through general-purpose alternatives.
- Prefer the more efficient implementation when correctness, maintainability and complexity are comparable.
- Evaluate performance decisions within the scope of the operation being implemented. The relative cost of unrelated operations does not justify avoidable inefficiencies.
- An existing implementation receives no preferential treatment simply because it was implemented first.

Benchmarking validates design decisions and resolves uncertain trade-offs. It is not a prerequisite for avoiding known unnecessary work, allocations or inferior algorithmic complexity.

Do not require an individually measurable end-to-end improvement to justify an otherwise sound performance-conscious implementation.
Account for the cumulative cost of repeated design decisions.

These principles apply during initial implementation, code review, refactoring and performance investigations.

## Implementation Transparency

Prefer implementations whose execution characteristics can be reasoned about directly from the surrounding code and established repository contracts.

- Retain control over iteration, comparison, allocation, data movement and ownership where practical.
- Evaluate what an abstraction conceals, including implicit conversions, overload resolution, interface dispatch, boxing, enumeration, temporary storage and repeated lookups.
- Do not assume that a concise expression, framework method or familiar API has a correspondingly simple implementation.
- Identify invariant work and move it outside repeated execution where its lifetime and ownership permit.
- Prefer direct implementations and established repository utilities when general-purpose alternatives introduce unnecessary behavior or obscure execution characteristics.
- Consult framework source or generated machine code when the underlying behavior is unclear and materially affects an implementation decision.

An equally readable and maintainable implementation that demonstrably performs less work does not require a measurable benchmark improvement to justify its selection.

## Performance considerations

Distinguish loading a solution, the first query that needs something, and the queries after it. Determine the significance of an operation from its execution frequency, workload, allocation pressure, and measured or reasonably established cost.

Measure Roslyn's share of an operation separately from SymNet's own. A different Roslyn call, or fewer of them, changes the first. Most of the techniques in the references below only change the second.

Choose allocation and execution strategies appropriate to the operation. Prefer spans, stack allocation, and pooled buffers where their characteristics benefit the workload, rather than treating their use as an objective in itself.

Prefer source generation to runtime reflection where practical.

Preserve intentional optimizations unless their underlying assumptions are no longer valid, an alternative provides equivalent or better execution characteristics, or their maintenance cost outweighs their benefit. Never compromise correctness for performance.

## References

Read the references relevant to the work being performed, regardless of whether the affected code is a hot path.

- `references/buffers.md`: whether a buffer is needed, stack allocation, pooling, and building strings.
- `references/unchecked-access.md`: access to the storage of collections, boxing of struct collections, unchecked access, and removing bounds checks.
- `references/unsafe-code.md`: memory-safety contracts, unsafe contexts, generated code, and access to private members.
- `references/codegen.md`: disassembly of a method, span loops, inlining, structs passed by reference, static interface members, and throw helpers.
- `references/threading.md`: parallel work in a query, the cost of asynchronous code, synchronization, and shared state.
- `references/caching.md`: where cached information belongs, its lifetime, and when to add it.

## Measuring

- `SymNet.Benchmarks` measures reference searches, questions about documentation, checks for changed files, reloads, the path of a call to its query, and conversion to JSON. Run it in Release, without arguments to see what it offers.
- Compare the same workload before and after a change, each in a process of its own. Look at time, allocations, and the memory that stays in use separately.
- Measure asynchronous code separately for calls that complete synchronously and for calls that wait, and check that they really do. Pass what the server passes, such as a token that can be canceled, because libraries often have a cheaper path without it.
- What a parallel query allocates differs from call to call. To find out what a small part of it costs, alternate between calls with and without that part, and compare the medians.
- A benchmark keeps the exact operations that it measures, even where other code would use something simpler.
- Load a solution from outside this repository only if the user authorized that solution.

## Recording measurements

- Report measurement findings to the user. Propose a documentation change only when a finding establishes, changes, or invalidates a broadly applicable guidance principle.
- Obtain approval before adding measurement-derived guidance. Include the relevant runtime version and date when the guidance depends on them.
