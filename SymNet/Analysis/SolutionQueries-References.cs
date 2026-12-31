using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Text;

namespace SymNet.Analysis;

public static partial class SolutionQueries
{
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
	/// <param name="symbolId">The identity of the type or the member.</param>
	/// <param name="maxResults">
	/// The highest number of references to return. The same limit applies to the unresolved uses.
	/// </param>
	/// <param name="includeUnresolved">
	/// <see langword="true"/> to also look for places that use the name without the compiler knowing what it refers to;
	/// otherwise, <see langword="false"/>. It takes extra time, most of all for a name that is used a lot.
	/// </param>
	/// <param name="cancellationToken">The token that cancels the search.</param>
	/// <returns>The references, grouped by project, file, and the member that contains them.</returns>
	/// <exception cref="AnalysisException">
	/// Thrown when <paramref name="symbolId"/> doesn't identify exactly one type or member, or
	/// <paramref name="maxResults"/> is less than one.
	/// </exception>
	public static Task<ReferencesResult> FindReferencesAsync(
		LoadedSolution loaded,
		SymbolIdentity symbolId,
		int maxResults,
		bool includeUnresolved,
		CancellationToken cancellationToken)
	{
		return FindReferencesAsync(
			loaded,
			RoslynInternals.Default,
			symbolId,
			maxResults,
			includeUnresolved,
			cancellationToken);
	}

	/// <summary>
	/// Finds the places that refer to a type or to one of its members, with specific access to the internals of Roslyn.
	/// </summary>
	/// <remarks>
	/// Tests use this to search as if Roslyn no longer had one of the internals.
	/// </remarks>
	/// <param name="loaded">The solution to search.</param>
	/// <param name="internals">The access to the internals of Roslyn.</param>
	/// <param name="symbolId">The identity of the type or the member.</param>
	/// <param name="maxResults">
	/// The highest number of references to return. The same limit applies to the unresolved uses.
	/// </param>
	/// <param name="includeUnresolved">
	/// <see langword="true"/> to also look for places that use the name without the compiler knowing what it refers to;
	/// otherwise, <see langword="false"/>.
	/// </param>
	/// <param name="cancellationToken">The token that cancels the search.</param>
	/// <returns>The references, grouped by project, file, and the member that contains them.</returns>
	/// <exception cref="AnalysisException">
	/// Thrown when <paramref name="symbolId"/> doesn't identify exactly one type or member, or
	/// <paramref name="maxResults"/> is less than one.
	/// </exception>
	internal static async Task<ReferencesResult> FindReferencesAsync(
		LoadedSolution loaded,
		RoslynInternals internals,
		SymbolIdentity symbolId,
		int maxResults,
		bool includeUnresolved,
		CancellationToken cancellationToken)
	{
		if (maxResults < 1)
		{
			throw new AnalysisException("The maximum number of results must be at least one.");
		}

		(Project project, ISymbol symbol) = await ResolveSymbolAsync(loaded, symbolId, cancellationToken).ConfigureAwait(false);

		HashSet<string> limitations = [];

		// Types have no hierarchy that Roslyn's public search would follow, so both searches treat the symbol alike.
		ImmutableArray<ReferencedSymbol> groups = symbol is INamedTypeSymbol
			? (await SymbolFinder.FindReferencesAsync(symbol, loaded.Solution, cancellationToken).ConfigureAwait(false)).ToImmutableArray()
			: await internals.FindMemberReferencesAsync(symbol, loaded.Solution, limitations, cancellationToken).ConfigureAwait(false);

		(int total, ReadOnlyMemory<FoundReference> references) = await CollectAsync(
			loaded,
			project,
			symbol,
			groups,
			maxResults,
			cancellationToken).ConfigureAwait(false);

		(int Total, IReadOnlyList<UnresolvedFile> Files)? unresolved = includeUnresolved
			? await FindUnresolvedAsync(loaded, project, symbol, groups, maxResults, cancellationToken).ConfigureAwait(false)
			: null;

		IReadOnlyList<ProjectReferences> projects = await DescribeAsync(
			loaded,
			internals,
			symbol,
			references,
			limitations,
			cancellationToken).ConfigureAwait(false);

		return new ReferencesResult(
			new SymbolIdentity(loaded.GetIdentity(project), symbol.GetDocumentationCommentId()!, GetFileLocalSource(loaded, symbol)),
			total,
			projects,
			await GetRelatedMembersAsync(loaded, symbol, cancellationToken).ConfigureAwait(false),
			unresolved?.Total,
			unresolved?.Files,
			loaded.Problems.Count,
			limitations.Count == 0 ? null : [.. limitations]);
	}

	/// <summary>
	/// Adds members to a list in the order of their display names.
	/// </summary>
	/// <param name="related">The list to add to.</param>
	/// <param name="relation">How the members are connected to the member that was asked about.</param>
	/// <param name="members">The members. Those with the same display name stay in this order.</param>
	private static void AddInOrder(List<(string Relation, ISymbol Member)> related, string relation, List<ISymbol> members)
	{
		if (members.Count < 2)
		{
			foreach (ISymbol member in members)
			{
				related.Add((relation, member));
			}

			return;
		}

		(string Name, int Index)[] order = new (string Name, int Index)[members.Count];
		for (int i = 0; i < order.Length; i++)
		{
			order[i] = (members[i].ToDisplayString(), i);
		}

		Array.Sort(order, static (x, y) =>
		{
			int result = string.CompareOrdinal(x.Name, y.Name);

			return result != 0 ? result : x.Index.CompareTo(y.Index);
		});

		foreach ((_, int index) in order)
		{
			related.Add((relation, members[index]));
		}
	}

	/// <summary>
	/// Collects the references to a symbol from everything that Roslyn found.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Everything that is the same for a whole file, such as the project and the path, is looked up once for each file.
	/// </para>
	/// <para>
	/// Roslyn searches many documents at the same time, so references in different ones are mixed together. Grouping them
	/// would take memory for each reference. Instead, this goes through them twice: once to find the files and to count,
	/// and once to pick the ones to return, which depends on the order of the files.
	/// </para>
	/// </remarks>
	/// <param name="loaded">The solution that contains the references.</param>
	/// <param name="owner">The project that declares the symbol.</param>
	/// <param name="symbol">The type or the member.</param>
	/// <param name="groups">What Roslyn found, which can include references to other symbols.</param>
	/// <param name="maxResults">The highest number of references to return.</param>
	/// <param name="cancellationToken">The token that cancels the lookup of the projects.</param>
	/// <returns>
	/// The number of references in the projects that can refer to the symbol, and the first of them, ordered by project,
	/// file, and position. No two of them are at the same place. If Roslyn found several there, the one that is certain and
	/// explicit is kept.
	/// </returns>
	private static async Task<(int Total, ReadOnlyMemory<FoundReference> References)> CollectAsync(
		LoadedSolution loaded,
		Project owner,
		ISymbol symbol,
		ImmutableArray<ReferencedSymbol> groups,
		int maxResults,
		CancellationToken cancellationToken)
	{
		List<(int Group, ImmutableArray<ReferenceLocation> Locations)> matches = [];
		for (int group = 0; group < groups.Length; group++)
		{
			if (IsPartOf(groups[group].Definition, symbol))
			{
				// This doesn't copy anything, because the locations already are an immutable array.
				matches.Add((group, groups[group].Locations.ToImmutableArray()));
			}
		}

		// Only positions in a later array can be out of order, so starting with the longest one leaves the fewest to remember.
		matches.Sort(static (x, y) => y.Locations.Length.CompareTo(x.Locations.Length));

		List<ReferencedFile> files = [];
		Dictionary<DocumentId, ReferencedFile?> filesById = [];
		Dictionary<ProjectId, ProjectKey?> projects = [];
		Document? document = null;
		ReferencedFile? file = null;
		foreach ((_, ImmutableArray<ReferenceLocation> locations) in matches)
		{
			for (int i = 0; i < locations.Length; i++)
			{
				Document current = locations.ItemRef(i).Document;
				if (current != document)
				{
					document = current;
					if (!filesById.TryGetValue(current.Id, out file))
					{
						// Roslyn treats the target frameworks of a project as one, so some projects have to be left out.
						if (!projects.TryGetValue(current.Project.Id, out ProjectKey? key))
						{
							key = await FindAssemblyAsync(loaded, current.Project, owner, cancellationToken).ConfigureAwait(false) is null
								? null
								: new ProjectKey(loaded.GetIdentity(current.Project));
							projects.Add(current.Project.Id, key);
						}

						if (key is not null)
						{
							file = new ReferencedFile(current, key, locations.ItemRef(i).Location.SourceTree!.FilePath);
							files.Add(file);
						}

						filesById.Add(current.Id, file);
					}
				}

				file?.AddPosition(locations.ItemRef(i).Location.SourceSpan.Start);
			}
		}

		return files.Count == 0 ? default : SelectFirst(matches, files, filesById, maxResults);
	}

	/// <summary>
	/// Describes references, and groups them by project, file, and the member that contains them.
	/// </summary>
	/// <param name="loaded">The solution that contains the references.</param>
	/// <param name="internals">The access to the internals of Roslyn.</param>
	/// <param name="symbol">The type or the member that they refer to.</param>
	/// <param name="references">The references, in the order to return them in.</param>
	/// <param name="limitations">The set to add a description to if there is no way to know the usage of one.</param>
	/// <param name="cancellationToken">The token that cancels the lookup of what surrounds each reference.</param>
	/// <returns>The references, with everything that several of them share only stated once.</returns>
	private static async Task<IReadOnlyList<ProjectReferences>> DescribeAsync(
		LoadedSolution loaded,
		RoslynInternals internals,
		ISymbol symbol,
		ReadOnlyMemory<FoundReference> references,
		ISet<string> limitations,
		CancellationToken cancellationToken)
	{
		if (references.IsEmpty)
		{
			return [];
		}

		List<ProjectReferences> projects = [];
		List<FileReferences> projectFiles = [];
		Dictionary<(ProjectIdentity Project, string File, bool IsSourceGenerated), List<ContainerReferences>> files = [];
		Dictionary<(List<ContainerReferences> File, ISymbol? Container), List<ReferenceSummary>> containers = [];
		for (int start = 0, end; start < references.Length; start = end)
		{
			ReferencedFile file = references.Span[start].File;
			end = start + 1;
			while (end < references.Length && references.Span[end].File == file)
			{
				end++;
			}

			if (projects.Count == 0 || projects[^1].Project != file.Project.Identity)
			{
				projectFiles = [];
				projects.Add(new ProjectReferences(file.Project.Identity, projectFiles));
			}

			// A project can list the same file twice, which gives it two documents.
			string path = loaded.GetRelativePath(file.Path);
			bool isSourceGenerated = file.Document is SourceGeneratedDocument;
			if (!files.TryGetValue((file.Project.Identity, path, isSourceGenerated), out List<ContainerReferences>? fileContainers))
			{
				fileContainers = [];
				files.Add((file.Project.Identity, path, isSourceGenerated), fileContainers);
				projectFiles.Add(new FileReferences(path, isSourceGenerated, fileContainers));
			}

			// Roslyn can only find a reference in a document that has both of these.
			SyntaxNode root = (await file.Document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false))!;
			SemanticModel model = (await file.Document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false))!;
			SourceText text = await file.Document.GetTextAsync(cancellationToken).ConfigureAwait(false);
			foreach (ref readonly FoundReference reference in references.Span[start..end])
			{
				SyntaxNode? node = root.FindToken(reference.Start, findInsideTrivia: true).Parent;
				ISymbol? container = GetContainer(model, node, cancellationToken);
				ref List<ReferenceSummary>? summaries = ref CollectionsMarshal.GetValueRefOrAddDefault(
					containers,
					(fileContainers, container),
					out _);
				if (summaries is null)
				{
					summaries = [];
					fileContainers.Add(new ContainerReferences(
						container?.GetDocumentationCommentId(),
						container is null ? null : GetFileLocalSource(loaded, container),
						summaries));
				}

				TextLine line = text.Lines.GetLineFromPosition(reference.Start);
				summaries.Add(new ReferenceSummary(
					line.LineNumber + 1,
					reference.Start - line.Start + 1,
					UsageClassifier.GetUsage(internals, symbol, reference.Location, node, model, limitations, cancellationToken),
					GetLine(text, line),
					reference.Location.IsImplicit,
					IsUncertain(reference.Location)));
			}
		}

		return projects;
	}

	/// <summary>
	/// Finds the assembly of one project in the compilation of another.
	/// </summary>
	/// <param name="loaded">The solution that contains the projects.</param>
	/// <param name="project">The project whose code might refer to the assembly.</param>
	/// <param name="owner">The project that the assembly is built from.</param>
	/// <param name="cancellationToken">The token that cancels the lookup.</param>
	/// <returns>
	/// The assembly, as the code of <paramref name="project"/> sees it, or <see langword="null"/> if the project isn't
	/// compiled against it. If both are the same project, it is that project's own assembly.
	/// </returns>
	private static async Task<IAssemblySymbol?> FindAssemblyAsync(
		LoadedSolution loaded,
		Project project,
		Project owner,
		CancellationToken cancellationToken)
	{
		Compilation? compilation = await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false);
		if (compilation is null || project.Id == owner.Id)
		{
			return compilation?.Assembly;
		}

		foreach (IAssemblySymbol assembly in compilation.SourceModule.ReferencedAssemblySymbols)
		{
			// Names can repeat, so only Roslyn knows where an assembly comes from. The name saves asking about all of .NET.
			if (assembly.Name == owner.AssemblyName
				&& loaded.Solution.GetProject(assembly, cancellationToken)?.Id == owner.Id)
			{
				return assembly;
			}
		}

		return null;
	}

	/// <summary>
	/// Gets the member that contains a node.
	/// </summary>
	/// <param name="model">The semantic model of the source file.</param>
	/// <param name="node">The node.</param>
	/// <param name="cancellationToken">The token that cancels the lookup.</param>
	/// <returns>
	/// The member, never a local function, lambda, or accessor; the type if the node isn't in a member; or
	/// <see langword="null"/> if it isn't in a type either.
	/// </returns>
	private static ISymbol? GetContainer(SemanticModel model, SyntaxNode? node, CancellationToken cancellationToken)
	{
		while (node is not null)
		{
			// Other nodes can declare something too, but not a type or a member. For a local variable, asking would make the
			// compiler analyze the code around it.
			ISymbol? declared = node switch
			{
				// A field's type comes before its name, so the name's own node doesn't contain it.
				BaseFieldDeclarationSyntax { Declaration.Variables: [VariableDeclaratorSyntax only] } =>
					model.GetDeclaredSymbol(only, cancellationToken),
				AccessorDeclarationSyntax or CompilationUnitSyntax or MemberDeclarationSyntax
					or VariableDeclaratorSyntax { Parent.Parent: BaseFieldDeclarationSyntax } =>
					model.GetDeclaredSymbol(node, cancellationToken),
				_ => null,
			};

			switch (declared)
			{
				case IMethodSymbol { AssociatedSymbol: ISymbol associated }:
					return associated;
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
	/// Gets a line of source.
	/// </summary>
	/// <param name="text">The source file's text.</param>
	/// <param name="line">The line.</param>
	/// <returns>The line without its indentation, shortened if it is very long.</returns>
	private static string GetLine(SourceText text, TextLine line)
	{
		int start = line.Start;
		int end = line.End;
		while (start < end && char.IsWhiteSpace(text[start]))
		{
			start++;
		}

		while (start < end && char.IsWhiteSpace(text[end - 1]))
		{
			end--;
		}

		return end - start > MAX_TEXT_LENGTH
			? $"{text.ToString(new TextSpan(start, MAX_TEXT_LENGTH))}..."
			: text.ToString(TextSpan.FromBounds(start, end));
	}

	/// <summary>
	/// Gets the members that are connected to a member through inheritance.
	/// </summary>
	/// <param name="loaded">The solution that contains the member.</param>
	/// <param name="symbol">The member.</param>
	/// <param name="cancellationToken">The token that cancels the lookup.</param>
	/// <returns>
	/// The members that this one implements or overrides, followed by those that implement or override it, or
	/// <see langword="null"/> for a type or a field.
	/// </returns>
	private static async Task<IReadOnlyList<RelatedMembers>?> GetRelatedMembersAsync(
		LoadedSolution loaded,
		ISymbol symbol,
		CancellationToken cancellationToken)
	{
		if (symbol is not (IMethodSymbol or IPropertySymbol or IEventSymbol))
		{
			return null;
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
			IEnumerable<ISymbol> interfaceMembers = IsInSource(current)
				? await SymbolFinder.FindImplementedInterfaceMembersAsync(
					current,
					solution,
					cancellationToken: cancellationToken).ConfigureAwait(false)
				: GetImplementedInterfaceMembers(current);
			foreach (ISymbol member in interfaceMembers)
			{
				related.Add(("Implements", member));
			}
		}

		List<ISymbol> implementations = [.. await SymbolFinder.FindImplementationsAsync(
			symbol,
			solution,
			cancellationToken: cancellationToken).ConfigureAwait(false)];
		List<ISymbol> overrides = [.. await SymbolFinder.FindOverridesAsync(
			symbol,
			solution,
			cancellationToken: cancellationToken).ConfigureAwait(false)];
		foreach (ISymbol implementation in implementations)
		{
			overrides.AddRange(await SymbolFinder.FindOverridesAsync(
				implementation,
				solution,
				cancellationToken: cancellationToken).ConfigureAwait(false));
		}

		// The nearest members come first above the member. There is no such order below it, where many can be equally near.
		AddInOrder(related, "ImplementedBy", implementations);
		AddInOrder(related, "OverriddenBy", overrides);

		return Group(loaded, related, cancellationToken);
	}

	/// <summary>
	/// Gets the interface members that a member implements for its own type.
	/// </summary>
	/// <param name="member">The member.</param>
	/// <returns>The interface members, or an empty list if there are none.</returns>
	private static List<ISymbol> GetImplementedInterfaceMembers(ISymbol member)
	{
		INamedTypeSymbol type = member.ContainingType;
		List<ISymbol> implemented = [];
		foreach (INamedTypeSymbol candidateType in type.AllInterfaces)
		{
			foreach (ISymbol candidate in candidateType.GetMembers())
			{
				if (candidate.Kind == member.Kind
					&& SymbolEqualityComparer.Default.Equals(type.FindImplementationForInterfaceMember(candidate), member))
				{
					implemented.Add(candidate);
				}
			}
		}

		return implemented;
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
	/// Groups members by their relation, the project that declares them, and the source file that their identity needs.
	/// </summary>
	/// <param name="loaded">The solution that contains the members.</param>
	/// <param name="related">The members, in the order to return them in. Repeated ones are left out.</param>
	/// <param name="cancellationToken">The token that cancels finding the projects.</param>
	/// <returns>The groups, in the order of the first member of each.</returns>
	private static IReadOnlyList<RelatedMembers> Group(
		LoadedSolution loaded,
		List<(string Relation, ISymbol Member)> related,
		CancellationToken cancellationToken)
	{
		if (related.Count == 0)
		{
			return [];
		}

		List<RelatedMembers> groups = [];
		Dictionary<(string Relation, ProjectIdentity? Project, string? SourceFile), List<string>> idsByGroup = [];
		HashSet<(List<string> Group, string DocumentationId)> added = [];
		foreach ((string relation, ISymbol member) in related)
		{
			ProjectIdentity? project = loaded.Solution.GetProject(member.ContainingAssembly, cancellationToken) is Project declaring
				? loaded.GetIdentity(declaring)
				: null;
			string? sourceFile = GetFileLocalSource(loaded, member);
			if (!idsByGroup.TryGetValue((relation, project, sourceFile), out List<string>? ids))
			{
				ids = [];
				idsByGroup.Add((relation, project, sourceFile), ids);
				groups.Add(new RelatedMembers(relation, project, sourceFile, ids));
			}

			string documentationId = member.OriginalDefinition.GetDocumentationCommentId()!;
			if (added.Add((ids, documentationId)))
			{
				ids.Add(documentationId);
			}
		}

		return groups;
	}

	/// <summary>
	/// Determines whether a symbol is declared in the source of the solution.
	/// </summary>
	/// <param name="symbol">The symbol.</param>
	/// <returns>
	/// <see langword="true"/> if at least one of its locations is in source; otherwise, <see langword="false"/>.
	/// </returns>
	private static bool IsInSource(ISymbol symbol)
	{
		foreach (Location location in symbol.Locations)
		{
			if (location.IsInSource)
			{
				return true;
			}
		}

		return false;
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
	private static bool IsUncertain(in ReferenceLocation reference)
	{
		// The compiler doesn't choose in nameof(Run) either, but that code is correct: it refers to every overload.
		return reference.IsCandidateLocation && reference.CandidateReason != CandidateReason.MemberGroup;
	}

	/// <summary>
	/// Selects the references to return, and finishes counting all of them.
	/// </summary>
	/// <remarks>
	/// The buffer has room for twice as many references as there are to return. Each time it is full, only the ones that
	/// still can be returned stay. After that, most of the other references are skipped without being stored at all.
	/// </remarks>
	/// <param name="matches">
	/// The locations of the references, in the same order as in the first pass, and the number of the group that each array
	/// belongs to.
	/// </param>
	/// <param name="files">The files that contain them, which are put in order.</param>
	/// <param name="filesById">The same files by document, with <see langword="null"/> for one to leave out.</param>
	/// <param name="maxResults">The highest number of references to return.</param>
	/// <returns>The number of references at different places, and the first of them in order.</returns>
	private static (int Total, ReadOnlyMemory<FoundReference> References) SelectFirst(
		List<(int Group, ImmutableArray<ReferenceLocation> Locations)> matches,
		List<ReferencedFile> files,
		Dictionary<DocumentId, ReferencedFile?> filesById,
		int maxResults)
	{
		SetOrder(files);

		long found = 0;
		foreach ((_, ImmutableArray<ReferenceLocation> locations) in matches)
		{
			found += locations.Length;
		}

		int positions = 0;
		foreach (ReferencedFile each in files)
		{
			each.AddOutOfOrderPositions();
			positions += each.Count;
		}

		int limit = Math.Min(positions, maxResults);
		FoundReference[] first = new FoundReference[Math.Min(found, 2L * limit)];
		int count = 0;
		bool isFull = false;
		Document? document = null;
		ReferencedFile? file = null;
		foreach ((int group, ImmutableArray<ReferenceLocation> locations) in matches)
		{
			for (int i = 0; i < locations.Length; i++)
			{
				ref readonly ReferenceLocation location = ref locations.ItemRef(i);
				if (location.Document != document)
				{
					document = location.Document;
					file = filesById[document.Id];
				}

				if (file is null)
				{
					continue;
				}

				if (file.HasOutOfOrderPositions)
				{
					file.RemoveRepetition(location.Location.SourceSpan.Start);
				}

				// This is the usual case for a popular symbol, and it doesn't need anything from the reference itself.
				if (isFull && file.Order > first[limit - 1].File.Order)
				{
					continue;
				}

				FoundReference reference = new(file, locations, group, i);
				if (isFull && reference.CompareTo(first[limit - 1]) > 0)
				{
					continue;
				}

				if (count == first.Length)
				{
					count = Math.Min(SortAndDeduplicate(first), limit);
					isFull = count == limit;
				}

				first[count++] = reference;
			}
		}

		int total = 0;
		foreach (ReferencedFile each in files)
		{
			total += each.Count;
		}

		return (total, first.AsMemory(0, Math.Min(SortAndDeduplicate(first.AsSpan(0, count)), limit)));
	}

	/// <summary>
	/// Puts files in the order of the results.
	/// </summary>
	/// <param name="files">The files, which are sorted in place.</param>
	private static void SetOrder(List<ReferencedFile> files)
	{
		files.Sort(static (x, y) => x.CompareTo(y));
		for (int i = 1; i < files.Count; i++)
		{
			// Files at the same path share a place in the order, so that their references are sorted together.
			files[i].Order = files[i].CompareTo(files[i - 1]) == 0 ? files[i - 1].Order : i;
		}
	}

	/// <summary>
	/// Sorts references by project, file, and position, and moves one for each place to the front.
	/// </summary>
	/// <param name="references">The references, which are changed in place.</param>
	/// <returns>The number of references to keep. Those after them are repetitions.</returns>
	private static int SortAndDeduplicate(Span<FoundReference> references)
	{
		references.Sort();

		int kept = 0;
		foreach (FoundReference reference in references)
		{
			int previous = kept - 1;
			while (previous >= 0 && references[previous].IsAtSamePosition(reference) && references[previous].File != reference.File)
			{
				previous--;
			}

			if (previous < 0 || !references[previous].IsAtSamePosition(reference))
			{
				references[kept++] = reference;
			}
		}

		return kept;
	}

	/// <summary>
	/// Represents a reference that Roslyn found, with what decides its place in the results.
	/// </summary>
	private readonly struct FoundReference : IComparable<FoundReference>
	{
		private readonly int _group;
		private readonly int _index;
		private readonly ImmutableArray<ReferenceLocation> _locations;
		private readonly int _precedence;

		/// <summary>
		/// Gets the file that contains the reference.
		/// </summary>
		/// <value>The file.</value>
		public ReferencedFile File { get; }

		/// <summary>
		/// Gets what Roslyn knows about the reference.
		/// </summary>
		/// <value>A reference to the location in the array that Roslyn returned.</value>
		public ref readonly ReferenceLocation Location => ref _locations.ItemRef(_index);

		/// <summary>
		/// Gets the position where the reference starts.
		/// </summary>
		/// <value>The position in the text of the file.</value>
		public int Start { get; }

		/// <summary>
		/// Initializes a new <see cref="FoundReference"/> instance for a location in an array that Roslyn returned.
		/// </summary>
		/// <param name="file">The file that contains the reference.</param>
		/// <param name="locations">The array.</param>
		/// <param name="group">The number of the array, in the order that Roslyn returned them in.</param>
		/// <param name="index">The index of the location in the array.</param>
		public FoundReference(ReferencedFile file, ImmutableArray<ReferenceLocation> locations, int group, int index)
		{
			_group = group;
			_index = index;
			_locations = locations;
			this.File = file;

			ref readonly ReferenceLocation location = ref locations.ItemRef(index);
			_precedence = (IsUncertain(location) ? 2 : 0) + (location.IsImplicit ? 1 : 0);
			this.Start = location.Location.SourceSpan.Start;
		}

		/// <summary>
		/// Compares this reference with another one by file, position, and precedence, and then by when Roslyn found them.
		/// </summary>
		/// <param name="other">The other reference.</param>
		/// <returns>A negative number if this reference comes first; otherwise, a positive number, or zero for itself.</returns>
		public int CompareTo(FoundReference other)
		{
			int result = this.File.Order.CompareTo(other.File.Order);
			if (result == 0)
			{
				result = this.Start.CompareTo(other.Start);
			}

			if (result == 0)
			{
				result = _precedence.CompareTo(other._precedence);
			}

			if (result == 0)
			{
				result = _group.CompareTo(other._group);
			}

			return result != 0 ? result : _index.CompareTo(other._index);
		}

		/// <summary>
		/// Determines whether another reference is at the same position, in this file or in another one with the same path.
		/// </summary>
		/// <param name="other">The other reference.</param>
		/// <returns>
		/// <see langword="true"/> if it is at the same position; otherwise, <see langword="false"/>.
		/// </returns>
		public bool IsAtSamePosition(in FoundReference other)
		{
			return this.Start == other.Start && this.File.Order == other.File.Order;
		}
	}

	/// <summary>
	/// Represents a project by its identity, along with the text that results are ordered by.
	/// </summary>
	private sealed class ProjectKey
	{
		private readonly string _text;

		/// <summary>
		/// Gets the identity of the project.
		/// </summary>
		/// <value>The identity.</value>
		public ProjectIdentity Identity { get; }

		/// <summary>
		/// Initializes a new <see cref="ProjectKey"/> instance for a project's identity.
		/// </summary>
		/// <param name="identity">The identity.</param>
		public ProjectKey(ProjectIdentity identity)
		{
			_text = identity.ToString();
			this.Identity = identity;
		}

		/// <summary>
		/// Compares this project with another one by the text of their identities.
		/// </summary>
		/// <param name="other">The other project.</param>
		/// <returns>A negative number if this project comes first, a positive number if it comes last, or zero.</returns>
		public int CompareTo(ProjectKey other)
		{
			return string.CompareOrdinal(_text, other._text);
		}
	}

	/// <summary>
	/// Represents a source file that contains references, and counts the different positions that they are at.
	/// </summary>
	/// <remarks>
	/// Roslyn finds the references to one symbol in one document from top to bottom, whatever it finds in other documents in
	/// the meantime. As long as each position is higher than the last one, it can't be a repetition, so nothing has to be
	/// remembered about it. A type can have positions that are out of order, for example because Roslyn returns the
	/// references to its constructors separately. Those are remembered, and compared with the others in a second pass.
	/// </remarks>
	private sealed class ReferencedFile
	{
		private int _highest = -1;
		private List<int>? _outOfOrder;

		/// <summary>
		/// Gets the number of different positions.
		/// </summary>
		/// <value>The number, which is only final after the second pass.</value>
		public int Count { get; private set; }

		/// <summary>
		/// Gets the Roslyn document of the file.
		/// </summary>
		/// <value>The document.</value>
		public Document Document { get; }

		/// <summary>
		/// Gets a value that indicates whether the file needs the second pass.
		/// </summary>
		/// <value>
		/// <see langword="true"/> if there are positions that came after a higher one; otherwise, <see langword="false"/>.
		/// </value>
		[MemberNotNullWhen(true, nameof(_outOfOrder))]
		public bool HasOutOfOrderPositions => _outOfOrder is not null;

		/// <summary>
		/// Gets or sets the place of the file in the order of the results.
		/// </summary>
		/// <value>The place, which is the same for files of one project at the same path.</value>
		public int Order { get; set; }

		/// <summary>
		/// Gets the path of the file.
		/// </summary>
		/// <value>The path, as the compiler knows it.</value>
		public string Path { get; }

		/// <summary>
		/// Gets the project that contains the file.
		/// </summary>
		/// <value>The project.</value>
		public ProjectKey Project { get; }

		/// <summary>
		/// Initializes a new <see cref="ReferencedFile"/> instance for a document.
		/// </summary>
		/// <param name="document">The document.</param>
		/// <param name="project">The project that contains it.</param>
		/// <param name="path">The path of its syntax tree.</param>
		public ReferencedFile(Document document, ProjectKey project, string path)
		{
			this.Document = document;
			this.Path = path;
			this.Project = project;
		}

		/// <summary>
		/// Counts the positions that were out of order, and prepares for the second pass.
		/// </summary>
		/// <remarks>
		/// This also counts those that are a repetition of one that was in order, until the second pass removes them.
		/// </remarks>
		public void AddOutOfOrderPositions()
		{
			if (!this.HasOutOfOrderPositions)
			{
				return;
			}

			_outOfOrder.Sort();
			int kept = 0;
			foreach (int position in _outOfOrder)
			{
				if (kept == 0 || _outOfOrder[kept - 1] != position)
				{
					CollectionsMarshal.AsSpan(_outOfOrder)[kept++] = position;
				}
			}

			_outOfOrder.RemoveRange(kept, _outOfOrder.Count - kept);
			_highest = -1;
			this.Count += kept;
		}

		/// <summary>
		/// Counts the position of a reference in the first pass, or remembers it if it might be a repetition.
		/// </summary>
		/// <param name="position">The position where the reference starts.</param>
		public void AddPosition(int position)
		{
			if (position > _highest)
			{
				_highest = position;
				this.Count++;
			}
			else if (position < _highest)
			{
				(_outOfOrder ??= []).Add(position);
			}
		}

		/// <summary>
		/// Compares this file with another one by project and path.
		/// </summary>
		/// <param name="other">The other file.</param>
		/// <returns>A negative number if this file comes first, a positive number if it comes last, or zero.</returns>
		public int CompareTo(ReferencedFile other)
		{
			int result = this.Project.CompareTo(other.Project);

			return result != 0 ? result : string.CompareOrdinal(this.Path, other.Path);
		}

		/// <summary>
		/// Stops counting a position twice in the second pass, if it was in order once and out of order another time.
		/// </summary>
		/// <param name="position">The position. They have to come in the same order as in the first pass.</param>
		public void RemoveRepetition(int position)
		{
			if (position > _highest)
			{
				_highest = position;
				if (_outOfOrder?.BinarySearch(position) >= 0)
				{
					this.Count--;
				}
			}
		}
	}
}
