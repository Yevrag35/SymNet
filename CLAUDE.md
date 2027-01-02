# SymNet

SymNet (Symbol Network) is a local MCP server that gives LLM agents compiler-derived information about .NET solutions. It gets that information from Roslyn, so an agent doesn't have to rebuild code relationships from raw source text. It must not depend on any particular solution that it analyzes.

## Documentation architecture

Documentation in this repository is a hub with spokes.

- `CLAUDE.md` is the hub. It holds repository-wide rules, common commands, and pointers to the files that own each subject.
- Every other document or instruction is a spoke: READMEs, rules, skills, plans, scripts, and code comments.
- The hub points to a spoke instead of repeating the spoke's details.
- A spoke is self-contained. It states what its reader needs without sending them to `CLAUDE.md`, a README, a skill, or an unrelated document. Where that means repeating something, repeat it.
- A spoke may reference the source, scripts, and configuration it describes. A skill may also reference its own supporting files.
- Add a spoke only when a subject has enough substance to need one. Until then, a repository-wide convention belongs here.
- Record durable guidance and design decisions. Leave out inventories of existing code, descriptions of current repository state, and anything that a project file, a configuration file, or Git history already states.
- Never write an absolute filesystem path or the current Git branch into documentation, agent instructions, or memories. Use repository-relative paths, and get the rest at the time you need it.

Spokes:

- `README.md`: publishing SymNet, configuring Claude Code to use it, and what its users should expect.
- `SymNet.Generators/README.md`: generating JSON converters for enums, what they can't do, and what limits the generator's Roslyn version.
- `.claude/rules/guidance-docs.md`: what belongs in `CLAUDE.md`, rules, and skills, and when to change them.
- `.claude/skills/symnet-performance/SKILL.md`: measuring performance, and choosing buffers, unchecked access, unsafe code, threading, and caches. It has a reference for each, and one for JIT code generation.

## Commands

- Build: `dotnet build`
- Run all tests: `dotnet test`
- Run one test class: `dotnet test --filter-class SymNet.Tests.<class name>`
- Measure reference searches: `dotnet run --project SymNet.Benchmarks -c Release -- stress`. The generated solution is a worst case. For a representative workload, replace `stress` with the path of a real solution that the user has authorized.
- Measure questions about documentation: `dotnet run --project SymNet.Benchmarks -c Release -- documentation stress`, or with the path of a solution that the user has authorized in place of `stress`.
- Measure checks for changed files: `dotnet run --project SymNet.Benchmarks -c Release -- freshness stress`, or with the path of a solution that the user has authorized in place of `stress`.
- Measure loading a solution again: `dotnet run --project SymNet.Benchmarks -c Release -- reload stress`, or with the path of a solution that the user has authorized in place of `stress`. It also shows what stays in memory from one load to the next.
- Measure what a tool call costs apart from its query: `dotnet run --project SymNet.Benchmarks -c Release -- orchestration`. Add `synchronous`, `suspended`, or `contended` to run only that scenario, in a process of its own. It doesn't need another solution.
- Measure how enums are converted to JSON: `dotnet run --project SymNet.Benchmarks -c Release -- serialization --filter "*"`. It doesn't load a solution.

## Build configuration

The MSBuild files are the authoritative source for build settings and dependency versions.

- `Directory.Build.props` holds the properties that projects share. Don't repeat them in a `.csproj`.
- `Directory.Packages.props` holds every NuGet version, through Central Package Management. A `PackageReference` never has a version. To add or upgrade a package, change its version there.
- A `.csproj` holds only what is specific to that project.
- Add a `Directory.Build.targets` only when something has to be evaluated after the project body.
- Prefer current, stable package versions.

`.editorconfig` is the authority on code style, and the build enforces the severities that it sets.

## Design rules

- Keep analysis independent of MCP. Code in `SymNet.Analysis` never references an MCP type. Code in `SymNet.Mcp` translates between the protocol and `SymNet.Analysis`, and contains no analysis of its own.
- Answer questions from compiler symbols, not from text matching.
- Identify a symbol by its project file, its target framework, and its documentation ID together. A documentation ID says nothing about which compilation it came from: two projects can declare the same type name, and a multi-targeted project compiles the same type once per framework. A `file`-scoped type also needs its source file, because two of them can share an ID within one compilation. Identify a project by its path, because project names can repeat too.
- Don't merge results from different target frameworks. Conditional compilation can give each one different types, members, and implementations.
- Report problems that Roslyn found while loading a solution. An incomplete load must never look like a complete one. Zero load problems means that none were detected, so never present it as proof that the solution compiles.
- All dependencies on non-public Roslyn APIs must remain isolated within `RoslynInternals`. Each dependency must have compatibility tests, documented failure behavior, and a public fallback where semantic equivalence can be established.
- Standard output carries only MCP protocol messages. Logs and everything else go to standard error.
- Tools never change the source of the solution they analyze.
- Prefer a direct implementation to a new abstraction or project.
- Treat SymNet.Analysis as host-independent library code. Use ConfigureAwait(false) on awaitable operations throughout the analysis layer unless continuation on a captured context is explicitly required. Analysis must not assume the presence or absence of a SynchronizationContext.

Databases, persistent indexes, file watchers, web interfaces, plugin systems, LLM integrations, and generated wikis are out of scope for now. Don't add them, or infrastructure that anticipates them, without the user's approval.

## Memory safety

Every project allows unsafe code and builds under C#'s updated memory-safety rules, where `unsafe` on a member obliges its callers to use an unsafe context but doesn't create one in the member's own body. Read `.claude/skills/symnet-performance/references/unsafe-code.md` before you write or change unsafe code or an `extern` member. The compiler doesn't check these conventions:

- Put `unsafe` on a member when its caller has to guarantee something that an unchecked operation relies on. A member that establishes that itself keeps a safe signature.
- Mark an `extern` member `safe` only if its declaration matches the real member and no caller can make it access invalid memory.
- Justify each unchecked operation in a `// SAFETY:` comment, and state what the caller of an `unsafe` member has to guarantee in a `<safety>` section.
- Never read uninitialized memory.
- Keep an intentional unchecked operation if its safety requirements are established. If they aren't, fix that.

## Performance philosophy

SymNet is built **performance-first and allocation-aware**.

- Consider execution time, memory consumption, and allocation behavior independently.
- Avoid unnecessary intermediate collections, repeated enumeration, redundant transformations, and premature materialization.
- Be aware that accessing Roslyn properties and enumerating its collections can trigger expensive computation or lazy allocation.
- Prefer reusing compiler-derived information over independently reconstructing it.
- Favor optimizations that improve both correctness and performance.
- Evaluate significant optimizations against representative workloads as well as synthetic stress tests.
- Preserve semantic correctness when optimizing. Verify equivalence through automated tests where applicable.
- Distinguish initialization costs from recurring query costs.
- Consider serialized response size and token consumption when designing MCP results.

## LINQ

- Prefer explicit iteration over LINQ.
- LINQ must provide a meaningful readability benefit without
  introducing unnecessary allocations or computational overhead.
- Do not use LINQ to disguise redundant enumeration, intermediate
  materialization, or expensive transformations.
- Avoid LINQ in performance-sensitive paths unless measurements
  justify its use.
- Consider the cost of operations performed inside selectors and
  predicates, including allocations within third-party libraries.
- Do not construct presentation objects solely to extract information
  already available from their constituent parts.

## Testing

- Test only against fixture solutions in this repository.
- Don't load any other solution, during development or testing, unless the user authorizes that solution. Loading runs the solution's own MSBuild logic, which can write to its `obj` folders.
