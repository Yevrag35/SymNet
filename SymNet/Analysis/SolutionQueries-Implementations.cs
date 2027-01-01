using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace SymNet.Analysis;

public static partial class SolutionQueries
{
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
	/// <para>
	/// Direct results come first, and otherwise the results are in the order of their names. A lower limit returns the start of
	/// the same list. Neither the limit nor <paramref name="directOnly"/> changes the totals.
	/// </para>
	/// </remarks>
	/// <param name="loaded">The solution to search.</param>
	/// <param name="typeId">The identity of the interface or the class.</param>
	/// <param name="directOnly">
	/// <see langword="true"/> to return only the types whose own declaration names the interface or the class; otherwise,
	/// <see langword="false"/>.
	/// </param>
	/// <param name="maxResults">The highest number of types to return.</param>
	/// <param name="cancellationToken">The token that cancels the search.</param>
	/// <returns>
	/// The interface or the class, and the types that implement it or derive from it, with how each of them does. There are
	/// none for a sealed class.
	/// </returns>
	/// <exception cref="AnalysisException">
	/// Thrown when <paramref name="typeId"/> doesn't identify exactly one type, or identifies a type that is neither an
	/// interface nor a class, or <paramref name="maxResults"/> is less than one.
	/// </exception>
	public static async Task<ImplementationsResult> FindImplementationsAsync(
		LoadedSolution loaded,
		SymbolIdentity typeId,
		bool directOnly,
		int maxResults,
		CancellationToken cancellationToken)
	{
		if (maxResults < 1)
		{
			throw new AnalysisException("The maximum number of results must be at least one.");
		}

		(Project project, INamedTypeSymbol type) = await ResolveTypeAsync(loaded, typeId, cancellationToken).ConfigureAwait(false);
		if (type.TypeKind is not (TypeKind.Class or TypeKind.Interface))
		{
			throw new AnalysisException(
				$"'{type.ToDisplayString(s_typeFormat)}' is neither an interface nor a class, so no other type can implement it or "
					+ $"derive from it. Its kind is {type.TypeKind}.");
		}

		// Nothing can derive from a sealed class, so there is no need to look.
		List<(IAssemblySymbol Assembly, INamedTypeSymbol Requested)> assemblies = type.IsSealed
			? []
			: await FindDependentAssembliesAsync(loaded, project, type, cancellationToken).ConfigureAwait(false);

		bool isClass = type.TypeKind == TypeKind.Class;
		int total = 0;
		int totalDirect = 0;
		List<(FoundType Type, INamedTypeSymbol Requested)> found = [];
		IAssemblySymbol? assembly = null;
		ProjectKey? key = null;
		foreach ((INamedTypeSymbol candidate, INamedTypeSymbol requested) in GetDeclaredTypes(assemblies))
		{
			cancellationToken.ThrowIfCancellationRequested();
			Inheritance inheritance = isClass
				? GetInheritanceFromClass(candidate, requested)
				: GetInheritanceFromInterface(candidate, requested);
			if (inheritance == Inheritance.None)
			{
				continue;
			}

			total++;
			bool isDirect = inheritance == Inheritance.Direct;
			totalDirect += isDirect ? 1 : 0;
			if (directOnly && !isDirect)
			{
				continue;
			}

			if (key is null || !ReferenceEquals(candidate.ContainingAssembly, assembly))
			{
				assembly = candidate.ContainingAssembly;
				key = new ProjectKey(loaded.GetIdentity(loaded.Solution.GetProject(assembly, cancellationToken)!));
			}

			found.Add((
				new FoundType(key, candidate, candidate.ToDisplayString(s_typeFormat), isDirect, GetFileLocalSource(loaded, candidate)),
				requested));
		}

		found.Sort(static (x, y) => x.Type.CompareTo(y.Type));

		Dictionary<INamedTypeSymbol, TypeSummary?> summaries = new(SymbolEqualityComparer.Default);
		ImplementationSummary[] implementations = new ImplementationSummary[Math.Min(found.Count, maxResults)];
		for (int i = 0; i < implementations.Length; i++)
		{
			(FoundType match, INamedTypeSymbol requested) = found[i];
			if (!summaries.TryGetValue(match.Type, out TypeSummary? summary) || summary is null)
			{
				summary = Summarize(loaded, match.Project.Identity, match.Type, match.Name);
				summaries[match.Type] = summary;
			}

			implementations[i] = new ImplementationSummary(
				summary,
				match.ComesFirst,
				isClass
					? GetSourcesOfClass(loaded, summaries, match.Type, requested, cancellationToken)
					: GetSourcesOfInterface(loaded, summaries, match.Type, requested, cancellationToken));
		}

		return new ImplementationsResult(
			Summarize(loaded, loaded.GetIdentity(project), type, type.ToDisplayString(s_typeFormat)),
			total,
			totalDirect,
			implementations,
			loaded.Problems.Count,
			loaded.Freshness);
	}

	/// <summary>
	/// Determines whether a class has another class above it, directly or through the classes in between.
	/// </summary>
	/// <remarks>
	/// Only definitions are compared, so the type arguments that a declaration gives to a generic base class make no
	/// difference. Going from definition to definition also keeps the compiler from creating a constructed form of each one.
	/// This doesn't remember the classes that it passes. Most are so close to the root that looking them up takes longer than
	/// going past them again.
	/// </remarks>
	/// <param name="type">The class to start from.</param>
	/// <param name="baseClass">The definition to look for, as the compilation of <paramref name="type"/> sees it.</param>
	/// <returns>
	/// <see langword="true"/> if <paramref name="type"/> derives from <paramref name="baseClass"/>; otherwise,
	/// <see langword="false"/>, which includes when both are the same class.
	/// </returns>
	private static bool DerivesFrom(INamedTypeSymbol type, INamedTypeSymbol baseClass)
	{
		INamedTypeSymbol? current = type.BaseType?.OriginalDefinition;
		while (current is not null)
		{
			if (SymbolEqualityComparer.Default.Equals(current, baseClass))
			{
				return true;
			}

			current = current.BaseType?.OriginalDefinition;
		}

		return false;
	}

	/// <summary>
	/// Finds the projects whose code can refer to a type, and what the type is to each of them.
	/// </summary>
	/// <remarks>
	/// When a project targets another framework than the project it references, Roslyn can give it symbols of its own for the
	/// types in that reference. Within one compilation, a type always has the same symbol, so finding it once is enough to
	/// compare it with everything that the project declares.
	/// </remarks>
	/// <param name="loaded">The solution to search.</param>
	/// <param name="owner">The project that declares the type.</param>
	/// <param name="type">The type, as any project of the solution sees it.</param>
	/// <param name="cancellationToken">The token that cancels the search.</param>
	/// <returns>
	/// The assembly that each project is compiled to, and the symbol that its code has for the type. The project that
	/// declares the type is one of them.
	/// </returns>
	private static async Task<List<(IAssemblySymbol Assembly, INamedTypeSymbol Requested)>> FindDependentAssembliesAsync(
		LoadedSolution loaded,
		Project owner,
		INamedTypeSymbol type,
		CancellationToken cancellationToken)
	{
		string metadataName = GetFullMetadataName(type);
		Solution solution = loaded.Solution;
		List<(IAssemblySymbol Assembly, INamedTypeSymbol Requested)> assemblies = [];

		// Listing the references of a compilation creates a copy of them, so this only asks the projects that depend on this one.
		// Not all of those are compiled against it, because the dependency can be indirect or on another target framework.
		List<ProjectId> candidates =
		[
			owner.Id,
			.. solution.GetProjectDependencyGraph().GetProjectsThatTransitivelyDependOnThisProject(owner.Id),
		];
		foreach (ProjectId id in candidates)
		{
			if (solution.GetProject(id) is Project project
				&& await FindAssemblyAsync(loaded, project, owner, cancellationToken).ConfigureAwait(false) is IAssemblySymbol declaring
				&& declaring.GetTypeByMetadataName(metadataName) is INamedTypeSymbol requested
				&& await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false) is Compilation compilation)
			{
				assemblies.Add((compilation.Assembly, requested));
			}
		}

		return assemblies;
	}

	/// <summary>
	/// Gets every type that assemblies declare, including nested types.
	/// </summary>
	/// <remarks>
	/// The searches ask the compiler how each of these is declared. Roslyn's own searches for derived classes and
	/// implementations aren't used, because their results aren't exact. They look for the name of the requested type in the
	/// source, and miss a declaration that uses a global alias from another file. They also treat assemblies with the same
	/// name as the same one. A type in a project that targets several frameworks is then only returned for one of them, and can
	/// be returned for a class or an interface from a framework that it isn't compiled against.
	/// </remarks>
	/// <param name="assemblies">The assemblies, and what the requested type is to each of them.</param>
	/// <returns>The types, in no particular order, each with the requested type to compare it with.</returns>
	private static IEnumerable<(INamedTypeSymbol Type, INamedTypeSymbol Requested)> GetDeclaredTypes(
		List<(IAssemblySymbol Assembly, INamedTypeSymbol Requested)> assemblies)
	{
		Stack<INamespaceOrTypeSymbol> remaining = [];
		foreach ((IAssemblySymbol assembly, INamedTypeSymbol requested) in assemblies)
		{
			foreach (INamedTypeSymbol type in GetDeclaredTypes(assembly, remaining))
			{
				yield return (type, requested);
			}
		}
	}

	/// <summary>
	/// Gets every type that an assembly declares, including nested types.
	/// </summary>
	/// <param name="assembly">The assembly of a project.</param>
	/// <param name="remaining">An empty stack to work with. It is empty again at the end, so the next call can use it too.</param>
	/// <returns>The types, in no particular order. Roslyn also treats an extension block as a nested type.</returns>
	private static IEnumerable<INamedTypeSymbol> GetDeclaredTypes(
		IAssemblySymbol assembly,
		Stack<INamespaceOrTypeSymbol> remaining)
	{
		remaining.Push(assembly.GlobalNamespace);
		while (remaining.TryPop(out INamespaceOrTypeSymbol? next))
		{
			if (next is INamedTypeSymbol type)
			{
				yield return type;

				foreach (INamedTypeSymbol nested in type.GetTypeMembers())
				{
					remaining.Push(nested);
				}
			}
			else
			{
				// Roslyn already has this list. It would create new ones for only the types and only the namespaces.
				foreach (INamespaceOrTypeSymbol member in ((INamespaceSymbol)next).GetMembers())
				{
					remaining.Push(member);
				}
			}
		}
	}

	/// <summary>
	/// Gets the name that an assembly finds a type by.
	/// </summary>
	/// <param name="type">The type.</param>
	/// <returns>
	/// The name in metadata, with the namespace and the containing types, such as <c>Contracts.Base`1+Part</c>. The name of a
	/// file-local type contains its file, so it only finds the one from that file.
	/// </returns>
	private static string GetFullMetadataName(INamedTypeSymbol type)
	{
		string name = type.MetadataName;
		while (type.ContainingType is INamedTypeSymbol outer)
		{
			name = $"{outer.MetadataName}+{name}";
			type = outer;
		}

		return type.ContainingNamespace.IsGlobalNamespace
			? name
			: $"{type.ContainingNamespace.ToDisplayString(s_typeFormat)}.{name}";
	}

	/// <summary>
	/// Determines whether and how a type derives from a class.
	/// </summary>
	/// <param name="type">The type.</param>
	/// <param name="baseClass">The definition of the class, as the compilation of <paramref name="type"/> sees it.</param>
	/// <returns>How it does, which is direct only if the class is the type's own base class.</returns>
	private static Inheritance GetInheritanceFromClass(INamedTypeSymbol type, INamedTypeSymbol baseClass)
	{
		if (type.TypeKind != TypeKind.Class || !DerivesFrom(type, baseClass))
		{
			return Inheritance.None;
		}

		return SymbolEqualityComparer.Default.Equals(type.BaseType?.OriginalDefinition, baseClass)
			? Inheritance.Direct
			: Inheritance.Indirect;
	}

	/// <summary>
	/// Determines whether and how a type implements an interface.
	/// </summary>
	/// <param name="type">The type.</param>
	/// <param name="interfaceType">
	/// The definition of the interface, as the compilation of <paramref name="type"/> sees it.
	/// </param>
	/// <returns>
	/// How it does, which is direct if the type's own declaration names the interface, even if the type also gets it in another
	/// way. An interface that extends it doesn't implement it.
	/// </returns>
	private static Inheritance GetInheritanceFromInterface(INamedTypeSymbol type, INamedTypeSymbol interfaceType)
	{
		if (type.TypeKind == TypeKind.Interface || !HasInterface(type, interfaceType))
		{
			return Inheritance.None;
		}

		foreach (INamedTypeSymbol candidate in type.Interfaces)
		{
			if (SymbolEqualityComparer.Default.Equals(candidate.OriginalDefinition, interfaceType))
			{
				return Inheritance.Direct;
			}
		}

		return Inheritance.Indirect;
	}

	/// <summary>
	/// Gets what brings a class to a type that derives from it.
	/// </summary>
	/// <param name="loaded">The solution that contains the types.</param>
	/// <param name="summaries">The summaries that the search has so far.</param>
	/// <param name="type">The type that derives from the class.</param>
	/// <param name="baseClass">The definition of the class, as the compilation of <paramref name="type"/> sees it.</param>
	/// <param name="cancellationToken">The token that cancels finding the project.</param>
	/// <returns>The type's own base class, or an empty list if that is the class itself.</returns>
	private static IReadOnlyList<TypeSummary> GetSourcesOfClass(
		LoadedSolution loaded,
		Dictionary<INamedTypeSymbol, TypeSummary?> summaries,
		INamedTypeSymbol type,
		INamedTypeSymbol baseClass,
		CancellationToken cancellationToken)
	{
		INamedTypeSymbol parent = type.BaseType!.OriginalDefinition;

		return !SymbolEqualityComparer.Default.Equals(parent, baseClass)
			&& GetSummary(loaded, summaries, parent, cancellationToken) is TypeSummary summary
				? [summary]
				: [];
	}

	/// <summary>
	/// Gets what brings an interface to a type, other than the type's own declaration.
	/// </summary>
	/// <param name="loaded">The solution that contains the types.</param>
	/// <param name="summaries">The summaries that the search has so far.</param>
	/// <param name="type">The type that implements the interface.</param>
	/// <param name="interfaceType">
	/// The definition of the interface, as the compilation of <paramref name="type"/> sees it.
	/// </param>
	/// <param name="cancellationToken">The token that cancels finding the projects.</param>
	/// <returns>
	/// The type's base class, if that has the interface, followed by the interfaces in the type's declaration that extend it.
	/// </returns>
	private static IReadOnlyList<TypeSummary> GetSourcesOfInterface(
		LoadedSolution loaded,
		Dictionary<INamedTypeSymbol, TypeSummary?> summaries,
		INamedTypeSymbol type,
		INamedTypeSymbol interfaceType,
		CancellationToken cancellationToken)
	{
		List<TypeSummary>? sources = null;
		if (type.BaseType is INamedTypeSymbol baseClass)
		{
			AddIfSource(ref sources, baseClass.OriginalDefinition);
		}

		int firstInterface = sources?.Count ?? 0;
		ImmutableArray<INamedTypeSymbol> interfaces = type.Interfaces;
		for (int i = 0; i < interfaces.Length; i++)
		{
			if (!IsRepeated(interfaces, i))
			{
				AddIfSource(ref sources, interfaces[i].OriginalDefinition);
			}
		}

		// Roslyn puts the parts of a type in generated files in a different order each time that a solution is loaded, and the
		// interfaces that those parts add along with them.
		sources?.Sort(firstInterface, sources.Count - firstInterface, s_typeOrder);

		return (IReadOnlyList<TypeSummary>?)sources ?? [];

		void AddIfSource(ref List<TypeSummary>? sources, INamedTypeSymbol definition)
		{
			if (HasInterface(definition, interfaceType)
				&& GetSummary(loaded, summaries, definition, cancellationToken) is TypeSummary summary)
			{
				(sources ??= []).Add(summary);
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
	}

	/// <summary>
	/// Gets the summary of a type, and creates it the first time.
	/// </summary>
	/// <remarks>
	/// What other types inherit from is usually a result too, and the source of several of them.
	/// </remarks>
	/// <param name="loaded">The solution that contains the type.</param>
	/// <param name="summaries">The summaries that the search has so far.</param>
	/// <param name="definition">The type, without type arguments.</param>
	/// <param name="cancellationToken">The token that cancels finding the project.</param>
	/// <returns>The summary, or <see langword="null"/> if no project of the solution declares the type.</returns>
	private static TypeSummary? GetSummary(
		LoadedSolution loaded,
		Dictionary<INamedTypeSymbol, TypeSummary?> summaries,
		INamedTypeSymbol definition,
		CancellationToken cancellationToken)
	{
		ref TypeSummary? summary = ref CollectionsMarshal.GetValueRefOrAddDefault(summaries, definition, out _);

		return summary ??= TrySummarize(loaded, definition, cancellationToken);
	}

	/// <summary>
	/// Determines whether a type implements or extends an interface, directly or through its base class or other interfaces.
	/// </summary>
	/// <remarks>
	/// The compiler already knows all interfaces of a type, so this doesn't have to go through the hierarchy.
	/// </remarks>
	/// <param name="type">The class, struct, or interface.</param>
	/// <param name="interfaceType">
	/// The definition to look for, as the compilation of <paramref name="type"/> sees it. Any constructed form of it counts.
	/// </param>
	/// <returns>
	/// <see langword="true"/> if <paramref name="type"/> has <paramref name="interfaceType"/>; otherwise,
	/// <see langword="false"/>, which includes when both are the same interface.
	/// </returns>
	private static bool HasInterface(INamedTypeSymbol type, INamedTypeSymbol interfaceType)
	{
		foreach (INamedTypeSymbol candidate in type.AllInterfaces)
		{
			if (SymbolEqualityComparer.Default.Equals(candidate.OriginalDefinition, interfaceType))
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>
	/// Represents how a type is related to a class or an interface.
	/// </summary>
	private enum Inheritance
	{
		/// <summary>
		/// The type doesn't have it.
		/// </summary>
		None,

		/// <summary>
		/// The type only gets it from its base class or from another interface.
		/// </summary>
		Indirect,

		/// <summary>
		/// The type's own declaration names it.
		/// </summary>
		Direct,
	}
}
