using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FindSymbols;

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

	/// <summary>
	/// Finds the types and nested types whose name contains the specified text.
	/// </summary>
	/// <param name="loaded">The solution to search.</param>
	/// <param name="name">
	/// The text to look for in each type's simple name, ignoring case. Namespaces and type parameters aren't searched.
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

		List<(Project Project, INamedTypeSymbol Type)> matches = [];
		foreach (Project project in loaded.Solution.Projects)
		{
			Compilation? compilation = await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false);
			if (compilation is null)
			{
				continue;
			}

			matches.AddRange(compilation
				.GetSymbolsWithName(
					candidate => candidate.Contains(name, StringComparison.OrdinalIgnoreCase),
					SymbolFilter.Type,
					cancellationToken)
				.OfType<INamedTypeSymbol>()
				.Select(type => (project, type)));
		}

		TypeSummary[] types = [.. matches
			.OrderByDescending(match => match.Type.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
			.ThenBy(static match => match.Type.ToDisplayString(s_typeFormat), StringComparer.Ordinal)
			.ThenBy(match => loaded.GetIdentity(match.Project).ToString(), StringComparer.Ordinal)
			.Take(maxResults)
			.Select(match => Summarize(loaded, match.Project, match.Type))];

		return new TypeSearchResult(matches.Count, types, loaded.Problems.Count);
	}

	/// <summary>
	/// Finds the classes and structs that implement an interface.
	/// </summary>
	/// <remarks>
	/// The search covers only the compilation that the identity names and the projects that reference it. Another target
	/// framework of the same project has its own interface, with an identity and implementations of its own.
	/// </remarks>
	/// <param name="loaded">The solution to search.</param>
	/// <param name="interfaceId">The interface's identity.</param>
	/// <param name="cancellationToken">The token that cancels the search.</param>
	/// <returns>The interface and the types that implement it, with how each type gets the interface.</returns>
	/// <exception cref="AnalysisException">
	/// Thrown when <paramref name="interfaceId"/> doesn't identify exactly one type, or identifies a type that isn't an
	/// interface.
	/// </exception>
	public static async Task<ImplementationsResult> FindImplementationsAsync(
		LoadedSolution loaded,
		SymbolIdentity interfaceId,
		CancellationToken cancellationToken)
	{
		(Project project, INamedTypeSymbol type) = await ResolveTypeAsync(loaded, interfaceId, cancellationToken).ConfigureAwait(false);
		if (type.TypeKind != TypeKind.Interface)
		{
			throw new AnalysisException(
				$"'{type.ToDisplayString(s_typeFormat)}' isn't an interface. Its kind is {type.TypeKind}.");
		}

		IEnumerable<INamedTypeSymbol> implementations = await SymbolFinder.FindImplementationsAsync(
			type,
			loaded.Solution,
			transitive: true,
			cancellationToken: cancellationToken).ConfigureAwait(false);

		TypeSummary interfaceSummary = Summarize(loaded, project, type);
		List<ImplementationSummary> summaries = [];
		foreach (INamedTypeSymbol implementation in implementations)
		{
			if (TrySummarize(loaded, implementation, cancellationToken) is TypeSummary summary)
			{
				summaries.Add(new ImplementationSummary(
					summary,
					implementation.Interfaces.Any(IsRequestedInterface),
					[.. GetDeclaredBaseTypes(implementation)
						.Where(baseType => baseType.AllInterfaces.Any(IsRequestedInterface))
						.Select(baseType => TrySummarize(loaded, baseType, cancellationToken))
						.OfType<TypeSummary>()]));
			}
		}

		return new ImplementationsResult(
			interfaceSummary,
			[.. summaries
				.OrderBy(static summary => summary.Type.Name, StringComparer.Ordinal)
				.ThenBy(static summary => summary.Type.Id.Project.ToString(), StringComparer.Ordinal)],
			loaded.Problems.Count);

		// Symbols can't be compared directly. When a project targets another framework than the project it references,
		// Roslyn can give it symbols of its own for the types in that reference. The name only avoids needless summaries.
		bool IsRequestedInterface(INamedTypeSymbol candidate)
		{
			return candidate.MetadataName == type.MetadataName
				&& TrySummarize(loaded, candidate, cancellationToken)?.Id == interfaceSummary.Id;
		}
	}

	/// <summary>
	/// Gets the projects of a solution, and the problems and warnings found while loading it.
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

		return new SolutionOverview(loaded.FullPath, loaded.LoadedAt, projects, loaded.Problems, loaded.Warnings);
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

		return new TypeMembersResult(
			Summarize(loaded, project, type),
			[.. GetWrittenMembers(type).Select(member => Summarize(loaded, member))],
			loaded.Problems.Count);
	}

	/// <summary>
	/// Finds the types or members that a project declares with a documentation ID.
	/// </summary>
	/// <param name="compilation">The project's compilation.</param>
	/// <param name="documentationId">The documentation comment ID.</param>
	/// <returns>
	/// The types or members. In code that compiles, more than one can only have the same ID if they are in types with
	/// <see langword="file"/> accessibility.
	/// </returns>
	private static ISymbol[] FindDeclaredSymbols(Compilation compilation, string documentationId)
	{
		if (documentationId.StartsWith("T:", StringComparison.Ordinal))
		{
			// The lookup also searches referenced assemblies, where an unrelated type can have the same ID.
			return [.. DocumentationCommentId.GetSymbolsForDeclarationId(documentationId, compilation)
				.OfType<INamedTypeSymbol>()
				.Where(type => SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly))];
		}

		// Roslyn can't find every member by the ID that it gives it, such as a property named Item. The ID starts with the
		// type that declares the member, but doesn't show where the name of that type ends.
		string name = documentationId.Split('(')[0];
		for (int end = name.LastIndexOf('.'); end > 2; end = name.LastIndexOf('.', end - 1))
		{
			ISymbol[] members = [.. FindDeclaredSymbols(compilation, $"T:{name.AsSpan(2, end - 2)}")
				.Cast<INamedTypeSymbol>()
				.SelectMany(GetWrittenMembers)
				.Where(member => member.GetDocumentationCommentId() == documentationId)];
			if (members.Length > 0)
			{
				return members;
			}
		}

		return [];
	}

	/// <summary>
	/// Gets the types that a type's own declaration derives from or implements.
	/// </summary>
	/// <param name="type">The type.</param>
	/// <returns>The base class, if there is one, followed by the interfaces that the declaration names.</returns>
	private static IEnumerable<INamedTypeSymbol> GetDeclaredBaseTypes(INamedTypeSymbol type)
	{
		return type.BaseType is null ? type.Interfaces : type.Interfaces.Prepend(type.BaseType);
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

		return outermost.IsFileLocal ? GetLocations(loaded, outermost)[0].File : null;
	}

	/// <summary>
	/// Gets the places in source that declare a symbol.
	/// </summary>
	/// <param name="loaded">The solution that contains the symbol.</param>
	/// <param name="symbol">The symbol.</param>
	/// <returns>
	/// The locations, in the order that the compiler reports them. For a partial member, the part that declares it comes
	/// before the part that implements it.
	/// </returns>
	private static SourceLocation[] GetLocations(LoadedSolution loaded, ISymbol symbol)
	{
		// Roslyn gives each part of a partial member a symbol of its own, and lists only the declaring one as a member. The
		// parts of a partial type share one symbol.
		ISymbol? implementation = symbol switch
		{
			IMethodSymbol method => method.PartialImplementationPart,
			IPropertySymbol property => property.PartialImplementationPart,
			IEventSymbol @event => @event.PartialImplementationPart,
			_ => null,
		};

		return [.. symbol.Locations
			.Concat(implementation?.Locations ?? [])
			.Where(static location => location.IsInSource)
			.Select(location => Summarize(loaded, location))];
	}

	/// <summary>
	/// Gets the members that a type declares in source, including those in its extension blocks.
	/// </summary>
	/// <param name="type">The type.</param>
	/// <returns>The members, in the order that the compiler reports them.</returns>
	private static IEnumerable<ISymbol> GetWrittenMembers(INamedTypeSymbol type)
	{
		// Roslyn models an extension block as a nested type. Its members belong in the list, not the block itself.
		return type.GetMembers()
			.SelectMany(static member => member is INamedTypeSymbol { TypeKind: TypeKind.Extension } block
				? block.GetMembers()
				: [member])
			.Where(IsWrittenInSource);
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
		ISymbol[] matches = compilation is null
			? []
			: [.. FindDeclaredSymbols(compilation, id.DocumentationId)
				.Where(symbol => id.SourceFile is null || GetFileLocalSource(loaded, symbol) == id.SourceFile)];
		if (matches is [ISymbol match])
		{
			return (project, match);
		}

		string kind = id.DocumentationId switch
		{
			['T', ':', ..] => "type",
			[_, ':', ..] => "member",
			_ => "type or member",
		};
		if (matches.Length == 0)
		{
			throw new AnalysisException($"The project '{id.Project}' doesn't declare a {kind} with the ID '{id.DocumentationId}'."
				+ (kind == "member" ? " A member that a type inherits belongs to the type that declares it." : ""));
		}

		string[] files = [.. matches.Select(symbol => GetFileLocalSource(loaded, symbol)).OfType<string>().Distinct()];

		throw new AnalysisException(files.Length > 1
			? $"The project '{id.Project}' declares {matches.Length} file-local {kind}s with the ID '{id.DocumentationId}'. "
				+ $"Specify the source file, which is one of: {string.Join(", ", files)}."
			: $"The project '{id.Project}' declares {matches.Length} {kind}s with the ID '{id.DocumentationId}', so its source has a "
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
	/// <returns>The summary.</returns>
	private static MemberSummary Summarize(LoadedSolution loaded, ISymbol member)
	{
		string kind = member switch
		{
			INamedTypeSymbol type => type.TypeKind.ToString(),
			IMethodSymbol { MethodKind: MethodKind.Ordinary } => "Method",
			IMethodSymbol method => method.MethodKind.ToString(),
			_ => member.Kind.ToString(),
		};

		return new MemberSummary(
			kind,
			member.ToDisplayString(s_memberFormat),
			member.GetDocumentationCommentId(),
			member.ContainingType is { TypeKind: TypeKind.Extension } block ? block.ToDisplayString(s_memberFormat) : null,
			GetLocations(loaded, member));
	}

	/// <summary>
	/// Creates the summary of a place in source.
	/// </summary>
	/// <param name="loaded">The solution that contains the source.</param>
	/// <param name="location">The place, which must be in source.</param>
	/// <returns>The summary.</returns>
	private static SourceLocation Summarize(LoadedSolution loaded, Location location)
	{
		FileLinePositionSpan span = location.GetLineSpan();

		// The path doesn't show whether the file exists. Roslyn puts source-generated files in the obj folder, where MSBuild
		// also writes real ones.
		return new SourceLocation(
			loaded.GetRelativePath(span.Path),
			span.StartLinePosition.Line + 1,
			loaded.Solution.GetDocument(location.SourceTree) is SourceGeneratedDocument);
	}

	/// <summary>
	/// Creates the summary of a type.
	/// </summary>
	/// <param name="loaded">The solution that contains the type.</param>
	/// <param name="project">The project that declares the type.</param>
	/// <param name="type">The type.</param>
	/// <returns>The summary.</returns>
	private static TypeSummary Summarize(LoadedSolution loaded, Project project, INamedTypeSymbol type)
	{
		// The ID is only null for symbols that source can't declare, such as an array type.
		SymbolIdentity id = new(
			loaded.GetIdentity(project),
			type.GetDocumentationCommentId()!,
			GetFileLocalSource(loaded, type));

		return new TypeSummary(
			id,
			type.ToDisplayString(s_typeFormat),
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
		return loaded.Solution.GetProject(type.ContainingAssembly, cancellationToken) is Project owner
			? Summarize(loaded, owner, type.OriginalDefinition)
			: null;
	}
}
