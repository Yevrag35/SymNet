using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace SymNet.Analysis;

public static partial class SolutionQueries
{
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
	/// <param name="type">The type.</param>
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
		List<(IAssemblySymbol Assembly, INamedTypeSymbol Requested)> assemblies = [(type.ContainingAssembly, type)];

		// Listing the references of a compilation creates a copy of them, so this only asks the projects that depend on this one.
		// Not all of those are compiled against it, because the dependency can be indirect or on another target framework.
		foreach (ProjectId id in solution.GetProjectDependencyGraph().GetProjectsThatTransitivelyDependOnThisProject(owner.Id))
		{
			if (solution.GetProject(id) is Project project
				&& await FindAssemblyAsync(loaded, project, owner, cancellationToken).ConfigureAwait(false) is IAssemblySymbol referenced
				&& referenced.GetTypeByMetadataName(metadataName) is INamedTypeSymbol requested
				&& await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false) is Compilation compilation)
			{
				assemblies.Add((compilation.Assembly, requested));
			}
		}

		return assemblies;
	}

	/// <summary>
	/// Finds the classes that derive from a class.
	/// </summary>
	/// <param name="loaded">The solution to search.</param>
	/// <param name="owner">The project that declares the class.</param>
	/// <param name="baseClass">The class.</param>
	/// <param name="cancellationToken">The token that cancels the search.</param>
	/// <returns>The derived classes, in no particular order.</returns>
	private static async Task<List<ImplementationSummary>> FindDerivedClassesAsync(
		LoadedSolution loaded,
		Project owner,
		INamedTypeSymbol baseClass,
		CancellationToken cancellationToken)
	{
		List<ImplementationSummary> derived = [];
		if (baseClass.IsSealed)
		{
			return derived;
		}

		Dictionary<INamedTypeSymbol, TypeSummary?> summaries = new(SymbolEqualityComparer.Default);
		List<(IAssemblySymbol Assembly, INamedTypeSymbol Requested)> assemblies = await FindDependentAssembliesAsync(
			loaded,
			owner,
			baseClass,
			cancellationToken).ConfigureAwait(false);
		foreach ((INamedTypeSymbol type, INamedTypeSymbol requested) in GetDeclaredTypes(assemblies))
		{
			cancellationToken.ThrowIfCancellationRequested();
			if (type.TypeKind != TypeKind.Class
				|| !DerivesFrom(type, requested)
				|| GetSummary(loaded, summaries, type, cancellationToken) is not TypeSummary summary)
			{
				continue;
			}

			INamedTypeSymbol parent = type.BaseType!.OriginalDefinition;
			bool isDirect = SymbolEqualityComparer.Default.Equals(parent, requested);

			derived.Add(new ImplementationSummary(
				summary,
				isDirect,
				!isDirect && GetSummary(loaded, summaries, parent, cancellationToken) is TypeSummary parentSummary
					? [parentSummary]
					: []));
		}

		return derived;
	}

	/// <summary>
	/// Finds the types that implement an interface.
	/// </summary>
	/// <param name="loaded">The solution to search.</param>
	/// <param name="owner">The project that declares the interface.</param>
	/// <param name="interfaceType">The interface.</param>
	/// <param name="cancellationToken">The token that cancels the search.</param>
	/// <returns>
	/// The types that implement the interface, in no particular order. Interfaces that extend it aren't included.
	/// </returns>
	private static async Task<List<ImplementationSummary>> FindImplementingTypesAsync(
		LoadedSolution loaded,
		Project owner,
		INamedTypeSymbol interfaceType,
		CancellationToken cancellationToken)
	{
		List<ImplementationSummary> implementations = [];
		Dictionary<INamedTypeSymbol, TypeSummary?> summaries = new(SymbolEqualityComparer.Default);
		List<(IAssemblySymbol Assembly, INamedTypeSymbol Requested)> assemblies = await FindDependentAssembliesAsync(
			loaded,
			owner,
			interfaceType,
			cancellationToken).ConfigureAwait(false);
		foreach ((INamedTypeSymbol type, INamedTypeSymbol requested) in GetDeclaredTypes(assemblies))
		{
			cancellationToken.ThrowIfCancellationRequested();
			if (type.TypeKind == TypeKind.Interface
				|| !HasInterface(type, requested)
				|| GetSummary(loaded, summaries, type, cancellationToken) is not TypeSummary summary)
			{
				continue;
			}

			bool isDirect = false;
			List<TypeSummary>? inheritedFrom = null;
			if (type.BaseType is INamedTypeSymbol baseClass)
			{
				AddIfInherited(ref inheritedFrom, baseClass.OriginalDefinition, requested);
			}

			int firstInterface = inheritedFrom?.Count ?? 0;
			ImmutableArray<INamedTypeSymbol> interfaces = type.Interfaces;
			for (int i = 0; i < interfaces.Length; i++)
			{
				INamedTypeSymbol definition = interfaces[i].OriginalDefinition;
				if (SymbolEqualityComparer.Default.Equals(definition, requested))
				{
					isDirect = true;
				}
				else if (!IsRepeated(interfaces, i))
				{
					AddIfInherited(ref inheritedFrom, definition, requested);
				}
			}

			// Roslyn puts the parts of a type in generated files in a different order each time that a solution is loaded, and
			// the interfaces that those parts add along with them.
			inheritedFrom?.Sort(firstInterface, inheritedFrom.Count - firstInterface, s_typeOrder);

			implementations.Add(new ImplementationSummary(
				summary,
				isDirect,
				(IReadOnlyList<TypeSummary>?)inheritedFrom ?? []));
		}

		return implementations;

		void AddIfInherited(ref List<TypeSummary>? inheritedFrom, INamedTypeSymbol definition, INamedTypeSymbol requested)
		{
			if (HasInterface(definition, requested)
				&& GetSummary(loaded, summaries, definition, cancellationToken) is TypeSummary summary)
			{
				(inheritedFrom ??= []).Add(summary);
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
	/// <returns>
	/// The types, in no particular order, each with the requested type to compare it with. Roslyn also treats an extension
	/// block as a nested type.
	/// </returns>
	private static IEnumerable<(INamedTypeSymbol Type, INamedTypeSymbol Requested)> GetDeclaredTypes(
		List<(IAssemblySymbol Assembly, INamedTypeSymbol Requested)> assemblies)
	{
		Stack<INamespaceOrTypeSymbol> remaining = [];
		foreach ((IAssemblySymbol assembly, INamedTypeSymbol requested) in assemblies)
		{
			remaining.Push(assembly.GlobalNamespace);
			while (remaining.TryPop(out INamespaceOrTypeSymbol? next))
			{
				if (next is INamedTypeSymbol type)
				{
					yield return (type, requested);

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
}
