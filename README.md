# SymNet

SymNet (Symbol Network) is a local [MCP](https://modelcontextprotocol.io) server that answers questions about a .NET solution from the C# compiler's own view of the code. It lets an LLM agent find types, members, interface implementations, derived classes, and references, and read their documentation, without reconstructing any of that from source text.

## Requirements

- The .NET 11 SDK, and any other SDK that the solution you analyze needs.
- A solution that has been restored. If it contains its own source generators, build it too. Otherwise the code that they generate is missing from the results.
- A solution that you trust. Loading one runs its MSBuild logic and its source generators, just as opening it in an IDE does.

## Set up Claude Code

1. From the root of this repository, publish SymNet to a folder of its own:

   ```
   dotnet publish SymNet -c Release -o publish
   ```

   A running server locks its files on Windows. Publishing separately keeps that from blocking your builds.

2. From the root of the repository that you want to analyze, register the server. Replace both placeholders with full paths:

   ```
   claude mcp add symnet -- dotnet "<SymNet repository>/publish/SymNet.dll" "<solution file>.slnx"
   ```

   This registers the server only for you, and only in that repository. Each server answers questions about one solution, so register another one, under another name, for a second solution.

3. Check the connection with `claude mcp list`, or with `/mcp` inside Claude Code.

To update SymNet, close the Claude Code sessions that use it, publish again, and start a new session.

## What to expect

- **The first question is the slowest.** The server starts immediately and loads the solution when a tool first needs it.
- **Results don't follow your edits, but they say when they can be outdated.** They describe the source as it was when the solution was last loaded. SymNet never loads it again on its own, and keeps answering from what it has. When files have changed since, every answer has a `freshness`, and the `reload_solution` tool starts over with the current files:
  - `Stale`: a file that the solution was loaded from has different content or is gone. That includes source, project, and solution files, the files that they import, such as `Directory.Build.props`, the result of a restore, source generators that the solution builds, and XML files that documentation includes.
  - `PossiblyStale`: only loading the solution again can tell whether a change matters. This is mostly a new `.cs` file in a project's folder, which the project can exclude.
  - `Unverified`: no change was found, but some files or folders couldn't be checked.

  The `list_projects` tool lists the files. A change stays listed until the reload, even if you undo it. Writing the same content again, as builds and Git often do, doesn't count as a change. If a reload fails, SymNet says so and keeps answering from what it had before.
- **An answer without a `freshness` isn't a guarantee.** It means that SymNet didn't detect a change. It can miss one that was made less than 50 milliseconds before the question, an edit that keeps both the length and the modification time of a file, new files that aren't `.cs` files, and new files on FAT drives. It also can't see imports in a project file that depend on properties if no other project refers to that project. Reload the solution if you know that something like this has changed.
- **A multi-targeted project appears once for each target framework.** Conditional compilation can give each one different types and members, so SymNet never merges them.
- **A search for types matches part of a name.** The `find_types` tool returns every type whose name contains the text, exact matches first, and says how many are exact. It can also return only the exact ones, which keeps the answer short when the whole name is known.
- **Members can be found without their type.** The `find_members` tool searches the names of all members that the solution declares, and can be limited to one kind, such as methods or properties. Unrelated types often use the same name, so it returns every match with its type and signature, exact matches first, and never chooses one. Constructors have the name of their type. Indexers are found as `this` or `Item`, and operators by their symbol or their name in metadata, such as `+` or `op_Addition`.
- **Implementations include derived classes.** The `find_implementations` tool takes an interface or a class that the solution declares. For an interface, it returns the classes and structs that implement it. For a class, it returns the classes that derive from it at any depth. Each result says whether it names the requested type itself, and if not, which base class or interface brings it in. It doesn't return the whole chain in between, because each class in that chain is a result of its own. The direct ones come first, and it returns 50 results unless it is asked for more. It can also return only the direct ones. Either way, it says how many there are in total and how many of them are direct.
- **References are exact.** The `find_references` tool returns the uses of one type or member, and says what the code does at each one, such as a call, a read, or a write. The members that it implements or overrides, and those that implement or override it, are listed separately, because a call to one of those can reach it too. A use that is marked `PatternDependency` isn't a call: the compiler needs a member like that for the code, such as `Length` for `items[1..3]`, but the code never reads it. Code that doesn't compile can hide a use, so the tool can also look for names that the compiler couldn't resolve. It doesn't do that unless it is asked, because it takes longer.
- **Documentation is what the author wrote.** The `get_documentation` tool returns the XML documentation comment of a type or a member as plain text, divided into its summary, remarks, parameters, exceptions, and so on. Custom elements such as `<safety>` are kept. It is only as correct as its author made it, because nothing compares it with the code. A comment that the compiler ignores because its XML is malformed is reported as a problem, and so is an `<include>` whose file or content can't be found. The tool can also return the XML itself, or the source text of a malformed comment. Each type and member of the solution that the text names is listed with its `id`, so an agent can continue from there. A name that can mean several of them is listed with all of its candidates, and one that the compiler can't resolve is listed separately. Types and members of .NET and NuGet packages only appear in the text.
- **Inherited documentation says where it comes from.** An `<inheritdoc/>`, with or without a `cref`, is replaced by the documentation that it stands for, with the parameter names and type arguments of the type or member that was asked about. The answer lists the type or member that each part was written for, which can also be one of .NET or a package. What a comment says itself wins, so if it has remarks of its own, the inherited ones are left out. The answer then names the elements that are missing and where they are, without repeating their text. An `<inheritdoc>` with a `path` is different: it adds exactly what it selects, also if the comment already has something like it. One inside another element, such as a `<summary>`, continues the text of that element. If several interfaces could be meant and disagree, SymNet doesn't choose one. It inherits nothing from them and lists what each one says. If an `<inheritdoc>` adds nothing, such as one whose `path` selects nothing, the answer says why. That is also the case for comments that multiply, such as a few that each use the next one twice: SymNet stops at a limit that real comments don't come close to. A type argument with a name of more than 1,000 characters is shortened to a form such as `Dictionary<...>`.
- **A member without a comment inherits too.** If it overrides or implements another member, the `get_documentation` tool returns the documentation of that one, as if the comment were `<inheritdoc/>`. The answer marks this with `isImplicit`, because nobody wrote that the text holds for this member, and its behavior can differ. Types and constructors without a comment don't inherit anything.
- **Included files are read when an answer first needs them.** SymNet doesn't know the XML files that `<include>` elements refer to until then. From that moment until the reload, every answer uses the same content, and a change to the file makes answers `Stale`. If the file was already written again after the solution was loaded, the first answer that uses it says so too.
- **Some uses can't be found.** The compiler doesn't see a name in a string, in XAML, or in a configuration file, nor what reflection does at run time. The `find_references` tool also doesn't find a cref in an XML file that documentation includes, although `get_documentation` lists what it refers to.
- **No load problems doesn't mean no errors.** An empty `loadProblems` list means that SymNet didn't detect a problem while loading. It checks every declaration and what the source generators reported, but few method bodies. Build the solution to find out whether it compiles.
- **You can rebuild your own source generators while SymNet runs.** SymNet reads them without locking their files, and a reload uses the new build, along with the assemblies that they depend on. It runs what the last build produced, so a generator whose source you changed has no effect until you build it. Generators from NuGet packages and the .NET SDK are only loaded once, because their files never change.
- **Source-generated code usually has no file.** Its locations have a path, but the file usually isn't on disk. They are marked with `isSourceGenerated`.
- **SymNet never changes source files.** Loading a solution can still update generated files in its `obj` folders, because MSBuild writes them.

## Troubleshooting

- **Types or implementations are missing.** Ask for the project list and look at `loadProblems`. The most common cause is a solution that isn't restored. Restore it, then reload it. If SymNet couldn't read some of a project's source files, because they don't exist or another program had them locked, `loadProblems` says so too. When a build creates those files, build the solution before you reload it. Do the same for a `MissingAnalyzer` problem if the solution contains the analyzer or source generator, because the source that it generates is missing until it is built. A `FailedAnalyzer` problem means that an analyzer or source generator exists but couldn't be loaded, or lacks an assembly that it depends on, and says why. A `FailedGenerator` problem means that a source generator ran but threw an exception, so what it should generate is missing until you fix it, build the solution, and reload it. A `GeneratorError` problem means that a source generator finished but reported an error, usually about your code. It can have left out some of what it should generate because of that, but SymNet can't tell whether it did. The problem has the number of errors and the first one, and a build lists all of them. Errors that the project suppresses or turns into warnings don't count, and neither do warnings that it treats as errors. Fix the code and reload the solution, or if the source generator is part of the solution and the mistake is there, build it first. An `UnverifiedSource` problem means that SymNet can't make this check at all, because it isn't compatible with the version of Roslyn that it was built with. It still answers questions, but it can't tell you when a file is missing from the answers. An `UnverifiedGenerator` problem means the same for source generators that threw an exception or reported an error. For the same reason, `find_references` can add `limitations` to a result, which say what it couldn't do as usual, such as tell a read from a write. Warnings that came up while loading, such as those about vulnerable packages or a file that a project lists twice, are listed separately in `loadWarnings`. By themselves, they don't hide anything.
- **Generated code is still the old one after you change a source generator.** Build the solution, and then reload it. If that doesn't help, close the session that uses SymNet, build again, and start a new session. Only two things need that: a library that isn't a .NET assembly, which Windows also keeps locked, and an assembly that your solution builds for a generator from a NuGet package.
- **The server doesn't connect.** Run the registered command yourself in a terminal. If an argument is wrong, the server prints the reason and exits. If it keeps running, it started correctly, and Ctrl+C stops it.

## How it works

1. Claude Code starts SymNet as a child process and sends it MCP messages through standard input. Replies go to standard output, and logs go to standard error.
2. Roslyn's `MSBuildWorkspace` loads the solution. It starts a separate process that evaluates each project with the installed SDK, and turns the result into an immutable snapshot of the solution.
3. Before a query runs, SymNet compares the modification time and length of the files behind the snapshot with what they were, and reads only those that differ. This takes a few milliseconds for a thousand files. Queries that arrive within 50 milliseconds share one check.
4. A query asks the snapshot for *symbols*, the compiler's resolved view of the declarations, and returns them as plain data.
5. Each type in a result, and each member that `find_members` finds or that documentation refers to, has an `id` made of its project's path, its target framework, and its documentation ID. Other tools accept that `id` to refer to exactly the same type or member. It stays valid after a reload, as long as the type or member still exists.
