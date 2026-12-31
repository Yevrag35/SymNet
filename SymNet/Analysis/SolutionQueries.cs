using System.Collections.Immutable;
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
				if (isFull && !isExact && first[last].IsExact)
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

		return new TypeSearchResult(total, totalExact, types, loaded.Problems.Count);
	}

	/// <summary>
	/// Finds the classes and structs that implement an interface, or the classes that derive from a class.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The search covers only the compilation that the identity names and the projects that reference it. Another target
	/// framework of the same project has its own interface or class, with an identity and implementations of its own.
	/// </para>
	/// <para>
	/// A generic type stands for all of its constructed forms. The classes that derive from <c>Base&lt;int&gt;</c> and those
	/// that derive from <c>Base&lt;string&gt;</c> are all found by the identity of <c>Base&lt;T&gt;</c>.
	/// </para>
	/// </remarks>
	/// <param name="loaded">The solution to search.</param>
	/// <param name="typeId">The identity of the interface or the class.</param>
	/// <param name="cancellationToken">The token that cancels the search.</param>
	/// <returns>
	/// The interface or the class, and the types that implement it or derive from it, with how each of them does. There are
	/// none for a sealed class.
	/// </returns>
	/// <exception cref="AnalysisException">
	/// Thrown when <paramref name="typeId"/> doesn't identify exactly one type, or identifies a type that is neither an
	/// interface nor a class.
	/// </exception>
	public static async Task<ImplementationsResult> FindImplementationsAsync(
		LoadedSolution loaded,
		SymbolIdentity typeId,
		CancellationToken cancellationToken)
	{
		(Project project, INamedTypeSymbol type) = await ResolveTypeAsync(loaded, typeId, cancellationToken).ConfigureAwait(false);
		if (type.TypeKind is not (TypeKind.Class or TypeKind.Interface))
		{
			throw new AnalysisException(
				$"'{type.ToDisplayString(s_typeFormat)}' is neither an interface nor a class, so no other type can implement it or "
					+ $"derive from it. Its kind is {type.TypeKind}.");
		}

		TypeSummary requested = Summarize(loaded, loaded.GetIdentity(project), type, type.ToDisplayString(s_typeFormat));
		List<ImplementationSummary> summaries = type.TypeKind == TypeKind.Class
			? await FindDerivedClassesAsync(loaded, project, type, cancellationToken).ConfigureAwait(false)
			: await FindImplementingTypesAsync(loaded, project, type, requested.Id, cancellationToken).ConfigureAwait(false);

		summaries.Sort(static (x, y) => s_typeOrder.Compare(x.Type, y.Type));

		return new ImplementationsResult(requested, summaries, loaded.Problems.Count);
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
			loaded.Problems.Count);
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
	/// Finds the types or members that a project declares with a documentation ID.
	/// </summary>
	/// <param name="compilation">The project's compilation.</param>
	/// <param name="documentationId">The documentation comment ID.</param>
	/// <returns>
	/// The types or members. In code that compiles, more than one can only have the same ID if they are in types with
	/// <see langword="file"/> accessibility.
	/// </returns>
	private static OneOrListOf<ISymbol> FindDeclaredSymbols(Compilation compilation, string documentationId)
	{
		OneOrListOf<ISymbol> symbols = default;
		if (documentationId.StartsWith("T:", StringComparison.Ordinal))
		{
			// The lookup also searches referenced assemblies, where an unrelated type can have the same ID.
			foreach (ISymbol symbol in DocumentationCommentId.GetSymbolsForDeclarationId(documentationId, compilation))
			{
				if (symbol is INamedTypeSymbol
					&& SymbolEqualityComparer.Default.Equals(symbol.ContainingAssembly, compilation.Assembly))
				{
					symbols = symbols.Add(symbol);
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
			foreach (ISymbol type in FindDeclaredSymbols(compilation, $"T:{name[2..end]}"))
			{
				foreach (ISymbol member in GetWrittenMembers((INamedTypeSymbol)type))
				{
					if (CanBeNamed(member, name[(end + 1)..]) && member.GetDocumentationCommentId() == documentationId)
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
	/// Finds the classes and structs that implement an interface.
	/// </summary>
	/// <param name="loaded">The solution to search.</param>
	/// <param name="project">The project that declares the interface.</param>
	/// <param name="type">The interface.</param>
	/// <param name="id">The interface's identity.</param>
	/// <param name="cancellationToken">The token that cancels the search.</param>
	/// <returns>The types that implement the interface, in no particular order.</returns>
	private static async Task<List<ImplementationSummary>> FindImplementingTypesAsync(
		LoadedSolution loaded,
		Project project,
		INamedTypeSymbol type,
		SymbolIdentity id,
		CancellationToken cancellationToken)
	{
		IEnumerable<INamedTypeSymbol> implementations = await SymbolFinder.FindImplementationsAsync(
			type,
			loaded.Solution,
			transitive: true,
			cancellationToken: cancellationToken).ConfigureAwait(false);

		List<ImplementationSummary> summaries = [];
		foreach (INamedTypeSymbol implementation in implementations)
		{
			if (TrySummarize(loaded, implementation, cancellationToken) is not TypeSummary summary)
			{
				continue;
			}

			bool isDirect = false;
			List<TypeSummary>? inheritedFrom = null;
			if (implementation.BaseType is INamedTypeSymbol baseClass)
			{
				AddIfInherited(ref inheritedFrom, baseClass);
			}

			int firstInterface = inheritedFrom?.Count ?? 0;
			ImmutableArray<INamedTypeSymbol> interfaces = implementation.Interfaces;
			for (int i = 0; i < interfaces.Length; i++)
			{
				isDirect = isDirect || IsRequestedInterface(interfaces[i]);
				if (!IsRepeated(interfaces, i))
				{
					AddIfInherited(ref inheritedFrom, interfaces[i]);
				}
			}

			// Roslyn puts the parts of a type in generated files in a different order each time that a solution is loaded, and the
			// interfaces that those parts add along with them.
			inheritedFrom?.Sort(firstInterface, inheritedFrom.Count - firstInterface, s_typeOrder);

			summaries.Add(new ImplementationSummary(summary, isDirect, (IReadOnlyList<TypeSummary>?)inheritedFrom ?? []));
		}

		return summaries;

		void AddIfInherited(ref List<TypeSummary>? inheritedFrom, INamedTypeSymbol baseType)
		{
			foreach (INamedTypeSymbol inherited in baseType.AllInterfaces)
			{
				if (IsRequestedInterface(inherited))
				{
					if (TrySummarize(loaded, baseType, cancellationToken) is TypeSummary summary)
					{
						(inheritedFrom ??= []).Add(summary);
					}

					return;
				}
			}
		}

		// A type can name a generic interface several times with different type arguments, but a summary only describes its
		// definition. Comparing the definitions as symbols keeps interfaces of different projects or files apart.
		static bool IsRepeated(ImmutableArray<INamedTypeSymbol> interfaces, int index)
		{
			INamedTypeSymbol candidate = interfaces[index];
			if (candidate.IsGenericType)
			{
				for (int i = 0; i < index; i++)
				{
					if (SymbolEqualityComparer.Default.Equals(interfaces[i].OriginalDefinition, candidate.OriginalDefinition))
					{
						return true;
					}
				}
			}

			return false;
		}

		// When a project targets another framework than the project it references, Roslyn can give it symbols of its own for
		// the types in that reference. Those are only equal by everything that identifies a type.
		bool IsRequestedInterface(INamedTypeSymbol candidate)
		{
			INamedTypeSymbol definition = candidate.OriginalDefinition;

			return SymbolEqualityComparer.Default.Equals(definition, type)
				|| (definition.Name == type.Name
					&& definition.Arity == type.Arity
					&& definition.GetDocumentationCommentId() == id.DocumentationId
					&& loaded.Solution.GetProject(definition.ContainingAssembly, cancellationToken)?.Id == project.Id
					&& GetFileLocalSource(loaded, definition) == id.SourceFile);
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

		if (outermost.IsFileLocal)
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
		// Roslyn gives each part of a partial member a symbol of its own, and lists only the declaring one as a member. The
		// parts of a partial type share one symbol.
		ISymbol? implementation = symbol switch
		{
			IMethodSymbol method => method.PartialImplementationPart,
			IPropertySymbol property => property.PartialImplementationPart,
			IEventSymbol @event => @event.PartialImplementationPart,
			_ => null,
		};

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
	/// Gets the members that a type declares in source, including those in its extension blocks.
	/// </summary>
	/// <param name="type">The type.</param>
	/// <returns>The members, in the order that the compiler reports them.</returns>
	private static IEnumerable<ISymbol> GetWrittenMembers(INamedTypeSymbol type)
	{
		foreach (ISymbol member in type.GetMembers())
		{
			// Roslyn models an extension block as a nested type. Its members belong in the list, not the block itself.
			if (member is INamedTypeSymbol { TypeKind: TypeKind.Extension } block)
			{
				foreach (ISymbol extension in block.GetMembers())
				{
					if (IsWrittenInSource(extension))
					{
						yield return extension;
					}
				}
			}
			else if (IsWrittenInSource(member))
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
	/// Represents a type whose name matches a search, with what decides its place in the results.
	/// </summary>
	private readonly struct FoundType : IComparable<FoundType>
	{
		private readonly string? _sourceFile;

		/// <summary>
		/// Gets a value that indicates whether the search text is the type's whole name.
		/// </summary>
		/// <value>
		/// <see langword="true"/> if it is, whatever the case of the letters; otherwise, <see langword="false"/>.
		/// </value>
		public bool IsExact { get; }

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
		/// <param name="isExact">Whether the search text is the type's whole name.</param>
		/// <param name="sourceFile">The source file that the type's identity needs, if any.</param>
		public FoundType(ProjectKey project, INamedTypeSymbol type, string name, bool isExact, string? sourceFile)
		{
			_sourceFile = sourceFile;
			this.IsExact = isExact;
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
			int result = other.IsExact.CompareTo(this.IsExact);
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
