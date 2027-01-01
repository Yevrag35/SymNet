using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace SymNet.Analysis;

/// <summary>
/// Provides the questions that can be asked about a loaded solution.
/// </summary>
/// <remarks>
/// <para>
/// Results are plain data. They hold no Roslyn objects, so keeping one doesn't keep the solution in memory.
/// </para>
/// <para>
/// Results from different target frameworks of the same project are never merged, because conditional compilation can
/// make them differ.
/// </para>
/// </remarks>
public static partial class SolutionQueries
{
	private static readonly SymbolDisplayFormat s_typeFormat = new(
		typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
		genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters);

	private static readonly SymbolDisplayFormat s_memberFormat = new(
		typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
		genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters
			| SymbolDisplayGenericsOptions.IncludeTypeConstraints
			| SymbolDisplayGenericsOptions.IncludeVariance,
		memberOptions: SymbolDisplayMemberOptions.IncludeAccessibility
			| SymbolDisplayMemberOptions.IncludeConstantValue
			| SymbolDisplayMemberOptions.IncludeExplicitInterface
			| SymbolDisplayMemberOptions.IncludeModifiers
			| SymbolDisplayMemberOptions.IncludeParameters
			| SymbolDisplayMemberOptions.IncludeRef
			| SymbolDisplayMemberOptions.IncludeType,
		parameterOptions: SymbolDisplayParameterOptions.IncludeDefaultValue
			| SymbolDisplayParameterOptions.IncludeExtensionThis
			| SymbolDisplayParameterOptions.IncludeModifiers
			| SymbolDisplayParameterOptions.IncludeName
			| SymbolDisplayParameterOptions.IncludeType,
		propertyStyle: SymbolDisplayPropertyStyle.ShowReadWriteDescriptor,
		kindOptions: SymbolDisplayKindOptions.IncludeMemberKeyword | SymbolDisplayKindOptions.IncludeTypeKeyword,
		miscellaneousOptions: SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers
			| SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier
			| SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

	private static readonly Comparer<TypeSummary> s_typeOrder = Comparer<TypeSummary>.Create(static (x, y) =>
	{
		int result = string.CompareOrdinal(x.Name, y.Name);
		if (result == 0)
		{
			result = string.CompareOrdinal(x.Id.Project.ToString(), y.Id.Project.ToString());
		}

		// File-local types in the same project can share a name.
		return result != 0 ? result : string.CompareOrdinal(x.Id.SourceFile, y.Id.SourceFile);
	});

	/// <summary>
	/// Finds the types and nested types whose name contains the specified text, or is exactly that text.
	/// </summary>
	/// <remarks>
	/// Exact matches come first. A search for only those returns the same types in the same order as the start of a search for
	/// every match, and both of its totals are the number of exact matches.
	/// </remarks>
	/// <param name="loaded">The solution to search.</param>
	/// <param name="name">
	/// The text to look for in each type's simple name, ignoring case. Namespaces and type parameters aren't searched.
	/// </param>
	/// <param name="exactOnly">
	/// <see langword="true"/> to find only the types whose whole simple name is the text, still ignoring case; otherwise,
	/// <see langword="false"/>.
	/// </param>
	/// <param name="maxResults">The highest number of types to return.</param>
	/// <param name="cancellationToken">The token that cancels the search.</param>
	/// <returns>The matching types, with one entry for each project and target framework that declares one.</returns>
	/// <exception cref="AnalysisException">
	/// Thrown when <paramref name="name"/> is blank or <paramref name="maxResults"/> is less than one.
	/// </exception>
	public static async Task<TypeSearchResult> FindTypesAsync(
		LoadedSolution loaded,
		string name,
		bool exactOnly,
		int maxResults,
		CancellationToken cancellationToken)
	{
		if (string.IsNullOrWhiteSpace(name))
		{
			throw new AnalysisException("The name to search for can't be blank.");
		}

		if (maxResults < 1)
		{
			throw new AnalysisException("The maximum number of results must be at least one.");
		}

		// The list never has more than twice as many types as there are to return. Each time it reaches that, only the first
		// half stays, and from then on most of the other types are skipped by comparing them with the last one of that half.
		List<FoundType> first = [];
		int last = maxResults - 1;
		int total = 0;
		int totalExact = 0;
		bool isFull = false;
		Func<string, bool> isMatch = exactOnly
			? candidate => candidate.Equals(name, StringComparison.OrdinalIgnoreCase)
			: candidate => candidate.Contains(name, StringComparison.OrdinalIgnoreCase);
		foreach (Project project in loaded.Solution.Projects)
		{
			Compilation? compilation = await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false);
			if (compilation is null)
			{
				continue;
			}

			ProjectKey? key = null;
			foreach (ISymbol symbol in compilation.GetSymbolsWithName(isMatch, SymbolFilter.Type, cancellationToken))
			{
				if (symbol is not INamedTypeSymbol type)
				{
					continue;
				}

				total++;
				bool isExact = type.Name.Equals(name, StringComparison.OrdinalIgnoreCase);
				totalExact += isExact ? 1 : 0;
				if (isFull && !isExact && first[last].ComesFirst)
				{
					continue;
				}

				key ??= new ProjectKey(loaded.GetIdentity(project));
				FoundType found = new(key, type, type.ToDisplayString(s_typeFormat), isExact, GetFileLocalSource(loaded, type));
				if (isFull && found.CompareTo(first[last]) > 0)
				{
					continue;
				}

				if (first.Count == 2L * maxResults)
				{
					first.Sort();
					first.RemoveRange(maxResults, maxResults);
					isFull = true;
				}

				first.Add(found);
			}
		}

		first.Sort();
		TypeSummary[] types = new TypeSummary[Math.Min(first.Count, maxResults)];
		for (int i = 0; i < types.Length; i++)
		{
			FoundType found = first[i];
			types[i] = Summarize(loaded, found.Project.Identity, found.Type, found.Name);
		}

		return new TypeSearchResult(total, totalExact, types, loaded.Problems.Count, loaded.Freshness);
	}

	/// <summary>
	/// Gets the projects of a solution, the problems and warnings found while loading it, and the files that have changed since.
	/// </summary>
	/// <param name="loaded">The solution to describe.</param>
	/// <returns>The overview, with one project entry for each target framework.</returns>
	public static SolutionOverview GetOverview(LoadedSolution loaded)
	{
		Solution solution = loaded.Solution;

		ProjectSummary[] projects = [.. solution.Projects
			.Select(project => new ProjectSummary(
				loaded.GetIdentity(project),
				project.AssemblyName,
				project.Language,
				[.. project.ProjectReferences
					.Select(reference => solution.GetProject(reference.ProjectId))
					.OfType<Project>()
					.Select(loaded.GetIdentity)]))
			.OrderBy(static project => project.Id.ToString(), StringComparer.Ordinal)];

		return new SolutionOverview(
			loaded.FullPath,
			loaded.LoadedAt,
			projects,
			loaded.Problems,
			loaded.Warnings,
			loaded.Freshness,
			loaded.FileChanges);
	}

	/// <summary>
	/// Gets the members that a type declares in source.
	/// </summary>
	/// <param name="loaded">The solution that contains the type.</param>
	/// <param name="typeId">The type's identity.</param>
	/// <param name="cancellationToken">The token that cancels the query.</param>
	/// <returns>The type and its members.</returns>
	/// <exception cref="AnalysisException">
	/// Thrown when <paramref name="typeId"/> doesn't identify exactly one type.
	/// </exception>
	public static async Task<TypeMembersResult> GetTypeMembersAsync(
		LoadedSolution loaded,
		SymbolIdentity typeId,
		CancellationToken cancellationToken)
	{
		(Project project, INamedTypeSymbol type) = await ResolveTypeAsync(loaded, typeId, cancellationToken).ConfigureAwait(false);

		List<MemberSummary> members = [];
		INamedTypeSymbol? block = null;
		string? blockText = null;
		foreach (ISymbol member in GetWrittenMembers(type))
		{
			// The members of an extension block follow each other, so its text is only created once.
			if (!ReferenceEquals(member.ContainingType, block))
			{
				block = member.ContainingType;
				blockText = block is { TypeKind: TypeKind.Extension } ? block.ToDisplayString(s_memberFormat) : null;
			}

			members.Add(Summarize(loaded, member, blockText));
		}

		// Roslyn puts the members from generated files last, but the files are in a different order each time that a solution is
		// loaded. Unlike List<T>.Sort, OrderBy keeps the order of the members within a file.
		if (members is [.., { Locations: [{ IsSourceGenerated: true }, ..] }])
		{
			members = [.. members.OrderBy(static member => GetGeneratedFile(member.Locations[0]), StringComparer.Ordinal)];
		}

		return new TypeMembersResult(
			Summarize(loaded, loaded.GetIdentity(project), type, type.ToDisplayString(s_typeFormat)),
			members,
			loaded.Problems.Count,
			loaded.Freshness);
	}

	/// <summary>
	/// Adds the types in a namespace or a type that have a documentation ID.
	/// </summary>
	/// <param name="types">The types to add to.</param>
	/// <param name="container">The namespace or the type that contains them, at any depth.</param>
	/// <param name="documentationId">The documentation comment ID.</param>
	/// <param name="start">The position in the ID where the part after the name of the container starts.</param>
	/// <returns>The types with those that were found.</returns>
	private static OneOrListOf<ISymbol> AddTypes(
		OneOrListOf<ISymbol> types,
		INamespaceOrTypeSymbol container,
		string documentationId,
		int start)
	{
		int end = documentationId.IndexOf('.', start);
		ReadOnlySpan<char> name = end < 0 ? documentationId.AsSpan(start) : documentationId.AsSpan(start, end - start);
		int arity = name.IndexOf('`');
		foreach (ISymbol member in container.GetMembers((arity < 0 ? name : name[..arity]).ToString()))
		{
			if (member is not INamespaceOrTypeSymbol inner)
			{
				continue;
			}

			if (end >= 0)
			{
				types = AddTypes(types, inner, documentationId, end + 1);
			}
			else if (inner.GetDocumentationCommentId() == documentationId)
			{
				types = types.Add(inner);
			}
		}

		return types;
	}

	/// <summary>
	/// Determines whether the documentation ID of a member can contain a name.
	/// </summary>
	/// <remarks>
	/// Creating the ID itself takes much longer, so this rules out most of the other members of a type first.
	/// </remarks>
	/// <param name="member">The member.</param>
	/// <param name="name">The part of a documentation ID between the type that declares a member and its parameters.</param>
	/// <returns>
	/// <see langword="false"/> if the name belongs to another member; otherwise, <see langword="true"/>, which doesn't mean
	/// that it is the name of this one.
	/// </returns>
	private static bool CanBeNamed(ISymbol member, ReadOnlySpan<char> name)
	{
		if (member is INamedTypeSymbol)
		{
			return false;
		}

		// IDs replace these characters, which are in the names of explicit implementations, constructors, and the method that
		// contains top-level statements. What follows the last one is the same in both.
		ReadOnlySpan<char> metadataName = member.MetadataName;

		return name.Contains(metadataName[(metadataName.LastIndexOfAny('.', '<', '>') + 1)..], StringComparison.Ordinal);
	}

	/// <summary>
	/// Determines whether a documentation ID that someone wrote can mean a symbol.
	/// </summary>
	/// <param name="documentationId">The documentation comment ID.</param>
	/// <param name="symbol">The symbol.</param>
	/// <returns>
	/// <see langword="true"/> if it is the symbol's own ID, or that of a conversion without the type that it returns; otherwise,
	/// <see langword="false"/>.
	/// </returns>
	private static bool CanMean(string documentationId, ISymbol symbol)
	{
		return symbol.GetDocumentationCommentId() is string id
			&& id.StartsWith(documentationId, StringComparison.Ordinal)
			&& (id.Length == documentationId.Length || id[documentationId.Length] == '~');
	}

	/// <summary>
	/// Finds the types or members that a project declares with a documentation ID.
	/// </summary>
	/// <param name="compilation">The project's compilation.</param>
	/// <param name="documentationId">The documentation comment ID.</param>
	/// <param name="includeReferences">
	/// <see langword="true"/> to find everything that the ID can mean in a comment of the project. That includes what the project
	/// refers to, where unrelated types can have the same ID, what the compiler adds, such as a constructor, and a conversion whose
	/// ID lacks the type that it returns. Otherwise, <see langword="false"/>.
	/// </param>
	/// <returns>
	/// The types or members. In code that compiles, more than one can only have the same ID if they are in types with
	/// <see langword="file"/> accessibility.
	/// </returns>
	private static OneOrListOf<ISymbol> FindDeclaredSymbols(
		Compilation compilation,
		string documentationId,
		bool includeReferences = false)
	{
		OneOrListOf<ISymbol> symbols = default;
		if (documentationId.StartsWith("T:", StringComparison.Ordinal))
		{
			// Roslyn's lookup always searches the referenced assemblies too. It also ignores whatever follows the part of an ID that
			// it understands, so it finds Box for T:Box{System.Int32}.
			foreach (ISymbol symbol in DocumentationCommentId.GetSymbolsForDeclarationId(documentationId, compilation))
			{
				if (symbol is INamedTypeSymbol
					&& (includeReferences || SymbolEqualityComparer.Default.Equals(symbol.ContainingAssembly, compilation.Assembly))
					&& symbol.GetDocumentationCommentId() == documentationId)
				{
					symbols = symbols.Add(symbol);
				}
			}

			if (includeReferences)
			{
				foreach (IAssemblySymbol assembly in GetAliasedAssemblies(compilation))
				{
					symbols = AddTypes(symbols, assembly.GlobalNamespace, documentationId, start: 2);
				}
			}

			return symbols;
		}

		// Roslyn can't find every member by the ID that it gives it, such as a property named Item. The ID starts with the
		// type that declares the member, but doesn't show where the name of that type ends.
		int parameters = documentationId.IndexOf('(');
		ReadOnlySpan<char> name = documentationId.AsSpan(0, parameters < 0 ? documentationId.Length : parameters);
		for (int end = name.LastIndexOf('.'); end > 2; end = name[..end].LastIndexOf('.'))
		{
			foreach (ISymbol type in FindDeclaredSymbols(compilation, $"T:{name[2..end]}", includeReferences))
			{
				foreach (ISymbol member in GetWrittenMembers((INamedTypeSymbol)type, includeAdded: includeReferences))
				{
					if (CanBeNamed(member, name[(end + 1)..])
						&& (includeReferences
							? CanMean(documentationId, member)
							: member.GetDocumentationCommentId() == documentationId))
					{
						symbols = symbols.Add(member);
					}
				}
			}

			if (symbols.Count > 0)
			{
				break;
			}
		}

		return symbols;
	}

	/// <summary>
	/// Gets the assemblies that code can only refer to through an extern alias.
	/// </summary>
	/// <remarks>
	/// Roslyn leaves them out when it looks for a documentation ID. An ID has no place for the alias, so it can still mean one of
	/// their types.
	/// </remarks>
	/// <param name="compilation">The compilation of a project.</param>
	/// <returns>The assemblies, which nearly every project has none of.</returns>
	private static IEnumerable<IAssemblySymbol> GetAliasedAssemblies(Compilation compilation)
	{
		foreach (MetadataReference reference in compilation.References)
		{
			if (reference.Properties.Aliases is { IsDefaultOrEmpty: false } aliases
				&& !aliases.Contains(MetadataReferenceProperties.GlobalAlias)
				&& compilation.GetAssemblyOrModuleSymbol(reference) is IAssemblySymbol assembly)
			{
				yield return assembly;
			}
		}
	}

	/// <summary>
	/// Gets the source file that the identity of a type or a member needs.
	/// </summary>
	/// <param name="loaded">The solution that contains the symbol.</param>
	/// <param name="symbol">The type or the member.</param>
	/// <returns>
	/// The relative path of the source file if the symbol is, or is declared in, a type with <see langword="file"/>
	/// accessibility; otherwise, <see langword="null"/>.
	/// </returns>
	private static string? GetFileLocalSource(LoadedSolution loaded, ISymbol symbol)
	{
		INamedTypeSymbol outermost = symbol as INamedTypeSymbol ?? symbol.ContainingType;
		while (outermost.ContainingType is not null)
		{
			outermost = outermost.ContainingType;
		}

		// The symbols that Roslyn gives a project for the types of another one don't say that they are file-local, but their names
		// in metadata still start with the file. No other type that source can declare has such a name.
		if (outermost.IsFileLocal || outermost.MetadataName is ['<', ..])
		{
			foreach (Location location in outermost.Locations)
			{
				if (location.SourceTree is SyntaxTree tree)
				{
					return loaded.GetFile(tree).Path;
				}
			}
		}

		return null;
	}

	/// <summary>
	/// Gets what decides the place of something in a generated file among everything else that the same type declares.
	/// </summary>
	/// <param name="location">The place that declares it.</param>
	/// <returns>
	/// The path of the file if a source generator created it; otherwise, <see langword="null"/>, which comes before every
	/// path.
	/// </returns>
	private static string? GetGeneratedFile(SourceLocation location)
	{
		return location.IsSourceGenerated ? location.File : null;
	}

	/// <summary>
	/// Gets the kind of a member in the form used in results.
	/// </summary>
	/// <param name="member">The member.</param>
	/// <returns>The kind, such as <c>Method</c>, <c>Constructor</c>, or <c>Property</c>.</returns>
	private static string GetKindName(ISymbol member)
	{
		return member switch
		{
			INamedTypeSymbol type => type.TypeKind.ToString(),
			IMethodSymbol { MethodKind: MethodKind.Ordinary } => "Method",
			IMethodSymbol method => method.MethodKind.ToString(),
			_ => member.Kind.ToString(),
		};
	}

	/// <summary>
	/// Gets the places in source that declare a symbol.
	/// </summary>
	/// <param name="loaded">The solution that contains the symbol.</param>
	/// <param name="symbol">The symbol.</param>
	/// <returns>
	/// The locations, in the order that the compiler reports them, but with generated files last and ordered by their paths.
	/// For a partial member, the part that declares it always comes before the part that implements it.
	/// </returns>
	private static SourceLocation[] GetLocations(LoadedSolution loaded, ISymbol symbol)
	{
		// The parts of a partial type share one symbol, unlike those of a partial member.
		ISymbol? implementation = GetPartialImplementation(symbol);
		ImmutableArray<Location> declared = symbol.Locations;
		ImmutableArray<Location> implemented = implementation?.Locations ?? [];
		SourceLocation[] locations = new SourceLocation[declared.Length + implemented.Length];
		int count = 0;
		for (int i = 0; i < locations.Length; i++)
		{
			Location location = i < declared.Length ? declared[i] : implemented[i - declared.Length];
			if (location.SourceTree is SyntaxTree tree)
			{
				(string path, bool isSourceGenerated) = loaded.GetFile(tree);
				locations[count++] = new SourceLocation(
					path,
					location.GetLineSpan().StartLinePosition.Line + 1,
					isSourceGenerated);
			}
		}

		if (count < locations.Length)
		{
			locations = locations[..count];
		}

		// Roslyn puts generated files last too, but in a different order each time that a solution is loaded.
		return implementation is null && locations is [_, .., { IsSourceGenerated: true }]
			? [.. locations.OrderBy(GetGeneratedFile, StringComparer.Ordinal)]
			: locations;
	}

	/// <summary>
	/// Gets the part of a partial member that implements it.
	/// </summary>
	/// <remarks>
	/// Roslyn gives each part of a partial member a symbol of its own, and lists only the declaring one as a member of the type.
	/// </remarks>
	/// <param name="symbol">The symbol.</param>
	/// <returns>
	/// The implementing part, or <see langword="null"/> if the symbol is that part itself or isn't a partial member with one.
	/// </returns>
	private static ISymbol? GetPartialImplementation(ISymbol symbol)
	{
		return symbol switch
		{
			IMethodSymbol method => method.PartialImplementationPart,
			IPropertySymbol property => property.PartialImplementationPart,
			IEventSymbol @event => @event.PartialImplementationPart,
			_ => null,
		};
	}

	/// <summary>
	/// Gets the members that a type declares in source, including those in its extension blocks.
	/// </summary>
	/// <param name="type">The type.</param>
	/// <param name="includeAdded">
	/// <see langword="true"/> to also get accessors, and the members that the compiler adds; otherwise, <see langword="false"/>.
	/// </param>
	/// <returns>The members, in the order that the compiler reports them.</returns>
	private static IEnumerable<ISymbol> GetWrittenMembers(INamedTypeSymbol type, bool includeAdded = false)
	{
		foreach (ISymbol member in type.GetMembers())
		{
			// Roslyn models an extension block as a nested type. Its members belong in the list, not the block itself.
			if (member is INamedTypeSymbol { TypeKind: TypeKind.Extension } block)
			{
				foreach (ISymbol extension in block.GetMembers())
				{
					if (includeAdded || IsWrittenInSource(extension))
					{
						yield return extension;
					}
				}
			}
			else if (includeAdded || IsWrittenInSource(member))
			{
				yield return member;
			}
		}
	}

	/// <summary>
	/// Determines whether a member is part of the source, rather than something that the compiler adds.
	/// </summary>
	/// <param name="member">The member.</param>
	/// <returns>
	/// <see langword="true"/> if the member is written in source and isn't an accessor, which its property or event
	/// already represents; otherwise, <see langword="false"/>.
	/// </returns>
	private static bool IsWrittenInSource(ISymbol member)
	{
		return !member.IsImplicitlyDeclared && member is not IMethodSymbol { AssociatedSymbol: not null };
	}

	/// <summary>
	/// Finds the project that an identity refers to.
	/// </summary>
	/// <param name="loaded">The solution to look in.</param>
	/// <param name="id">The project's identity.</param>
	/// <returns>The project.</returns>
	/// <exception cref="AnalysisException">Thrown when the solution has no such project.</exception>
	private static Project ResolveProject(LoadedSolution loaded, ProjectIdentity id)
	{
		if (loaded.Solution.Projects.SingleOrDefault(project => loaded.GetIdentity(project) == id) is Project match)
		{
			return match;
		}

		string[] frameworks = [.. loaded.Solution.Projects
			.Select(loaded.GetIdentity)
			.Where(candidate => candidate.Path == id.Path)
			.Select(static candidate => candidate.TargetFramework ?? "none")];

		throw new AnalysisException(frameworks.Length == 0
			? $"The solution has no project '{id.Path}'."
			: $"The solution has no project '{id}'. The target frameworks of that project are: {string.Join(", ", frameworks)}.");
	}

	/// <summary>
	/// Finds the type or the member that an identity refers to.
	/// </summary>
	/// <param name="loaded">The solution to look in.</param>
	/// <param name="id">The symbol's identity.</param>
	/// <param name="cancellationToken">The token that cancels the lookup.</param>
	/// <returns>The symbol, and the project that declares it.</returns>
	/// <exception cref="AnalysisException">
	/// Thrown when <paramref name="id"/> doesn't identify exactly one type or member that its project declares.
	/// </exception>
	private static async Task<(Project Project, ISymbol Symbol)> ResolveSymbolAsync(
		LoadedSolution loaded,
		SymbolIdentity id,
		CancellationToken cancellationToken)
	{
		Project project = ResolveProject(loaded, id.Project);
		Compilation? compilation = await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false);
		OneOrListOf<ISymbol> declared = compilation is null ? default : FindDeclaredSymbols(compilation, id.DocumentationId);
		ISymbol? match = null;
		int count = 0;
		foreach (ISymbol symbol in declared)
		{
			if (id.SourceFile is null || GetFileLocalSource(loaded, symbol) == id.SourceFile)
			{
				match ??= symbol;
				count++;
			}
		}

		if (count == 1)
		{
			return (project, match!);
		}

		string kind = id.DocumentationId switch
		{
			['T', ':', ..] => "type",
			[_, ':', ..] => "member",
			_ => "type or member",
		};
		if (count == 0)
		{
			throw new AnalysisException($"The project '{id.Project}' doesn't declare a {kind} with the ID '{id.DocumentationId}'."
				+ (kind == "member" ? " A member that a type inherits belongs to the type that declares it." : ""));
		}

		// If the ID already has a source file, every match is in that file, so there is none to choose.
		List<string> files = [];
		foreach (ISymbol symbol in declared)
		{
			if (id.SourceFile is null && GetFileLocalSource(loaded, symbol) is string file && !files.Contains(file))
			{
				files.Add(file);
			}
		}

		files.Sort(StringComparer.Ordinal);

		throw new AnalysisException(files.Count > 1
			? $"The project '{id.Project}' declares {count} file-local {kind}s with the ID '{id.DocumentationId}'. "
				+ $"Specify the source file, which is one of: {string.Join(", ", files)}."
			: $"The project '{id.Project}' declares {count} {kind}s with the ID '{id.DocumentationId}', so its source has a "
				+ "compile error.");
	}

	/// <summary>
	/// Finds the type that an identity refers to.
	/// </summary>
	/// <param name="loaded">The solution to look in.</param>
	/// <param name="id">The type's identity.</param>
	/// <param name="cancellationToken">The token that cancels the lookup.</param>
	/// <returns>The type, and the project that declares it.</returns>
	/// <exception cref="AnalysisException">
	/// Thrown when <paramref name="id"/> doesn't identify exactly one type that its project declares.
	/// </exception>
	private static async Task<(Project Project, INamedTypeSymbol Type)> ResolveTypeAsync(
		LoadedSolution loaded,
		SymbolIdentity id,
		CancellationToken cancellationToken)
	{
		(Project project, ISymbol symbol) = await ResolveSymbolAsync(loaded, id, cancellationToken).ConfigureAwait(false);

		return symbol is INamedTypeSymbol type
			? (project, type)
			: throw new AnalysisException($"The ID '{id.DocumentationId}' is that of a member. This needs the ID of a type.");
	}

	/// <summary>
	/// Creates the summary of a member.
	/// </summary>
	/// <param name="loaded">The solution that contains the member.</param>
	/// <param name="member">The member.</param>
	/// <param name="extensionBlock">
	/// The text of the extension block that declares the member, or <see langword="null"/> if there is none.
	/// </param>
	/// <returns>The summary.</returns>
	private static MemberSummary Summarize(LoadedSolution loaded, ISymbol member, string? extensionBlock)
	{
		return new MemberSummary(
			GetKindName(member),
			member.ToDisplayString(s_memberFormat),
			member.GetDocumentationCommentId(),
			extensionBlock,
			GetLocations(loaded, member));
	}

	/// <summary>
	/// Creates the summary of a type.
	/// </summary>
	/// <param name="loaded">The solution that contains the type.</param>
	/// <param name="project">The identity of the project that declares the type.</param>
	/// <param name="type">The type.</param>
	/// <param name="name">The type's name in the format of results.</param>
	/// <returns>The summary.</returns>
	private static TypeSummary Summarize(LoadedSolution loaded, ProjectIdentity project, INamedTypeSymbol type, string name)
	{
		// The ID is only null for symbols that source can't declare, such as an array type.
		SymbolIdentity id = new(
			project,
			type.GetDocumentationCommentId()!,
			GetFileLocalSource(loaded, type));

		return new TypeSummary(
			id,
			name,
			type.TypeKind.ToString(),
			type.DeclaredAccessibility.ToString(),
			GetLocations(loaded, type));
	}

	/// <summary>
	/// Creates the summary of a type that any project of the solution can declare.
	/// </summary>
	/// <param name="loaded">The solution that contains the type.</param>
	/// <param name="type">The type. If it is a generic type with type arguments, its definition is summarized.</param>
	/// <param name="cancellationToken">The token that cancels finding the project.</param>
	/// <returns>The summary, or <see langword="null"/> if no project of the solution declares the type.</returns>
	private static TypeSummary? TrySummarize(
		LoadedSolution loaded,
		INamedTypeSymbol type,
		CancellationToken cancellationToken)
	{
		if (loaded.Solution.GetProject(type.ContainingAssembly, cancellationToken) is not Project owner)
		{
			return null;
		}

		INamedTypeSymbol definition = type.OriginalDefinition;

		return Summarize(loaded, loaded.GetIdentity(owner), definition, definition.ToDisplayString(s_typeFormat));
	}

	/// <summary>
	/// Represents a type that matches a search, with what decides its place in the results.
	/// </summary>
	private readonly struct FoundType : IComparable<FoundType>
	{
		private readonly string? _sourceFile;

		/// <summary>
		/// Gets a value that indicates whether the type is a better match than those that this is <see langword="false"/> for.
		/// </summary>
		/// <value>
		/// <see langword="true"/> if the type comes before all of those, whatever its name is; otherwise,
		/// <see langword="false"/>.
		/// </value>
		public bool ComesFirst { get; }

		/// <summary>
		/// Gets the type's name in the format of results.
		/// </summary>
		/// <value>The name.</value>
		public string Name { get; }

		/// <summary>
		/// Gets the project that declares the type.
		/// </summary>
		/// <value>The project.</value>
		public ProjectKey Project { get; }

		/// <summary>
		/// Gets the type.
		/// </summary>
		/// <value>The type.</value>
		public INamedTypeSymbol Type { get; }

		/// <summary>
		/// Initializes a new <see cref="FoundType"/> instance for a type that Roslyn found.
		/// </summary>
		/// <param name="project">The project that declares the type.</param>
		/// <param name="type">The type.</param>
		/// <param name="name">The type's name in the format of results.</param>
		/// <param name="comesFirst">Whether the type is a better match than those that this is false for.</param>
		/// <param name="sourceFile">The source file that the type's identity needs, if any.</param>
		public FoundType(ProjectKey project, INamedTypeSymbol type, string name, bool comesFirst, string? sourceFile)
		{
			_sourceFile = sourceFile;
			this.ComesFirst = comesFirst;
			this.Name = name;
			this.Project = project;
			this.Type = type;
		}

		/// <summary>
		/// Compares this type with another one by their places in the results.
		/// </summary>
		/// <param name="other">The other type.</param>
		/// <returns>A negative number if this type comes first, a positive number if it comes last, or zero.</returns>
		public int CompareTo(FoundType other)
		{
			int result = other.ComesFirst.CompareTo(this.ComesFirst);
			if (result == 0)
			{
				result = string.CompareOrdinal(this.Name, other.Name);
			}

			if (result == 0)
			{
				result = this.Project.CompareTo(other.Project);
			}

			// File-local types in the same project can share a name.
			return result != 0 ? result : string.CompareOrdinal(_sourceFile, other._sourceFile);
		}
	}
}
