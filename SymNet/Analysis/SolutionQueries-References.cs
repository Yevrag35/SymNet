using System.Collections.Concurrent;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Text;

namespace SymNet.Analysis;

public static partial class SolutionQueries
{
	private const string ATTRIBUTE_SUFFIX = "Attribute";
	private const int MAX_TEXT_LENGTH = 200;

	/// <summary>
	/// Finds the places that refer to a type or to one of its members.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The search covers only the compilation that the identity names and the projects that reference it. Another target
	/// framework of the same project has its own types and members, with identities and references of their own.
	/// </para>
	/// <para>
	/// References to a member never include those to a member that it implements or overrides, or that implements or
	/// overrides it. The result lists those members instead. This is the same for every member, whatever it overrides.
	/// </para>
	/// </remarks>
	/// <param name="loaded">The solution to search.</param>
	/// <param name="typeId">The identity of the type, or of the type that declares the member.</param>
	/// <param name="memberId">
	/// The member's documentation comment ID, or <see langword="null"/> to find the references to the type itself.
	/// </param>
	/// <param name="maxResults">The highest number of entries to return in each list of the result.</param>
	/// <param name="includeUnresolved">
	/// <see langword="true"/> to also look for places that use the name without the compiler knowing what it refers to;
	/// otherwise, <see langword="false"/>. It takes extra time, most of all for a name that is used a lot.
	/// </param>
	/// <param name="cancellationToken">The token that cancels the search.</param>
	/// <returns>The references, ordered by project, file, and position.</returns>
	/// <exception cref="AnalysisException">
	/// Thrown when <paramref name="typeId"/> doesn't identify exactly one type, the type doesn't declare the member, or
	/// <paramref name="maxResults"/> is less than one.
	/// </exception>
	public static async Task<ReferencesResult> FindReferencesAsync(
		LoadedSolution loaded,
		TypeIdentity typeId,
		string? memberId,
		int maxResults,
		bool includeUnresolved,
		CancellationToken cancellationToken)
	{
		if (maxResults < 1)
		{
			throw new AnalysisException("The maximum number of results must be at least one.");
		}

		(Project project, INamedTypeSymbol type) = await ResolveTypeAsync(loaded, typeId, cancellationToken);
		ISymbol symbol = memberId is null ? type : ResolveMember(type, memberId);

		// Types have no hierarchy that Roslyn's public search would follow, so both searches treat the symbol alike.
		IEnumerable<ReferencedSymbol> groups = symbol is INamedTypeSymbol
			? await SymbolFinder.FindReferencesAsync(symbol, loaded.Solution, cancellationToken)
			: await RoslynInternals.FindMemberReferencesAsync(symbol, loaded.Solution, cancellationToken);

		// Roslyn treats the target frameworks of a project as one, so the results have to be limited to the right projects.
		HashSet<ProjectId> scope = await GetReferencingProjectsAsync(loaded, project, cancellationToken);
		ReferenceLocation[] references = [.. groups
			.Where(group => IsPartOf(group.Definition, symbol))
			.SelectMany(static group => group.Locations)
			.Where(reference => scope.Contains(reference.Document.Project.Id))
			.OrderBy(static reference => IsUncertain(reference))
			.ThenBy(static reference => reference.IsImplicit)
			.DistinctBy(static reference => (
				reference.Document.Project.Id,
				reference.Location.SourceTree,
				reference.Location.SourceSpan.Start))
			.OrderBy(reference => loaded.GetIdentity(reference.Document.Project).ToString(), StringComparer.Ordinal)
			.ThenBy(static reference => reference.Location.SourceTree!.FilePath, StringComparer.Ordinal)
			.ThenBy(static reference => reference.Location.SourceSpan.Start)];

		List<ReferenceSummary> summaries = [];
		foreach (ReferenceLocation reference in references.Take(maxResults))
		{
			summaries.Add(await SummarizeAsync(loaded, reference, cancellationToken));
		}

		UnresolvedReference[]? unresolved = includeUnresolved
			? await FindUnresolvedAsync(loaded, project, symbol, cancellationToken)
			: null;

		return new ReferencesResult(
			Mention(loaded, symbol, cancellationToken),
			references.Length,
			summaries,
			await GetRelatedMembersAsync(loaded, symbol, cancellationToken),
			unresolved?.Length,
			unresolved?.Take(maxResults).ToArray(),
			loaded.Problems.Count);
	}

	/// <summary>
	/// Finds the places that use a symbol's name without the compiler knowing what it refers to.
	/// </summary>
	/// <remarks>
	/// Compile errors alone don't show these places. In <c>x.Run()</c>, where the type of <c>x</c> is missing, the only
	/// error is where <c>x</c> gets its value. Every project is searched, because one that lost its reference to the
	/// symbol's project is a likely place.
	/// </remarks>
	/// <param name="loaded">The solution to search.</param>
	/// <param name="owner">The project that declares the symbol. Its other target frameworks are skipped.</param>
	/// <param name="symbol">The symbol.</param>
	/// <param name="cancellationToken">The token that cancels the search.</param>
	/// <returns>
	/// The places, ordered by project, file, and position, or <see langword="null"/> if code uses the symbol without a name.
	/// </returns>
	private static async Task<UnresolvedReference[]?> FindUnresolvedAsync(
		LoadedSolution loaded,
		Project owner,
		ISymbol symbol,
		CancellationToken cancellationToken)
	{
		string[] names = GetNames(symbol);
		if (names.Length == 0)
		{
			return null;
		}

		ConcurrentBag<UnresolvedReference> found = [];
		foreach (Project project in loaded.Solution.Projects)
		{
			if (project.Language != LanguageNames.CSharp || (project.Id != owner.Id && project.FilePath == owner.FilePath))
			{
				continue;
			}

			ProjectIdentity identity = loaded.GetIdentity(project);
			IEnumerable<Document> documents = project.Documents
				.Concat(await project.GetSourceGeneratedDocumentsAsync(cancellationToken));

			await Parallel.ForEachAsync(documents, cancellationToken, async (document, token) =>
			{
				SourceText text = await document.GetTextAsync(token);
				string content = text.ToString();
				if (!names.Any(name => content.Contains(name, StringComparison.Ordinal))
					|| await document.GetSyntaxRootAsync(token) is not SyntaxNode root
					|| await document.GetSemanticModelAsync(token) is not SemanticModel model)
				{
					return;
				}

				foreach (SimpleNameSyntax name in root.DescendantTokens(descendIntoTrivia: true)
					.Where(candidate => candidate.IsKind(SyntaxKind.IdentifierToken) && names.Contains(candidate.ValueText))
					.Select(static candidate => candidate.Parent)
					.OfType<SimpleNameSyntax>())
				{
					if (GetUnresolvedReason(model, name, token) is string reason)
					{
						Location location = name.Identifier.GetLocation();
						found.Add(new UnresolvedReference(
							identity,
							Summarize(loaded, location),
							location.GetLineSpan().StartLinePosition.Character + 1,
							GetLine(text, location),
							reason));
					}
				}
			});
		}

		return [.. found
			.OrderBy(static place => place.Project.ToString(), StringComparer.Ordinal)
			.ThenBy(static place => place.Location.File, StringComparer.Ordinal)
			.ThenBy(static place => place.Location.Line)
			.ThenBy(static place => place.Column)];
	}

	/// <summary>
	/// Gets the member that contains a position in source.
	/// </summary>
	/// <param name="model">The semantic model of the source file.</param>
	/// <param name="root">The root of the source file.</param>
	/// <param name="position">The position.</param>
	/// <param name="cancellationToken">The token that cancels the lookup.</param>
	/// <returns>
	/// The member, never a local function, lambda, or accessor; the type if the position isn't in a member; or
	/// <see langword="null"/> if it isn't in a type either.
	/// </returns>
	private static ISymbol? GetContainer(
		SemanticModel model,
		SyntaxNode root,
		int position,
		CancellationToken cancellationToken)
	{
		SyntaxNode? node = root.FindToken(position, findInsideTrivia: true).Parent;
		while (node is not null)
		{
			// A field's type comes before its name, so the name's own node doesn't contain it.
			ISymbol? declared = model.GetDeclaredSymbol(
				node is BaseFieldDeclarationSyntax { Declaration.Variables: [VariableDeclaratorSyntax only] } ? only : node,
				cancellationToken);

			switch (declared)
			{
				case IMethodSymbol { AssociatedSymbol: ISymbol associated }:
					return associated;
				case IMethodSymbol { MethodKind: MethodKind.LocalFunction or MethodKind.AnonymousFunction }:
				case INamedTypeSymbol { TypeKind: TypeKind.Extension }:
					break;
				case IMethodSymbol or IPropertySymbol or IEventSymbol or IFieldSymbol:
					// The compiler adds the method that contains top-level statements.
					return declared.IsImplicitlyDeclared ? declared.ContainingType : declared;
				case INamedTypeSymbol:
					return declared;
			}

			// A documentation comment is a tree of its own, attached to the first token of what it documents.
			node = node.Parent ?? (node as IStructuredTriviaSyntax)?.ParentTrivia.Token.Parent;
		}

		return null;
	}

	/// <summary>
	/// Gets the interface members that a member implements for its own type.
	/// </summary>
	/// <param name="member">The member.</param>
	/// <returns>The interface members, or an empty sequence if there are none.</returns>
	private static IEnumerable<ISymbol> GetImplementedInterfaceMembers(ISymbol member)
	{
		INamedTypeSymbol type = member.ContainingType;

		return type.AllInterfaces
			.SelectMany(static implemented => implemented.GetMembers())
			.Where(candidate => SymbolEqualityComparer.Default.Equals(
				type.FindImplementationForInterfaceMember(candidate),
				member));
	}

	/// <summary>
	/// Gets the line of source that a location starts on.
	/// </summary>
	/// <param name="text">The source file's text.</param>
	/// <param name="location">The location.</param>
	/// <returns>The line without its indentation, shortened if it is very long.</returns>
	private static string GetLine(SourceText text, Location location)
	{
		string line = text.Lines.GetLineFromPosition(location.SourceSpan.Start).ToString().Trim();

		return line.Length > MAX_TEXT_LENGTH ? $"{line.AsSpan(0, MAX_TEXT_LENGTH)}..." : line;
	}

	/// <summary>
	/// Gets the names that code can use to refer to a symbol.
	/// </summary>
	/// <param name="symbol">The symbol.</param>
	/// <returns>The names, or an empty array if code uses the symbol without a name, such as an operator.</returns>
	private static string[] GetNames(ISymbol symbol)
	{
		return symbol switch
		{
			INamedTypeSymbol type when type.Name.EndsWith(ATTRIBUTE_SUFFIX, StringComparison.Ordinal) =>
				[type.Name, type.Name[..^ATTRIBUTE_SUFFIX.Length]],
			IMethodSymbol { MethodKind: MethodKind.Constructor } => GetNames(symbol.ContainingType),
			IMethodSymbol { MethodKind: not (MethodKind.Ordinary or MethodKind.ExplicitInterfaceImplementation) } => [],
			IPropertySymbol { IsIndexer: true } => [],
			// The name of an explicit implementation starts with the interface.
			_ => [symbol.Name[(symbol.Name.LastIndexOf('.') + 1)..]],
		};
	}

	/// <summary>
	/// Gets the projects that can refer to what another project declares.
	/// </summary>
	/// <param name="loaded">The solution that contains the projects.</param>
	/// <param name="owner">The project with the declarations.</param>
	/// <param name="cancellationToken">The token that cancels the lookup.</param>
	/// <returns>The project itself, and each project that is compiled against it.</returns>
	private static async Task<HashSet<ProjectId>> GetReferencingProjectsAsync(
		LoadedSolution loaded,
		Project owner,
		CancellationToken cancellationToken)
	{
		HashSet<ProjectId> projects = [owner.Id];
		foreach (Project project in loaded.Solution.Projects)
		{
			Compilation? compilation = await project.GetCompilationAsync(cancellationToken);
			if (compilation?.SourceModule.ReferencedAssemblySymbols
				.Any(assembly => loaded.Solution.GetProject(assembly, cancellationToken)?.Id == owner.Id) is true)
			{
				_ = projects.Add(project.Id);
			}
		}

		return projects;
	}

	/// <summary>
	/// Gets the members that are connected to a member through inheritance.
	/// </summary>
	/// <param name="loaded">The solution that contains the member.</param>
	/// <param name="symbol">The member. A type or a field has no related members.</param>
	/// <param name="cancellationToken">The token that cancels the lookup.</param>
	/// <returns>The members that this one implements or overrides, followed by those that implement or override it.</returns>
	private static async Task<IReadOnlyList<RelatedMember>> GetRelatedMembersAsync(
		LoadedSolution loaded,
		ISymbol symbol,
		CancellationToken cancellationToken)
	{
		if (symbol is not (IMethodSymbol or IPropertySymbol or IEventSymbol))
		{
			return [];
		}

		Solution solution = loaded.Solution;
		List<(string Relation, ISymbol Member)> related = [];
		for (ISymbol? current = symbol; current is not null; current = GetOverriddenMember(current))
		{
			if (!ReferenceEquals(current, symbol))
			{
				related.Add(("Overrides", current));
			}

			// Roslyn also finds an interface that only a derived type names. For a member from outside the solution, it would
			// go through every type in .NET to do that.
			IEnumerable<ISymbol> interfaceMembers = current.Locations.Any(static location => location.IsInSource)
				? await SymbolFinder.FindImplementedInterfaceMembersAsync(current, solution, cancellationToken: cancellationToken)
				: GetImplementedInterfaceMembers(current);
			related.AddRange(interfaceMembers.Select(static member => ("Implements", member)));
		}

		ISymbol[] implementations = [.. await SymbolFinder.FindImplementationsAsync(
			symbol,
			solution,
			cancellationToken: cancellationToken)];
		List<ISymbol> overrides = [];
		foreach (ISymbol overridable in implementations.Prepend(symbol))
		{
			overrides.AddRange(await SymbolFinder.FindOverridesAsync(
				overridable,
				solution,
				cancellationToken: cancellationToken));
		}

		// The nearest members come first above the member. There is no such order below it, where many can be equally near.
		related.AddRange(InOrder("ImplementedBy", implementations));
		related.AddRange(InOrder("OverriddenBy", overrides));

		return [.. related
			.Select(entry => new RelatedMember(entry.Relation, Mention(loaded, entry.Member, cancellationToken)))
			.Distinct()];

		static IEnumerable<(string Relation, ISymbol Member)> InOrder(string relation, IEnumerable<ISymbol> members)
		{
			return members
				.OrderBy(static member => member.ToDisplayString(), StringComparer.Ordinal)
				.Select(member => (relation, member));
		}
	}

	/// <summary>
	/// Gets the member that another member overrides.
	/// </summary>
	/// <param name="member">The member.</param>
	/// <returns>The overridden member, or <see langword="null"/> if there is none.</returns>
	private static ISymbol? GetOverriddenMember(ISymbol member)
	{
		return member switch
		{
			IMethodSymbol method => method.OverriddenMethod,
			IPropertySymbol property => property.OverriddenProperty,
			IEventSymbol @event => @event.OverriddenEvent,
			_ => null,
		};
	}

	/// <summary>
	/// Gets the reason that the compiler doesn't know what a name refers to.
	/// </summary>
	/// <param name="model">The semantic model of the source file.</param>
	/// <param name="name">The name.</param>
	/// <param name="cancellationToken">The token that cancels the lookup.</param>
	/// <returns>
	/// The reason, or <see langword="null"/> if the compiler does know, has candidates for it, or doesn't treat it as a
	/// reference.
	/// </returns>
	private static string? GetUnresolvedReason(
		SemanticModel model,
		SimpleNameSyntax name,
		CancellationToken cancellationToken)
	{
		SymbolInfo info = model.GetSymbolInfo(name, cancellationToken);
		if (info.Symbol is not null)
		{
			return null;
		}

		return info.CandidateReason switch
		{
			CandidateReason.LateBound => "Dynamic",
			// Neither the name that a using directive gives an alias nor a symbol in an #if directive refers to anything.
			CandidateReason.None when name.Parent is not NameEqualsSyntax { Parent: UsingDirectiveSyntax }
				&& name.FirstAncestorOrSelf<DirectiveTriviaSyntax>() is null => "NotFound",
			_ => null,
		};
	}

	/// <summary>
	/// Determines whether a reference to one symbol counts as a reference to another.
	/// </summary>
	/// <param name="definition">The symbol that Roslyn found references to.</param>
	/// <param name="requested">The symbol that was asked about.</param>
	/// <returns>
	/// <see langword="true"/> if both are the same symbol, or the first is a constructor of the requested type, an accessor
	/// of the requested property or event, the other part of the requested partial method, or the static form of the
	/// requested extension method; otherwise, <see langword="false"/>.
	/// </returns>
	private static bool IsPartOf(ISymbol definition, ISymbol requested)
	{
		return IsRequested(definition) || (definition is IMethodSymbol method
			&& ((method.MethodKind == MethodKind.Constructor && IsRequested(method.ContainingType))
				|| IsRequested(method.AssociatedSymbol)
				|| IsRequested(method.PartialDefinitionPart)
				|| SymbolEqualityComparer.Default.Equals((requested as IMethodSymbol)?.AssociatedExtensionImplementation, method)));

		bool IsRequested(ISymbol? symbol)
		{
			return SymbolEqualityComparer.Default.Equals(symbol, requested);
		}
	}

	/// <summary>
	/// Determines whether a reference might be to something else.
	/// </summary>
	/// <param name="reference">The reference.</param>
	/// <returns>
	/// <see langword="true"/> if the code has an error that keeps the compiler from choosing; otherwise,
	/// <see langword="false"/>.
	/// </returns>
	private static bool IsUncertain(ReferenceLocation reference)
	{
		// The compiler doesn't choose in nameof(Run) either, but that code is correct: it refers to every overload.
		return reference.IsCandidateLocation && reference.CandidateReason != CandidateReason.MemberGroup;
	}

	/// <summary>
	/// Creates the short description of a symbol that another result mentions.
	/// </summary>
	/// <param name="loaded">The solution that mentions the symbol.</param>
	/// <param name="symbol">The type or the member.</param>
	/// <param name="cancellationToken">The token that cancels finding the project that declares the symbol.</param>
	/// <returns>The description.</returns>
	private static SymbolSummary Mention(LoadedSolution loaded, ISymbol symbol, CancellationToken cancellationToken)
	{
		symbol = symbol.OriginalDefinition;
		if (symbol is INamedTypeSymbol type)
		{
			return new SymbolSummary(
				type.ToDisplayString(s_typeFormat),
				TrySummarize(loaded, type, cancellationToken)?.Id,
				MemberId: null);
		}

		// The other tools know a member of an extension block by the class around the block.
		INamedTypeSymbol owner = symbol.ContainingType is { TypeKind: TypeKind.Extension } block
			? block.ContainingType
			: symbol.ContainingType;
		TypeIdentity? ownerId = TrySummarize(loaded, owner, cancellationToken)?.Id;

		return new SymbolSummary(
			symbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat),
			ownerId,
			ownerId is null ? null : symbol.GetDocumentationCommentId());
	}

	/// <summary>
	/// Finds the member that an ID refers to.
	/// </summary>
	/// <param name="type">The type that declares the member.</param>
	/// <param name="memberId">The member's documentation comment ID.</param>
	/// <returns>The member.</returns>
	/// <exception cref="AnalysisException">Thrown when the type doesn't declare exactly one member with the ID.</exception>
	private static ISymbol ResolveMember(INamedTypeSymbol type, string memberId)
	{
		ISymbol[] matches = [.. GetWrittenMembers(type).Where(member => member.GetDocumentationCommentId() == memberId)];

		return matches.Length switch
		{
			1 => matches[0],
			0 => throw new AnalysisException(
				$"'{type.ToDisplayString(s_typeFormat)}' doesn't declare a member with the ID '{memberId}'. A member that it "
					+ "inherits belongs to the type that declares it."),
			_ => throw new AnalysisException(
				$"'{type.ToDisplayString(s_typeFormat)}' declares {matches.Length} members with the ID '{memberId}', so its source "
					+ "has a compile error."),
		};
	}

	/// <summary>
	/// Creates the summary of a reference.
	/// </summary>
	/// <param name="loaded">The solution that contains the reference.</param>
	/// <param name="reference">The reference.</param>
	/// <param name="cancellationToken">The token that cancels the lookup of what surrounds the reference.</param>
	/// <returns>The summary.</returns>
	private static async Task<ReferenceSummary> SummarizeAsync(
		LoadedSolution loaded,
		ReferenceLocation reference,
		CancellationToken cancellationToken)
	{
		Document document = reference.Document;
		SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken);
		SemanticModel? model = await document.GetSemanticModelAsync(cancellationToken);
		ISymbol? container = root is null || model is null
			? null
			: GetContainer(model, root, reference.Location.SourceSpan.Start, cancellationToken);

		return new ReferenceSummary(
			loaded.GetIdentity(document.Project),
			Summarize(loaded, reference.Location),
			reference.Location.GetLineSpan().StartLinePosition.Character + 1,
			GetLine(await document.GetTextAsync(cancellationToken), reference.Location),
			container is null ? null : Mention(loaded, container, cancellationToken),
			reference.IsImplicit,
			IsUncertain(reference));
	}
}
